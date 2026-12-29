using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Analysis;

/// <summary>
/// What a view does with a resolve call that has a candidate in it (Analysis.Model.spec, "Resolve call that no output
/// generates"), or with the demand of an <c>IocDiscoverAttribute</c> (Analysis.Model.spec, "IocDiscoverAttribute that
/// no output generates").
/// </summary>
/// <param name="Demand">The demand of the call or of the attribute.</param>
/// <param name="Reason">Why the view does not generate the requested type, or <see langword="null"/> when it generates it.</param>
/// <param name="HasError">The view reports an Error for the demand of an attribute, so the attribute gets no warning.</param>
internal readonly record struct DemandOutcome(Demand Demand, string? Reason, bool HasError = false);

/// <summary>
/// A resolve call whose type has a part that the generated code cannot name, outside the core service type. No
/// registration names that part, so the call is not a demand.
/// </summary>
/// <param name="Demand">The type and the key of the call.</param>
/// <param name="Hidden">The type that the generated code cannot name, for the message.</param>
internal readonly record struct HiddenCall(Demand Demand, string Hidden);

/// <summary>The outcomes of the resolve calls and of the <c>IocDiscoverAttribute</c>s in one output view.</summary>
/// <param name="Name">The output in the message: the full name of the container class, or the method name of the service collection extension.</param>
/// <param name="Outcomes">The outcome of each resolve call that has a candidate in the view, and of each demand of an attribute.</param>
internal sealed record OutputViewOutcomes(string Name, ImmutableEquatableArray<DemandOutcome> Outcomes);

/// <summary>
/// The outcomes of the resolve calls and <c>SGIOC507</c> (Analysis.Model.spec, "Resolve call that no output generates"),
/// and <c>SGIOC508</c> for the attributes (Analysis.Model.spec, "IocDiscoverAttribute that no output generates").
/// </summary>
internal static class DemandOutcomes
{
    /// <summary>The reason for an invalid combination of wrapper types.</summary>
    public const string InvalidCombination = "it is not a supported combination of wrapper types";

    /// <summary>The reason for a type that the generated code cannot name.</summary>
    public static string Unnameable(string type) => $"the generated code cannot name '{type}'";

    /// <summary>The reason for a dictionary with more than one candidate for one key.</summary>
    public static string DuplicateKey(KeyRef key, IEnumerable<ClosedDefinition> candidates)
        => $"key {KeyNames.Display(key)} has more than one registration: {string.Join(", ", candidates.Select(KeyNames.Definition))}";

    /// <summary>The reason for a <c>Func&lt;A..., T&gt;</c> that cannot resolve another parameter of <c>T</c>.</summary>
    public static string Unresolvable(string site, string type) => $"'{site}' requires '{type}', which is not registered";

    /// <summary>The reason for a wrapper of one service that has more than one candidate.</summary>
    public static string Ambiguous(string count, string type, string candidates) => $"{count} registrations provide '{type}': {candidates}";

    /// <summary>The reason for a request that is not <c>Task&lt;T&gt;</c> of an asynchronous service.</summary>
    public static string Asynchronous(string definition, string cause) => $"'{definition}' is initialized asynchronously: {cause}";

    /// <summary>
    /// The reason for a dictionary or a collection type other than <c>IEnumerable&lt;T&gt;</c> that a call asks for with all
    /// keys in the service collection extension. It registers them without a key, or not at all.
    /// </summary>
    public const string AllKeyedNotRegistered = "the service collection extension does not register it for all keyed registrations, which the key of the call asks for";

    /// <summary>The same reason as <see cref="AllKeyedNotRegistered"/>, for an <c>IocDiscoverAttribute</c>.</summary>
    public const string AllKeyedNotRegisteredForAttribute = "the service collection extension does not register it for all keyed registrations, which the key of the attribute asks for";

    /// <summary>The reason for an <c>IocDiscoverAttribute</c> whose core service type has no candidate in the view.</summary>
    /// <param name="service">The core service type, with the key when the attribute specifies one.</param>
    public static string NoRegistration(string service) => $"no registration provides '{service}'";

    /// <summary>The reason for an <c>IocDiscoverAttribute</c> without a key that asks for one <c>KeyValuePair&lt;TKey, T&gt;</c>.</summary>
    public const string PairWithoutKey = "a KeyValuePair<TKey, T> alone needs the key of one registration, and the attribute has no key";

    /// <summary>The reason for an <c>IocDiscoverAttribute</c> that asks the service collection extension for a wrapper of a built-in service.</summary>
    public static string BuiltInWrapper(string type) => $"'{type}' is a built-in service, and the service collection extension registers no wrapper of it";

