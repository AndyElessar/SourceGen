using SourceGen.Ioc.TestAot.Container;

namespace SourceGen.Ioc.TestAot.ServiceCollectionExtension;

/// <summary>
/// The decorator chains of asynchronous services in the service collection extension (ServiceCollection.Output.spec,
/// "Asynchronous decorator chain").
/// </summary>
[NotInParallel(nameof(AsyncChainLog))]
public class AsyncDecoratorTests
{
    [Before(Test)]
    public void Reset() => AsyncChainLog.Reset();

    private static ServiceProvider Build()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.Async);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task AddTestAot_TaskOfTheServiceType_TheOwnerOfTheChainBuildsItOneTime()
    {
        await using ServiceProvider provider = Build();

        AsyncChainConsumer consumer = provider.GetRequiredService<AsyncChainConsumer>();
        AsyncChainConsumer other = provider.GetRequiredService<AsyncChainConsumer>();
        IAsyncChained outer = await consumer.Chained;

        await Assert.That(outer is AsyncChainOuter).IsTrue();
        await Assert.That(outer.Inner is AsyncChainMiddle).IsTrue();
        await Assert.That(ReferenceEquals(outer.Inner!.Inner, await consumer.Instance)).IsTrue();
        await Assert.That(ReferenceEquals(outer, await other.Chained)).IsTrue();
        await Assert.That(AsyncChainLog.MiddleCreated).IsEqualTo(1);
        await Assert.That(provider.GetService(typeof(IAsyncChained)) is null).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AddTestAot_Disposal_DisposesTheChainAndThenTheInstance(bool asynchronous)
    {
        ServiceProvider provider = Build();
        await provider.GetRequiredService<AsyncChainConsumer>().Chained;

        if(asynchronous)
        {
            await provider.DisposeAsync();
        }
        else
        {
            provider.Dispose();
        }

        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("outer,middle,instance");
    }

    [Test]
    public async Task AddTestAot_DisposeAsync_ChainThatIsNotComplete_WaitsAndKeepsTheOrder()
    {
        AsyncChainLog.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ServiceProvider provider = Build();
        Task<IAsyncChained> task = provider.GetRequiredService<AsyncChainConsumer>().Chained;

        ValueTask disposal = provider.DisposeAsync();
        await Assert.That(disposal.IsCompleted).IsFalse();
        AsyncChainLog.Gate.SetResult();
        await disposal;

        await Assert.That(await task is AsyncChainOuter).IsTrue();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("outer,middle,instance");
    }

    [Test]
    public async Task AddTestAot_FailedLayer_DisposesTheLayersThatItCreated()
    {
        AsyncChainLog.FailOuter = true;
        ServiceProvider provider = Build();

        Task<IAsyncChained> task = provider.GetRequiredService<AsyncChainConsumer>().Chained;
        await Assert.That(async () => await task).ThrowsExactly<FormatException>();
        await Assert.That(ReferenceEquals(task, provider.GetRequiredService<AsyncChainConsumer>().Chained)).IsTrue();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("middle");

        // The owner of the instance disposes it
        await provider.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("middle,instance");
    }

    [Test]
    public async Task AddTestAot_Scoped_EachScopeBuildsItsChain()
    {
        await using ServiceProvider provider = Build();
        AsyncServiceScope first = provider.CreateAsyncScope();
        await using AsyncServiceScope second = provider.CreateAsyncScope();

        IAsyncScopedChained layer = await first.ServiceProvider.GetRequiredService<Lazy<Task<IAsyncScopedChained>>>().Value;
        IAsyncScopedChained other = await second.ServiceProvider.GetRequiredService<Lazy<Task<IAsyncScopedChained>>>().Value;

        await Assert.That(layer is AsyncScopedLayer { Inner: AsyncScopedChained }).IsTrue();
        await Assert.That(ReferenceEquals(layer, other)).IsFalse();

        await first.DisposeAsync();
        await Assert.That(((AsyncScopedLayer)layer).Disposed).IsTrue();
    }

    [Test]
    public async Task AddTestAot_TwoServiceTypesWithChains_DisposesBothChainsBeforeTheInstance()
    {
        await using ServiceProvider provider = Build();
        AsyncServiceScope scope = provider.CreateAsyncScope();

        IAsyncLeft left = await scope.ServiceProvider.GetRequiredService<Lazy<Task<IAsyncLeft>>>().Value;
        IAsyncRight right = await scope.ServiceProvider.GetRequiredService<Lazy<Task<IAsyncRight>>>().Value;
        await Assert.That(ReferenceEquals(((AsyncLeftLayer)left).Inner, ((AsyncRightLayer)right).Inner)).IsTrue();

        // MS.DI disposes in the reverse order of creation: the owner of the instance comes before both owners of the chains
        await scope.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("right,left,pair");
    }

    [Test]
    public async Task AddTestAot_FuncWithArguments_ADependencyOfALayerFails_TheInstanceIsDisposed()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.Tagged);
        ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        Func<int, Task<IAsyncFragile>> create = provider.GetRequiredService<AsyncFragileConsumer>().Create;
        await Assert.That(async () => await create(1)).ThrowsExactly<FormatException>();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("fragile");

        // The empty holder got nothing, so the instance is not disposed again
        await provider.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("fragile");
    }

    [Test]
    public async Task AddTestAot_AsynchronousDecorator_TheOwnersDisposeTheLayerAndTheInstance()
    {
        ServiceProvider provider = Build();
        AsyncWarmedConsumer consumer = provider.GetRequiredService<AsyncWarmedConsumer>();

        IAsyncWarmed warmed = await consumer.Warmed;
        await Assert.That(warmed is AsyncWarming { Warm: true }).IsTrue();
        await Assert.That(ReferenceEquals(((AsyncWarming)warmed).Inner, await consumer.Instance)).IsTrue();

        await provider.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming,warmed");
    }

    [Test]
    public async Task AddTestAot_AsynchronousDecorator_FailedInstance_TheTaskStaysFailed()
    {
        AsyncChainLog.FailInstance = true;
        await using ServiceProvider provider = Build();

        Task<AsyncWarmed> instance = provider.GetRequiredService<AsyncWarmedConsumer>().Instance;
        await Assert.That(async () => await instance).ThrowsExactly<FormatException>();
        await Assert.That(async () => await provider.GetRequiredService<AsyncWarmedConsumer>().Warmed).ThrowsExactly<FormatException>();

        AsyncChainLog.FailInstance = false;
        await Assert.That(ReferenceEquals(instance, provider.GetRequiredService<AsyncWarmedConsumer>().Instance)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_AsynchronousDecorator_FailedLayer_DisposesTheLayer()
    {
        AsyncChainLog.FailWarming = true;
        ServiceProvider provider = Build();

        await Assert.That(async () => await provider.GetRequiredService<AsyncWarmedConsumer>().Warmed).ThrowsExactly<FormatException>();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming");

        await provider.DisposeAsync();
        await Assert.That(string.Join(",", AsyncChainLog.Disposals)).IsEqualTo("warming,warmed");
    }

    [Test]
    public async Task AddTestAot_FuncWithArguments_BuildsANewChainAroundEachTask()
    {
        await using ServiceProvider provider = Build();

        Func<string, Task<IAsyncLabel>> labels = provider.GetRequiredService<AsyncChainConsumer>().Labels;
        IAsyncLabel first = await labels("a");

        await Assert.That(first is AsyncLabelUpper).IsTrue();
        await Assert.That(first.Name).IsEqualTo("A!");
        await Assert.That((await labels("b")).Name).IsEqualTo("B!");
    }
}
