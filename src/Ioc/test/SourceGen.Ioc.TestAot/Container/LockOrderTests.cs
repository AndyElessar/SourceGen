using SourceGen.Ioc.TestAot.Module;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Container;

public enum LockOrderOutput
{
    Lock,
    CompareExchange,
    ServiceCollectionExtension,
}

/// <summary>
/// Two threads that create Singletons in opposite sequences (Container.Output.spec, "Thread safety"): a dependency graph
/// that one thread resolves must not deadlock with two threads.
/// </summary>
public class LockOrderTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static IServiceProvider Create(LockOrderOutput output)
    {
        switch(output)
        {
            case LockOrderOutput.Lock:
                return new LockOrderContainer();
            case LockOrderOutput.CompareExchange:
                return new LockOrderCompareExchangeContainer();
            default:
                ServiceCollection services = new();
                services.AddTestAot(TagNames.LockOrder);
                return services.BuildServiceProvider();
        }
    }

    /// <summary>
    /// Runs a resolution on a thread of its own. A deadlock blocks the thread for ever: it is a background thread, so it
    /// does not keep the process alive.
    /// </summary>
    private static Task<T> OnThread<T>(Func<T> resolve)
    {
        TaskCompletionSource<T> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try
            {
                done.SetResult(resolve());
            }
            catch(Exception e)
            {
                done.SetException(e);
            }
        })
        {
            IsBackground = true,
        }.Start();
        return done.Task;
    }

    /// <summary>Waits for the two threads. When they do not end, the provider stays as it is: its disposal could block too.</summary>
    private static async Task<bool> EndAsync(Task first, Task second)
    {
        Task both = Task.WhenAll(first, second);
        if(await Task.WhenAny(both, Task.Delay(Limit)) != both)
        {
            return false;
        }

        await both;
        return true;
    }

    [Test]
    [Arguments(LockOrderOutput.Lock)]
    [Arguments(LockOrderOutput.CompareExchange)]
    [Arguments(LockOrderOutput.ServiceCollectionExtension)]
    public async Task Resolve_OneThread_TheGraphIsValid(LockOrderOutput output)
    {
        IServiceProvider provider = Create(output);

        string cross = provider.GetRequiredService<ICross>().Describe();
        string asyncCross = (await provider.GetRequiredService<AsyncCrossPanel>().Cross()).Describe();

        await Assert.That(cross).IsEqualTo("layer(cross,tap(cross))");
        await Assert.That(asyncCross).StartsWith("layer(cross,");
        await Assert.That((await provider.GetRequiredService<AsyncCrossPanel>().Deep()).Describe()).IsEqualTo("layer(deep)");
        await ((IAsyncDisposable)provider).DisposeAsync();
    }

    [Test]
    [Arguments(LockOrderOutput.Lock)]
    [Arguments(LockOrderOutput.CompareExchange)]
    [Arguments(LockOrderOutput.ServiceCollectionExtension)]
    public async Task Resolve_OneThreadInTheOppositeSequence_TheGraphIsValid(LockOrderOutput output)
    {
        IServiceProvider provider = Create(output);
        AsyncCrossPanel panel = provider.GetRequiredService<AsyncCrossPanel>();

        // The hub of each graph first, and then the chain that depends on it
        string seen = provider.GetRequiredService<CrossHub>().Seen;
        string cross = provider.GetRequiredService<ICross>().Describe();
        IAsyncCrossTap tap = await provider.GetRequiredService<AsyncCrossHub>().Tap;
        string asyncCross = (await panel.Cross()).Describe();
        IAsyncDeepTap deepTap = await (await panel.DeepHub()).Tap;
        string deep = (await panel.Deep()).Describe();

        await Assert.That(seen).IsEqualTo("tap(cross)");
        await Assert.That(cross).IsEqualTo("layer(cross,tap(cross))");
        await Assert.That(tap.Describe()).IsEqualTo("cross");
        await Assert.That(asyncCross).IsEqualTo("layer(cross,True)");
        await Assert.That(deepTap.Describe()).IsEqualTo("deep");
        await Assert.That(deep).IsEqualTo("layer(deep)");
        await ((IAsyncDisposable)provider).DisposeAsync();
    }

    [Test]
    [Arguments(LockOrderOutput.Lock)]
    [Arguments(LockOrderOutput.CompareExchange)]
    [Arguments(LockOrderOutput.ServiceCollectionExtension)]
    public async Task Resolve_TwoThreadsCreateTwoChainsOfOneSingletonAndItsDependency_DoesNotDeadlock(LockOrderOutput output)
    {
        IServiceProvider provider = Create(output);
        CrossGate gate = provider.GetRequiredService<CrossGate>();
        gate.Arm();

        Task<ICross> cross = OnThread(provider.GetRequiredService<ICross>);
        Task<CrossHub> hub = OnThread(provider.GetRequiredService<CrossHub>);

        if(!await EndAsync(cross, hub))
        {
            Assert.Fail("The two threads did not end: each one waits for the lock that the other one holds.");
        }

        await Assert.That(gate.Met).IsTrue();
        await Assert.That((await cross).Describe()).IsEqualTo("layer(cross,tap(cross))");
        await Assert.That((await hub).Seen).IsEqualTo("tap(cross)");
        await ((IAsyncDisposable)provider).DisposeAsync();
    }

    [Test]
    [Arguments(LockOrderOutput.Lock)]
    [Arguments(LockOrderOutput.CompareExchange)]
    [Arguments(LockOrderOutput.ServiceCollectionExtension)]
    public async Task Resolve_TwoThreadsCreateTheChainAndAProjectionOfOneAsynchronousSingleton_DoesNotDeadlock(LockOrderOutput output)
    {
        IServiceProvider provider = Create(output);
        CrossGate gate = provider.GetRequiredService<CrossGate>();
        AsyncCrossPanel panel = provider.GetRequiredService<AsyncCrossPanel>();
        gate.Arm();

        Task<Task<IAsyncCross>> cross = OnThread(panel.Cross);
        Task<AsyncCrossHub> hub = OnThread(provider.GetRequiredService<AsyncCrossHub>);

        if(!await EndAsync(cross, hub))
        {
            Assert.Fail("The two threads did not end: each one waits for the lock that the other one holds.");
        }

        IAsyncCrossTap tap = await (await hub).Tap;
        await Assert.That(gate.Met).IsTrue();
        await Assert.That((await await cross).Describe()).IsEqualTo("layer(cross,True)");
        await Assert.That(tap.Describe()).IsEqualTo("cross");
        await ((IAsyncDisposable)provider).DisposeAsync();
    }

    [Test]
    [Arguments(LockOrderOutput.Lock)]
    [Arguments(LockOrderOutput.CompareExchange)]
    [Arguments(LockOrderOutput.ServiceCollectionExtension)]
    public async Task Resolve_TwoThreadsCreateTheChainOfOneAsynchronousSingletonAndItsAsynchronousDependency_DoesNotDeadlock(LockOrderOutput output)
    {
        IServiceProvider provider = Create(output);
        CrossGate gate = provider.GetRequiredService<CrossGate>();
        AsyncCrossPanel panel = provider.GetRequiredService<AsyncCrossPanel>();
        gate.Arm();

        Task<Task<IAsyncDeep>> deep = OnThread(panel.Deep);
        Task<Task<AsyncDeepHub>> hub = OnThread(panel.DeepHub);

        if(!await EndAsync(deep, hub))
        {
            Assert.Fail("The two threads did not end: each one waits for the lock that the other one holds.");
        }

        IAsyncDeepTap tap = await (await await hub).Tap;
        await Assert.That(gate.Met).IsTrue();
        await Assert.That((await await deep).Describe()).IsEqualTo("layer(deep)");
        await Assert.That(tap.Describe()).IsEqualTo("deep");
        await ((IAsyncDisposable)provider).DisposeAsync();
    }

    /// <summary>
    /// The services of an imported module. The composition root cannot write the two service types of the asynchronous
    /// Singleton, so it keeps the task of each one as an object. With one thread, each sequence is valid.
    /// </summary>
    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Resolve_OneThreadAndInternalServiceTypesOfAModule_EachSequenceIsValid(ModuleOutput output)
    {
        await using ModuleRoot chainFirst = new(output);
        string cross = await chainFirst.Provider.GetRequiredService<IModuleCrossTasks>().CrossAsync();
        string tap = await chainFirst.Provider.GetRequiredService<IModuleCrossHub>().TapAsync();

        await using ModuleRoot hubFirst = new(output);
        string laterTap = await hubFirst.Provider.GetRequiredService<IModuleCrossHub>().TapAsync();
        string laterCross = await hubFirst.Provider.GetRequiredService<IModuleCrossTasks>().CrossAsync();

        await Assert.That(cross).IsEqualTo("layer(cross)");
        await Assert.That(tap).IsEqualTo("cross");
        await Assert.That(laterTap).IsEqualTo("cross");
        await Assert.That(laterCross).IsEqualTo("layer(cross)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Resolve_TwoThreadsCreateTheTasksOfTwoInternalServiceTypesOfOneAsynchronousSingleton_DoesNotDeadlock(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        ModuleCrossGate gate = root.Provider.GetRequiredService<ModuleCrossGate>();
        IModuleCrossTasks tasks = root.Provider.GetRequiredService<IModuleCrossTasks>();
        gate.Arm();

        Task<Task<string>> cross = OnThread(tasks.CrossAsync);
        Task<IModuleCrossHub> hub = OnThread(root.Provider.GetRequiredService<IModuleCrossHub>);

        if(!await EndAsync(cross, hub))
        {
            Assert.Fail("The two threads did not end: each one waits for the lock that the other one holds.");
        }

        string tap = await (await hub).TapAsync();
        await Assert.That(gate.Met).IsTrue();
        await Assert.That(await await cross).IsEqualTo("layer(cross)");
        await Assert.That(tap).IsEqualTo("cross");
        await root.DisposeAsync();
    }
}
