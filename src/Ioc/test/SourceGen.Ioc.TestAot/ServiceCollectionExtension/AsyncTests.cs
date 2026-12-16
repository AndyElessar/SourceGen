using SourceGen.Ioc.TestAot.Container;

namespace SourceGen.Ioc.TestAot.ServiceCollectionExtension;

/// <summary>Asynchronous services in the service collection extension (ServiceCollection.Output.spec, "Asynchronous closed definitions").</summary>
public class AsyncTests
{
    private static ServiceProvider Build()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.Async);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task AddTestAot_DependencySites_GetTheTasksOfTheOwners()
    {
        await using ServiceProvider provider = Build();
        await using AsyncServiceScope first = provider.CreateAsyncScope();
        await using AsyncServiceScope second = provider.CreateAsyncScope();

        AsyncConsumer consumer = first.ServiceProvider.GetRequiredService<AsyncConsumer>();
        AsyncConsumer other = second.ServiceProvider.GetRequiredService<AsyncConsumer>();
        IAsyncService service = await consumer.Service;
        AsyncJob job = await consumer.Jobs();

        await Assert.That(service.Ready).IsTrue();
        await Assert.That(((AsyncService)service).Steps).IsEqualTo("sync;async;");
        await Assert.That(ReferenceEquals(consumer.Service, other.Service)).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Lazy.Value, service)).IsTrue();
        await Assert.That((await consumer.Session).Ready).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Session, await other.Session)).IsFalse();
        await Assert.That(job.Ready).IsTrue();
        await Assert.That(ReferenceEquals(job, await consumer.Jobs())).IsFalse();
        await Assert.That(ReferenceEquals(await consumer.Clock, provider.GetRequiredService<IClock>())).IsTrue();
    }

    [Test]
    public async Task AddTestAot_SingletonAndScopedServiceTypes_EachRequestInTheScopeGetsTheSameTask()
    {
        await using ServiceProvider provider = Build();
        await using AsyncServiceScope first = provider.CreateAsyncScope();
        await using AsyncServiceScope second = provider.CreateAsyncScope();

        AsyncSameTaskConsumer consumer = first.ServiceProvider.GetRequiredService<AsyncSameTaskConsumer>();
        AsyncSameTaskConsumer other = second.ServiceProvider.GetRequiredService<AsyncSameTaskConsumer>();

        await Assert.That(ReferenceEquals(consumer.ServiceLazy.Value, consumer.Service)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.ServiceFunc(), consumer.Service)).IsTrue();
        await Assert.That(ReferenceEquals(other.Service, consumer.Service)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.AuditLazy.Value, consumer.Audit)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.AuditFunc(), consumer.Audit)).IsTrue();
        await Assert.That(ReferenceEquals(other.Audit, consumer.Audit)).IsFalse();
        await Assert.That(ReferenceEquals(consumer.ChainedLazy.Value, consumer.Chained)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.ChainedFunc(), consumer.Chained)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.SlowPair.Value, consumer.Slow)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Mixed["slow"], consumer.Slow)).IsTrue();
        await Assert.That((await consumer.Chained) is AsyncScopedLayer).IsTrue();
    }

    [Test]
    public async Task AddTestAot_TheServiceItself_HasNoRegistration()
    {
        await using ServiceProvider provider = Build();
        Type service = typeof(IAsyncService);

        await Assert.That(provider.GetService(service) is null).IsTrue();
        await Assert.That(provider.GetService(typeof(Task<IAsyncService>)) is null).IsTrue();
    }

    [Test]
    public async Task AddTestAot_DisposeAsync_TheOwnersDisposeTheResults()
    {
        ServiceProvider provider = Build();
        AsyncServiceScope scope = provider.CreateAsyncScope();
        AsyncConsumer consumer = scope.ServiceProvider.GetRequiredService<AsyncConsumer>();
        AsyncService service = (AsyncService)await consumer.Service;
        AsyncSession session = await consumer.Session;

        await scope.DisposeAsync();
        await Assert.That(session.Disposed).IsTrue();
        await Assert.That(service.Disposed).IsFalse();

        await provider.DisposeAsync();
        await Assert.That(service.Disposed).IsTrue();
    }

    [Test]
    [NotInParallel(nameof(AsyncFailing))]
    public async Task AddTestAot_FailedInitialization_DisposesTheInstanceAndTheSingletonTaskStaysFailed()
    {
        int created = AsyncFailing.Created;
        int disposed = AsyncFailing.DisposedCount;
        await using ServiceProvider provider = Build();

        Task<AsyncFailing> task = provider.GetRequiredService<AsyncFailingConsumer>().Failing;
        await Assert.That(async () => await task).ThrowsExactly<FormatException>();
        Task<AsyncFailing> again = provider.GetRequiredService<AsyncFailingConsumer>().Failing;

        await Assert.That(ReferenceEquals(task, again)).IsTrue();
        await Assert.That(AsyncFailing.Created - created).IsEqualTo(1);
        await Assert.That(AsyncFailing.DisposedCount - disposed).IsEqualTo(1);
    }

    [Test]
    public async Task AddTestAot_AsyncFactory_EachLifetimeAwaitsTheMethodAndTheOwnerDisposesTheResult()
    {
        ServiceProvider provider = Build();
        AsyncServiceScope first = provider.CreateAsyncScope();
        await using AsyncServiceScope second = provider.CreateAsyncScope();

        AsyncFactoryConsumer consumer = first.ServiceProvider.GetRequiredService<AsyncFactoryConsumer>();
        AsyncFactoryConsumer other = second.ServiceProvider.GetRequiredService<AsyncFactoryConsumer>();
        IAsyncReport report = await consumer.Report;
        AsyncDraft draft = await consumer.Draft;

        await Assert.That(ReferenceEquals(report, await other.Report)).IsTrue();
        await Assert.That(ReferenceEquals(report.Clock, provider.GetRequiredService<IClock>())).IsTrue();
        await Assert.That(draft.Key).IsEqualTo("draft");
        await Assert.That(ReferenceEquals(draft, await other.Draft)).IsFalse();
        await Assert.That(ReferenceEquals(await consumer.Notes(), await consumer.Notes())).IsFalse();
        await Assert.That((await consumer.Box) is AsyncBox<int>).IsTrue();
        await Assert.That(async () => await consumer.Missing()).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await consumer.Absent()).ThrowsExactly<InvalidOperationException>();

        IAsyncLedger ledger = await consumer.Ledger;
        IAsyncTicket ticket = await consumer.Tickets();
        await Assert.That(ReferenceEquals(ledger, await consumer.Audit)).IsTrue();

        // The owner of each task disposes its result: also the result of a Transient, which MS.DI tracks through the owner
        await first.DisposeAsync();
        await Assert.That(ledger.Disposed).IsTrue();
        await Assert.That(ticket.Disposed).IsTrue();
        await Assert.That(report.Disposed).IsFalse();

        await provider.DisposeAsync();
        await Assert.That(report.Disposed).IsTrue();
    }

    [Test]
    public async Task AddTestAot_SynchronousAndAsynchronousCandidates_TheCollectionOfTasksHasEach()
    {
        // The synchronous candidate has a stand-in too, so the collection of the stand-ins is complete
        await using ServiceProvider provider = Build();

        IAsyncMixed[] all = await Task.WhenAll(provider.GetRequiredService<AsyncMixedConsumer>().All);

        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0] is AsyncMixedFast).IsTrue();
        await Assert.That(all[1] is AsyncMixedSlow { Ready: true }).IsTrue();
        await Assert.That(ReferenceEquals(all[0], provider.GetServices<IAsyncMixed>().Single())).IsTrue();
    }

    [Test]
    public async Task AddTestAot_AsynchronousCandidateThatTheTagsExclude_TheStandInOfTheSynchronousCandidateIsUsed()
    {
        // The site reads IocTask<S>, because the assembly has an asynchronous candidate. This call does not select it
        ServiceCollection services = new();
        services.AddTestAot(TagNames.AsyncFast);
        ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        AsyncTaggedConsumer consumer = provider.GetRequiredService<AsyncTaggedConsumer>();
        IAsyncTagged last = await consumer.Last;
        IAsyncTagged[] all = await Task.WhenAll(consumer.All);
        IAsyncTagged[] keyed = await Task.WhenAll(consumer.Keyed);

        await Assert.That(last is AsyncTaggedFast).IsTrue();
        await Assert.That(all.Length).IsEqualTo(1);
        await Assert.That(all[0] is AsyncTaggedFast).IsTrue();
        await Assert.That(ReferenceEquals(all[0], last)).IsFalse();
        await Assert.That(keyed.Length).IsEqualTo(1);
        await Assert.That(keyed[0] is AsyncTaggedKeyedFast).IsTrue();

        // MS.DI disposes each Transient instance that a stand-in holds
        await provider.DisposeAsync();
        await Assert.That(last.Disposed).IsTrue();
        await Assert.That(all[0].Disposed).IsTrue();
    }

    [Test]
    public async Task AddTestAot_SynchronousAndAsynchronousCandidatesWithKeys_EachSiteSeesAllCandidates()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.AsyncFast, TagNames.AsyncSlow);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        AsyncTaggedConsumer consumer = provider.GetRequiredService<AsyncTaggedConsumer>();
        IAsyncTagged[] all = await Task.WhenAll(consumer.All);
        IAsyncTagged[] keyed = await Task.WhenAll(consumer.Keyed);

        // The last registration wins for the single site, as for a synchronous service
        await Assert.That((await consumer.Last) is AsyncTaggedSlow).IsTrue();
        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0] is AsyncTaggedFast).IsTrue();
        await Assert.That(all[1] is AsyncTaggedSlow).IsTrue();
        await Assert.That(keyed.Length).IsEqualTo(2);
        await Assert.That(keyed[0] is AsyncTaggedKeyedFast).IsTrue();
        await Assert.That(keyed[1] is AsyncTaggedKeyedSlow).IsTrue();
    }

    [Test]
    public async Task AddTestAot_KeyThatIsEqualOnlyAtRunTime_EachSiteGetsTheAsynchronousService()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.AsyncAlias);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        AsyncAliasConsumer consumer = provider.GetRequiredService<AsyncAliasConsumer>();
        IAsyncAlias job = await consumer.Task;
        IAsyncAlias[] tasks = await Task.WhenAll(consumer.Tasks);

        await Assert.That(job is AsyncAliasJob).IsTrue();
        await Assert.That(tasks.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(tasks[0], job)).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Pairs.Single().Value, job)).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Dictionary["job"], job)).IsTrue();
        await Assert.That(consumer.None.Any()).IsFalse();
    }

    [Test]
    public async Task AddTestAot_ServiceOfTheUserWithAKeyThatIsNotEqualAtRunTime_EachSiteGetsIt()
    {
        // The generator does not know that the symbol key of the asynchronous candidate is not equal to "external". The
        // service of the user has no stand-in, so the site must not read one
        ExternalAlias external = new();
        ServiceCollection services = new();
        services.AddKeyedSingleton<IAsyncAlias>("external", external);
        services.AddTestAot(TagNames.AsyncAlias);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        ExternalAliasConsumer consumer = provider.GetRequiredService<ExternalAliasConsumer>();

        await Assert.That(ReferenceEquals(await consumer.Task, external)).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Lazy.Value, external)).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Tasks.Single(), external)).IsTrue();
        await Assert.That(consumer.Optional is not null).IsTrue();
        await Assert.That(ReferenceEquals(await consumer.Optional!, external)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_CollectionOfTasksWithoutADemand_DoesNotReplaceAnEarlierRegistration()
    {
        // Another assembly can have a demand for the collection, and its registration can have more content
        Task<AsyncMixedSlow>[] earlier = [];
        ServiceCollection services = new();
        services.AddSingleton<IEnumerable<Task<AsyncMixedSlow>>>(earlier);
        services.AddTestAot(TagNames.Async);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Type slow = typeof(IEnumerable<Task<AsyncMixedSlow>>);

        await Assert.That(ReferenceEquals(provider.GetRequiredService(slow), earlier)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_OnlyAKeyedCandidateIsAsynchronous_TheCollectionWithoutAKeyHasTheSynchronousCandidate()
    {
        ServiceCollection services = new();
        services.AddTestAot(TagNames.AsyncAlias);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Type aliases = typeof(IEnumerable<Task<IAsyncAlias>>);

        IAsyncAlias[] all = await Task.WhenAll((IEnumerable<Task<IAsyncAlias>>)provider.GetRequiredService(aliases));

        await Assert.That(all.Single() is PlainAlias).IsTrue();
    }

    [Test]
    public async Task AddTestAot_CollectionOfTasksWithoutADemand_HasTheContentAsInTheContainer()
    {
        // No code asks for the collection of AsyncMixedSlow, or for the keyed collections of IAsyncMixed
        await using ServiceProvider provider = Build();
        Type slow = typeof(IEnumerable<Task<AsyncMixedSlow>>);
        Type mixed = typeof(IEnumerable<Task<IAsyncMixed>>);

        AsyncMixedSlow[] single = await Task.WhenAll((IEnumerable<Task<AsyncMixedSlow>>)provider.GetRequiredService(slow));
        IAsyncMixed[] keyed = await Task.WhenAll((IEnumerable<Task<IAsyncMixed>>)provider.GetRequiredKeyedService(mixed, KeyedService.AnyKey));
        IAsyncMixed[] one = await Task.WhenAll((IEnumerable<Task<IAsyncMixed>>)provider.GetRequiredKeyedService(mixed, "slow"));

        await Assert.That(single.Length).IsEqualTo(1);
        await Assert.That(keyed.Length).IsEqualTo(2);
        await Assert.That(one.Single() is AsyncMixedKeyedSlow).IsTrue();
    }

    [Test]
    public async Task AddTestAot_CollectionOfTasksRequestedByTypeWithAKey_HasTheCandidatesOfThatKey()
    {
        // MS.DI has no registration of Task<S> to collect. The registration for AnyKey also answers each other key
        ServiceCollection services = new();
        services.AddTestAot(TagNames.AsyncFast, TagNames.AsyncSlow);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        IAsyncTagged[] all = await Tasks(KeyedService.AnyKey);
        IAsyncTagged[] slow = await Tasks("slow");
        IAsyncTagged[] unknown = await Tasks("unknown");

        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0] is AsyncTaggedKeyedFast).IsTrue();
        await Assert.That(all[1] is AsyncTaggedKeyedSlow).IsTrue();
        await Assert.That(slow.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(slow[0], all[1])).IsTrue();
        await Assert.That(unknown.Length).IsEqualTo(0);

        Task<IAsyncTagged[]> Tasks(object key)
        {
            Type tasks = typeof(IEnumerable<Task<IAsyncTagged>>);
            return Task.WhenAll((IEnumerable<Task<IAsyncTagged>>)provider.GetRequiredKeyedService(tasks, key));
        }
    }
}
