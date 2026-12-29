namespace SourceGen.Ioc.TestAot.Container;

// Two threads create two Singletons in opposite sequences (Container.Output.spec, "Thread safety"). Thread 1 asks for
// the decorator chain of a service type: a layer of the chain depends on the hub. Thread 2 asks for the hub: its
// constructor calls a Func of the other service type of the same closed definition. With one thread, each sequence
// is valid: the two service types are different objects of the closed definition.

/// <summary>
/// The place where the two threads of a test meet. Each thread arrives while it creates its object, and continues only
/// after the other thread arrived too. Thus each thread is in the middle of its creation when it asks for the object of
/// the other thread. Without a test that arms it, the gate holds nobody.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.LockOrder])]
public sealed class CrossGate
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
    public void ArriveAtLayer() => Arrive(ref layerArrived, layer, hub);

    /// <summary>The thread that runs the constructor of the hub arrives.</summary>
    public void ArriveAtHub() => Arrive(ref hubArrived, hub, layer);

    // Only the first arrival of each side waits: a strategy without a lock can create an object more than one time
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

/// <summary>A dependency of each layer below, before the hub: its creation is where the thread of the layer arrives.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.LockOrder])]
public sealed class CrossPause
{
    public CrossPause(CrossGate gate) => gate.ArriveAtLayer();
}

public interface ICross
{
    string Describe();
}

public interface ICrossTap
{
    string Describe();
}

/// <summary>A synchronous Singleton with two service types. Each one has its own decorator chain.</summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(ICross), typeof(ICrossTap)],
    Decorators = [typeof(CrossLayer), typeof(CrossTapLayer)],
    Tags = [TagNames.LockOrder])]
public sealed class Cross : ICross, ICrossTap
{
    public string Describe() => "cross";
}

public sealed class CrossLayer : ICross
{
    private readonly ICross inner;
    private readonly CrossHub hub;

    public CrossLayer(ICross inner, CrossPause pause, CrossHub hub)
    {
        ArgumentNullException.ThrowIfNull(pause);
        this.inner = inner;
        this.hub = hub;
    }

    public string Describe() => $"layer({inner.Describe()},{hub.Seen})";
}

public sealed class CrossTapLayer(ICrossTap inner) : ICrossTap
{
    public string Describe() => $"tap({inner.Describe()})";
}

/// <summary>Its constructor asks for the chain of <see cref="ICrossTap"/>, while its thread holds the lock of the hub.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.LockOrder])]
public sealed class CrossHub
{
    public CrossHub(CrossGate gate, Func<ICrossTap> tap)
    {
        gate.ArriveAtHub();
        Seen = tap().Describe();
    }

    public string Seen { get; }
}

public interface IAsyncCross
{
    string Describe();
}

public interface IAsyncCrossTap
{
    string Describe();
}

/// <summary>
/// An asynchronous Singleton with two service types. <see cref="IAsyncCross"/> has a decorator chain, and the
/// <c>Task</c> of <see cref="IAsyncCrossTap"/> is a projection of the task of the instance.
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IAsyncCross), typeof(IAsyncCrossTap)],
    Decorators = [typeof(AsyncCrossLayer)],
    Tags = [TagNames.LockOrder])]
public sealed class AsyncCross : IAsyncCross, IAsyncCrossTap
{
    [IocInject]
    public async Task InitAsync() => await Task.Yield();

    public string Describe() => "cross";
}

public sealed class AsyncCrossLayer : IAsyncCross
{
    private readonly IAsyncCross inner;
    private readonly AsyncCrossHub hub;

    public AsyncCrossLayer(IAsyncCross inner, CrossPause pause, AsyncCrossHub hub)
    {
        ArgumentNullException.ThrowIfNull(pause);
        this.inner = inner;
        this.hub = hub;
    }

    public string Describe() => $"layer({inner.Describe()},{hub.Tap.IsCompleted})";
}

/// <summary>Its constructor asks for the <c>Task</c> of <see cref="IAsyncCrossTap"/>, while its thread holds the lock of the hub.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.LockOrder])]
public sealed class AsyncCrossHub
{
    public AsyncCrossHub(CrossGate gate, Func<Task<IAsyncCrossTap>> tap)
    {
        gate.ArriveAtHub();
        Tap = tap();
    }

    public Task<IAsyncCrossTap> Tap { get; }
}

public interface IAsyncDeep
{
    string Describe();
}

public interface IAsyncDeepTap
{
    string Describe();
}

/// <summary>
/// The same as <see cref="AsyncCross"/>, with a hub that is asynchronous too. An asynchronous closed definition has a
/// lock for each strategy but <c>None</c>, so the two locks exist also with <c>CompareExchange</c>.
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IAsyncDeep), typeof(IAsyncDeepTap)],
    Decorators = [typeof(AsyncDeepLayer)],
    Tags = [TagNames.LockOrder])]
public sealed class AsyncDeep : IAsyncDeep, IAsyncDeepTap
{
    [IocInject]
    public async Task InitAsync() => await Task.Yield();

    public string Describe() => "deep";
}

public sealed class AsyncDeepLayer : IAsyncDeep
{
    private readonly IAsyncDeep inner;

    public AsyncDeepLayer(IAsyncDeep inner, CrossPause pause, Task<AsyncDeepHub> hub)
    {
        ArgumentNullException.ThrowIfNull(pause);
        this.inner = inner;
        Hub = hub;
    }

    public Task<AsyncDeepHub> Hub { get; }

    public string Describe() => $"layer({inner.Describe()})";
}

/// <summary>
/// Its constructor runs while its thread holds the lock of the task of the hub, and asks for the <c>Task</c> of
/// <see cref="IAsyncDeepTap"/>.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.LockOrder])]
public sealed class AsyncDeepHub
{
    public AsyncDeepHub(CrossGate gate, Func<Task<IAsyncDeepTap>> tap)
    {
        gate.ArriveAtHub();
        Tap = tap();
    }

    public Task<IAsyncDeepTap> Tap { get; }

    [IocInject]
    public async Task InitAsync() => await Task.Yield();
}

/// <summary>Gives the tasks of the services above: the service collection extension does not register a <c>Task</c> as a service.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.LockOrder])]
public sealed class AsyncCrossPanel(Func<Task<IAsyncCross>> cross, Func<Task<IAsyncDeep>> deep, Func<Task<AsyncDeepHub>> deepHub)
{
    public Task<IAsyncCross> Cross() => cross();

    public Task<IAsyncDeep> Deep() => deep();

    public Task<AsyncDeepHub> DeepHub() => deepHub();
}

[IocContainer(IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.None, IncludeTags = [TagNames.LockOrder])]
public partial class LockOrderContainer;

[IocContainer(IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.None, ThreadSafeStrategy = ThreadSafeStrategy.CompareExchange, IncludeTags = [TagNames.LockOrder])]
public partial class LockOrderCompareExchangeContainer;
