namespace SourceGen.Ioc.TestCase;

/// <summary>A service of an asynchronous instance definition. An output gives only its task.</summary>
public interface IModuleFeed
{
    /// <summary>Gets a value indicating whether the asynchronous injection method got the dependency of the constructor.</summary>
    bool Ready { get; }

    /// <summary>Gets the injection methods in the order in which the entry called them.</summary>
    string Steps { get; }

    IHostExtra? Extra { get; }
}

/// <summary>
/// The construction entry returns a task. It awaits the asynchronous injection method after the synchronous one
/// (Module.Output.spec, "Construction entry").
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleFeed)], Tags = [ModuleTags.Module])]
internal sealed class ModuleFeed(ModuleJournal journal, IHostClock clock, IHostExtra? extra = null) : IModuleFeed, IDisposable
{
    public bool Ready { get; private set; }

    public string Steps { get; private set; } = string.Empty;

    public IHostExtra? Extra => extra;

    [IocInject]
    internal async Task InitAsync(IHostClock injected)
    {
        await Task.Yield();
        Steps += "async;";
        Ready = ReferenceEquals(injected, clock);
    }

    /// <summary>It records the step before its first await: the entry calls it only after the task of the method before it ends.</summary>
    [IocInject]
    internal async Task LaterAsync()
    {
        Steps += "later;";
        await Task.Yield();
    }

    [IocInject]
    internal void Init() => Steps += "sync;";

    public void Dispose() => journal.OnDisposed(nameof(ModuleFeed));
}

public interface IModuleStream
{
    bool Ready { get; }
}

/// <summary>A Scoped asynchronous service that implements only <see cref="IAsyncDisposable"/>.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleStream)], Tags = [ModuleTags.Module])]
internal sealed class ModuleStream(ModuleJournal journal) : IModuleStream, IAsyncDisposable
{
    public bool Ready { get; private set; }

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(ModuleStream));
        return default;
    }
}

public interface IModuleTicket
{
    bool Ready { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleTicket)], Tags = [ModuleTags.Module])]
internal sealed class ModuleTicket : IModuleTicket
{
    public bool Ready { get; private set; }

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }
}

/// <summary>A service of an asynchronous factory. Its type does not show that the object is disposable.</summary>
public interface IModuleDigest
{
    IHostClock Clock { get; }
}

internal sealed class ModuleDigest(ModuleJournal journal, IHostClock clock) : IModuleDigest, IDisposable
{
    public IHostClock Clock => clock;

    public void Dispose() => journal.OnDisposed(nameof(ModuleDigest));
}

/// <summary>The services of both assemblies in one collection of tasks: each assembly has synchronous and asynchronous candidates.</summary>
public interface IModuleSignal
{
    public const string ModuleQuick = "module-quick";

    public const string ModuleSlow = "module-slow";

    public const string HostQuick = "host-quick";

    public const string HostSlow = "host-slow";

    string Name { get; }
}

// The declarations are not in the order of the names: a collection has the order of the specification
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Tags = [ModuleTags.Module])]
internal sealed class ModuleSlowSignal : IModuleSignal
{
    public string Name { get; private set; } = "not ready";

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Name = IModuleSignal.ModuleSlow;
    }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Tags = [ModuleTags.Module])]
internal sealed class ModuleQuickSignal : IModuleSignal
{
    public string Name => IModuleSignal.ModuleQuick;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.ModuleQuick, Tags = [ModuleTags.Module])]
internal sealed class KeyedSignal([ServiceKey] string key) : IModuleSignal
{
    public string Name => key;
}

