namespace SourceGen.Ioc.TestAot.Container;

/// <summary>A Transient service, for <c>Func&lt;T&gt;</c> and <c>Task&lt;T&gt;</c>.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class Job;

/// <summary>
/// <c>Lazy&lt;T&gt;</c>, <c>Func&lt;T&gt;</c> and <c>Task&lt;T&gt;</c> of a Singleton, a Scoped and a Transient service.
/// <see cref="IExternal"/> exists only in the fallback provider, so the site is optional for the containers without one.
/// </summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class WrapperHost(
    Lazy<IClock> clock,
    Lazy<Session> session,
    Func<Session> sessions,
    Func<Job> jobs,
    Task<IClock> clockTask,
    Func<Task<Job>> jobTasks,
    [IocInject(Key = "a")] Lazy<IStore> store,
    Lazy<IExternal>? external = null)
{
    public Lazy<IStore> Store => store;

    public Lazy<IClock> Clock => clock;

    public Lazy<Session> Session => session;

    public Func<Session> Sessions => sessions;

    public Func<Job> Jobs => jobs;

    public Task<IClock> ClockTask => clockTask;

    public Func<Task<Job>> JobTasks => jobTasks;

    public Lazy<IExternal>? External => external;
}

/// <summary>A Transient service whose <c>title</c> only the caller of a <c>Func&lt;string, Report&gt;</c> supplies.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class Report(string title, IClock clock)
{
    public string Title => title;

    public IClock Clock => clock;
}

/// <summary><c>Func&lt;A..., T&gt;</c>: the caller supplies the mapped constructor parameter.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class ReportHost(Func<string, Report> reports, Func<string, Task<Report>> reportTasks)
{
    public Func<string, Report> Reports => reports;

    public Func<string, Task<Report>> ReportTasks => reportTasks;
}

/// <summary><c>KeyValuePair&lt;TKey, T&gt;</c> with the key type of the registration, with <c>object</c>, and with an enum.</summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class PairHost(
    [IocInject(Key = "a")] KeyValuePair<string, IStore> store,
    [IocInject(Key = "a")] KeyValuePair<object, Lazy<IStore>> lazy,
    [IocInject(Key = StoreKind.Disk)] KeyValuePair<StoreKind, IStore> disk)
{
    public KeyValuePair<string, IStore> Store => store;

    public KeyValuePair<object, Lazy<IStore>> Lazy => lazy;

    public KeyValuePair<StoreKind, IStore> Disk => disk;
}

/// <summary>Collections of pairs and dictionaries: by key type, for all keys, and for one key.</summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class KeyedCollectionHost(
    IEnumerable<KeyValuePair<string, IStore>> strings,
    IReadOnlyDictionary<StoreKey, IStore> records,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IDictionary<object, Lazy<IStore>> all,
    [IocInject(Key = "a")] KeyValuePair<string, IStore>[] onlyA)
{
    public IEnumerable<KeyValuePair<string, IStore>> Strings => strings;

    public IReadOnlyDictionary<StoreKey, IStore> Records => records;

    public IDictionary<object, Lazy<IStore>> All => all;

    public KeyValuePair<string, IStore>[] OnlyA => onlyA;
}

/// <summary>Collections whose element is a wrapper of the service. They do not merge with the fallback provider.</summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class PluginWrapperHost(IEnumerable<Lazy<IPlugin>> lazy, Func<IPlugin>[] funcs, IReadOnlyList<Task<IPlugin>> tasks, IEnumerable<Task<IPlugin>> allTasks)
{
    public IEnumerable<Task<IPlugin>> AllTasks => allTasks;

    public IEnumerable<Lazy<IPlugin>> Lazy => lazy;

    public Func<IPlugin>[] Funcs => funcs;

    public IReadOnlyList<Task<IPlugin>> Tasks => tasks;
}

/// <summary>A Singleton whose constructor throws one time on this thread when the test asks for it.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class FlakyService
{
    [ThreadStatic]
    public static bool FailNextCreation;

    public FlakyService()
    {
        if(FailNextCreation)
        {
            FailNextCreation = false;
            throw new InvalidOperationException("The first creation fails.");
        }
    }
}

/// <summary>Holds the cached <c>Lazy&lt;T&gt;</c> of a Singleton.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class FlakyHost(Lazy<FlakyService> flaky)
{
    public Lazy<FlakyService> Flaky => flaky;
}

/// <summary>Two Singletons that depend on each other through <c>Lazy&lt;T&gt;</c>: a deferred edge is not a cycle.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class LazyCycleFirst(Lazy<LazyCycleSecond> second)
{
    public Lazy<LazyCycleSecond> Second => second;
}

[IocRegister(ServiceLifetime.Singleton)]
public sealed class LazyCycleSecond(LazyCycleFirst first)
{
    public LazyCycleFirst First => first;
}

/// <summary>A value type that only the fallback provider (or the user of MS.DI) can register.</summary>
public readonly record struct Stamp(int Value);

/// <summary>
/// Optional wrappers of a value type that has no registration in the assembly. The value is the default value when the
/// fallback provider does not have the type (Container.Output.spec, "Behavior for each request").
/// </summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class ValueWrapperHost(
    Lazy<Stamp>? stamp = null,
    Func<Stamp>? stamps = null,
    Task<Stamp>? stampTask = null,
    [FromKeyedServices("stamp")] Lazy<Stamp>? keyed = null,
    Lazy<int?>? nullable = null)
{
    public Lazy<Stamp>? Stamp => stamp;

    public Func<Stamp>? Stamps => stamps;

    public Task<Stamp>? StampTask => stampTask;

    public Lazy<Stamp>? Keyed => keyed;

    public Lazy<int?>? Nullable => nullable;
}

/// <summary>A Scoped service that needs no disposal: the scope keeps the instance after its disposal.</summary>
[IocRegister(ServiceLifetime.Scoped)]
public sealed class Draft;

[IocRegister(ServiceLifetime.Scoped)]
public sealed class DraftHost(Lazy<Draft> lazy, Func<Draft> create)
{
    public Lazy<Draft> Lazy => lazy;

    public Func<Draft> Create => create;
}

public interface IOutline
{
    IOutline? Inner { get; }
}

/// <summary>A service type of <see cref="Outline"/> that no decorator applies to.</summary>
public interface IOutlineInfo;

/// <summary>A Singleton that needs no disposal, with a decorator that needs no disposal.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOutline), typeof(IOutlineInfo)], Decorators = [typeof(OutlineDecorator)])]
public sealed class Outline : IOutline, IOutlineInfo
{
    public IOutline? Inner => null;
}

public sealed class OutlineDecorator(IOutline inner) : IOutline
{
    public IOutline? Inner => inner;
}

[IocRegister(ServiceLifetime.Singleton)]
public sealed class OutlineHost(Func<IOutline> create)
{
    public Func<IOutline> Create => create;
}
