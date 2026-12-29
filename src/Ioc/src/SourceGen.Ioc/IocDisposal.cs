using System.Runtime.ExceptionServices;

namespace SourceGen.Ioc;

/// <summary>The disposal rules that the holders share.</summary>
internal static class IocDisposal
{
    /// <summary>Disposes an object synchronously.</summary>
    /// <param name="item">The object. An object that implements only <see cref="IAsyncDisposable"/> is not disposed and gives an <see cref="InvalidOperationException"/>.</param>
    /// <param name="errors">The list that receives the exception, created when it is needed.</param>
    public static void Dispose(object? item, ref List<Exception>? errors)
    {
        try
        {
            switch(item)
            {
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
                case IAsyncDisposable:
                    throw new InvalidOperationException(
                        $"'{item.GetType()}' type only implements IAsyncDisposable. Use DisposeAsync to dispose the container.");
            }
        }
        catch(Exception exception)
        {
            (errors ??= []).Add(exception);
        }
    }

    /// <summary>Disposes an object, with <see cref="IAsyncDisposable"/> when it implements it.</summary>
    /// <param name="item">The object.</param>
    /// <param name="errors">The list that receives the exception, or <see langword="null"/>.</param>
    /// <returns><paramref name="errors"/>, created when an exception needs it.</returns>
    public static async ValueTask<List<Exception>?> DisposeAsync(object? item, List<Exception>? errors)
    {
        try
        {
            switch(item)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch(Exception exception)
        {
            (errors ??= []).Add(exception);
        }

        return errors;
    }

    /// <summary>Throws one exception unchanged, or more than one in an <see cref="AggregateException"/>.</summary>
    /// <param name="errors">The exceptions, or <see langword="null"/>.</param>
    public static void ThrowIfAny(List<Exception>? errors)
    {
        switch(errors)
        {
            case null or []:
                return;
            case [Exception single]:
                ExceptionDispatchInfo.Throw(single);
                return;
            default:
                throw new IocDisposalAggregateException(errors);
        }
    }

    /// <summary>Gives an exception that no caller can receive to <see cref="IocContainerGlobalOptions.OnDisposeException"/>.</summary>
    /// <param name="exception">The exception.</param>
    public static void Report(Exception exception) => IocContainerGlobalOptions.OnDisposeException?.Invoke(exception);

    /// <summary>
    /// Observes the failure of a task of an asynchronous service when the task fails after the disposal of
    /// <paramref name="provider"/> started. A failure before that disposal keeps its exception for the caller that got
    /// the task (ServiceCollection.Output.spec, "Disposal of OwnTask"). MS.DI gives no event when a disposal starts, and
    /// it disposes its services one after the other. Thus the continuation asks the provider at the moment of the
    /// failure, and does not wait for the disposal of a holder.
    /// </summary>
    /// <param name="task">The task.</param>
    /// <param name="provider">The provider that owns the holder of the task: the scope, or the root for a Singleton.</param>
    public static void ObserveAfterDisposal(Task task, IServiceProvider provider)
    {
        // The disposal of the provider can start while its factory delegate runs. MS.DI then disposes the holder and
        // throws, so the caller does not get a task that already failed: the check runs at once
        if(task.IsCompleted)
        {
            if(task.IsFaulted && IsDisposing(provider))
            {
                _ = task.Exception;
            }

            return;
        }

        task.ContinueWith(
            static (completed, state) =>
            {
                if(IsDisposing((IServiceProvider)state!))
                {
                    _ = completed.Exception;
                }
            },
            provider,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Whether the disposal of a provider started. A provider of MS.DI throws <see cref="ObjectDisposedException"/> for
    /// each resolution from the start of its disposal (tested, see ADR IocRewrite/0020). A provider that does not throw
    /// counts as not disposed, so the failure keeps its signal.
    /// </summary>
    private static bool IsDisposing(IServiceProvider provider)
    {
        try
        {
            provider.GetService(typeof(IServiceProvider));
            return false;
        }
        catch(ObjectDisposedException)
        {
            return true;
        }
        catch(Exception)
        {
            // An exception of the continuation would have no observer itself
            return false;
        }
    }
}

/// <summary>
/// The exceptions of several objects that one disposal collects. It marks an aggregate that a holder built, so that the
/// callback can receive each exception separately, and an <see cref="AggregateException"/> of user code stays intact.
/// </summary>
/// <param name="errors">The exceptions, in the order of disposal.</param>
internal sealed class IocDisposalAggregateException(IEnumerable<Exception> errors) : AggregateException(errors);

/// <summary>Disposes the result of the task of an asynchronous service. <see cref="IocHolder.OwnTask{T}"/> owns one.</summary>
/// <typeparam name="T">The type of the instance.</typeparam>
/// <param name="task">The task that creates the instance.</param>
internal sealed class IocTaskOwner<T>(Task<T> task) : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Disposes the result when the task completed successfully. For a task that is not complete, attaches a continuation
    /// and returns at once.
    /// </summary>
    public void Dispose()
    {
        // Check completion one time, first. The task can complete on another thread at any moment, but after IsCompleted
        // is true its state does not change. Two separate checks could both miss a task that completes between them.
        if(!task.IsCompleted)
        {
            _ = DisposeLaterAsync(task);
            return;
        }

        if(task.IsCompletedSuccessfully)
        {
            List<Exception>? errors = null;
            IocDisposal.Dispose(task.Result, ref errors);
            IocDisposal.ThrowIfAny(errors);
        }
    }

    /// <summary>Waits for the task, ignores its exception, and disposes the result when the task completed successfully.</summary>
    /// <returns>The disposal.</returns>
    public async ValueTask DisposeAsync()
    {
        if(!task.IsCompleted)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // The creation failed. It disposed the objects that it created, so there is nothing to dispose
            }
        }

        if(task.IsCompletedSuccessfully)
        {
            IocDisposal.ThrowIfAny(await IocDisposal.DisposeAsync(task.Result, null).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// Disposes the result after the task completes successfully. <c>Dispose</c> returned long before, so the exception
    /// goes to the callback. It uses the rules of <c>DisposeAsync</c>, so a result that implements only
    /// <see cref="IAsyncDisposable"/> is disposed too.
    /// </summary>
    /// <param name="task">The task that creates the instance.</param>
    /// <returns>The disposal. Nobody waits for it.</returns>
    private static async Task DisposeLaterAsync(Task<T> task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        // A callback that throws gets no special handling (Container.Output.spec, "Dispose-exception callback"): this task
        // then faults, nobody observes it, and the exception reaches TaskScheduler.UnobservedTaskException.
        if(await IocDisposal.DisposeAsync(task.Result, null).ConfigureAwait(false) is { } errors)
        {
            foreach(Exception exception in errors)
            {
                // The holder of a decorator chain collects the exceptions of several layers in one aggregate. Each one goes
                // to the callback separately. An AggregateException that user code throws stays as it is.
                if(exception is IocDisposalAggregateException aggregate)
                {
                    foreach(Exception inner in aggregate.InnerExceptions)
                    {
                        IocDisposal.Report(inner);
                    }
                }
                else
                {
                    IocDisposal.Report(exception);
                }
            }
        }
    }
}
