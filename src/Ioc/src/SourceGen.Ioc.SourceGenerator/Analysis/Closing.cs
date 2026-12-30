using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Analysis;

/// <summary>A demand: a type with a key that must be resolvable (Analysis.Model.spec, "Sources of demands").</summary>
/// <param name="Type">The requested type.</param>
/// <param name="Key">The key, or <see langword="null"/> for no key.</param>
/// <param name="Unnameable">
/// The demand comes from a resolve call, and the generated code cannot name a part of its type (a <c>private</c> or
/// <c>protected</c> nested type). A view generates for it only when the view has a registration of its core service
/// type: the generated code then names the type already, and the compiler reports it.
/// </param>
/// <param name="Explicit">
/// The demand comes from <c>IocDiscoverAttribute</c>: an explicit setting. A container reports a dictionary of it that
/// has a duplicate key (<c>SGIOC404</c>), the same as for a dependency site.
/// </param>
internal readonly record struct Demand(TypeRef Type, KeyRef? Key, bool Unnameable = false, bool Explicit = false)
{
    /// <summary>
    /// For a demand of an imported module whose type has an inaccessible node: the type entries of its layers. The
    /// composition root writes such a type with them (Module.Output.spec, "Which types have a type entry").
    /// </summary>
    public ImmutableEquatableArray<ImportedTypeEntry>? TypeEntries { get; init; }
}

/// <summary>The result of closing one view.</summary>
/// <param name="Definitions">The closed definitions in their ordering: the derived registrations first, then the concrete registrations.</param>
/// <param name="Problems">The problems of closing (<c>SGIOC306</c>), each at the dependency site whose demand caused it.</param>
/// <param name="ErrorNodes">The derived registrations that closing did not produce because of a problem.</param>
/// <param name="Unwritable">
/// The derived registrations that closing did not produce because the view cannot write a type argument (<c>SGIOC405</c>).
/// Only a composition root reports them.
/// </param>
/// <param name="Open">Each open registration of the view, and whether a demand matched it (<c>SGIOC506</c>).</param>
internal sealed record ClosingResult(ImmutableEquatableArray<ClosedDefinition> Definitions, ImmutableEquatableArray<GraphProblem> Problems, ImmutableEquatableArray<ErrorNode> ErrorNodes, ImmutableEquatableArray<UnwritableClosing> Unwritable, ImmutableEquatableArray<OpenMatch> Open);

/// <summary>
/// An open registration of a view, and whether a demand matched it (Analysis.Model.spec, "Open registration without a
/// demand").
/// </summary>
/// <param name="Source">The source of the open registration.</param>
/// <param name="Key">The key of the open registration.</param>
/// <param name="Matched">
/// Whether a demand matched it: the key fits, the type matches a service type pattern, and the type arguments fit the
/// generic constraints. Closing can then still produce no derived registration, for example because of suppression.
/// </param>
internal readonly record struct OpenMatch(DefinitionSource Source, KeyRef? Key, bool Matched);

/// <summary>The open registrations of one output view: a container, or the service collection extension.</summary>
/// <param name="Scope">The registration scope of the view: an <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Open">Each open registration of the view, and whether a demand matched it.</param>
internal sealed record OutputViewMatches(NamedTypeRef? Scope, ImmutableEquatableArray<OpenMatch> Open);

/// <summary>
/// An open registration that closing must close with a type argument that the view cannot write: an inaccessible type of
/// another assembly (Module.Output.spec, "Closing entry"). The message arguments of <c>SGIOC405</c>.
/// </summary>
/// <param name="Registration">The name of the open registration, or of the generic decorator whose mapping gives the type argument.</param>
/// <param name="Argument">The name of the type argument.</param>
/// <param name="Reason">The condition that stops the closing through an accept entry (Module.Output.spec, "Closing by the composition root").</param>
internal readonly record struct UnwritableClosing(string Registration, string Argument, string Reason);

