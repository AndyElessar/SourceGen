namespace SourceGen.Ioc.TestCase;

/// <summary>
/// An internal service type. The composition root cannot write it: it gets the <see cref="Type"/> from a type entry and
/// creates each wrapper type with a wrapper entry (Module.Output.spec, "Type entry and wrapper entry").
/// </summary>
internal interface IModulePart
{
    string Name { get; }
}

// The declarations are not in the order of the names and of the keys: a collection has the order of the specification
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModulePart)], Tags = [ModuleTags.Module])]
internal sealed class BeamPart : IModulePart
{
    public string Name => "beam";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModulePart)], Tags = [ModuleTags.Module])]
internal sealed class AnchorPart : IModulePart
{
    public string Name => "anchor";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModulePart)], Key = ModuleHost.Right, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModulePart)], Key = ModuleHost.Left, Tags = [ModuleTags.Module])]
internal sealed class KeyedPart([ServiceKey] string key) : IModulePart
{
    public string Name => key;
}

/// <summary>A part that only the host supplies.</summary>
internal sealed class ExternalPart(string name) : IModulePart
{
    public string Name => name;
}

/// <summary>An internal service type that the module does not register.</summary>
internal interface IModuleLog;

internal sealed class ExternalLog : IModuleLog;

/// <summary>A secret that only the host supplies.</summary>
internal sealed class ExternalSecret : IModuleSecret;

/// <summary>
/// The services of the internal types of the module that only the host supplies: with the fallback provider of a
/// container, or as registrations of the user next to the service collection extension.
/// </summary>
public static class ModuleHost
{
    public const string Left = "left";

    public const string Right = "right";

    /// <summary>Adds a part without a key, a part with the key <see cref="Left"/>, and a log.</summary>
    public static void AddExternalServices(IServiceCollection services)
    {
        services.AddSingleton<IModulePart>(new ExternalPart("external"));
        services.AddKeyedSingleton<IModulePart>(Left, new ExternalPart("outer"));
        services.AddSingleton<IModuleLog>(new ExternalLog());
    }

    /// <summary>Adds a secret. The module registers one too.</summary>
    public static void AddExternalSecret(IServiceCollection services) => services.AddSingleton<IModuleSecret>(new ExternalSecret());

    /// <summary>
    /// Gets a collection type that a resolve call of the module asks for (see <c>ModuleLocator</c>). The call has no
    /// tag, so an output without the registrations of the module answers a request for the type too.
    /// </summary>
    public static Type ListOfParts => typeof(IReadOnlyList<IModulePart>);

    /// <summary>Gets the type that only <c>IocDiscover</c> asks for.</summary>
    public static Type LazySecret => typeof(Lazy<IModuleSecret>);

    /// <summary>Gets the names of the parts when <paramref name="service"/> is a collection of parts.</summary>
    public static string? NamesOfParts(object? service) => service is IEnumerable<IModulePart> parts ? ModulePartLists.Names(parts) : null;

    /// <summary>Gets a value indicating whether <paramref name="service"/> is a <c>Lazy</c> whose value is the secret of the host.</summary>
    public static bool IsLazyOfTheExternalSecret(object? service) => service is Lazy<IModuleSecret> { Value: ExternalSecret };
}

/// <summary>The collections of an internal service type that a dependency site of the module asks for.</summary>
public interface IModulePartLists
{
    /// <summary>Gets the names of the parts of each collection type without a key, one text for each collection type.</summary>
    IReadOnlyList<string> Each { get; }

    /// <summary>Gets a value indicating whether each collection type has the same instances.</summary>
    bool HaveTheSameParts { get; }

    string Keyed { get; }

    string AnyKey { get; }

    /// <summary>Gets the names of the values of the collection of <c>Lazy</c>.</summary>
    string Lazies { get; }

    int Logs { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModulePartLists)], Tags = [ModuleTags.Module])]
internal sealed class ModulePartLists(
    IEnumerable<IModulePart> enumerable,
    IModulePart[] array,
    IReadOnlyList<IModulePart> readOnlyList,
    IList<IModulePart> list,
    ICollection<IModulePart> collection,
    IReadOnlyCollection<IModulePart> readOnlyCollection,
    [IocInject(Key = ModuleHost.Left)] IEnumerable<IModulePart> keyed,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IReadOnlyList<IModulePart> anyKey,
    IEnumerable<Lazy<IModulePart>> lazies,
    IReadOnlyList<IModuleLog> logs) : IModulePartLists
{
    private IEnumerable<IModulePart>[] All => [enumerable, array, readOnlyList, list, collection, readOnlyCollection];

    public IReadOnlyList<string> Each => [.. All.Select(Names)];

    public bool HaveTheSameParts => All.All(parts => parts.SequenceEqual(array, ReferenceEqualityComparer.Instance));

    public string Keyed => Names(keyed);

    public string AnyKey => Names(anyKey);

    public string Lazies => Names(lazies.Select(static lazy => lazy.Value));

    public int Logs => logs.Count;

    internal static string Names(IEnumerable<IModulePart> parts) => string.Join(",", parts.Select(static part => part.Name));
}

