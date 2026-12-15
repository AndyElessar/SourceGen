using SourceGen.Ioc.TestAot.Container;

namespace SourceGen.Ioc.TestAot.ServiceCollectionExtension;

/// <summary>The service collection extension with MS.DI (ServiceCollection.Output.spec).</summary>
public class ServiceCollectionExtensionTests
{
    private static ServiceProvider Build(params ReadOnlySpan<string> tags)
    {
        ServiceCollection services = new();
        services.AddTestAot(tags);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task AddTestAot_ThreeLifetimes_ResolveAsRegistered()
    {
        using ServiceProvider provider = Build();
        using IServiceScope first = provider.CreateScope();
        using IServiceScope second = provider.CreateScope();

        UnitOfWork unitOfWork = first.ServiceProvider.GetRequiredService<UnitOfWork>();

        await Assert.That(first.ServiceProvider.GetRequiredService<Session>()).IsSameReferenceAs(unitOfWork.Session);
        await Assert.That(second.ServiceProvider.GetRequiredService<Session>()).IsNotSameReferenceAs(unitOfWork.Session);
        await Assert.That(unitOfWork.Session.Repository.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(provider.GetRequiredService<Formatter>()).IsNotSameReferenceAs(provider.GetRequiredService<Formatter>());
    }

    [Test]
    public async Task AddTestAot_OpenRegistrations_RegistersTheDerivedRegistrationsAndTheConcreteOneWins()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        BinConsumer consumer = scope.ServiceProvider.GetRequiredService<BinConsumer>();
        IBin<string>[] all = [.. consumer.AllStrings];
        IConveyor<Guid> conveyor = consumer.Conveyor();

        await Assert.That(consumer.Numbers).IsTypeOf<Bin<int>>();
        await Assert.That(provider.GetRequiredService<IBin<int>>()).IsSameReferenceAs(consumer.Numbers);
        await Assert.That(consumer.Strings).IsTypeOf<StringBin>();
        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0]).IsTypeOf<Bin<string>>();
        await Assert.That(all[1]).IsSameReferenceAs(consumer.Strings);
        await Assert.That(conveyor).IsTypeOf<Conveyor<Guid>>();
        await Assert.That(conveyor.Bin).IsSameReferenceAs(provider.GetRequiredService<IBin<Guid>>());
        await Assert.That(conveyor.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());

        // In a dictionary, the concrete registration of a key wins over the derived registration
        BinDictionaryHost host = provider.GetRequiredService<BinDictionaryHost>();
        await Assert.That(host.Strings.Count).IsEqualTo(1);
        await Assert.That(host.Strings[BinKeys.Shared]).IsTypeOf<KeyedStringBin>();
        await Assert.That(host.Numbers[BinKeys.Shared]).IsTypeOf<KeyedBin<int>>();

