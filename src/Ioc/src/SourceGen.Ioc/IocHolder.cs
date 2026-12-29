using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace SourceGen.Ioc;

/// <summary>Creates the holders of <c>Add{Name}</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001", Message = "This type is only for the code that SourceGen.Ioc generates. Do not use it directly.")]
public static class IocHolder
{
    /// <summary>Creates a holder that disposes its value.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value. The holder disposes it.</param>
    /// <returns>The holder.</returns>
    public static IocHolder<T> Own<T>(T value) => new(value, [value]);

    /// <summary>
    /// Creates the holder of a decorator chain. It does not dispose its value. It disposes only <paramref name="inner"/>.
    /// </summary>
    /// <typeparam name="T">The service type of the chain.</typeparam>
    /// <param name="value">The outermost layer.</param>
    /// <param name="inner">
    /// The objects to dispose, in sequence: the layers of the chain that the holder owns, outer layers first, and for a
    /// transient chain the implementation instance last.
    /// </param>
    /// <returns>The holder.</returns>
    public static IocHolder<T> Chain<T>(T value, params ReadOnlySpan<object> inner) => new(value, inner.ToArray());

    /// <summary>
    /// Creates the holder of the task of an asynchronous service. On disposal it disposes the result of the task when the
    /// task completed successfully, and skips a faulted or canceled task. For a task that is not complete,
    /// <c>DisposeAsync</c> waits for it and ignores its exception, and <c>Dispose</c> attaches a continuation that disposes
    /// the result later and gives its exception to <see cref="IocContainerGlobalOptions.OnDisposeException"/>.
    /// </summary>
    /// <remarks>
    /// The holder also observes the failure of the task when the task fails after the disposal of
    /// <paramref name="provider"/> started, also before MS.DI disposes the holder. A failure before that disposal keeps
    /// its exception for the caller that got the task.
    /// </remarks>
    /// <typeparam name="T">The type of the instance.</typeparam>
    /// <param name="task">The task that creates the instance.</param>
    /// <param name="provider">The provider that MS.DI gives to the factory delegate of the holder: the scope, or the root for a Singleton.</param>
    /// <returns>The holder.</returns>
    public static IocHolder<Task<T>> OwnTask<T>(Task<T> task, IServiceProvider provider)
    {
        IocDisposal.ObserveAfterDisposal(task, provider);
        return new(task, [new IocTaskOwner<T>(task)]);
    }

    /// <summary>
    /// Creates the holder of the <c>Task&lt;S&gt;</c> of a service type of an asynchronous service, when that task is not
    /// the task of <see cref="OwnTask{T}"/>. It disposes nothing: the holder of <see cref="OwnTask{T}"/> disposes the
    /// result. It observes the failure of the task when the task fails after the disposal of
    /// <paramref name="provider"/> started, as <see cref="OwnTask{T}"/> does.
    /// </summary>
    /// <typeparam name="T">The type of the task, or <see cref="object"/> when the generated code cannot write the service type.</typeparam>
    /// <param name="task">The task of the service type.</param>
    /// <param name="provider">The provider that MS.DI gives to the factory delegate of the holder: the scope, or the root for a Singleton.</param>
    /// <returns>The holder.</returns>
    public static IocHolder<T> KeepTask<T>(T task, IServiceProvider provider)
        where T : class
    {
        if(task is Task observed)
        {
            IocDisposal.ObserveAfterDisposal(observed, provider);
        }

        return new(task, []);
    }

    /// <summary>
    /// Creates an empty holder. MS.DI resolves and tracks it before the generated code has the objects, and
    /// <see cref="IocHolder{T}.Fill"/> gives them to it. It is for a decorator chain that a <c>Func</c> with arguments
    /// builds: a factory delegate of MS.DI cannot receive the arguments of the caller.
    /// </summary>
    /// <typeparam name="T">The service type of the chain.</typeparam>
    /// <returns>The holder.</returns>
    public static IocHolder<T> Deferred<T>() => new(default!, []);
}

