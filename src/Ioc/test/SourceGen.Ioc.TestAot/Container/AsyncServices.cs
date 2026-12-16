namespace SourceGen.Ioc.TestAot.Container;

// Asynchronous services (Semantics.spec, "Asynchronous services"). They have a tag, so that only the containers below
// and a call of AddTestAot with the tag have them.

public interface IAsyncService
{
    bool Ready { get; }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncService)], Tags = [TagNames.Async])]
public sealed class AsyncService(IClock clock) : IAsyncService, IDisposable
{
    public IClock Clock => clock;

    public bool Ready { get; private set; }

    public bool Disposed { get; private set; }

    public string Steps { get; private set; } = string.Empty;

    [IocInject]
    public async Task InitAsync(IClock injected)
    {
        await Task.Yield();
        Steps += "async;";
        Ready = ReferenceEquals(injected, clock);
    }

    [IocInject]
    public void Init() => Steps += "sync;";

    public void Dispose() => Disposed = true;
}

public interface IAsyncCatalog;

/// <summary>It needs no disposal: the disposal of the container keeps it and the task of each service type.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncCatalog)], Tags = [TagNames.Async])]
public sealed class AsyncCatalog : IAsyncCatalog
{
    [IocInject]
    public async Task InitAsync() => await Task.Yield();
}

[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Async])]
public sealed class AsyncSession : IAsyncDisposable
{
    public bool Ready { get; private set; }

    public bool Disposed { get; private set; }

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return default;
    }
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Async])]
public sealed class AsyncJob
{
    public bool Ready { get; private set; }

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }
}

/// <summary>Its asynchronous injection method fails. The tests that use it do not run in parallel: they count its instances.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.Async])]
public sealed class AsyncFailing : IDisposable
{
    private static int created;
    private static int disposed;

    public AsyncFailing() => Interlocked.Increment(ref created);

    public static int Created => Volatile.Read(ref created);

    public static int DisposedCount => Volatile.Read(ref disposed);

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        throw new FormatException("The asynchronous injection method failed.");
    }

    public void Dispose() => Interlocked.Increment(ref disposed);
}

/// <summary>Its asynchronous injection method waits for <see cref="Gate"/>. The tests that use it do not run in parallel.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.Async])]
public sealed class AsyncGated : IDisposable
{
    public static Exception? DisposalFailure { get; set; }

    public static TaskCompletionSource Gate { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static TaskCompletionSource Disposal { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [IocInject]
    public Task InitAsync() => Gate.Task;

    public void Dispose()
    {
        Disposal.TrySetResult();
        if(DisposalFailure is { } failure)
        {
            throw failure;
        }
    }
}

[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Async])]
public sealed class AsyncConsumer(Task<IAsyncService> service, Task<AsyncSession> session, Func<Task<AsyncJob>> jobs, Lazy<Task<IAsyncService>> lazy, Task<IClock> clock)
{
    public Task<IAsyncService> Service => service;

    public Task<AsyncSession> Session => session;

    public Func<Task<AsyncJob>> Jobs => jobs;

    public Lazy<Task<IAsyncService>> Lazy => lazy;

    public Task<IClock> Clock => clock;
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Async])]
public sealed class AsyncFailingConsumer(Task<AsyncFailing> failing)
{
    public Task<AsyncFailing> Failing => failing;
}

public interface IAsyncReport
{
    IClock Clock { get; }

    bool Disposed { get; }
}

/// <summary>The factory returns it as an interface, so the disposal tests its type at run time.</summary>
public sealed class AsyncReport(IClock clock) : IAsyncReport, IDisposable
{
    public IClock Clock => clock;

    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}

public sealed class AsyncDraft(string key)
{
    public string Key => key;
}

public sealed class AsyncNote;

public sealed class AsyncMissing;

public sealed class AsyncAbsent;

public interface IAsyncLedger
{
    bool Disposed { get; }
}

public interface IAsyncAudit;

/// <summary><see cref="IAsyncAudit"/> is not a base of <see cref="IAsyncLedger"/>: the projection casts at run time.</summary>
public sealed class AsyncLedger : IAsyncLedger, IAsyncAudit, IAsyncDisposable
{
    public bool Disposed { get; private set; }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return default;
    }
}

