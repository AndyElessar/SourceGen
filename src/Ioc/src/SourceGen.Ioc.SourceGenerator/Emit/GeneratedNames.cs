using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// The names of generated members. A name is a prefix, the short type name, and an FNV-1a hash of the sort name and the
/// key (Module.Output.spec, "Construction entry"). The hash is stable across processes, so the output is deterministic.
/// </summary>
internal static class GeneratedNames
{
    /// <summary>Gets the name of a member that belongs to <paramref name="definition"/>.</summary>
    /// <param name="prefix">The prefix, for example <c>__Create_</c>.</param>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, ClosedDefinition definition)
    {
        string source = Identity(definition);
        string identity = definition.Key is { } key ? $"{source}|{key.Canonical}" : source;
        return $"{prefix}{ShortName(definition.Source)}_{Fnv1a(identity):x8}";
    }

    /// <summary>Gets the name of a member that belongs to a decorator type, for example its decorator entry in a module.</summary>
    /// <param name="prefix">The prefix, for example <c>Decorate_</c>.</param>
    /// <param name="decorator">The decorator type.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, NamedTypeRef decorator)
        => $"{prefix}{ShortName(decorator)}_{Fnv1a(decorator.CanonicalString):x8}";

    /// <summary>
    /// Gets the name of a decorator entry of a module. A closed decorator of an open registration of an imported module
    /// calls the entry of that module, so the same decorator type of this assembly has another entry.
    /// </summary>
    /// <param name="prefix">The prefix, for example <c>Decorate_</c>.</param>
    /// <param name="decorator">The decorator type.</param>
    /// <param name="module">The module class of an imported decorator, or <see langword="null"/> for a decorator of this assembly.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, NamedTypeRef decorator, NamedTypeRef? module)
        => module is null ? For(prefix, decorator) : $"{prefix}{ShortName(decorator)}_{Fnv1a($"{decorator.CanonicalString}|{module.CanonicalString}"):x8}";

    /// <summary>Gets the name of a member that belongs to a type, for example its type entry in a module.</summary>
    /// <param name="prefix">The prefix, for example <c>Type_</c>.</param>
    /// <param name="type">The type.</param>
    /// <returns>The member name.</returns>
    public static string ForType(string prefix, TypeRef type)
        => $"{prefix}{ShortName(type)}_{Fnv1a(type.CanonicalString):x8}";

    /// <summary>
    /// Gets the name of a member that belongs to a list of types: the visitor interface and the accept entry of the
    /// hidden types of a module. One type gives the name of <see cref="ForType(string, TypeRef)"/>.
    /// </summary>
    /// <param name="prefix">The prefix, for example <c>Accept_</c>.</param>
    /// <param name="types">The types.</param>
    /// <returns>The member name.</returns>
    public static string ForTypes(string prefix, IReadOnlyList<NamedTypeRef> types)
        => types.Count == 1
            ? ForType(prefix, types[0])
            : $"{prefix}{string.Join("_", types.Select(static t => ShortName(t)))}_{Fnv1a(string.Join("|", types.Select(static t => t.CanonicalString))):x8}";

    /// <summary>
    /// Gets the name of a member that belongs to a type and its owner: a type entry of a module whose type mentions the
    /// type parameters of an open registration. The same type with two owners gives two names.
    /// </summary>
    /// <param name="prefix">The prefix, for example <c>Type_</c>.</param>
    /// <param name="type">The type.</param>
    /// <param name="owner">The name of the construction entry of the owner, or <see langword="null"/> for a type without an owner.</param>
    /// <returns>The member name.</returns>
    public static string ForType(string prefix, TypeRef type, string? owner)
        => owner is null ? ForType(prefix, type) : $"{prefix}{ShortName(type)}_{Fnv1a($"{type.CanonicalString}|{owner}"):x8}";

    /// <summary>Gets the name of a member that belongs to a collection.</summary>
    /// <param name="prefix">The prefix, for example <c>__All_</c>.</param>
    /// <param name="collection">The collection.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, CollectionPlan collection)
        => $"{prefix}{ShortName(collection.Element)}_{Fnv1a($"{collection.Element.CanonicalString}|{collection.KeyIdentity}"):x8}";

    /// <summary>Gets the name of a member that belongs to a wrapper.</summary>
    /// <param name="prefix">The prefix, for example <c>__Wrap_</c>.</param>
    /// <param name="wrapper">The wrapper.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, WrapperPlan wrapper)
        => $"{prefix}{ShortName(wrapper.Type)}{ShortName(wrapper.Request.Core)}_{Fnv1a(wrapper.Identity):x8}";

