namespace SourceGen.Ioc.TestCase;

public interface IModuleRepository
{
    IHostClock Clock { get; }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRepository)], Tags = [ModuleTags.Module])]
internal sealed class ModuleRepository(ModuleJournal journal, IHostClock clock) : IModuleRepository, IDisposable
{
    public IHostClock Clock => clock;

    public void Dispose() => journal.OnDisposed(nameof(ModuleRepository));
}

public interface IModuleSession
{
    IModuleRepository Repository { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleSession)], Tags = [ModuleTags.Module])]
internal sealed class ModuleSession(ModuleJournal journal, IModuleRepository repository) : IModuleSession, IDisposable
{
    public IModuleRepository Repository => repository;

    public void Dispose() => journal.OnDisposed(nameof(ModuleSession));
}

/// <summary>An internal service type: the composition root passes it to the entry as an <see cref="object"/>.</summary>
internal interface IModuleSecret;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSecret)], Tags = [ModuleTags.Module])]
internal sealed class ModuleSecret : IModuleSecret;

public interface IModuleVault
{
    bool HasTheSameSecret { get; }
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleVault)], Tags = [ModuleTags.Module])]
internal sealed class ModuleVault(IModuleSecret secret, IModuleSecret? optional = null) : IModuleVault
{
    public bool HasTheSameSecret => secret is ModuleSecret && ReferenceEquals(secret, optional);
}

public interface IModuleResource
{
    IModuleSession Session { get; }
}

/// <summary>A Scoped service that implements only <see cref="IAsyncDisposable"/>.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleResource)], Tags = [ModuleTags.Module])]
internal sealed class ModuleResource(ModuleJournal journal, IModuleSession session) : IModuleResource, IAsyncDisposable
{
    public IModuleSession Session => session;

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(ModuleResource));
        return default;
    }
}

public interface IModuleStore
{
    string Key { get; }
}

/// <summary>One implementation type with two keys: the entry of each instance definition supplies its own key.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleStore)], Key = "a", Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleStore)], Key = "b", Tags = [ModuleTags.Module])]
internal sealed class ModuleStore([ServiceKey] string key) : IModuleStore
{
    public string Key => key;
}

public enum ModuleLevel
{
    Low,
    High,
}

/// <summary>The values that the optional dependencies and the injected members of the module received.</summary>
public interface IModuleReport
{
    IModuleRepository? Repository { get; }

    IHostExtra? Extra { get; }

    string Label { get; }

    int Retries { get; }

    ModuleLevel Level { get; }

    int? Limit { get; }

    IHostExtra MemberExtra { get; }

    IHostClock? Clock { get; }
}

/// <summary>
/// Optional dependencies. The entry gets a flag and a value for each one: without a value, it uses the default value of
/// the parameter, or keeps the initializer of the property (Module.Output.spec, "Construction entry").
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleReport)], Tags = [ModuleTags.Module])]
internal sealed class ModuleReport(
    IModuleRepository? repository = null,
    IHostExtra? extra = null,
    string label = "none",
    int retries = 3,
    ModuleLevel level = ModuleLevel.High,
    int? limit = null) : IModuleReport
{
    public IModuleRepository? Repository => repository;

    public IHostExtra? Extra => extra;

    public string Label => label;

    public int Retries => retries;

    public ModuleLevel Level => level;

    public int? Limit => limit;

    [IocInject]
    public IHostExtra MemberExtra { get; set; } = ModuleObjects.DefaultExtra;

    public IHostClock? Clock { get; private set; }

    /// <summary>An internal member: only the entry of the module can call it.</summary>
    [IocInject]
    internal void SetClock(IHostClock clock) => Clock = clock;
}

/// <summary>A service of a factory. Its type does not show that the object is disposable.</summary>
public interface IModuleHandle;

internal sealed class ModuleHandle(ModuleJournal journal) : IModuleHandle, IDisposable
{
    public void Dispose() => journal.OnDisposed(nameof(ModuleHandle));
}

