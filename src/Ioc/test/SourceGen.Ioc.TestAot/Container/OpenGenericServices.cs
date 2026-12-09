namespace SourceGen.Ioc.TestAot.Container;

/// <summary>A service of an open registration (Semantics.spec, "Open generics").</summary>
public interface IBin<T>
{
    Journal Journal { get; }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBin<>)])]
public sealed class Bin<T>(Journal journal) : IBin<T>
{
    public Journal Journal => journal;
}

/// <summary>A concrete registration of a closed form: it wins over the derived registration for a single service.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBin<string>)])]
public sealed class StringBin(Journal journal) : IBin<string>
{
    public Journal Journal => journal;
}

public interface IConveyor<T>
{
    IBin<T> Bin { get; }

    IClock Clock { get; }
}

/// <summary>An open registration whose dependency closes another open registration, with an injected member.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IConveyor<>)])]
public sealed class Conveyor<T>(IBin<T> bin) : IConveyor<T>
{
    public IBin<T> Bin => bin;

    [IocInject]
    public required IClock Clock { get; init; }
}

/// <summary>A keyed open registration and a concrete registration with the same key: the concrete one wins in a dictionary.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBin<>)], Key = BinKeys.Shared)]
public sealed class KeyedBin<T>(Journal journal) : IBin<T>
{
    public Journal Journal => journal;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBin<string>)], Key = BinKeys.Shared)]
public sealed class KeyedStringBin(Journal journal) : IBin<string>
{
    public Journal Journal => journal;
}

public static class BinKeys
{
    public const string Shared = "shared";
}

[IocRegister(ServiceLifetime.Transient)]
public sealed class BinDictionaryHost(IReadOnlyDictionary<string, IBin<string>> strings, IReadOnlyDictionary<string, IBin<int>> numbers)
{
    public IReadOnlyDictionary<string, IBin<string>> Strings => strings;

    public IReadOnlyDictionary<string, IBin<int>> Numbers => numbers;
}

/// <summary>A service of two open registrations whose constraints decide the candidate (Analysis.Model.spec, "Check of generic constraints").</summary>
public interface IShelf<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IShelf<>)])]
public sealed class ValueShelf<T> : IShelf<T> where T : struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IShelf<>)])]
public sealed class EntityShelf<T> : IShelf<T> where T : class, IClock;

[IocRegister(ServiceLifetime.Transient)]
public sealed class ShelfConsumer(IShelf<int> numbers, IShelf<SystemClock> clocks, IEnumerable<IShelf<string>> strings)
{
    public IShelf<int> Numbers => numbers;

    public IShelf<SystemClock> Clocks => clocks;

    /// <summary>Gets an empty collection: <see cref="string"/> fits no constraint.</summary>
    public IEnumerable<IShelf<string>> Strings => strings;
}

/// <summary>The dependencies of this type are the demands that close the open registrations.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class BinConsumer(IBin<int> numbers, IBin<string> strings, IEnumerable<IBin<string>> allStrings, Func<IConveyor<Guid>> conveyor)
{
    public IBin<int> Numbers => numbers;

    public IBin<string> Strings => strings;

    public IEnumerable<IBin<string>> AllStrings => allStrings;

    public Func<IConveyor<Guid>> Conveyor => conveyor;
}
