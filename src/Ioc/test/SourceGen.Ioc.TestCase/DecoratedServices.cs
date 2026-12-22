namespace SourceGen.Ioc.TestCase;

// The decorators of the module (Module.Output.spec, "Decorator entry"). The decorators and the implementation types are
// internal, so the composition root builds each chain with the entries. Each layer puts its name around the text of
// its inner object: the text shows the order of the layers and what each layer received.

/// <summary>The keys and the types that the tests of the decorator chains use.</summary>
public static class ModuleDecorated
{
    public const string Scoped = "scoped";

    /// <summary>Gets an internal service type with a decorator chain, for a request by <see cref="Type"/>.</summary>
    public static Type Duct => typeof(IModuleDuct);

    /// <summary>Gets the text of <paramref name="service"/> when it is a duct.</summary>
    public static string? DescribeDuct(object? service) => (service as IModuleDuct)?.Describe();

    internal static string NameOf(object? value) => value?.GetType().Name ?? "null";
}

/// <summary>A public service type with decorator chains: one chain without a key, and one for each key.</summary>
public interface IModuleChannel
{
    public const string East = "east";

    public const string West = "west";

    /// <summary>Gets the names of the layers from the outermost one, with the values that each one received.</summary>
    string Describe();
}

/// <summary>A Scoped chain. Each layer and the instance need disposal.</summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleChannel)],
    Decorators = [typeof(ChannelGuard), typeof(ChannelAudit), typeof(ChannelCache)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleChannel(ModuleJournal journal) : IModuleChannel, IDisposable
{
    public string Describe() => "channel";

    public void Dispose() => journal.OnDisposed(nameof(ModuleChannel));
}

// The declarations of the layers are not in the order of the array, and the array is not in the order of the names:
// only the order of the array gives the expected text

/// <summary>It has the two kinds of disposal: <c>DisposeAsync</c> of the owner prefers <see cref="IAsyncDisposable"/>.</summary>
internal sealed class ChannelCache(IModuleChannel inner, ModuleJournal journal) : IModuleChannel, IDisposable, IAsyncDisposable
{
    public string Describe() => $"cache({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(ChannelCache));

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed($"{nameof(ChannelCache)}.{nameof(DisposeAsync)}");
        return default;
    }
}

/// <summary>
/// The inner parameter is not the first one, and it has a default value: the composition root always supplies it. The
/// other dependencies are a required one, optional ones and injected members. It implements only <see cref="IAsyncDisposable"/>.
/// </summary>
internal sealed class ChannelAudit(ModuleJournal journal, IModuleChannel? inner = null, IHostExtra? extra = null) : IModuleChannel, IAsyncDisposable
{
    private IHostClock? clock;

    [IocInject]
    public IHostExtra MemberExtra { get; set; } = ModuleObjects.DefaultExtra;

    [IocInject]
    internal void SetClock(IHostClock value) => clock = value;

    public string Describe()
        => $"audit[{ModuleDecorated.NameOf(extra)},{ModuleDecorated.NameOf(MemberExtra)},{ModuleDecorated.NameOf(clock)}]({inner!.Describe()})";

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(ChannelAudit));
        return default;
    }
}

/// <summary>
/// A layer of a chain without a key and of the chains with a key. The decorator has one entry, and the composition root
/// passes the key of the decorated instance definition. Without a key, the parameter has its default value.
/// </summary>
internal sealed class ChannelGuard(ModuleJournal journal, IModuleChannel inner, [ServiceKey] string key = "no key") : IModuleChannel, IDisposable
{
    public string Describe() => $"guard:{key}({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(ChannelGuard));
}

/// <summary>An internal service type that a layer depends on, with the key of the decorated instance definition.</summary>
internal interface IChannelMark
{
    string Name { get; }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IChannelMark)], Key = IModuleChannel.East, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IChannelMark)], Key = IModuleChannel.West, Tags = [ModuleTags.Module])]
internal sealed class ChannelMark([ServiceKey] string key) : IChannelMark
{
    public string Name => $"mark-{key}";
}

/// <summary>A Singleton chain for each key. Only the outermost layer needs disposal.</summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleChannel)],
    Key = IModuleChannel.West,
    Decorators = [typeof(ChannelGuard), typeof(ChannelLabel)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleChannel)],
    Key = IModuleChannel.East,
    Decorators = [typeof(ChannelGuard), typeof(ChannelLabel)],
    Tags = [ModuleTags.Module])]
internal sealed class KeyedChannel([ServiceKey] string key) : IModuleChannel
{
    public string Describe() => $"channel:{key}";
}

