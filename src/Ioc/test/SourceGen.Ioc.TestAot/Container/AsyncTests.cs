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
    public async Task EagerResolutionFails_TheTaskThatADependencyCreated_IsDisposed()
    {
        AsyncEagerStore.Disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await Assert.That(() => { _ = new AsyncEagerContainer(); }).ThrowsExactly<FormatException>();
        await AsyncEagerStore.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class Stub : IAsyncService
    {
        public bool Ready => false;
    }
}