public interface IAsyncTicket
{
    bool Disposed { get; }
}

public sealed class AsyncTicket : IAsyncTicket, IDisposable
{
    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}

public interface IAsyncBox<T>;

public sealed class AsyncBox<T> : IAsyncBox<T>;

/// <summary>Asynchronous factories (Semantics.spec, "Asynchronous services"): each method returns <c>Task&lt;T&gt;</c>.</summary>
public static class AsyncFactories
{
    [IocFactory(ServiceLifetime.Singleton, Tags = [TagNames.Async])]
    public static async Task<IAsyncReport> CreateReportAsync(IClock clock)
    {
        await Task.Yield();
        return new AsyncReport(clock);
    }

    [IocFactory(ServiceLifetime.Scoped, Key = "draft", Tags = [TagNames.Async])]
    public static async Task<AsyncDraft> CreateDraftAsync([ServiceKey] string key)
    {
        await Task.Yield();
        return new AsyncDraft(key);
    }

    [IocFactory(ServiceLifetime.Transient, Tags = [TagNames.Async])]
    public static Task<AsyncNote> CreateNoteAsync() => Task.FromResult(new AsyncNote());

    /// <summary>The result of the task is <see langword="null"/>.</summary>
    [IocFactory(ServiceLifetime.Transient, Tags = [TagNames.Async])]
    public static Task<AsyncMissing> CreateMissingAsync() => Task.FromResult<AsyncMissing>(null!);

    /// <summary>The method returns no task.</summary>
    [IocFactory(ServiceLifetime.Transient, Tags = [TagNames.Async])]
    public static Task<AsyncAbsent> CreateAbsentAsync() => null!;

    [IocFactory(ServiceLifetime.Scoped, ServiceTypes = [typeof(IAsyncLedger), typeof(IAsyncAudit)], Tags = [TagNames.Async])]
    public static async Task<IAsyncLedger> CreateLedgerAsync()
    {
        await Task.Yield();
        return new AsyncLedger();
    }

    /// <summary>A Transient whose result can be disposable: the container does not track it, and MS.DI disposes it through the owner.</summary>
    [IocFactory(ServiceLifetime.Transient, Tags = [TagNames.Async])]
    public static Task<IAsyncTicket> CreateTicketAsync() => Task.FromResult<IAsyncTicket>(new AsyncTicket());

    [IocFactory(ServiceLifetime.Singleton, Tags = [TagNames.Async])]
    public static async Task<IAsyncBox<T>> CreateBoxAsync<T>()
    {
        await Task.Yield();
        return new AsyncBox<T>();
    }
}

[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Async])]
public sealed class AsyncFactoryConsumer(
    Task<IAsyncReport> report,
    [FromKeyedServices("draft")] Task<AsyncDraft> draft,
    Func<Task<AsyncNote>> notes,
    Func<Task<AsyncMissing>> missing,
    Func<Task<AsyncAbsent>> absent,
    Task<IAsyncBox<int>> box,
    Task<IAsyncLedger> ledger,
    Task<IAsyncAudit> audit,
    Func<Task<IAsyncTicket>> tickets)
{
    public Task<IAsyncLedger> Ledger => ledger;

    public Task<IAsyncAudit> Audit => audit;

    public Func<Task<IAsyncTicket>> Tickets => tickets;

    public Task<IAsyncReport> Report => report;

    public Task<AsyncDraft> Draft => draft;

    public Func<Task<AsyncNote>> Notes => notes;

    public Func<Task<AsyncMissing>> Missing => missing;

    public Func<Task<AsyncAbsent>> Absent => absent;

    public Task<IAsyncBox<int>> Box => box;
}

public interface IAsyncMixed;

/// <summary>A synchronous and an asynchronous candidate of one service type: only its collection of tasks can be resolved.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncMixed)], Tags = [TagNames.Async])]
public sealed class AsyncMixedFast : IAsyncMixed;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncMixed)], Tags = [TagNames.Async])]
public sealed class AsyncMixedSlow : IAsyncMixed
{
    public bool Ready { get; private set; }

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Ready = true;
    }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncMixed)], Key = "fast", Tags = [TagNames.Async])]