/// <summary>A required <c>[ServiceKey]</c> parameter, and a dependency with the key of the decorated instance definition.</summary>
internal sealed class ChannelLabel(
    IModuleChannel inner,
    [ServiceKey] string key,
    [IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] IChannelMark mark) : IModuleChannel
{
    public string Describe() => $"label:{key}:{mark.Name}({inner.Describe()})";
}

public interface IModuleInlet
{
    string Describe();

    /// <summary>Gets the instance of the implementation type.</summary>
    object Core { get; }
}

public interface IModuleOutlet
{
    string Describe();

    object Core { get; }
}

/// <summary>Two service types. Each decorator has an inner parameter for one of them, so each chain has one layer.</summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleInlet), typeof(IModuleOutlet)],
    Decorators = [typeof(OutletCap), typeof(InletCap)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleValve : IModuleInlet, IModuleOutlet
{
    public string Describe() => "valve";

    public object Core => this;
}

internal sealed class InletCap(IModuleInlet inner) : IModuleInlet
{
    public string Describe() => $"inlet-cap({inner.Describe()})";

    public object Core => inner.Core;
}

internal sealed class OutletCap(IModuleOutlet inner) : IModuleOutlet
{
    public string Describe() => $"outlet-cap({inner.Describe()})";

    public object Core => inner.Core;
}

public interface IModuleValveReport
{
    /// <summary>Gets a value indicating whether a request for the implementation type gives the instance without a layer.</summary>
    bool ImplementationTypeIsTheCore { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleValveReport)], Tags = [ModuleTags.Module])]
internal sealed class ModuleValveReport(ModuleValve valve, IModuleInlet inlet, IModuleOutlet outlet) : IModuleValveReport
{
    public bool ImplementationTypeIsTheCore => ReferenceEquals(valve, inlet.Core) && ReferenceEquals(valve, outlet.Core);
}

/// <summary>A Transient chain that a <c>Func</c> builds from an argument of its caller.</summary>
public interface IModuleStamp
{
    string Describe();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleStamp)], Decorators = [typeof(StampFrame), typeof(StampInk)], Tags = [ModuleTags.Module])]
internal sealed class ModuleStamp(string text) : IModuleStamp
{
    public string Describe() => $"stamp:{text}";
}

internal sealed class StampInk(IModuleStamp inner) : IModuleStamp
{
    public string Describe() => $"ink({inner.Describe()})";
}

internal sealed class StampFrame(IModuleStamp inner, IHostClock clock) : IModuleStamp
{
    public string Describe() => $"frame:{ModuleDecorated.NameOf(clock)}({inner.Describe()})";
}

/// <summary>A Transient chain without an argument of a caller: each request creates a new instance and a new chain.</summary>
public interface IModuleNote
{
    string Describe();

    object Core { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleNote)], Decorators = [typeof(NoteMargin)], Tags = [ModuleTags.Module])]
internal sealed class ModuleNote : IModuleNote
{
    public string Describe() => "note";

    public object Core => this;
}

internal sealed class NoteMargin(IModuleNote inner) : IModuleNote
{
    public string Describe() => $"margin({inner.Describe()})";

    public object Core => inner.Core;
}

/// <summary>
/// A chain whose creation fails while <see cref="ModuleFailure.IsOn"/> is set on the thread: in the constructor of the
/// outermost layer for one key, and in its injection method for the other key.
/// </summary>
public interface IModuleStack
{
    public const string Constructor = "constructor";

    public const string Method = "method";

    string Describe();
}

[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleStack)],
    Key = IModuleStack.Constructor,
    Decorators = [typeof(StackThrowingTop), typeof(StackMiddle), typeof(StackBottom)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleStack)],
    Key = IModuleStack.Method,
    Decorators = [typeof(StackFragileTop), typeof(StackMiddle), typeof(StackBottom)],
    Tags = [ModuleTags.Module])]
internal sealed class StackBase : IModuleStack, IDisposable
{
    private readonly ModuleJournal journal;

    public StackBase(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(nameof(StackBase));
    }

    public string Describe() => "base";

    public void Dispose() => journal.OnDisposed(nameof(StackBase));
}

/// <summary>A synchronous owner starts the disposal of a layer that has only <c>DisposeAsync</c>. The record is before the first await.</summary>
internal sealed class StackBottom(IModuleStack inner, ModuleJournal journal) : IModuleStack, IAsyncDisposable
{
    public string Describe() => $"bottom({inner.Describe()})";

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(StackBottom));
        return default;
    }
}

internal sealed class StackMiddle(IModuleStack inner, ModuleJournal journal) : IModuleStack, IDisposable
{
    public string Describe() => $"middle({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(StackMiddle));
}

