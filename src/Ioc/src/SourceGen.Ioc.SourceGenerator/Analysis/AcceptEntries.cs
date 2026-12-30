using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// Decides whether a composition root can close an open registration through an accept entry of a module
/// (Module.Output.spec, "Closing by the composition root"): the type arguments have one hidden type, a module of the view
/// gives an accept entry for it, and the generated code can write the constraints with the type parameter of the visitor.
/// </summary>
internal static class AcceptEntries
{
    /// <summary>Decides how the view closes a derived registration whose type arguments it cannot write.</summary>
    /// <param name="registration">The open registration.</param>
    /// <param name="closed">The derived registration, with the mapping of its decorators.</param>
    /// <param name="arguments">The type arguments of the closing.</param>
    /// <param name="assembly">The simple name of the assembly of the view.</param>
    /// <param name="visitors">The accept entries of the modules of the view, by their hidden type.</param>
    /// <param name="constraints">The check of generic constraints, which has the symbols, or <see langword="null"/>.</param>
    /// <param name="visitor">Receives the accept entry of the closing, or <see langword="null"/> when the view writes each type argument.</param>
    /// <returns>The message arguments of <c>SGIOC405</c>, or <see langword="null"/> when the view can close.</returns>
    public static UnwritableClosing? Decide(ClosedDefinition registration, ClosedDefinition closed, TypeRef[] arguments, string assembly, Dictionary<NamedTypeRef, ImportedVisitor> visitors, ConstraintCheck? constraints, out ImportedVisitor? visitor)
    {
        visitor = null;

        // The usual closing: the view writes each type argument
        if(arguments.All(a => Closing.IsWritableIn(a, assembly)) && closed.Decorators.All(d => d.Type.Arguments?.All(a => Closing.IsWritableIn(a, assembly)) != false))
        {
            return null;
        }

        List<NamedTypeRef> hidden = [];
        foreach(TypeRef argument in arguments)
        {
            Closing.CollectHiddenTypes(argument, Writable, hidden);
        }

        // The mapping of a generic decorator can give a type argument from the pattern of the open registration
        string? name = hidden.Count > 0 ? KeyNames.OpenName(KeyNames.Definition(registration)) : null;
        TypeRef? shown = arguments.FirstOrDefault(a => !Closing.IsWritableIn(a, assembly));
        foreach(Decorator decorator in closed.Decorators)
        {
            foreach(TypeRef argument in decorator.Type.Arguments ?? [])
            {
                Closing.CollectHiddenTypes(argument, Writable, hidden);
                if(name is null && hidden.Count > 0)
                {
                    name = DecoratorName(decorator);
                    shown = argument;
                }
            }
        }

        if(name is null || shown is null)
        {
            return null;
        }

        string argumentName = TypeNames.Display(shown);
        if(hidden.Count > 1)
        {
            return new UnwritableClosing(name, argumentName, $"the closing needs more than one hidden type: {string.Join(", ", hidden.Select(static h => $"'{TypeNames.Display(h)}'"))}");
        }

        if(!visitors.TryGetValue(hidden[0], out ImportedVisitor? accept) || accept.TypeParameters.Length != 1)
        {
            return new UnwritableClosing(name, argumentName, $"no module gives an accept entry for '{TypeNames.Display(hidden[0])}'");
        }

        string? reason = Unproven(registration.TypeParameters, arguments, accept, KeyNames.OpenName(KeyNames.Definition(registration.Source, null)));
        foreach(Decorator decorator in closed.Decorators)
        {
            if(reason is null
                && decorator.Type.Arguments is { } decoratorArguments
                && registration.Decorators.FirstOrDefault(d => d.Type.Equals(decorator.Type.Definition)) is { TypeParameters: { } parameters })
            {
                reason = Unproven(parameters, [.. decoratorArguments], accept, KeyNames.OpenName(decorator.Type.Definition.SortName));
            }
        }

        // A generic type that has the hidden type in a type argument has constraints of its own, for example Page<T>
        // where T : IEntity in IRepo<Page<Order>>
        if(reason is null && constraints is not null)
        {
            reason = arguments
                .Concat(closed.Decorators.SelectMany(static d => d.Type.Arguments ?? []))
                .Select(a => UnprovenInside(a, accept, constraints))
                .FirstOrDefault(static r => r is not null);
        }

        if(reason is not null)
        {
            return new UnwritableClosing(name, argumentName, reason);
        }

        visitor = accept;
        return null;

        bool Writable(NamedTypeRef node) => node.IsAccessible || node.Assembly == assembly || node.IsInternalsVisible;
    }

