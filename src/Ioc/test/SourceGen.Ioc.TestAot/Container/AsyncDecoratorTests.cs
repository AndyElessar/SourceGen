namespace SourceGen.Ioc.TestAot.Container;

/// <summary>
/// The decorator chains of asynchronous services in the container (Container.Output.spec, "Asynchronous closed
/// definitions", and "Asynchronous closed definitions" under "Disposal").
/// </summary>
[NotInParallel(nameof(AsyncChainLog))]
public class AsyncDecoratorTests
{
    [Before(Test)]
    public void Reset() => AsyncChainLog.Reset();

    [Test]
    public async Task Singleton_TaskOfTheServiceType_BuildsTheChainOneTime()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer scope = root.CreateScope();

        Task<IAsyncChained> task = scope.GetRequiredService<Task<IAsyncChained>>();
        IAsyncChained outer = await task;
        AsyncChained instance = await root.GetRequiredService<Task<AsyncChained>>();

        await Assert.That(outer is AsyncChainOuter).IsTrue();
        await Assert.That(outer.Inner is AsyncChainMiddle).IsTrue();
        await Assert.That(ReferenceEquals(outer.Inner!.Inner, instance)).IsTrue();
        await Assert.That(instance.Ready).IsTrue();
        await Assert.That(ReferenceEquals(task, root.GetRequiredService<Task<IAsyncChained>>())).IsTrue();
        await Assert.That(ReferenceEquals(((AsyncChainOuter)outer).Clock, root.GetRequiredService<IClock>())).IsTrue();
        await Assert.That(AsyncChainLog.MiddleCreated).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConcurrentFirstResolution_BuildsOneChain(bool compareExchange)
    {
        for(int run = 0; run < 50; run++)
        {
            AsyncChainLog.Reset();
            await using AsyncContainer locked = new();
            await using AsyncCompareExchangeContainer free = new();
            IServiceProvider root = compareExchange ? free : locked;
            using Barrier barrier = new(4);
            object[] requested = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return (object)root.GetRequiredService<Task<IAsyncChained>>();
            })));
            Task<IAsyncChained>[] tasks = [.. requested.Cast<Task<IAsyncChained>>()];
            await Task.WhenAll(tasks);

            await Assert.That(tasks.All(task => ReferenceEquals(task, tasks[0]))).IsTrue();
            await Assert.That(AsyncChainLog.MiddleCreated).IsEqualTo(1);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposal_DisposesTheLayersOuterFirstAndThenTheInstance(bool asynchronous)
    {
        AsyncContainer root = new();
        await root.GetRequiredService<Task<IAsyncChained>>();

        if(asynchronous)
        {
            await root.DisposeAsync();
        }
        else
        {
            root.Dispose();
        }

        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("outer,middle,instance");
    }

    [Test]
    public async Task DisposeAsync_ChainThatIsNotComplete_WaitsAndKeepsTheOrder()
    {
        AsyncChainLog.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncContainer root = new();
        Task<IAsyncChained> task = root.GetRequiredService<Task<IAsyncChained>>();

        ValueTask disposal = root.DisposeAsync();
        await Assert.That(disposal.IsCompleted).IsFalse();
        AsyncChainLog.Gate.SetResult();
        await disposal;

        // The chain sees the disposal after it is built: it disposes its layers and fails
        await Assert.That(async () => await task).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("outer,middle,instance");
    }

    [Test]
    public async Task Dispose_ChainThatIsNotComplete_TheChainDisposesItsLayersLater()
    {
        AsyncChainLog.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncContainer root = new();
        Task<IAsyncChained> task = root.GetRequiredService<Task<IAsyncChained>>();

        root.Dispose();
        await Assert.That(AsyncChainLog.Disposals.Length).IsEqualTo(0);
        AsyncChainLog.Gate.SetResult();

        // No guarantee of the order: the continuation of the instance and the chain run independently
        await Assert.That(async () => await task).ThrowsExactly<ObjectDisposedException>();
        for(int wait = 0; wait < 300 && AsyncChainLog.Disposals.Length < 3; wait++)
        {
            await Task.Delay(100);
        }

        await Assert.That(string.Join(",", AsyncChainLog.Disposals.Order(StringComparer.Ordinal))).IsEqualTo("instance,middle,outer");
    }

    [Test]
    public async Task AfterDisposal_ChainWhoseOutermostLayerIsDisposed_TheTaskOfTheWrapperFails()
    {
        // The disposal disposes the outermost layer, so it removes the task of the chain. The instance needs no
        // disposal and stays: the wrapper builds a new chain, and the chain sees the disposal (Container.Output.spec,
        // "After disposal, and concurrency")
        await using AsyncContainer root = new();
        AsyncContainer scope = root.CreateScope();
        Func<Task<IAsyncScopedChained>> create = scope.GetRequiredService<Func<Task<IAsyncScopedChained>>>();
        AsyncScopedLayer layer = (AsyncScopedLayer)await scope.GetRequiredService<Task<IAsyncScopedChained>>();
        await scope.DisposeAsync();

        await Assert.That(layer.Disposed).IsTrue();
        await Assert.That(async () => await create()).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(async () => await create()).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task AfterDisposal_ChainWhoseOutermostLayerNeedsNoDisposal_IsKept()
    {
        // The disposal disposes the instance and keeps the outermost layer, so it keeps the task of the chain. This is
        // the rule of a synchronous chain: the inner layer is a disposed object
        AsyncContainer root = new();
        Func<Task<IAsyncFramed>> create = root.GetRequiredService<Func<Task<IAsyncFramed>>>();
        Task<IAsyncFramed> task = root.GetRequiredService<Task<IAsyncFramed>>();
        IAsyncFramed frame = await task;
        await root.DisposeAsync();

        await Assert.That(frame is AsyncFrame).IsTrue();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("framed");
        await Assert.That(ReferenceEquals(create(), task)).IsTrue();
    }

    [Test]
    public async Task FailedLayer_DisposesTheLayersThatItCreated_AndTheTaskStaysFailed()
    {
        AsyncChainLog.FailOuter = true;
        AsyncContainer root = new();

        Task<IAsyncChained> task = root.GetRequiredService<Task<IAsyncChained>>();
        await Assert.That(async () => await task).ThrowsExactly<FormatException>();

        await Assert.That(ReferenceEquals(task, root.GetRequiredService<Task<IAsyncChained>>())).IsTrue();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("middle");

        // The instance belongs to its own field
        await root.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("middle,instance");
    }

    [Test]
    public async Task Scoped_EachScopeBuildsItsChain_AndTheRootThrows()
    {
        await using AsyncContainer root = new();
        AsyncContainer first = root.CreateScope();
        await using AsyncContainer second = root.CreateScope();

        IAsyncScopedChained layer = await first.GetRequiredService<Task<IAsyncScopedChained>>();
        IAsyncScopedChained other = await second.GetRequiredService<Task<IAsyncScopedChained>>();

        await Assert.That(layer is AsyncScopedLayer { Inner: AsyncScopedChained }).IsTrue();
        await Assert.That(ReferenceEquals(layer, other)).IsFalse();
        await Assert.That(() => { _ = root.GetRequiredService<Task<IAsyncScopedChained>>(); }).ThrowsExactly<InvalidOperationException>();

        await first.DisposeAsync();
        await Assert.That(((AsyncScopedLayer)layer).Disposed).IsTrue();
    }

    [Test]
    public async Task TwoServiceTypesWithChains_DisposesBothChainsBeforeTheInstance()
    {
        await using AsyncContainer root = new();
        AsyncContainer scope = root.CreateScope();

        IAsyncLeft left = await scope.GetRequiredService<Task<IAsyncLeft>>();
        IAsyncRight right = await scope.GetRequiredService<Task<IAsyncRight>>();
        await Assert.That(ReferenceEquals(((AsyncLeftLayer)left).Inner, ((AsyncRightLayer)right).Inner)).IsTrue();

        await scope.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("left,right,pair");
    }

    [Test]
    public async Task AsynchronousDecorator_TheInstanceIsACompletedTask_AndTheLayerIsAwaited()
    {
        AsyncContainer root = new();

        IAsyncWarmed warmed = await root.GetRequiredService<Task<IAsyncWarmed>>();
        Task<AsyncWarmed> instance = root.GetRequiredService<Task<AsyncWarmed>>();

        await Assert.That(warmed is AsyncWarming { Warm: true }).IsTrue();
        await Assert.That(instance.IsCompletedSuccessfully).IsTrue();
        await Assert.That(ReferenceEquals(((AsyncWarming)warmed).Inner, await instance)).IsTrue();
        // A synchronous request of an asynchronous service gets null on purpose: SGIOC507 tells that no output generates it
#pragma warning disable SGIOC507
        await Assert.That(root.GetService(typeof(IAsyncWarmed)) is null).IsTrue();
#pragma warning restore SGIOC507

        await root.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming,warmed");
    }

    [Test]
    public async Task AsynchronousDecorator_FailedInstance_TheTaskStaysFailed()
    {
        AsyncChainLog.FailInstance = true;
        await using AsyncContainer root = new();

        Task<AsyncWarmed> instance = root.GetRequiredService<Task<AsyncWarmed>>();
        await Assert.That(async () => await instance).ThrowsExactly<FormatException>();
        await Assert.That(async () => await root.GetRequiredService<Task<IAsyncWarmed>>()).ThrowsExactly<FormatException>();

        AsyncChainLog.FailInstance = false;
        await Assert.That(ReferenceEquals(instance, root.GetRequiredService<Task<AsyncWarmed>>())).IsTrue();
    }

    [Test]
    public async Task AsynchronousDecorator_FailedLayer_DisposesTheLayer()
    {
        AsyncChainLog.FailWarming = true;
        AsyncContainer root = new();

        await Assert.That(async () => await root.GetRequiredService<Task<IAsyncWarmed>>()).ThrowsExactly<FormatException>();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming");

        await root.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming,warmed");
    }

    [Test]
    public async Task FuncWithArguments_BuildsANewChainAroundEachTask()
    {
        await using AsyncContainer root = new();

        AsyncChainConsumer consumer = root.GetRequiredService<AsyncChainConsumer>();
        IAsyncLabel first = await consumer.Labels("a");
        IAsyncLabel second = await consumer.Labels("b");

        await Assert.That(first is AsyncLabelUpper).IsTrue();
        await Assert.That(first.Name).IsEqualTo("A!");
        await Assert.That(second.Name).IsEqualTo("B!");
        await Assert.That(ReferenceEquals(await consumer.Instance, (await consumer.Chained).Inner!.Inner)).IsTrue();
    }
}