        // Only the open registration whose constraints fit is registered for a closed type
        ShelfConsumer shelves = provider.GetRequiredService<ShelfConsumer>();
        await Assert.That(shelves.Numbers).IsTypeOf<ValueShelf<int>>();
        await Assert.That(shelves.Clocks).IsTypeOf<EntityShelf<SystemClock>>();
        await Assert.That(shelves.Strings.Any()).IsFalse();
    }

    [Test]
    public async Task AddTestAot_SingletonWithTwoServiceTypes_SharesOneInstance()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        SystemClock clock = scope.ServiceProvider.GetRequiredService<SystemClock>();

        await Assert.That(provider.GetRequiredService<IClock>()).IsSameReferenceAs(clock);
        await Assert.That(scope.ServiceProvider.GetRequiredService<IClock>()).IsSameReferenceAs(clock);
        await Assert.That(clock.Now).IsEqualTo(DateTimeOffset.UnixEpoch);
    }

    [Test]
    public async Task AddTestAot_ProviderDisposed_DisposesByTheHolderAndByEachResolvedServiceType()
    {
        ServiceProvider provider = Build();
        Journal journal = provider.GetRequiredService<Journal>();
        IServiceScope scope = provider.CreateScope();
        UnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<UnitOfWork>();

        scope.Dispose();
        Repository repository = provider.GetRequiredService<Repository>();
        provider.Dispose();

        // MS.DI tracks the holder and each object that a factory delegate returns, so an instance is disposed one time
        // by its holder and one time by each service type that was resolved (ServiceCollection.Output.spec, "Number of
        // disposals"; Constitution, "Documented differences from MS.DI"). The order is the reverse of creation.
        await Assert.That(unitOfWork.Session.Repository).IsSameReferenceAs(repository);
        await Assert.That(string.Join(",", journal.Disposed)).IsEqualTo("UnitOfWork,UnitOfWork,Session,Session,Repository,Repository,SystemClock,SystemClock");
    }

    [Test]
    public async Task AddTestAot_AsyncOnlyServiceInAScope_SyncDisposeThrowsAndDisposeAsyncDisposes()
    {
        using ServiceProvider provider = Build();
        Journal journal = provider.GetRequiredService<Journal>();
        IServiceScope first = provider.CreateScope();
        _ = first.ServiceProvider.GetRequiredService<AsyncResource>();
        AsyncServiceScope second = provider.CreateAsyncScope();
        _ = second.ServiceProvider.GetRequiredService<AsyncResource>();

        // Neither MS.DI nor the holder disposes the object synchronously (ServiceCollection.Output.spec, "Disposal"). MS.DI 10
        // throws at the first such object, before the holder, and MS.DI 11 collects the exceptions in an AggregateException:
        // one from MS.DI for the object that the factory returned, and one from the holder. DisposeAsync disposes it one
        // time by MS.DI and one time by the holder ("Number of disposals")
        Exception? thrown = await Assert.That(first.Dispose).Throws<Exception>();
        IReadOnlyList<Exception> errors = thrown is AggregateException aggregate ? aggregate.InnerExceptions : [thrown!];
        await Assert.That(errors.Count).IsEqualTo(thrown is AggregateException ? 2 : 1);
        await Assert.That(errors.All(static e => e is InvalidOperationException && e.Message.Contains("only implements IAsyncDisposable", StringComparison.Ordinal))).IsTrue();
        await Assert.That(journal.Disposed).DoesNotContain("AsyncResource");
        await second.DisposeAsync();

        await Assert.That(string.Join(",", journal.Disposed)).IsEqualTo("AsyncResource,AsyncResource");
    }

    [Test]
    public async Task AddTestAot_SingletonWithDecorators_SharesTheInstanceAndDisposesEachLayer()
    {
        ServiceProvider provider = Build();
        DecoratorLog log = provider.GetRequiredService<DecoratorLog>();
        using IServiceScope scope = provider.CreateScope();

        IPipeline pipeline = provider.GetRequiredService<IPipeline>();
        IPipelineInfo info = provider.GetRequiredService<IPipelineInfo>();

        await Assert.That(pipeline).IsTypeOf<OuterPipeline>();
        await Assert.That(pipeline.Inner).IsTypeOf<InnerPipeline>();
        await Assert.That(ReferenceEquals(pipeline.Inner!.Inner, info)).IsTrue();
        await Assert.That(ReferenceEquals(scope.ServiceProvider.GetRequiredService<IPipeline>(), pipeline)).IsTrue();
        await Assert.That(ReferenceEquals(provider.GetServices<IPipeline>().Single(), pipeline)).IsTrue();

        // MS.DI disposes in the reverse order of creation: the service type IPipelineInfo (the instance again), the
        // outermost layer by the registration of IPipeline, the holder of the chain (each layer), the holder of the
        // instance (ServiceCollection.Output.spec, "Decorator chain" and "Number of disposals")
        provider.Dispose();
        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("Pipeline,OuterPipeline,OuterPipeline,InnerPipeline,Pipeline");
    }

    [Test]
    public async Task AddTestAot_OnlyTheWrapperOfADecoratedServiceResolved_DisposesEachLayerOneTime()
    {
        ServiceProvider provider = Build();
        DecoratorLog log = provider.GetRequiredService<DecoratorLog>();

        IPipeline pipeline = provider.GetRequiredService<PipelineUser>().Pipeline;
        provider.Dispose();

        await Assert.That(pipeline).IsTypeOf<OuterPipeline>();
        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("OuterPipeline,InnerPipeline,Pipeline");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AddTestAot_ScopedWithDisposableLayers_DisposesEachLayerAndTheOutermostLayerTwoTimes(bool isAsync)
    {
        await using ServiceProvider provider = Build(TagNames.DisposableChain);
        DecoratorLog log = provider.GetRequiredService<DecoratorLog>();
        AsyncServiceScope scope = provider.CreateAsyncScope();
        IScopedPipe pipe = scope.ServiceProvider.GetRequiredService<IScopedPipe>();

        await Assert.That(pipe is ScopedPipeOuter { Inner: ScopedPipeMiddle { Inner: ScopedPipe } }).IsTrue();

        if(isAsync)
        {
            await scope.DisposeAsync();
        }
        else
        {
            scope.Dispose();
        }

        // MS.DI disposes in the reverse order of creation: the outermost layer by the registration of IScopedPipe, the
        // holder of the chain (each layer), the holder of the instance (ServiceCollection.Output.spec, "Decorator chain"
        // and "Number of disposals"). The holder calls IAsyncDisposable.DisposeAsync by preference ("Holder")
        string middle = isAsync ? "ScopedPipeMiddle.DisposeAsync" : "ScopedPipeMiddle";
        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo($"ScopedPipeOuter,ScopedPipeOuter,{middle},ScopedPipe");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AddTestAot_SingletonWhoseOnlyDisposableObjectIsTheMiddleLayer_DisposesThatLayer(bool isAsync)
    {
        ServiceProvider provider = Build(TagNames.DisposableChain);
        DecoratorLog log = provider.GetRequiredService<DecoratorLog>();
        ISinglePipe pipe = provider.GetRequiredService<ISinglePipe>();

        await Assert.That(pipe is SinglePipeOuter { Inner: SinglePipeMiddle { Inner: SinglePipe } }).IsTrue();

        if(isAsync)
        {
            await provider.DisposeAsync();
        }
        else
        {
            provider.Dispose();
        }

        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("SinglePipeMiddle");
    }

    [Test]
    public async Task AddTestAot_ScopedAndKeyedTransientWithDecorator_BuildTheirChains()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        ScopedStepDecorator step = (ScopedStepDecorator)scope.ServiceProvider.GetRequiredService<IScopedStep>();
        KeyedStepDecorator keyed = (KeyedStepDecorator)scope.ServiceProvider.GetRequiredKeyedService<IKeyedStep>(KeyedStep.Key);

        await Assert.That(ReferenceEquals(step.Inner, scope.ServiceProvider.GetRequiredService<ScopedStep>())).IsTrue();
        await Assert.That(step.Session).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<Session>());
        await Assert.That(keyed.ServiceKey).IsEqualTo(KeyedStep.Key);
        await Assert.That(keyed.Inner).IsTypeOf<KeyedStep>();
    }

    [Test]
    public async Task AddTestAot_FuncPairAndDictionaryOfADecoratedService_GiveTheOutermostLayer()
    {
        using ServiceProvider provider = Build();

        StepUser user = provider.GetRequiredService<StepUser>();

        await Assert.That(ReferenceEquals(user.Pipeline, provider.GetRequiredService<IPipeline>())).IsTrue();
        await Assert.That(user.Pair.Key).IsEqualTo(KeyedStep.Key);
        await Assert.That(user.Pair.Value).IsTypeOf<KeyedStepDecorator>();
        await Assert.That(user.Pairs.Single().Value).IsTypeOf<KeyedStepDecorator>();
        await Assert.That(user.Steps[KeyedStep.Key]).IsTypeOf<KeyedStepDecorator>();
    }

    [Test]
    public async Task AddTestAot_OuterLayerFails_DisposesTheCreatedLayerAndThrowsTheSameException()
    {
        using ServiceProvider provider = Build();
        DecoratorLog log = provider.GetRequiredService<DecoratorLog>();
        log.FailOn = nameof(OuterPipeline);

        Exception? thrown = FactoryTests.Catch(() => provider.GetService<IPipeline>());
        IReadOnlyList<string> disposed = log.Disposed;
        log.FailOn = null;

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("OuterPipeline failed.");
        await Assert.That(string.Join(",", disposed)).IsEqualTo("InnerPipeline");
        await Assert.That(provider.GetRequiredService<IPipeline>()).IsTypeOf<OuterPipeline>();
    }

    [Test]
    public async Task AddTestAot_CalledTwice_ThrowsAndLeavesServicesUnchanged()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        int count = services.Count;

        InvalidOperationException? thrown = await Assert.That(() => services.AddTestAot()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(thrown!.Message).Contains("AddTestAot");
        await Assert.That(thrown.Message).Contains("'SourceGen.Ioc.TestAot'");
        await Assert.That(services.Count).IsEqualTo(count);
    }

    [Test]
    public async Task AddTestAot_OptionalDependencyMissing_GetsNullOrTheDefaultValue()
    {
        using ServiceProvider provider = Build();

        OptionalConsumer consumer = provider.GetRequiredService<OptionalConsumer>();

        await Assert.That(consumer.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(consumer.Missing).IsNull();
        await Assert.That(consumer.Label).IsEqualTo("none");
        await Assert.That(consumer.Retries).IsEqualTo(3);
        await Assert.That(consumer.Level).IsEqualTo(Level.High);
        await Assert.That(consumer.Limit).IsNull();
    }

    [Test]
    public async Task AddTestAot_OptionalDependencyRegisteredByTheUser_GetsTheService()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        Missing missing = new();
        services.AddSingleton<IMissing>(missing);
        services.AddSingleton(typeof(int), (object)5);
        services.AddSingleton(typeof(int?), (object)7);
        services.AddSingleton<string>("label");
        using ServiceProvider provider = services.BuildServiceProvider();

        OptionalConsumer consumer = provider.GetRequiredService<OptionalConsumer>();

        await Assert.That(consumer.Missing).IsSameReferenceAs(missing);
        await Assert.That(consumer.Retries).IsEqualTo(5);
        await Assert.That(consumer.Limit).IsEqualTo(7);
        await Assert.That(consumer.Label).IsEqualTo("label");
        await Assert.That(consumer.Level).IsEqualTo(Level.High);
    }

    [Test]
    public async Task AddTestAot_KeyedRegistrations_ResolveByKey()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        IStore a = provider.GetRequiredKeyedService<IStore>(new string('a', 1));

        await Assert.That(provider.GetRequiredKeyedService<Store>("a")).IsSameReferenceAs(a);
        await Assert.That(provider.GetRequiredKeyedService<IStore>(new StoreKey("backup"))).IsNotSameReferenceAs(a);
        await Assert.That(provider.GetKeyedService<IStore>(1)).IsNull();
        await Assert.That(provider.GetRequiredKeyedService<IStore>(1L)).IsNotSameReferenceAs(a);
        await Assert.That(scope.ServiceProvider.GetKeyedServices<IStore>(KeyedService.AnyKey).Count()).IsEqualTo(5);
        await Assert.That(provider.GetService<IStore>()).IsNull();

        StoreConsumer consumer = provider.GetRequiredKeyedService<StoreConsumer>("a");
        await Assert.That(consumer.A).IsSameReferenceAs(a);
        await Assert.That(consumer.Inherited).IsSameReferenceAs(a);
        await Assert.That(consumer.Backup).IsSameReferenceAs(provider.GetRequiredKeyedService<IStore>(StoreKeys.Backup));
        await Assert.That(consumer.Key).IsEqualTo("a");
        await Assert.That(((Store)a).Key).IsEqualTo("a");
    }

    [Test]
    public async Task AddTestAot_InjectedMembers_AssignedInTheOrderOfTheSteps()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        services.AddSingleton<string>("label");
        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using IServiceScope scope = provider.CreateScope();

        InjectedScoped service = scope.ServiceProvider.GetRequiredService<InjectedScoped>();

        await Assert.That(service.Session).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<Session>());
        await Assert.That(service.Repository).IsSameReferenceAs(provider.GetRequiredService<Repository>());
        await Assert.That(service.BaseClock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(service.Missing).IsNull();
        await Assert.That(service.Label).IsEqualTo("label");
        await Assert.That(string.Join(",", service.Steps)).IsEqualTo("InitializeBase:True,Initialize:True:True:True");
    }

    [Test]
    public async Task AddTestAot_InjectionMethodThrows_DisposesTheInstanceOneTime()
    {
        using ServiceProvider provider = Build();
        Journal journal = provider.GetRequiredService<Journal>();
        IServiceScope scope = provider.CreateScope();

        Exception? thrown = Container.MemberInjectionTests.CatchInitialize(() => scope.ServiceProvider.GetService<InjectedScoped>());

        // MS.DI does not wrap the exception, and the creation method disposed the instance that nobody owns
        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("Initialize failed.");
        await Assert.That(string.Join(",", journal.Disposed)).IsEqualTo("InjectedScoped");

        InjectedScoped service = scope.ServiceProvider.GetRequiredService<InjectedScoped>();
        scope.Dispose();

        await Assert.That(service.Steps.Count).IsEqualTo(2);
        await Assert.That(journal.Disposed.Count(static d => d == "InjectedScoped")).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task AddTestAot_CollectionDependency_GetsTheRegistrationsInTheirOrder()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        PluginHost host = scope.ServiceProvider.GetRequiredService<PluginHost>();
        IPlugin[] all = [.. host.All];

        // The other collection types are registered as Transient services, built from the collection of MS.DI
        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0]).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<FirstPlugin>());
        await Assert.That(all[1]).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<SecondPlugin>());
        await Assert.That(host.List[1]).IsSameReferenceAs(all[1]);
        await Assert.That(host.Array.Length).IsEqualTo(2);
        await Assert.That(host.Extra.Single()).IsSameReferenceAs(scope.ServiceProvider.GetRequiredKeyedService<IPlugin>("extra"));
        await Assert.That(host.Keyed.Single()).IsSameReferenceAs(host.Extra[0]);
        await Assert.That(scope.ServiceProvider.GetRequiredService<IReadOnlyList<IPlugin>>().Count).IsEqualTo(2);
    }

    [Test]
    public async Task AddTestAot_LazyFuncAndTask_PointToTheRegistrationOfTheService()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        WrapperHost host = scope.ServiceProvider.GetRequiredService<WrapperHost>();

        await Assert.That(host.Session.IsValueCreated).IsFalse();
        await Assert.That(host.Session.Value).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<Session>());
        await Assert.That(host.Sessions()).IsSameReferenceAs(host.Session.Value);
        await Assert.That(host.Jobs()).IsNotSameReferenceAs(host.Jobs());
        await Assert.That(host.Clock.Value).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        IClock clock = host.ClockTask.Result;
        await Assert.That(clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(host.Store.Value).IsSameReferenceAs(provider.GetRequiredKeyedService<IStore>("a"));
    }

    [Test]
    public async Task AddTestAot_WrapperOfAServiceWithoutCandidate_TheSiteCreatesItAndResolvesTheServiceOfTheUser()
    {
        // ADR IocRewrite/0012: the user can register the service after the call
        FallbackTests.External external = new();
        ServiceCollection services = new();
        services.AddTestAot();
        services.AddSingleton<IExternal>(external);
        using ServiceProvider provider = services.BuildServiceProvider();
        using ServiceProvider without = Build();
        using IServiceScope scope = provider.CreateScope();
        using IServiceScope withoutScope = without.CreateScope();

        await Assert.That(scope.ServiceProvider.GetRequiredService<WrapperHost>().External!.Value).IsSameReferenceAs(external);
        await Assert.That(withoutScope.ServiceProvider.GetRequiredService<WrapperHost>().External!.Value).IsNull();
    }

    [Test]
    public async Task AddTestAot_CollectionOfWrappers_OneForEachRegistrationInTheirOrder()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        PluginWrapperHost host = scope.ServiceProvider.GetRequiredService<PluginWrapperHost>();
        Lazy<IPlugin>[] lazy = [.. host.Lazy];

        await Assert.That(lazy.Length).IsEqualTo(2);
        await Assert.That(lazy[0].Value).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<FirstPlugin>());
        await Assert.That(lazy[1].Value).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<SecondPlugin>());
        await Assert.That(host.Funcs.Length).IsEqualTo(2);
        IPlugin second = host.Tasks[1].Result;
        await Assert.That(second).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<SecondPlugin>());

        // A collection of Task<S> is registered as one service, also as IEnumerable, because Task<S> has no registration
        Task<IPlugin>[] tasks = [.. scope.ServiceProvider.GetRequiredService<IEnumerable<Task<IPlugin>>>()];
        await Assert.That(tasks.Length).IsEqualTo(2);
        await Assert.That(tasks[1].IsCompletedSuccessfully).IsTrue();
        IPlugin last = tasks[1].Result;
        await Assert.That(last).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<SecondPlugin>());
    }

    [Test]
    public async Task AddTestAot_CollectionOfWrappersWithAKeyEqualOnlyAtRunTime_GetsTheRegistrationOfThatKey()
    {
        // MS.DI compares the keys with Equals. The container matches by compile-time identity (SGIOC505)
        using ServiceProvider provider = Build(TagNames.Alias);
        using AliasContainer container = new();

        Lazy<IStore> store = provider.GetRequiredService<StoreWrapperAliasConsumer>().Stores.Single();

        await Assert.That(store.Value).IsSameReferenceAs(provider.GetRequiredKeyedService<IStore>("a"));
        await Assert.That(container.GetRequiredService<StoreWrapperAliasConsumer>().Stores.Count()).IsEqualTo(0);
    }

    [Test]
    public async Task AddTestAot_KeyValuePair_RegisteredWithANonGenericDescriptor()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        PairHost host = scope.ServiceProvider.GetRequiredService<PairHost>();
        IStore a = provider.GetRequiredKeyedService<IStore>("a");

        await Assert.That(host.Store.Key).IsEqualTo("a");
        await Assert.That(host.Store.Value).IsSameReferenceAs(a);
        await Assert.That(host.Lazy.Key).IsEqualTo("a");
        await Assert.That(host.Lazy.Value).IsSameReferenceAs(provider.GetRequiredKeyedService<Lazy<IStore>>("a"));
        await Assert.That(host.Lazy.Value.Value).IsSameReferenceAs(a);
        await Assert.That(host.Disk.Key).IsEqualTo(StoreKind.Disk);
        await Assert.That(host.Disk.Value).IsSameReferenceAs(scope.ServiceProvider.GetRequiredKeyedService<IStore>(StoreKind.Disk));
    }

    [Test]
    public async Task AddTestAot_CollectionOfPairsAndDictionary_RegisteredAsOneService()
    {
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();

        KeyedCollectionHost host = scope.ServiceProvider.GetRequiredService<KeyedCollectionHost>();
        string[] keys = [.. host.Strings.Select(static p => p.Key).Order(StringComparer.Ordinal)];

        await Assert.That(string.Join(",", keys)).IsEqualTo("a,primary");
        await Assert.That(host.Records[new StoreKey("backup")]).IsSameReferenceAs(provider.GetRequiredKeyedService<IStore>(StoreKeys.Backup));
        await Assert.That(host.All.Count).IsEqualTo(5);
        await Assert.That(host.All[StoreKind.Disk].Value).IsSameReferenceAs(scope.ServiceProvider.GetRequiredKeyedService<IStore>(StoreKind.Disk));
        await Assert.That(host.OnlyA.Length).IsEqualTo(1);
        await Assert.That(host.OnlyA[0].Value).IsSameReferenceAs(provider.GetRequiredKeyedService<IStore>("a"));

        // MS.DI cannot collect a value type with NativeAOT: the collection is registered as IEnumerable too
        await Assert.That(scope.ServiceProvider.GetRequiredService<IEnumerable<KeyValuePair<string, IStore>>>().Count()).IsEqualTo(2);
    }

    [Test]
    public async Task AddTestAot_FuncWithArguments_TheCallerSuppliesTheMappedParameter()
    {
        using ServiceProvider provider = Build();

        ReportHost host = provider.GetRequiredService<ReportHost>();
        Report report = host.Reports("first");
        Task<Report> task = host.ReportTasks("task");

        await Assert.That(report.Title).IsEqualTo("first");
        await Assert.That(report.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(host.Reports("second")).IsNotSameReferenceAs(report);
        await Assert.That(task.Result.Title).IsEqualTo("task");
    }

    [Test]
    public async Task AddTestAot_Factories_CallTheMethodWithTheKeyAndTheDependencies()
    {
        ServiceProvider provider = Build();
        IServiceScope scope = provider.CreateScope();

        IFactoryHandle handle = provider.GetRequiredService<IFactoryHandle>();
        IClock clock = provider.GetRequiredService<IClock>();
        FactoryNote note = scope.ServiceProvider.GetRequiredKeyedService<FactoryNote>(AotFactories.NoteKey);
        Session session = scope.ServiceProvider.GetRequiredService<Session>();
        scope.Dispose();
        provider.Dispose();

        // The holder of the factory object tests its type at run time and disposes it
        await Assert.That(handle.Clock).IsSameReferenceAs(clock);
        await Assert.That(note.Key).IsEqualTo(AotFactories.NoteKey);
        await Assert.That(note.Session).IsSameReferenceAs(session);
        await Assert.That(handle.IsDisposed).IsTrue();
    }

    [Test]
    public async Task AddTestAot_FactoryReturnsNull_Throws()
    {
        using ServiceProvider provider = Build();

        Exception? thrown = FactoryTests.Catch(() => provider.GetService<NullProduct>());

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("Factory 'SourceGen.Ioc.TestAot.Container.AotFactories.CreateNull()' returned null.");
    }

    [Test]
    public async Task AddTestAot_Instance_RegistersTheObjectAndMsDiDoesNotDisposeIt()
    {
        ServiceProvider provider = Build();
        IServiceScope scope = provider.CreateScope();

        StaticResource resource = scope.ServiceProvider.GetRequiredService<StaticResource>();
        Marker marker = provider.GetRequiredKeyedService<Marker>(AotInstances.MarkerKey);
        scope.Dispose();
        provider.Dispose();

        await Assert.That(ReferenceEquals(resource, AotInstances.Resource)).IsTrue();
        await Assert.That(ReferenceEquals(marker, AotInstances.Current)).IsTrue();
        await Assert.That(resource.IsDisposed).IsFalse();
    }

    [Test]
    public async Task AddTestAot_InstanceIsNull_MsDiThrowsWhenItIsRegistered()
    {
        AotInstances.ReturnNull = true;
        Exception? thrown;
        try
        {
            thrown = FactoryTests.Catch(static () => new ServiceCollection().AddTestAot());
        }
        finally
        {
            AotInstances.ReturnNull = false;
        }

        await Assert.That(thrown).IsTypeOf<ArgumentNullException>();
    }

    private sealed class Missing : IMissing;

    [Test]
    public async Task AddTestAot_OptionalWrapperOfAValueTypeWithoutCandidate_ValueOfTheUserOrTheDefaultValue()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        services.AddSingleton(typeof(Stamp), new Stamp(7));
        services.AddKeyedSingleton(typeof(Stamp), "stamp", new Stamp(9));
        using ServiceProvider provider = services.BuildServiceProvider();
        using ServiceProvider without = Build();
        using IServiceScope scope = provider.CreateScope();
        using IServiceScope withoutScope = without.CreateScope();

        ValueWrapperHost host = scope.ServiceProvider.GetRequiredService<ValueWrapperHost>();
        ValueWrapperHost withoutHost = withoutScope.ServiceProvider.GetRequiredService<ValueWrapperHost>();
        Stamp task = await host.StampTask!;
        Stamp withoutTask = await withoutHost.StampTask!;

        await Assert.That(host.Stamp!.Value.Value).IsEqualTo(7);
        await Assert.That(host.Stamps!().Value).IsEqualTo(7);
        await Assert.That(task.Value).IsEqualTo(7);
        await Assert.That(withoutHost.Stamp!.Value.Value).IsEqualTo(0);
        await Assert.That(withoutHost.Stamps!().Value).IsEqualTo(0);
        await Assert.That(withoutTask.Value).IsEqualTo(0);
        await Assert.That(host.Keyed!.Value.Value).IsEqualTo(9);
        await Assert.That(withoutHost.Keyed!.Value.Value).IsEqualTo(0);
        await Assert.That(withoutHost.Nullable!.Value.HasValue).IsFalse();
    }

    [Test]
    public async Task AddTestAot_TransientCreatedByALazyOrAFunc_IsDisposedWithTheScope()
    {
        // MS.DI tracks only what a factory delegate returns, so the wrapper resolves the Transient through a registration
        // with a private key (ServiceCollection.Output.spec, "Number of disposals")
        using ServiceProvider provider = Build();
        IServiceScope scope = provider.CreateScope();
        TransientHandleHost host = scope.ServiceProvider.GetRequiredService<TransientHandleHost>();
        ITransientHandle fromLazy = host.Lazy.Value;
        ITransientHandle first = host.Create();
        ITransientHandle second = host.Create();
        ITransientHandle direct = scope.ServiceProvider.GetRequiredService<ITransientHandle>();
        ITransientHandle fromPair = host.Pair.Value;
        ITransientHandle fromDictionary = host.All[AotFactories.HandleKey];

        scope.Dispose();

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(direct.IsDisposed).IsTrue();
        await Assert.That(fromLazy.IsDisposed).IsTrue();
        await Assert.That(first.IsDisposed).IsTrue();
        await Assert.That(second.IsDisposed).IsTrue();
        await Assert.That(ReferenceEquals(fromPair, fromDictionary)).IsFalse();
        await Assert.That(fromPair.IsDisposed).IsTrue();
        await Assert.That(fromDictionary.IsDisposed).IsTrue();
        await Assert.That(() => host.Create()).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task AddTestAot_OpenRegistrationWithOpenAndClosedDecorators_EachClosedTypeHasItsOwnChain()
    {
        using ServiceProvider provider = Build();

        IStage<int> numbers = provider.GetRequiredService<IStage<int>>();
        IStage<string> texts = provider.GetRequiredService<IStage<string>>();

        await Assert.That(numbers).IsTypeOf<ValueStage<int>>();
        await Assert.That(numbers.Inner).IsTypeOf<TracingStage<int>>();
        await Assert.That(numbers.Inner!.Inner).IsTypeOf<IntStage>();
        await Assert.That(ReferenceEquals(numbers.Inner.Inner!.Inner, provider.GetRequiredService<Stage<int>>())).IsTrue();
        await Assert.That(texts).IsTypeOf<TracingStage<string>>();
        await Assert.That(ReferenceEquals(texts.Inner, provider.GetRequiredService<Stage<string>>())).IsTrue();
    }

    [Test]
    public async Task AddTestAot_OpenGenericTypeWithIocInjectMember_InjectsTheMembersOfEachClosedType()
    {
        using ServiceProvider provider = Build();

        NotOwnedBox<int> box = provider.GetRequiredService<NotOwnedBox<int>>();

        await Assert.That(box.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(ReferenceEquals(box.Bin, provider.GetRequiredService<IBin<int>>())).IsTrue();
    }

    [Test]
    public async Task AddTestAot_GenericFactory_CallsTheMethodForEachClosedType()
    {
        using ServiceProvider provider = Build();

        IParcel<int> numbers = provider.GetRequiredService<IParcel<int>>();
        IParcel<string> texts = provider.GetRequiredService<IParcel<string>>();

        await Assert.That(numbers).IsTypeOf<Parcel<int>>();
        await Assert.That(texts).IsTypeOf<Parcel<string>>();
        await Assert.That(numbers.Clock).IsSameReferenceAs(provider.GetRequiredService<IClock>());
        await Assert.That(ReferenceEquals(provider.GetRequiredService<IParcel<int>>(), numbers)).IsTrue();
    }
}
