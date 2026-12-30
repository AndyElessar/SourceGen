namespace SourceGen.Ioc.TestCase;

// The open registrations that a module that imports this one closes with its own internal types (Module.Output.spec,
// "Closing entry"). That module can write each type of the derived registrations: the implementation types, the
// decorators and the types of the dependencies are public here. Its closing entries and decorator entries call the
// generic entries of this module. Only those entries can call an internal injection method. The open registrations
// with internal types are in HiddenExtensibleServices.cs.

/// <summary>The keys of the open registrations that another module closes.</summary>
public static class ModuleKit
{
    public const string Single = "single";

    public const string Transient = "transient";

    public const string Async = "async";

    public const string Main = "main";
}

/// <summary>
/// The text of a service. A test cannot write a closed type with an internal type argument of another module, so it
/// reads the text through this interface.
/// </summary>
public interface IModuleText
{
    /// <summary>Gets the name of the closed type and the values that the instance received.</summary>
    string Describe();
}

/// <summary>A service of open registrations with each lifetime, with and without a key.</summary>
public interface IModuleTray<T> : IModuleText;

/// <summary>
/// Optional dependencies of each kind: a parameter with a default value, the type parameter itself, and a property that
/// keeps its initializer. The internal injection method has a required dependency.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleTray<>)], Tags = [ModuleTags.Module])]
public sealed class ModuleTray<T>(ModuleJournal journal, IHostLog<T>? log = null, int retries = 3, T? seed = default) : IModuleTray<T>, IDisposable
{
    private IHostClock? clock;

    [IocInject]
    public IHostExtra MemberExtra { get; set; } = ModuleObjects.DefaultExtra;

    [IocInject]
    internal void SetClock(IHostClock value) => clock = value;

    /// <inheritdoc/>
    public string Describe()
        => $"tray<{ModuleGenerics.Name<T>()}>[{ModuleDecorated.NameOf(log)},{retries},{seed?.ToString() ?? "null"},{ModuleDecorated.NameOf(MemberExtra)},{ModuleDecorated.NameOf(clock)}]";

    /// <inheritdoc/>
    public void Dispose() => journal.OnDisposed($"tray<{ModuleGenerics.Name<T>()}>");
}

// The attributes are not in the order of the keys
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleTray<>)], Key = ModuleKit.Transient, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleTray<>)], Key = ModuleKit.Single, Tags = [ModuleTags.Module])]
public sealed class KeyedTray<T>([ServiceKey] string key, IHostLog<T>? log = null) : IModuleTray<T>
{
    /// <inheritdoc/>
    public string Describe() => $"keyed-tray<{ModuleGenerics.Name<T>()}>:{key}[{ModuleDecorated.NameOf(log)}]";
}

/// <summary>A service of generic factory methods.</summary>
public interface IModuleReel<T> : IModuleText;

/// <summary>Its service type does not show that it is disposable: the owner decides at run time.</summary>
internal sealed class ModuleReel<T>(ModuleJournal journal, string name, string received) : IModuleReel<T>, IDisposable
{
    public string Describe() => $"{Name}[{received}]";

    public void Dispose() => journal.OnDisposed(Name);

    private string Name => $"{name}<{ModuleGenerics.Name<T>()}>";
}

