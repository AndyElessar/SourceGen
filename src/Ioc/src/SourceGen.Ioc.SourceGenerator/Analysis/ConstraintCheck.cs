using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// The check of generic constraints (Analysis.Model.spec, "Check of generic constraints"). Roslyn has no public API for
/// it. The rules need the symbols, so closing resolves the type references in the compilation again. An instance lives
/// only inside one closing or one diagnostics output: no symbol leaves it.
/// </summary>
/// <param name="compilation">The compilation.</param>
internal sealed class ConstraintCheck(Compilation compilation)
{
    private readonly Dictionary<TypeRef, ITypeSymbol?> symbols = [];
    private readonly Dictionary<DefinitionSource, IMethodSymbol?> methods = [];
    private Dictionary<string, IAssemblySymbol>? assemblies;

    /// <summary>
    /// Whether the type arguments fit the constraints of each type parameter of an open registration. For an open
    /// registration of an imported module whose type is inaccessible, or whose symbol the compilation does not have, the
    /// constraints come from the module info (Analysis.Model.spec, "Check of generic constraints").
    /// </summary>
    /// <param name="registration">The open registration.</param>
    /// <param name="arguments">The type arguments, in the order of the type parameters.</param>
    /// <returns>Whether each constraint fits.</returns>
    public bool Fits(ClosedDefinition registration, TypeRef[] arguments)
    {
        if(registration is not { Module: not null, TypeParameters: { } parameters })
        {
            return Fits(registration.Source, arguments);
        }

        // A factory method is found by its containing type and its parameters: it can be inaccessible in a public type
        DefinitionSource source = registration.Source;
        bool symbol = source.Type.IsAccessible && (source.Kind == SourceKind.Factory ? FindMethod(source) is not null : Resolve(source.Type) is not null);
        return symbol ? Fits(source, arguments) : Fits(parameters, arguments);
    }

    /// <summary>
    /// Whether the type arguments fit the constraints of each type parameter of an open generic decorator. For a decorator
    /// of an imported module whose type is inaccessible, or whose symbol the compilation does not have, the constraints
    /// come from the module info (Analysis.Model.spec, "Check of generic constraints").
    /// </summary>
    /// <param name="decorator">The open generic decorator, before the mapping.</param>
    /// <param name="arguments">The type arguments, in the order of the type parameters.</param>
    /// <returns>Whether each constraint fits.</returns>
    public bool Fits(Decorator decorator, TypeRef[] arguments)
        => decorator is { Creation: EntryCreation, TypeParameters: { } parameters } && !(decorator.Type.IsAccessible && Resolve(decorator.Type) is not null)
            ? Fits(parameters, arguments)
            : Fits(decorator.Type, arguments);

    /// <summary>Whether the type arguments fit the constraints of each type parameter of an open registration.</summary>
    /// <param name="source">The source of the open registration: an unbound generic implementation type, or a generic factory method.</param>
    /// <param name="arguments">The type arguments, in the order of the type parameters.</param>
    /// <returns>
    /// Whether each constraint fits. When the type or the method cannot be found in the compilation, the result is
    /// <see langword="true"/>: the compiler then decides.
    /// </returns>
    public bool Fits(DefinitionSource source, TypeRef[] arguments)
    {
        if(source.Kind != SourceKind.Factory)
        {
            return Fits(source.Type, arguments);
        }

        return FindMethod(source) is not { } method || Fits(method.TypeParameters, arguments);
    }

    /// <summary>
    /// The type parameters of a generic type with their constraints, flat: those of the outer types first. Closing through
    /// an accept entry checks them for each generic type that has the hidden type in a type argument (Module.Output.spec,
    /// "Closing by the composition root").
    /// </summary>
    /// <param name="definition">The generic type without its type arguments.</param>
    /// <returns>The type parameters, or <see langword="null"/> when the compilation does not have the type.</returns>
    public ImmutableEquatableArray<ModuleTypeParameter>? TypeParametersOf(NamedTypeRef definition)
    {
        if(ResolveNamed(definition) is not { } symbol)
        {
            return null;
        }

        List<ITypeParameterSymbol> parameters = [];
        for(INamedTypeSymbol? level = symbol; level is not null; level = level.ContainingType)
        {
            parameters.InsertRange(0, level.TypeParameters);
        }

        return Parse.DeclarationReader.TypeParametersOf([.. parameters], compilation);
    }

