using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// Decides whether a composition root can close an open registration through an accept entry of a module
/// (Module.Output.spec, "Closing by the composition root"): an accept entry of the view gives each hidden type of the
/// type arguments, and the constraints fit when the type parameters of the visitor interface are in the place of the
/// hidden types.
/// </summary>
internal static class AcceptEntries
{
    /// <summary>Decides how the view closes a derived registration whose type arguments it cannot write.</summary>
    /// <param name="registration">The open registration.</param>
    /// <param name="closed">The derived registration, with the mapping of its decorators.</param>
    /// <param name="arguments">The type arguments of the closing.</param>
    /// <param name="assembly">The simple name of the assembly of the view.</param>
    /// <param name="visitors">The accept entries of the modules of the view.</param>
    /// <param name="constraints">The check of generic constraints, which has the symbols, or <see langword="null"/>.</param>
    /// <param name="provers">
    /// The check of each accept entry that closing used before: its hidden types are the type parameters of the visitor
    /// interface. <see langword="null"/> for an accept entry whose visitor interface the compilation does not have.
    /// </param>
    /// <param name="visitor">Receives the accept entry of the closing, or <see langword="null"/> when the view writes each type argument.</param>
    /// <returns>The message arguments of <c>SGIOC405</c>, or <see langword="null"/> when the view can close.</returns>
    public static UnwritableClosing? Decide(
        ClosedDefinition registration,
        ClosedDefinition closed,
        TypeRef[] arguments,
        string assembly,
        ImmutableEquatableArray<ImportedVisitor> visitors,
        ConstraintCheck? constraints,
        Dictionary<ImportedVisitor, ConstraintCheck?> provers,
        out ImportedVisitor? visitor)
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

        // The accept entry with the fewest hidden types that gives each one of the closing. The import stage gives the
        // accept entries by the number of their hidden types, then by the sort keys of those types
        string argumentName = TypeNames.Display(shown);
        ImportedVisitor? accept = visitors.FirstOrDefault(v => v.TypeParameters.Length == v.Types.Length && hidden.All(v.Types.Contains));
        if(accept is null)
        {
            return new UnwritableClosing(name, argumentName, $"no module gives an accept entry for {Names(hidden)}");
        }

        // The composition root cannot implement a visitor interface whose constraint is a type that it does not reference
        if(accept.Missing is { } missing)
        {
            return new UnwritableClosing(name, argumentName, $"the accept entry of {Names(accept.Types)} needs '{TypeNames.Display(missing)}' from assembly '{missing.Assembly}', which is not referenced");
        }