    /// <summary>The reason for an <c>IocDiscoverAttribute</c> that asks for all keyed, when no registration of the core service type has a key.</summary>
    public static string NoKeyedRegistration(string type) => $"no registration of '{type}' has a key";

    /// <summary>
    /// The reason for an <c>IocDiscoverAttribute</c> whose key can be equal to the key of a registration only at run
    /// time: a container does not match them (the case of <c>SGIOC505</c> at a dependency site).
    /// </summary>
    public static string RunTimeKey(string service, string registrations)
        => $"no registration of '{service}' has this key at compile time; at run time it can be equal to the key of these registrations, which the container does not match: {registrations}";

    /// <summary>The reason for <c>Task&lt;T&gt;</c> alone in the service collection extension (a documented difference).</summary>
    public const string TaskNotRegistered = "the service collection extension never registers Task<T>";

    /// <summary>
    /// The outcomes of the resolve calls that no view generates: an invalid combination of wrapper types, and a type
    /// with a part outside the core service type that the generated code cannot name. Closing does not see them, so
    /// a candidate is a closed definition of the view or an open registration that matches the core service type.
    /// </summary>
    /// <param name="definitions">The instance definitions of the view before closing.</param>
    /// <param name="demands">The demands of the view that are not dependency sites.</param>
    /// <param name="hidden">The resolve calls with a part that the generated code cannot name.</param>
    /// <param name="compilation">The compilation for the check of generic constraints, or <see langword="null"/> when no open registration has a constraint.</param>
    /// <returns>The outcome of each such call that has a candidate in the view.</returns>
    public static ImmutableEquatableArray<DemandOutcome> NeverGenerated(IEnumerable<ClosedDefinition> definitions, IEnumerable<Demand> demands, IEnumerable<HiddenCall> hidden, Compilation? compilation)
    {
        Demand[] invalid = [.. demands.Where(static d => !d.Explicit && WrapperRequest.Parse(d.Type) is null)];
        HiddenCall[] calls = [.. hidden];
        if(invalid.Length == 0 && calls.Length == 0)
        {
            return [];
        }

        ClosedDefinition[] view = [.. definitions];
        ConstraintCheck? constraints = compilation is null ? null : new ConstraintCheck(compilation);
        List<DemandOutcome> outcomes = [];
        foreach(Demand demand in invalid)
        {
            if(HasCandidate(view, Innermost(demand.Type), d => SimpleKeyFits(d, demand.Key), null, constraints))
            {
                outcomes.Add(new DemandOutcome(demand, InvalidCombination));
            }
        }

        foreach(HiddenCall call in calls)
        {
            KeyRef? key = call.Demand.Key;
            bool found = WrapperRequest.Parse(call.Demand.Type) is { } request
                ? HasCandidate(view, request.Core, d => Closing.KeyFits(d, request, key), request.KeyType, constraints)
                : HasCandidate(view, Innermost(call.Demand.Type), d => SimpleKeyFits(d, key), null, constraints);
            if(found)
            {
                outcomes.Add(new DemandOutcome(call.Demand, WrapperRequest.Parse(call.Demand.Type) is null ? InvalidCombination : Unnameable(call.Hidden)));
            }
        }

        return outcomes.ToImmutableEquatableArray();
    }

    /// <summary>
    /// SGIOC507 for each resolve call that an output view has a candidate for, when no output view with a candidate
    /// generates the requested type. The message names the first such view with its reason.
    /// </summary>
    /// <param name="calls">The resolve calls with their positions.</param>
    /// <param name="views">The output views, in the order of the messages: the service collection extension, then the containers.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<DiagnosticInfo> Diagnostics(IEnumerable<ResolveCallSite> calls, IReadOnlyList<OutputViewOutcomes> views)
    {
        // The step runs for each change of the compilation: without a view that does not generate a call, it ends here
        if(!views.Any(static v => v.Outcomes.Any(static o => o.Reason is not null)))
        {
            yield break;
        }

        Dictionary<Demand, string?>[] lookups = [.. views.Select(static v =>
        {
            Dictionary<Demand, string?> lookup = [];
            foreach(DemandOutcome outcome in v.Outcomes)
            {
                if(!lookup.ContainsKey(outcome.Demand))
                {
                    lookup[outcome.Demand] = outcome.Reason;
                }
            }

            return lookup;
        })];

        foreach(ResolveCallSite call in calls)
        {
            (string Name, string Reason)? first = null;
            bool generated = false;
            for(int v = 0; v < views.Count && !generated; v++)
            {
                if(!lookups[v].TryGetValue(call.Demand, out string? reason))
                {
                    continue;
                }

                if(reason is null)
                {
                    generated = true;
                }
                else if(first is null)
                {
                    first = (views[v].Name, reason);
                }
            }

            if(!generated && first is (string name, string because))
            {
                string requested = call.Demand.Key is { IsAnyKey: false } key ? $"{TypeNames.Display(call.Demand.Type)} (Key: {KeyNames.Display(key)})" : TypeNames.Display(call.Demand.Type);
                yield return new DiagnosticInfo(Descriptors.ResolveCallWithoutOutput.Id, [requested, name, because], call.FilePath, call.Span);
            }
        }
    }

