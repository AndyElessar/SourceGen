using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The decorator chains of the asynchronous instance definitions of an imported module at run time (Module.Output.spec,
/// "Decorator entry"; Container.Output.spec, "Asynchronous closed definitions", "After disposal, and concurrency";
/// ServiceCollection.Output.spec, "Asynchronous decorator chain"). An output gives only the task of such a service,
/// so each test gets it from a dependency site.
/// </summary>
public class AsynchronousDecoratorEntryTests
{
    private const string AsyncLayer = "warm:True:null(quick)";
    private const string AsyncInstance = "tap:async-instance(slow:True)";
    private const string Both = "tap:both(warm:True:null(slow:True))";
    private const string Fragile = "fragile(drain(quick))";

    private static Task<Exception?> CatchAsync(Func<Task> resolve) => AsynchronousEntryTests.CatchAsync(resolve);

    /// <summary>Calls a <c>Func</c> of a task, and tells an exception of the call from a failure of the task that the call gives.</summary>
    private static async Task<string> OutcomeAsync(Func<Task> resolve)
    {
        Task task;
        try
        {
            task = resolve();
        }
        catch(Exception e)
        {
            return $"throws {e.GetType().Name}";
        }

        return await CatchAsync(() => task) is { } failure ? $"gives a task that fails with {failure.GetType().Name}" : "gives a task that completes";
    }

    /// <summary>
    /// Waits for each task that the consumer got at its creation. A test does this before it disposes a scope, so that
    /// each chain exists at the disposal: a chain that ends after the disposal of a container started fails with
    /// <see cref="ObjectDisposedException"/> and disposes its own layers (see <see cref="PendingTaskDisposalTests"/>).
    /// </summary>
    private static Task AllOfAsync(IModuleDecoratedTasks tasks) => Task.WhenAll(tasks.Relay, tasks.ScopedRelay, tasks.Bridge, tasks.ScopedBridge);

    [Test]
    [Arguments(ModuleOutput.Container, IModuleFlow.AsyncLayer, AsyncLayer)]
    [Arguments(ModuleOutput.Container, IModuleFlow.AsyncInstance, AsyncInstance)]
    [Arguments(ModuleOutput.Container, IModuleFlow.Both, Both)]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFlow.AsyncLayer, AsyncLayer)]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFlow.AsyncInstance, AsyncInstance)]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFlow.Both, Both)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFlow.AsyncLayer, AsyncLayer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFlow.AsyncInstance, AsyncInstance)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFlow.Both, Both)]
    public async Task Chain_LayerOrInstanceIsAsynchronous_TheTaskHasTheOutermostLayerAfterEachInjectionMethod(ModuleOutput output, string key, string expected)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        Func<Task<IModuleFlow>> flow = scope.ServiceProvider.GetRequiredService<HostFlowPanel>().Flow(key);
        Task<IModuleFlow> task = flow();

        await Assert.That((await task).Describe()).IsEqualTo(expected);
        await Assert.That(ReferenceEquals(flow(), task)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Chain_OptionalDependencyOfAnAsynchronousLayerSuppliedAtRunTime_EntryUsesTheValue(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton<IHostExtra, HostExtra>());
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleFlow flow = await scope.ServiceProvider.GetRequiredService<HostFlowPanel>().Flow(IModuleFlow.AsyncLayer)();

        await Assert.That(flow.Describe()).IsEqualTo("warm:True:HostExtra(quick)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Chain_EachRequestInTheScope_GetsTheSameTask(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        HostFlowPanel panel = first.ServiceProvider.GetRequiredService<HostFlowPanel>();
        HostFlowPanel other = second.ServiceProvider.GetRequiredService<HostFlowPanel>();
        HostFlowLists lists = first.ServiceProvider.GetRequiredService<HostFlowLists>();
        Task<IModuleFlow> both = panel.Flow(IModuleFlow.Both)();
        await Task.WhenAll(lists.AnyKey);

        await Assert.That((await lists.Both).Describe()).IsEqualTo(Both);
        await Assert.That(ReferenceEquals(lists.Both, both)).IsTrue();
        await Assert.That(ReferenceEquals(panel.LazyBoth.Value, both)).IsTrue();
        await Assert.That(ReferenceEquals(lists.Dictionary[IModuleFlow.Both], both)).IsTrue();

        // The chain with both layers is Scoped, and the chain around the asynchronous instance is a Singleton
        await Assert.That(ReferenceEquals(await other.Flow(IModuleFlow.Both)(), await both)).IsFalse();
        await Assert.That(ReferenceEquals(other.Flow(IModuleFlow.AsyncInstance)(), panel.Flow(IModuleFlow.AsyncInstance)())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task CollectionOfTasks_DecoratedServices_HasTheTaskOfEachOutermostLayer(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostFlowPanel panel = scope.ServiceProvider.GetRequiredService<HostFlowPanel>();
        Task<IModuleFlow>[] tasks = [.. scope.ServiceProvider.GetRequiredService<HostFlowLists>().AnyKey];
        IModuleFlow[] flows = await Task.WhenAll(tasks);

        // The order of the names of the implementation types, and then of the keys
        await Assert.That(string.Join(";", flows.Select(static flow => flow.Describe()))).IsEqualTo($"{AsyncLayer};{Fragile};{AsyncInstance};{Both}");
        await Assert.That(ReferenceEquals(tasks[0], panel.Flow(IModuleFlow.AsyncLayer)())).IsTrue();
        await Assert.That(ReferenceEquals(tasks[2], panel.Flow(IModuleFlow.AsyncInstance)())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_AsynchronousChains_DisposeEachLayerFromTheOutermostOneAndThenTheInstance(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        HostFlowPanel panel = scope.ServiceProvider.GetRequiredService<HostFlowPanel>();

        IModuleFlow[] flows = await Task.WhenAll(panel.Flow(IModuleFlow.Both)(), panel.Flow(IModuleFlow.AsyncInstance)());
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed);
        await root.DisposeAsync();

        // Only the owners dispose the objects of an asynchronous definition, one time, also in MS.DI
        await Assert.That(flows[0].Describe()).IsEqualTo(Both);
        await Assert.That(flows[1].Describe()).IsEqualTo(AsyncInstance);
        await Assert.That(afterScope).IsEqualTo("FlowTap,FlowWarm,SlowFlow");
        await Assert.That(string.Join(",", root.Journal.Disposed.Skip(3))).IsEqualTo("FlowTap,SlowFlow");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousLayerFails_ScopedChain_TheCreatedLayersAreDisposedBeforeTheTaskFailsAndItStaysFailed(ModuleOutput output)
    {
        FormatException failure = new("The asynchronous injection method failed.");
        await using ModuleRoot root = new(output);
        AsyncServiceScope first = root.Provider.CreateAsyncScope();
        AsyncServiceScope second = root.Provider.CreateAsyncScope();
        Func<Task<IModuleFlow>> create = first.ServiceProvider.GetRequiredService<HostFlowPanel>().Flow(IModuleFlow.Fragile);

        root.Journal.AsyncFailure = failure;
        Task<IModuleFlow> failed = create();
        Exception? thrown = await CatchAsync(() => failed);

        // The decorator entry awaited the disposal of its layer, and then the chain awaited the disposal of the layer
        // under it: the two records exist when the task ends
        string atTheFailure = string.Join(",", root.Journal.Disposed);
        root.Journal.AsyncFailure = null;
        Task<IModuleFlow> again = create();
        IModuleFlow created = await second.ServiceProvider.GetRequiredService<HostFlowPanel>().Flow(IModuleFlow.Fragile)();
        await first.DisposeAsync();
        string afterFirstScope = string.Join(",", root.Journal.Disposed);
        await second.DisposeAsync();

        await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        await Assert.That(atTheFailure).IsEqualTo("FlowFragile.DisposeAsync,FlowDrain");
        await Assert.That(ReferenceEquals(again, failed)).IsTrue();
        await Assert.That(created.Describe()).IsEqualTo(Fragile);

        // The failed chain has no layer. The failure did not dispose its instance: the scope does
        await Assert.That(afterFirstScope).IsEqualTo(atTheFailure + ",QuickFlow");
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo(afterFirstScope + ",FlowFragile.DisposeAsync,FlowDrain,QuickFlow");
        await Assert.That(root.Journal.Created.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_TaskOfAChain_EachRequestInTheScopeGetsTheSameTaskOfTheOutermostLayer(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleDecoratedTasks tasks = first.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();
        IModuleDecoratedTasks same = first.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();
        IModuleDecoratedTasks other = second.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();

        await Task.WhenAll(AllOfAsync(tasks), AllOfAsync(other));

        await Assert.That(await tasks.DescribeAsync()).IsEqualTo("shield(relay:True),shield(relay:True),rail:True(bridge),rail:True(bridge)");
        await Assert.That(ReferenceEquals(tasks.RelayOfLazy(), tasks.Relay)).IsTrue();
        await Assert.That(ReferenceEquals(tasks.RelayOfFunc(), tasks.Relay)).IsTrue();
        await Assert.That(ReferenceEquals(same.Relay, tasks.Relay)).IsTrue();
        await Assert.That(ReferenceEquals(other.Relay, tasks.Relay)).IsTrue();
        await Assert.That(ReferenceEquals(tasks.ScopedRelayOfFunc(), tasks.ScopedRelay)).IsTrue();
        await Assert.That(ReferenceEquals(same.ScopedRelay, tasks.ScopedRelay)).IsTrue();
        await Assert.That(ReferenceEquals(other.ScopedRelay, tasks.ScopedRelay)).IsFalse();
        await Assert.That(ReferenceEquals(tasks.BridgeOfFunc(), tasks.Bridge)).IsTrue();
        await Assert.That(ReferenceEquals(other.Bridge, tasks.Bridge)).IsTrue();
        await Assert.That(ReferenceEquals(tasks.ScopedBridgeOfLazy(), tasks.ScopedBridge)).IsTrue();
        await Assert.That(ReferenceEquals(tasks.ScopedBridgeOfFunc(), tasks.ScopedBridge)).IsTrue();
        await Assert.That(ReferenceEquals(same.ScopedBridge, tasks.ScopedBridge)).IsTrue();
        await Assert.That(ReferenceEquals(other.ScopedBridge, tasks.ScopedBridge)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AfterDisposal_TaskOfAChainWhoseOutermostLayerNeedsNoDisposal_ContainerKeepsTheTask(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleDecoratedTasks tasks = scope.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();
        await AllOfAsync(tasks);

        // The disposal disposes the instance of each relay. The result of the task is the outermost layer, which needs
        // no disposal (Container.Output.spec, "After disposal, and concurrency")
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed.Order());
        Task? scoped = null;
        Exception? scopedFailure = FactoryTests.Catch(() => scoped = tasks.ScopedRelayOfFunc());
        await root.DisposeAsync();
        Task? relay = null;
        Exception? relayFailure = FactoryTests.Catch(() => relay = tasks.RelayOfFunc());

        await Assert.That(afterScope).IsEqualTo("BridgeRail,ModuleRelay");
        await Assert.That(string.Join(",", root.Journal.Disposed.Order())).IsEqualTo("BridgeRail,BridgeRail,ModuleRelay,ModuleRelay");

        // A provider of MS.DI resolves nothing after its disposal
        if(output is ModuleOutput.ServiceCollectionExtension)
        {
            await Assert.That(scopedFailure).IsTypeOf<ObjectDisposedException>();
            await Assert.That(relayFailure).IsTypeOf<ObjectDisposedException>();
        }
        else
        {
            await Assert.That(scopedFailure is null).IsTrue();
            await Assert.That(ReferenceEquals(scoped, tasks.ScopedRelay)).IsTrue();
            await Assert.That(relayFailure is null).IsTrue();
            await Assert.That(ReferenceEquals(relay, tasks.Relay)).IsTrue();
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AfterDisposal_TaskOfAChainWhoseOutermostLayerIsDisposed_ContainerGivesATaskThatFails(ModuleOutput output)
    {
        // The instance of each bridge needs no disposal, and the outermost layer does: the disposal removes the task of
        // the service type, and a Func from before the disposal must create the task again
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleDecoratedTasks tasks = scope.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();
        await AllOfAsync(tasks);
        await scope.DisposeAsync();
        int railsAfterScope = root.Journal.Disposed.Count(static name => name == "BridgeRail");

        string scoped = await OutcomeAsync(tasks.ScopedBridgeOfFunc);
        await root.DisposeAsync();
        string bridge = await OutcomeAsync(tasks.BridgeOfFunc);
        string again = await OutcomeAsync(tasks.BridgeOfFunc);

        // A container starts a new chain. The chain sees the disposal after it created its layers, and its task fails.
        // A provider of MS.DI throws for each resolution after its disposal: the Func gives no task
        string expected = output is ModuleOutput.ServiceCollectionExtension
            ? "throws ObjectDisposedException"
            : "gives a task that fails with ObjectDisposedException";
        await Assert.That(railsAfterScope).IsEqualTo(1);
        await Assert.That(scoped).IsEqualTo(expected);
        await Assert.That(bridge).IsEqualTo(expected);
        await Assert.That(again).IsEqualTo(expected);

        // A container can create a layer for a request after the disposal. It then disposes that layer
        await AsynchronousEntryTests.EachCreatedIsDisposedAsync(root.Journal);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_FuncWithAnArgument_BuildsAnAsynchronousChainForEachCall(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleDecoratedTasks tasks = scope.ServiceProvider.GetRequiredService<IModuleDecoratedTasks>();
        await AllOfAsync(tasks);

        await Assert.That(await tasks.SealAsync("first")).IsEqualTo("wax:True(seal:first)");
        await Assert.That(await tasks.SealAsync("second")).IsEqualTo("wax:True(seal:second)");
    }
}
