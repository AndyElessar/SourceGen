namespace SourceGen.Ioc.TestCase.Extension;

// The registrations of this module itself. Their dependencies are services of the imported module, whose implementation
// types are internal to that module: the composition root creates each instance with the entries of its own module.

/// <summary>The services of the imported module that a service of this module received.</summary>
public interface IExtensionReport
{
    IModuleRepository Repository { get; }

    IModuleSession Session { get; }

    ModuleJournal Journal { get; }

    IModuleStore Store { get; }

    /// <summary>Gets the optional dependency that only the host supplies.</summary>
    IHostExtra? Extra { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionReport)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionReport(
    IModuleRepository repository,
    IModuleSession session,
    ModuleJournal journal,
    [IocInject(Key = "b")] IModuleStore store,
    IHostExtra? extra = null) : IExtensionReport, IDisposable
{
    public IModuleRepository Repository => repository;

    public IModuleSession Session => session;

    public ModuleJournal Journal => journal;

    public IModuleStore Store => store;

    public IHostExtra? Extra => extra;

    public void Dispose() => journal.OnDisposed(nameof(ExtensionReport));
}

/// <summary>A service of this module with a decorator of this module.</summary>
public interface IExtensionGate
{
    /// <summary>Gets the names of the layers from the outermost one, with the values that each one received.</summary>
    string Describe();
}

/// <summary>The instance under the layer depends on a decorator chain of the imported module.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionGate)], Decorators = [typeof(GateCover)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionGate(ModuleJournal journal, [IocInject(Key = IModuleChannel.East)] IModuleChannel channel) : IExtensionGate, IDisposable
{
    public string Describe() => $"gate[{channel.Describe()}]";

    public void Dispose() => journal.OnDisposed(nameof(ExtensionGate));
}

/// <summary>The layer depends on a service of the imported module, and on an optional one that only the host supplies.</summary>
internal sealed class GateCover(IExtensionGate inner, ModuleJournal journal, IModuleVault vault, IHostExtra? extra = null) : IExtensionGate, IDisposable
{
    public string Describe() => $"cover[{vault.HasTheSameSecret},{ExtensionHost.NameOf(extra)}]({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(GateCover));
}

/// <summary>A service of an open registration of this module that the composition root closes.</summary>
public interface IExtensionShelf<T> : IModuleText;

/// <summary>
/// Each dependency closes an open registration of the imported module with the same type argument. The implementation
/// type of the first one is internal to that module, so only a composition root that can write the type argument
/// closes this open registration.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionShelf<>)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionShelf<T>(IModuleCrate<T> crate, IModuleTray<T> tray) : IExtensionShelf<T>
{
    public string Describe() => $"shelf<{ExtensionHost.Name<T>()}>({crate.Describe()},{tray.Describe()})";
}

/// <summary>A service of an open registration of this module that this module also closes with its internal type.</summary>
public interface IExtensionBin<T> : IModuleText;

/// <summary>
/// Each dependency closes an open registration of the imported module that this module can close with its internal
/// type: the closing goes through the two modules.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionBin<>)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionBin<T>(IModuleTray<T> tray, IModuleReel<T> reel, IHostLog<T>? log = null) : IExtensionBin<T>
{
    public string Describe() => $"bin<{ExtensionHost.Name<T>()}>({tray.Describe()},{reel.Describe()},{ExtensionHost.NameOf(log)})";
}

/// <summary>
/// A registration of this module for a service type that the imported module registers too. The name of this type is
/// between the names of the two registrations of that module.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)], Tags = [ModuleTags.Module])]
internal sealed class MiddleBadge : IModuleBadge
{
    public string Name => "extension";
}

/// <summary>
/// An internal service type of this module. The composition root cannot write it: it gets each wrapper type of it from
/// a wrapper entry of this module (Module.Output.spec, "Type entry and wrapper entry").
/// </summary>
internal interface IExtensionSlip
{
    string Describe();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionSlip)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionSlip(IModuleRepository repository) : IExtensionSlip
{
    public string Describe() => $"slip[{ExtensionHost.NameOf(repository.Clock)}]";
}

// The attributes are not in the order of the keys
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IExtensionSlip)], Key = ExtensionHost.Right, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IExtensionSlip)], Key = ExtensionHost.Left, Tags = [ModuleTags.Module])]
internal sealed class KeyedSlip([ServiceKey] string key) : IExtensionSlip
{
    public string Describe() => $"slip:{key}";
}

