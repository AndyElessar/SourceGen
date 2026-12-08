using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>A demand: a type with a key that must be resolvable (Analysis.Model.spec, "Sources of demands").</summary>
/// <param name="Type">The requested type.</param>
/// <param name="Key">The key, or <see langword="null"/> for no key.</param>
internal readonly record struct Demand(TypeRef Type, KeyRef? Key);

/// <summary>
/// Closes the open registrations of a view from its demands (Analysis.Model.spec, "Closing"): matching, suppression,
/// and the substitution of the type arguments.
/// </summary>
internal static class Closing
{
    /// <summary>Closes the open registrations of one view.</summary>
    /// <param name="definitions">The instance definitions of the view after merging, in their ordering: concrete and open registrations.</param>
    /// <param name="demands">The demands of the view that are not dependencies of a closed definition.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The closed definitions in their ordering: the derived registrations first, then the concrete registrations.</returns>
    public static ImmutableEquatableArray<ClosedDefinition> Close(ImmutableEquatableArray<ClosedDefinition> definitions, IEnumerable<Demand> demands, CancellationToken cancellationToken)
    {
        ClosedDefinition[] open = [.. definitions.Where(static d => d.IsOpen)];
        if(open.Length == 0)
        {
            return definitions;
        }

        ClosedDefinition[] concrete = [.. definitions.Where(static d => !d.IsOpen)];

        // A concrete registration of the same closed type with the same key suppresses a derived registration
        HashSet<(DefinitionSource, KeyRef?)> identities = [.. concrete.Select(static d => (d.Source, d.Key))];
        List<ClosedDefinition> derived = [];
        HashSet<(TypeRef, string)> processed = [];
        Queue<Demand> worklist = new(concrete.SelectMany(Demands));
        foreach(Demand demand in demands.OrderBy(static d => d.Type.CanonicalString, StringComparer.Ordinal).ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal))
        {
            worklist.Enqueue(demand);
        }

        while(worklist.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Demand demand = worklist.Dequeue();
            if(WrapperRequest.Parse(demand.Type) is not { } request
                // A single KeyValuePair without a key has no candidate
                || (request is { Shape: RequestShape.Single, KeyValuePair: true } && demand.Key is null))
            {
                continue;
            }

            // The key mode: no key, a specified key, or all keyed (the empty string and "*" are not canonical keys)
            bool allKeyed = demand.Key is { IsAnyKey: true } || (demand.Key is null && (request.KeyValuePair || request.Shape == RequestShape.Dictionary));
            if(!processed.Add((request.Core, allKeyed ? ErrorNode.AnyKey : KeyRef.CanonicalOf(demand.Key))))
            {
                continue;
            }

            foreach(ClosedDefinition registration in open)
            {
                if(allKeyed ? registration.Key is null : KeyRef.CanonicalOf(registration.Key) != KeyRef.CanonicalOf(demand.Key))
                {
                    continue;
                }

                foreach(TypeRef pattern in registration.ServiceTypes)
                {
                    TypeRef?[] arguments = new TypeRef?[((NamedTypeRef)registration.InstanceType).Arguments!.Length];
                    if(!Match(pattern, request.Core, arguments))
                    {
                        continue;
                    }

                    // Until the check of infinitely recursive generics (SGIOC306) exists, a limit on the depth of the
                    // type arguments stops a closing that never ends
                    if(arguments.Any(static a => Depth(a!) > MaxDepth))
                    {
                        continue;
                    }

                    ClosedDefinition closed = Substitute(registration, arguments!);
                    if(identities.Add((closed.Source, closed.Key)))
                    {
                        derived.Add(closed);
                        foreach(Demand next in Demands(closed))
                        {
                            worklist.Enqueue(next);
                        }
                    }
                }
            }
        }

