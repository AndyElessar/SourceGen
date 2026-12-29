#pragma warning disable SGIOCEXP001 // The test uses the types that are only for generated code

namespace SourceGen.Ioc.Test.Library;

/// <summary>
/// The disposal rules of the holders (ServiceCollection.Output.spec, "Holder" and "Disposal of OwnTask").
/// </summary>
[NotInParallel(nameof(IocContainerGlobalOptions))]
public class IocHolderTests
{
    private sealed class Log
    {
        private readonly List<string> entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock(entries)
                {
                    return [.. entries];
                }
            }
        }

        public void Add(string entry)
        {
            lock(entries)
            {
                entries.Add(entry);
            }
        }
    }

    private sealed class SyncDisposable(string name, Log log, Exception? error = null) : IDisposable
    {
        public void Dispose()
        {
            log.Add($"{name}.Dispose");
            if(error is not null)
            {
                throw error;
            }
        }
    }

    private sealed class AsyncOnlyDisposable(string name, Log log, Exception? error = null) : IAsyncDisposable
    {
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            log.Add($"{name}.DisposeAsync");
            Disposed.TrySetResult();
            if(error is not null)
            {
                throw error;
            }
        }
    }

    private sealed class CountingDisposable : IDisposable
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public void Dispose() => Interlocked.Increment(ref count);
    }

    /// <summary>
    /// The provider that MS.DI gives to the factory delegate of a holder. From the start of its disposal, a provider of
    /// MS.DI throws <see cref="ObjectDisposedException"/> for each resolution.
    /// </summary>
    private sealed class Provider : IServiceProvider
    {
        private int asked;

        public bool Disposing { get; set; }

        public int Asked => Volatile.Read(ref asked);

        public object? GetService(Type serviceType)
        {
            Interlocked.Increment(ref asked);
            return Disposing ? throw new ObjectDisposedException(nameof(IServiceProvider)) : this;
        }
    }

    /// <summary>The holder of the task of an asynchronous service, with a provider whose disposal does not start.</summary>
    private static IocHolder<Task<T>> OwnTask<T>(Task<T> task) => IocHolder.OwnTask(task, new Provider());

    private sealed class BothDisposable(string name, Log log) : IDisposable, IAsyncDisposable
    {
        public void Dispose() => log.Add($"{name}.Dispose");

        public ValueTask DisposeAsync()
        {
            log.Add($"{name}.DisposeAsync");
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task Own_Dispose_DisposesValue()
    {
        Log log = new();
        IocHolder<SyncDisposable> holder = IocHolder.Own(new SyncDisposable("a", log));

        holder.Dispose();

        await Assert.That(log.Entries).IsEquivalentTo(["a.Dispose"]);
    }

    [Test]
    public async Task Chain_Dispose_DisposesOnlyInnerInSequence()
    {
        Log log = new();
        IocHolder<SyncDisposable> holder = IocHolder.Chain(new SyncDisposable("outer", log), new SyncDisposable("middle", log), new SyncDisposable("impl", log));

        holder.Dispose();

        await Assert.That(log.Entries).IsEquivalentTo(["middle.Dispose", "impl.Dispose"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Deferred_FillThenDispose_DisposesOnlyInnerInSequence()
    {
        Log log = new();
        IocHolder<object> holder = IocHolder.Deferred<object>();
        SyncDisposable outer = new("outer", log);

        object value = holder.Fill(outer, new SyncDisposable("middle", log), new SyncDisposable("impl", log));
        holder.Dispose();
        holder.Dispose();

        await Assert.That(ReferenceEquals(value, outer)).IsTrue();
        await Assert.That(ReferenceEquals(holder.Value, outer)).IsTrue();
        await Assert.That(log.Entries).IsEquivalentTo(["middle.Dispose", "impl.Dispose"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Deferred_DisposeWithoutFill_DisposesNothing()
    {
        IocHolder<object> holder = IocHolder.Deferred<object>();

        holder.Dispose();
        await holder.DisposeAsync();
    }

    [Test]
    public async Task Deferred_FillAfterDispose_DisposesEachObjectAndThrows()
    {
        Log log = new();
        IocHolder<object> holder = IocHolder.Deferred<object>();
        holder.Dispose();
        AsyncOnlyDisposable impl = new("impl", log);

        await Assert.That(() => holder.Fill(new SyncDisposable("outer", log), new SyncDisposable("middle", log), impl)).Throws<ObjectDisposedException>();
        await impl.Disposed.Task;

        await Assert.That(log.Entries).IsEquivalentTo(["outer.Dispose", "middle.Dispose", "impl.DisposeAsync"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Deferred_FillThenDisposeAsync_DisposesOnlyInnerInSequence()
    {
        Log log = new();
        IocHolder<object> holder = IocHolder.Deferred<object>();
        AsyncOnlyDisposable impl = new("impl", log);

        holder.Fill(new SyncDisposable("outer", log), new BothDisposable("middle", log), impl);
        await holder.DisposeAsync();

        await Assert.That(log.Entries).IsEquivalentTo(["middle.DisposeAsync", "impl.DisposeAsync"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Deferred_FillConcurrentWithDispose_DisposesInnerExactlyOnce()
    {
        // Fill and Dispose of the same holder start together. In each interleaving exactly one of them takes the object
        // The three threads spin, so fewer iterations with few cores
        int iterations = Environment.ProcessorCount >= 4 ? 1_000_000 : 50_000;
        IocHolder<object>[] holders = new IocHolder<object>[iterations];
        CountingDisposable[] inner = new CountingDisposable[iterations];
        for(int i = 0; i < iterations; i++)
        {
            holders[i] = IocHolder.Deferred<object>();
            inner[i] = new CountingDisposable();
        }

        object outer = new();
        int turn = -1;
        int filled = -1;
        int disposed = -1;
        Thread fill = new(() =>
        {
            for(int i = 0; i < iterations; i++)
            {
                while(Volatile.Read(ref turn) < i)
                {
                }

                try
                {
                    holders[i].Fill(outer, inner[i]);
                }
                catch(ObjectDisposedException)
                {
                }

                Volatile.Write(ref filled, i);
            }
        });
        Thread dispose = new(() =>
        {
            for(int i = 0; i < iterations; i++)
            {
                while(Volatile.Read(ref turn) < i)
                {
                }

                holders[i].Dispose();
                Volatile.Write(ref disposed, i);
            }
        });

        fill.Start();
        dispose.Start();
        for(int i = 0; i < iterations; i++)
        {
            Volatile.Write(ref turn, i);
            while(Volatile.Read(ref filled) < i || Volatile.Read(ref disposed) < i)
            {
            }
        }

        fill.Join();
        dispose.Join();

        await Assert.That(inner.Count(static c => c.Count != 1)).IsEqualTo(0);
    }

    [Test]
    public async Task Dispose_SecondCall_HasNoEffect()
    {
        Log log = new();
        IocHolder<SyncDisposable> holder = IocHolder.Own(new SyncDisposable("a", log));

        holder.Dispose();
        holder.Dispose();
        await holder.DisposeAsync();

        await Assert.That(log.Entries).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Dispose_OneObjectThrows_DisposesOthersAndThrowsSameException()
    {
        Log log = new();
        InvalidCastException error = new("first");
        IocHolder<object> holder = IocHolder.Chain<object>(new object(), new SyncDisposable("a", log, error), new SyncDisposable("b", log));

        InvalidCastException? thrown = await Assert.That(holder.Dispose).Throws<InvalidCastException>();

        await Assert.That(thrown).IsSameReferenceAs(error);
        await Assert.That(log.Entries).IsEquivalentTo(["a.Dispose", "b.Dispose"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposeAsync_TwoObjectsThrow_ThrowsAggregateException()
    {
        Log log = new();
        InvalidCastException first = new("first");
        FormatException second = new("second");
        IocHolder<object> holder = IocHolder.Chain<object>(new object(), new SyncDisposable("a", log, first), new AsyncOnlyDisposable("b", log, second));

        AggregateException? thrown = await Assert.That(async () => await holder.DisposeAsync()).Throws<AggregateException>();

        Exception[] expected = [first, second];
        await Assert.That(thrown!.InnerExceptions).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Dispose_AsyncOnlyObject_ThrowsInvalidOperationAfterDisposingOthers()
    {
        Log log = new();
        IocHolder<object> holder = IocHolder.Chain<object>(new object(), new AsyncOnlyDisposable("a", log), new SyncDisposable("b", log));

        InvalidOperationException? thrown = await Assert.That(holder.Dispose).Throws<InvalidOperationException>();

        await Assert.That(thrown!.Message).Contains("only implements IAsyncDisposable");
        await Assert.That(log.Entries).IsEquivalentTo(["b.Dispose"]);
    }

    [Test]
    public async Task DisposeAsync_BothInterfaces_UsesDisposeAsyncOnly()
    {
        Log log = new();
        IocHolder<BothDisposable> holder = IocHolder.Own(new BothDisposable("a", log));

        await holder.DisposeAsync();

        await Assert.That(log.Entries).IsEquivalentTo(["a.DisposeAsync"]);
    }

    [Test]
    public async Task KeepTask_Dispose_DisposesNothingAndKeepsTheTask()
    {
        Log log = new();
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IocHolder<Task<SyncDisposable>> holder = IocHolder.KeepTask(creation.Task, new Provider());

        // The holder of OwnTask disposes the result. This holder does not dispose the result, and not the task
        holder.Dispose();
        await holder.DisposeAsync();
        creation.SetResult(new SyncDisposable("a", log));
        await holder.Value;
        await Task.Delay(50);

        await Assert.That(ReferenceEquals(holder.Value, creation.Task)).IsTrue();
        await Assert.That(log.Entries).IsEmpty();
    }

    [Test]
    public async Task KeepTask_DisposeAsyncOnIncompleteTask_DoesNotWait()
    {
        // The form for a service type that the generated code cannot write: the task is an object
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IocHolder<object> holder = IocHolder.KeepTask<object>(creation.Task, new Provider());

        ValueTask disposal = holder.DisposeAsync();
        bool completed = disposal.IsCompleted;
        await disposal;
        creation.SetCanceled();

        await Assert.That(completed).IsTrue();
        await Assert.That(ReferenceEquals(holder.Value, creation.Task)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TaskHolder_TaskFailsAfterTheDisposalOfTheProviderStarted_ObservesTheFailure(bool owner)
    {
        // The garbage collector reports a failed task that no code observed when it collects the task
        FormatException fault = new("creation failed");
        int reported = 0;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if(e.Exception.InnerExceptions.Contains(fault))
            {
                Interlocked.Increment(ref reported);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await FaultAfterDisposalStartedAsync(fault, owner);
            for(int i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            await Assert.That(reported).IsEqualTo(0);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    /// <summary>
    /// The task fails after the disposal of the provider started, and no code awaits it. Nothing disposes the holder:
    /// MS.DI disposes its services one after the other, and the holder is not always the first one. The caller keeps no
    /// object of this method.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task FaultAfterDisposalStartedAsync(Exception fault, bool owner)
    {
        Provider provider = new();
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object holder = owner ? IocHolder.OwnTask(creation.Task, provider) : IocHolder.KeepTask(creation.Task, provider);
        provider.Disposing = true;
        creation.SetException(fault);

        // WhenAny waits for the end of the task and does not observe its exception
        await Task.WhenAny(creation.Task);
        await Task.Delay(50);
        GC.KeepAlive(holder);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TaskHolder_TaskFailsBeforeTheDisposalOfTheProvider_AsksTheProviderOneTime(bool owner)
    {
        Provider provider = new();
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object holder = owner ? IocHolder.OwnTask(creation.Task, provider) : IocHolder.KeepTask(creation.Task, provider);
        int before = provider.Asked;

        creation.SetException(new FormatException("creation failed"));
        await Task.WhenAny(creation.Task);
        for(int i = 0; i < 100 && provider.Asked == before; i++)
        {
            await Task.Delay(10);
        }

        // The holder asks the provider at the moment of the failure, and not before. The test reads the exception: a
        // failure before the disposal keeps its signal, and an exception without an observer fails the test session
        await Assert.That(before).IsEqualTo(0);
        await Assert.That(provider.Asked).IsEqualTo(1);
        await Assert.That(creation.Task.Exception?.InnerException).IsTypeOf<FormatException>();
        GC.KeepAlive(holder);
    }

    [Test]
    public async Task TaskHolder_TaskThatAlreadyFailed_AsksTheProviderAtOnce()
    {
        Provider provider = new();
        Task<SyncDisposable> failed = Task.FromException<SyncDisposable>(new FormatException("creation failed"));
        Task<SyncDisposable> succeeded = Task.FromResult(new SyncDisposable("a", new Log()));

        // A task that succeeded needs no check. A task that already failed gets it one time, when the holder is created
        _ = IocHolder.KeepTask(succeeded, provider);
        int afterSuccess = provider.Asked;
        IocHolder<Task<SyncDisposable>> owner = IocHolder.OwnTask(failed, provider);
        IocHolder<Task<SyncDisposable>> kept = IocHolder.KeepTask(failed, provider);
        int afterCreation = provider.Asked;
        owner.Dispose();
        await kept.DisposeAsync();

        // The test reads the exception: the disposal of the provider did not start, so the failure keeps its signal
        await Assert.That(afterSuccess).IsEqualTo(0);
        await Assert.That(afterCreation).IsEqualTo(2);
        await Assert.That(provider.Asked).IsEqualTo(2);
        await Assert.That(failed.Exception?.InnerException).IsTypeOf<FormatException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TaskHolder_TaskAlreadyFailedAndTheDisposalOfTheProviderStarted_ObservesTheFailure(bool owner)
    {
        FormatException fault = new("creation failed");
        int reported = 0;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if(e.Exception.InnerExceptions.Contains(fault))
            {
                Interlocked.Increment(ref reported);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            CreateWithFailedTask(fault, owner);
            for(int i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            await Assert.That(reported).IsEqualTo(0);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    /// <summary>
    /// The disposal of the provider started while its factory delegate ran. MS.DI then disposes the holder and throws,
    /// so the caller gets no task.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void CreateWithFailedTask(Exception fault, bool owner)
    {
        Provider provider = new() { Disposing = true };
        Task<SyncDisposable> failed = Task.FromException<SyncDisposable>(fault);
        object holder = owner ? IocHolder.OwnTask(failed, provider) : IocHolder.KeepTask(failed, provider);
        ((IDisposable)holder).Dispose();
    }

    [Test]
    public async Task OwnTask_CompletedTask_DisposesResult()
    {
        Log log = new();
        IocHolder<Task<SyncDisposable>> holder = OwnTask(Task.FromResult(new SyncDisposable("a", log)));

        holder.Dispose();

        await Assert.That(log.Entries).IsEquivalentTo(["a.Dispose"]);
    }

    [Test]
    public async Task OwnTask_FaultedOrCanceledTask_SkipsWithoutThrowing()
    {
        IocHolder<Task<SyncDisposable>> faulted = OwnTask(Task.FromException<SyncDisposable>(new FormatException()));
        IocHolder<Task<SyncDisposable>> canceled = OwnTask(Task.FromCanceled<SyncDisposable>(new CancellationToken(canceled: true)));

        faulted.Dispose();
        await canceled.DisposeAsync();

        // Reading Exception also observes it: the holder skips the faulted Task, and nobody else awaits it in this test
        await Assert.That(faulted.Value.Exception?.InnerException).IsTypeOf<FormatException>();
    }

    [Test]
    public async Task OwnTask_DisposeAsyncOnIncompleteTask_WaitsAndDisposesResult()
    {
        Log log = new();
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IocHolder<Task<SyncDisposable>> holder = OwnTask(creation.Task);

        Task disposal = holder.DisposeAsync().AsTask();
        await Assert.That(disposal.IsCompleted).IsFalse();
        creation.SetResult(new SyncDisposable("a", log));
        await disposal.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(log.Entries).IsEquivalentTo(["a.Dispose"]);
    }

    [Test]
    public async Task OwnTask_DisposeAsyncOnTaskThatFailsLater_DoesNotThrow()
    {
        TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IocHolder<Task<SyncDisposable>> holder = OwnTask(creation.Task);

        Task disposal = holder.DisposeAsync().AsTask();
        creation.SetException(new FormatException());
        await disposal.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(disposal.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    public async Task OwnTask_DisposeOnIncompleteTask_ReturnsAndDisposesResultWithDisposeAsyncLater()
    {
        Log log = new();
        TaskCompletionSource<AsyncOnlyDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(creation.Task);

        holder.Dispose();
        await Assert.That(log.Entries).IsEmpty();
        AsyncOnlyDisposable result = new("a", log);
        creation.SetResult(result);
        await result.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(log.Entries).IsEquivalentTo(["a.DisposeAsync"]);
    }

    [Test]
    public async Task OwnTask_DisposeOnIncompleteTaskAndLaterDisposalThrows_ReportsToCallback()
    {
        // Accept only this test's exception: a continuation of an earlier test can still report to the global callback
        FormatException error = new("dispose failed");
        TaskCompletionSource<Exception> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = e =>
        {
            if(ReferenceEquals(e, error))
            {
                reported.TrySetResult(e);
            }
        };
        try
        {
            TaskCompletionSource<AsyncOnlyDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(creation.Task);

            holder.Dispose();
            creation.SetResult(new AsyncOnlyDisposable("a", new Log(), error));

            Exception actual = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(actual).IsSameReferenceAs(error);
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task OwnTask_DisposeOnIncompleteChainAndTwoLayersThrow_ReportsEachExceptionSeparately()
    {
        // Accept only this test's exception: a continuation of an earlier test can still report to the global callback
        FormatException first = new("outer");
        InvalidCastException second = new("middle");
        List<Exception> reported = [];
        TaskCompletionSource allReported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = e =>
        {
            if(!ReferenceEquals(e, first) && !ReferenceEquals(e, second) && !(e is AggregateException a && a.InnerExceptions.Contains(first)))
            {
                return;
            }

            lock(reported)
            {
                reported.Add(e);
                if(reported.Count == 2)
                {
                    allReported.TrySetResult();
                }
            }
        };
        try
        {
            Log log = new();
            SyncDisposable outer = new("outer", log, first);
            TaskCompletionSource<IocHolder<SyncDisposable>> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IocHolder<Task<IocHolder<SyncDisposable>>> owner = OwnTask(creation.Task);

            owner.Dispose();
            creation.SetResult(IocHolder.Chain(outer, outer, new SyncDisposable("middle", log, second)));
            await allReported.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Exception[] expected = [first, second];
            await Assert.That(reported).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task OwnTask_ContinuationAndResultThrowsOwnAggregate_ReportsItUnchanged()
    {
        // Accept only this test's exception: a continuation of an earlier test can still report to the global callback
        AggregateException error = new(new FormatException("a"), new FormatException("b"));
        TaskCompletionSource<Exception> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = e =>
        {
            if(ReferenceEquals(e, error) || ReferenceEquals(e, error.InnerExceptions[0]) || ReferenceEquals(e, error.InnerExceptions[1]))
            {
                reported.TrySetResult(e);
            }
        };
        try
        {
            TaskCompletionSource<AsyncOnlyDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(creation.Task);

            holder.Dispose();
            creation.SetResult(new AsyncOnlyDisposable("a", new Log(), error));
            Exception actual = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await Assert.That(actual).IsSameReferenceAs(error);
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task OwnTask_DisposeAsyncAndResultThrows_Throws()
    {
        FormatException error = new("dispose failed");
        IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(Task.FromResult(new AsyncOnlyDisposable("a", new Log(), error)));

        FormatException? thrown = await Assert.That(async () => await holder.DisposeAsync()).Throws<FormatException>();

        await Assert.That(thrown).IsSameReferenceAs(error);
    }

    [Test]
    public async Task OwnTask_DisposeOnCompletedTaskAndResultThrows_ThrowsSameExceptionAndDoesNotCallCallback()
    {
        // Count only this test's exception: a continuation of an earlier test can still report to the global callback
        int calls = 0;
        FormatException error = new("dispose failed");
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = e =>
        {
            if(ReferenceEquals(e, error))
            {
                Interlocked.Increment(ref calls);
            }
        };
        try
        {
            IocHolder<Task<SyncDisposable>> holder = OwnTask(Task.FromResult(new SyncDisposable("a", new Log(), error)));

            FormatException? thrown = await Assert.That(holder.Dispose).Throws<FormatException>();

            await Assert.That(thrown).IsSameReferenceAs(error);
            await Assert.That(calls).IsEqualTo(0);
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task OwnTask_DisposeOnCompletedAsyncOnlyResult_ThrowsInvalidOperation()
    {
        Log log = new();
        IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(Task.FromResult(new AsyncOnlyDisposable("a", log)));

        InvalidOperationException? thrown = await Assert.That(holder.Dispose).Throws<InvalidOperationException>();

        await Assert.That(thrown!.Message).Contains("only implements IAsyncDisposable");
        await Assert.That(log.Entries).IsEmpty();
    }

    [Test]
    public async Task OwnTask_DisposeOnTaskThatFaultsLater_ReportsNothing()
    {
        // Count only this test's exception: a continuation of an earlier test can still report to the global callback
        int calls = 0;
        FormatException fault = new("creation failed");
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = e =>
        {
            if(ReferenceEquals(e, fault) || ReferenceEquals(e.InnerException, fault))
            {
                Interlocked.Increment(ref calls);
            }
        };
        try
        {
            TaskCompletionSource<SyncDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IocHolder<Task<SyncDisposable>> holder = OwnTask(creation.Task);

            holder.Dispose();
            creation.SetException(fault);
            await Task.WhenAny(creation.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            await Task.Delay(100);

            await Assert.That(calls).IsEqualTo(0);
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task OwnTask_ContinuationThrowsWithoutCallback_DiscardsException()
    {
        Action<Exception>? previous = IocContainerGlobalOptions.OnDisposeException;
        IocContainerGlobalOptions.OnDisposeException = null;
        try
        {
            TaskCompletionSource<AsyncOnlyDisposable> creation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IocHolder<Task<AsyncOnlyDisposable>> holder = OwnTask(creation.Task);
            AsyncOnlyDisposable result = new("a", new Log(), new FormatException());

            holder.Dispose();
            creation.SetResult(result);
            await result.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await Assert.That(result.Disposed.Task.IsCompletedSuccessfully).IsTrue();
        }
        finally
        {
            IocContainerGlobalOptions.OnDisposeException = previous;
        }
    }

    [Test]
    public async Task Dispose_TwoObjectsThrow_ThrowsAggregateExceptionInSequence()
    {
        Log log = new();
        InvalidCastException first = new("first");
        FormatException second = new("second");
        IocHolder<object> holder = IocHolder.Chain<object>(new object(), new SyncDisposable("a", log, first), new SyncDisposable("b", log, second));

        AggregateException? thrown = await Assert.That(holder.Dispose).Throws<AggregateException>();

        Exception[] expected = [first, second];
        await Assert.That(thrown!.InnerExceptions).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposeAsync_SyncOnlyObject_UsesDispose()
    {
        Log log = new();
        IocHolder<SyncDisposable> holder = IocHolder.Own(new SyncDisposable("a", log));

        await holder.DisposeAsync();

        await Assert.That(log.Entries).IsEquivalentTo(["a.Dispose"]);
    }

    [Test]
    public async Task OwnTask_AsynchronousChain_DisposesChainOutermostLayerFirst()
    {
        Log log = new();
        SyncDisposable outer = new("outer", log);
        IocHolder<SyncDisposable> chain = IocHolder.Chain(outer, outer, new SyncDisposable("middle", log));
        IocHolder<Task<IocHolder<SyncDisposable>>> owner = OwnTask(Task.FromResult(chain));

        await owner.DisposeAsync();

        await Assert.That(log.Entries).IsEquivalentTo(["outer.Dispose", "middle.Dispose"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task OwnTask_DisposeConcurrentWithCompletion_DisposesEachResultExactlyOnce()
    {
        const int Iterations = 2000;
        Log log = new();
        for(int i = 0; i < Iterations; i++)
        {
            TaskCompletionSource<SyncDisposable> creation = new();
            IocHolder<Task<SyncDisposable>> holder = OwnTask(creation.Task);
            SyncDisposable result = new($"r{i}", log);
            using Barrier barrier = new(2);
            Task complete = Task.Run(() =>
            {
                barrier.SignalAndWait();
                creation.SetResult(result);
            });
            Task dispose = Task.Run(() =>
            {
                barrier.SignalAndWait();
                holder.Dispose();
            });
            await Task.WhenAll(complete, dispose);
        }

        for(int attempt = 0; attempt < 100 && log.Entries.Count < Iterations; attempt++)
        {
            await Task.Delay(50);
        }

        IReadOnlyList<string> entries = log.Entries;
        await Assert.That(entries).Count().IsEqualTo(Iterations);
        await Assert.That(entries.Distinct().Count()).IsEqualTo(Iterations);
    }

    [Test]
    public async Task IocTask_Task_ReturnsTheTask()
    {
        Task<string> task = Task.FromResult("x");

        object actual = new IocTask<string>(task).Task;

        await Assert.That(actual).IsSameReferenceAs(task);
    }
}
