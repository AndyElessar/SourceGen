using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>The construction entry of one instance definition of the module (Module.Output.spec, "Construction entry").</summary>
/// <param name="Definition">The closed definition.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleEntry(ClosedDefinition Definition, string Name);

/// <summary>The decorator entry of one decorator type (Module.Output.spec, "Decorator entry").</summary>
/// <param name="Decorator">The decorator, as the first instance definition that uses it has it.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleDecoratorEntry(Decorator Decorator, string Name);

/// <summary>Everything that the code of the module output needs.</summary>
/// <param name="Module">The module class.</param>
/// <param name="Info">The module info.</param>
/// <param name="Entries">The construction entries, in the order of the definitions of the module info.</param>
/// <param name="Decorators">The decorator entries, one for each decorator type, by the sort name of the type.</param>
internal sealed record ModulePlan(ModuleModel Module, ModuleInfo Info, ImmutableEquatableArray<ModuleEntry> Entries, ImmutableEquatableArray<ModuleDecoratorEntry> Decorators);

/// <summary>Builds the module output from the assembly view (Module.Output.spec; Module.Json.spec).</summary>
internal static class ModuleBuilder
{
    /// <summary>The prefix of the name of a construction entry.</summary>
    public const string CreatePrefix = "Create_";

    /// <summary>The prefix of the name of a decorator entry.</summary>
    public const string DecoratePrefix = "Decorate_";

    /// <summary>Builds the module output.</summary>
    /// <param name="module">The module class.</param>
    /// <param name="definitions">The closed definitions of the assembly view.</param>
    /// <param name="merged">The instance definitions of the assembly scope before closing, the open registrations included.</param>
    /// <param name="demands">The demands of the assembly that are not dependency sites.</param>
    /// <param name="imports">The module classes that the assembly scope imports, in the order of the type sort key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The plan of the module output, or <see langword="null"/> when a key is not accessible (SGIOC105).</returns>
    public static ModulePlan? Build(ModuleModel module, ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<ClosedDefinition> merged, ImmutableEquatableArray<Demand> demands, ImmutableEquatableArray<NamedTypeRef> imports, CancellationToken cancellationToken)
    {
        if(InaccessibleKeys(merged).Any() || demands.Any(static d => d.Key is { IsAccessible: false }))
        {
            return null;
        }

        // The module closes nothing itself yet, so there is no derived registration in the output (Module.Json.spec, "Write rules")
        List<ModuleEntry> entries = [];
        List<ModuleDefinition> infos = [];

        // One decorator entry for each decorator type, whatever the number of definitions that use it
        Dictionary<NamedTypeRef, ModuleDecoratorEntry> decorators = [];
        foreach(ClosedDefinition definition in definitions
            .Where(IsSupported)
            .OrderBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModuleEntry entry = new(definition, GeneratedNames.For(CreatePrefix, definition));
            entries.Add(entry);
            foreach(Decorator decorator in definition.Decorators)
            {
                if(!decorators.ContainsKey(decorator.Type))
                {
                    decorators[decorator.Type] = new ModuleDecoratorEntry(decorator, GeneratedNames.For(DecoratePrefix, decorator.Type));
                }
            }

            infos.Add(Definition(entry, decorators));
        }

        ModuleInfo info = new(
            ModuleInfo.CurrentVersion,
            [.. imports],
            Demands(demands),
            infos.ToImmutableEquatableArray(),
            []);
        ImmutableEquatableArray<ModuleDecoratorEntry> decoratorEntries = decorators.Values
            .OrderBy(static d => d.Decorator.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static d => d.Decorator.Type.CanonicalString, StringComparer.Ordinal)
            .ToImmutableEquatableArray();
        return new ModulePlan(module, info, entries.ToImmutableEquatableArray(), decoratorEntries);
    }

    /// <summary>
    /// The keys of the instance definitions of the assembly scope that another assembly cannot write (SGIOC105): the key
    /// of the definition, and each key that a dependency site specifies, also of a decorator. An <c>InheritKey</c> is the
    /// key of the definition. The check covers each definition of the assembly scope before closing: an open registration
    /// is in the module output also when nothing closes it, and a key has no type parameter, so the derived registrations
    /// have the keys of their open registration.
    /// </summary>
    /// <param name="definitions">The instance definitions of the assembly scope before closing.</param>
    /// <returns>The definition, the index of the site in <see cref="ClosedDefinition.Dependencies"/> or -1 for the key of the definition, and the key.</returns>
    public static IEnumerable<(ClosedDefinition Definition, int Site, KeyRef Key)> InaccessibleKeys(ImmutableEquatableArray<ClosedDefinition> definitions)
    {
        foreach(ClosedDefinition definition in definitions)
        {
            if(definition.Key is { IsAccessible: false } key)
            {
                yield return (definition, -1, key);
            }

            for(int i = 0; i < definition.Dependencies.Length; i++)
            {
                if(definition.Dependencies[i] is { KeyMode: SiteKeyMode.Specified, Key: { IsAccessible: false } siteKey })
                {
                    yield return (definition, i, siteKey);
                }
            }
        }
    }