        return derived
            .OrderBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal)
            .Concat(concrete)
            .ToImmutableEquatableArray();
    }

    /// <summary>
    /// Matches a pattern against a concrete type (Analysis.Model.spec, "Matching"): in one direction, by the structure,
    /// without variance.
    /// </summary>
    /// <param name="pattern">The pattern, written in terms of type parameters.</param>
    /// <param name="type">The concrete type.</param>
    /// <param name="arguments">Receives the type argument of each type parameter that the pattern mentions.</param>
    /// <returns>Whether the match succeeds.</returns>
    public static bool Match(TypeRef pattern, TypeRef type, TypeRef?[] arguments)
    {
        switch(pattern)
        {
            case TypeParameterRef parameter:
                if(parameter.Index >= arguments.Length)
                {
                    return false;
                }

                arguments[parameter.Index] ??= type;
                return arguments[parameter.Index]!.Equals(type);
            case ArrayTypeRef array:
                return type is ArrayTypeRef other && other.Rank == array.Rank && Match(array.Element, other.Element, arguments);
            case NamedTypeRef named:
                if(type is not NamedTypeRef concrete
                    || named.Assembly != concrete.Assembly
                    || named.MetadataName != concrete.MetadataName
                    || named.Arguments?.Length != concrete.Arguments?.Length)
                {
                    return false;
                }

                for(int i = 0; i < (named.Arguments?.Length ?? 0); i++)
                {
                    if(!Match(named.Arguments![i], concrete.Arguments![i], arguments))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private const int MaxDepth = 16;

    /// <summary>The depth of the type arguments of a type: 1 for a type without type arguments.</summary>
    private static int Depth(TypeRef type) => type switch
    {
        ArrayTypeRef array => 1 + Depth(array.Element),
        NamedTypeRef { Arguments: { } arguments } => 1 + arguments.Max(Depth),
        _ => 1,
    };

    /// <summary>Whether a pattern matches a concrete type, without the type arguments.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="type">The concrete type.</param>
    /// <returns>Whether the match succeeds.</returns>
    public static bool Matches(TypeRef pattern, TypeRef type) => Match(pattern, type, new TypeRef?[Arity(pattern)]);

    /// <summary>The number of type parameters that a pattern can mention: one more than its highest index.</summary>
    private static int Arity(TypeRef pattern) => pattern switch
    {
        TypeParameterRef parameter => parameter.Index + 1,
        ArrayTypeRef array => Arity(array.Element),
        NamedTypeRef { Arguments: { } arguments } => arguments.Max(Arity),
        _ => 0,
    };

    /// <summary>Whether a type mentions a type parameter.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether it is a pattern.</returns>
    public static bool IsPattern(TypeRef type) => type switch
    {
        TypeParameterRef => true,
        ArrayTypeRef array => IsPattern(array.Element),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(IsPattern),
        _ => false,
    };

    /// <summary>The demands of the dependency sites of a closed definition, in their order.</summary>
    private static IEnumerable<Demand> Demands(ClosedDefinition definition)
        => definition.Dependencies.Where(static d => d.IsSite).Select(d => new Demand(d.Type, d.KeyIn(definition)));

    /// <summary>
    /// The derived registration of an open registration (Analysis.Model.spec, "Procedure"). The type parameters of a
    /// decorator are a range of their own, so its dependencies are not substituted here.
    /// </summary>
    private static ClosedDefinition Substitute(ClosedDefinition registration, TypeRef[] arguments)
    {
        NamedTypeRef implementation = (NamedTypeRef)Substitute(registration.InstanceType, arguments);
        IEnumerable<TypeRef> others = registration.ServiceTypes
            .Skip(1)
            .Select(t => Substitute(t, arguments))
            .Distinct()
            .OrderBy(static t => t.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal);
        return new ClosedDefinition(
            DefinitionSource.Of(implementation),
            implementation,
            registration.Key,
            registration.Lifetime,
            [implementation, .. others],
            registration.ConstructorParameters.Select(d => Substitute(d, arguments)).ToImmutableEquatableArray(),
            registration.Members.Select(m => m with { Dependencies = m.Dependencies.Select(d => Substitute(d, arguments)).ToImmutableEquatableArray() }).ToImmutableEquatableArray(),
            registration.Disposal,
            registration.Decorators,
            registration.Tags,
            IsDerived: true);
    }

    /// <summary>A dependency with the type arguments. Whether it is a value type follows the type after the substitution.</summary>
    private static Dependency Substitute(Dependency dependency, TypeRef[] arguments)
    {
        TypeRef type = Substitute(dependency.Type, arguments);
        return dependency with { Type = type, IsValueType = dependency.Type is TypeParameterRef ? type is NamedTypeRef { IsValueType: true } : dependency.IsValueType };
    }

    private static TypeRef Substitute(TypeRef type, TypeRef[] arguments) => type switch
    {
        TypeParameterRef parameter => arguments[parameter.Index],
        ArrayTypeRef array => array with { Element = Substitute(array.Element, arguments) },
        NamedTypeRef { Arguments: { } own } named when own.Any(IsPattern) => named with { Arguments = own.Select(a => Substitute(a, arguments)).ToImmutableEquatableArray() },
        _ => type,
    };
}