/// <summary>An internal Singleton. Its constructor throws when <see cref="ModuleFailure.IsOn"/> is set on the thread.</summary>
internal interface IModuleGauge;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleGauge)], Tags = [ModuleTags.Module])]
internal sealed class ModuleGauge : IModuleGauge
{
    public ModuleGauge(ModuleJournal journal)
    {
        ModuleFailure.ThrowIfOn();
        journal.OnCreated(nameof(ModuleGauge));
    }
}

/// <summary>An internal Transient. Its constructor throws when <see cref="ModuleFailure.IsOn"/> is set on the thread.</summary>
internal interface IModuleProbe;

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleProbe)], Tags = [ModuleTags.Module])]
internal sealed class ModuleProbe : IModuleProbe
{
    public ModuleProbe() => ModuleFailure.ThrowIfOn();
}

/// <summary>An argument that the caller of a <c>Func</c> supplies. No output registers it.</summary>
internal sealed class ModuleArg(string label)
{
    public string Label => label;
}

internal interface IModuleJob
{
    string Describe();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleJob)], Tags = [ModuleTags.Module])]
internal sealed class ModuleJob(ModuleArg arg, int count, [IocInject(Key = ModuleHost.Left)] IModulePart part) : IModuleJob
{
    public string Describe() => $"{arg.Label}:{count}:{part.Name}";
}

/// <summary>
/// The wrapper types of internal service types. The members return <see cref="object"/>, because the composition root
/// cannot write the types.
/// </summary>
public interface IModuleWrappers
{
    object GaugeOfLazy();

    object GaugeOfFunc();

    object ProbeOfLazy();

    object ProbeOfFunc();

    string KeyedLazy { get; }

    string KeyedFunc { get; }

    bool TaskIsCompleted { get; }

    string Task { get; }

    string LazyTask { get; }

    string Job(string label, int count);
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleWrappers)], Tags = [ModuleTags.Module])]
internal sealed class ModuleWrappers(
    Lazy<IModuleGauge> lazyGauge,
    Func<IModuleGauge> funcGauge,
    Lazy<IModuleProbe> lazyProbe,
    Func<IModuleProbe> funcProbe,
    [IocInject(Key = ModuleHost.Left)] Lazy<IModulePart> keyedLazy,
    [IocInject(Key = ModuleHost.Left)] Func<IModulePart> keyedFunc,
    [IocInject(Key = ModuleHost.Right)] Task<IModulePart> task,
    [IocInject(Key = ModuleHost.Right)] Lazy<Task<IModulePart>> lazyTask,
    Func<ModuleArg, int, IModuleJob> job) : IModuleWrappers
{
    public object GaugeOfLazy() => lazyGauge.Value;

    public object GaugeOfFunc() => funcGauge();

    public object ProbeOfLazy() => lazyProbe.Value;

    public object ProbeOfFunc() => funcProbe();

    public string KeyedLazy => keyedLazy.Value.Name;

    public string KeyedFunc => keyedFunc().Name;

    public bool TaskIsCompleted => task.IsCompletedSuccessfully && lazyTask.Value.IsCompletedSuccessfully;

    public string Task => task.Result.Name;

    public string LazyTask => lazyTask.Value.Result.Name;

    public string Job(string label, int count) => job(new ModuleArg(label), count).Describe();
}

/// <summary>The pairs and the dictionaries of an internal service type.</summary>
public interface IModulePartMaps
{
    string Pair { get; }

    /// <summary>Gets the pairs of the collection of pairs, in the order of the collection.</summary>
    string Pairs { get; }

    string ReadOnlyDictionary { get; }

    string Dictionary { get; }

    string Lazies { get; }

    string Keyed { get; }

    /// <summary>Gets the number of the parts whose key has an internal type. A key of the module cannot have such a type.</summary>
    int WithInternalKey { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModulePartMaps)], Tags = [ModuleTags.Module])]
internal sealed class ModulePartMaps(
    [IocInject(Key = ModuleHost.Left)] KeyValuePair<string, IModulePart> pair,
    IEnumerable<KeyValuePair<string, IModulePart>> pairs,
    IReadOnlyDictionary<string, IModulePart> readOnlyDictionary,
    IDictionary<string, IModulePart> dictionary,
    Dictionary<string, Lazy<IModulePart>> lazies,
    [IocInject(Key = ModuleHost.Right)] IReadOnlyDictionary<string, IModulePart> keyed,
    IReadOnlyDictionary<ModuleArg, IModulePart> withInternalKey) : IModulePartMaps
{
    public string Pair => Describe([pair]);

    /// <summary>Gets the pairs of the collection in its order. A collection has an order, and a dictionary does not.</summary>
    public string Pairs => string.Join(",", pairs.Select(static pair => $"{pair.Key}={pair.Value.Name}"));

    public string ReadOnlyDictionary => Describe(readOnlyDictionary);

    public string Dictionary => Describe(dictionary);

    public string Lazies => Describe(lazies.Select(static pair => KeyValuePair.Create(pair.Key, pair.Value.Value)));

    public string Keyed => Describe(keyed);

    public int WithInternalKey => withInternalKey.Count;

    /// <summary>The order of a dictionary has no meaning, so the text has the keys in order.</summary>
    internal static string Describe(IEnumerable<KeyValuePair<string, IModulePart>> pairs)
        => string.Join(",", pairs.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Name}"));
}

