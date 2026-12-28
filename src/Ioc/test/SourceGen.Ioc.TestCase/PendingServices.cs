namespace SourceGen.Ioc.TestCase;

/// <summary>
/// An internal service type of asynchronous instance definitions whose creation waits for
/// <see cref="ModuleJournal.CreationGate"/>. A test opens the gate after the disposal of a container starts, so the
/// tasks of the service type end during or after the disposal. An asynchronous Singleton is never resolved eagerly, so
/// only a test that asks for the Singleton instance definition creates its instance.
/// </summary>
internal interface IModuleLatch
{
    string Describe();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLatch)], Key = IModulePendingTasks.Bare, Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleLatch)],
    Key = IModulePendingTasks.Cover,
    Decorators = [typeof(LatchCover)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleLatch)],
    Key = IModulePendingTasks.Lock,
    Decorators = [typeof(LatchLock)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleLatch)],
    Key = IModulePendingTasks.Single,
    Decorators = [typeof(LatchCover)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleLatch(ModuleJournal journal) : IModuleLatch, IDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await journal.CreationGate.Task;
        journal.ThrowIfAsyncFailure();
    }

    public string Describe() => "latch";

    public void Dispose() => journal.OnDisposed(nameof(ModuleLatch));
}

/// <summary>A layer that needs no disposal.</summary>
internal sealed class LatchCover(IModuleLatch inner) : IModuleLatch
{
    public string Describe() => $"cover({inner.Describe()})";
}

/// <summary>A layer that needs disposal: <c>DisposeAsync</c> of a container waits for the chain.</summary>
internal sealed class LatchLock(IModuleLatch inner, ModuleJournal journal) : IModuleLatch, IDisposable
{
    public string Describe() => $"lock({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(LatchLock));
}

/// <summary>The same instance definitions as <see cref="IModuleLatch"/>, with a service type that the composition root can write.</summary>
public interface IModuleSluice
{
    string Describe();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleSluice)], Key = IModulePendingTasks.Bare, Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleSluice)],
    Key = IModulePendingTasks.Cover,
    Decorators = [typeof(SluiceCover)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleSluice)],
    Key = IModulePendingTasks.Lock,
    Decorators = [typeof(SluiceLock)],
    Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSluice)], Key = IModulePendingTasks.Single, Tags = [ModuleTags.Module])]
internal sealed class ModuleSluice(ModuleJournal journal) : IModuleSluice, IDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await journal.CreationGate.Task;
        journal.ThrowIfAsyncFailure();
    }

    public string Describe() => "sluice";

    public void Dispose() => journal.OnDisposed(nameof(ModuleSluice));
}

internal sealed class SluiceCover(IModuleSluice inner) : IModuleSluice
{
    public string Describe() => $"cover({inner.Describe()})";
}

internal sealed class SluiceLock(IModuleSluice inner, ModuleJournal journal) : IModuleSluice, IDisposable
{
    public string Describe() => $"lock({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(SluiceLock));
}

/// <summary>
/// Starts the creation of one service that waits for <see cref="ModuleJournal.CreationGate"/>. The members return
/// <see cref="Task"/>, because the composition root cannot write each type.
/// </summary>
public interface IModulePendingTasks
{
    /// <summary>The key of the instance definition without a decorator chain.</summary>
    const string Bare = "bare";

    /// <summary>The key of the instance definition whose chain has no layer that needs disposal.</summary>
    const string Cover = "cover";

    /// <summary>The key of the instance definition whose chain has a layer that needs disposal.</summary>
    const string Lock = "lock";

    /// <summary>
    /// The key of the Singleton instance definition: the root disposes it. The internal service type has a chain without
    /// a layer that needs disposal, and the public service type has no chain.
    /// </summary>
    const string Single = "single";

    /// <summary>Gets the task of the internal service type with a key. The first call starts the creation.</summary>
    Task Latch(string key);

    /// <summary>Gets the task of the public service type with a key. The first call starts the creation.</summary>
    Task Sluice(string key);
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModulePendingTasks)], Tags = [ModuleTags.Module])]
internal sealed class ModulePendingTasks(
    [IocInject(Key = IModulePendingTasks.Bare)] Func<Task<IModuleLatch>> bareLatch,
    [IocInject(Key = IModulePendingTasks.Cover)] Func<Task<IModuleLatch>> coveredLatch,
    [IocInject(Key = IModulePendingTasks.Lock)] Func<Task<IModuleLatch>> lockedLatch,
    [IocInject(Key = IModulePendingTasks.Single)] Func<Task<IModuleLatch>> singleLatch,
    [IocInject(Key = IModulePendingTasks.Bare)] Func<Task<IModuleSluice>> bareSluice,
    [IocInject(Key = IModulePendingTasks.Cover)] Func<Task<IModuleSluice>> coveredSluice,
    [IocInject(Key = IModulePendingTasks.Lock)] Func<Task<IModuleSluice>> lockedSluice,
    [IocInject(Key = IModulePendingTasks.Single)] Func<Task<IModuleSluice>> singleSluice) : IModulePendingTasks
{
    public Task Latch(string key) => key switch
    {
        IModulePendingTasks.Bare => bareLatch(),
        IModulePendingTasks.Cover => coveredLatch(),
        IModulePendingTasks.Single => singleLatch(),
        _ => lockedLatch(),
    };

    public Task Sluice(string key) => key switch
    {
        IModulePendingTasks.Bare => bareSluice(),
        IModulePendingTasks.Cover => coveredSluice(),
        IModulePendingTasks.Single => singleSluice(),
        _ => lockedSluice(),
    };
}
