using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// A service of the composition root whose creation waits for <see cref="ModuleJournal.CreationGate"/>. The composition
/// root can write its type, so a caller holds the task of the instance itself. The instance needs no disposal, so no
/// disposal waits for that task. The attributes on each type of this file are for the service collection extension,
/// and the two containers of the module register the types themselves.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, Key = IModulePendingTasks.Single, Tags = [ModuleTags.Module])]
public sealed class HostPendingGauge(ModuleJournal journal)
{
    [IocInject]
    public Task InitAsync() => HostPendingProbe.WaitAsync(journal);
}

/// <summary>
/// The wait of the services of this file for <see cref="ModuleJournal.CreationGate"/>. A test cannot always get the task
/// of a creation: a resolver that sees the disposal throws, and keeps the task that it started. The count tells the
/// test that such a creation ended.
/// </summary>
public static class HostPendingProbe
{
    private static int ended;

    /// <summary>Gets the number of creations that ended, with or without a failure.</summary>
    public static int Ended => Volatile.Read(ref ended);

    public static async Task WaitAsync(ModuleJournal journal)
    {
        try
        {
            await journal.CreationGate.Task;
            if(journal.AsyncFailure is { } failure)
            {
                throw failure;
            }
        }
        finally
        {
            Interlocked.Increment(ref ended);
        }
    }
}

public interface IHostPendingDial;

/// <summary>
/// The same as <see cref="HostPendingGauge"/>, with a service type that is not the instance type: a caller holds a
/// projection of the task of the instance, or with <see cref="IModulePendingTasks.Lock"/> the task of a decorator chain
/// whose layer needs disposal. The instance needs no disposal.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)], Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)], Key = IModulePendingTasks.Lock, Decorators = [typeof(HostPendingDialLock)], Tags = [ModuleTags.Module])]
public sealed class HostPendingDial(ModuleJournal journal) : IHostPendingDial
{
    [IocInject]
    public Task InitAsync() => HostPendingProbe.WaitAsync(journal);
}

public sealed class HostPendingDialLock(IHostPendingDial inner) : IHostPendingDial, IDisposable
{
    public IHostPendingDial Inner => inner;

    public void Dispose()
    {
    }
}

[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostPendingPanel(
    Func<Task<HostPendingGauge>> gauge,
    [IocInject(Key = IModulePendingTasks.Single)] Func<Task<HostPendingGauge>> singleGauge,
    Func<Task<IHostPendingDial>> dial,
    Func<Task<HostPendingDial>> dialInstance,
    [IocInject(Key = IModulePendingTasks.Lock)] Func<Task<IHostPendingDial>> lockedDial)
{
    /// <summary>Gets the task of the Scoped instance. The first call starts the creation.</summary>
    public Task Gauge() => gauge();

    /// <summary>Gets the task of the Singleton instance. The first call starts the creation.</summary>
    public Task SingleGauge() => singleGauge();

    /// <summary>Gets the projection of the task of the Scoped instance. The first call starts the creation.</summary>
    public Task Dial() => dial();

    /// <summary>Gets the task of the Scoped instance of <see cref="Dial"/>. The first call starts the creation.</summary>
    public Task DialInstance() => dialInstance();

    /// <summary>Gets the task of the Scoped decorator chain. The first call starts the creation.</summary>
    public Task LockedDial() => lockedDial();
}

[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Singleton, Key = IModulePendingTasks.Single)]
[IocRegisterFor(typeof(HostPendingDial), ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)])]
[IocRegisterFor(typeof(HostPendingDial), ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)], Key = IModulePendingTasks.Lock, Decorators = [typeof(HostPendingDialLock)])]
[IocRegisterFor(typeof(HostPendingPanel), ServiceLifetime.Transient)]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Singleton, Key = IModulePendingTasks.Single)]
[IocRegisterFor(typeof(HostPendingDial), ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)])]
[IocRegisterFor(typeof(HostPendingDial), ServiceLifetime.Scoped, ServiceTypes = [typeof(IHostPendingDial)], Key = IModulePendingTasks.Lock, Decorators = [typeof(HostPendingDialLock)])]
[IocRegisterFor(typeof(HostPendingPanel), ServiceLifetime.Transient)]
public partial class ModuleFallbackContainer;