public sealed class AsyncMixedKeyedFast : IAsyncMixed;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncMixed)], Key = "slow", Tags = [TagNames.Async])]
public sealed class AsyncMixedKeyedSlow : IAsyncMixed
{
    [IocInject]
    public Task InitAsync() => Task.CompletedTask;
}

[IocRegister(ServiceLifetime.Singleton, Tags = [TagNames.Async])]
public sealed class AsyncMixedConsumer(IEnumerable<Task<IAsyncMixed>> all)
{
    public IEnumerable<Task<IAsyncMixed>> All => all;
}

/// <summary>
/// The requests for the <c>Task&lt;S&gt;</c> of Singleton and Scoped service types in one scope: a projection, a decorator chain, a
/// keyed candidate in a pair and in a dictionary. Each one creates a new <c>Task&lt;S&gt;</c> when nothing keeps it.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Async])]
public sealed class AsyncSameTaskConsumer(
    Task<IAsyncService> service,
    Lazy<Task<IAsyncService>> serviceLazy,
    Func<Task<IAsyncService>> serviceFunc,
    Task<IAsyncAudit> audit,
    Lazy<Task<IAsyncAudit>> auditLazy,
    Func<Task<IAsyncAudit>> auditFunc,
    Task<IAsyncScopedChained> chained,
    Lazy<Task<IAsyncScopedChained>> chainedLazy,
    Func<Task<IAsyncScopedChained>> chainedFunc,
    [FromKeyedServices("slow")] Task<IAsyncMixed> slow,
    [FromKeyedServices("slow")] KeyValuePair<string, Task<IAsyncMixed>> slowPair,
    IReadOnlyDictionary<string, Task<IAsyncMixed>> mixed)
{
    public Task<IAsyncService> Service => service;

    public Lazy<Task<IAsyncService>> ServiceLazy => serviceLazy;

    public Func<Task<IAsyncService>> ServiceFunc => serviceFunc;

    public Task<IAsyncAudit> Audit => audit;

    public Lazy<Task<IAsyncAudit>> AuditLazy => auditLazy;

    public Func<Task<IAsyncAudit>> AuditFunc => auditFunc;

    public Task<IAsyncScopedChained> Chained => chained;

    public Lazy<Task<IAsyncScopedChained>> ChainedLazy => chainedLazy;

    public Func<Task<IAsyncScopedChained>> ChainedFunc => chainedFunc;

    public Task<IAsyncMixed> Slow => slow;

    public KeyValuePair<string, Task<IAsyncMixed>> SlowPair => slowPair;

    public IReadOnlyDictionary<string, Task<IAsyncMixed>> Mixed => mixed;
}

[IocContainer(IntegrateServiceProvider = false, IncludeTags = [TagNames.Async])]
public partial class AsyncContainer
{
    public partial Task<IAsyncService> Service { get; }
}

public sealed class AsyncEagerStore : IDisposable
{
    public static TaskCompletionSource Disposal { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task InitAsync() => Task.CompletedTask;

    public void Dispose() => Disposal.TrySetResult();
}

public sealed class AsyncEagerUser
{
    public AsyncEagerUser(Task<AsyncEagerStore> store) => throw new FormatException("The constructor failed.");
}

/// <summary>
/// The eager creation of <see cref="AsyncEagerUser"/> creates the task of <see cref="AsyncEagerStore"/> and then fails
/// (Container.Output.spec, "Eager resolution"). The registrations are private to this container.
/// </summary>
[IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
[IocRegisterFor(typeof(AsyncEagerStore), ServiceLifetime.Singleton)]
[IocInjectMember(typeof(AsyncEagerStore), nameof(AsyncEagerStore.InitAsync))]
[IocRegisterFor(typeof(AsyncEagerUser), ServiceLifetime.Singleton)]
public partial class AsyncEagerContainer;

[IocContainer(IntegrateServiceProvider = false, IncludeTags = [TagNames.Async], ThreadSafeStrategy = ThreadSafeStrategy.CompareExchange, EagerResolveOptions = EagerResolveOptions.None)]
public partial class AsyncCompareExchangeContainer;

[IocContainer(IncludeTags = [TagNames.Async])]
public partial class AsyncFallbackContainer;

// The candidates below have tags that no container includes: a disposable Transient is valid only in the service
// collection extension, and a call of AddTestAot selects the synchronous ones with or without the asynchronous ones.

public interface IAsyncTagged
{
    bool Disposed { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IAsyncTagged)], Tags = [TagNames.AsyncFast])]
