namespace SourceGen.Ioc.TestCase;

// Two threads create two Singletons of the module in opposite sequences (Container.Output.spec, "Thread safety"). The
// asynchronous Singleton has two internal service types, so the composition root keeps the task of each one as an
// object: the task of the decorator chain of IModuleCross, and the projection for IModuleCrossTap. Thread 1 asks for
// the first task: a layer of the chain depends on the hub. Thread 2 asks for the hub: its constructor calls a Func of
// the second task.

/// <summary>
/// The place where the two threads of a test meet. Each thread arrives while it creates its object, and continues only
/// after the other thread arrived too. Thus each thread is in the middle of its creation when it asks for the object of
/// the other thread. Without a test that arms it, the gate holds nobody.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
public sealed class ModuleCrossGate
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private readonly TaskCompletionSource layer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource hub = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int armed;
    private int layerArrived;
    private int hubArrived;
    private int missed;

    /// <summary>Gets whether the two threads met: each one arrived before the other one continued.</summary>
    public bool Met => layer.Task.IsCompleted && hub.Task.IsCompleted && Volatile.Read(ref missed) == 0;

    public void Arm() => Volatile.Write(ref armed, 1);

    /// <summary>The thread that creates the dependencies of the layer arrives.</summary>
    internal void ArriveAtLayer() => Arrive(ref layerArrived, layer, hub);

    /// <summary>The thread that runs the constructor of the hub arrives.</summary>
    internal void ArriveAtHub() => Arrive(ref hubArrived, hub, layer);

    private void Arrive(ref int arrived, TaskCompletionSource own, TaskCompletionSource other)
    {
        if(Volatile.Read(ref armed) == 0 || Interlocked.Exchange(ref arrived, 1) != 0)
        {
            return;
        }

        own.SetResult();
        if(!other.Task.Wait(Limit))
        {
            Volatile.Write(ref missed, 1);
        }
    }
}

/// <summary>A dependency of the layer, before the hub: its creation is where the thread of the layer arrives.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
internal sealed class ModuleCrossPause
{
    public ModuleCrossPause(ModuleCrossGate gate) => gate.ArriveAtLayer();
}

internal interface IModuleCross
{
    string Describe();
}

internal interface IModuleCrossTap
{
    string Describe();
}

/// <summary>
/// An asynchronous Singleton with two internal service types. <see cref="IModuleCross"/> has a decorator chain, and the
/// <c>Task</c> of <see cref="IModuleCrossTap"/> is a projection of the task of the instance.
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleCross), typeof(IModuleCrossTap)],
    Decorators = [typeof(ModuleCrossLayer)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleCross : IModuleCross, IModuleCrossTap
{
    [IocInject]
    internal async Task InitAsync() => await Task.Yield();

    public string Describe() => "cross";
}

internal sealed class ModuleCrossLayer : IModuleCross
{
    private readonly IModuleCross inner;

    public ModuleCrossLayer(IModuleCross inner, ModuleCrossPause pause, IModuleCrossHub hub)
    {
        ArgumentNullException.ThrowIfNull(pause);
        ArgumentNullException.ThrowIfNull(hub);
        this.inner = inner;
    }

    public string Describe() => $"layer({inner.Describe()})";
}

public interface IModuleCrossHub
{
    /// <summary>Gets the description of the service that the hub asked for in its constructor.</summary>
    Task<string> TapAsync();
}

/// <summary>Its constructor asks for the <c>Task</c> of <see cref="IModuleCrossTap"/>, while its thread holds the lock of the hub.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrossHub)], Tags = [ModuleTags.Module])]
internal sealed class ModuleCrossHub : IModuleCrossHub
{
    private readonly Task<IModuleCrossTap> tap;

    public ModuleCrossHub(ModuleCrossGate gate, Func<Task<IModuleCrossTap>> tap)
    {
        gate.ArriveAtHub();
        this.tap = tap();
    }

    public async Task<string> TapAsync() => (await tap).Describe();
}

/// <summary>Starts the task of the chain of <see cref="IModuleCross"/>: the composition root cannot write that type.</summary>
public interface IModuleCrossTasks
{
    /// <summary>Gets the description of the chain. The call asks for the task on the thread of the caller.</summary>
    Task<string> CrossAsync();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleCrossTasks)], Tags = [ModuleTags.Module])]
internal sealed class ModuleCrossTasks(Func<Task<IModuleCross>> cross) : IModuleCrossTasks
{
    public async Task<string> CrossAsync() => (await cross()).Describe();
}