/// <summary>
/// Requests by <see cref="Type"/> at run time for internal types. Each call that shows its type is a demand of the
/// module, and the composition root answers it with the <see cref="Type"/> of a type entry.
/// </summary>
public interface IModuleLocator
{
    string Parts { get; }

    string KeyedPart { get; }

    string List { get; }

    string Dictionary { get; }

    /// <summary>Gets the number of the gauges in a collection type that only a resolve call asks for.</summary>
    int Gauges { get; }

    /// <summary>Gets a value indicating whether the <c>Lazy</c> that only <c>IocDiscover</c> asks for has the registered secret.</summary>
    bool DiscoveredLazyHasTheSecret { get; }

    /// <summary>Gets a value indicating whether the internal implementation type is a service type of its own instance.</summary>
    bool ImplementationTypeIsTheGauge { get; }

    bool KnowsTheTypes { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleLocator)], Tags = [ModuleTags.Module])]
internal sealed class ModuleLocator(IServiceProvider provider, IServiceProviderIsService isService) : IModuleLocator
{
    public string Parts => ModulePartLists.Names(provider.GetServices<IModulePart>());

    public string KeyedPart => provider.GetRequiredKeyedService<IModulePart>(ModuleHost.Right).Name;

    public string List => ModulePartLists.Names(provider.GetRequiredService<IReadOnlyList<IModulePart>>());

    public string Dictionary => ModulePartMaps.Describe(provider.GetRequiredService<IReadOnlyDictionary<string, IModulePart>>());

    public int Gauges => provider.GetRequiredService<IReadOnlyCollection<IModuleGauge>>().Count;

    public bool DiscoveredLazyHasTheSecret
    {
        get
        {
            // The variable hides the type from the generator, so only IocDiscover is a demand for it
            Type lazy = typeof(Lazy<IModuleSecret>);
            return provider.GetService(lazy) is Lazy<IModuleSecret> { Value: ModuleSecret secret }
                && ReferenceEquals(secret, provider.GetRequiredService<IModuleSecret>());
        }
    }

    public bool ImplementationTypeIsTheGauge
        => ReferenceEquals(provider.GetRequiredService<ModuleGauge>(), provider.GetRequiredService<IModuleGauge>());

    public bool KnowsTheTypes
    {
        get
        {
            Type[] types = [typeof(IModulePart), typeof(IReadOnlyList<IModulePart>), typeof(IModuleGauge), typeof(ModuleGauge), typeof(Lazy<IModuleGauge>)];
            return types.All(isService.IsService);
        }
    }
}

/// <summary>A service of an open generic that only the host registers.</summary>
public interface IHostLog<T>;

public interface IModuleAudit
{
    /// <summary>Gets the log of an internal type argument, or <see langword="null"/> when the host does not supply it.</summary>
    object? Log { get; }

    /// <summary>Gets a value indicating whether the optional <c>Lazy</c> of the internal log has a value.</summary>
    bool HasLazy { get; }

    /// <summary>Gets a value indicating whether the optional <c>Func</c> of the internal log has a value.</summary>
    bool HasFunc { get; }

    /// <summary>Gets the log of the <c>Lazy</c>, or <see langword="null"/> when the host does not supply a log.</summary>
    object? LogOfLazy();

    /// <summary>Gets the log of the <c>Func</c>, or <see langword="null"/> when the host does not supply a log.</summary>
    object? LogOfFunc();
}

/// <summary>
/// The module has no registration for the dependencies, and their types have an internal type. The composition root
/// asks the fallback provider or MS.DI for them with the <see cref="Type"/> of a type entry. An optional wrapper has a
/// value when the composition root can ask for the service: the wrapper then asks, and it can get nothing.
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleAudit)], Tags = [ModuleTags.Module])]
internal sealed class ModuleAudit(IHostLog<ModuleAudit>? log = null, Lazy<IModuleLog>? lazyLog = null, Func<IModuleLog>? funcLog = null) : IModuleAudit
{
    public object? Log => log;

    public bool HasLazy => lazyLog is not null;

    public bool HasFunc => funcLog is not null;

    public object? LogOfLazy() => lazyLog?.Value;

    public object? LogOfFunc() => funcLog?.Invoke();
}
