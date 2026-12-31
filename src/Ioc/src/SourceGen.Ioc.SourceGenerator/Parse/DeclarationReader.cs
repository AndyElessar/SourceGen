using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Parse;

/// <summary>Where a declaration is written, for the check of merged declarations (SGIOC001).</summary>
/// <param name="Source">The source: the identity of the declaration, with the key.</param>
/// <param name="Key">The key, or <see langword="null"/>.</param>
/// <param name="Name">The name of the instance definition, for the message.</param>
/// <param name="Lifetime">The lifetime.</param>
/// <param name="Decorators">The decorator types, in the order of the attribute.</param>
/// <param name="FilePath">The path of the syntax tree of the attribute.</param>
/// <param name="Span">The span of the attribute.</param>
/// <param name="Scope">The registration scope: an <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Tags">The tags as a set, in ordinal order.</param>
internal sealed record MergeSite(DefinitionSource Source, KeyRef? Key, string Name, Lifetime Lifetime, ImmutableEquatableArray<NamedTypeRef> Decorators, string FilePath, TextSpan Span, NamedTypeRef? Scope = null, ImmutableEquatableArray<string>? Tags = null);

/// <summary>
/// Where a dependency site is written, for the definite check (Analysis.Model.spec, "Two levels of checks"). A
/// parameter of a type from metadata has no syntax, so its site is the attribute of the declaration.
/// </summary>
/// <param name="Source">The source that owns the dependency site.</param>
/// <param name="Key">The dependency site.</param>
/// <param name="InSource">Whether the site is declared in this assembly (and the span is the parameter or member).</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the parameter, or of the attribute when <paramref name="InSource"/> is false.</param>
/// <param name="Scope">The registration scope of the declaration: an <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
internal sealed record ParameterSite(DefinitionSource Source, SitePosition Key, bool InSource, string FilePath, TextSpan Span, NamedTypeRef? Scope = null);

/// <summary>
/// What one attribute target gives. The generation pipeline uses only <see cref="Declarations"/>, so a change of
/// position, which changes only the sites and the diagnostics, does not run the analysis again.
/// </summary>
/// <param name="Declarations">The valid declarations.</param>
/// <param name="Sites">The sites of the valid declarations.</param>
/// <param name="ParameterSites">The sites of the constructor parameters of the valid declarations.</param>
/// <param name="Diagnostics">The diagnostics of the invalid declarations.</param>
/// <param name="RegisteredTypes">
/// The types that a registration attribute names, also when the attribute gives no declaration (an invalid type, or a
/// shape that the model cannot represent). The check of <c>IocInjectMemberAttribute</c> (SGIOC021) uses them.
/// </param>
/// <param name="Scope">The registration scope of the attribute target: an <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
internal sealed record DeclarationResult(
    ImmutableEquatableArray<RegistrationDeclaration> Declarations,
    ImmutableEquatableArray<MergeSite> Sites,
    ImmutableEquatableArray<ParameterSite> ParameterSites,
    ImmutableEquatableArray<DiagnosticInfo> Diagnostics,
    ImmutableEquatableArray<NamedTypeRef> RegisteredTypes,
    NamedTypeRef? Scope = null);

/// <summary>Reads registration declarations from the attributes (Annotations.spec, "Registration declarations").</summary>
internal static class DeclarationReader
{
    /// <summary>The metadata name of <c>IocRegisterAttribute</c>.</summary>
    public const string RegisterAttribute = "SourceGen.Ioc.IocRegisterAttribute";

    /// <summary>The metadata name of <c>IocRegisterForAttribute</c>.</summary>
    public const string RegisterForAttribute = "SourceGen.Ioc.IocRegisterForAttribute";

    /// <summary>The metadata name of <c>IocRegisterBatchAttribute</c>.</summary>
    public const string RegisterBatchAttribute = "SourceGen.Ioc.IocRegisterBatchAttribute";

    /// <summary>The metadata name of <c>IocFactoryAttribute</c>.</summary>
    public const string FactoryAttribute = "SourceGen.Ioc.IocFactoryAttribute";

    /// <summary>The metadata name of <c>IocFactoryForAttribute</c>.</summary>
    public const string FactoryForAttribute = "SourceGen.Ioc.IocFactoryForAttribute";

    /// <summary>The metadata name of <c>IocInstanceAttribute</c>.</summary>
    public const string InstanceAttribute = "SourceGen.Ioc.IocInstanceAttribute";

    /// <summary>The metadata name of <c>IocInstanceForAttribute</c>.</summary>
    public const string InstanceForAttribute = "SourceGen.Ioc.IocInstanceForAttribute";

    /// <summary>The metadata name of <c>IocInjectAttribute</c>.</summary>
    internal const string InjectAttribute = "SourceGen.Ioc.IocInjectAttribute";
    private const string ActivatorUtilitiesConstructorAttribute = "Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructorAttribute";
    private const string ModuleAttribute = "SourceGen.Ioc.IocModuleAttribute";
    private const string ContainerAttribute = "SourceGen.Ioc.IocContainerAttribute";

