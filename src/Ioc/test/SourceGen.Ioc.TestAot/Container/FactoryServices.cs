namespace SourceGen.Ioc.TestAot.Container;

/// <summary>
/// The service of a factory whose return type is an interface that is not disposable: the container tests the type of
/// the object when it disposes it (Analysis.Model.spec, "Disposal kind").
/// </summary>
public interface IFactoryHandle
{
    IClock Clock { get; }

    bool IsDisposed { get; }
}

public sealed class FactoryHandle(IClock clock) : IFactoryHandle, IDisposable
{
    public IClock Clock => clock;

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

/// <summary>The service of a generic factory method.</summary>
public interface IParcel<T>
{
    IClock Clock { get; }
}

public sealed class Parcel<T>(IClock clock) : IParcel<T>
{
    public IClock Clock => clock;
}

/// <summary>The service of a keyed Scoped factory: it receives the key and a Scoped dependency.</summary>
public sealed class FactoryNote(string key, Session session)
{
    public string Key => key;

    public Session Session => session;
}

/// <summary>The service of a factory that returns <see langword="null"/>.</summary>
public sealed class NullProduct;

/// <summary>Factory registrations (Annotations.spec, "Factory registration").</summary>
public static class AotFactories
{
    public const string NoteKey = "note";

    [IocFactory(ServiceLifetime.Singleton)]
    public static IFactoryHandle CreateHandle(IClock clock) => new FactoryHandle(clock);

    /// <summary>A generic factory method: each closed type of <see cref="IParcel{T}"/> is its own Singleton.</summary>
    [IocFactory(ServiceLifetime.Singleton)]
    public static IParcel<T> CreateParcel<T>(IClock clock)
        where T : notnull
        => new Parcel<T>(clock);

    [IocFactory(ServiceLifetime.Scoped, Key = NoteKey)]
    public static FactoryNote CreateNote([ServiceKey] string key, Session session) => new(key, session);

    [IocFactory(ServiceLifetime.Transient)]
    public static NullProduct CreateNull() => null!;

    public const string HandleKey = "handle";

    [IocFactory(ServiceLifetime.Transient)]
    public static ITransientHandle CreateTransientHandle() => new TransientHandle();

    [IocFactory(ServiceLifetime.Transient, Key = HandleKey)]
    public static ITransientHandle CreateKeyedTransientHandle() => new TransientHandle();
}

/// <summary>
/// The service of a Transient factory whose return type does not show that the object is disposable. A container does
/// not dispose it (a documented difference). MS.DI disposes it, also when a <c>Lazy</c> or a <c>Func</c> creates it.
/// </summary>
public interface ITransientHandle
{
    bool IsDisposed { get; }
}

public sealed class TransientHandle : ITransientHandle, IDisposable
{
    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

[IocRegister(ServiceLifetime.Transient)]
public sealed class TransientHandleHost(
    Lazy<ITransientHandle> lazy,
    Func<ITransientHandle> create,
    [FromKeyedServices(AotFactories.HandleKey)] KeyValuePair<string, ITransientHandle> pair,
    IReadOnlyDictionary<string, ITransientHandle> all)
{
    public KeyValuePair<string, ITransientHandle> Pair => pair;

    public IReadOnlyDictionary<string, ITransientHandle> All => all;

    public Lazy<ITransientHandle> Lazy => lazy;

    public Func<ITransientHandle> Create => create;
}