/// <summary>
/// Generic factory methods. The instance type of each one is its public return type, so another module can write
/// each type of a derived registration.
/// </summary>
public static class ModuleReels
{
    /// <summary>Creates a reel. Its dependency closes another open registration with the same type argument.</summary>
    [IocFactory(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
    public static IModuleReel<T> Create<T>(ModuleJournal journal, IModuleTray<T> tray, IHostLog<T>? log = null)
        => new ModuleReel<T>(journal, "reel", $"{tray.Describe()},{ModuleDecorated.NameOf(log)}");

    /// <summary>Creates a reel asynchronously.</summary>
    [IocFactory(ServiceLifetime.Singleton, Key = ModuleKit.Async, Tags = [ModuleTags.Module])]
    public static async Task<IModuleReel<T>> CreateAsync<T>(ModuleJournal journal, [ServiceKey] string key, IHostLog<T>? log = null)
    {
        await Task.Yield();
        return new ModuleReel<T>(journal, "async-reel", $"{key},{ModuleDecorated.NameOf(log)}");
    }
}

/// <summary>A service of an asynchronous open registration.</summary>
public interface IModuleKiln<T> : IModuleText;

/// <summary>
/// An open registration with an asynchronous injection method: its generic entry returns a task. The method fails while
/// <see cref="ModuleJournal.AsyncFailure"/> has an exception. The entry then awaits <c>DisposeAsync</c>, which records
/// the disposal only after a delay.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleKiln<>)], Tags = [ModuleTags.Module])]
public sealed class ModuleKiln<T>(ModuleJournal journal) : IModuleKiln<T>, IAsyncDisposable
{
    private string state = "not ready";

    [IocInject]
    internal async Task InitAsync(IModuleTray<T> tray, IHostLog<T>? log = null)
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
        state = $"{tray.Describe()},{ModuleDecorated.NameOf(log)}";
    }

    /// <inheritdoc/>
    public string Describe() => $"kiln<{ModuleGenerics.Name<T>()}>[{state}]";

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed($"kiln<{ModuleGenerics.Name<T>()}>");
    }
}

/// <summary>A service of open registrations with synchronous decorator chains.</summary>
public interface IModuleHose<T> : IModuleText;

/// <summary>
/// A Scoped chain, and a Singleton chain for a key. The array of the first one has generic decorators, a closed
/// decorator, and a decorator with a constraint.
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleHose<>)],
    Key = ModuleKit.Main,
    Decorators = [typeof(HoseGuard<>)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleHose<>)],
    Decorators = [typeof(HoseGuard<>), typeof(Int32HoseAudit), typeof(HoseGauge<>), typeof(HoseClamp<>)],
    Tags = [ModuleTags.Module])]
public sealed class ModuleHose<T> : IModuleHose<T>, IDisposable
{
    private readonly ModuleJournal journal;

    public ModuleHose(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(Describe());
    }

    /// <inheritdoc/>
    public string Describe() => $"hose<{ModuleGenerics.Name<T>()}>";

    /// <inheritdoc/>
    public void Dispose() => journal.OnDisposed(Describe());
}

// The declarations of the layers are not in the order of the array, and the array is not in the order of the names

/// <summary>The layer next to the instance. It implements only <see cref="IAsyncDisposable"/>: the record is before the first await.</summary>
public sealed class HoseClamp<Q>(IModuleHose<Q> inner, ModuleJournal journal) : IModuleHose<Q>, IAsyncDisposable
{
    /// <inheritdoc/>
    public string Describe() => $"clamp({inner.Describe()})";

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        journal.OnDisposed($"clamp<{ModuleGenerics.Name<Q>()}>");
        return default;
    }
}

/// <summary>A layer only of the closed types whose type argument is a value type.</summary>
public sealed class HoseGauge<Q>(IModuleHose<Q> inner) : IModuleHose<Q>
    where Q : struct
{
    /// <inheritdoc/>
    public string Describe() => $"gauge({inner.Describe()})";
}

/// <summary>A closed decorator of an open registration: it applies only to the closed form that has its service type.</summary>
public sealed class Int32HoseAudit(IModuleHose<int> inner) : IModuleHose<int>
{
    /// <inheritdoc/>
    public string Describe() => $"int-audit({inner.Describe()})";
}