    /// <summary>
    /// SGIOC508 for each <c>IocDiscoverAttribute</c> whose type no output view generates. An output view that reports an
    /// Error for the demand counts as one that generates it: the attribute gets no warning. The message names the first
    /// output view with its reason.
    /// </summary>
    /// <param name="sites">The attributes with the positions of their type arguments.</param>
    /// <param name="views">The output views, in the order of the messages: the service collection extension, then the containers.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<DiagnosticInfo> DiscoverDiagnostics(IEnumerable<DiscoverSite> sites, IReadOnlyList<OutputViewOutcomes> views)
    {
        // The step runs for each change of the compilation: when each view generates each attribute, it ends here
        if(!views.Any(static v => v.Outcomes.Any(static o => o is { Demand.Explicit: true, Reason: not null })))
        {
            yield break;
        }

        Dictionary<Demand, DemandOutcome>[] lookups = [.. views.Select(static v =>
        {
            Dictionary<Demand, DemandOutcome> lookup = [];
            foreach(DemandOutcome outcome in v.Outcomes)
            {
                if(outcome.Demand.Explicit && !lookup.ContainsKey(outcome.Demand))
                {
                    lookup[outcome.Demand] = outcome;
                }
            }

            return lookup;
        })];

        foreach(DiscoverSite site in sites)
        {
            (string Name, string Reason)? first = null;
            bool silent = false;
            for(int v = 0; v < views.Count && !silent; v++)
            {
                if(!lookups[v].TryGetValue(site.Demand, out DemandOutcome outcome))
                {
                    continue;
                }

                if(outcome.HasError || outcome.Reason is null)
                {
                    silent = true;
                }
                else if(first is null)
                {
                    first = (views[v].Name, outcome.Reason);
                }
            }

            if(!silent && first is (string name, string because))
            {
                string requested = site.Demand.Key is { IsAnyKey: false } key ? $"{TypeNames.Display(site.Demand.Type)} (Key: {KeyNames.Display(key)})" : TypeNames.Display(site.Demand.Type);
                yield return new DiagnosticInfo(Descriptors.DiscoverWithoutOutput.Id, [requested, name, because], site.FilePath, site.Span);
            }
        }
    }

    /// <summary>Whether a registration of the view provides the core service type with a key that fits.</summary>
    private static bool HasCandidate(ClosedDefinition[] view, TypeRef core, Func<ClosedDefinition, bool> keyFits, TypeRef? keyType, ConstraintCheck? constraints)
    {
        foreach(ClosedDefinition definition in view)
        {
            if(!keyFits(definition) || (keyType is not null && (definition.Key is null || !WrapperRequest.MatchesKeyType(definition.Key, keyType))))
            {
                continue;
            }

            if(!definition.IsOpen)
            {
                if(definition.ServiceTypes.Contains(core))
                {
                    return true;
                }

                continue;
            }

            foreach(TypeRef pattern in definition.ServiceTypes)
            {
                TypeRef?[] arguments = new TypeRef?[definition.TypeParameterCount];
                if(Closing.Match(pattern, core, arguments) && constraints?.Fits(definition, arguments!) != false)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The key mode of a call without the grammar: no key, the key of the call, or all keyed for <c>AnyKey</c>.</summary>
    private static bool SimpleKeyFits(ClosedDefinition definition, KeyRef? key)
        => key is { IsAnyKey: true } ? definition.Key is not null : KeyRef.CanonicalOf(definition.Key) == KeyRef.CanonicalOf(key);

    /// <summary>The type inside all wrapper types: the core service type of an invalid combination.</summary>
    private static TypeRef Innermost(TypeRef type)
    {
        while(WrapperTypes.IsWrapper(type))
        {
            type = type is ArrayTypeRef array ? array.Element : ((NamedTypeRef)type).Arguments![^1];
        }

        return type;
    }
}