    private static string DecoratorName(Decorator decorator)
    {
        string name = KeyNames.OpenName(decorator.Type.Definition.SortName);
        return decorator.Creation is EntryCreation entry ? $"{name} [module {TypeNames.Display(entry.Module)}]" : name;
    }

    /// <summary>
    /// The first constraint that the generated code cannot write in a generic method with the constraints of the visitor
    /// interface (Module.Output.spec, "Closing by the composition root"), as the reason of <c>SGIOC405</c>.
    /// </summary>
    /// <param name="parameters">The type parameters of the open registration or of the generic decorator, or <see langword="null"/>.</param>
    /// <param name="arguments">Their type arguments.</param>
    /// <param name="accept">The accept entry of the hidden type.</param>
    /// <param name="declaration">The name of the declaration for the message.</param>
    /// <returns>The reason, or <see langword="null"/> when each constraint can be written.</returns>
    private static string? Unproven(ImmutableEquatableArray<ModuleTypeParameter>? parameters, TypeRef[] arguments, ImportedVisitor accept, string declaration)
    {
        if(parameters is null || parameters.Length != arguments.Length)
        {
            return null;
        }

        NamedTypeRef hidden = accept.Hidden;
        bool[] affected = [.. arguments.Select(a => Closing.Contains(a, hidden))];
        ConstraintKind[] given = [.. accept.TypeParameters[0].Constraints.Select(static c => c.Kind)];
        ImmutableEquatableArray<string> names = parameters.Select(static p => p.Name).ToImmutableEquatableArray();
        for(int i = 0; i < parameters.Length; i++)
        {
            foreach(ModuleConstraint constraint in parameters[i].Constraints)
            {
                if(constraint.Kind == ConstraintKind.Type)
                {
                    // The visitor interface has no type constraint, so the compiler cannot check one that needs the hidden type
                    if(affected[i] || Mentions(constraint.Type!, affected))
                    {
                        return Reason(TypeNames.Display(constraint.Type!, names), i);
                    }

                    continue;
                }

                if(!affected[i])
                {
                    continue;
                }

                // unmanaged includes struct, and struct includes new()
                bool givenStruct = given.Contains(ConstraintKind.Struct) || given.Contains(ConstraintKind.Unmanaged);
                bool fits = arguments[i].Equals(hidden)
                    ? constraint.Kind switch
                    {
                        ConstraintKind.Class => given.Contains(ConstraintKind.Class),
                        ConstraintKind.Struct => givenStruct,
                        ConstraintKind.Unmanaged => given.Contains(ConstraintKind.Unmanaged),
                        ConstraintKind.New => givenStruct || given.Contains(ConstraintKind.New),
                        _ => true,
                    }
                    // The hidden type is in a larger type: the outer type decides class and struct
                    : constraint.Kind switch
                    {
                        ConstraintKind.Class => arguments[i] is ArrayTypeRef or NamedTypeRef { IsValueType: false },
                        ConstraintKind.Struct => arguments[i] is NamedTypeRef { IsValueType: true, MetadataName: not "System.Nullable`1" },
                        ConstraintKind.Unmanaged or ConstraintKind.New => false,
                        _ => true,
                    };
                if(!fits)
                {
                    return Reason(constraint.Kind switch
                    {
                        ConstraintKind.Class => "class",
                        ConstraintKind.Struct => "struct",
                        ConstraintKind.Unmanaged => "unmanaged",
                        _ => "new()",
                    }, i);
                }
            }
        }

        return null;

        string Reason(string constraint, int parameter)
            => $"the accept entry of '{TypeNames.Display(hidden)}' does not give the constraint '{constraint}' of '{names[parameter]}' in '{declaration}'";
    }

    /// <summary>
    /// The first constraint of a generic type inside a type argument that the generated code cannot write: the type has
    /// the hidden type in one of its own type arguments.
    /// </summary>
    private static string? UnprovenInside(TypeRef type, ImportedVisitor accept, ConstraintCheck constraints)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                return UnprovenInside(array.Element, accept, constraints);
            case NamedTypeRef { Arguments: { } arguments } named when !named.Equals(accept.Hidden) && Closing.Contains(named, accept.Hidden):
                return Unproven(constraints.TypeParametersOf(named.Definition), [.. arguments], accept, KeyNames.OpenName(named.Definition.SortName))
                    ?? arguments.Select(a => UnprovenInside(a, accept, constraints)).FirstOrDefault(static r => r is not null);
            default:
                return null;
        }
    }

    private static bool Mentions(TypeRef type, bool[] affected) => type switch
    {
        TypeParameterRef parameter => parameter.Index < affected.Length && affected[parameter.Index],
        ArrayTypeRef array => Mentions(array.Element, affected),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(a => Mentions(a, affected)),
        _ => false,
    };
}
