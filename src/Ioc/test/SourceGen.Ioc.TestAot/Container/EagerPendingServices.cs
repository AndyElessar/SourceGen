namespace SourceGen.Ioc.TestAot.Container;

// An eager resolution that fails while the task of an asynchronous Singleton is not complete (Container.Output.spec,
// "Eager resolution"). The constructor of the container throws, so the test has no container: the gate is static, and
// the tests that use it do not run in parallel.

public static class EagerPending
{
    private static int ended;

    public static TaskCompletionSource Gate { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets or sets the exception of the creations that wait for <see cref="Gate"/>.</summary>
    public static Exception? Failure { get; set; }

    /// <summary>Gets or sets the wrapper that a service gave to code outside the container before the failure.</summary>
    public static Func<Task<EagerPendingDial>>? Leaked { get; set; }

    /// <summary>Gets the number of creations that ended, with or without a failure.</summary>
    public static int Ended => Volatile.Read(ref ended);

    public static void Reset()
    {
        Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Failure = null;
        Leaked = null;
    }

    public static async Task WaitAsync()
    {
        try
        {
            await Gate.Task;
            if(Failure is { } failure)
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

/// <summary>An asynchronous Singleton that needs no disposal. The eager creation of <see cref="EagerPendingHolder"/> starts its creation.</summary>
public sealed class EagerPendingGauge
{
    [IocInject]
    public Task InitAsync() => EagerPending.WaitAsync();
}

/// <summary>An asynchronous Singleton that only <see cref="EagerPending.Leaked"/> creates, after the failure.</summary>
public sealed class EagerPendingDial
{
    [IocInject]
    public Task InitAsync() => EagerPending.WaitAsync();
}

public sealed class EagerPendingHolder
{
    public EagerPendingHolder(Task<EagerPendingGauge> gauge, Func<Task<EagerPendingDial>> dial)
    {
        Gauge = gauge;
        EagerPending.Leaked = dial;
    }

    public Task<EagerPendingGauge> Gauge { get; }
}

public sealed class EagerPendingBreaker
{
    public EagerPendingBreaker(EagerPendingHolder holder) => throw new FormatException($"The constructor failed after {holder.GetType().Name}.");
}

/// <summary>Its constructor throws: the eager creation of <see cref="EagerPendingBreaker"/> fails after the task of <see cref="EagerPendingGauge"/> started.</summary>
[IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
[IocRegisterFor(typeof(EagerPendingGauge), ServiceLifetime.Singleton)]
[IocRegisterFor(typeof(EagerPendingDial), ServiceLifetime.Singleton)]
[IocRegisterFor(typeof(EagerPendingHolder), ServiceLifetime.Singleton)]
[IocRegisterFor(typeof(EagerPendingBreaker), ServiceLifetime.Singleton)]
public partial class EagerPendingContainer;
