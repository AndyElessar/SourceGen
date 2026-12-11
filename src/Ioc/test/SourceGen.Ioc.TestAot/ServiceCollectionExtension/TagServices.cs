// The suppressor of the derived registration Slot<int>: it has tags, so the service collection extension has both, and
// the tags of the call decide which one it registers (Analysis.Model.spec, "Suppression")
[assembly: SourceGen.Ioc.IocRegisterFor(
    typeof(SourceGen.Ioc.TestAot.ServiceCollectionExtension.Slot<int>),
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(SourceGen.Ioc.TestAot.ServiceCollectionExtension.ISlot<int>)],
    Tags = [SourceGen.Ioc.TestAot.TagNames.Suppressor])]

namespace SourceGen.Ioc.TestAot.ServiceCollectionExtension;

// Services with tags. A container without IncludeTags does not have them, so they can have shapes that a container
// rejects, such as a disposable Transient. The service collection extension registers them when a call of AddTestAot
// gives one of their tags (ServiceCollection.Output.spec, "Tags").

/// <summary>Records the disposals of one scope, in their order.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Tagged])]
public sealed class TagLog
{
    private readonly List<string> disposed = [];

    public IReadOnlyList<string> Disposed
    {
        get
        {
            lock(disposed)
            {
                return [.. disposed];
            }
        }
    }

    public void Add(string name)
    {
        lock(disposed)
        {
            disposed.Add(name);
        }
    }
}

public interface ITagged;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ITagged)], Tags = [TagNames.Tagged, TagNames.Other])]
public sealed class TaggedService : ITagged;

/// <summary>A wrapper of a service whose only candidate has tags: the registration, or a wrapper that the site creates.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Consumer])]
public sealed class TaggedConsumer(Lazy<ITagged> lazy)
{
    public Lazy<ITagged> Lazy => lazy;
}

public interface IChained
{
    IChained? Inner { get; }

    int Disposals { get; }
}

/// <summary>A disposable Transient with a disposable middle layer and a disposable outermost layer.</summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IChained)], Decorators = [typeof(ChainOuter), typeof(ChainMiddle)], Tags = [TagNames.Tagged])]
public sealed class ChainedService(TagLog log) : IChained, IDisposable
{
    private int disposals;

    public IChained? Inner => null;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose()
    {
        Interlocked.Increment(ref disposals);
        log.Add("implementation");
    }
}

public sealed class ChainMiddle(IChained inner, TagLog log) : IChained, IDisposable
{
    private int disposals;

    public IChained? Inner => inner;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose()
    {
        Interlocked.Increment(ref disposals);
        log.Add("middle");
    }
}

public sealed class ChainOuter(IChained inner, TagLog log) : IChained, IDisposable
{
    private int disposals;

    public IChained? Inner => inner;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose()
    {
        Interlocked.Increment(ref disposals);
        log.Add("outer");
    }
}

/// <summary>Wrappers of a disposable Transient chain.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Tagged])]
public sealed class ChainHost(Lazy<IChained> lazy, Func<IChained> create)
{
    public Lazy<IChained> Lazy => lazy;

    public Func<IChained> Create => create;
}

/// <summary>A Transient that implements only <see cref="IAsyncDisposable"/>.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [TagNames.Tagged])]
public sealed class AsyncOnlyHandle : IAsyncDisposable
{
    private int disposals;

    public int Disposals => Volatile.Read(ref disposals);

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref disposals);
        return ValueTask.CompletedTask;
    }
}

[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Tagged])]
public sealed class AsyncOnlyHost(Func<AsyncOnlyHandle> create)
{
    public Func<AsyncOnlyHandle> Create => create;
}

public interface ILeveled : IChained
{
    int Level { get; }
}

/// <summary>A disposable Transient with a chain that a Func with arguments builds.</summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ILeveled)], Decorators = [typeof(LeveledOuter), typeof(LeveledMiddle)], Tags = [TagNames.Tagged])]
public sealed class LeveledService(int level) : ILeveled, IDisposable
{
    private int disposals;

    public int Level => level;

    public IChained? Inner => null;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose() => Interlocked.Increment(ref disposals);
}

public sealed class LeveledMiddle(ILeveled inner) : ILeveled, IDisposable
{
    private int disposals;

    public int Level => inner.Level;

    public IChained? Inner => inner;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose() => Interlocked.Increment(ref disposals);
}

public sealed class LeveledOuter(ILeveled inner) : ILeveled, IDisposable
{
    private int disposals;

    public int Level => inner.Level;

    public IChained? Inner => inner;

    public int Disposals => Volatile.Read(ref disposals);

    public void Dispose() => Interlocked.Increment(ref disposals);
}

[IocRegister(ServiceLifetime.Scoped, Tags = [TagNames.Tagged])]
public sealed class LeveledHost(Func<int, ILeveled> create)
{
    public Func<int, ILeveled> Create => create;
}

public interface ITagStore;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ITagStore)], Key = "a")]
public sealed class PlainTagStore : ITagStore;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ITagStore)], Key = "b", Tags = [TagNames.Tagged])]
public sealed class TaggedTagStore : ITagStore;

/// <summary>The same key as <see cref="PlainTagStore"/>: a dictionary cannot have both.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ITagStore)], Key = "a", Tags = [TagNames.Duplicate])]
public sealed class DuplicateTagStore : ITagStore;

/// <summary>A dictionary and a collection of pairs whose content the tags of the call decide.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class TagStoreHost(IReadOnlyDictionary<string, ITagStore> byKey, IEnumerable<KeyValuePair<string, ITagStore>> pairs)
{
    public IReadOnlyDictionary<string, ITagStore> ByKey => byKey;

    public IEnumerable<KeyValuePair<string, ITagStore>> Pairs => pairs;
}

public interface ISlot<T>;

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ISlot<>)])]
public sealed class Slot<T> : ISlot<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISlot<>)], Key = "slot")]
public sealed class KeyedSlot<T> : ISlot<T>;

/// <summary>A concrete registration with the key of the derived registration of <see cref="KeyedSlot{T}"/>: it wins in a dictionary.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISlot<int>)], Key = "slot", Tags = [TagNames.Suppressor])]
public sealed class IntSlot : ISlot<int>;

[IocRegister(ServiceLifetime.Transient)]
public sealed class SlotHost(IReadOnlyDictionary<string, ISlot<int>> byKey, IEnumerable<KeyValuePair<string, ISlot<int>>> pairs)
{
    public IReadOnlyDictionary<string, ISlot<int>> ByKey => byKey;

    public IEnumerable<KeyValuePair<string, ISlot<int>>> Pairs => pairs;
}

/// <summary>
/// An ordinary container that includes two tags: it has the definitions without tags, and the ones with
/// <see cref="TagNames.Other"/> or <see cref="TagNames.Consumer"/> (Analysis.Model.spec, "Tags").
/// </summary>
[IocContainer(IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.None, IncludeTags = [TagNames.Other, TagNames.Consumer])]
public partial class TaggedContainer;