public sealed class AsyncTaggedFast : IAsyncTagged, IDisposable
{
    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncTagged)], Tags = [TagNames.AsyncSlow])]
public sealed class AsyncTaggedSlow : IAsyncTagged
{
    public bool Disposed => false;

    [IocInject]
    public Task InitAsync() => Task.CompletedTask;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncTagged)], Key = "fast", Tags = [TagNames.AsyncFast])]
public sealed class AsyncTaggedKeyedFast : IAsyncTagged
{
    public bool Disposed => false;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncTagged)], Key = "slow", Tags = [TagNames.AsyncSlow])]
public sealed class AsyncTaggedKeyedSlow : IAsyncTagged
{
    public bool Disposed => false;

    [IocInject]
    public Task InitAsync() => Task.CompletedTask;
}

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.AsyncFast])]
public sealed class AsyncTaggedConsumer(
    Task<IAsyncTagged> last,
    IEnumerable<Task<IAsyncTagged>> all,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IAsyncTagged>> keyed)
{
    public Task<IAsyncTagged> Last => last;

    public IEnumerable<Task<IAsyncTagged>> All => all;

    public IEnumerable<Task<IAsyncTagged>> Keyed => keyed;
}

public static class AsyncAliasKeys
{
    /// <summary>A symbol key that is equal at run time to the value key of the sites of <see cref="AsyncAliasConsumer"/>.</summary>
    public static readonly string Job = "job";
}

public interface IAsyncAlias;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncAlias)], KeyType = KeyType.Csharp, Key = nameof(AsyncAliasKeys.Job), Tags = [TagNames.AsyncAlias])]
public sealed class AsyncAliasJob : IAsyncAlias
{
    [IocInject]
    public Task InitAsync() => Task.CompletedTask;
}

/// <summary>The only candidate without a key. The asynchronous candidate has a key.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncAlias)], Tags = [TagNames.AsyncAlias])]
public sealed class PlainAlias : IAsyncAlias;

/// <summary>The test registers this service itself, with a key that can be equal to <see cref="AsyncAliasKeys.Job"/> but is not.</summary>
public sealed class ExternalAlias : IAsyncAlias;

[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.AsyncAlias])]
public sealed class ExternalAliasConsumer(
    [IocInject(Key = "external")] Task<IAsyncAlias> task,
    [IocInject(Key = "external")] Lazy<Task<IAsyncAlias>> lazy,
    [IocInject(Key = "external")] IEnumerable<Task<IAsyncAlias>> tasks,
    [IocInject(Key = "external")] Task<IAsyncAlias>? optional = null)
{
    public Task<IAsyncAlias> Task => task;

    public Lazy<Task<IAsyncAlias>> Lazy => lazy;

    public IEnumerable<Task<IAsyncAlias>> Tasks => tasks;

    public Task<IAsyncAlias>? Optional => optional;
}

/// <summary>MS.DI compares the keys with <c>Equals</c>, so each site gets the service (ServiceCollection.Output.spec).</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.AsyncAlias])]
public sealed class AsyncAliasConsumer(
    [IocInject(Key = "job")] Task<IAsyncAlias> task,
    [IocInject(Key = "job")] IEnumerable<Task<IAsyncAlias>> tasks,
    [IocInject(Key = "job")] IEnumerable<KeyValuePair<string, Task<IAsyncAlias>>> pairs,
    [IocInject(Key = "job")] IReadOnlyDictionary<string, Task<IAsyncAlias>> dictionary,
    [IocInject(Key = "other")] IEnumerable<KeyValuePair<string, Task<IAsyncAlias>>> none)
{
    public Task<IAsyncAlias> Task => task;

    public IEnumerable<Task<IAsyncAlias>> Tasks => tasks;

    public IEnumerable<KeyValuePair<string, Task<IAsyncAlias>>> Pairs => pairs;

    public IReadOnlyDictionary<string, Task<IAsyncAlias>> Dictionary => dictionary;

    public IEnumerable<KeyValuePair<string, Task<IAsyncAlias>>> None => none;
}
