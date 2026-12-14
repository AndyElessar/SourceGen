namespace SourceGen.Ioc.TestAot.Container;

// The decorator chains of asynchronous services (Semantics.spec, "Asynchronous services", "Decorators"). The tests that
// use them do not run in parallel: they share the log and the switches below.

/// <summary>The disposals of the objects of the chains below, in their order.</summary>
public static class AsyncChainLog
{
    private static readonly Lock Sync = new();
    private static readonly List<string> Entries = [];

    public static TaskCompletionSource Gate { get; set; } = Completed();

    /// <summary>Whether the constructor of <see cref="AsyncChainOuter"/> throws.</summary>
    public static bool FailOuter { get; set; }

    /// <summary>Whether the constructor of <see cref="AsyncWarmed"/> throws.</summary>
    public static bool FailInstance { get; set; }

    /// <summary>Whether the asynchronous injection method of <see cref="AsyncWarming"/> throws.</summary>
    public static bool FailWarming { get; set; }

    public static int MiddleCreated { get; private set; }

    public static string[] Disposals
    {
        get
        {
            lock(Sync)
            {
                return [.. Entries];
            }
        }
    }

    public static void Reset()
    {
        lock(Sync)
        {
            Entries.Clear();
            MiddleCreated = 0;
        }

        Gate = Completed();
        FailOuter = false;
        FailInstance = false;
        FailWarming = false;
    }

    public static void Add(string entry)
    {
        lock(Sync)
        {
            Entries.Add(entry);
        }
    }

    public static void Created()
    {
        lock(Sync)
        {
            MiddleCreated++;
        }
    }

    private static TaskCompletionSource Completed()
    {
        TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        completed.SetResult();
        return completed;
    }
}

public interface IAsyncChained
{
    IAsyncChained? Inner { get; }
}

/// <summary>Retry is the outermost layer, the middle layer is disposable, and the instance waits for <see cref="AsyncChainLog.Gate"/>.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncChained)], Decorators = [typeof(AsyncChainOuter), typeof(AsyncChainMiddle)], Tags = [TagNames.Async])]
public sealed class AsyncChained : IAsyncChained, IDisposable
{
    public IAsyncChained? Inner => null;

    public bool Ready { get; private set; }

    [IocInject]
    public async Task InitAsync()
    {
        await AsyncChainLog.Gate.Task;
        Ready = true;
    }

    public void Dispose() => AsyncChainLog.Add("instance");
}

public sealed class AsyncChainOuter : IAsyncChained, IDisposable
{
    public AsyncChainOuter(IAsyncChained inner, IClock clock)
    {
        if(AsyncChainLog.FailOuter)
        {
            throw new FormatException("The outer layer failed.");
        }

        Inner = inner;
        Clock = clock;
    }

    public IAsyncChained? Inner { get; }

    public IClock Clock { get; }

    public void Dispose() => AsyncChainLog.Add("outer");
}

public sealed class AsyncChainMiddle : IAsyncChained, IDisposable
{
    public AsyncChainMiddle(IAsyncChained inner)
    {
        AsyncChainLog.Created();
        Inner = inner;
    }

    public IAsyncChained? Inner { get; }

    public void Dispose() => AsyncChainLog.Add("middle");
}

public interface IAsyncScopedChained
{
    IAsyncScopedChained? Inner { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IAsyncScopedChained)], Decorators = [typeof(AsyncScopedLayer)], Tags = [TagNames.Async])]
public sealed class AsyncScopedChained : IAsyncScopedChained
{
    public IAsyncScopedChained? Inner => null;

    [IocInject]
    public async Task InitAsync() => await Task.Yield();
}

public sealed class AsyncScopedLayer(IAsyncScopedChained inner) : IAsyncScopedChained, IAsyncDisposable
{
    public IAsyncScopedChained? Inner => inner;

    public bool Disposed { get; private set; }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return default;
    }
}

public interface IAsyncFramed
{
    IAsyncFramed? Inner { get; }
}

/// <summary>The instance is disposable, and its only layer is not.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncFramed)], Decorators = [typeof(AsyncFrame)], Tags = [TagNames.Async])]
public sealed class AsyncFramed : IAsyncFramed, IDisposable
{
    public IAsyncFramed? Inner => null;

    [IocInject]
    public async Task InitAsync() => await Task.Yield();

    public void Dispose() => AsyncChainLog.Add("framed");
}

