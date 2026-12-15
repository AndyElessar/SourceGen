namespace SourceGen.Ioc.TestAot.Container;

/// <summary>
/// Decorators in the container (Semantics.spec, "Decorators"; Container.Output.spec, "Service types", "Resolution of a
/// closed definition" and "Order").
/// </summary>
public class DecoratorTests
{
    [Test]
    public async Task GetService_SingletonWithDecorators_ReturnsTheOutermostLayerAroundTheSharedInstance()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        IPipeline pipeline = root.GetRequiredService<IPipeline>();
        Pipeline implementation = root.GetRequiredService<Pipeline>();

        await Assert.That(pipeline).IsTypeOf<OuterPipeline>();
        await Assert.That(pipeline.Inner).IsTypeOf<InnerPipeline>();
        await Assert.That(ReferenceEquals(pipeline.Inner!.Inner, implementation)).IsTrue();
        await Assert.That(((InnerPipeline)pipeline.Inner).Clock).IsSameReferenceAs(root.Clock);
        await Assert.That(ReferenceEquals(scope.GetRequiredService<IPipeline>(), pipeline)).IsTrue();
        await Assert.That(ReferenceEquals(root.GetRequiredService<IEnumerable<IPipeline>>().Single(), pipeline)).IsTrue();
    }

    [Test]
    public async Task GetService_LazyOfADecoratedService_GivesTheSameOutermostLayer()
    {
        using AppContainer root = new();

        await Assert.That(ReferenceEquals(root.GetRequiredService<PipelineUser>().Pipeline, root.GetRequiredService<IPipeline>())).IsTrue();
        await Assert.That(ReferenceEquals(root.Pipeline, root.GetRequiredService<IPipeline>())).IsTrue();
        await Assert.That(ReferenceEquals(root.GetRequiredService<Lazy<IPipeline>>().Value, root.GetRequiredService<IPipeline>())).IsTrue();
    }

    [Test]
    public async Task GetService_FuncPairAndDictionaryOfADecoratedService_GiveTheOutermostLayer()
    {
        using AppContainer root = new();

        StepUser user = root.GetRequiredService<StepUser>();

        await Assert.That(ReferenceEquals(user.Pipeline, root.GetRequiredService<IPipeline>())).IsTrue();
        await Assert.That(user.Pair.Key).IsEqualTo(KeyedStep.Key);
        await Assert.That(user.Pair.Value).IsTypeOf<KeyedStepDecorator>();
        await Assert.That(user.Pairs.Single().Value).IsTypeOf<KeyedStepDecorator>();
        await Assert.That(user.Steps[KeyedStep.Key]).IsTypeOf<KeyedStepDecorator>();
    }

    [Test]
    public async Task GetService_ServiceTypeWithoutDecorator_ReturnsTheImplementationInstance()
    {
        using AppContainer root = new();

        await Assert.That(ReferenceEquals(root.GetRequiredService<IPipelineInfo>(), root.GetRequiredService<Pipeline>())).IsTrue();
    }

    [Test]
    public async Task GetService_ScopedWithDecorator_BuildsOneChainForEachScope()
    {
        using AppContainer root = new();
        using AppContainer first = root.CreateScope();
        using AppContainer second = root.CreateScope();

        ScopedStepDecorator step = (ScopedStepDecorator)first.GetRequiredService<IScopedStep>();

        await Assert.That(ReferenceEquals(first.GetRequiredService<IScopedStep>(), step)).IsTrue();
        await Assert.That(ReferenceEquals(step.Inner, first.GetRequiredService<ScopedStep>())).IsTrue();
        await Assert.That(step.Session).IsSameReferenceAs(first.GetRequiredService<Session>());
        await Assert.That(ReferenceEquals(second.GetRequiredService<IScopedStep>(), step)).IsFalse();
    }

    [Test]
    public async Task GetKeyedService_TransientWithDecorator_BuildsANewChainWithTheKey()
    {
        using AppContainer root = new();

        KeyedStepDecorator first = (KeyedStepDecorator)root.GetRequiredKeyedService<IKeyedStep>(KeyedStep.Key);
        KeyedStepDecorator second = (KeyedStepDecorator)root.GetRequiredKeyedService<IKeyedStep>(KeyedStep.Key);

        await Assert.That(first.ServiceKey).IsEqualTo(KeyedStep.Key);
        await Assert.That(first.Inner).IsTypeOf<KeyedStep>();
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(first.Inner, second.Inner)).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Dispose_SingletonWithDecorators_DisposesFromTheOutermostLayerToTheImplementation(bool isAsync)
    {
        AppContainer root = new();
        DecoratorLog log = root.GetRequiredService<DecoratorLog>();
        _ = root.GetRequiredService<IPipeline>();

        if(isAsync)
        {
            await root.DisposeAsync();
        }
        else
        {
            root.Dispose();
        }

        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("OuterPipeline,InnerPipeline,Pipeline");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Dispose_ScopedWithDisposableLayers_DisposesEachLayerOneTimeAndThenTheImplementation(bool isAsync)
    {
        await using DisposableChainContainer root = new();
        DisposableChainContainer scope = root.CreateScope();
        DecoratorLog log = root.GetRequiredService<DecoratorLog>();
        IScopedPipe pipe = scope.GetRequiredService<IScopedPipe>();

        await Assert.That(pipe is ScopedPipeOuter { Inner: ScopedPipeMiddle { Inner: ScopedPipe } }).IsTrue();

        if(isAsync)
        {
            await scope.DisposeAsync();
        }
        else
        {
            scope.Dispose();
        }

        // DisposeAsync calls IAsyncDisposable.DisposeAsync by preference (Container.Output.spec, "Dispose and DisposeAsync")
        string middle = isAsync ? "ScopedPipeMiddle.DisposeAsync" : "ScopedPipeMiddle";
        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo($"ScopedPipeOuter,{middle},ScopedPipe");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Dispose_SingletonWhoseOnlyDisposableObjectIsTheMiddleLayer_DisposesThatLayer(bool isAsync)
    {
        DisposableChainContainer root = new();
        DecoratorLog log = root.GetRequiredService<DecoratorLog>();
        ISinglePipe pipe = root.GetRequiredService<ISinglePipe>();

        await Assert.That(pipe is SinglePipeOuter { Inner: SinglePipeMiddle { Inner: SinglePipe } }).IsTrue();

        if(isAsync)
        {
            await root.DisposeAsync();
        }
        else
        {
            root.Dispose();
        }

        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("SinglePipeMiddle");
    }

    [Test]
    [Arguments(ThreadSafeStrategy.Lock)]
    [Arguments(ThreadSafeStrategy.CompareExchange)]
    [Arguments(ThreadSafeStrategy.None)]
    public async Task GetService_OuterLayerFails_DisposesTheCreatedLayerAndNotTheImplementationAndARetrySucceeds(ThreadSafeStrategy strategy)
    {
        using IDisposable container = strategy switch
        {
            ThreadSafeStrategy.Lock => new LazyLockContainer(),
            ThreadSafeStrategy.CompareExchange => new CompareExchangeContainer(),
            _ => new NoLockContainer(),
        };
        IServiceProvider root = (IServiceProvider)container;
        DecoratorLog log = root.GetRequiredService<DecoratorLog>();
        log.FailOn = nameof(OuterPipeline);

        Exception? thrown = FactoryTests.Catch(() => root.GetService<IPipeline>());
        IReadOnlyList<string> disposed = log.Disposed;
        log.FailOn = null;
        IPipeline pipeline = root.GetRequiredService<IPipeline>();

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("OuterPipeline failed.");
        await Assert.That(string.Join(",", disposed)).IsEqualTo("InnerPipeline");
        await Assert.That(pipeline).IsTypeOf<OuterPipeline>();
        await Assert.That(ReferenceEquals(pipeline.Inner!.Inner, root.GetRequiredService<Pipeline>())).IsTrue();
    }

    [Test]
    public async Task GetService_CompareExchangeAndNoLock_BuildTheChain()
    {
        using CompareExchangeContainer compareExchange = new();
        using NoLockContainer noLock = new();
        using EagerContainer eager = new();

        await Assert.That(compareExchange.GetRequiredService<IPipeline>().Inner!.Inner).IsTypeOf<Pipeline>();
        await Assert.That(noLock.GetRequiredService<IPipeline>().Inner!.Inner).IsTypeOf<Pipeline>();
        await Assert.That(eager.GetRequiredService<IPipeline>().Inner!.Inner).IsTypeOf<Pipeline>();
    }

    [Test]
    public async Task GetService_OpenRegistrationWithOpenAndClosedDecorators_EachClosedTypeHasItsOwnChain()
    {
        using AppContainer root = new();

        IStage<int> numbers = root.GetRequiredService<IStage<int>>();
        IStage<string> texts = root.GetRequiredService<IStage<string>>();

        await Assert.That(numbers).IsTypeOf<ValueStage<int>>();
        await Assert.That(numbers.Inner).IsTypeOf<TracingStage<int>>();
        await Assert.That(((TracingStage<int>)numbers.Inner!).Clock).IsSameReferenceAs(root.Clock);
        await Assert.That(numbers.Inner!.Inner).IsTypeOf<IntStage>();
        await Assert.That(ReferenceEquals(numbers.Inner.Inner!.Inner, root.GetRequiredService<Stage<int>>())).IsTrue();

        // The constraint of ValueStage<T> does not fit string, and IntStage is a decorator of IStage<int> only
        await Assert.That(texts).IsTypeOf<TracingStage<string>>();
        await Assert.That(ReferenceEquals(texts.Inner, root.GetRequiredService<Stage<string>>())).IsTrue();
    }
}
