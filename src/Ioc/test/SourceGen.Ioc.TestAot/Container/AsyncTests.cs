namespace SourceGen.Ioc.TestAot.Container;

/// <summary>
/// Asynchronous services in the container (Container.Output.spec, "Asynchronous closed definitions", "Lookup rules",
/// and "Asynchronous closed definitions" under "Disposal").
/// </summary>
public class AsyncTests
{
    private const string Counted = nameof(AsyncFailing);

    [Test]
    public async Task Singleton_TaskOfEachServiceType_GivesOneInitializedInstance()
    {
        await using AsyncContainer root = new();

        Task<IAsyncService> task = root.GetRequiredService<Task<IAsyncService>>();
        IAsyncService service = await task;
        AsyncService self = await root.GetRequiredService<Task<AsyncService>>();

        await Assert.That(service.Ready).IsTrue();
        await Assert.That(self.Steps).IsEqualTo("sync;async;");
        await Assert.That(ReferenceEquals(service, self)).IsTrue();
        await Assert.That(ReferenceEquals(task, root.GetRequiredService<Task<IAsyncService>>())).IsTrue();
        await Assert.That(ReferenceEquals(task, root.Service)).IsTrue();
        await Assert.That(ReferenceEquals(self.Clock, root.GetRequiredService<IClock>())).IsTrue();
    }