public sealed class AsyncFrame(IAsyncFramed inner) : IAsyncFramed
{
    public IAsyncFramed? Inner => inner;
}

public interface IAsyncLabel
{
    string Name { get; }
}

/// <summary>A Transient chain that a Func with arguments builds.</summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IAsyncLabel)], Decorators = [typeof(AsyncLabelUpper)], Tags = [TagNames.Async])]
public sealed class AsyncLabel(string name) : IAsyncLabel
{
    public string Name { get; private set; } = name;

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Name += "!";
    }
}

public sealed class AsyncLabelUpper(IAsyncLabel inner) : IAsyncLabel
{
    public string Name => inner.Name.ToUpperInvariant();
}

public interface IAsyncLeft;

public interface IAsyncRight;

/// <summary>Two service types with a chain each, on one closed definition.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IAsyncLeft), typeof(IAsyncRight)], Decorators = [typeof(AsyncLeftLayer), typeof(AsyncRightLayer)], Tags = [TagNames.Async])]
public sealed class AsyncPair : IAsyncLeft, IAsyncRight, IDisposable
{
    [IocInject]
    public async Task InitAsync() => await Task.Yield();

    public void Dispose() => AsyncChainLog.Add("pair");
}

public sealed class AsyncLeftLayer(IAsyncLeft inner) : IAsyncLeft, IDisposable
{
    public IAsyncLeft Inner => inner;

    public void Dispose() => AsyncChainLog.Add("left");
}

public sealed class AsyncRightLayer(IAsyncRight inner) : IAsyncRight, IDisposable
{
    public IAsyncRight Inner => inner;

    public void Dispose() => AsyncChainLog.Add("right");
}

public interface IAsyncWarmed
{
    bool Warm { get; }
}

/// <summary>A synchronous instance: only its decorator makes the closed definition asynchronous.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncWarmed)], Decorators = [typeof(AsyncWarming)], Tags = [TagNames.Async])]
public sealed class AsyncWarmed : IAsyncWarmed, IDisposable
{
    public AsyncWarmed()
    {
        if(AsyncChainLog.FailInstance)
        {
            throw new FormatException("The instance failed.");
        }
    }

    public bool Warm => false;

    public void Dispose() => AsyncChainLog.Add("warmed");
}

public sealed class AsyncWarming(IAsyncWarmed inner) : IAsyncWarmed, IDisposable
{
    public IAsyncWarmed Inner => inner;

    public bool Warm { get; private set; }

    [IocInject]
    public async Task WarmAsync(IClock clock)
    {
        await Task.Yield();
        if(AsyncChainLog.FailWarming)
        {
            throw new FormatException("The layer failed.");
        }

        Warm = clock is not null;
    }

    public void Dispose() => AsyncChainLog.Add("warming");
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Async])]
public sealed class AsyncWarmedConsumer(Task<IAsyncWarmed> warmed, Task<AsyncWarmed> instance)
{
    public Task<IAsyncWarmed> Warmed => warmed;

    public Task<AsyncWarmed> Instance => instance;
}

public interface IAsyncFragile;

/// <summary>
/// A disposable Transient that a Func with arguments creates: only the service collection extension has it. The
/// dependency of its layer throws after the task of the instance started.
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IAsyncFragile)], Decorators = [typeof(AsyncFragileLayer)], Tags = [TagNames.Tagged])]
public sealed class AsyncFragile(int number) : IAsyncFragile, IDisposable
{
    public int Number => number;

    [IocInject]
    public async Task InitAsync() => await Task.Yield();

    public void Dispose() => AsyncChainLog.Add("fragile");
}

public sealed class AsyncFragileLayer(IAsyncFragile inner, AsyncBroken broken) : IAsyncFragile
{
    public IAsyncFragile Inner => inner;

    public AsyncBroken Broken => broken;
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Tagged])]
public sealed class AsyncBroken
{
    public AsyncBroken() => throw new FormatException("The dependency of the layer failed.");
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Tagged])]
public sealed class AsyncFragileConsumer(Func<int, Task<IAsyncFragile>> create)
{
    public Func<int, Task<IAsyncFragile>> Create => create;
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Async])]
public sealed class AsyncChainConsumer(Task<IAsyncChained> chained, Task<AsyncChained> instance, Func<string, Task<IAsyncLabel>> labels)
{
    public Task<IAsyncChained> Chained => chained;

    public Task<AsyncChained> Instance => instance;

    public Func<string, Task<IAsyncLabel>> Labels => labels;
}
