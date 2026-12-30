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
            if(prover is not null && Unproven(prover, registration, closed, arguments, accept) is { } reason)
            {
                return new UnwritableClosing(name, argumentName, reason);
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
    /// The first constraint that does not fit in a generic method with the constraints of the visitor interface
    /// (Module.Output.spec, "Closing by the composition root"), as the reason of <c>SGIOC405</c>: a constraint of the
    /// open registration, of a generic decorator, or of a generic type that has a hidden type in a type argument.
    /// </summary>
    private static string? Unproven(ConstraintCheck prover, ClosedDefinition registration, ClosedDefinition closed, TypeRef[] arguments, ImportedVisitor accept)
    {
        if(Reason(prover.Unfit(registration.TypeParameters, arguments), KeyNames.OpenName(KeyNames.Definition(registration.Source, null)), accept) is { } own)
        {
            return own;
        }

        foreach(Decorator decorator in closed.Decorators)
        {
            if(decorator.Type.Arguments is { } decoratorArguments
                && registration.Decorators.FirstOrDefault(d => d.Type.Equals(decorator.Type.Definition)) is { TypeParameters: { } parameters }
                && Reason(prover.Unfit(parameters, [.. decoratorArguments]), KeyNames.OpenName(decorator.Type.Definition.SortName), accept) is { } layer)
            {
                return layer;
            }
        }

        // A generic type that has a hidden type in a type argument has constraints of its own, for example Page<T>
        // where T : IEntity in IRepo<Page<Order>>
        return arguments
            .Concat(closed.Decorators.SelectMany(static d => d.Type.Arguments ?? []))
            .Select(a => Inside(a, accept, prover))
            .FirstOrDefault(static r => r is not null);
    }

    private static string? Inside(TypeRef type, ImportedVisitor accept, ConstraintCheck prover) => type switch
    {
        ArrayTypeRef array => Inside(array.Element, accept, prover),
        NamedTypeRef { Arguments: { } arguments } named when !accept.Types.Contains(named) && accept.IsIn(named)
            => Reason(prover.Unfit(prover.TypeParametersOf(named.Definition), [.. arguments]), KeyNames.OpenName(named.Definition.SortName), accept)
                ?? arguments.Select(a => Inside(a, accept, prover)).FirstOrDefault(static r => r is not null),
        _ => null,
    };

    private static string? Reason((string Parameter, string Constraint)? unfit, string declaration, ImportedVisitor accept)
        => unfit is { } found ? $"the accept entry of {Names(accept.Types)} does not give the constraint '{found.Constraint}' of '{found.Parameter}' in '{declaration}'" : null;
}