    /// <summary>
    /// A check in which each hidden type of an accept entry is the type parameter of the visitor interface that stands
    /// for it (Module.Output.spec, "Closing by the composition root"). A constraint fits in this check when the compiler
    /// accepts it in a generic method with the constraints of the visitor interface.
    /// </summary>
    /// <param name="visitor">The accept entry.</param>
    /// <returns>The check, or <see langword="null"/> when the compilation does not have the visitor interface.</returns>
    public ConstraintCheck? ForVisitor(ImportedVisitor visitor)
    {
        IMethodSymbol? visit = ResolveNamed(visitor.Module)?
            .GetTypeMembers("__IocModule").FirstOrDefault()?
            .GetTypeMembers(visitor.Interface).FirstOrDefault()?
            .GetMembers("Visit").OfType<IMethodSymbol>().FirstOrDefault();
        if(visit is null || visit.TypeParameters.Length != visitor.Types.Length)
        {
            return null;
        }

        ConstraintCheck check = new(compilation);
        for(int i = 0; i < visitor.Types.Length; i++)
        {
            check.symbols[visitor.Types[i]] = visit.TypeParameters[i];
        }

        return check;
    }

    /// <summary>The symbol of the factory method of a source, or <see langword="null"/> when the compilation does not have it.</summary>
    private IMethodSymbol? FindMethod(DefinitionSource source)
    {
        if(!methods.TryGetValue(source, out IMethodSymbol? method))
        {
            methods[source] = method = Resolve(source.Type) is INamedTypeSymbol containing
                ? containing.GetMembers(source.Member).OfType<IMethodSymbol>().FirstOrDefault(m => IsMethod(m, source))
                : null;
        }

        return method;
    }

    /// <summary>
    /// Whether the type arguments fit the constraints that the module info records (Module.Json.spec, "Type
    /// parameters"). The rules are the same as for the constraints of a symbol.
    /// </summary>
    /// <param name="parameters">The type parameters with their constraints. The constraint types are resolved in the importer.</param>
    /// <param name="arguments">The type arguments, in the order of the type parameters.</param>
    /// <returns>Whether each constraint fits. When a type cannot be found in the compilation, the result is <see langword="true"/>.</returns>
    private bool Fits(ImmutableEquatableArray<ModuleTypeParameter> parameters, TypeRef[] arguments) => Unfit(parameters, arguments) is null;

