using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// A service of the composition root whose creation waits for <see cref="ModuleJournal.CreationGate"/>. The composition
/// root can write its type, so a caller holds the task of the instance itself. The instance needs no disposal, so no
/// disposal waits for that task. Only the two containers of the module register it.
/// </summary>
public sealed class HostPendingGauge(ModuleJournal journal)
{
    [IocInject]
    public async Task InitAsync()
    {
        await journal.CreationGate.Task;
        if(journal.AsyncFailure is { } failure)
        {
            throw failure;
        }
    }
}

public sealed class HostPendingPanel(
    Func<Task<HostPendingGauge>> gauge,
    [IocInject(Key = IModulePendingTasks.Single)] Func<Task<HostPendingGauge>> singleGauge)
{
    /// <summary>Gets the task of the Scoped instance. The first call starts the creation.</summary>
    public Task Gauge() => gauge();

    /// <summary>Gets the task of the Singleton instance. The first call starts the creation.</summary>
    public Task SingleGauge() => singleGauge();
}

[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Singleton, Key = IModulePendingTasks.Single)]
[IocRegisterFor(typeof(HostPendingPanel), ServiceLifetime.Transient)]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPendingGauge), ServiceLifetime.Singleton, Key = IModulePendingTasks.Single)]
[IocRegisterFor(typeof(HostPendingPanel), ServiceLifetime.Transient)]
public partial class ModuleFallbackContainer;