/// <summary>The constructor throws, so no object of this layer exists.</summary>
internal sealed class StackThrowingTop : IModuleStack, IDisposable
{
    private readonly IModuleStack inner;
    private readonly ModuleJournal journal;

    public StackThrowingTop(IModuleStack inner, ModuleJournal journal)
    {
        ModuleFailure.ThrowIfOn();
        this.inner = inner;
        this.journal = journal;
    }

    public string Describe() => $"top({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(StackThrowingTop));
}

/// <summary>The injection method throws after <c>new</c>: the decorator entry disposes the layer.</summary>
internal sealed class StackFragileTop(IModuleStack inner, ModuleJournal journal) : IModuleStack, IDisposable
{
    [IocInject]
    internal void Initialize() => ModuleFailure.ThrowIfOn();

    public string Describe() => $"top({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(StackFragileTop));
}

/// <summary>
/// An internal service type with decorator chains. The composition root cannot write the type: it has each layer as an
/// <see cref="object"/>, and creates the wrapper types with the wrapper entries.
/// </summary>
internal interface IModuleDuct
{
    string Describe();
}

/// <summary>A Singleton chain. Only the middle layer needs disposal.</summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleDuct)],
    Decorators = [typeof(DuctCover), typeof(DuctFilter), typeof(DuctLining)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleDuct : IModuleDuct
{
    public string Describe() => "duct";
}

internal sealed class DuctLining(IModuleDuct inner) : IModuleDuct
{
    public string Describe() => $"lining({inner.Describe()})";
}

internal sealed class DuctFilter : IModuleDuct, IDisposable
{
    private readonly IModuleDuct inner;
    private readonly ModuleJournal journal;

    public DuctFilter(IModuleDuct inner, ModuleJournal journal)
    {
        this.inner = inner;
        this.journal = journal;
        journal.OnCreated(nameof(DuctFilter));
    }

    public string Describe() => $"filter({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(DuctFilter));
}

internal sealed class DuctCover(IModuleDuct inner) : IModuleDuct
{
    public string Describe() => $"cover({inner.Describe()})";
}

/// <summary>A Scoped chain. Only the outermost layer needs disposal.</summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleDuct)],
    Key = ModuleDecorated.Scoped,
    Decorators = [typeof(DuctSeal)],
    Tags = [ModuleTags.Module])]
internal sealed class ScopedDuct : IModuleDuct
{
    public string Describe() => "scoped-duct";
}

internal sealed class DuctSeal : IModuleDuct, IDisposable
{
    private readonly IModuleDuct inner;
    private readonly ModuleJournal journal;

    public DuctSeal(IModuleDuct inner, ModuleJournal journal)
    {
        this.inner = inner;
        this.journal = journal;
        journal.OnCreated(nameof(DuctSeal));
    }

    public string Describe() => $"seal({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(DuctSeal));
}

/// <summary>The requests of the module for an internal service type with decorator chains.</summary>
public interface IModuleDucts
{
    string Duct { get; }

    /// <summary>Gets the names of the requests that give the same object as the request for one service.</summary>
    string HaveTheSameDuct { get; }

    /// <summary>Gets the text of each duct of the dictionary.</summary>
    string Dictionary { get; }

    object DuctOfFunc();

    object ScopedOfFunc();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleDucts)], Tags = [ModuleTags.Module])]
internal sealed class ModuleDucts(
    IModuleDuct duct,
    Lazy<IModuleDuct> lazy,
    Func<IModuleDuct> func,
    IEnumerable<IModuleDuct> all,
    IReadOnlyDictionary<string, IModuleDuct> dictionary,
    [IocInject(Key = ModuleDecorated.Scoped)] Lazy<IModuleDuct> lazyScoped,
    [IocInject(Key = ModuleDecorated.Scoped)] Func<IModuleDuct> funcScoped) : IModuleDucts
{
    public string Duct => duct.Describe();

    public string HaveTheSameDuct
    {
        get
        {
            (string Name, bool Same)[] requests =
            [
                ("lazy", ReferenceEquals(lazy.Value, duct)),
                ("func", ReferenceEquals(func(), duct)),
                ("collection", all.Count() == 1 && ReferenceEquals(all.First(), duct)),
                ("keyedLazy", ReferenceEquals(lazyScoped.Value, funcScoped())),
                ("dictionary", ReferenceEquals(dictionary[ModuleDecorated.Scoped], funcScoped())),
            ];
            return string.Join(",", requests.Where(static request => request.Same).Select(static request => request.Name));
        }
    }

    public string Dictionary => string.Join(",", dictionary.Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));

    public object DuctOfFunc() => func();

    public object ScopedOfFunc() => funcScoped();
}

