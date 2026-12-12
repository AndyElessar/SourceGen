using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>The construction entry of one instance definition of the module (Module.Output.spec, "Construction entry").</summary>
/// <param name="Definition">The closed definition.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleEntry(ClosedDefinition Definition, string Name);

/// <summary>Everything that the code of the module output needs.</summary>
/// <param name="Module">The module class.</param>
/// <param name="Info">The module info.</param>
/// <param name="Entries">The construction entries, in the order of the definitions of the module info.</param>
internal sealed record ModulePlan(ModuleModel Module, ModuleInfo Info, ImmutableEquatableArray<ModuleEntry> Entries);

/// <summary>Builds the module output from the assembly view (Module.Output.spec; Module.Json.spec).</summary>
internal static class ModuleBuilder
{
    /// <summary>The prefix of the name of a construction entry.</summary>
    public const string CreatePrefix = "Create_";

    /// <summary>Builds the module output.</summary>
    /// <param name="module">The module class.</param>
    /// <param name="definitions">The closed definitions of the assembly view.</param>
    /// <param name="demands">The demands of the assembly that are not dependency sites.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The plan of the module output.</returns>
    public static ModulePlan Build(ModuleModel module, ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<Demand> demands, CancellationToken cancellationToken)
    {
        // The module closes nothing itself yet, so there is no derived registration in the output (Module.Json.spec, "Write rules")
        List<ModuleEntry> entries = [];
        List<ModuleDefinition> infos = [];
        foreach(ClosedDefinition definition in definitions
            .Where(IsSupported)
            .OrderBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModuleEntry entry = new(definition, GeneratedNames.For(CreatePrefix, definition));
            entries.Add(entry);
            infos.Add(Definition(entry));
        }

        ModuleInfo info = new(
            ModuleInfo.CurrentVersion,
            [],
            Demands(demands),
            infos.ToImmutableEquatableArray(),
            []);
        return new ModulePlan(module, info, entries.ToImmutableEquatableArray());
    }

    /// <summary>
    /// Whether the module output has the closed definition. The module output has only the concrete registrations without
    /// decorators whose types are all accessible from another assembly. The others come in later slices.
    /// </summary>
    private static bool IsSupported(ClosedDefinition definition)
        => !definition.IsOpen
            && !definition.IsDerived
            && definition.Decorators.Length == 0
            && definition.Source.Type.IsFullyAccessible
            && definition.Source.Parameters.All(static p => p.Type.IsFullyAccessible)
            && definition.InstanceType.IsFullyAccessible
            && definition.ServiceTypes.All(static t => t.IsFullyAccessible)
            && definition.Dependencies.All(static d => d.Type.IsFullyAccessible);

    /// <summary>The dependencies of the entry: all dependency sites but the <c>[ServiceKey]</c> parameters, which the entry supplies.</summary>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The index of each dependency in <see cref="ClosedDefinition.Dependencies"/>, in the parameter order of the entry.</returns>
    public static IEnumerable<int> EntryDependencies(ClosedDefinition definition)
        => Enumerable.Range(0, definition.Dependencies.Length).Where(i => definition.Dependencies[i].KeyMode != SiteKeyMode.ServiceKey);

    private static ModuleDefinition Definition(ModuleEntry entry)
    {
        ClosedDefinition definition = entry.Definition;
        DefinitionSource source = definition.Source;
        ModuleId id = source.Kind switch
        {
            SourceKind.Implementation => new ModuleId(source.Type),
            SourceKind.Factory => new ModuleId(source.Type, source.Member)
            {
                Arity = source.Arity,
                Parameters = source.Parameters.Select(static p => p.Type).ToImmutableEquatableArray(),
                RefKinds = source.Parameters.Select(static p => RefKind(p.Prefix)).ToImmutableEquatableArray(),
                Arguments = source.Arguments,
            },
            _ => new ModuleId(source.Type, source.Member),
        };

        bool implementation = source.Kind == SourceKind.Implementation;
        int constructorParameters = implementation ? definition.Creation.ConstructorParameters.Length : 0;
        return new ModuleDefinition(source.Kind, id, definition.Lifetime, entry.Name)
        {
            Key = Key(definition.Key),
            InstanceType = implementation ? null : definition.InstanceType,

            // The implementation type itself is implicit: it is the id (Module.Json.spec, "Instance definitions")
            ServiceTypes = implementation ? definition.ServiceTypes.Skip(1).ToImmutableEquatableArray() : definition.ServiceTypes,
            Tags = definition.Tags ?? [],
            Async = definition.HasAsyncCreation,
            Disposable = DisposalOf(definition.Disposal, Disposal.Sync),
            AsyncDisposable = DisposalOf(definition.Disposal, Disposal.Async),
            Dependencies = EntryDependencies(definition).Select(i =>
            {
                Dependency dependency = definition.Dependencies[i];
                return new ModuleDependency(dependency.Type)
                {
                    // InheritKey is already the key of the definition (Module.Json.spec, "Dependencies")
                    Key = Key(dependency.KeyIn(definition)),
                    Optional = dependency.Optional != OptionalMode.Required,
                    Constructor = i < constructorParameters,
                };
            }).ToImmutableEquatableArray(),
        };
    }

    // An interface that the type is known to implement is "yes", also when a factory checks the others at run time
    private static ModuleDisposal DisposalOf(Disposal disposal, Disposal known)
        => (disposal & known) != 0 ? ModuleDisposal.Yes : (disposal & Disposal.Runtime) != 0 ? ModuleDisposal.Runtime : ModuleDisposal.No;

    private static ImmutableEquatableArray<ModuleDemand> Demands(ImmutableEquatableArray<Demand> demands)
        => demands
            .Where(static d => !d.Unnameable && d.Type.IsFullyAccessible)
            .Select(static d => new ModuleDemand(d.Type, d.Key is null ? DemandMode.None : d.Key.IsAnyKey ? DemandMode.AllKeyed : DemandMode.Key, d.Key is { IsAnyKey: false } key ? Key(key) : null))
            .Distinct()
            .OrderBy(static d => d.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static d => d.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static d => d.Mode)
            .ThenBy(static d => d.Key is null ? string.Empty : $"{(d.Key.Kind == KeyKind.Value ? 'V' : 'S')}|{d.Key.Type.CanonicalString}|{d.Key.Text}", StringComparer.Ordinal)
            .ToImmutableEquatableArray();

    private static ModuleKey? Key(KeyRef? key)
        => key is null ? null : new ModuleKey(key.Kind, key.Type, key.Text, key.Kind == KeyKind.Symbol ? key.ValueType : null);

    private static ModuleRefKind RefKind(string prefix) => prefix switch
    {
        "in " => ModuleRefKind.In,
        "ref readonly " => ModuleRefKind.RefReadonly,
        "ref " => ModuleRefKind.Ref,
        "out " => ModuleRefKind.Out,
        _ => ModuleRefKind.None,
    };
}