/// <summary>Asynchronous factories on an internal class: only the entries of the module can call them.</summary>
internal static class ModuleAsyncSources
{
    [IocFactory(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
    internal static async Task<IModuleDigest> CreateDigestAsync(ModuleJournal journal, IHostClock clock)
    {
        await Task.Yield();
        return new ModuleDigest(journal, clock);
    }

    /// <summary>The result of the task is <see langword="null"/>.</summary>
    [IocFactory(ServiceLifetime.Transient, Key = ModuleObjects.NullKey, Tags = [ModuleTags.Module])]
    internal static Task<IModuleDigest> CreateNoResultAsync() => Task.FromResult<IModuleDigest>(null!);

    /// <summary>The method returns no task.</summary>
    [IocFactory(ServiceLifetime.Transient, Key = ModuleObjects.NoTaskKey, Tags = [ModuleTags.Module])]
    internal static Task<IModuleDigest> CreateNoTaskAsync() => null!;

    [IocFactory(ServiceLifetime.Singleton, Key = IModuleSignal.ModuleSlow, Tags = [ModuleTags.Module])]
    internal static async Task<IModuleSignal> CreateSignalAsync([ServiceKey] string key)
    {
        await Task.Yield();
        return new KeyedSignal(key);
    }

    /// <summary>The service type is internal, and the type does not show that the object is disposable.</summary>
    [IocFactory(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
    internal static async Task<IModuleCursor> CreateCursorAsync(ModuleJournal journal)
    {
        await Task.Yield();
        return new ModuleCursor(journal);
    }
}

/// <summary>
/// A service whose asynchronous injection method fails while <see cref="ModuleJournal.AsyncFailure"/> has an exception.
/// The asynchronous entry then disposes the instance: it awaits <c>DisposeAsync</c> when the instance has it.
/// </summary>
public interface IModuleAsyncFragile
{
    public const string Disposable = "disposable";

    public const string AsyncDisposable = "async-disposable";

    public const string ThrowingDisposable = "throwing-disposable";
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleAsyncFragile)], Key = IModuleAsyncFragile.Disposable, Tags = [ModuleTags.Module])]
internal sealed class AsyncFragileDisposable(ModuleJournal journal) : IModuleAsyncFragile, IDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
    }

    public void Dispose() => journal.OnDisposed(nameof(AsyncFragileDisposable));
}

/// <summary>
/// It has the two kinds of disposal. <c>DisposeAsync</c> records the disposal only after a delay, so the record exists
/// at the end of the task of the entry only when the entry awaited the disposal.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleAsyncFragile)], Key = IModuleAsyncFragile.AsyncDisposable, Tags = [ModuleTags.Module])]
internal sealed class AsyncFragileAsyncDisposable(ModuleJournal journal) : IModuleAsyncFragile, IDisposable, IAsyncDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
    }

    public void Dispose() => journal.OnDisposed(nameof(AsyncFragileAsyncDisposable) + "." + nameof(Dispose));

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed(nameof(AsyncFragileAsyncDisposable) + "." + nameof(DisposeAsync));
    }
}

/// <summary>The disposal fails too. The entry loses that exception, and the task has the first one.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleAsyncFragile)], Key = IModuleAsyncFragile.ThrowingDisposable, Tags = [ModuleTags.Module])]
internal sealed class AsyncFragileThrowingDisposable(ModuleJournal journal) : IModuleAsyncFragile, IAsyncDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed(nameof(AsyncFragileThrowingDisposable));
        throw new NotSupportedException("The disposal failed.");
    }
}

/// <summary>
/// An internal service type of an asynchronous instance definition. The composition root has its task as a task of
/// <see cref="object"/>, and creates the task of the type with a wrapper entry (Container.Output.spec, "Imported
/// instance definitions"; ServiceCollection.Output.spec, "Asynchronous closed definitions").
/// </summary>
internal interface IModuleIndex
{
    bool Ready { get; }
}

/// <summary>The disposal of the root disposes it, so the root does not keep the task of the service type.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleIndex)], Tags = [ModuleTags.Module])]
internal sealed class ModuleIndex : IModuleIndex, IDisposable
{
    private readonly ModuleJournal journal;

    public ModuleIndex(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(nameof(ModuleIndex));
    }

    public bool Ready { get; private set; }

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }

    public void Dispose() => journal.OnDisposed(nameof(ModuleIndex));
}

internal interface IModuleAtlas;

/// <summary>It needs no disposal: the disposal of a container keeps it and the task of its service type.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleAtlas)], Tags = [ModuleTags.Module])]
internal sealed class ModuleAtlas : IModuleAtlas
{
    [IocInject]
    internal async Task InitAsync() => await Task.Yield();
}

internal interface IModuleMemo;

