using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Parse;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// Merges declarations into closed definitions, maps their decorators and orders them (Analysis.Model.spec, "Merging",
/// "Mapping at the definition level" and "Ordering").
/// </summary>
internal static class Definitions
{
    /// <summary>Merges the declarations that have the same identity and sorts the result.</summary>
    /// <param name="declarations">The declarations of one registration scope.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The closed definitions in their ordering.</returns>
    public static ImmutableEquatableArray<ClosedDefinition> Merge(IEnumerable<RegistrationDeclaration> declarations, CancellationToken cancellationToken)
    {
        List<ClosedDefinition> definitions = [];
        foreach(IGrouping<(DefinitionSource, KeyRef?), RegistrationDeclaration> group in declarations.GroupBy(static d => (d.Source, d.Key)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegistrationDeclaration first = group.First();

            // An invalid declaration, a merge with other settings (SGIOC001, see CheckMerge), or an invalid mapping of a
            // decorator (SGIOC012, SGIOC013, SGIOC015) skips the complete definition. The error nodes of the dependency
            // graph come with the container.
            if(!Agrees(group)
                || MapDecorators(first, ServiceTypes(group), null) is not { } decorators)
            {
                continue;
            }

            definitions.Add(new ClosedDefinition(first.Source, first.InstanceType, first.Key, first.Lifetime, ServiceTypes(group), first.ConstructorParameters, first.Members, first.Disposal, decorators, first.Tags));
        }

        return definitions
            .OrderBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal)
            .ToImmutableEquatableArray();
    }

    /// <summary>
    /// Reports SGIOC001 on each attribute of a definition whose declarations do not agree, and the problems of the
    /// mapping of its decorators (SGIOC012, SGIOC013, SGIOC015) on each attribute of a definition that agrees.
    /// </summary>
    /// <param name="sites">The sites of the valid declarations, of each registration scope.</param>
    /// <param name="declarations">The declarations, of each registration scope.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<DiagnosticInfo> CheckMerge(IEnumerable<MergeSite> sites, IEnumerable<RegistrationDeclaration> declarations)
    {
        // The declarations of two registration scopes never merge
        ILookup<(NamedTypeRef?, DefinitionSource, KeyRef?), RegistrationDeclaration> declared = declarations.ToLookup(static d => (d.Scope, d.Source, d.Key));
        foreach(IGrouping<(NamedTypeRef?, DefinitionSource, KeyRef?), MergeSite> group in sites.GroupBy(static s => (s.Scope, s.Source, s.Key)))
        {
            MergeSite first = group.First();
            string? different = group.Any(s => s.Lifetime != first.Lifetime) ? "Lifetime"
                : group.Any(s => !s.Decorators.Equals(first.Decorators)) ? "Decorators"
                : group.Any(s => !(s.Tags ?? []).Equals(first.Tags ?? [])) ? "Tags"
                : null;
            List<(string Id, string[] Arguments)> problems = [];
            if(different is not null)
            {
                problems.Add((Descriptors.InconsistentRegistration.Id, [first.Name, different]));
            }
            else if(declared[group.Key].ToList() is { Count: > 0 } all && Agrees(all))
            {
                MapDecorators(all[0], ServiceTypes(all), problems);
            }

            foreach(MergeSite site in group)
            {
                foreach((string id, string[] arguments) in problems)
                {
                    yield return new DiagnosticInfo(id, arguments.ToImmutableEquatableArray(), site.FilePath, site.Span);
                }
            }
        }
    }

    /// <summary>Whether the declarations of one identity are all valid and have the same settings.</summary>
    private static bool Agrees(IEnumerable<RegistrationDeclaration> group)
    {
        RegistrationDeclaration first = group.First();
        return group.All(d => !d.IsError && d.Lifetime == first.Lifetime && d.DecoratorList.Equals(first.DecoratorList) && d.TagList.Equals(first.TagList));
    }

