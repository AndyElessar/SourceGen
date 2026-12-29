using System.Collections.Concurrent;
using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The tasks of an asynchronous instance definition that are not complete when the disposal of a scope or a root starts
/// (Container.Output.spec, "Asynchronous closed definitions" under "Disposal"). The caller of each test scenario does
/// not await the task that it got. A failure of that task after the disposal started must not reach
/// <see cref="TaskScheduler.UnobservedTaskException"/>: the result is the same for each service type of the definition,
/// and for a service type that the composition root cannot write.
/// </summary>
[NotInParallel(nameof(PendingTaskDisposalTests))]
public class PendingTaskDisposalTests
{
    private static readonly string[] Keys = [IModulePendingTasks.Bare, IModulePendingTasks.Cover, IModulePendingTasks.Lock];

    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, false)]
    public async Task Disposal_ChainEndsAfterTheDisposalStarted_NoFailureIsWithoutAnObserver(ModuleOutput output, bool asynchronous)
    {
        List<string> unobserved = [];
        foreach(bool hidden in (bool[])[true, false])
        {
            foreach(string key in Keys.Skip(1))
            {
                if(await UnobservedAsync(output, asynchronous, singleton: false, Start(hidden, key), failure: null) is { Length: > 0 } names)
                {
                    unobserved.Add($"{(hidden ? "latch" : "sluice")}/{key}: {string.Join("+", names)}");
                }
            }
        }

        // A Singleton chain runs on the root and sees the disposal of the root
        if(await UnobservedAsync(output, asynchronous, singleton: true, Start(hidden: true, IModulePendingTasks.Single), failure: null) is { Length: > 0 } single)
        {
            unobserved.Add($"latch/single: {string.Join("+", single)}");
        }

        if(unobserved.Count > 0)
        {
            Assert.Fail(string.Join("; ", unobserved));
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, false)]
    public async Task Disposal_CreationFailsAfterTheDisposalStarted_NoFailureIsWithoutAnObserver(ModuleOutput output, bool asynchronous)
    {
        List<string> unobserved = [];
        foreach(bool hidden in (bool[])[true, false])
        {
            foreach(string key in Keys)
            {
                FormatException failure = new("The asynchronous injection method failed.");
                if(await UnobservedAsync(output, asynchronous, singleton: false, Start(hidden, key), failure) is { Length: > 0 } names)
                {
                    unobserved.Add($"{(hidden ? "latch" : "sluice")}/{key}: {string.Join("+", names)}");
                }
            }
        }

        // The task of the instance itself, for an instance that needs no disposal. In the service collection
        // extension, only the holder of that task can observe it
        FormatException gaugeFailure = new("The asynchronous injection method failed.");
        if(await UnobservedAsync(output, asynchronous, singleton: false, static provider => provider.GetRequiredService<HostPendingPanel>().Gauge(), gaugeFailure) is { Length: > 0 } gauge)
        {
            unobserved.Add($"gauge: {string.Join("+", gauge)}");
        }

        // The Singleton instance definitions, which the root disposes: a chain of an internal service type, a projection,
        // and the task of the instance
        (string Name, Func<IServiceProvider, Task> Start)[] singletons =
        [
            ("latch/single", Start(hidden: true, IModulePendingTasks.Single)),
            ("sluice/single", Start(hidden: false, IModulePendingTasks.Single)),
            ("gauge/single", static provider => provider.GetRequiredService<HostPendingPanel>().SingleGauge()),
        ];
        foreach((string name, Func<IServiceProvider, Task> start) in singletons)
        {
            FormatException failure = new("The asynchronous injection method failed.");
            if(await UnobservedAsync(output, asynchronous, singleton: true, start, failure) is { Length: > 0 } names)
            {
                unobserved.Add($"{name}: {string.Join("+", names)}");
            }
        }

        if(unobserved.Count > 0)
        {
            Assert.Fail(string.Join("; ", unobserved));
        }
    }

    /// <summary>
    /// Two tasks of one scope are not complete when its disposal starts, and then the two creations fail. MS.DI disposes
    /// the holders of a scope one after the other, and <c>DisposeAsync</c> waits for the task of an owner: the first
    /// task fails before MS.DI comes to its holder.
    /// </summary>
    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, false)]
    public async Task Disposal_TwoCreationsFailAfterTheDisposalStarted_NoFailureIsWithoutAnObserver(ModuleOutput output, bool asynchronous)
    {
        (string Name, Func<IServiceProvider, Task> First, Func<IServiceProvider, Task> Second)[] cases =
        [
            ("latch/bare+sluice/bare", Start(hidden: true, IModulePendingTasks.Bare), Start(hidden: false, IModulePendingTasks.Bare)),
            ("sluice/bare+latch/cover", Start(hidden: false, IModulePendingTasks.Bare), Start(hidden: true, IModulePendingTasks.Cover)),
            ("sluice/cover+sluice/lock", Start(hidden: false, IModulePendingTasks.Cover), Start(hidden: false, IModulePendingTasks.Lock)),
        ];
        List<string> unobserved = [];
        foreach((string name, Func<IServiceProvider, Task> first, Func<IServiceProvider, Task> second) in cases)
        {
            FormatException failure = new("The asynchronous injection method failed.");
            if(await UnobservedAsync(() => RunTwoAsync(output, asynchronous, first, second, failure, LaterService.None)) is { Length: > 0 } names)
            {
                unobserved.Add($"{name}: {string.Join("+", names)}");
            }
        }

        if(unobserved.Count > 0)
        {
            Assert.Fail(string.Join("; ", unobserved));
        }
    }

    /// <summary>
    /// MS.DI disposes a service that it created later before the holders of the tasks. The disposal of that service
    /// throws, and MS.DI then does not dispose the holders. Or it is slow, and the creations fail before MS.DI comes to
    /// the holders. Only the service collection extension has these cases: a container reads its cached tasks when its
    /// disposal starts, and it continues after an exception.
    /// </summary>
    [Test]
    [Arguments(LaterService.Throws, true)]
    [Arguments(LaterService.Throws, false)]
    [Arguments(LaterService.Slow, true)]
    public async Task Disposal_ALaterServiceStopsOrDelaysTheDisposalAndTheCreationsFail_NoFailureIsWithoutAnObserver(LaterService later, bool asynchronous)
    {
        // The second pair starts with the task of an instance itself: only the holder of the owner can observe it
        (string Name, Func<IServiceProvider, Task> First, Func<IServiceProvider, Task> Second)[] cases =
        [
            ("latch/cover+sluice/bare", Start(hidden: true, IModulePendingTasks.Cover), Start(hidden: false, IModulePendingTasks.Bare)),
            ("gauge+sluice/lock", static provider => provider.GetRequiredService<HostPendingPanel>().Gauge(), Start(hidden: false, IModulePendingTasks.Lock)),
        ];
        List<string> unobserved = [];
        foreach((string name, Func<IServiceProvider, Task> first, Func<IServiceProvider, Task> second) in cases)
        {
            FormatException failure = new("The asynchronous injection method failed.");
            if(await UnobservedAsync(() => RunTwoAsync(ModuleOutput.ServiceCollectionExtension, asynchronous, first, second, failure, later)) is { Length: > 0 } names)
            {
                unobserved.Add($"{name}: {string.Join("+", names)}");
            }
        }

        if(unobserved.Count > 0)
        {
            Assert.Fail(string.Join("; ", unobserved));
        }
    }

    // The service collection extension is not in this test: with one thread, after the disposal of a scope, MS.DI throws
    // before the generated code starts a creation
    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
    public async Task Resolution_StoresATaskAfterTheDisposal_NoFailureIsWithoutAnObserver(ModuleOutput output, bool asynchronous)
    {
        // The task of an instance: its resolver sees the disposal, throws, and keeps the task. "dial" asks for a
        // projection, and the resolver of the instance throws in the same way. "dial/projection" starts the task of the
        // instance before the disposal, which keeps it: only the projection is new. The task of a chain fails with
        // ObjectDisposedException, because its container is disposed, and in the last case the creation fails too
        (string Name, bool Singleton, Func<HostPendingPanel, Task>? Before, Func<HostPendingPanel, Task> Start, bool Fails)[] cases =
        [
            ("gauge", false, null, static panel => panel.Gauge(), true),
            ("gauge/single", true, null, static panel => panel.SingleGauge(), true),
            ("dial", false, null, static panel => panel.Dial(), true),
            ("dial/projection", false, static panel => panel.DialInstance(), static panel => panel.Dial(), true),
            ("dial/lock", false, null, static panel => panel.LockedDial(), false),
            ("dial/lock+failure", false, null, static panel => panel.LockedDial(), true),
        ];
        List<string> unobserved = [];
        foreach((string name, bool singleton, Func<HostPendingPanel, Task>? before, Func<HostPendingPanel, Task> start, bool fails) in cases)
        {
            FormatException? failure = fails ? new("The asynchronous injection method failed.") : null;
            if(await UnobservedAsync(() => RunLateAsync(output, asynchronous, singleton, before, start, failure)) is { Length: > 0 } names)
            {
                unobserved.Add($"{name}: {string.Join("+", names)}");
            }
        }

        if(unobserved.Count > 0)
        {
            Assert.Fail(string.Join("; ", unobserved));
        }
    }

    // The eager resolution of the Singletons runs in the constructor of the root, and that of the Scoped in the creation
    // of a scope
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EagerResolution_FailsWhileATaskIsNotComplete_NoFailureIsWithoutAnObserver(bool scoped)
    {
        string[] unobserved = await UnobservedAsync(() => RunEagerFailureAsync(scoped));

        await Assert.That(string.Join("+", unobserved)).IsEqualTo(string.Empty);
    }

    /// <summary>
    /// Runs one scenario and returns the names of the exceptions that no code observed. The garbage collector reports
    /// such an exception when it collects the task, so no object of the scenario can stay reachable.
    /// </summary>
    private static Task<string[]> UnobservedAsync(ModuleOutput output, bool asynchronous, bool singleton, Func<IServiceProvider, Task> start, Exception? failure)
        => UnobservedAsync(() => RunAsync(output, asynchronous, singleton, start, failure));

    private static async Task<string[]> UnobservedAsync(Func<Task> scenario)
    {
        ConcurrentQueue<string> seen = new();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            foreach(Exception inner in e.Exception.Flatten().InnerExceptions)
            {
                seen.Enqueue(inner.GetType().Name);
            }
        }

        // The exceptions of earlier tests first
        Collect();
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await Detached(scenario);
            Collect();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        return [.. seen];
    }

    /// <summary>Starts the creation of a service of the module: its service type is internal (<paramref name="hidden"/>) or public.</summary>
    private static Func<IServiceProvider, Task> Start(bool hidden, string key)
        => provider =>
        {
            IModulePendingTasks pending = provider.GetRequiredService<IModulePendingTasks>();
            return hidden ? pending.Latch(key) : pending.Sluice(key);
        };

    private static async Task RunAsync(ModuleOutput output, bool asynchronous, bool singleton, Func<IServiceProvider, Task> start, Exception? failure)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        Task task = start(scope.ServiceProvider);
        root.Journal.AsyncFailure = failure;

        // The owner of the task is the root for a Singleton: the scope has then nothing to wait for
        IServiceProvider owner = scope.ServiceProvider;
        if(singleton)
        {
            await scope.DisposeAsync();
            owner = root.Provider;
        }

        // The disposal starts while the creation waits for the gate
        ValueTask disposal = default;
        if(asynchronous)
        {
            disposal = ((IAsyncDisposable)owner).DisposeAsync();
        }
        else
        {
            ((IDisposable)owner).Dispose();
        }

        root.Journal.CreationGate.TrySetResult();
        await disposal;

        // WhenAny waits for the end of the task and does not observe its exception
        await Task.WhenAny(task);
        await root.DisposeAsync();
    }

    /// <summary>A service that the test resolves after the tasks, so that MS.DI disposes it before their holders.</summary>
    public enum LaterService
    {
        None,
        Throws,
        Slow,
    }

    private sealed class FailingDisposable : IDisposable
    {
        public void Dispose() => throw new NotSupportedException("The disposal failed.");
    }

    private sealed class SlowDisposable : IAsyncDisposable
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask DisposeAsync() => await Release.Task;
    }

    private static async Task RunTwoAsync(ModuleOutput output, bool asynchronous, Func<IServiceProvider, Task> first, Func<IServiceProvider, Task> second, Exception failure, LaterService later)
    {
        ModuleRoot root = new(output, static services => services.AddScoped<FailingDisposable>().AddScoped<SlowDisposable>());
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        Task one = first(scope.ServiceProvider);
        Task two = second(scope.ServiceProvider);
        SlowDisposable? slow = null;
        if(later is LaterService.Throws)
        {
            _ = scope.ServiceProvider.GetRequiredService<FailingDisposable>();
        }
        else if(later is LaterService.Slow)
        {
            slow = scope.ServiceProvider.GetRequiredService<SlowDisposable>();
        }

        root.Journal.AsyncFailure = failure;

        // The disposal starts while the creations wait for the gate
        Task disposal = Task.CompletedTask;
        try
        {
            if(asynchronous)
            {
                disposal = scope.DisposeAsync().AsTask();
            }
            else
            {
                scope.Dispose();
            }
        }
        catch(NotSupportedException)
        {
        }

        // WhenAny waits for the end of a task and does not observe its exception. The slow service ends its disposal
        // only after the two creations failed
        root.Journal.CreationGate.TrySetResult();
        if(slow is not null)
        {
            await Task.WhenAny(one);
            await Task.WhenAny(two);
            await Task.Delay(20);
            slow.Release.TrySetResult();
        }

        try
        {
            await disposal;
        }
        catch(NotSupportedException)
        {
        }

        await Task.WhenAny(one);
        await Task.WhenAny(two);
        await Task.Delay(50);
        await root.DisposeAsync();
    }

    /// <summary>
    /// Starts a creation with a wrapper that the caller got before the disposal of its container. The resolver stores
    /// the new task after the disposal. It throws <see cref="ObjectDisposedException"/>, or it gives a task that the
    /// caller does not await.
    /// </summary>
    private static async Task RunLateAsync(ModuleOutput output, bool asynchronous, bool singleton, Func<HostPendingPanel, Task>? before, Func<HostPendingPanel, Task> start, Exception? failure)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The owner of the task is the root for a Singleton
        IServiceProvider owner = singleton ? root.Provider : scope.ServiceProvider;
        HostPendingPanel panel = owner.GetRequiredService<HostPendingPanel>();
        int ended = HostPendingProbe.Ended;
        Task? early = before?.Invoke(panel);
        root.Journal.AsyncFailure = failure;
        if(asynchronous)
        {
            await ((IAsyncDisposable)owner).DisposeAsync();
        }
        else
        {
            ((IDisposable)owner).Dispose();
        }

        Task? task = null;
        try
        {
            task = start(panel);
        }
        catch(ObjectDisposedException)
        {
            // The resolver started the creation and keeps its task
        }

        root.Journal.CreationGate.TrySetResult();
        for(int i = 0; i < 250 && HostPendingProbe.Ended == ended; i++)
        {
            await Task.Delay(20);
        }

        if(HostPendingProbe.Ended == ended)
        {
            throw new InvalidOperationException("The resolver did not start a creation.");
        }

        // WhenAny waits for the end of the task and does not observe its exception. A task that only the container
        // has gets a short time to end
        if(early is not null)
        {
            await Task.WhenAny(early);
        }

        if(task is not null)
        {
            await Task.WhenAny(task);
        }

        await Task.Delay(50);
        await scope.DisposeAsync();
        await root.DisposeAsync();
    }

    /// <summary>
    /// The constructor of a root, or the creation of a scope, whose eager resolution fails. A dependency on a
    /// <c>Task</c> started a creation before the failure, and a wrapper that a service gave to outside code starts one
    /// more after it.
    /// </summary>
    private static async Task RunEagerFailureAsync(bool scoped)
    {
        EagerPending.Reset();
        int ended = EagerPending.Ended;
        EagerPendingScopeContainer? scopeRoot = scoped ? new() : null;
        try
        {
            if(scopeRoot is null)
            {
                _ = new EagerPendingContainer();
            }
            else
            {
                _ = scopeRoot.CreateScope();
            }

            throw new InvalidOperationException("The eager resolution did not fail.");
        }
        catch(FormatException)
        {
        }

        // The resolver sees the disposed state of the container: it throws, and keeps the task that it started
        Func<Task<EagerPendingDial>> leaked = EagerPending.Leaked ?? throw new InvalidOperationException("No service gave its wrapper.");
        EagerPending.Leaked = null;
        try
        {
            _ = leaked();
        }
        catch(ObjectDisposedException)
        {
        }

        EagerPending.Failure = new FormatException("The asynchronous injection method failed.");
        EagerPending.Gate.TrySetResult();
        for(int i = 0; i < 250 && EagerPending.Ended < ended + 2; i++)
        {
            await Task.Delay(20);
        }

        if(EagerPending.Ended < ended + 2)
        {
            throw new InvalidOperationException("Not each creation ended.");
        }

        await Task.Delay(50);
        if(scopeRoot is not null)
        {
            await scopeRoot.DisposeAsync();
        }
    }

    /// <summary>
    /// Gives a task that does not keep the scenario reachable. The task of an asynchronous method keeps the locals of
    /// the method, and the caller that awaits it keeps the task.
    /// </summary>
    private static Task Detached(Func<Task> scenario)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario().ContinueWith(
            completed =>
            {
                if(completed.Exception is { } exception)
                {
                    done.SetException(exception.InnerExceptions);
                }
                else
                {
                    done.SetResult();
                }
            },
            TaskScheduler.Default);
        return done.Task;
    }

    private static void Collect()
    {
        for(int i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