/// <summary>The service of an instance registration. No output disposes it.</summary>
public sealed class ModuleConstant : IDisposable
{
    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

/// <summary>The static objects that the tests compare with the resolved ones.</summary>
public static class ModuleObjects
{
    public const string NullKey = "null";

    public const string NoTaskKey = "no-task";

    public static readonly IHostExtra DefaultExtra = new InitialExtra();

    public static ModuleConstant Constant => ModuleSources.Constant;

    private sealed class InitialExtra : IHostExtra;
}

/// <summary>Factory and instance registrations on an internal class: only the entries of the module can use it.</summary>
internal static class ModuleSources
{
    [IocInstance(Tags = [ModuleTags.Module])]
    internal static readonly ModuleConstant Constant = new();

    [IocFactory(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
    internal static IModuleHandle CreateHandle(ModuleJournal journal) => new ModuleHandle(journal);

    [IocFactory(ServiceLifetime.Transient, Key = ModuleObjects.NullKey, Tags = [ModuleTags.Module])]
    internal static IModuleHandle CreateNull() => null!;
}

/// <summary>A service whose injection method throws when <see cref="ModuleFailure.IsOn"/> is set on the thread.</summary>
public interface IModuleFragile
{
    public const string Disposable = "disposable";

    public const string AsyncDisposable = "async-disposable";

    public const string ThrowingDisposable = "throwing-disposable";

    public const string PendingDisposable = "pending-disposable";
}

public static class ModuleFailure
{
    [ThreadStatic]
    public static bool IsOn;

    internal static void ThrowIfOn()
    {
        if(IsOn)
        {
            throw new InvalidOperationException("The injection method failed.");
        }
    }
}

/// <summary>The entry disposes the instance when a step after <c>new</c> throws.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleFragile)], Key = IModuleFragile.Disposable, Tags = [ModuleTags.Module])]
internal sealed class FragileDisposable(ModuleJournal journal) : IModuleFragile, IDisposable
{
    [IocInject]
    public void Initialize(IHostClock clock) => ModuleFailure.ThrowIfOn();

    public void Dispose() => journal.OnDisposed(nameof(FragileDisposable));
}

/// <summary>A synchronous entry starts <c>DisposeAsync</c> of an instance that has no <c>Dispose</c>.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleFragile)], Key = IModuleFragile.AsyncDisposable, Tags = [ModuleTags.Module])]
internal sealed class FragileAsyncDisposable(ModuleJournal journal) : IModuleFragile, IAsyncDisposable
{
    [IocInject]
    public void Initialize(IHostClock clock) => ModuleFailure.ThrowIfOn();

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(FragileAsyncDisposable));
        return default;
    }
}

/// <summary>The disposal throws too. The entry loses that exception, and the caller gets the first one.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleFragile)], Key = IModuleFragile.ThrowingDisposable, Tags = [ModuleTags.Module])]
internal sealed class FragileThrowingDisposable(ModuleJournal journal) : IModuleFragile, IDisposable
{
    [IocInject]
    public void Initialize(IHostClock clock) => ModuleFailure.ThrowIfOn();

    public void Dispose()
    {
        journal.OnDisposed(nameof(FragileThrowingDisposable));
        throw new NotSupportedException("The disposal failed.");
    }
}

/// <summary>The disposal does not complete before the gate opens, and then it fails. A synchronous entry does not wait for it.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleFragile)], Key = IModuleFragile.PendingDisposable, Tags = [ModuleTags.Module])]
internal sealed class FragilePendingDisposable(ModuleJournal journal) : IModuleFragile, IAsyncDisposable
{
    [IocInject]
    public void Initialize(IHostClock clock) => ModuleFailure.ThrowIfOn();

    public async ValueTask DisposeAsync()
    {
        journal.OnDisposed(nameof(FragilePendingDisposable));
        await journal.DisposalGate.Task;
        throw new NotSupportedException("The disposal failed.");
    }
}