    /// <summary>The service types after merging: an implementation type is always a service type of its own, and it comes first.</summary>
    private static ImmutableEquatableArray<TypeRef> ServiceTypes(IEnumerable<RegistrationDeclaration> group)
    {
        RegistrationDeclaration first = group.First();
        bool implementation = first.Source.Kind == SourceKind.Implementation;
        IEnumerable<TypeRef> others = group
            .SelectMany(static d => d.ServiceTypes)
            .Where(t => !implementation || !t.Equals(first.InstanceType))
            .Distinct()
            .OrderBy(static t => t.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal);
        return implementation ? [first.InstanceType, .. others] : [.. others];
    }

    /// <summary>
    /// Decides for each decorator the service types that it applies to and its inner parameter (Analysis.Model.spec,
    /// "Mapping at the definition level"). A parameter with a key or with <c>[ServiceKey]</c> cannot be the inner
    /// parameter. For the others only the type counts.
    /// </summary>
    /// <param name="declaration">A declaration of the instance definition.</param>
    /// <param name="serviceTypes">The service types after merging, the implementation type first.</param>
    /// <param name="problems">Receives the diagnostics, or <see langword="null"/>.</param>
    /// <returns>The decorators with their mapping, or <see langword="null"/> when a decorator is invalid.</returns>
    private static ImmutableEquatableArray<Decorator>? MapDecorators(RegistrationDeclaration declaration, ImmutableEquatableArray<TypeRef> serviceTypes, List<(string Id, string[] Arguments)>? problems)
    {
        ImmutableEquatableArray<Decorator> decorators = declaration.DecoratorList;
        if(decorators.Length == 0)
        {
            return decorators;
        }

        string name = KeyNames.Definition(declaration.Source, declaration.Key);
        if(serviceTypes.Length < 2)
        {
            problems?.Add((Descriptors.DecoratorsWithoutServiceType.Id, [name]));
            return null;
        }

        bool valid = true;
        List<Decorator> mapped = [];
        foreach(Decorator decorator in decorators)
        {
            // The implementation type itself, at index 0, has no decorator chain
            int[] inner = [.. serviceTypes.Select(static _ => -1)];
            bool ambiguous = false;
            for(int s = 1; s < serviceTypes.Length; s++)
            {
                int[] matches = [.. Enumerable.Range(0, decorator.ConstructorParameters.Length)
                    .Where(p => decorator.ConstructorParameters[p] is { KeyMode: SiteKeyMode.None or SiteKeyMode.Inherit } parameter && parameter.Type.Equals(serviceTypes[s]))];
                if(matches.Length > 1)
                {
                    problems?.Add((Descriptors.DecoratorMultipleInner.Id, [TypeNames.Display(decorator.Type), TypeNames.Display(serviceTypes[s])]));
                    ambiguous = true;
                }
                else if(matches.Length == 1)
                {
                    inner[s] = matches[0];
                }
            }

            if(ambiguous)
            {
                valid = false;
                continue;
            }

            int[] applied = [.. inner.Where(static p => p >= 0).Distinct()];
            if(applied.Length == 0)
            {
                problems?.Add((Descriptors.DecoratorAppliesToNothing.Id, [TypeNames.Display(decorator.Type), name]));
                valid = false;
                continue;
            }

            // A parameter that is the inner parameter on each service type that the decorator applies to is never a
            // dependency. With two different inner parameters, each one is an ordinary dependency on the other chain
            ImmutableEquatableArray<Dependency> parameters = applied.Length == 1
                ? decorator.ConstructorParameters.Select((p, i) => i == applied[0] ? p with { KeyMode = SiteKeyMode.Inner } : p).ToImmutableEquatableArray()
                : decorator.ConstructorParameters;
            mapped.Add(new Decorator(decorator.Type, parameters, decorator.Members, decorator.Disposal, inner.ToImmutableEquatableArray()));
        }

        return valid ? mapped.ToImmutableEquatableArray() : null;
    }
}
