using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

// The dependency sites of the composition root for the decorated services of the module. Each one has
// ModuleTags.Module for the service collection extension, and the two containers of the module register it themselves

/// <summary>
/// A chain of the composition root for a service type of the module. A registration has its own decorators: the layer of
/// the composition root is not a layer of the chains of the module, and their layers are not layers of this chain.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleChannel)], Key = Key, Decorators = [typeof(HostChannelLayer)], Tags = [ModuleTags.Module])]
public sealed class HostChannel : IModuleChannel
{
    public const string Key = "host";

    public string Describe() => "host-channel";
}

public sealed class HostChannelLayer(IModuleChannel inner, [ServiceKey] string key) : IModuleChannel
{
    public string Describe() => $"host-layer:{key}({inner.Describe()})";
}

/// <summary>The wrapper types of a decorated service. No one of them makes MS.DI resolve the service type itself.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostChannelPanel(
    Lazy<IModuleChannel> lazy,
    Func<IModuleChannel> func,
    [IocInject(Key = IModuleChannel.East)] Lazy<IModuleChannel> lazyEast,
    [IocInject(Key = IModuleChannel.East)] Func<IModuleChannel> funcEast,
    Func<string, IModuleStamp> stamp,
    Func<IModuleNote> note)
{
    public Lazy<IModuleChannel> Lazy => lazy;

    public Func<IModuleChannel> Func => func;

    public Lazy<IModuleChannel> LazyEast => lazyEast;

    public Func<IModuleChannel> FuncEast => funcEast;

    public Func<string, IModuleStamp> Stamp => stamp;

    public Func<IModuleNote> Note => note;
}

/// <summary>The collections and the dictionary of a decorated service.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostChannelLists(
    IEnumerable<IModuleChannel> all,
    IReadOnlyDictionary<string, IModuleChannel> dictionary,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IModuleChannel[] anyKey)
{
    public IEnumerable<IModuleChannel> All => all;

    public IReadOnlyDictionary<string, IModuleChannel> Dictionary => dictionary;

    public IModuleChannel[] AnyKey => anyKey;
}

/// <summary>The tasks of the asynchronous decorator chains, one <c>Func</c> for each key: a test creates only the chain that it needs.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostFlowPanel(
    [IocInject(Key = IModuleFlow.AsyncLayer)] Func<Task<IModuleFlow>> asyncLayer,
    [IocInject(Key = IModuleFlow.AsyncInstance)] Func<Task<IModuleFlow>> asyncInstance,
    [IocInject(Key = IModuleFlow.Both)] Func<Task<IModuleFlow>> both,
    [IocInject(Key = IModuleFlow.Fragile)] Func<Task<IModuleFlow>> fragile,
    [IocInject(Key = IModuleFlow.Both)] Lazy<Task<IModuleFlow>> lazyBoth)
{
    public Func<Task<IModuleFlow>> Flow(string key) => key switch
    {
        IModuleFlow.AsyncLayer => asyncLayer,
        IModuleFlow.AsyncInstance => asyncInstance,
        IModuleFlow.Both => both,
        _ => fragile,
    };

    public Lazy<Task<IModuleFlow>> LazyBoth => lazyBoth;
}

/// <summary>The task of one chain at a dependency site, and the tasks of each chain in a collection and in a dictionary.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostFlowLists(
    [IocInject(Key = IModuleFlow.Both)] Task<IModuleFlow> both,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IModuleFlow>> anyKey,
    IReadOnlyDictionary<string, Task<IModuleFlow>> dictionary)
{
    public Task<IModuleFlow> Both => both;

    public IEnumerable<Task<IModuleFlow>> AnyKey => anyKey;

    public IReadOnlyDictionary<string, Task<IModuleFlow>> Dictionary => dictionary;
}

[IocRegisterFor(typeof(HostChannel), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleChannel)], Key = HostChannel.Key, Decorators = [typeof(HostChannelLayer)])]
[IocRegisterFor(typeof(HostChannelPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostChannelLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostFlowPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostFlowLists), ServiceLifetime.Transient)]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostChannel), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleChannel)], Key = HostChannel.Key, Decorators = [typeof(HostChannelLayer)])]
[IocRegisterFor(typeof(HostChannelPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostChannelLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostFlowPanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostFlowLists), ServiceLifetime.Transient)]
public partial class ModuleFallbackContainer;