/// <summary>
/// Holds an instance for <c>Add{Name}</c> and disposes the objects that it owns. It is the only type that is responsible
/// for disposal in <c>Add{Name}</c>.
/// </summary>
/// <typeparam name="T">The type of the value.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001", Message = "This type is only for the code that SourceGen.Ioc generates. Do not use it directly.")]
public sealed class IocHolder<T> : IDisposable, IAsyncDisposable
{
    private object?[] owned;
    private int disposed;

    /// <summary>Initializes a new instance of the <see cref="IocHolder{T}"/> class.</summary>
    /// <param name="value">The value.</param>
    /// <param name="owned">The objects to dispose, in sequence.</param>
    internal IocHolder(T value, object?[] owned)
    {
        Value = value;
        this.owned = owned;
    }

    /// <summary>Gets the value.</summary>
    public T Value { get; private set; }

    /// <summary>
    /// Fills a holder of <see cref="IocHolder.Deferred{T}"/>. The holder does not dispose <paramref name="value"/>. It
    /// disposes only <paramref name="inner"/>, as a holder of <see cref="IocHolder.Chain{T}"/> does. When the holder is
    /// already disposed, nobody can receive the objects: the method disposes <paramref name="value"/> and
    /// <paramref name="inner"/>, gives their exceptions to <see cref="IocContainerGlobalOptions.OnDisposeException"/>,
    /// and throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    /// <param name="value">The outermost layer.</param>
    /// <param name="inner">The objects to dispose, in sequence.</param>
    /// <returns><paramref name="value"/>.</returns>
    public T Fill(T value, params ReadOnlySpan<object> inner)
    {
        Value = value;

        // A write with a full barrier, as in the disposal: each side writes and then reads what the other side wrote, so
        // at least one of them sees the other. With Volatile.Write both could miss, and nobody would dispose the objects
        Interlocked.Exchange(ref owned, inner.ToArray());
        if(Volatile.Read(ref disposed) == 0)
        {
            return value;
        }

        // The disposal ran before or during this call. It took the objects, or this call takes them: not both
        _ = DisposeLostAsync(value, Interlocked.Exchange(ref owned, []));
        throw new ObjectDisposedException(nameof(IocHolder));
    }

    /// <summary>
    /// Disposes the owned objects in sequence. When one throws, it continues and throws after all are done: one exception
    /// unchanged, more than one in an <see cref="AggregateException"/>. An object that implements only
    /// <see cref="IAsyncDisposable"/> is not disposed and counts as an <see cref="InvalidOperationException"/>.
    /// A second call has no effect.
    /// </summary>
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        List<Exception>? errors = null;
        foreach(object? item in Interlocked.Exchange(ref owned, []))
        {
            IocDisposal.Dispose(item, ref errors);
        }

        IocDisposal.ThrowIfAny(errors);
    }

    /// <summary>
    /// Disposes the owned objects in sequence, with <see cref="IAsyncDisposable"/> when an object implements it. The
    /// exceptions follow the rules of <see cref="Dispose"/>. A second call has no effect.
    /// </summary>
    /// <returns>The disposal.</returns>
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        List<Exception>? errors = null;
        foreach(object? item in Interlocked.Exchange(ref owned, []))
        {
            errors = await IocDisposal.DisposeAsync(item, errors).ConfigureAwait(false);
        }

        IocDisposal.ThrowIfAny(errors);
    }

    private static async Task DisposeLostAsync(T value, object?[] items)
    {
        List<Exception>? errors = await IocDisposal.DisposeAsync(value, null).ConfigureAwait(false);
        foreach(object? item in items)
        {
            errors = await IocDisposal.DisposeAsync(item, errors).ConfigureAwait(false);
        }

        foreach(Exception exception in errors ?? [])
        {
            IocDisposal.Report(exception);
        }
    }
}
