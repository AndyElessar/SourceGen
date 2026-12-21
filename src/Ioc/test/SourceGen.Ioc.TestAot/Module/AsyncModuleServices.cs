using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestHost;

namespace SourceGen.Ioc.TestAot.Module;

// The services of the composition root for the asynchronous services of the module. Each one has ModuleTags.Module for
// the service collection extension, and the two containers of the module register it themselves. The synchronous
// candidates of IModuleSignal are in HostSignals.cs

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Tags = [ModuleTags.Module])]
public sealed class HostSlowSignal : IModuleSignal
{
    public string Name { get; private set; } = "not ready";

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Name = IModuleSignal.HostSlow;
    }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostSlow, Tags = [ModuleTags.Module])]
public sealed class HostKeyedSlowSignal([ServiceKey] string key) : IModuleSignal
{
    public string Name { get; private set; } = "not ready";

    [IocInject]
    public async Task InitAsync()
    {
        await Task.Yield();
        Name = key;
    }
}

/// <summary>
/// The dependency sites of the composition root for the tasks of the module. The service types are public, and the
/// implementation types are internal to the module: each entry returns a task of <see cref="object"/>.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostAsyncPanel(
    Task<IModuleFeed> feed,
    Lazy<Task<IModuleFeed>> lazyFeed,
    Func<Task<IModuleFeed>> funcFeed,
    Task<IModuleStream> stream,
    Func<Task<IModuleStream>> funcStream,
    Func<Task<IModuleTicket>> tickets,
    Task<IModuleDigest> digest,
    [IocInject(Key = ModuleObjects.NullKey)] Func<Task<IModuleDigest>> noResult,
    [IocInject(Key = ModuleObjects.NoTaskKey)] Func<Task<IModuleDigest>> noTask,
    IEnumerable<Task<IModuleSignal>> signals,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IModuleSignal>> keyedSignals)
{
    public Task<IModuleFeed> Feed => feed;

    public Lazy<Task<IModuleFeed>> LazyFeed => lazyFeed;

    public Func<Task<IModuleFeed>> FuncFeed => funcFeed;

    public Task<IModuleStream> Stream => stream;

    public Func<Task<IModuleStream>> FuncStream => funcStream;

    public Func<Task<IModuleTicket>> Tickets => tickets;

    public Task<IModuleDigest> Digest => digest;

    public Func<Task<IModuleDigest>> NoResult => noResult;

    public Func<Task<IModuleDigest>> NoTask => noTask;

    public IEnumerable<Task<IModuleSignal>> Signals => signals;

    public IEnumerable<Task<IModuleSignal>> KeyedSignals => keyedSignals;
}

/// <summary>The fragile asynchronous services of the module, one <c>Func</c> for each key.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostFragilePanel(
    [IocInject(Key = IModuleAsyncFragile.Disposable)] Func<Task<IModuleAsyncFragile>> disposable,
    [IocInject(Key = IModuleAsyncFragile.AsyncDisposable)] Func<Task<IModuleAsyncFragile>> asyncDisposable,
    [IocInject(Key = IModuleAsyncFragile.ThrowingDisposable)] Func<Task<IModuleAsyncFragile>> throwingDisposable)
{
    public Func<Task<IModuleAsyncFragile>> Fragile(string key) => key switch
    {
        IModuleAsyncFragile.Disposable => disposable,
        IModuleAsyncFragile.AsyncDisposable => asyncDisposable,
        _ => throwingDisposable,
    };
}

[IocRegisterFor(typeof(HostSlowSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)])]
[IocRegisterFor(typeof(HostQuickSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)])]
[IocRegisterFor(typeof(HostKeyedSlowSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostSlow)]
[IocRegisterFor(typeof(HostKeyedSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostQuick)]
[IocRegisterFor(typeof(HostAsyncPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostFragilePanel), ServiceLifetime.Scoped)]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostSlowSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)])]
[IocRegisterFor(typeof(HostQuickSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)])]
[IocRegisterFor(typeof(HostKeyedSlowSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostSlow)]
[IocRegisterFor(typeof(HostKeyedSignal), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostQuick)]
[IocRegisterFor(typeof(HostAsyncPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostFragilePanel), ServiceLifetime.Scoped)]
public partial class ModuleFallbackContainer;