    /// <summary>Reads each <c>IocRegisterAttribute</c> on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadRegister(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(attribute.ConstructorArguments is [{ Value: int lifetime }])
            {
                builder.Add((INamedTypeSymbol)context.TargetSymbol, lifetime, attribute, syntax, syntax);
            }
        }

        return builder.ToResult();
    }

    /// <summary>Reads each <c>IocRegisterForAttribute</c> on the assembly or on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadRegisterFor(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken, ScopeOf(context.TargetSymbol, context.SemanticModel.Compilation));
        bool onPlainClass = IsPlainClass(context.TargetSymbol);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                builder.Report(Descriptors.AttributeOnPlainClass.Id, syntax, "IocRegisterFor");
            }
            else if(attribute.ConstructorArguments is [{ Value: ITypeSymbol implementation }, { Value: int lifetime }])
            {
                builder.Add(implementation, lifetime, attribute, syntax, ImplementationTypeSyntax(syntax));
            }
        }

        return builder.ToResult();
    }

    /// <summary>
    /// Reads each <c>IocRegisterBatchAttribute</c> on the assembly or on a class: one declaration for each element of
    /// <c>ImplementationTypes</c>, with the full <c>ServiceTypes</c> and no key (Annotations.spec, "Registration declarations").
    /// </summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadRegisterBatch(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken, ScopeOf(context.TargetSymbol, context.SemanticModel.Compilation));
        bool onPlainClass = IsPlainClass(context.TargetSymbol);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                builder.Report(Descriptors.AttributeOnPlainClass.Id, syntax, "IocRegisterBatch");
                continue;
            }

            // Lifetime and ImplementationTypes are required members: the compiler reports an attribute without them
            if(attribute.NamedArguments.FirstOrDefault(static a => a.Key == "Lifetime").Value.Value is not int lifetime
                || attribute.NamedArguments.FirstOrDefault(static a => a.Key == "ImplementationTypes").Value is not { Kind: TypedConstantKind.Array, IsNull: false } implementations)
            {
                continue;
            }

            builder.BeginBatch();
            for(int i = 0; i < implementations.Values.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(implementations.Values[i].Value is ITypeSymbol implementation)
                {
                    builder.Add(implementation, lifetime, attribute, syntax, (SyntaxNode?)ElementSyntax(syntax, "ImplementationTypes", i) ?? syntax, batch: true);
                }
            }
        }

        return builder.ToResult();
    }

    /// <summary>Reads each <c>IocFactoryAttribute</c> on a method.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadFactory(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(attribute.ConstructorArguments is [{ Value: int lifetime }])
            {
                builder.AddFactory((IMethodSymbol)context.TargetSymbol, lifetime, attribute, syntax);
            }
        }

        return builder.ToResult();
    }

    /// <summary>Reads each <c>IocFactoryForAttribute</c> on the assembly or on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadFactoryFor(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken, ScopeOf(context.TargetSymbol, context.SemanticModel.Compilation));
        bool onPlainClass = IsPlainClass(context.TargetSymbol);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                builder.Report(Descriptors.AttributeOnPlainClass.Id, syntax, "IocFactoryFor");
            }
            else if(attribute.ConstructorArguments is [_, { Value: int lifetime }]
                && builder.ReadNameof(ArgumentSyntax(syntax, "factory", 0), "Factory", "a method", static s => s is IMethodSymbol) is IMethodSymbol method)
            {
                builder.AddFactory(method, lifetime, attribute, syntax);
            }
        }

        return builder.ToResult();
    }

    /// <summary>Reads each <c>IocInstanceAttribute</c> on a field or a property.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadInstance(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.AddInstance(context.TargetSymbol, attribute, attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax);
        }

        return builder.ToResult();
    }

    /// <summary>Reads each <c>IocInstanceForAttribute</c> on the assembly or on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations and the diagnostics.</returns>
    public static DeclarationResult ReadInstanceFor(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Builder builder = new(context.SemanticModel.Compilation, cancellationToken, ScopeOf(context.TargetSymbol, context.SemanticModel.Compilation));
        bool onPlainClass = IsPlainClass(context.TargetSymbol);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                builder.Report(Descriptors.AttributeOnPlainClass.Id, syntax, "IocInstanceFor");
            }
            else if(attribute.ConstructorArguments is [_]
                && builder.ReadNameof(ArgumentSyntax(syntax, "instance", 0), "Instance", "a field or property", static s => s is IFieldSymbol or IPropertySymbol { IsIndexer: false }) is { } member)
            {
                builder.AddInstance(member, attribute, syntax);
            }
        }

        return builder.ToResult();
    }

    /// <summary>Whether an assembly-or-class attribute is on a class that is neither a module nor a container (SGIOC025).</summary>
    /// <param name="target">The target of the attribute.</param>
    /// <returns>Whether the target is such a class.</returns>
    internal static bool IsPlainClass(ISymbol target)
        => target is INamedTypeSymbol host
            && !host.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is ModuleAttribute or ContainerAttribute);

    /// <summary>
    /// The registration scope of an attribute on the assembly or on a class (Semantics.spec, "Registration scope"): an
    /// <c>ExplicitOnly</c> container class owns the attributes that are on it. All other targets give the whole assembly.
    /// </summary>
    /// <param name="target">The target of the attribute.</param>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The container class, or <see langword="null"/> for the whole assembly.</returns>
    internal static NamedTypeRef? ScopeOf(ISymbol target, Compilation compilation)
        => target is INamedTypeSymbol host
            && host.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is ContainerAttribute
                && a.NamedArguments.Any(static n => n is { Key: "ExplicitOnly", Value.Value: true }))
            ? TypeRefFactory.Create(host, compilation) as NamedTypeRef
            : null;

    /// <summary>
    /// The <c>Tags</c> of a registration attribute as a set (Annotations.spec, "Registration declarations").
    /// </summary>
    /// <param name="attribute">The attribute.</param>
    /// <returns>The tags, or <see langword="null"/> for no tags.</returns>
    private static ImmutableEquatableArray<string>? ReadTags(AttributeData attribute)
    {
        foreach(KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
        {
            if(argument.Key == "Tags")
            {
                return TagSet(argument.Value) is { Length: > 0 } tags ? tags : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The value of <c>Tags</c> or <c>IncludeTags</c> as a set: without repeated tags, in ordinal order. A
    /// <see langword="null"/> element is not a tag.
    /// </summary>
    /// <param name="value">The value of the property.</param>
    /// <returns>The tags.</returns>
    internal static ImmutableEquatableArray<string> TagSet(TypedConstant value)
        => value is { Kind: TypedConstantKind.Array, IsNull: false }
            ? value.Values.Select(static v => v.Value).OfType<string>().Distinct().OrderBy(static t => t, StringComparer.Ordinal).ToImmutableEquatableArray()
            : [];

    /// <summary>Collects the declarations and the diagnostics of one attribute target.</summary>
    private sealed class Builder(Compilation compilation, CancellationToken cancellationToken, NamedTypeRef? scope = null)
    {
        private readonly List<RegistrationDeclaration> declarations = [];
        private readonly List<MergeSite> sites = [];
        private readonly List<ParameterSite> parameterSites = [];
        private readonly List<DiagnosticInfo> diagnostics = [];
        private readonly List<NamedTypeRef> registeredTypes = [];

        // The tags of the attribute that the builder reads now
        private ImmutableEquatableArray<string>? tags;

        // The elements of ServiceTypes of one IocRegisterBatchAttribute whose own error is already reported: the error
        // does not depend on the implementation type, so it is reported one time
        private readonly HashSet<int> reportedBatchElements = [];

        /// <summary>Starts the next <c>IocRegisterBatchAttribute</c>.</summary>
        public void BeginBatch() => reportedBatchElements.Clear();

        public DeclarationResult ToResult()
            => new(declarations.ToImmutableEquatableArray(), sites.ToImmutableEquatableArray(), parameterSites.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray(), registeredTypes.ToImmutableEquatableArray(), scope);

        public void Report(string id, SyntaxNode? node, params string[] arguments)
            => diagnostics.Add(node is null ? DiagnosticInfo.Create(id, (Location?)null, arguments) : DiagnosticInfo.Create(id, node, arguments));

        /// <summary>Reads one declaration. An invalid one is reported and skipped.</summary>
        /// <param name="implementation">The implementation type.</param>
        /// <param name="lifetime">The lifetime value.</param>
        /// <param name="attribute">The attribute.</param>
        /// <param name="syntax">The attribute syntax.</param>
        /// <param name="typeSyntax">Where an error of the implementation type is reported.</param>
        /// <param name="batch">Whether the attribute is <c>IocRegisterBatchAttribute</c>: the implementation type must implement each service type (SGIOC008).</param>
        public void Add(ITypeSymbol type, int lifetime, AttributeData attribute, AttributeSyntax? syntax, SyntaxNode? typeSyntax, bool batch = false)
        {
            tags = ReadTags(attribute);

            // The compiler already reports an error type
            if(type.TypeKind == TypeKind.Error)
            {
                return;
            }

            // An open generic is recorded as the unbound generic, the identity of its open registration:
            // [IocRegister] on the class gives the definition, and IocRegisterFor gives typeof(X<>)
            if(type is INamedTypeSymbol named && TypeRefFactory.Create(named, compilation) is NamedTypeRef registered)
            {
                registeredTypes.Add(ContainsTypeParameter(named) ? registered.Definition : registered);
            }

            // An invalid implementation type skips the declaration. The skipped instance definition stays as an error
            // node, so that a dependency on it causes no other diagnostic (Diagnostics.spec, "Consequences")
            string name = type.ToDisplayString();
            bool invalid = false;
            if(ImplementationError(type) is { } reason)
            {
                Report(Descriptors.InvalidImplementationType.Id, typeSyntax, name, reason);

                // A type that is not a named type (an array) cannot be the instance type of an instance definition
                if(type is not INamedTypeSymbol)
                {
                    return;
                }

                invalid = true;
            }

            INamedTypeSymbol implementation = (INamedTypeSymbol)type;
            if(!invalid && IsNestedOpenGeneric(implementation))
            {
                Report(Descriptors.NestedOpenGeneric.Id, typeSyntax, name);
                invalid = true;
            }

            // An open registration is read from the definition of the type: its service types and its dependencies are
            // written in terms of its type parameters (Annotations.spec, "Expansion of service types")
            bool open = ContainsTypeParameter(implementation);
            if(open)
            {
                implementation = implementation.OriginalDefinition;
                name = implementation.ToDisplayString();
            }

            if(TypeRefFactory.Create(implementation, compilation) is not NamedTypeRef implementationRef)
            {
                return;
            }

            // The identity of an open registration is the unbound generic (Analysis.Model.spec, "Type model")
            DefinitionSource source = DefinitionSource.Of(open ? implementationRef.Definition : implementationRef);

            // The declaration has its diagnostic. The service types and the key are read only for the error node: a
            // further error of them is not reported, and a key that is not valid matches each key
            if(invalid)
            {
                int reported = diagnostics.Count;
                (ImmutableEquatableArray<TypeRef> known, _) = ReadServiceTypes(implementation, name, attribute, syntax);
                diagnostics.RemoveRange(reported, diagnostics.Count - reported);
                KeyResult skippedKey = KeyReader.Read(attribute, syntax, compilation);
                AddError(source, implementationRef, skippedKey.ErrorId is null ? skippedKey.Key : KeyRef.Invalid(implementationRef), lifetime, known);
                return;
            }

            // The service types first: an invalid declaration still records the valid ones, so that a dependency on
            // them finds the error node and causes no other diagnostic
            (ImmutableEquatableArray<TypeRef> serviceTypes, bool validServiceTypes) = ReadServiceTypes(implementation, name, attribute, syntax, batch);
            KeyResult key = KeyReader.Read(attribute, syntax, compilation);
            if(key.ErrorId is { } keyError)
            {
                Report(keyError, key.ErrorNode, key.ErrorArguments ?? []);
            }

            (IMethodSymbol? constructor, string? constructorError) = SelectConstructor(implementation);
            if(constructor is null)
            {
                Report(Descriptors.ConstructorNotDetermined.Id, syntax, name, constructorError!);
            }

            bool validLifetime = CheckLifetime(lifetime, syntax);
            if(constructor is null || !validServiceTypes || key.ErrorId is not null || !validLifetime)
            {
                AddError(source, implementationRef, key.ErrorId is null ? key.Key : KeyRef.Invalid(implementationRef), lifetime, serviceTypes);
                return;
            }

            // A key on the constructor itself (SGIOC019), an invalid key of a parameter, or a required [ServiceKey]
            // parameter on a registration without a key (SGIOC023) skips the declaration
            if(SiteKeyReader.CheckMember(constructor.GetAttributes(), "constructor", syntax, compilation, cancellationToken) is { } memberError)
            {
                diagnostics.Add(memberError);
                AddError(source, implementationRef, key.Key, lifetime, serviceTypes);
                return;
            }

            (ImmutableEquatableArray<Dependency>? parameters, bool keyErrors) = ReadParameters(constructor, syntax);
            if(keyErrors)
            {
                AddError(source, implementationRef, key.Key, lifetime, serviceTypes);
                return;
            }

            if(parameters is null)
            {
                return;
            }

            // An invalid member (SGIOC016, SGIOC019, an invalid key) skips the declaration. A member with a type that the
            // model cannot represent skips it without a diagnostic
            InjectedMembers members = InjectedMemberReader.Read(implementation, syntax, compilation, cancellationToken);
            if(members.Unsupported)
            {
                return;
            }

            if(members.Errors.Count > 0)
            {
                diagnostics.AddRange(members.Errors);
                AddError(source, implementationRef, key.Key, lifetime, serviceTypes);
                return;
            }

            if(key.Key is null
                && parameters.Concat(members.Members.SelectMany(static m => m.Dependencies)).FirstOrDefault(static p => p is { KeyMode: SiteKeyMode.ServiceKey, Optional: OptionalMode.Required }) is { } serviceKey)
            {
                Report(Descriptors.ServiceKeyWithoutKey.Id, syntax, serviceKey.Name, KeyNames.Definition(source, null));
                AddError(source, implementationRef, key.Key, lifetime, serviceTypes);
                return;
            }

            // An invalid decorator skips the declaration. A decorator with a shape that is not supported skips it without a diagnostic
            List<(SitePosition, SyntaxReference?)> memberSites = [.. members.Sites];
            (ImmutableEquatableArray<Decorator>? decorators, bool decoratorErrors) = ReadDecorators(attribute, syntax, source, key.Key, memberSites);
            if(decoratorErrors)
            {
                AddError(source, implementationRef, key.Key, lifetime, serviceTypes);
                return;
            }

            if(decorators is null)
            {
                return;
            }

            Add(new RegistrationDeclaration(source, implementationRef, key.Key, (Lifetime)lifetime, serviceTypes, new SourceCreation(parameters, members.Members.ToImmutableEquatableArray()), DisposalOf(implementation), Decorators: decorators, Scope: scope, Tags: tags, HasConstraints: (open && implementation.TypeParameters.Any(HasConstraint)) || decorators.Any(static d => d.HasConstraints)) { TypeParameters = open ? WithUses(TypeParametersOf(implementation.TypeParameters, compilation), parameters.Concat(members.Members.SelectMany(static m => m.Dependencies)), compilation) : null }, syntax, constructor.Parameters, memberSites);
        }

        /// <summary>
        /// Reads the decorators (Annotations.spec, "Other checks"): each element has the checks of an implementation type
        /// (SGIOC003), its own constructor (SGIOC002) and injected members. The mapping to the service types needs the
        /// complete instance definition (see <see cref="Analysis.Definitions"/>).
        /// </summary>
        /// <param name="sites">Receives the dependency sites of the decorators.</param>
        /// <returns>
        /// The decorators, or <see langword="null"/> for a shape that the model cannot represent. Whether a decorator is
        /// invalid: its diagnostics are already reported.
        /// </returns>
        private (ImmutableEquatableArray<Decorator>? Decorators, bool Errors) ReadDecorators(AttributeData attribute, AttributeSyntax? syntax, DefinitionSource source, KeyRef? key, List<(SitePosition, SyntaxReference?)> sites)
        {
            TypedConstant argument = attribute.NamedArguments.FirstOrDefault(static a => a.Key == "Decorators").Value;
            if(argument.IsNull || argument.Kind != TypedConstantKind.Array)
            {
                return ([], false);
            }

            List<Decorator> decorators = [];
            bool errors = false;
            bool unsupported = false;
            for(int i = 0; i < argument.Values.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(argument.Values[i].Value is not ITypeSymbol type)
                {
                    continue;
                }

                // The compiler already reports an error type
                if(type.TypeKind == TypeKind.Error)
                {
                    errors = true;
                    continue;
                }

                SyntaxNode? elementSyntax = (SyntaxNode?)ElementSyntax(syntax, "Decorators", i) ?? syntax;
                string name = type.ToDisplayString();
                if(ImplementationError(type) is { } reason)
                {
                    Report(Descriptors.InvalidImplementationType.Id, elementSyntax, name, reason);
                    errors = true;
                    continue;
                }

                INamedTypeSymbol decorator = (INamedTypeSymbol)type;
                if(IsNestedOpenGeneric(decorator))
                {
                    Report(Descriptors.NestedOpenGeneric.Id, elementSyntax, name);
                    errors = true;
                    continue;
                }

                // An open generic decorator is read from the definition of the type: its dependencies are written in
                // terms of its own type parameters, and its identity is the unbound generic
                bool open = ContainsTypeParameter(decorator);
                if(open)
                {
                    decorator = decorator.OriginalDefinition;
                    name = decorator.ToDisplayString();
                }

                if(TypeRefFactory.Create(decorator, compilation) is not NamedTypeRef decoratorRef)
                {
                    unsupported = true;
                    continue;
                }

                // The sites of a decorator belong to its declaration: a closed decorator has the same ones
                NamedTypeRef closedRef = decoratorRef;
                decoratorRef = decoratorRef.Definition;

                (IMethodSymbol? constructor, string? constructorError) = SelectConstructor(decorator);
                if(constructor is null)
                {
                    Report(Descriptors.ConstructorNotDetermined.Id, elementSyntax, name, constructorError!);
                    errors = true;
                    continue;
                }

                if(SiteKeyReader.CheckMember(constructor.GetAttributes(), "constructor", syntax, compilation, cancellationToken) is { } memberError)
                {
                    diagnostics.Add(memberError);
                    errors = true;
                    continue;
                }

                (ImmutableEquatableArray<Dependency>? parameters, bool keyErrors) = ReadParameters(constructor, syntax);
                InjectedMembers members = InjectedMemberReader.Read(decorator, syntax, compilation, cancellationToken);
                diagnostics.AddRange(members.Errors);
                if(keyErrors || members.Errors.Count > 0)
                {
                    errors = true;
                    continue;
                }

                if(parameters is null || members.Unsupported)
                {
                    unsupported = true;
                    continue;
                }

                // The owner of a [ServiceKey] parameter of a decorator is the instance definition that it decorates
                if(key is null
                    && parameters.Concat(members.Members.SelectMany(static m => m.Dependencies)).FirstOrDefault(static p => p is { KeyMode: SiteKeyMode.ServiceKey, Optional: OptionalMode.Required }) is { } serviceKey)
                {
                    Report(Descriptors.ServiceKeyWithoutKey.Id, syntax, serviceKey.Name, KeyNames.Definition(source, null));
                    errors = true;
                    continue;
                }

                sites.AddRange(constructor.Parameters.Select((p, index) => (new SitePosition(-1, 0, index, decoratorRef), p.DeclaringSyntaxReferences.FirstOrDefault())));
                sites.AddRange(members.Sites.Select(s => (s.Position with { Decorator = decoratorRef }, s.Reference)));
                decorators.Add(new Decorator(
                    open ? decoratorRef : closedRef,
                    new SourceCreation(parameters, members.Members.ToImmutableEquatableArray()),
                    DisposalOf(decorator),
                    TypeParameters: open ? WithUses(TypeParametersOf(decorator.TypeParameters, compilation), parameters.Concat(members.Members.SelectMany(static m => m.Dependencies)), compilation) : null,
                    HasConstraints: open && decorator.TypeParameters.Any(HasConstraint)));
            }

            return (errors || unsupported ? null : decorators.ToImmutableEquatableArray(), errors);
        }

        /// <summary>
        /// Binds the operand of a <c>nameof()</c> argument (Annotations.spec, "How the generator reads <c>nameof()</c>").
        /// An argument that is not a direct <c>nameof()</c>, or that names no member of the right kind, is reported
        /// (SGIOC011), and so is a method group with more than one method (SGIOC010).
        /// </summary>
        /// <param name="argument">The argument.</param>
        /// <param name="name">The name of the argument in the message.</param>
        /// <param name="kind">The kind of member in the message.</param>
        /// <param name="isKind">Whether a symbol has the right kind.</param>
        /// <returns>The symbol, or <see langword="null"/> when it is reported.</returns>
        public ISymbol? ReadNameof(AttributeArgumentSyntax? argument, string name, string kind, Func<ISymbol, bool> isKind)
        {
            if(argument?.Expression is not InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" }, ArgumentList.Arguments: [ArgumentSyntax operand] } invocation)
            {
                Report(Descriptors.NameofTargetNotFound.Id, argument, name, kind);
                return null;
            }

            SemanticModel model = compilation.GetSemanticModel(invocation.SyntaxTree);

            // A method named "nameof" binds to a symbol. The operator does not
            SymbolInfo info = model.GetSymbolInfo(operand.Expression, cancellationToken);
            ISymbol[] candidates = info.Symbol is { } symbol ? [symbol] : [.. info.CandidateSymbols];
            if(model.GetSymbolInfo(invocation, cancellationToken).Symbol is not null || candidates.Length == 0 || !candidates.All(isKind))
            {
                Report(Descriptors.NameofTargetNotFound.Id, argument, name, kind);
                return null;
            }

            if(candidates.Length > 1)
            {
                Report(Descriptors.NameofOverloaded.Id, invocation, $"{candidates[0].ContainingType.ToDisplayString()}.{candidates[0].Name}");
                return null;
            }

            return candidates[0];
        }

        /// <summary>Reads one factory declaration. An invalid one is reported and skipped.</summary>
        /// <param name="method">The factory method.</param>
        /// <param name="lifetime">The lifetime value.</param>
        /// <param name="attribute">The attribute.</param>
        /// <param name="syntax">The attribute syntax, where the errors of the method are reported.</param>
        public void AddFactory(IMethodSymbol method, int lifetime, AttributeData attribute, AttributeSyntax? syntax)
        {
            tags = ReadTags(attribute);
            string? memberError = CheckMember(method, "a factory", syntax);

            // A method that is not ordinary and returns nothing (a finalizer, a set accessor) has no other check
            if(method is { MethodKind: not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation), ReturnsVoid: true })
            {
                return;
            }

            // A factory that returns Task<T> is an asynchronous factory of T: each rule of the return type applies to T
            // (Annotations.spec, "Service types of a factory")
            ITypeSymbol returnType = method.ReturnType;
            bool isAsync = false;
            if(TaskTypes.IsTaskOfResult(returnType))
            {
                returnType = ((INamedTypeSymbol)returnType).TypeArguments[0];
                isAsync = true;
            }

            // A generic method in an open generic type: the type parameters of both would have the same index in the
            // model. The member is reported already (SGIOC026). Its error node has a pattern in which each type
            // parameter is a different one: it matches each closed form of the return type
            if(method.IsGenericMethod && ContainsTypeParameter(method.ContainingType))
            {
                if(returnType is not ITypeParameterSymbol
                    && TypeRefFactory.Create(method.ContainingType, compilation) is NamedTypeRef open
                    && TypeRefFactory.Create(returnType, compilation) is { } returned)
                {
                    int next = 0;
                    AddError(new DefinitionSource(SourceKind.Factory, open, method.Name, [], method.Arity), open, KeyRef.Invalid(open), lifetime, [EachParameterDifferent(returned, ref next)]);
                }

                return;
            }

            if(returnType.TypeKind == TypeKind.Error
                || TypeRefFactory.Create(method.ContainingType, compilation) is not NamedTypeRef containing
                || SourceParameters(method) is not { } sourceParameters)
            {
                return;
            }

            DefinitionSource source = new(SourceKind.Factory, containing, method.Name, sourceParameters, method.Arity);
            string name = source.SortName;
            bool hasServiceTypes = HasServiceTypes(attribute);

            // The service type of a generic factory is always its return type, written in terms of the type parameters
            // of the method (Annotations.spec, "Service types of a factory"). ServiceTypes is an error and is not read
            bool genericError = false;
            if(method.IsGenericMethod && hasServiceTypes)
            {
                Report(Descriptors.GenericFactoryServiceTypes.Id, (SyntaxNode?)NamedArgumentSyntax(syntax, "ServiceTypes") ?? syntax, name);
                genericError = true;
            }

            KeyResult key = KeyReader.Read(attribute, syntax, compilation);
            if(key.ErrorId is { } keyError)
            {
                Report(keyError, key.ErrorNode, key.ErrorArguments ?? []);
            }

            KeyRef? keyRef = key.ErrorId is null ? key.Key : KeyRef.Invalid(containing);
            if(ReadSourceType(returnType, name, attribute, syntax, method.IsGenericMethod) is not ({ } serviceTypes, bool validServiceTypes, var returnTypeRef))
            {
                return;
            }

            // A demand for the return type must decide each type parameter of the method
            if(validServiceTypes && method.TypeParameters.FirstOrDefault(p => !Mentions(returnType, p)) is { } unused)
            {
                Report(Descriptors.InvalidServiceType.Id, syntax, returnType.ToDisplayString(), name, $"it does not use type parameter '{unused.Name}'");
                genericError = true;
            }

            bool validLifetime = CheckLifetime(lifetime, syntax);
            if(memberError is not null || !validServiceTypes || genericError || key.ErrorId is not null || !validLifetime)
            {
                AddError(source, containing, keyRef, lifetime, serviceTypes);
                return;
            }

            (ImmutableEquatableArray<Dependency>? parameters, bool keyErrors) = ReadParameters(method, syntax);
            if(keyErrors)
            {
                AddError(source, containing, keyRef, lifetime, serviceTypes);
                return;
            }

            if(parameters is null)
            {
                return;
            }

            if(keyRef is null && parameters.FirstOrDefault(static p => p is { KeyMode: SiteKeyMode.ServiceKey, Optional: OptionalMode.Required }) is { } serviceKey)
            {
                Report(Descriptors.ServiceKeyWithoutKey.Id, syntax, serviceKey.Name, KeyNames.Definition(source, null));
                AddError(source, containing, keyRef, lifetime, serviceTypes);
                return;
            }

            Add(new RegistrationDeclaration(source, returnTypeRef!, keyRef, (Lifetime)lifetime, serviceTypes, new SourceCreation(parameters, []), FactoryDisposalOf(returnType), Scope: scope, Tags: tags, HasConstraints: method.TypeParameters.Any(HasConstraint), IsAsyncFactory: isAsync) { TypeParameters = WithUses(TypeParametersOf(method.TypeParameters, compilation), parameters, compilation, returnTypeRef) }, syntax, method.Parameters);
        }

        /// <summary>Reads one instance declaration. An invalid one is reported and skipped. An instance is always a Singleton.</summary>
        /// <param name="member">The static field or property.</param>
        /// <param name="attribute">The attribute.</param>
        /// <param name="syntax">The attribute syntax, where the errors of the member are reported.</param>
        public void AddInstance(ISymbol member, AttributeData attribute, AttributeSyntax? syntax)
        {
            tags = ReadTags(attribute);
            ITypeSymbol? type = member switch
            {
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                _ => null,
            };
            string? memberError = CheckMember(member, "an instance", syntax);
            if(type is null || type.TypeKind == TypeKind.Error || TypeRefFactory.Create(member.ContainingType, compilation) is not NamedTypeRef containing)
            {
                return;
            }

            DefinitionSource source = new(SourceKind.Instance, containing, member.Name, []);
            KeyResult key = KeyReader.Read(attribute, syntax, compilation);
            if(key.ErrorId is { } keyError)
            {
                Report(keyError, key.ErrorNode, key.ErrorArguments ?? []);
            }

            KeyRef? keyRef = key.ErrorId is null ? key.Key : KeyRef.Invalid(containing);
            if(ReadSourceType(type, source.SortName, attribute, syntax) is not ({ } serviceTypes, bool validServiceTypes, var typeRef))
            {
                return;
            }

            if(memberError is not null || !validServiceTypes || key.ErrorId is not null)
            {
                AddError(source, containing, keyRef, (int)Lifetime.Singleton, serviceTypes);
                return;
            }

            // Neither output disposes the static object (Analysis.Model.spec, "Disposal kind")
            Add(new RegistrationDeclaration(source, typeRef!, keyRef, Lifetime.Singleton, serviceTypes, SourceCreation.Empty, Scope: scope, Tags: tags), syntax, []);
        }

        /// <summary>
        /// The checks of a factory or instance member (Annotations.spec, "Checks of a factory or instance member"). An
        /// invalid member (SGIOC026) still gives an error node with the service types that can be read, so that a
        /// dependency on it is not reported again (Diagnostics.spec, "Consequences"). A signature can use a file type only
        /// in a file type (CS9051), so the containing type also covers the types of the member.
        /// </summary>
        /// <returns>The reason of SGIOC026, which is already reported, or <see langword="null"/>.</returns>
        private string? CheckMember(ISymbol member, string kind, AttributeSyntax? syntax)
        {
            string? error = member is IMethodSymbol { MethodKind: not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation) } ? "it is not an ordinary method"
                : !member.IsStatic ? "it is not static"
                : ContainsTypeParameter(member.ContainingType) ? "its containing type is an open generic"
                : ContainsFileLocal(member.ContainingType) ? "it uses a file type"
                : member is IMethodSymbol { MethodKind: MethodKind.ExplicitInterfaceImplementation } or IPropertySymbol { ExplicitInterfaceImplementations.Length: > 0 } ? "it is an explicit interface implementation"
                : member is { ContainingType.TypeKind: TypeKind.Interface } and ({ IsAbstract: true } or { IsVirtual: true }) ? "it is a static abstract or static virtual interface member"

                // The generated code reads the instance. An interface member above cannot be fixed with a getter
                : member is IPropertySymbol { GetMethod: null } ? "it has no getter"
                : null;
            if(error is not null)
            {
                Report(Descriptors.InvalidFactoryOrInstance.Id, syntax, member.ToDisplayString(), kind, error);
            }

            return error;
        }

        /// <summary>
        /// Reads the service types of a factory or an instance from the type that the source gives (Annotations.spec,
        /// "Service types of a factory", "Service types of an instance"). The checks of that type apply also with
        /// <c>ServiceTypes</c>. Without <c>ServiceTypes</c> the type is the service type, with all the checks of a service type.
        /// </summary>
        /// <returns>
        /// The valid service types, whether all are valid, and the model of the type; or <see langword="null"/> for a type
        /// that the model cannot represent.
        /// </returns>
        private (ImmutableEquatableArray<TypeRef> ServiceTypes, bool Valid, TypeRef? Type)? ReadSourceType(ITypeSymbol type, string name, AttributeData attribute, AttributeSyntax? syntax, bool ignoreServiceTypes = false)
        {
            bool hasServiceTypes = !ignoreServiceTypes && HasServiceTypes(attribute);
            (ImmutableEquatableArray<TypeRef> serviceTypes, bool valid) = hasServiceTypes ? ReadServiceTypes(null, name, attribute, syntax) : ([], true);
            if(ReturnTypeError(type) is { } reason)
            {
                Report(Descriptors.InvalidServiceType.Id, syntax, type.ToDisplayString(), name, reason);
                return (serviceTypes, false, null);
            }

            if(TypeRefFactory.Create(type, compilation) is not { } typeRef)
            {
                return null;
            }

            if(hasServiceTypes)
            {
                return (serviceTypes, valid, typeRef);
            }

            if(ServiceTypeError(type) is { } error)
            {
                ReportServiceTypeError(error, syntax, type, name);
                return (serviceTypes, false, typeRef);
            }

            return ([typeRef], valid, typeRef);
        }

        private static bool HasServiceTypes(AttributeData attribute)
            => attribute.NamedArguments.FirstOrDefault(static a => a.Key == "ServiceTypes").Value is { IsNull: false, Kind: TypedConstantKind.Array, Values.Length: > 0 };

        /// <summary>Records a valid declaration with its merge site and the sites of its parameters.</summary>
        private void Add(RegistrationDeclaration declaration, AttributeSyntax? syntax, IEnumerable<IParameterSymbol> parameters, IEnumerable<(SitePosition, SyntaxReference?)>? members = null)
        {
            DefinitionSource source = declaration.Source;
            declarations.Add(declaration);
            if(syntax is not null)
            {
                sites.Add(new MergeSite(source, declaration.Key, KeyNames.Definition(source, declaration.Key), declaration.Lifetime, declaration.DecoratorList.Select(static d => d.Type).ToImmutableEquatableArray(), syntax.SyntaxTree.FilePath, syntax.Span, scope, tags));
            }

            // A site of another assembly is reported at the attribute, also when a project reference gives its syntax
            IEnumerable<(SitePosition, SyntaxReference?)> references = parameters
                .Select(static (p, i) => (new SitePosition(-1, 0, i), p.DeclaringSyntaxReferences.FirstOrDefault()))
                .Concat(members ?? []);
            foreach((SitePosition position, SyntaxReference? reference) in references)
            {
                if(reference is not null && compilation.ContainsSyntaxTree(reference.SyntaxTree))
                {
                    parameterSites.Add(new ParameterSite(source, position, true, reference.SyntaxTree.FilePath, reference.Span, scope));
                }
                else if(syntax is not null)
                {
                    parameterSites.Add(new ParameterSite(source, position, false, syntax.SyntaxTree.FilePath, syntax.Span, scope));
                }
            }
        }

        /// <summary>A type in which each occurrence of a type parameter is a type parameter of its own.</summary>
        private static TypeRef EachParameterDifferent(TypeRef type, ref int next)
        {
            switch(type)
            {
                case TypeParameterRef:
                    return new TypeParameterRef(next++);
                case ArrayTypeRef array:
                    return array with { Element = EachParameterDifferent(array.Element, ref next) };
                case NamedTypeRef { Arguments: { } arguments } named:
                    TypeRef[] renamed = new TypeRef[arguments.Length];
                    for(int i = 0; i < renamed.Length; i++)
                    {
                        renamed[i] = EachParameterDifferent(arguments[i], ref next);
                    }

                    return named with { Arguments = renamed.ToImmutableEquatableArray() };
                default:
                    return type;
            }
        }

        /// <summary>The parameters of a factory method for its identity, or <see langword="null"/> for a type that the model cannot represent.</summary>
        private ImmutableEquatableArray<SourceParameter>? SourceParameters(IMethodSymbol method)
        {
            List<SourceParameter> parameters = [];
            foreach(IParameterSymbol parameter in method.Parameters)
            {
                if(TypeRefFactory.Create(parameter.Type, compilation) is not { } type)
                {
                    return null;
                }

                parameters.Add(new SourceParameter(type, SourceParameter.PrefixOf(parameter.RefKind)));
            }

            return parameters.ToImmutableEquatableArray();
        }

        /// <summary>
        /// The checks of the return type of a factory that apply also when <c>ServiceTypes</c> is set (Annotations.spec,
        /// "Service types of a factory").
        /// </summary>
        private static string? ReturnTypeError(ITypeSymbol type)
        {
            if(type is IPointerTypeSymbol or IFunctionPointerTypeSymbol || type.SpecialType == SpecialType.System_Void)
            {
                return "it is a pointer or void";
            }

            // The return type of a generic factory: a pattern that is only a type parameter matches each demand
            if(type is ITypeParameterSymbol)
            {
                return "it is a type parameter";
            }

            if(TaskTypes.IsTask(type))
            {
                return "it is a Task without a result";
            }

            if(TaskTypes.IsValueTask(type))
            {
                return "ValueTask is not supported";
            }

            // Also KeyValuePair: only the generator creates it (Constitution, "Limits")
            if(type.IsValueType)
            {
                return "it is a value type";
            }

            return IsContainer(type) ? "it is a container class" : null;
        }

        private void ReportServiceTypeError((string Id, string? Reason) error, SyntaxNode? node, ITypeSymbol serviceType, string name)
        {
            if(error.Id == Descriptors.WrapperServiceType.Id)
            {
                Report(error.Id, node, serviceType.ToDisplayString());
            }
            else
            {
                Report(error.Id, node, serviceType.ToDisplayString(), name, error.Reason!);
            }
        }

        /// <summary>
        /// Records an invalid declaration. It skips the complete instance definition, also its valid declarations
        /// (Diagnostics.spec, "Consequences").
        /// </summary>
        private void AddError(DefinitionSource source, TypeRef instanceType, KeyRef? key, int lifetime, ImmutableEquatableArray<TypeRef> validServiceTypes)
            => declarations.Add(new RegistrationDeclaration(source, instanceType, key, lifetime is < 0 or > 2 ? Lifetime.Singleton : (Lifetime)lifetime, validServiceTypes, SourceCreation.Empty, IsError: true, Scope: scope, Tags: tags));

        /// <summary>
        /// Reports SGIOC027 for a lifetime that is not a value of <c>ServiceLifetime</c>. The lifetime is the last
        /// positional argument of each registration attribute.
        /// </summary>
        /// <returns>Whether the lifetime is valid.</returns>
        private bool CheckLifetime(int lifetime, AttributeSyntax? syntax)
        {
            if(lifetime is >= 0 and <= 2)
            {
                return true;
            }

            // IocRegisterBatchAttribute has the lifetime as a property
            SyntaxNode? argument = syntax?.ArgumentList?.Arguments.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "lifetime")
                ?? syntax?.ArgumentList?.Arguments.LastOrDefault(static a => a.NameEquals is null && a.NameColon is null)
                ?? NamedArgumentSyntax(syntax, "Lifetime");
            Report(Descriptors.UndefinedEnumValue.Id, argument ?? syntax, lifetime.ToString(System.Globalization.CultureInfo.InvariantCulture), "ServiceLifetime");
            return false;
        }

        /// <summary>The checks of the implementation type (Annotations.spec, "Checks of the implementation type").</summary>
        private static string? ImplementationError(ITypeSymbol type)
        {
            if(type is not INamedTypeSymbol { TypeKind: TypeKind.Class })
            {
                return "it is not a class";
            }

            if(type.IsStatic)
            {
                return "it is static";
            }

            if(type.IsAbstract)
            {
                return "it is abstract";
            }

            if(IsContainer(type))
            {
                return "it is a container class";
            }

            // Only a file type: the generated code cannot name it. Other accessibility errors are reported by the
            // compiler (Constitution, "Diagnostic policy").
            return ContainsFileLocal(type) ? "it uses a file type" : null;
        }

        /// <summary>Expands and checks the service types (Annotations.spec, "Expansion of service types").</summary>
        /// <param name="implementation">
        /// The implementation type, or <see langword="null"/> for a factory: its service types can only be concrete types.
        /// </param>
        /// <param name="batch">
        /// Whether the attribute is <c>IocRegisterBatchAttribute</c>: an implementation type that does not implement a
        /// service type is reported at the attribute (SGIOC008).
        /// </param>
        /// <returns>The valid service types, and whether all of them are valid.</returns>
        private (ImmutableEquatableArray<TypeRef> Types, bool Valid) ReadServiceTypes(INamedTypeSymbol? implementation, string name, AttributeData attribute, AttributeSyntax? syntax, bool batch = false)
        {
            TypedConstant argument = attribute.NamedArguments.FirstOrDefault(static a => a.Key == "ServiceTypes").Value;
            if(argument.IsNull || argument.Kind != TypedConstantKind.Array)
            {
                return ([], true);
            }

            List<TypeRef> serviceTypes = [];
            bool valid = true;
            for(int i = 0; i < argument.Values.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if(argument.Values[i].Value is not ITypeSymbol element)
                {
                    continue;
                }

                SyntaxNode? elementSyntax = (SyntaxNode?)ElementSyntax(syntax, "ServiceTypes", i) ?? syntax;
                bool unboundElement = element is INamedTypeSymbol { IsUnboundGenericType: true };
                if(unboundElement && IsNestedOpenGeneric((INamedTypeSymbol)element))
                {
                    Report(Descriptors.NestedOpenGeneric.Id, elementSyntax, element.ToDisplayString());
                    valid = false;
                    continue;
                }

                if(unboundElement && implementation is null)
                {
                    Report(Descriptors.InvalidServiceType.Id, elementSyntax, element.ToDisplayString(), name, "it is an unbound generic type");
                    valid = false;
                    continue;
                }

                // A concrete type cannot give the type arguments of an open implementation type
                bool open = implementation is { IsGenericType: true } && SymbolEqualityComparer.Default.Equals(implementation, implementation.OriginalDefinition);
                if(open && !unboundElement)
                {
                    Report(Descriptors.InvalidServiceType.Id, elementSyntax, element.ToDisplayString(), name, "the type arguments cannot come from a closed service type");
                    valid = false;
                    continue;
                }

                List<ITypeSymbol> expanded = unboundElement
                    ? [.. Supertypes(implementation!).Where(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, element.OriginalDefinition))]
                    : [element];
                if(expanded.Count == 0)
                {
                    if(batch)
                    {
                        Report(Descriptors.BatchServiceTypeNotImplemented.Id, syntax, name, element.ToDisplayString());
                    }
                    else
                    {
                        Report(Descriptors.InvalidServiceType.Id, elementSyntax, element.ToDisplayString(), name, "the implementation type has no base type or interface of this generic type");
                    }

                    valid = false;
                    continue;
                }

                foreach(ITypeSymbol serviceType in expanded)
                {
                    // A demand for the service type must decide each type parameter of an open implementation type
                    if(open && implementation!.TypeParameters.FirstOrDefault(p => !Mentions(serviceType, p)) is { } unused)
                    {
                        Report(Descriptors.InvalidServiceType.Id, elementSyntax, serviceType.ToDisplayString(), name, $"it does not use type parameter '{unused.Name}'");
                        valid = false;
                    }
                    else if(ServiceTypeError(serviceType) is { } error)
                    {
                        // The error of a concrete element is the same for each implementation type of a batch
                        if(!batch || unboundElement || reportedBatchElements.Add(i))
                        {
                            ReportServiceTypeError(error, elementSyntax, serviceType, name);
                        }

                        valid = false;
                    }
                    else if(batch && !unboundElement && serviceType.TypeKind != TypeKind.Error
                        && compilation.ClassifyCommonConversion(implementation!, serviceType) is not { IsImplicit: true, IsUserDefined: false })
                    {
                        // The other attributes leave this check to the cast in the generated code
                        Report(Descriptors.BatchServiceTypeNotImplemented.Id, syntax, name, serviceType.ToDisplayString());
                        valid = false;
                    }
                    else if(TypeRefFactory.Create(serviceType, compilation) is { } serviceRef)
                    {
                        serviceTypes.Add(serviceRef);
                    }
                    else
                    {
                        // An error type: the compiler already reports it
                        valid = false;
                    }
                }
            }

            return (serviceTypes.ToImmutableEquatableArray(), valid);
        }

        /// <summary>The checks of one service type after expansion.</summary>
        private static (string Id, string? Reason)? ServiceTypeError(ITypeSymbol type)
        {
            if(type is IPointerTypeSymbol or IFunctionPointerTypeSymbol || type.SpecialType == SpecialType.System_Void)
            {
                return (Descriptors.InvalidServiceType.Id, "it is a pointer or void");
            }

            // A wrapper first: KeyValuePair is a wrapper and also a value type
            if(WrapperTypes.IsWrapper(type))
            {
                return (Descriptors.WrapperServiceType.Id, null);
            }

            if(type.IsValueType)
            {
                return (Descriptors.InvalidServiceType.Id, "it is a value type");
            }

            if(IsContainer(type))
            {
                return (Descriptors.InvalidServiceType.Id, "it is a container class");
            }

            return BuiltInServices.IsBuiltIn(type) ? (Descriptors.InvalidServiceType.Id, "it is a built-in service") : null;
        }

        /// <summary>
        /// A container class is a built-in service of its own container and cannot be registered (Annotations.spec,
        /// "Checks of the implementation type").
        /// </summary>
        private static bool IsContainer(ITypeSymbol type)
            => type.GetAttributes().Any(static a => a.AttributeClass is { Name: "IocContainerAttribute" } c && c.ToDisplayString() == ContainerReader.Attribute);

        /// <summary>The constructor parameters, with the key of each one.</summary>
        /// <param name="constructor">The constructor.</param>
        /// <param name="syntax">The registration attribute, where a site from metadata is reported.</param>
        /// <returns>
        /// The parameters, or <see langword="null"/> when a parameter cannot take a generated argument. Whether a key of a
        /// parameter is invalid: its diagnostics are already reported.
        /// </returns>
        private (ImmutableEquatableArray<Dependency>? Parameters, bool KeyErrors) ReadParameters(IMethodSymbol constructor, AttributeSyntax? syntax)
        {
            List<Dependency> parameters = [];
            bool keyErrors = false;
            foreach(IParameterSymbol parameter in constructor.Parameters)
            {
                // A ref or out parameter gives a compile error in the generated code. The compiler reports it
                // (Constitution, "Diagnostic policy"). A type that the model cannot represent (a pointer) is skipped.
                int errors = diagnostics.Count;
                if(InjectedMemberReader.ReadParameter(parameter, syntax, compilation, diagnostics, cancellationToken) is not { } dependency)
                {
                    return (null, keyErrors);
                }

                if(diagnostics.Count > errors)
                {
                    keyErrors = true;
                    continue;
                }

                parameters.Add(dependency);
            }

            return (parameters.ToImmutableEquatableArray(), keyErrors);
        }

        /// <summary>Selects the constructor (Annotations.spec, "Constructor selection").</summary>
        /// <returns>The constructor, or the reason for SGIOC002.</returns>
        private (IMethodSymbol? Constructor, string? Error) SelectConstructor(INamedTypeSymbol type)
        {
            IMethodSymbol? marked = null;
            foreach(IMethodSymbol constructor in type.InstanceConstructors)
            {
                // A constructor of another assembly that a DLL reference does not give is not a candidate: the IDE
                // gives it, so the two builds would select different constructors
                if(!InjectedMemberReader.IsVisible(constructor, compilation))
                {
                    continue;
                }

                if(constructor.GetAttributes().Any(static a => a.AttributeClass is { Name: "IocInjectAttribute" or "ActivatorUtilitiesConstructorAttribute" } attributeClass
                    && attributeClass.ToDisplayString() is InjectAttribute or ActivatorUtilitiesConstructorAttribute))
                {
                    if(marked is not null)
                    {
                        return (null, "multiple marked constructors");
                    }

                    marked = constructor;
                }
            }

            if(marked is not null)
            {
                return (marked, null);
            }

            // A primary constructor is found from syntax, so only for a type of this compilation. The test is the assembly,
            // not the availability of syntax: a project reference in the IDE also gives syntax. An implicitly declared
            // constructor (the default constructor, the copy constructor of a record) has no syntax, so it never matches.
            if(SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
            {
                foreach(IMethodSymbol constructor in type.InstanceConstructors)
                {
                    if(constructor.DeclaringSyntaxReferences.Any(static r => r.GetSyntax() is TypeDeclarationSyntax))
                    {
                        return (constructor, null);
                    }
                }
            }

            IMethodSymbol[] publicConstructors = [.. type.InstanceConstructors.Where(static c => c.DeclaredAccessibility == Accessibility.Public)];
            return publicConstructors.Length switch
            {
                1 => (publicConstructors[0], null),
                0 => (null, "no public constructor"),
                _ => (null, "multiple public constructors and no primary constructor"),
            };
        }
    }

    /// <summary>
    /// The type itself, its base class chain, and all its interfaces. The type itself is included because writing the
    /// implementation type in <c>ServiceTypes</c> is not an error.
    /// </summary>
    private static IEnumerable<INamedTypeSymbol> Supertypes(INamedTypeSymbol type)
    {
        for(INamedTypeSymbol? baseType = type; baseType is not null; baseType = baseType.BaseType)
        {
            yield return baseType;
        }

        foreach(INamedTypeSymbol interfaceType in type.AllInterfaces)
        {
            yield return interfaceType;
        }
    }

    /// <summary>
    /// Whether a part of <paramref name="type"/> is a <c>file</c> type: the type, an outer type, a type argument, or the
    /// element of an array. Accessibility within the assembly does not cover <c>file</c> types.
    /// </summary>
    internal static bool ContainsFileLocal(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => ContainsFileLocal(array.ElementType),
        INamedTypeSymbol named => named.IsFileLocal
            || (named.ContainingType is { } outer && ContainsFileLocal(outer))
            || named.TypeArguments.Any(ContainsFileLocal),
        _ => false,
    };

    /// <summary>The syntax of the <c>implementationType</c> argument: by its name, or else the first positional argument.</summary>
    private static ExpressionSyntax? ImplementationTypeSyntax(AttributeSyntax? syntax)
    {
        SeparatedSyntaxList<AttributeArgumentSyntax> arguments = syntax?.ArgumentList?.Arguments ?? default;
        return (arguments.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "implementationType")
            ?? arguments.FirstOrDefault(static a => a.NameColon is null && a.NameEquals is null))?.Expression;
    }

    /// <summary>A constructor argument: by its name, or else the positional argument at <paramref name="position"/>.</summary>
    private static AttributeArgumentSyntax? ArgumentSyntax(AttributeSyntax? syntax, string name, int position)
    {
        SeparatedSyntaxList<AttributeArgumentSyntax> arguments = syntax?.ArgumentList?.Arguments ?? default;
        return arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == name)
            ?? arguments.Where(static a => a.NameColon is null && a.NameEquals is null).ElementAtOrDefault(position);
    }

    /// <summary>A named argument (<c>Name = value</c>), or <see langword="null"/>.</summary>
    private static AttributeArgumentSyntax? NamedArgumentSyntax(AttributeSyntax? syntax, string name)
        => syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name);

    /// <summary>
    /// The disposal kind of the object that a factory returns, decided from the return type for each interface
    /// (Analysis.Model.spec, "Disposal kind"): the type implements it, a sealed class does not, and any other type can.
    /// </summary>
    private static Disposal FactoryDisposalOf(ITypeSymbol returnType)
    {
        Disposal known = returnType is INamedTypeSymbol named ? DisposalOf(named) | DisposalOfInterface(named) : Disposal.None;
        // Another type (an interface, a class that is not sealed) can implement an interface that it does not show
        bool sealedClass = returnType is { TypeKind: TypeKind.Class, IsSealed: true };
        return sealedClass || known == (Disposal.Sync | Disposal.Async) ? known : known | Disposal.Runtime;
    }

    /// <summary>The disposal kind of the interface itself, when the type is <c>IDisposable</c> or <c>IAsyncDisposable</c>.</summary>
    private static Disposal DisposalOfInterface(INamedTypeSymbol type) => type.ToDisplayString() switch
    {
        "System.IDisposable" => Disposal.Sync,
        "System.IAsyncDisposable" => Disposal.Async,
        _ => Disposal.None,
    };

    /// <summary>
    /// The disposal kind of a type that is created with <c>new</c>: its run-time type is known, so the interfaces decide
    /// (Analysis.Model.spec, "Disposal kind").
    /// </summary>
    private static Disposal DisposalOf(INamedTypeSymbol type)
    {
        Disposal disposal = Disposal.None;
        foreach(INamedTypeSymbol interfaceType in type.AllInterfaces)
        {
            disposal |= interfaceType.ToDisplayString() switch
            {
                "System.IDisposable" => Disposal.Sync,
                "System.IAsyncDisposable" => Disposal.Async,
                _ => Disposal.None,
            };
        }

        return disposal;
    }

    /// <summary>
    /// The type parameters of an open registration and their constraints, in the order of C# syntax: the primary
    /// constraint, the type constraints in the order of the declaration (a class type constraint comes first),
    /// <c>new()</c>, and <c>allows ref struct</c>. The module output writes the where clauses in this order, and it sorts
    /// a copy for the module info (Module.Json.spec, "Write rules"). <c>unmanaged</c> implies <c>struct</c>, so it is not
    /// also <c>struct</c>.
    /// </summary>
    /// <param name="parameters">The type parameters of the implementation type or of the factory method.</param>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The type parameters, or <see langword="null"/> when there are none.</returns>
    internal static ImmutableEquatableArray<ModuleTypeParameter>? TypeParametersOf(ImmutableArray<ITypeParameterSymbol> parameters, Compilation compilation)
    {
        if(parameters.IsEmpty)
        {
            return null;
        }

        return parameters.Select(parameter =>
        {
            List<ModuleConstraint> constraints = [];
            if(parameter.HasReferenceTypeConstraint)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.Class));
            }

            if(parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.Struct));
            }

            if(parameter.HasUnmanagedTypeConstraint)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.Unmanaged));
            }

            if(parameter.HasNotNullConstraint)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.NotNull));
            }

            constraints.AddRange(parameter.ConstraintTypes
                .Select(t => TypeRefFactory.Create(t, compilation))
                .OfType<TypeRef>()
                .Select(static t => new ModuleConstraint(ConstraintKind.Type, t)));
            if(parameter.HasConstructorConstraint)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.New));
            }

            if(parameter.AllowsRefLikeType)
            {
                constraints.Add(new ModuleConstraint(ConstraintKind.AllowsRefStruct));
            }

            return new ModuleTypeParameter(parameter.Name, constraints.ToImmutableEquatableArray(), AnnotationOf(parameter, compilation));
        }).ToImmutableEquatableArray();
    }

    private const string AnnotationAttribute = "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute";

    /// <summary>
    /// The type parameters with the annotation that the generic entries need (Module.Output.spec, "Annotation of a type
    /// parameter"; ADR IocRewrite/0040). The entries write the types of the dependencies. A dependency can have a generic
    /// type whose type parameter has <c>DynamicallyAccessedMembersAttribute</c>, with a type parameter of the declaration
    /// as the type argument. The code of the declaration needs no annotation for it, but a generic method that writes the
    /// type does. So the type parameter of the declaration gets that annotation too.
    /// </summary>
    /// <param name="parameters">The type parameters with their own annotations, or <see langword="null"/>.</param>
    /// <param name="dependencies">The dependencies of the declaration.</param>
    /// <param name="compilation">The compilation.</param>
    /// <param name="returnType">The return type of a generic factory method, or <see langword="null"/>.</param>
    /// <returns>The type parameters.</returns>
    private static ImmutableEquatableArray<ModuleTypeParameter>? WithUses(ImmutableEquatableArray<ModuleTypeParameter>? parameters, IEnumerable<Dependency> dependencies, Compilation compilation, TypeRef? returnType = null)
    {
        if(parameters is null)
        {
            return null;
        }

        int[] members = new int[parameters.Length];
        foreach(Dependency dependency in dependencies)
        {
            AddUses(dependency.Type, members, compilation);
        }

        if(returnType is not null)
        {
            AddUses(returnType, members, compilation);
        }

        return members.All(static m => m == 0)
            ? parameters
            : parameters.Select((p, i) => p with { DynamicallyAccessedMembers = p.DynamicallyAccessedMembers | members[i] }).ToImmutableEquatableArray();
    }

    /// <summary>
    /// Adds the annotation of each type parameter of a generic type in <paramref name="type"/> that gets a type parameter
    /// of the declaration as its type argument. An annotation on <c>Nullable&lt;T&gt;</c> applies to <c>T</c>.
    /// <c>Lazy&lt;T&gt;</c> gives nothing: the generated code gives each <c>Lazy&lt;T&gt;</c> a factory, so it does not use
    /// the constructor that the annotation of <c>Lazy&lt;T&gt;</c> asks for.
    /// </summary>
    private static void AddUses(TypeRef type, int[] members, Compilation compilation)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                AddUses(array.Element, members, compilation);
                break;
            case NamedTypeRef { Arguments: { } arguments } named:
                List<ITypeParameterSymbol>? declared = null;
                for(int i = 0; i < arguments.Length; i++)
                {
                    TypeRef direct = arguments[i] is NamedTypeRef { MetadataName: "System.Nullable`1", Arguments: [TypeRef underlying] } ? underlying : arguments[i];
                    if(direct is TypeParameterRef parameter && parameter.Index < members.Length && named.MetadataName != "System.Lazy`1")
                    {
                        declared ??= TypeParametersOfDefinition(named.Definition, compilation);
                        if(i < declared.Count)
                        {
                            members[parameter.Index] |= AnnotationOf(declared[i], compilation);
                        }
                    }

                    AddUses(arguments[i], members, compilation);
                }

                break;
        }
    }

    // The type parameters of a generic type, flat: those of the outer types first, as the type arguments of a type reference
    private static List<ITypeParameterSymbol> TypeParametersOfDefinition(NamedTypeRef definition, Compilation compilation)
    {
        List<ITypeParameterSymbol> parameters = [];
        for(INamedTypeSymbol? level = TypeResolver.Resolve(compilation, definition); level is not null; level = level.ContainingType)
        {
            parameters.InsertRange(0, level.TypeParameters);
        }

        return parameters;
    }

    /// <summary>
    /// The value of the <c>DynamicallyAccessedMembersAttribute</c> on a type parameter, or 0 when it has none (ADR
    /// IocRewrite/0040). The trimmer finds the attribute by its namespace and its name, in any assembly. The value is
    /// also 0 when code of this compilation cannot write the attribute: a generic entry then cannot copy it.
    /// </summary>
    private static int AnnotationOf(ITypeParameterSymbol parameter, Compilation compilation)
    {
        foreach(AttributeData attribute in parameter.GetAttributes())
        {
            if(attribute.AttributeClass is { Name: "DynamicallyAccessedMembersAttribute" } attributeClass
                && attributeClass.ToDisplayString() == AnnotationAttribute
                && attribute.ConstructorArguments is [{ Value: int members }])
            {
                return compilation.GetTypeByMetadataName(AnnotationAttribute) is { } type && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) ? members : 0;
            }
        }

        return 0;
    }

    /// <summary>Whether a type parameter has a constraint that a type argument can fail (Analysis.Model.spec, "Check of generic constraints").</summary>
    private static bool HasConstraint(ITypeParameterSymbol parameter)
        => parameter.HasReferenceTypeConstraint || parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint || parameter.HasConstructorConstraint || parameter.ConstraintTypes.Length > 0;

    /// <summary>Whether <paramref name="parameter"/> occurs in <paramref name="type"/>.</summary>
    private static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol other => SymbolEqualityComparer.Default.Equals(other, parameter),
        IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(a => Mentions(a, parameter)) || (named.ContainingType is { } outer && Mentions(outer, parameter)),
        _ => false,
    };

    /// <summary>
    /// Whether a containing type of <paramref name="type"/> has type parameters that are not specified
    /// (Annotations.spec, "Checks of the implementation type").
    /// </summary>
    private static bool IsNestedOpenGeneric(INamedTypeSymbol type) => type.ContainingType is { } outer && ContainsTypeParameter(outer);

    private static bool ContainsTypeParameter(INamedTypeSymbol type)
    {
        for(INamedTypeSymbol? level = type; level is not null; level = level.ContainingType)
        {
            if(level.IsUnboundGenericType || level.TypeArguments.Any(static a => a is ITypeParameterSymbol))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The syntax of element <paramref name="index"/> of the array argument <paramref name="name"/>, or <see langword="null"/>.</summary>
    private static ExpressionSyntax? ElementSyntax(AttributeSyntax? syntax, string name, int index)
    {
        ExpressionSyntax? value = NamedArgumentSyntax(syntax, name)?.Expression;
        return value switch
        {
            CollectionExpressionSyntax collection when index < collection.Elements.Count => (collection.Elements[index] as ExpressionElementSyntax)?.Expression,
            ArrayCreationExpressionSyntax { Initializer: { } initializer } when index < initializer.Expressions.Count => initializer.Expressions[index],
            ImplicitArrayCreationExpressionSyntax creation when index < creation.Initializer.Expressions.Count => creation.Initializer.Expressions[index],
            _ => null,
        };
    }
}