/// <summary>
/// The wrapper types of two kinds of types that only this module can write: its internal service type, and a service
/// type of the imported module with an internal type argument of this module.
/// </summary>
public interface IExtensionWrappers
{
    string Slip { get; }

    /// <summary>Gets the names of the requests that give the same object as the request for one service.</summary>
    string HaveTheSameSlip { get; }

    /// <summary>Gets the text of each slip of the dictionary, with the keys in order.</summary>
    string Dictionary { get; }

    /// <summary>Gets the text of each slip with a key, in the order of the collection.</summary>
    string AnyKey { get; }

    string Pair { get; }

    string Tray { get; }

    /// <summary>Gets the names of the requests that give the same object as the request for one tray.</summary>
    string HaveTheSameTray { get; }

    /// <summary>Gets the text of each tray of the dictionary, with the keys in order.</summary>
    string Trays { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IExtensionWrappers)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionWrappers(
    IExtensionSlip slip,
    Lazy<IExtensionSlip> lazy,
    Func<IExtensionSlip> func,
    IEnumerable<IExtensionSlip> all,
    IExtensionSlip[] array,
    Task<IExtensionSlip> task,
    IReadOnlyDictionary<string, IExtensionSlip> dictionary,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IExtensionSlip> anyKey,
    [IocInject(Key = ExtensionHost.Left)] KeyValuePair<string, IExtensionSlip> pair,
    IModuleTray<ExtensionDto> tray,
    Lazy<IModuleTray<ExtensionDto>> lazyTray,
    Func<IModuleTray<ExtensionDto>> funcTray,
    IEnumerable<IModuleTray<ExtensionDto>> trays,
    IReadOnlyList<IModuleTray<ExtensionDto>> listOfTrays,
    Task<IModuleTray<ExtensionDto>> taskTray,
    IReadOnlyDictionary<string, IModuleTray<ExtensionDto>> trayDictionary) : IExtensionWrappers
{
    public string Slip => slip.Describe();

    public string HaveTheSameSlip => Same(
        ("lazy", ReferenceEquals(lazy.Value, slip)),
        ("func", ReferenceEquals(func(), slip)),
        ("collection", all.Count() == 1 && ReferenceEquals(all.First(), slip)),
        ("array", array.Length == 1 && ReferenceEquals(array[0], slip)),
        ("task", task.IsCompletedSuccessfully && ReferenceEquals(task.Result, slip)));

    public string Dictionary
        => string.Join(",", dictionary.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));

    public string AnyKey => string.Join(",", anyKey.Select(static slip => slip.Describe()));

    public string Pair => $"{pair.Key}={pair.Value.Describe()}";

    public string Tray => tray.Describe();

    public string HaveTheSameTray => Same(
        ("lazy", ReferenceEquals(lazyTray.Value, tray)),
        ("func", ReferenceEquals(funcTray(), tray)),
        ("collection", trays.Count() == 1 && ReferenceEquals(trays.First(), tray)),
        ("list", listOfTrays.Count == 1 && ReferenceEquals(listOfTrays[0], tray)),
        ("task", taskTray.IsCompletedSuccessfully && ReferenceEquals(taskTray.Result, tray)));

    public string Trays
        => string.Join(",", trayDictionary.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));

    private static string Same(params ReadOnlySpan<(string Name, bool Same)> requests)
    {
        List<string> names = [];
        foreach((string name, bool same) in requests)
        {
            if(same)
            {
                names.Add(name);
            }
        }

        return string.Join(",", names);
    }
}