/// <summary>A public service type with the decorator chains of asynchronous instance definitions, one for each key.</summary>
public interface IModuleFlow
{
    public const string AsyncLayer = "async-layer";

    public const string AsyncInstance = "async-instance";

    public const string Both = "both";

    public const string Fragile = "fragile";

    string Describe();
}

// The declarations of the flows are in the reverse of the order of the specification (name of the implementation
// type, then key): SlowFlow before QuickFlow, and in each class the later key first
/// <summary>An asynchronous instance: with a synchronous layer for one key, and with the two kinds of layers for the other key.</summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleFlow)],
    Key = IModuleFlow.Both,
    Decorators = [typeof(FlowTap), typeof(FlowWarm)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleFlow)],
    Key = IModuleFlow.AsyncInstance,
    Decorators = [typeof(FlowTap)],
    Tags = [ModuleTags.Module])]
internal sealed class SlowFlow(ModuleJournal journal) : IModuleFlow, IDisposable
{
    private bool ready;

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        ready = true;
    }

    public string Describe() => $"slow:{ready}";

    public void Dispose() => journal.OnDisposed(nameof(SlowFlow));
}

/// <summary>A synchronous instance: only a layer makes each of its instance definitions asynchronous.</summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleFlow)],
    Key = IModuleFlow.Fragile,
    Decorators = [typeof(FlowFragile), typeof(FlowDrain)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleFlow)],
    Key = IModuleFlow.AsyncLayer,
    Decorators = [typeof(FlowWarm)],
    Tags = [ModuleTags.Module])]
internal sealed class QuickFlow : IModuleFlow, IDisposable
{
    private readonly ModuleJournal journal;

    public QuickFlow(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(nameof(QuickFlow));
    }

    public string Describe() => "quick";

    public void Dispose() => journal.OnDisposed(nameof(QuickFlow));
}

/// <summary>A layer with an asynchronous injection method: the decorator entry returns a task.</summary>
internal sealed class FlowWarm(IModuleFlow inner, ModuleJournal journal, IHostExtra? extra = null) : IModuleFlow, IAsyncDisposable
{
    private bool ready;

    [IocInject]
    internal async Task WarmAsync(IHostClock clock)
    {
        await Task.Yield();
        ready = clock is not null;
    }

    public string Describe() => $"warm:{ready}:{ModuleDecorated.NameOf(extra)}({inner.Describe()})";

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(FlowWarm));
        return default;
    }
}

internal sealed class FlowTap(IModuleFlow inner, ModuleJournal journal, [ServiceKey] string key) : IModuleFlow, IDisposable
{
    public string Describe() => $"tap:{key}({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(FlowTap));
}

/// <summary>
/// Its asynchronous injection method fails while <see cref="ModuleJournal.AsyncFailure"/> has an exception. The
/// decorator entry then awaits <c>DisposeAsync</c>, which records the disposal only after a delay.
/// </summary>
internal sealed class FlowFragile(IModuleFlow inner, ModuleJournal journal) : IModuleFlow, IDisposable, IAsyncDisposable
{
    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        journal.ThrowIfAsyncFailure();
    }

    public string Describe() => $"fragile({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"{nameof(FlowFragile)}.{nameof(Dispose)}");

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed($"{nameof(FlowFragile)}.{nameof(DisposeAsync)}");
    }
}

/// <summary>The layer under the fragile one. The chain of the composition root disposes it, and waits for the disposal.</summary>
internal sealed class FlowDrain(IModuleFlow inner, ModuleJournal journal) : IModuleFlow, IAsyncDisposable
{
    public string Describe() => $"drain({inner.Describe()})";

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50);
        journal.OnDisposed(nameof(FlowDrain));
    }
}

/// <summary>
/// An internal service type of asynchronous instance definitions with a decorator chain. The outermost layer needs no
/// disposal, and the instance does: the disposal of a container keeps the task of the service type.
/// </summary>
internal interface IModuleRelay
{
    string Describe();
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRelay)], Decorators = [typeof(RelayShield)], Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleRelay)],
    Key = ModuleDecorated.Scoped,
    Decorators = [typeof(RelayShield)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleRelay : IModuleRelay, IDisposable
{
    private readonly ModuleJournal journal;
    private bool ready;

    public ModuleRelay(ModuleJournal journal)
    {
        this.journal = journal;
        journal.OnCreated(nameof(ModuleRelay));
    }

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        ready = true;
    }

    public string Describe() => $"relay:{ready}";

    public void Dispose() => journal.OnDisposed(nameof(ModuleRelay));
}