    [Test]
    public async Task Singleton_TheServiceItself_IsNotRegistered()
    {
        await using AsyncContainer root = new();
        Type service = typeof(IAsyncService);

        await Assert.That(root.GetService(service) is null).IsTrue();
        await Assert.That(root.IsService(service)).IsFalse();
        await Assert.That(root.IsService(typeof(Task<IAsyncService>))).IsTrue();
        await Assert.That(() => root.GetRequiredService(service)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => root.GetServices<IAsyncService>()).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task FallbackProvider_TheServiceItself_DoesNotGoToTheFallback()
    {
        ServiceCollection services = new();
        services.AddSingleton<IAsyncService, Stub>();
        await using ServiceProvider fallback = services.BuildServiceProvider();
        await using AsyncFallbackContainer root = new(fallback);
        Type service = typeof(IAsyncService);

        await Assert.That(root.GetService(service) is null).IsTrue();
        await Assert.That(root.IsService(service)).IsFalse();
        await Assert.That((await root.GetRequiredService<Task<IAsyncService>>()) is AsyncService).IsTrue();
    }

    [Test]
    public async Task Scoped_EachScopeHasItsOwnTask_AndTheRootThrows()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer first = root.CreateScope();
        await using AsyncContainer second = root.CreateScope();

        Task<AsyncSession> task = first.GetRequiredService<Task<AsyncSession>>();
        AsyncSession session = await task;
        AsyncSession other = await second.GetRequiredService<Task<AsyncSession>>();

        await Assert.That(session.Ready).IsTrue();
        await Assert.That(ReferenceEquals(task, first.GetRequiredService<Task<AsyncSession>>())).IsTrue();
        await Assert.That(ReferenceEquals(session, other)).IsFalse();
        await Assert.That(() => { _ = root.GetRequiredService<Task<AsyncSession>>(); }).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task Transient_EachRequestCreatesAnInstance()
    {
        await using AsyncContainer root = new();

        AsyncJob first = await root.GetRequiredService<Task<AsyncJob>>();
        AsyncJob second = await root.GetRequiredService<Task<AsyncJob>>();

        await Assert.That(first.Ready && second.Ready).IsTrue();
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
    }

    [Test]
    public async Task DependencySites_GetTheTasksOfTheContainer()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer scope = root.CreateScope();

        AsyncConsumer consumer = scope.GetRequiredService<AsyncConsumer>();
        AsyncJob first = await consumer.Jobs();
        AsyncJob second = await consumer.Jobs();

        await Assert.That(ReferenceEquals(consumer.Service, root.GetRequiredService<Task<IAsyncService>>())).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Lazy.Value, consumer.Service)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Session, scope.GetRequiredService<Task<AsyncSession>>())).IsTrue();
        await Assert.That((await consumer.Session).Ready).IsTrue();
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(await consumer.Clock, root.GetRequiredService<IClock>())).IsTrue();
    }

    [Test]
    public async Task SingletonAndScopedServiceTypes_EachRequestInTheScopeGetsTheSameTask()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer first = root.CreateScope();
        await using AsyncContainer second = root.CreateScope();

        AsyncSameTaskConsumer consumer = first.GetRequiredService<AsyncSameTaskConsumer>();
        AsyncSameTaskConsumer other = second.GetRequiredService<AsyncSameTaskConsumer>();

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
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConcurrentFirstResolution_CreatesOneTask(bool compareExchange)
    {
        // An asynchronous closed definition uses the lock of its lifetime for each strategy but None
        for(int run = 0; run < 50; run++)
        {
            await using AsyncContainer locked = new();
            await using AsyncCompareExchangeContainer free = new();
            IServiceProvider root = compareExchange ? free : locked;
            using Barrier barrier = new(4);
            // Task.Run would unwrap a Task<Task<T>>, so each thread returns the task as an object
            object[] requested = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return (object)root.GetRequiredService<Task<AsyncService>>();
            })));
            Task<AsyncService>[] tasks = [.. requested.Cast<Task<AsyncService>>()];
            AsyncService[] instances = await Task.WhenAll(tasks);

            await Assert.That(tasks.All(task => ReferenceEquals(task, tasks[0]))).IsTrue();
            await Assert.That(instances.All(instance => ReferenceEquals(instance, instances[0]))).IsTrue();
        }
    }

    [Test]
    [NotInParallel(Counted)]
    public async Task FailedInitialization_StaysFailed_AndTheInstanceIsDisposed()
    {
        int created = AsyncFailing.Created;
        int disposed = AsyncFailing.DisposedCount;
        await using AsyncContainer root = new();

        Task<AsyncFailing> task = root.GetRequiredService<Task<AsyncFailing>>();
        await Assert.That(async () => await task).ThrowsExactly<FormatException>();
        Task<AsyncFailing> again = root.GetRequiredService<Task<AsyncFailing>>();

        await Assert.That(ReferenceEquals(task, again)).IsTrue();
        await Assert.That(AsyncFailing.Created - created).IsEqualTo(1);
        await Assert.That(AsyncFailing.DisposedCount - disposed).IsEqualTo(1);
    }

    [Test]
    public async Task DisposeAsync_DisposesTheResultsOfTheCompletedTasks()
    {
        AsyncContainer root = new();
        AsyncContainer scope = root.CreateScope();
        AsyncService service = await root.GetRequiredService<Task<AsyncService>>();
        AsyncSession session = await scope.GetRequiredService<Task<AsyncSession>>();

        await scope.DisposeAsync();
        await root.DisposeAsync();

        await Assert.That(session.Disposed).IsTrue();
        await Assert.That(service.Disposed).IsTrue();
    }

    [Test]
    public async Task Dispose_CompletedTask_DisposesTheResultSynchronously()
    {
        AsyncContainer root = new();
        AsyncContainer scope = root.CreateScope();
        AsyncService service = await root.GetRequiredService<Task<AsyncService>>();
        await scope.GetRequiredService<Task<AsyncSession>>();

        // The result of the Scoped task implements only IAsyncDisposable, as an instance of a synchronous service
        await Assert.That(scope.Dispose).ThrowsExactly<InvalidOperationException>();
        root.Dispose();

        await Assert.That(service.Disposed).IsTrue();
    }

    [Test]
    [NotInParallel(nameof(AsyncGated))]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposal_TaskThatIsNotComplete_DisposesTheResultAfterItCompletes(bool asynchronous)
    {
        AsyncGated.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncGated.Disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncContainer root = new();
        Task<AsyncGated> task = root.GetRequiredService<Task<AsyncGated>>();

        if(asynchronous)
        {
            // DisposeAsync waits for the task
            ValueTask disposal = root.DisposeAsync();
            await Assert.That(disposal.IsCompleted).IsFalse();
            AsyncGated.Gate.SetResult();
            await disposal;
            await Assert.That(AsyncGated.Disposal.Task.IsCompleted).IsTrue();
        }
        else
        {
            // Dispose does not wait: a continuation disposes the result
            root.Dispose();
            await Assert.That(AsyncGated.Disposal.Task.IsCompleted).IsFalse();
            AsyncGated.Gate.SetResult();
            await AsyncGated.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        await Assert.That((await task) is not null).IsTrue();
    }

    [Test]
    [NotInParallel([nameof(AsyncGated), nameof(IocContainerGlobalOptions)])]
    public async Task Dispose_IncompleteTaskReportsItsLaterDisposalFailure_LeavesCreationSuccessful()
    {
        AsyncGated.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncGated.Disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Exception> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        using AsyncContainer root = new();
        Task<AsyncGated> task = root.GetRequiredService<Task<AsyncGated>>();
        try
        {
            AsyncGated.DisposalFailure = new InvalidOperationException();
            IocContainerGlobalOptions.OnDisposeException = e => reported.TrySetResult(e);
            root.Dispose();
            await Assert.That(reported.Task.IsCompleted).IsFalse();
            AsyncGated.Gate.SetResult();
            await Assert.That((await task) is not null).IsTrue();
            Exception failure = await reported.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Assert.That(failure).IsSameReferenceAs(AsyncGated.DisposalFailure);
        }
        finally
        {
            AsyncGated.DisposalFailure = null;
            AsyncGated.Gate.TrySetResult();
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task AfterDisposal_TheResolutionThrows()
    {
        AsyncContainer root = new();
        await root.DisposeAsync();

        await Assert.That(() => { _ = root.GetRequiredService<Task<IAsyncService>>(); }).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    [NotInParallel(nameof(AsyncGated))]
    public async Task AfterDisposal_WrapperCreatesTheTask_ThrowsAndDisposesTheResult()
    {
        // A Func that the caller got before the disposal calls the internal resolver. The creating side gets the right
        // to dispose the task: it does not wait, and a continuation disposes the result
        AsyncGated.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncGated.Disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncContainer root = new();
        Func<Task<AsyncGated>> create = root.GetRequiredService<Func<Task<AsyncGated>>>();
        await root.DisposeAsync();

        await Assert.That(() => { _ = create(); }).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(AsyncGated.Disposal.Task.IsCompleted).IsFalse();
        AsyncGated.Gate.SetResult();
        await AsyncGated.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AfterDisposal_TaskOfAServiceTypeWhoseInstanceIsDisposed_TheWrapperThrows(bool asynchronous)
    {
        // The disposal disposes the instance, so it also removes the Task<IAsyncService> that it cached. The internal
        // resolver must create the instance again (Container.Output.spec, "After disposal, and concurrency")
        AsyncContainer root = new();
        Func<Task<IAsyncService>> create = root.GetRequiredService<Func<Task<IAsyncService>>>();
        IAsyncService service = await root.GetRequiredService<Task<IAsyncService>>();

        if(asynchronous)
        {
            await root.DisposeAsync();
        }
        else
        {
            root.Dispose();
        }

        await Assert.That(((AsyncService)service).Disposed).IsTrue();
        await Assert.That(() => { _ = create(); }).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(() => { _ = create(); }).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AfterDisposal_TaskOfAServiceTypeWhoseInstanceNeedsNoDisposal_GivesTheInstance(bool cached)
    {
        // The disposal keeps an instance that needs no disposal, and the Task<IAsyncCatalog> that it cached. A
        // Task<IAsyncCatalog> that is created after the disposal gives the same instance
        AsyncContainer root = new();
        Func<Task<IAsyncCatalog>> create = root.GetRequiredService<Func<Task<IAsyncCatalog>>>();
        AsyncCatalog instance = await root.GetRequiredService<Task<AsyncCatalog>>();
        Task<IAsyncCatalog>? before = cached ? root.GetRequiredService<Task<IAsyncCatalog>>() : null;
        await root.DisposeAsync();

        Task<IAsyncCatalog> after = create();

        await Assert.That(ReferenceEquals(await after, instance)).IsTrue();
        await Assert.That(ReferenceEquals(create(), after)).IsTrue();
        await Assert.That(before is null || ReferenceEquals(after, before)).IsTrue();
    }

    [Test]
    public async Task EagerResolutionFails_TheTaskThatADependencyCreated_IsDisposed()
    {
        AsyncEagerStore.Disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await Assert.That(() => { _ = new AsyncEagerContainer(); }).ThrowsExactly<FormatException>();
        await AsyncEagerStore.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task AsyncFactory_EachLifetime_AwaitsTheMethodAndCachesTheTask()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer first = root.CreateScope();
        await using AsyncContainer second = root.CreateScope();

        AsyncFactoryConsumer consumer = first.GetRequiredService<AsyncFactoryConsumer>();
        AsyncFactoryConsumer other = second.GetRequiredService<AsyncFactoryConsumer>();
        IAsyncReport report = await consumer.Report;
        AsyncDraft draft = await consumer.Draft;

        await Assert.That(ReferenceEquals(consumer.Report, other.Report)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Report, root.GetRequiredService<Task<IAsyncReport>>())).IsTrue();
        await Assert.That(ReferenceEquals(report.Clock, root.GetRequiredService<IClock>())).IsTrue();
        await Assert.That(draft.Key).IsEqualTo("draft");
        await Assert.That(ReferenceEquals(consumer.Draft, first.GetRequiredKeyedService<Task<AsyncDraft>>("draft"))).IsTrue();
        await Assert.That(ReferenceEquals(draft, await other.Draft)).IsFalse();
        await Assert.That(ReferenceEquals(await consumer.Notes(), await consumer.Notes())).IsFalse();
        await Assert.That((await consumer.Box) is AsyncBox<int>).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Box, other.Box)).IsTrue();
    }

    [Test]
    public async Task AsyncFactory_TheServiceItself_IsNotRegistered()
    {
        await using AsyncContainer root = new();
        Type service = typeof(IAsyncReport);

        await Assert.That(root.GetService(service) is null).IsTrue();
        await Assert.That(root.IsService(service)).IsFalse();
        await Assert.That(root.IsService(typeof(Task<IAsyncReport>))).IsTrue();
    }

    [Test]
    public async Task AsyncFactory_NullTaskOrNullResult_TheTaskFails()
    {
        await using AsyncContainer root = new();
        await using AsyncContainer scope = root.CreateScope();
        AsyncFactoryConsumer consumer = scope.GetRequiredService<AsyncFactoryConsumer>();

        Task<AsyncMissing> missing = consumer.Missing();
        Task<AsyncAbsent> absent = consumer.Absent();

        await Assert.That(async () => await missing).ThrowsExactly<InvalidOperationException>();
        await Assert.That(async () => await absent).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AsyncFactory_Disposal_TestsTheTypeOfTheResultAtRunTime(bool asynchronous)
    {
        AsyncContainer root = new();
        IAsyncReport report = await root.GetRequiredService<Task<IAsyncReport>>();

        if(asynchronous)
        {
            await root.DisposeAsync();
        }
        else
        {
            root.Dispose();
        }

        await Assert.That(report.Disposed).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AsyncFactory_ServiceTypeThatIsNotABaseOfTheResult_SharesTheInstanceAndTheScopeDisposesIt(bool asynchronous)
    {
        await using AsyncContainer root = new();
        AsyncContainer scope = root.CreateScope();
        AsyncFactoryConsumer consumer = scope.GetRequiredService<AsyncFactoryConsumer>();

        IAsyncLedger ledger = await consumer.Ledger;
        IAsyncAudit audit = await consumer.Audit;
        IAsyncTicket ticket = await consumer.Tickets();

        await Assert.That(ReferenceEquals(ledger, audit)).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Audit, scope.GetRequiredService<Task<IAsyncAudit>>())).IsTrue();

        if(asynchronous)
        {
            await scope.DisposeAsync();
            await Assert.That(ledger.Disposed).IsTrue();
        }
        else
        {
            // The result implements only IAsyncDisposable, and the test of its type at run time finds that
            await Assert.That(scope.Dispose).ThrowsExactly<InvalidOperationException>();
        }

        // The container does not track the result of a Transient
        await Assert.That(ticket.Disposed).IsFalse();
    }

    [Test]
    public async Task CollectionOfTasks_WithoutADemand_IsInTheLookup()
    {
        // The types go through variables, so the calls are not demands: the lookup table has the collections anyway
        await using AsyncContainer root = new();
        await using AsyncContainer scope = root.CreateScope();
        Type tasks = typeof(IEnumerable<Task<IAsyncService>>);
        Type drafts = typeof(IEnumerable<Task<AsyncDraft>>);

        Task<IAsyncService>[] all = [.. (IEnumerable<Task<IAsyncService>>)root.GetRequiredService(tasks)];
        Task<AsyncDraft>[] keyed = [.. (IEnumerable<Task<AsyncDraft>>)scope.GetRequiredKeyedService(drafts, "draft")];
        Task<AsyncDraft>[] anyKey = [.. (IEnumerable<Task<AsyncDraft>>)scope.GetRequiredKeyedService(drafts, KeyedService.AnyKey)];

        await Assert.That(all.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(all[0], root.GetRequiredService<Task<IAsyncService>>())).IsTrue();
        await Assert.That(root.IsService(tasks)).IsTrue();
        await Assert.That(keyed.Length).IsEqualTo(1);
        await Assert.That(anyKey.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(await keyed[0], await anyKey[0])).IsTrue();
    }

    [Test]
    public async Task CollectionOfTasks_SynchronousAndAsynchronousCandidates_HasATaskOfEach()
    {
        await using AsyncContainer root = new();

        IAsyncMixed[] all = await Task.WhenAll(root.GetRequiredService<AsyncMixedConsumer>().All);

        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0] is AsyncMixedFast).IsTrue();
        await Assert.That(all[1] is AsyncMixedSlow { Ready: true }).IsTrue();
        await Assert.That(() => root.GetServices<IAsyncMixed>()).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task CollectionOfTasks_KeyWithOnlyASynchronousCandidate_HasItsCompletedTask()
    {
        // The collection of tasks belongs to the service type: each key has it, without a demand
        await using AsyncContainer root = new();
        Type tasks = typeof(IEnumerable<Task<IAsyncMixed>>);

        Task<IAsyncMixed>[] fast = [.. (IEnumerable<Task<IAsyncMixed>>)root.GetRequiredKeyedService(tasks, "fast")];
        Task<IAsyncMixed>[] slow = [.. (IEnumerable<Task<IAsyncMixed>>)root.GetRequiredKeyedService(tasks, "slow")];
        Task<IAsyncMixed>[] anyKey = [.. (IEnumerable<Task<IAsyncMixed>>)root.GetRequiredKeyedService(tasks, KeyedService.AnyKey)];

        await Assert.That(fast.Length).IsEqualTo(1);
        await Assert.That((await fast[0]) is AsyncMixedKeyedFast).IsTrue();
        await Assert.That(slow.Length).IsEqualTo(1);
        await Assert.That((await slow[0]) is AsyncMixedKeyedSlow).IsTrue();
        await Assert.That(anyKey.Length).IsEqualTo(2);
        await Assert.That(ReferenceEquals(await anyKey[0], await fast[0])).IsTrue();
        await Assert.That(ReferenceEquals(await anyKey[1], await slow[0])).IsTrue();
    }

    private sealed class Stub : IAsyncService
    {
        public bool Ready => false;
    }
}