        if(constraints is not null)
        {
            if(!provers.TryGetValue(accept, out ConstraintCheck? prover))
            {
                provers[accept] = prover = constraints.ForVisitor(accept);
            }

            // Without the visitor interface, the compiler reports an error in the generated code
            List<Position> positions = Positions(constraints, registration, closed, arguments, accept);
            if((prover is null ? null : Unproven(prover, positions, accept)) is { } reason)
            {
                return new UnwritableClosing(name, argumentName, reason);
            }

            if(Unannotated(positions, accept) is { } annotation)
            {
                return new UnwritableClosing(name, argumentName, annotation);
            }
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

    private static string Names(IEnumerable<NamedTypeRef> types) => string.Join(", ", types.Select(static t => $"'{TypeNames.Display(t)}'"));

    /// <summary>
    /// A list of type parameters that gets type arguments of the closing (Module.Output.spec, "Closing by the composition
    /// root"): the one of the open registration, of a generic decorator, or of a generic type that has a hidden type in
    /// a type argument.
    /// </summary>
    /// <param name="Parameters">The type parameters, or <see langword="null"/> when the compilation does not have the declaration.</param>
    /// <param name="Arguments">The type arguments, in the order of the type parameters.</param>
    /// <param name="Declaration">The name of the declaration, for the message.</param>
    private readonly record struct Position(ImmutableEquatableArray<ModuleTypeParameter>? Parameters, TypeRef[] Arguments, string Declaration);

    private static List<Position> Positions(ConstraintCheck symbols, ClosedDefinition registration, ClosedDefinition closed, TypeRef[] arguments, ImportedVisitor accept)
    {
        List<Position> positions = [new(registration.TypeParameters, arguments, KeyNames.OpenName(KeyNames.Definition(registration.Source, null)))];
        foreach(Decorator decorator in closed.Decorators)
        {
            if(decorator.Type.Arguments is { } decoratorArguments
                && registration.Decorators.FirstOrDefault(d => d.Type.Equals(decorator.Type.Definition)) is { TypeParameters: { } parameters })
            {
                positions.Add(new(parameters, [.. decoratorArguments], KeyNames.OpenName(decorator.Type.Definition.SortName)));
            }
        }

        // A generic type that has a hidden type in a type argument has type parameters of its own, for example Page<T>
        // where T : IEntity in IRepo<Page<Order>>
        foreach(TypeRef argument in arguments.Concat(closed.Decorators.SelectMany(static d => d.Type.Arguments ?? [])))
        {
            AddInside(positions, argument, accept, symbols);
        }

        return positions;
    }

    private static void AddInside(List<Position> positions, TypeRef type, ImportedVisitor accept, ConstraintCheck symbols)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                AddInside(positions, array.Element, accept, symbols);
                break;
            case NamedTypeRef { Arguments: { } arguments } named when !accept.Types.Contains(named) && accept.IsIn(named):
                positions.Add(new(symbols.TypeParametersOf(named.Definition), [.. arguments], KeyNames.OpenName(named.Definition.SortName)));
                foreach(TypeRef argument in arguments)
                {
                    AddInside(positions, argument, accept, symbols);
                }

                break;
        }
    }

    /// <summary>
    /// The first constraint that does not fit in a generic method with the constraints of the visitor interface
    /// (Module.Output.spec, "Closing by the composition root"), as the reason of <c>SGIOC405</c>.
    /// </summary>
    private static string? Unproven(ConstraintCheck prover, List<Position> positions, ImportedVisitor accept)
    {
        foreach(Position position in positions)
        {
            if(prover.Unfit(position.Parameters, position.Arguments) is { } found)
            {
                return $"the accept entry of {Names(accept.Types)} does not give the constraint '{found.Constraint}' of '{found.Parameter}' in '{position.Declaration}'";
            }
        }

        return null;
    }

    /// <summary>
    /// The first type parameter with <c>DynamicallyAccessedMembersAttribute</c> whose type argument does not give the
    /// members in a generic method of the closing entry (Module.Output.spec, "Closing by the composition root"; ADR
    /// IocRewrite/0040), as the reason of <c>SGIOC405</c>. The generic method would cause a trim warning, and the trimmer
    /// would not keep the members of the hidden type.
    /// </summary>
    private static string? Unannotated(List<Position> positions, ImportedVisitor accept)
    {
        foreach(Position position in positions)
        {
            if(position.Parameters is not { } parameters || parameters.Length != position.Arguments.Length)
            {
                continue;
            }

            for(int i = 0; i < parameters.Length; i++)
            {
                if((parameters[i].DynamicallyAccessedMembers & ~Given(position.Arguments[i], accept)) != 0)
                {
                    return $"the accept entry of {Names(accept.Types)} does not give the 'DynamicallyAccessedMembers' annotation of '{parameters[i].Name}' in '{position.Declaration}'";
                }
            }
        }

        return null;
    }

    private const int PublicParameterlessConstructor = 1;

    /// <summary>
    /// The members that a type argument gives to the trimmer in a generic method of the closing entry, as a value of
    /// <c>DynamicallyAccessedMemberTypes</c>. A type that is not a type parameter gives all members: the trimmer knows
    /// it, also when a type argument of it is a type parameter. The type parameter of a hidden type gives only the public
    /// parameterless constructor, when it has <c>new()</c>, <c>struct</c> or <c>unmanaged</c>. An annotation on
    /// <c>Nullable&lt;T&gt;</c> applies to <c>T</c>, and no constraint gives a member there (tested, see the ADR).
    /// </summary>
    private static int Given(TypeRef argument, ImportedVisitor accept)
    {
        if(argument is NamedTypeRef { MetadataName: "System.Nullable`1", Arguments: [NamedTypeRef underlying] } && accept.Types.Contains(underlying))
        {
            return 0;
        }

        for(int i = 0; i < accept.Types.Length; i++)
        {
            if(accept.Types[i].Equals(argument))
            {
                return accept.TypeParameters[i].Constraints.Any(static c => c.Kind is ConstraintKind.New or ConstraintKind.Struct or ConstraintKind.Unmanaged) ? PublicParameterlessConstructor : 0;
            }
        }

        return -1;
    }
}