/// <summary>A Scoped service that needs no disposal: the disposal of a scope keeps it and the task of its service type.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleMemo)], Tags = [ModuleTags.Module])]
internal sealed class ModuleMemo : IModuleMemo
{
    [IocInject]
    internal async Task InitAsync() => await Task.Yield();
}

/// <summary>A Scoped service of an asynchronous factory (see <see cref="ModuleAsyncSources.CreateCursorAsync"/>).</summary>
internal interface IModuleCursor;

internal sealed class ModuleCursor : IModuleCursor, IAsyncDisposable
{
    private readonly ModuleJournal journal;

    public ModuleCursor(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(nameof(ModuleCursor));
    }

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(ModuleCursor));
        return default;
    }
}

internal interface IModuleAsyncJob
{
    string Label { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleAsyncJob)], Tags = [ModuleTags.Module])]
internal sealed class ModuleAsyncJob(ModuleArg arg) : IModuleAsyncJob
{
    public string Label { get; private set; } = "not ready";

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Label = arg.Label;
    }
}

/// <summary>
/// The tasks of internal service types. The members return <see cref="Task"/>, because the composition root cannot
/// write the types. A test compares the references and awaits them.
/// </summary>
public interface IModuleAsyncWrappers
{
    Task Index { get; }

    Task IndexOfLazy();

    Task IndexOfFunc();

    Task Atlas { get; }

    Task AtlasOfFunc();

    Task Cursor { get; }

    Task CursorOfLazy();

    Task CursorOfFunc();

    Task Memo { get; }

    Task MemoOfFunc();

    /// <summary>Gets the names of the types of the results of the tasks, and the state of the index.</summary>
    Task<string> DescribeAsync();

    /// <summary>Gets the label of a job that the <c>Func</c> creates from an argument of the caller.</summary>
    Task<string> JobAsync(string label);
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleAsyncWrappers)], Tags = [ModuleTags.Module])]
internal sealed class ModuleAsyncWrappers(
    Task<IModuleIndex> index,
    Lazy<Task<IModuleIndex>> lazyIndex,
    Func<Task<IModuleIndex>> funcIndex,
    Task<IModuleAtlas> atlas,
    Func<Task<IModuleAtlas>> funcAtlas,
    Task<IModuleCursor> cursor,
    Lazy<Task<IModuleCursor>> lazyCursor,
    Func<Task<IModuleCursor>> funcCursor,
    Task<IModuleMemo> memo,
    Func<Task<IModuleMemo>> funcMemo,
    Func<ModuleArg, Task<IModuleAsyncJob>> job) : IModuleAsyncWrappers
{
    public Task Index => index;

    public Task IndexOfLazy() => lazyIndex.Value;

    public Task IndexOfFunc() => funcIndex();

    public Task Atlas => atlas;

    public Task AtlasOfFunc() => funcAtlas();

    public Task Cursor => cursor;

    public Task CursorOfLazy() => lazyCursor.Value;

    public Task CursorOfFunc() => funcCursor();

    public Task Memo => memo;

    public Task MemoOfFunc() => funcMemo();

    public async Task<string> DescribeAsync()
    {
        IModuleIndex theIndex = await index;
        return $"{theIndex.GetType().Name}:{theIndex.Ready},{(await atlas).GetType().Name},{(await cursor).GetType().Name}";
    }

    public async Task<string> JobAsync(string label) => (await job(new ModuleArg(label))).Label;
}

/// <summary>
/// The types of an internal asynchronous service for a request by <see cref="Type"/>. No dependency site and no
/// resolve call asks for them, so an output has them only when it has them without a demand.
/// </summary>
public static class ModuleAsyncHost
{
    public static Type TaskOfIndex => typeof(Task<IModuleIndex>);

    public static Type TasksOfIndex => typeof(IEnumerable<Task<IModuleIndex>>);

    public static Type Indexes => typeof(IEnumerable<IModuleIndex>);

    /// <summary>Gets the tasks when <paramref name="service"/> is a collection of the tasks of the index.</summary>
    public static Task[]? TasksOf(object? service) => service is IEnumerable<Task<IModuleIndex>> tasks ? [.. tasks] : null;

