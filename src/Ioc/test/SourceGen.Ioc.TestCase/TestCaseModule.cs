using System.Collections.Concurrent;
using SourceGen.Ioc;
using SourceGen.Ioc.TestCase;

// Only this attribute asks for the type (see ModuleLocator)
[assembly: IocDiscover(typeof(Lazy<IModuleSecret>))]

namespace SourceGen.Ioc.TestCase;

/// <summary>
/// The module that the NativeAOT tests import. Its implementation types are internal, so the composition root in
/// <c>SourceGen.Ioc.TestAot</c> creates them with the entries of the module (Module.Output.spec, "Entries").
/// </summary>
[IocModule]
public partial class TestCaseModule;

/// <summary>
/// Each registration of the module has the tag, so the ordinary containers of the composition root do not include it.
/// The service collection extension includes it when the test gives the tag, and an ExplicitOnly container includes all
/// registrations that it imports.
/// </summary>
public static class ModuleTags
{
    public const string Module = "module";

    /// <summary>
    /// A concrete registration that suppresses a derived registration with <see cref="Module"/>. A composition root
    /// has the derived registration when it has not this tag.
    /// </summary>
    public const string Suppressor = "module-suppressor";
}

/// <summary>Records the creations and the disposals of one root. It is a Singleton, so each root has its own.</summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
public sealed class ModuleJournal
{
    private readonly ConcurrentQueue<string> created = new();
    private readonly ConcurrentQueue<string> disposed = new();
    private volatile Exception? asyncFailure;

    /// <summary>Gets the names of the created instances that record their creation.</summary>
    public IReadOnlyList<string> Created => [.. created];

    /// <summary>Gets the names of the disposed instances, in the order of disposal.</summary>
    public IReadOnlyList<string> Disposed => [.. disposed];

    /// <summary>Gets the gate that <c>FragilePendingDisposable</c> waits for in its disposal.</summary>
    public TaskCompletionSource DisposalGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets the gate that the creation of each service of <c>IModulePendingTasks</c> waits for.</summary>
    public TaskCompletionSource CreationGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void OnCreated(string name) => created.Enqueue(name);

    public void OnDisposed(string name) => disposed.Enqueue(name);

    /// <summary>
    /// Gets or sets the exception that the asynchronous injection methods of the fragile services throw. An asynchronous
    /// method can continue on another thread, so the switch is on the root and not on the thread.
    /// </summary>
    public Exception? AsyncFailure
    {
        get => asyncFailure;
        set => asyncFailure = value;
    }

    internal void ThrowIfAsyncFailure()
    {
        if(asyncFailure is { } failure)
        {
            throw failure;
        }
    }
}

/// <summary>A required dependency of the module that only the composition root registers.</summary>
public interface IHostClock;

/// <summary>An optional dependency of the module that the module does not register.</summary>
public interface IHostExtra;