/// <summary>
/// The outermost layer of the chains without a key and with a key. Its other dependencies have its type parameter: a
/// required one with a key, and an optional one that only the host supplies. Only the decorator entry of this module
/// calls the internal injection method, which fails while <see cref="ModuleFailure.IsOn"/> is set on the thread.
/// </summary>
public sealed class HoseGuard<Q>(
    ModuleJournal journal,
    IModuleHose<Q> inner,
    [IocInject(Key = ModuleKit.Single)] IModuleTray<Q> tray,
    [ServiceKey] string key = "no key",
    IHostLog<Q>? log = null) : IModuleHose<Q>, IDisposable
{
    private IHostClock? clock;

    [IocInject]
    internal void Initialize(IHostClock value)
    {
        ModuleFailure.ThrowIfOn();
        clock = value;
    }

    /// <inheritdoc/>
    public string Describe()
        => $"guard:{key}[{tray.Describe()},{ModuleDecorated.NameOf(log)},{ModuleDecorated.NameOf(clock)}]({inner.Describe()})";

    /// <inheritdoc/>
    public void Dispose() => journal.OnDisposed($"guard<{ModuleGenerics.Name<Q>()}>:{key}");
}

/// <summary>A service of an open registration with asynchronous generic decorators.</summary>
public interface IModuleWick<T> : IModuleText;

[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleWick<>)],
    Decorators = [typeof(WickSeal<>), typeof(WickWarm<>)],
    Tags = [ModuleTags.Module])]
public sealed class ModuleWick<T> : IModuleWick<T>, IDisposable
{
    private readonly ModuleJournal journal;

    public ModuleWick(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(Describe());
    }

    /// <inheritdoc/>
    public string Describe() => $"wick<{ModuleGenerics.Name<T>()}>";

    /// <inheritdoc/>
    public void Dispose() => journal.OnDisposed(Describe());
}

/// <summary>
/// A generic layer with an asynchronous injection method: its generic decorator entry returns a task. The method has
/// an optional dependency that only the host supplies. The disposal records itself only after a delay.
/// </summary>
public sealed class WickWarm<Q>(IModuleWick<Q> inner, ModuleJournal journal) : IModuleWick<Q>, IAsyncDisposable
{
    private string state = "not ready";

    [IocInject]
    internal async Task WarmAsync(IModuleTray<Q> tray, IHostLog<Q>? log = null)
    {
        await Task.Yield();
        state = $"{tray.Describe()},{ModuleDecorated.NameOf(log)}";
    }

    /// <inheritdoc/>
    public string Describe() => $"warm[{state}]({inner.Describe()})";

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed($"warm<{ModuleGenerics.Name<Q>()}>");
    }
}

/// <summary>
/// The outermost layer. Its asynchronous injection method fails while <see cref="ModuleJournal.AsyncFailure"/> has an
/// exception. The decorator entry then awaits <c>DisposeAsync</c>, which records the disposal only after a delay.
/// </summary>
public sealed class WickSeal<Q>(IModuleWick<Q> inner, ModuleJournal journal, [ServiceKey] string key = "no key") : IModuleWick<Q>, IDisposable, IAsyncDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
    }

    /// <inheritdoc/>
    public string Describe() => $"seal:{key}({inner.Describe()})";

    /// <inheritdoc/>
    public void Dispose() => journal.OnDisposed($"seal<{ModuleGenerics.Name<Q>()}>.{nameof(Dispose)}");

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed($"seal<{ModuleGenerics.Name<Q>()}>.{nameof(DisposeAsync)}");
    }
}

/// <summary>
/// A service type that this module, a module that imports it, and the composition root register. The order of a
/// collection does not depend on the assembly of a registration (Analysis.Model.spec, "Ordering").
/// </summary>
public interface IModuleBadge
{
    string Name { get; }
}

// The declarations are not in the order of the names
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)], Tags = [ModuleTags.Module])]
internal sealed class OmegaBadge : IModuleBadge
{
    public string Name => "omega";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)], Tags = [ModuleTags.Module])]
internal sealed class AlphaBadge : IModuleBadge
{
    public string Name => "alpha";
}