    /// <summary>
    /// The first constraint of a list of type parameters that a type argument does not fit, with the name of its type
    /// parameter. The rules are the same as for the constraints of a symbol.
    /// </summary>
    /// <param name="parameters">The type parameters with their constraints, or <see langword="null"/>.</param>
    /// <param name="arguments">The type arguments, in the order of the type parameters.</param>
    /// <returns>
    /// The name of the type parameter and the text of the constraint, or <see langword="null"/> when each constraint
    /// fits. When a type cannot be found in the compilation, the result is <see langword="null"/>.
    /// </returns>
    public (string Parameter, string Constraint)? Unfit(ImmutableEquatableArray<ModuleTypeParameter>? parameters, TypeRef[] arguments)
    {
        if(parameters is null || parameters.Length != arguments.Length)
        {
            return null;
        }

        ImmutableEquatableArray<string> names = parameters.Select(static p => p.Name).ToImmutableEquatableArray();
        for(int i = 0; i < arguments.Length; i++)
        {
            if(Resolve(arguments[i]) is not { } argument)
            {
                return null;
            }

            bool nullable = argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            ImmutableEquatableArray<ModuleConstraint> constraints = parameters[i].Constraints;
            if(argument.IsRefLikeType && !constraints.Any(static c => c.Kind == ConstraintKind.AllowsRefStruct))
            {
                return (names[i], "allows ref struct");
            }

            foreach(ModuleConstraint constraint in constraints)
            {
                bool fits = constraint.Kind switch
                {
                    ConstraintKind.Class => argument.IsReferenceType,
                    ConstraintKind.Struct => argument.IsValueType && !nullable,
                    ConstraintKind.Unmanaged => argument.IsValueType && !nullable && argument.IsUnmanagedType,
                    ConstraintKind.New => HasPublicParameterlessConstructor(argument),
                    ConstraintKind.Type => Resolve(Closing.Substitute(constraint.Type!, arguments)) is not { } type || Converts(argument, type, nullable),
                    _ => true,
                };
                if(!fits)
                {
                    return (names[i], constraint.Kind switch
                    {
                        ConstraintKind.Class => "class",
                        ConstraintKind.Struct => "struct",
                        ConstraintKind.Unmanaged => "unmanaged",
                        ConstraintKind.New => "new()",
                        _ => Emit.TypeNames.Display(constraint.Type!, names),
                    });
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a method is the factory method of a source: the same number of type parameters, and the same parameter
    /// types and ref kinds. Two overloads can differ only in the ref kind.
    /// </summary>
    private bool IsMethod(IMethodSymbol method, DefinitionSource source)
    {
        if(method.Arity != source.Arity || method.Parameters.Length != source.Parameters.Length)
        {
            return false;
        }

        for(int i = 0; i < method.Parameters.Length; i++)
        {
            if(SourceParameter.PrefixOf(method.Parameters[i].RefKind) != source.Parameters[i].Prefix
                || TypeRefFactory.Create(method.Parameters[i].Type, compilation) is not { } type
                || !type.Equals(source.Parameters[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the type arguments fit the constraints of each type parameter of an open implementation type.</summary>
    /// <param name="implementation">The open implementation type: an unbound generic.</param>
    /// <param name="arguments">The type arguments, in the flat order of the type parameters.</param>
    /// <returns>
    /// Whether each constraint fits. When a type cannot be found in the compilation, the result is
    /// <see langword="true"/>: the compiler then decides.
    /// </returns>
    public bool Fits(NamedTypeRef implementation, TypeRef[] arguments)
    {
        if(Resolve(implementation) is not INamedTypeSymbol definition)
        {
            return true;
        }

        return Fits(definition.OriginalDefinition.TypeParameters, arguments);
    }

    private bool Fits(ImmutableArray<ITypeParameterSymbol> parameters, TypeRef[] arguments)
    {
        ITypeSymbol[] types = new ITypeSymbol[arguments.Length];
        for(int i = 0; i < arguments.Length; i++)
        {
            if(Resolve(arguments[i]) is not { } type)
            {
                return true;
            }

            types[i] = type;
        }

        // Only the type parameters of the type or the method itself: the outer types of an open type are not generic
        // (SGIOC005), and the type that contains a factory method is closed (SGIOC026)
        if(parameters.Length != types.Length)
        {
            return true;
        }

        for(int i = 0; i < parameters.Length; i++)
        {
            if(!Fits(parameters[i], types[i], types))
            {
                return false;
            }
        }

        return true;
    }

    private bool Fits(ITypeParameterSymbol parameter, ITypeSymbol argument, ITypeSymbol[] arguments)
    {
        bool nullable = argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        if(argument.IsRefLikeType && !parameter.AllowsRefLikeType)
        {
            return false;
        }

        if(parameter.HasReferenceTypeConstraint && !argument.IsReferenceType)
        {
            return false;
        }

        // unmanaged needs the struct rule too: IsUnmanagedType is true for int?, but the compiler rejects it
        if((parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint) && (!argument.IsValueType || nullable))
        {
            return false;
        }

        if(parameter.HasUnmanagedTypeConstraint && !argument.IsUnmanagedType)
        {
            return false;
        }

        if(parameter.HasConstructorConstraint && !HasPublicParameterlessConstructor(argument))
        {
            return false;
        }

        foreach(ITypeSymbol constraint in parameter.ConstraintTypes)
        {
            if(!Converts(argument, Substitute(constraint, arguments, parameter.TypeParameterKind), nullable))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The type constraint: an identity, implicit reference, or boxing conversion, with the two exceptions of the specification.</summary>
    private bool Converts(ITypeSymbol argument, ITypeSymbol constraint, bool nullable)
    {
        if(SymbolEqualityComparer.Default.Equals(argument, constraint))
        {
            return true;
        }

        // Nullable<T>: only identity, System.Object and System.ValueType
        if(nullable)
        {
            return constraint.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;
        }

        // A ref struct has no boxing conversion: its interfaces decide
        if(argument.IsRefLikeType)
        {
            return argument.AllInterfaces.Any(i => IsIdentityOrReference(compilation.ClassifyConversion(i, constraint)));
        }

        Conversion conversion = compilation.ClassifyConversion(argument, constraint);
        return IsIdentityOrReference(conversion) || (conversion.IsImplicit && conversion.IsBoxing);
    }

    private static bool IsIdentityOrReference(Conversion conversion) => conversion.IsIdentity || (conversion.IsImplicit && conversion.IsReference);

    /// <summary>
    /// The <c>new()</c> constraint: a value type, or a class that is not abstract and has a public parameterless
    /// constructor. In both cases the type has no <c>required</c> member, or the constructor has
    /// <c>[SetsRequiredMembers]</c>.
    /// </summary>
    internal static bool HasPublicParameterlessConstructor(ITypeSymbol type)
    {
        // A type parameter: its constraints decide. struct and unmanaged include new()
        if(type is ITypeParameterSymbol parameter)
        {
            return parameter.HasConstructorConstraint || parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint;
        }

        if(type is not INamedTypeSymbol named)
        {
            return false;
        }

        IMethodSymbol? constructor = named.InstanceConstructors.FirstOrDefault(static c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
        if(!named.IsValueType && (named.TypeKind != TypeKind.Class || named.IsAbstract || constructor is null))
        {
            return false;
        }

        if(constructor is not null && constructor.GetAttributes().Any(static a => a.AttributeClass is { Name: "SetsRequiredMembersAttribute" } c && c.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"))
        {
            return true;
        }

        for(INamedTypeSymbol? level = named; level is not null; level = level.BaseType)
        {
            if(level.GetMembers().Any(static m => m is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A constraint type with the type arguments in place of the type parameters of the implementation type or of the
    /// factory method: <paramref name="kind"/> says which.
    /// </summary>
    private ITypeSymbol Substitute(ITypeSymbol type, ITypeSymbol[] arguments, TypeParameterKind kind) => type switch
    {
        ITypeParameterSymbol parameter when parameter.TypeParameterKind == kind && parameter.Ordinal < arguments.Length => arguments[parameter.Ordinal],
        IArrayTypeSymbol array => compilation.CreateArrayTypeSymbol(Substitute(array.ElementType, arguments, kind), array.Rank),
        INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } named => SubstituteNamed(named, arguments, kind),
        _ => type,
    };

    /// <summary>
    /// A generic type, or a type nested in a generic type, with the type arguments: first its outer types, then its own
    /// type arguments. <c>Outer&lt;T&gt;.Inner</c> has no type arguments of its own, but it changes with <c>T</c>.
    /// </summary>
    private INamedTypeSymbol SubstituteNamed(INamedTypeSymbol type, ITypeSymbol[] arguments, TypeParameterKind kind)
    {
        INamedTypeSymbol member = type.OriginalDefinition;
        if(type.ContainingType is { IsGenericType: true } outer)
        {
            if(SubstituteNamed(outer, arguments, kind).GetTypeMembers(type.Name, type.Arity).FirstOrDefault() is not { } nested)
            {
                return type;
            }

            member = nested;
        }

        return type.Arity > 0 ? member.Construct([.. type.TypeArguments.Select(a => Substitute(a, arguments, kind))]) : member;
    }

    /// <summary>The symbol of a type reference in this compilation, or <see langword="null"/> when it is not found.</summary>
    private ITypeSymbol? Resolve(TypeRef type)
    {
        if(!symbols.TryGetValue(type, out ITypeSymbol? symbol))
        {
            symbols[type] = symbol = type switch
            {
                ArrayTypeRef array => Resolve(array.Element) is { } element ? compilation.CreateArrayTypeSymbol(element, array.Rank) : null,
                NamedTypeRef named => ResolveNamed(named),
                _ => null,
            };
        }

        return symbol;
    }

    private INamedTypeSymbol? ResolveNamed(NamedTypeRef type)
    {
        assemblies ??= AssembliesByName();
        if(!assemblies.TryGetValue(type.Assembly, out IAssemblySymbol? assembly)
            || assembly.GetTypeByMetadataName(type.MetadataName) is not { } definition)
        {
            return null;
        }

        if(type.Arguments is not { } arguments)
        {
            return definition;
        }

        // The type arguments are flat: those of the outer types first. Each generic level takes its own
        List<INamedTypeSymbol> chain = [];
        for(INamedTypeSymbol? level = definition; level is not null; level = level.ContainingType)
        {
            chain.Insert(0, level);
        }

        INamedTypeSymbol? current = null;
        int next = 0;
        foreach(INamedTypeSymbol level in chain)
        {
            INamedTypeSymbol? member = current is null ? level : current.GetTypeMembers(level.Name, level.Arity).FirstOrDefault();
            if(member is null || next + level.Arity > arguments.Length)
            {
                return null;
            }

            if(level.Arity > 0)
            {
                ITypeSymbol[] own = new ITypeSymbol[level.Arity];
                for(int i = 0; i < own.Length; i++)
                {
                    if(Resolve(arguments[next++]) is not { } argument)
                    {
                        return null;
                    }

                    own[i] = argument;
                }

                member = member.Construct(own);
            }

            current = member;
        }

        return current;
    }

    /// <summary>This assembly and the referenced assemblies, by simple name. The first one wins for a repeated name.</summary>
    private Dictionary<string, IAssemblySymbol> AssembliesByName()
    {
        Dictionary<string, IAssemblySymbol> byName = new(StringComparer.Ordinal) { [compilation.Assembly.Name] = compilation.Assembly };
        foreach(IAssemblySymbol assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if(!byName.ContainsKey(assembly.Name))
            {
                byName[assembly.Name] = assembly;
            }
        }

        return byName;
    }
}
