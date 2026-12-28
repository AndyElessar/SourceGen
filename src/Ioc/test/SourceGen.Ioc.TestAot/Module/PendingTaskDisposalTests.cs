using System.Collections.Concurrent;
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

    // The service collection extension is not in this test: its holders observe only the task of the instance, so the
    // failure of each other task has no observer, and such a failure fails the test session
    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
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

        // The task of the instance itself, for an instance that needs no disposal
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
    /// Runs one scenario and returns the names of the exceptions that no code observed. The garbage collector reports
    /// such an exception when it collects the task, so no object of the scenario can stay reachable.
    /// </summary>
    private static async Task<string[]> UnobservedAsync(ModuleOutput output, bool asynchronous, bool singleton, Func<IServiceProvider, Task> start, Exception? failure)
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
            await Detached(() => RunAsync(output, asynchronous, singleton, start, failure));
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