/// <summary>
/// Closes the open registrations of a view from its demands (Analysis.Model.spec, "Closing"): matching, suppression,
/// and the substitution of the type arguments.
/// </summary>
internal static class Closing
{
    /// <summary>Closes the open registrations of one view.</summary>
    /// <param name="definitions">The instance definitions of the view after merging, in their ordering: concrete and open registrations.</param>
    /// <param name="demands">The demands of the view that are not dependencies of a closed definition.</param>
    /// <param name="compilation">
    /// The compilation, for the check of generic constraints. <see langword="null"/> when no open registration of the
    /// assembly has a constraint: the check is then not necessary.
    /// </param>
    /// <param name="conditionalTags">
    /// Whether the view is the assembly view, where a definition with tags is conditional: a suppressor with tags does
    /// not remove the derived registration. A container view has its tags filtered already.
    /// </param>
    /// <param name="assembly">
    /// The simple name of the assembly of the view. The generated code cannot write an inaccessible type of another
    /// assembly, so closing does not derive a registration with such a type argument (SGIOC405).
    /// </param>
    /// <param name="visitors">
    /// The accept entries of the modules of the view (Module.Output.spec, "Closing by the composition root"): with one of
    /// them, the view closes an open registration with a hidden type of a module.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The closed definitions, and the problems of closing.</returns>
    public static ClosingResult Close(ImmutableEquatableArray<ClosedDefinition> definitions, IEnumerable<Demand> demands, Compilation? compilation, bool conditionalTags, string assembly, ImmutableEquatableArray<ImportedVisitor> visitors, CancellationToken cancellationToken)
    {
        ConstraintCheck? constraints = compilation is null ? null : new ConstraintCheck(compilation);

        // Two modules cannot give an accept entry for the same hidden type: it is a type of one assembly
        Dictionary<NamedTypeRef, ImportedVisitor> accepts = [];
        foreach(ImportedVisitor visitor in visitors)
        {
            accepts[visitor.Hidden] = accepts.TryGetValue(visitor.Hidden, out ImportedVisitor? first) ? first : visitor;
        }

        // Each closed definition gets the mapping of its decorators: a concrete registration here, a derived
        // registration when closing produces it (Analysis.Model.spec, "Mapping for a closed definition")
        ClosedDefinition[] concrete = [.. Suppress(definitions.Where(static d => !d.IsOpen), conditionalTags).Select(d => Definitions.MapDecorators(d, constraints))];
        ClosedDefinition[] open = [.. definitions.Where(static d => d.IsOpen)];
        if(open.Length == 0)
        {
            return new ClosingResult(concrete.ToImmutableEquatableArray(), [], [], [], []);
        }

        // A concrete registration of the same closed type with the same key suppresses a derived registration
        Dictionary<(DefinitionSource, KeyRef?), ClosedDefinition> suppressors = concrete.Where(static d => !d.IsDerived).ToDictionary(static d => (d.Source, d.Key));

        // The derived registrations that an imported module closes itself (Module.Output.spec, "Closing entry"): closing
        // does not derive the same closed identity again
        (DefinitionSource, KeyRef?)[] imported = [.. concrete.Where(static d => d.IsDerived).Select(static d => (d.Source, d.Key))];

        // The closed identities that closing already decided: produced, reported, or suppressed
        HashSet<(DefinitionSource, KeyRef?)> identities = [];

        // The open registrations that have a derived registration on an infinitely recursive chain. For them a
        // concrete registration wins: a demand whose service type a concrete registration provides derives nothing
        // (ADR IocRewrite/0028). Closing finds them and then starts again. Each pass adds one or more, so the passes end
        HashSet<(DefinitionSource, KeyRef?)> recursive = [];

        // The open registrations that a demand matched in the last pass. A match counts also when closing then produces
        // nothing (SGIOC506)
        HashSet<(DefinitionSource, KeyRef?)> matched = [];

        // The service types that the concrete registrations provide, with their keys: built for the first recursive chain
        HashSet<(TypeRef, string)>? provided = null;
        List<ClosedDefinition> derived = [];
        List<GraphProblem> problems = [];
        List<ErrorNode> errorNodes = [];
        List<UnwritableClosing> unwritable = [];
        HashSet<(TypeRef, string)> processed = [];
        HashSet<(DefinitionSource, string, SitePosition)> reported = [];
        Queue<(Demand Demand, Node? Owner, int Site)> worklist = new();
        Demand[] roots = [.. demands.OrderBy(static d => d.Type.CanonicalString, StringComparer.Ordinal).ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)];
        bool restart;
        do
        {
            restart = false;
            identities.Clear();
            identities.UnionWith(imported);
            derived.Clear();
            problems.Clear();
            errorNodes.Clear();
            unwritable.Clear();
            matched.Clear();
            processed.Clear();
            reported.Clear();
            worklist.Clear();
            foreach(ClosedDefinition definition in concrete)
            {
                Enqueue(new Node(definition, null, null, null));
            }

            foreach(Demand demand in roots)
            {
                worklist.Enqueue((demand, null, -1));
            }

            while(worklist.Count > 0 && !restart)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (Demand demand, Node? owner, int site) = worklist.Dequeue();
                if(WrapperRequest.Parse(demand.Type) is not { } request || !HasCandidates(request, demand.Key))
                {
                    continue;
                }

                // The key mode: no key, a specified key, or all keyed (the empty string and "*" are not canonical keys)
                bool allKeyed = IsAllKeyed(request, demand.Key);
                if(!processed.Add((request.Core, allKeyed ? ErrorNode.AnyKey : KeyRef.CanonicalOf(demand.Key))))
                {
                    continue;
                }

                foreach(ClosedDefinition registration in open)
                {
                    if(!KeyFits(registration, request, demand.Key))
                    {
                        continue;
                    }

                    foreach(TypeRef pattern in registration.ServiceTypes)
                    {
                        TypeRef?[] arguments = new TypeRef?[registration.TypeParameterCount];

                        // A type argument that does not fit a constraint makes no candidate, and it is not an error
                        if(!Match(pattern, request.Core, arguments)
                            || constraints?.Fits(registration, arguments!) == false)
                        {
                            continue;
                        }

                        matched.Add((registration.Source, registration.Key));

                        // An infinitely recursive open registration does not derive for a service type that a concrete
                        // registration provides: the concrete registration ends the chain here
                        if(recursive.Contains((registration.Source, registration.Key)) && Provided(request.Core, registration.Key))
                        {
                            continue;
                        }

                        ClosedDefinition closed = Substitute(registration, arguments!);

                        if(!identities.Add((closed.Source, closed.Key)))
                        {
                            continue;
                        }

                        if(suppressors.TryGetValue((closed.Source, closed.Key), out ClosedDefinition? suppressor))
                        {
                            // A suppressed derived registration is not produced, so it is not checked for recursion: the concrete
                            // registration provides the type, and its own dependencies are in the worklist already
                            if(!conditionalTags || !suppressor.HasTags)
                            {
                                continue;
                            }

                            // Each set of tags that selects the derived registration selects the suppressor too
                            if(closed.Tags is { Length: > 0 } own && own.All(suppressor.Tags!.Contains))
                            {
                                continue;
                            }

                            // The tags of the call can exclude the suppressor: the derived registration is produced as
                            // usual, and it records the suppressor (Analysis.Model.spec, "Suppression")
                            closed = closed with { SuppressorTags = suppressor.Tags };
                        }

                        closed = Definitions.MapDecorators(closed, constraints);

                        // The view cannot write an inaccessible type of another assembly. A type argument of the open
                        // registration can be such a type, and so can one that the mapping gives to a generic decorator
                        // from the pattern of the open registration. The view then closes through an accept entry of the
                        // module of that type (Module.Output.spec, "Closing by the composition root"). When it cannot,
                        // the skipped derived registration is an error node: a dependency on it is not missing (SGIOC405)
                        if(AcceptEntries.Decide(registration, closed, arguments!, assembly, accepts, constraints, out ImportedVisitor? accept) is { } failed)
                        {
                            unwritable.Add(failed);
                            errorNodes.AddRange(closed.ServiceTypes.Select(t => new ErrorNode(t, KeyRef.CanonicalOf(closed.Key))));
                            continue;
                        }

                        if(accept is not null)
                        {
                            closed = closed with { Visitor = accept };
                        }

                        // Infinite recursion (Analysis.Model.spec, "Infinitely recursive generics"): the type argument at one
                        // position grew two times on the derivation chain. The limit on the depth is a second barrier: with
                        // it the closed types are a finite set, so closing always ends
                        Node? smaller = Recursion(owner, registration, arguments!);
                        if(owner is not null && (smaller is not null || arguments.Any(static a => Depth(a!) > MaxDepth)))
                        {
                            // The open registrations on the recursive part of the chain are infinitely recursive. When one
                            // of them is new, closing starts again: a concrete registration can now end the chain
                            if(MarkRecursive(owner, smaller, registration))
                            {
                                restart = true;
                                break;
                            }

                            Report(smaller ?? owner, owner, site, closed, request.Core);

                            // The skipped derived registration is an error node: a dependency on it is not missing
                            errorNodes.AddRange(closed.ServiceTypes.Select(t => new ErrorNode(t, KeyRef.CanonicalOf(closed.Key))));
                            continue;
                        }

                        derived.Add(closed);
                        Enqueue(new Node(closed, registration, arguments!, owner));
                    }

                    if(restart)
                    {
                        break;
                    }
                }
            }
        }
        while(restart);

        // The derived registrations of the imported modules are in the same group as those of this view
        ImmutableEquatableArray<ClosedDefinition> all = derived
            .Concat(concrete.Where(static d => d.IsDerived))
            .OrderBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal)
            .Concat(concrete.Where(static d => !d.IsDerived))
            .ToImmutableEquatableArray();
        return new ClosingResult(
            all,
            problems.ToImmutableEquatableArray(),
            errorNodes.Distinct().ToImmutableEquatableArray(),
            unwritable.Distinct().ToImmutableEquatableArray(),
            open.Select(o => new OpenMatch(o.Source, o.Key, matched.Contains((o.Source, o.Key)))).ToImmutableEquatableArray());

        // Whether a concrete registration of the view provides a service type with the key of a derived registration
        bool Provided(TypeRef service, KeyRef? key)
            => (provided ??= [.. concrete.SelectMany(static d => d.ServiceTypes.Select(t => (t, KeyRef.CanonicalOf(d.Key))))]).Contains((service, KeyRef.CanonicalOf(key)));

        // Marks the open registration of the derived registration that closing is about to produce, and the ones of the
        // derived registrations on the chain back to the registration that shows the recursion (the whole chain for the
        // limit on the depth). Returns whether one of them is new
        bool MarkRecursive(Node owner, Node? first, ClosedDefinition registration)
        {
            bool added = recursive.Add((registration.Source, registration.Key));
            for(Node? node = owner; node is not null; node = node.Origin)
            {
                if(node.Registration is { } other)
                {
                    added |= recursive.Add((other.Source, other.Key));
                }

                if(ReferenceEquals(node, first))
                {
                    break;
                }
            }

            return added;
        }

        // SGIOC306, one time for each dependency site: each chain through the site gives the same problem
        void Report(Node first, Node owner, int site, ClosedDefinition closed, TypeRef service)
        {
            // The position identifies the site: the index differs between two derived registrations with other decorators
            if(reported.Add((owner.Registration?.Source ?? owner.Definition.Source, KeyRef.CanonicalOf(owner.Definition.Key), owner.Definition.SiteOf(site))))
            {
                string requested = closed.Key is { } key ? $"{TypeNames.Display(service)} (Key: {KeyNames.Display(key)})" : TypeNames.Display(service);
                problems.Add(new GraphProblem(
                    Descriptors.InfinitelyRecursiveGeneric.Id,
                    [KeyNames.Definition(first.Definition), KeyNames.Definition(closed), requested],
                    owner.Definition.Source,
                    owner.Definition.SiteOf(site),
                    owner.Definition.Module));
            }
        }

        // The dependencies of a closed definition go to the end of the worklist, in their order
        void Enqueue(Node node)
        {
            ImmutableEquatableArray<Dependency> dependencies = node.Definition.Dependencies;
            for(int p = 0; p < dependencies.Length; p++)
            {
                if(dependencies[p].IsSite)
                {
                    worklist.Enqueue((new Demand(dependencies[p].Type, dependencies[p].KeyIn(node.Definition)), node, p));
                }
            }
        }
    }

    /// <summary>
    /// Applies suppression (Analysis.Model.spec, "Suppression") to the derived registrations that an imported module
    /// closes itself. The module outputs a derived registration and the concrete registration with tags that can suppress
    /// it, and the composition root decides after it filters the tags (Module.Output.spec, "Closing entry"). The rules
    /// are the same as for a derived registration that closing produces.
    /// </summary>
    /// <param name="definitions">The closed definitions of the view that are not open registrations, in their ordering.</param>
    /// <param name="conditionalTags">Whether the view is the assembly view, where a suppressor with tags is conditional.</param>
    /// <returns>The closed definitions without the suppressed derived registrations.</returns>
    private static IEnumerable<ClosedDefinition> Suppress(IEnumerable<ClosedDefinition> definitions, bool conditionalTags)
    {
        ClosedDefinition[] all = [.. definitions];
        if(!all.Any(static d => d.IsDerived))
        {
            return all;
        }

        Dictionary<(DefinitionSource, KeyRef?), ClosedDefinition> suppressors = all.Where(static d => !d.IsDerived).ToDictionary(static d => (d.Source, d.Key));
        List<ClosedDefinition> kept = [];
        foreach(ClosedDefinition definition in all)
        {
            if(!definition.IsDerived || !suppressors.TryGetValue((definition.Source, definition.Key), out ClosedDefinition? suppressor))
            {
                kept.Add(definition);
                continue;
            }

            // A suppressor without tags always wins, and so does one that each set of tags of the derived registration selects
            if(!conditionalTags || !suppressor.HasTags || (definition.Tags is { Length: > 0 } own && own.All(suppressor.Tags!.Contains)))
            {
                continue;
            }

            kept.Add(definition with { SuppressorTags = suppressor.Tags });
        }

        return kept;
    }

    /// <summary>Whether a demand can have a candidate at all: a single <c>KeyValuePair</c> without a key has none.</summary>
    private static bool HasCandidates(WrapperRequest request, KeyRef? key)
        => request is not { Shape: RequestShape.Single, KeyValuePair: true } || key is not null;

    /// <summary>
    /// Whether a demand asks for all keyed registrations: with <c>AnyKey</c>, or a <c>KeyValuePair</c> collection or a
    /// dictionary without a key.
    /// </summary>
    private static bool IsAllKeyed(WrapperRequest request, KeyRef? key)
        => key is { IsAnyKey: true } || (key is null && (request.KeyValuePair || request.Shape == RequestShape.Dictionary));

    /// <summary>Whether the key of an open registration fits the key mode of a demand.</summary>
    /// <param name="registration">The open registration.</param>
    /// <param name="request">The requested type of the demand.</param>
    /// <param name="key">The key of the demand.</param>
    /// <returns>Whether closing can derive a registration from it for the demand.</returns>
    public static bool KeyFits(ClosedDefinition registration, WrapperRequest request, KeyRef? key)
        => HasCandidates(request, key)
            && (IsAllKeyed(request, key) ? registration.Key is not null : KeyRef.CanonicalOf(registration.Key) == KeyRef.CanonicalOf(key));

    /// <summary>
    /// A closed definition during closing, with its origin: the closed definition that owns the demand that produced it.
    /// A concrete registration has no origin.
    /// </summary>
    private sealed class Node(ClosedDefinition definition, ClosedDefinition? registration, TypeRef[]? arguments, Node? origin)
    {
        public ClosedDefinition Definition => definition;

        public ClosedDefinition? Registration => registration;

        public TypeRef[]? Arguments => arguments;

        public Node? Origin => origin;
    }

    /// <summary>
    /// A derived registration <c>(o, σ₀)</c> of <paramref name="registration"/> that shows that the recursion does not
    /// end, or <see langword="null"/> (Analysis.Model.spec, "Infinitely recursive generics"). The derivation chain has
    /// a nearer <c>(o, σ₁)</c>, and at one position the new type argument contains the one of <c>σ₁</c>, which contains
    /// the one of <c>σ₀</c>, each as a proper subtree. One growth can be the last step before a fixed point.
    /// </summary>
    private static Node? Recursion(Node? owner, ClosedDefinition registration, TypeRef[] arguments)
    {
        // The derived registrations of the same open registration on the chain, the nearest first
        List<Node> chain = [];
        for(Node? node = owner; node is not null; node = node.Origin)
        {
            if(ReferenceEquals(node.Registration, registration))
            {
                chain.Add(node);
            }
        }

        // Each pair counts, not only the nearest one: a nearer registration can have a smaller argument that is not
        // on the path of the growth
        for(int i = 0; i < arguments.Length; i++)
        {
            for(int nearer = 0; nearer < chain.Count; nearer++)
            {
                TypeRef middle = chain[nearer].Arguments![i];
                if(!Grows(arguments[i], middle))
                {
                    continue;
                }

                for(int farther = nearer + 1; farther < chain.Count; farther++)
                {
                    if(Grows(middle, chain[farther].Arguments![i]))
                    {
                        return chain[farther];
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The deepest nesting of the type arguments that closing produces from a dependency. A real type is far below it.
    /// </summary>
    private const int MaxDepth = 32;

    /// <summary>The depth of a type: 1 for a type without type arguments.</summary>
    private static int Depth(TypeRef type) => type switch
    {
        ArrayTypeRef array => 1 + Depth(array.Element),
        NamedTypeRef { Arguments: { } arguments } => 1 + arguments.Max(Depth),
        _ => 1,
    };

    /// <summary>Whether <paramref name="part"/> is a proper subtree of <paramref name="type"/>.</summary>
    private static bool Grows(TypeRef type, TypeRef part) => !type.Equals(part) && Contains(type, part);

    /// <summary>Whether <paramref name="part"/> is <paramref name="type"/> or occurs in it.</summary>
    internal static bool Contains(TypeRef type, TypeRef part) => type.Equals(part) || type switch
    {
        ArrayTypeRef array => Contains(array.Element, part),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(a => Contains(a, part)),
        _ => false,
    };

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

    /// <summary>Whether a pattern matches a concrete type, without the type arguments.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="type">The concrete type.</param>
    /// <returns>Whether the match succeeds.</returns>
    public static bool Matches(TypeRef pattern, TypeRef type) => Match(pattern, type, new TypeRef?[Arity(pattern)]);

    /// <summary>The number of type parameters that a pattern can mention: one more than its highest index.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <returns>The number, or 0 for a type that mentions no type parameter.</returns>
    public static int Arity(TypeRef pattern) => pattern switch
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

    /// <summary>
    /// The derived registration of an open registration (Analysis.Model.spec, "Procedure"). The type parameters of a
    /// decorator are a range of their own: its dependencies get their type arguments with the mapping of the decorators.
    /// </summary>
    private static ClosedDefinition Substitute(ClosedDefinition registration, TypeRef[] arguments)
    {
        // An open registration of an imported module: the generic entries get the type arguments, and its type entries
        // the closed types (Module.Json.spec, "Type entries")
        Creation creation = registration.Creation.Select((d, _) => Substitute(d, arguments), d => Substitute(d, arguments));
        if(creation is EntryCreation entry)
        {
            creation = entry with { TypeArguments = [.. arguments] };
            registration = registration with { TypeEntries = registration.TypeEntries.Select(e => IsPattern(e.Type) ? e with { Type = Substitute(e.Type, arguments), Arguments = [.. arguments] } : e).ToImmutableEquatableArray() };
        }

        // A generic factory keeps its method, with the type arguments. Its service type is its return type. A factory
        // has no injected members and no decorators
        if(registration.Source.Kind == SourceKind.Factory)
        {
            return registration with
            {
                Source = registration.Source with { Arguments = arguments.ToImmutableEquatableArray() },
                InstanceType = Substitute(registration.InstanceType, arguments),
                ServiceTypes = registration.ServiceTypes.Select(t => Substitute(t, arguments)).Distinct().ToImmutableEquatableArray(),
                Creation = creation,
                IsDerived = true,
                TypeParameters = null,
            };
        }

        NamedTypeRef implementation = (NamedTypeRef)Substitute(registration.InstanceType, arguments);
        IEnumerable<TypeRef> others = registration.ServiceTypes
            .Skip(1)
            .Select(t => Substitute(t, arguments))
            .Distinct()
            .OrderBy(static t => t.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal);
        return registration with
        {
            Source = DefinitionSource.Of(implementation),
            InstanceType = implementation,
            ServiceTypes = [implementation, .. others],
            Creation = creation,
            IsDerived = true,
            TypeParameters = null,
        };
    }

    /// <summary>A dependency with the type arguments. Whether it is a value type follows the type after the substitution.</summary>
    /// <param name="dependency">The dependency, written in terms of type parameters.</param>
    /// <param name="arguments">The type argument of each type parameter.</param>
    /// <returns>The dependency of the closed type.</returns>
    public static Dependency Substitute(Dependency dependency, TypeRef[] arguments)
    {
        if(!IsPattern(dependency.Type))
        {
            return dependency;
        }

        TypeRef type = Substitute(dependency.Type, arguments);
        return dependency with { Type = type, IsValueType = dependency.Type is TypeParameterRef ? type is NamedTypeRef { IsValueType: true } : dependency.IsValueType };
    }

    /// <summary>
    /// Whether the generated code of an assembly can write a type: each inaccessible node is a type of that assembly, or
    /// for a composition root, a type that it can write through <c>InternalsVisibleTo</c> (Analysis.Model.spec,
    /// "Accessibility"). The module output does not use <c>InternalsVisibleTo</c>.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="assembly">The simple name of the assembly.</param>
    /// <param name="internalsVisible">Whether a node that <see cref="NamedTypeRef.IsInternalsVisible"/> marks is writable.</param>
    /// <returns>Whether the type is writable.</returns>
    public static bool IsWritableIn(TypeRef type, string assembly, bool internalsVisible = true) => type switch
    {
        ArrayTypeRef array => IsWritableIn(array.Element, assembly, internalsVisible),
        NamedTypeRef named => (named.IsAccessible || named.Assembly == assembly || (internalsVisible && named.IsInternalsVisible))
            && (named.Arguments?.All(a => IsWritableIn(a, assembly, internalsVisible)) ?? true),
        _ => true,
    };

    /// <summary>
    /// Collects the hidden types of a type (Module.Output.spec, "Accept entry"): each named type that is not writable,
    /// with its type arguments, when each node above it is writable.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="writable">Whether a named type node is writable. The type arguments do not count.</param>
    /// <param name="found">The collection that gets the hidden types.</param>
    public static void CollectHiddenTypes(TypeRef type, Func<NamedTypeRef, bool> writable, ICollection<NamedTypeRef> found)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                CollectHiddenTypes(array.Element, writable, found);
                break;
            case NamedTypeRef named when !writable(named):
                if(!found.Contains(named))
                {
                    found.Add(named);
                }

                break;
            case NamedTypeRef { Arguments: { } arguments }:
                foreach(TypeRef argument in arguments)
                {
                    CollectHiddenTypes(argument, writable, found);
                }

                break;
        }
    }

    /// <summary>A type with the type arguments in place of the type parameters.</summary>
    /// <param name="type">The type, written in terms of type parameters.</param>
    /// <param name="arguments">The type argument of each type parameter.</param>
    /// <returns>The type.</returns>
    public static TypeRef Substitute(TypeRef type, TypeRef[] arguments) => type switch
    {
        TypeParameterRef parameter => arguments[parameter.Index],
        ArrayTypeRef array => array with { Element = Substitute(array.Element, arguments) },
        NamedTypeRef { Arguments: { } own } named when own.Any(IsPattern) => named with { Arguments = own.Select(a => Substitute(a, arguments)).ToImmutableEquatableArray() },
        _ => type,
    };
}
