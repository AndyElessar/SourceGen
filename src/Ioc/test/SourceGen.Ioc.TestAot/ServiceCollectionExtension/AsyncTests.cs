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
}