    /// <summary>
    /// Gets the name of a member that creates a closed definition with the arguments of a <c>Func&lt;A1, ..., An, T&gt;</c>.
    /// The arguments decide the mapping, so <c>Func&lt;A..., T&gt;</c> and <c>Func&lt;A..., Task&lt;T&gt;&gt;</c> share it.
    /// </summary>
    /// <param name="prefix">The prefix, for example <c>__CreateWith_</c>.</param>
    /// <param name="definition">The closed definition.</param>
    /// <param name="arguments">The argument types of the <c>Func</c>.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, ClosedDefinition definition, ImmutableEquatableArray<TypeRef> arguments)
    {
        string identity = $"{Identity(definition)}|{KeyRef.CanonicalOf(definition.Key)}|{string.Join(",", arguments.Select(static a => a.CanonicalString))}";
        return $"{prefix}{ShortName(definition.Source)}_{Fnv1a(identity):x8}";
    }

    /// <summary>Gets the name of a member that belongs to the decorator chain of a service type of a closed definition.</summary>
    /// <param name="prefix">The prefix, for example <c>__Chain_</c>.</param>
    /// <param name="definition">The closed definition.</param>
    /// <param name="serviceType">The service type of the chain.</param>
    /// <returns>The member name.</returns>
    public static string ForChain(string prefix, ClosedDefinition definition, TypeRef serviceType)
    {
        string identity = $"{Identity(definition)}|{KeyRef.CanonicalOf(definition.Key)}|{serviceType.CanonicalString}";
        return $"{prefix}{ShortName(definition.Source)}_{ShortName(serviceType)}_{Fnv1a(identity):x8}";
    }

    /// <summary>Gets the name of a member that belongs to a <c>KeyValuePair</c>.</summary>
    /// <param name="prefix">The prefix, for example <c>__Pair_</c>.</param>
    /// <param name="pair">The pair.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, PairPlan pair)
        => $"{prefix}{ShortName(pair.Request.Core)}_{Fnv1a(pair.Identity):x8}";

    /// <summary>Gets the name of a member that belongs to a collection of pairs or a dictionary.</summary>
    /// <param name="prefix">The prefix, for example <c>__Keyed_</c>.</param>
    /// <param name="keyed">The collection of pairs or the dictionary.</param>
    /// <returns>The member name.</returns>
    public static string For(string prefix, KeyedCollectionPlan keyed)
        => $"{prefix}{ShortName(keyed.Request.Core)}_{Fnv1a(keyed.Identity):x8}";

    /// <summary>
    /// The source of a closed definition in the hash. A derived registration that has a suppressor is in one output
    /// together with the suppressor, which has the same source and key, so its text has a prefix.
    /// </summary>
    private static string Identity(ClosedDefinition definition)
        => definition.SuppressorTags is null ? definition.Source.CanonicalString : $"derived:{definition.Source.CanonicalString}";

    /// <summary>The short name of a source: the implementation type, or the containing type and the member.</summary>
    /// <remarks>An explicit interface implementation, whose name contains dots, is not a valid source (SGIOC026).</remarks>
    private static string ShortName(DefinitionSource source)
        => source.Kind == SourceKind.Implementation ? ShortName(source.Type) : $"{ShortName(source.Type)}_{source.Member}";

    /// <summary>The short name of a type: the name of a named type without its namespace and arity.</summary>
    private static string ShortName(TypeRef type)
    {
        switch(type)
        {
            case NamedTypeRef named:
                string metadataName = named.MetadataName;
                int start = Math.Max(metadataName.LastIndexOf('.'), metadataName.LastIndexOf('+')) + 1;
                int tick = metadataName.IndexOf('`', start);
                return tick >= 0 ? metadataName[start..tick] : metadataName[start..];
            case ArrayTypeRef array:
                return ShortName(array.Element) + "Array";
            default:
                return "T";
        }
    }

    /// <summary>The 32-bit FNV-1a hash of the UTF-16 code units of <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The hash.</returns>
    public static uint Fnv1a(string value)
    {
        uint hash = 2166136261;
        foreach(char c in value)
        {
            hash = (hash ^ (byte)c) * 16777619;
            hash = (hash ^ (byte)(c >> 8)) * 16777619;
        }

        return hash;
    }
}