    /// <summary>
    /// Whether the module output has the closed definition. The module output has only the definitions of this assembly,
    /// not those of the modules that it imports (Module.Json.spec, "Root object"). It has only the concrete registrations
    /// whose types are all accessible from another assembly, with decorators that are not generic. The others come in
    /// later slices.
    /// </summary>
    private static bool IsSupported(ClosedDefinition definition)
        => definition.Module is null
            && !definition.IsOpen
            && !definition.IsDerived
            && definition.Decorators.All(static d => d.Type.Arguments is null && d.Type.IsFullyAccessible)
            && definition.Source.Type.IsFullyAccessible
            && definition.Source.Parameters.All(static p => p.Type.IsFullyAccessible)
            && definition.InstanceType.IsFullyAccessible
            && definition.ServiceTypes.All(static t => t.IsFullyAccessible)
            && definition.Dependencies.All(static d => d.Type.IsFullyAccessible);

    /// <summary>
    /// The dependencies of the entry: the dependency sites of the instance itself but the <c>[ServiceKey]</c> parameters,
    /// which the entry supplies. The sites of the decorators belong to their own entries.
    /// </summary>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The index of each dependency in <see cref="ClosedDefinition.Dependencies"/>, in the parameter order of the entry.</returns>
    public static IEnumerable<int> EntryDependencies(ClosedDefinition definition)
        => Enumerable.Range(0, definition.Creation.Dependencies.Length).Where(i => definition.Dependencies[i].KeyMode != SiteKeyMode.ServiceKey);

    private static ModuleDefinition Definition(ModuleEntry entry, Dictionary<NamedTypeRef, ModuleDecoratorEntry> decorators)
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
        ImmutableEquatableArray<int> constructorSites = implementation ? definition.Creation.ConstructorSites : [];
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
                return new ModuleDependency(dependency.Type, dependency.Name)
                {
                    // InheritKey is already the key of the definition (Module.Json.spec, "Dependencies")
                    Key = Key(dependency.KeyIn(definition)),
                    Optional = dependency.Optional != OptionalMode.Required,
                    Constructor = constructorSites.Contains(i),
                };
            }).ToImmutableEquatableArray(),
            Decorators = definition.Decorators.Select(d => Decorator(definition, d, decorators[d.Type].Name)).ToImmutableEquatableArray(),
        };
    }

    /// <summary>
    /// A decorator of the definition (Module.Json.spec, "Decorators"): all its parameters and injected members, the inner
    /// parameter included, and one chain for each service type that it applies to.
    /// </summary>
    private static ModuleDecorator Decorator(ClosedDefinition definition, Decorator decorator, string entry)
    {
        ImmutableEquatableArray<int> constructorSites = decorator.Creation.ConstructorSites;
        ImmutableEquatableArray<ModuleDependency> dependencies = decorator.Dependencies.Select((dependency, i) => new ModuleDependency(dependency.Type, dependency.Name)
        {
            Key = Key(dependency.KeyIn(definition)),
            Optional = dependency.Optional != OptionalMode.Required,
            Constructor = constructorSites.Contains(i),
            ServiceKey = dependency.KeyMode == SiteKeyMode.ServiceKey,
        }).ToImmutableEquatableArray();

        // The service types of the module info do not have the implementation type itself
        int implicitTypes = definition.Source.Kind == SourceKind.Implementation ? 1 : 0;
        List<ModuleChain> chains = [];
        for(int s = implicitTypes; s < definition.ServiceTypes.Length; s++)
        {
            if(decorator.Inner?[s] is >= 0 and int inner)
            {
                chains.Add(new ModuleChain(s - implicitTypes, inner));
            }
        }

        return new ModuleDecorator(decorator.Type, entry, dependencies, chains.ToImmutableEquatableArray())
        {
            Async = decorator.IsAsync,
            Disposable = DisposalOf(decorator.Disposal, Disposal.Sync),
            AsyncDisposable = DisposalOf(decorator.Disposal, Disposal.Async),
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