internal sealed class RelayShield(IModuleRelay inner) : IModuleRelay
{
    public string Describe() => $"shield({inner.Describe()})";
}

/// <summary>
/// The opposite of <see cref="IModuleRelay"/>: the outermost layer needs disposal, and the instance does not. The
/// disposal removes the task of the service type. Only the layer is asynchronous.
/// </summary>
internal interface IModuleBridge
{
    string Describe();
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBridge)], Decorators = [typeof(BridgeRail)], Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleBridge)],
    Key = ModuleDecorated.Scoped,
    Decorators = [typeof(BridgeRail)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleBridge : IModuleBridge
{
    public string Describe() => "bridge";
}

internal sealed class BridgeRail : IModuleBridge, IDisposable
{
    private readonly IModuleBridge inner;
    private readonly ModuleJournal journal;
    private bool ready;

    public BridgeRail(IModuleBridge inner, ModuleJournal journal)
    {
        this.inner = inner;
        this.journal = journal;
        journal.OnCreated(nameof(BridgeRail));
    }

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        ready = true;
    }

    public string Describe() => $"rail:{ready}({inner.Describe()})";

    public void Dispose() => journal.OnDisposed(nameof(BridgeRail));
}

/// <summary>An internal Transient with an asynchronous layer. A <c>Func</c> builds its chain from an argument of its caller.</summary>
internal interface IModuleSeal
{
    string Describe();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleSeal)], Decorators = [typeof(SealWax)], Tags = [ModuleTags.Module])]
internal sealed class ModuleSeal(ModuleArg arg) : IModuleSeal
{
    public string Describe() => $"seal:{arg.Label}";
}

internal sealed class SealWax(IModuleSeal inner) : IModuleSeal
{
    private bool ready;

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        ready = true;
    }

    public string Describe() => $"wax:{ready}({inner.Describe()})";
}

/// <summary>
/// The tasks of the internal service types with a decorator chain. The members return <see cref="Task"/>, because the
/// composition root cannot write the types. A test compares the references and awaits them.
/// </summary>
public interface IModuleDecoratedTasks
{
    Task Relay { get; }

    Task RelayOfLazy();

    Task RelayOfFunc();

    Task ScopedRelay { get; }

    Task ScopedRelayOfFunc();

    Task Bridge { get; }

    Task BridgeOfFunc();

    Task ScopedBridge { get; }

    Task ScopedBridgeOfLazy();

    Task ScopedBridgeOfFunc();

    /// <summary>Gets the text of the result of each task.</summary>
    Task<string> DescribeAsync();

    /// <summary>Gets the text of a chain that the <c>Func</c> builds from an argument of the caller.</summary>
    Task<string> SealAsync(string label);
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleDecoratedTasks)], Tags = [ModuleTags.Module])]
internal sealed class ModuleDecoratedTasks(
    Task<IModuleRelay> relay,
    Lazy<Task<IModuleRelay>> lazyRelay,
    Func<Task<IModuleRelay>> funcRelay,
    [IocInject(Key = ModuleDecorated.Scoped)] Task<IModuleRelay> scopedRelay,
    [IocInject(Key = ModuleDecorated.Scoped)] Func<Task<IModuleRelay>> funcScopedRelay,
    Task<IModuleBridge> bridge,
    Func<Task<IModuleBridge>> funcBridge,
    [IocInject(Key = ModuleDecorated.Scoped)] Task<IModuleBridge> scopedBridge,
    [IocInject(Key = ModuleDecorated.Scoped)] Lazy<Task<IModuleBridge>> lazyScopedBridge,
    [IocInject(Key = ModuleDecorated.Scoped)] Func<Task<IModuleBridge>> funcScopedBridge,
    Func<ModuleArg, Task<IModuleSeal>> seal) : IModuleDecoratedTasks
{
    public Task Relay => relay;

    public Task RelayOfLazy() => lazyRelay.Value;

    public Task RelayOfFunc() => funcRelay();

    public Task ScopedRelay => scopedRelay;

    public Task ScopedRelayOfFunc() => funcScopedRelay();

    public Task Bridge => bridge;

    public Task BridgeOfFunc() => funcBridge();

    public Task ScopedBridge => scopedBridge;

    public Task ScopedBridgeOfLazy() => lazyScopedBridge.Value;

    public Task ScopedBridgeOfFunc() => funcScopedBridge();

    public async Task<string> DescribeAsync()
        => $"{(await relay).Describe()},{(await scopedRelay).Describe()},{(await bridge).Describe()},{(await scopedBridge).Describe()}";

    public async Task<string> SealAsync(string label) => (await seal(new ModuleArg(label))).Describe();
}
