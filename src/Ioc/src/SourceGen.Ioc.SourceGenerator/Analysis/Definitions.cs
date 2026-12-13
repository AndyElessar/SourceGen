using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Parse;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// Merges declarations into instance definitions, checks and maps their decorators, and orders them
/// (Analysis.Model.spec, "Merging", "Decorators" and "Ordering").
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

            // An invalid declaration, a merge with other settings (SGIOC001, see CheckMerge), or an invalid decorator
            // (SGIOC012 to SGIOC015) skips the complete definition. The error nodes of the dependency graph come with
            // the container. The decorators get their mapping when the definition is closed (see MapDecorators).
            if(!Agrees(group) || !CheckDecorators(first, ServiceTypes(group), null))
            {
                continue;
            }

            definitions.Add(new ClosedDefinition(first.Source, first.InstanceType, first.Key, first.Lifetime, ServiceTypes(group), first.Creation, first.Disposal, first.DecoratorList, first.Tags, IsAsyncFactory: first.IsAsyncFactory) { TypeParameters = first.TypeParameters });
        }

        return Order(definitions);
    }

    /// <summary>The demands in a stable order, so that a resolve call or an attribute that moves to another file changes nothing.</summary>
    /// <param name="demands">The demands.</param>
    /// <returns>The demands without repetitions, by the canonical string of the type and then of the key.</returns>
    public static ImmutableEquatableArray<Demand> OrderDemands(IEnumerable<Demand> demands)
        => demands
            .Distinct()
            .OrderBy(static d => d.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ToImmutableEquatableArray();

    /// <summary>
    /// Sorts instance definitions (Analysis.Model.spec, "Ordering"): the derived registrations first. Before closing,
    /// only an imported module gives derived registrations (Module.Output.spec, "Closing entry"). Whether a definition
    /// comes from this assembly or from an imported module does not count.
    /// </summary>
    /// <param name="definitions">The definitions.</param>
    /// <returns>The definitions in their ordering.</returns>
    public static ImmutableEquatableArray<ClosedDefinition> Order(IEnumerable<ClosedDefinition> definitions)
        => definitions
            .OrderBy(static d => d.IsDerived ? 0 : 1)
            .ThenBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal)
            .ToImmutableEquatableArray();

    /// <summary>
    /// Reports SGIOC001 on each attribute of a definition whose declarations do not agree, and the problems of its
    /// decorators (SGIOC012 to SGIOC015) on each attribute of a definition that agrees.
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
                CheckDecorators(all[0], ServiceTypes(all), problems);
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
    /// Checks the decorators of an instance definition (Analysis.Model.spec, "Checks at the definition level"): each
    /// one must be able to apply to a service type (SGIOC012), with one inner parameter for each closed service type
    /// (SGIOC013) that mentions each type parameter of the decorator (SGIOC014). A parameter with a key, with
    /// <c>[ServiceKey]</c>, or of a type parameter of the decorator cannot be the inner parameter. For the others only
    /// the type counts.
    /// </summary>
    /// <param name="declaration">A declaration of the instance definition.</param>
    /// <param name="serviceTypes">The service types after merging, the implementation type first.</param>
    /// <param name="problems">Receives the diagnostics, or <see langword="null"/>.</param>
    /// <returns>Whether each decorator is valid.</returns>
    private static bool CheckDecorators(RegistrationDeclaration declaration, ImmutableEquatableArray<TypeRef> serviceTypes, List<(string Id, string[] Arguments)>? problems)
    {
        ImmutableEquatableArray<Decorator> decorators = declaration.DecoratorList;
        if(decorators.Length == 0)
        {
            return true;
        }

        string name = KeyNames.Definition(declaration.Source, declaration.Key);
        if(serviceTypes.Length < 2)
        {
            problems?.Add((Descriptors.DecoratorsWithoutServiceType.Id, [name]));
            return false;
        }

        // The type parameters of the decorator come after the ones of the instance definition, so that one substitution
        // holds both. A second copy of them, for the test of two parameters, comes after that
        int own = serviceTypes.Max(Closing.Arity);
        bool valid = true;
        foreach(Decorator decorator in decorators)
        {
            ImmutableEquatableArray<string> names = decorator.TypeParameters?.Select(static p => p.Name).ToImmutableEquatableArray() ?? [];
            string display = names.Length == 0 ? TypeNames.Display(decorator.Type) : $"{TypeNames.Display(decorator.Type)}<{string.Join(", ", names)}>";
            bool applies = false;
            bool invalid = false;

            // The implementation type itself, at index 0, has no decorator chain
            for(int s = 1; s < serviceTypes.Length; s++)
            {
                TypeRef service = serviceTypes[s];
                int[] candidates = [.. InnerCandidates(decorator, service, own)];
                applies |= candidates.Length > 0;

                // Two parameters that can be the same closed service type: the type parameters of the decorator are
                // free in each of them
                TypeRef? ambiguous = candidates
                    .SelectMany(first => candidates.Where(second => second > first).Select(second => (first, second)))
                    .Where(pair =>
                    {
                        Dictionary<int, TypeRef> bindings = [];
                        return Unify(Shift(decorator.Dependencies[pair.first].Type, own), service, bindings)
                            && Unify(Shift(decorator.Dependencies[pair.second].Type, own + names.Length), service, bindings);
                    })
                    .Select(pair => decorator.Dependencies[pair.first].Type)
                    .FirstOrDefault();
                if(ambiguous is not null)
                {
                    problems?.Add((Descriptors.DecoratorMultipleInner.Id, [display, TypeNames.Display(ambiguous, names)]));
                    invalid = true;
                    continue;
                }

                foreach(int missing in candidates.SelectMany(p => Enumerable.Range(0, names.Length).Where(q => !Mentions(decorator.Dependencies[p].Type, q))).Distinct())
                {
                    problems?.Add((Descriptors.DecoratorTypeParameterNotInferred.Id, [names[missing], display]));
                    invalid = true;
                }
            }

            if(!applies)
            {
                problems?.Add((Descriptors.DecoratorAppliesToNothing.Id, [display, name]));
            }

            valid &= applies && !invalid;
        }

        return valid;
    }

    /// <summary>
    /// Decides for each decorator of a closed definition the service types that it applies to and its inner parameter,
    /// and closes an open generic decorator (Analysis.Model.spec, "Mapping for a closed definition"). A decorator whose
    /// generic constraints do not fit is not on that chain.
    /// </summary>
    /// <param name="definition">A closed definition whose decorators have no mapping yet.</param>
    /// <param name="constraints">The check of generic constraints, or <see langword="null"/> when no declaration has a constraint.</param>
    /// <returns>
    /// The closed definition with the mapping. One open generic decorator gives one closed decorator for each set of
    /// type arguments. A decorator that applies to no service type of this closed definition is not in the result.
    /// </returns>
    public static ClosedDefinition MapDecorators(ClosedDefinition definition, ConstraintCheck? constraints)
    {
        if(definition.Decorators.Length == 0)
        {
            return definition;
        }

        ImmutableEquatableArray<TypeRef> serviceTypes = definition.ServiceTypes;
        List<Decorator> mapped = [];
        List<ImportedTypeEntry> typeEntries = [];
        foreach(Decorator decorator in definition.Decorators)
        {
            // An imported decorator has its mapping from the chains of the module info already
            if(decorator.Inner is not null)
            {
                mapped.Add(decorator);
                continue;
            }

            int arity = decorator.TypeParameters?.Length ?? 0;

            // The decorator chains that give the decorator the same type arguments share one closed decorator
            List<(TypeRef[] Arguments, int[] Inner)> closed = [];
            for(int s = 1; s < serviceTypes.Length; s++)
            {
                TypeRef?[] arguments = [];
                int inner = -1;
                int matches = 0;

                // A decorator of an imported module has the parameters that can be the inner parameter from its chains:
                // its keys already have InheritKey replaced (Module.Json.spec, "Decorators")
                foreach(int p in decorator.InnerSites ?? decorator.Creation.ConstructorSites.Where(p => CanBeInner(decorator.Dependencies[p])))
                {
                    TypeRef?[] bound = new TypeRef?[arity];
                    if(Closing.Match(decorator.Dependencies[p].Type, serviceTypes[s], bound))
                    {
                        (arguments, inner) = (bound, p);
                        matches++;
                    }
                }

                // The checks at the definition level leave one parameter at most, and it binds each type parameter
                if(matches != 1
                    || arguments.Any(static a => a is null)
                    || (decorator.HasConstraints && constraints?.Fits(decorator, arguments!) == false))
                {
                    continue;
                }

                TypeRef[] typeArguments = arguments!;
                int index = closed.FindIndex(c => c.Arguments.SequenceEqual(typeArguments));
                if(index < 0)
                {
                    index = closed.Count;
                    closed.Add((typeArguments, [.. serviceTypes.Select(static _ => -1)]));
                }

                closed[index].Inner[s] = inner;
            }

            foreach((TypeRef[] arguments, int[] inner) in closed)
            {
                // A parameter that is the inner parameter on each service type that the decorator applies to is never a
                // dependency. With two different inner parameters, each one is an ordinary dependency on the other chain.
                // The key of an imported inner parameter is the key that replaced InheritKey: the inner instance has none
                int[] applied = [.. inner.Where(static p => p >= 0).Distinct()];
                Creation creation = decorator.Creation.Select(
                    (p, i) => Closing.Substitute(applied.Length == 1 && decorator.Creation.ConstructorSites[i] == applied[0] ? p with { KeyMode = SiteKeyMode.Inner, Key = null } : p, arguments),
                    d => Closing.Substitute(d, arguments));

                // A generic decorator entry of an imported module gets the type arguments, and so do its type entries
                if(arity > 0 && creation is EntryCreation entry)
                {
                    creation = entry with { TypeArguments = [.. arguments] };
                }

                typeEntries.AddRange(decorator.TypeEntries.Select(e => arity > 0 && Closing.IsPattern(e.Type) ? e with { Type = Closing.Substitute(e.Type, arguments), Arguments = [.. arguments] } : e));
                mapped.Add(new Decorator(
                    arity == 0 ? decorator.Type : decorator.Type with { Arguments = arguments.ToImmutableEquatableArray() },
                    creation,
                    decorator.Disposal,
                    inner.ToImmutableEquatableArray()));
            }
        }

        // The type entries of the imported decorators that stay belong to the closed definition: the generated code finds
        // them there. Two decorators can need the same type
        return definition with
        {
            Decorators = mapped.ToImmutableEquatableArray(),
            TypeEntries = typeEntries.Count == 0 ? definition.TypeEntries : definition.TypeEntries.Concat(typeEntries).GroupBy(static e => e.Type).Select(static g => g.First()).ToImmutableEquatableArray(),
        };
    }

    /// <summary>
    /// The parameters of a decorator that can be the inner parameter for a service type pattern (Analysis.Model.spec,
    /// "Checks at the definition level"): one substitution of the type parameters of the instance definition and of the
    /// decorator makes the type of the parameter equal to the service type. The module info has them as the chains of
    /// the decorator (Module.Json.spec, "Decorators").
    /// </summary>
    /// <param name="decorator">A decorator of the declaration, before the mapping.</param>
    /// <param name="serviceTypes">The service types of the instance definition before closing.</param>
    /// <param name="service">The index of the service type.</param>
    /// <returns>The indexes in the dependencies of the decorator.</returns>
    public static IEnumerable<int> InnerCandidates(Decorator decorator, ImmutableEquatableArray<TypeRef> serviceTypes, int service)
        => InnerCandidates(decorator, serviceTypes[service], serviceTypes.Max(Closing.Arity));

    // The type parameters of the decorator come after the ones of the instance definition, at own
    private static IEnumerable<int> InnerCandidates(Decorator decorator, TypeRef service, int own)
        => decorator.Creation.ConstructorSites.Where(p => CanBeInner(decorator.Dependencies[p]) && Unify(Shift(decorator.Dependencies[p].Type, own), service, []));

    /// <summary>
    /// Whether a parameter of a decorator can be the inner parameter: it has no key and no <c>[ServiceKey]</c>, and its
    /// type is not a type parameter of the decorator, which could be each service type (ADR IocRewrite/0029).
    /// </summary>
    private static bool CanBeInner(Dependency parameter)
        => parameter is { KeyMode: SiteKeyMode.None or SiteKeyMode.Inherit, Type: not TypeParameterRef };

    /// <summary>A type with each type parameter moved by <paramref name="offset"/>.</summary>
    private static TypeRef Shift(TypeRef type, int offset) => type switch
    {
        TypeParameterRef parameter => new TypeParameterRef(parameter.Index + offset),
        ArrayTypeRef array => array with { Element = Shift(array.Element, offset) },
        NamedTypeRef { Arguments: { } arguments } named when arguments.Any(Closing.IsPattern) => named with { Arguments = arguments.Select(a => Shift(a, offset)).ToImmutableEquatableArray() },
        _ => type,
    };

    /// <summary>Whether a type mentions the type parameter at <paramref name="index"/>.</summary>
    private static bool Mentions(TypeRef type, int index) => type switch
    {
        TypeParameterRef parameter => parameter.Index == index,
        ArrayTypeRef array => Mentions(array.Element, index),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(a => Mentions(a, index)),
        _ => false,
    };

    /// <summary>
    /// Whether one substitution of the type parameters makes two types equal: matching in both directions, by the
    /// structure, without variance (Analysis.Model.spec, "Checks at the definition level").
    /// </summary>
    /// <param name="left">A type.</param>
    /// <param name="right">The other type. Its type parameters are in the same range as the ones of <paramref name="left"/>.</param>
    /// <param name="bindings">The substitution so far. It receives the new bindings.</param>
    /// <returns>Whether the types unify.</returns>
    private static bool Unify(TypeRef left, TypeRef right, Dictionary<int, TypeRef> bindings)
    {
        left = Bound(left, bindings);
        right = Bound(right, bindings);
        switch(left, right)
        {
            case (TypeParameterRef a, TypeParameterRef b) when a.Index == b.Index:
                return true;
            case (TypeParameterRef a, _):
                // A type parameter never unifies with a type that contains it: List<T> is never T
                if(Occurs(a.Index, right, bindings))
                {
                    return false;
                }

                bindings[a.Index] = right;
                return true;
            case (_, TypeParameterRef):
                return Unify(right, left, bindings);
            case (ArrayTypeRef a, ArrayTypeRef b):
                return a.Rank == b.Rank && Unify(a.Element, b.Element, bindings);
            case (NamedTypeRef a, NamedTypeRef b):
                if(a.Assembly != b.Assembly || a.MetadataName != b.MetadataName || a.Arguments?.Length != b.Arguments?.Length)
                {
                    return false;
                }

                for(int i = 0; i < (a.Arguments?.Length ?? 0); i++)
                {
                    if(!Unify(a.Arguments![i], b.Arguments![i], bindings))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>The type that a bound type parameter stands for, or the type itself.</summary>
    private static TypeRef Bound(TypeRef type, Dictionary<int, TypeRef> bindings)
    {
        while(type is TypeParameterRef parameter && bindings.TryGetValue(parameter.Index, out TypeRef? bound))
        {
            type = bound;
        }

        return type;
    }

    private static bool Occurs(int index, TypeRef type, Dictionary<int, TypeRef> bindings) => Bound(type, bindings) switch
    {
        TypeParameterRef parameter => parameter.Index == index,
        ArrayTypeRef array => Occurs(index, array.Element, bindings),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(a => Occurs(index, a, bindings)),
        _ => false,
    };
}