    /// <summary>Gets the number of the services when <paramref name="service"/> is a collection of the index.</summary>
    public static int? CountOf(object? service) => service is IEnumerable<IModuleIndex> indexes ? indexes.Count() : null;
}

/// <summary>An internal service type with synchronous and asynchronous candidates, with and without a key.</summary>
internal interface IModuleBeacon
{
    public const string Alpha = "alpha";

    public const string Zulu = "zulu";

    string Name { get; }
}

// The declarations are not in the order of the names, and the keys are not in the order of the names of the types
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBeacon)], Tags = [ModuleTags.Module])]
internal sealed class SlowBeacon : IModuleBeacon
{
    public string Name { get; private set; } = "not ready";

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Name = "slow";
    }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBeacon)], Tags = [ModuleTags.Module])]
internal sealed class QuickBeacon : IModuleBeacon
{
    public string Name => "quick";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBeacon)], Key = IModuleBeacon.Alpha, Tags = [ModuleTags.Module])]
internal sealed class KeyedSlowBeacon([ServiceKey] string key) : IModuleBeacon
{
    public string Name { get; private set; } = "not ready";

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        Name = key;
    }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBeacon)], Key = IModuleBeacon.Zulu, Tags = [ModuleTags.Module])]
internal sealed class KeyedQuickBeacon([ServiceKey] string key) : IModuleBeacon
{
    public string Name => key;
}

/// <summary>The collections of the tasks of an internal service type that a dependency site of the module asks for.</summary>
public interface IModuleBeacons
{
    Task<string> AllAsync();

    /// <summary>Gets the names of the candidates of each key, in the order of the collection.</summary>
    Task<string> KeyedAsync();

    Task<string> OfTheKeyAsync();

    Task<string> DictionaryAsync();

    /// <summary>Gets a value indicating whether the task of each synchronous candidate is complete.</summary>
    bool SynchronousAreCompleted { get; }

    /// <summary>Gets the names of the requests that have the same task as the dependency site with the key.</summary>
    string HaveTheTaskOfTheKey { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleBeacons)], Tags = [ModuleTags.Module])]
internal sealed class ModuleBeacons(
    IEnumerable<Task<IModuleBeacon>> all,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IModuleBeacon>> keyed,
    [IocInject(Key = IModuleBeacon.Alpha)] Task<IModuleBeacon>[] ofTheKey,
    [IocInject(Key = IModuleBeacon.Alpha)] Task<IModuleBeacon> task,
    [IocInject(Key = IModuleBeacon.Alpha)] KeyValuePair<string, Task<IModuleBeacon>> pair,
    IReadOnlyDictionary<string, Task<IModuleBeacon>> dictionary) : IModuleBeacons
{
    public Task<string> AllAsync() => NamesAsync(all);

    public Task<string> KeyedAsync() => NamesAsync(keyed);

    public Task<string> OfTheKeyAsync() => NamesAsync(ofTheKey);

    public async Task<string> DictionaryAsync()
    {
        List<string> pairs = [];
        foreach(KeyValuePair<string, Task<IModuleBeacon>> item in dictionary.OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            pairs.Add($"{item.Key}={(await item.Value).Name}");
        }

        return string.Join(",", pairs);
    }

    public bool SynchronousAreCompleted => all.First().IsCompletedSuccessfully && dictionary[IModuleBeacon.Zulu].IsCompletedSuccessfully;

    public string HaveTheTaskOfTheKey
    {
        get
        {
            (string Name, bool Same)[] requests =
            [
                ("pair", pair.Key == IModuleBeacon.Alpha && ReferenceEquals(pair.Value, task)),
                ("dictionary", ReferenceEquals(dictionary[IModuleBeacon.Alpha], task)),
                ("collection", ofTheKey.Length == 1 && ReferenceEquals(ofTheKey[0], task)),
                ("anyKey", keyed.Contains(task)),
            ];
            return string.Join(",", requests.Where(static request => request.Same).Select(static request => request.Name));
        }
    }

    private static async Task<string> NamesAsync(IEnumerable<Task<IModuleBeacon>> tasks)
        => string.Join(",", (await Task.WhenAll(tasks)).Select(static beacon => beacon.Name));
}
