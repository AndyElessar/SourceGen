namespace SourceGen.Ioc.TestCase;

// The generic decorators of the module (Module.Output.spec, "Decorator entry" and "Closing entry"). A generic
// decorator has a generic decorator entry, and the composition root gives the type arguments of the mapping
// (Analysis.Model.spec, "Mapping for a closed definition"). When the composition root cannot write a type argument, the
// module gives an entry for the closed decorator. Each layer puts its name around the text of its inner object.

/// <summary>A public service type whose open and concrete registrations have generic decorators.</summary>
public interface IModulePipe<T>
{
    /// <summary>Gets the names of the layers from the outermost one, with the values that each one received.</summary>
    string Describe();
}

/// <summary>
/// An open registration with a Scoped chain, and with a Singleton chain for a key. The array of the first one has
/// generic decorators, a closed decorator, and decorators with constraints.
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModulePipe<>)],
    Key = ModuleGenerics.Main,
    Decorators = [typeof(PipeGuard<>)],
    Tags = [ModuleTags.Module])]
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModulePipe<>)],
    Decorators = [typeof(PipeGuard<>), typeof(Int32PipeAudit), typeof(PipeGauge<>), typeof(PipeFresh<>), typeof(PipeTrace<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ModulePipe<T>(ModuleJournal journal) : IModulePipe<T>, IDisposable
{
    public string Describe() => $"pipe<{ModuleGenerics.Name<T>()}>";

    public void Dispose() => journal.OnDisposed(Describe());
}

// The declarations of the layers are not in the order of the array, and the array is not in the order of the names

/// <summary>
/// Its dependencies have the type parameter of the decorator in inaccessible types. The type entries and the wrapper
/// entries for them belong to the decorator, and they are generic.
/// </summary>
internal sealed class PipeTrace<Q>(
    IModulePipe<Q> inner,
    ModuleJournal journal,
    IHiddenTrace<Q> trace,
    Lazy<IHiddenTrace<Q>> lazy,
    Func<IHiddenTrace<Q>> func,
    IEnumerable<IHiddenTrace<Q>> all,
    IReadOnlyDictionary<string, IHiddenTrace<Q>> dictionary) : IModulePipe<Q>, IAsyncDisposable
{
    public string Describe()
    {
        (string Name, bool Same)[] requests =
        [
            ("lazy", ReferenceEquals(lazy.Value, trace)),
            ("func", ReferenceEquals(func(), trace)),
            ("collection", all.Count() == 1 && ReferenceEquals(all.First(), trace)),
        ];
        string same = string.Join(",", requests.Where(static request => request.Same).Select(static request => request.Name));
        string keyed = string.Join(",", dictionary.Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));
        return $"trace[{trace.Describe()},{same},{keyed}]({inner.Describe()})";
    }

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed($"trace<{ModuleGenerics.Name<Q>()}>");
        return default;
    }
}

/// <summary>The internal decorator has a constraint: the composition root reads it from the module info.</summary>
internal sealed class PipeFresh<Q>(IModulePipe<Q> inner) : IModulePipe<Q>
    where Q : class, new()
{
    public string Describe() => $"fresh({inner.Describe()})";
}

/// <summary>The public decorator has a constraint: the composition root reads it from the symbol.</summary>
public sealed class PipeGauge<Q>(IModulePipe<Q> inner) : IModulePipe<Q>
    where Q : struct
{
    /// <inheritdoc/>
    public string Describe() => $"gauge({inner.Describe()})";
}

/// <summary>A closed decorator of an open registration: it applies only to the closed form that has its service type.</summary>
internal sealed class Int32PipeAudit(IModulePipe<int> inner) : IModulePipe<int>
{
    public string Describe() => $"int-audit({inner.Describe()})";
}

/// <summary>
/// A layer of the chains without a key and with a key, of open and of concrete registrations. Its other dependencies
/// have its type parameter: a required one, and an optional one that only the host supplies.
/// </summary>
internal sealed class PipeGuard<Q>(
    ModuleJournal journal,
    IModulePipe<Q> inner,
    IModuleCrate<Q> crate,
    [ServiceKey] string key = "no key",
    IHostLog<Q>? log = null) : IModulePipe<Q>, IDisposable
{
    public string Describe() => $"guard:{key}[{crate.Describe()},{ModuleDecorated.NameOf(log)}]({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"guard<{ModuleGenerics.Name<Q>()}>");
}

/// <summary>A concrete registration with generic decorators. The mapping gives the type argument of each one.</summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModulePipe<long>)],
    Decorators = [typeof(PipeGuard<>), typeof(PipeFresh<>), typeof(PipeGauge<>)],
    Tags = [ModuleTags.Module])]
internal sealed class Int64Pipe : IModulePipe<long>
{
    public string Describe() => "long-pipe";
}

/// <summary>
/// A concrete registration whose mapping gives the generic decorators an internal type argument. The composition root
/// cannot call the generic decorator entries with it, so the module gives an entry for each closed decorator.
/// </summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModulePipe<ModuleDraft>)],
    Decorators = [typeof(PipeGuard<>), typeof(PipeFresh<>), typeof(PipeGauge<>)],
    Tags = [ModuleTags.Module])]
internal sealed class DraftPipe : IModulePipe<ModuleDraft>
{
    public string Describe() => "draft-pipe";
}

/// <summary>An internal service type of open registrations, with a generic decorator for the one without a key.</summary>
internal interface IHiddenTrace<T>
{
    string Describe();
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHiddenTrace<>)], Key = ModuleHost.Left, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHiddenTrace<>)], Decorators = [typeof(TraceMark<>)], Tags = [ModuleTags.Module])]
internal sealed class HiddenTrace<T> : IHiddenTrace<T>
{
    public string Describe() => $"trace<{ModuleGenerics.Name<T>()}>";
}

internal sealed class TraceMark<Q>(IHiddenTrace<Q> inner) : IHiddenTrace<Q>
{
    public string Describe() => $"mark({inner.Describe()})";
}

/// <summary>A public service type of an open registration with an asynchronous generic decorator.</summary>
public interface IModuleDrain<T>
{
    string Describe();
}

[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleDrain<>)],
    Decorators = [typeof(DrainTap<>), typeof(DrainWarm<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleDrain<T>(ModuleJournal journal) : IModuleDrain<T>, IDisposable
{
    public string Describe() => $"drain<{ModuleGenerics.Name<T>()}>";

    public void Dispose() => journal.OnDisposed(Describe());
}

/// <summary>A generic layer with an asynchronous injection method: its generic decorator entry returns a task.</summary>
internal sealed class DrainWarm<Q>(IModuleDrain<Q> inner, ModuleJournal journal) : IModuleDrain<Q>, IAsyncDisposable
{
    private string state = "not ready";

    [IocInject]
    internal async Task WarmAsync(IModuleCrate<Q> crate, IHostLog<Q>? log = null)
    {
        await Task.Yield();
        state = $"{crate.Describe()},{ModuleDecorated.NameOf(log)}";
    }

    public string Describe() => $"warm[{state}]({inner.Describe()})";

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed($"warm<{ModuleGenerics.Name<Q>()}>");
        return default;
    }
}

internal sealed class DrainTap<Q>(IModuleDrain<Q> inner, ModuleJournal journal) : IModuleDrain<Q>, IDisposable
{
    public string Describe() => $"tap({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"tap<{ModuleGenerics.Name<Q>()}>");
}

/// <summary>
/// The requests of the module for the chains with its internal type arguments. The module closes the open
/// registrations for them, and the closed decorators of each chain have their own entries.
/// </summary>
public interface IModulePipeReport
{
    /// <summary>Gets the text of the chain of the derived registration.</summary>
    string Pipe { get; }

    string Keyed { get; }

    /// <summary>Gets the text of the chain of the concrete registration: it wins over the derived one.</summary>
    string Draft { get; }

    /// <summary>Gets the text of each chain of the collection, in its order.</summary>
    string Drafts { get; }

    Task<string> DrainAsync();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModulePipeReport)], Tags = [ModuleTags.Module])]
internal sealed class ModulePipeReport(
    IModulePipe<ModuleDto> pipe,
    [IocInject(Key = ModuleGenerics.Main)] IModulePipe<ModuleDto> keyed,
    IModulePipe<ModuleDraft> draft,
    IEnumerable<IModulePipe<ModuleDraft>> drafts,
    Func<Task<IModuleDrain<ModuleDto>>> drain) : IModulePipeReport
{
    public string Pipe => pipe.Describe();

    public string Keyed => keyed.Describe();

    public string Draft => draft.Describe();

    public string Drafts => string.Join(";", drafts.Select(static pipe => pipe.Describe()));

    public async Task<string> DrainAsync() => (await drain()).Describe();
}

/// <summary>A service type whose registrations have two service types and one generic decorator for the two.</summary>
public interface IModuleNozzle<T>
{
    string Describe();

    /// <summary>Gets the instance under the layers.</summary>
    object Core { get; }
}

/// <summary>
/// One closed definition with two chains. The same generic decorator gets a different type argument in each chain
/// (Analysis.Model.spec, "Mapping for a closed definition"): the composition root calls the generic decorator entry two times.
/// </summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleNozzle<int>), typeof(IModuleNozzle<long>)],
    Decorators = [typeof(NozzleCap<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleTwinNozzle(ModuleJournal journal) : IModuleNozzle<int>, IModuleNozzle<long>, IDisposable
{
    string IModuleNozzle<int>.Describe() => "twin:int";

    string IModuleNozzle<long>.Describe() => "twin:long";

    public object Core => this;

    public void Dispose() => journal.OnDisposed("twin");
}

/// <summary>
/// The same shape with internal type arguments: the composition root cannot write them, so the module gives one entry
/// for each closed decorator.
/// </summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleNozzle<ModuleDto>), typeof(IModuleNozzle<ModuleDraft>)],
    Decorators = [typeof(NozzleCap<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleHiddenTwinNozzle(ModuleJournal journal) : IModuleNozzle<ModuleDto>, IModuleNozzle<ModuleDraft>, IDisposable
{
    string IModuleNozzle<ModuleDto>.Describe() => "hidden-twin:dto";

    string IModuleNozzle<ModuleDraft>.Describe() => "hidden-twin:draft";

    public object Core => this;

    public void Dispose() => journal.OnDisposed("hidden-twin");
}

internal sealed class NozzleCap<Q>(IModuleNozzle<Q> inner, ModuleJournal journal) : IModuleNozzle<Q>, IDisposable
{
    public string Describe() => $"cap<{ModuleGenerics.Name<Q>()}>({inner.Describe()})";

    public object Core => inner.Core;

    public void Dispose() => journal.OnDisposed($"cap<{ModuleGenerics.Name<Q>()}>");
}

/// <summary>The requests of the module for the two chains of <see cref="ModuleHiddenTwinNozzle"/>.</summary>
public interface IModuleNozzleReport
{
    string Dto { get; }

    string Draft { get; }

    /// <summary>Gets a value that tells if the two chains are around the same instance.</summary>
    bool HaveTheSameCore { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleNozzleReport)], Tags = [ModuleTags.Module])]
internal sealed class ModuleNozzleReport(IModuleNozzle<ModuleDto> dto, IModuleNozzle<ModuleDraft> draft) : IModuleNozzleReport
{
    public string Dto => dto.Describe();

    public string Draft => draft.Describe();

    public bool HaveTheSameCore => ReferenceEquals(dto.Core, draft.Core);
}

/// <summary>The first service type of an open registration with two service types. Only this one has a layer.</summary>
public interface IModuleIntake<T>
{
    string Describe();

    /// <summary>Gets the instance under the layer.</summary>
    object Core { get; }
}

/// <summary>The second service type of the open registration.</summary>
public interface IModuleExhaust<T>
{
    object Core { get; }
}

/// <summary>
/// An open registration with two service types: the two service types of a derived registration share one instance,
/// and each closed type has its own instance.
/// </summary>
[IocRegister(
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleIntake<>), typeof(IModuleExhaust<>)],
    Decorators = [typeof(IntakeCap<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ModuleDual<T>(ModuleJournal journal) : IModuleIntake<T>, IModuleExhaust<T>, IDisposable
{
    public string Describe() => $"dual<{ModuleGenerics.Name<T>()}>";

    public object Core => this;

    public void Dispose() => journal.OnDisposed(Describe());
}

internal sealed class IntakeCap<Q>(IModuleIntake<Q> inner) : IModuleIntake<Q>
{
    public string Describe() => $"in({inner.Describe()})";

    public object Core => inner.Core;
}

/// <summary>The requests of the module for the two service types with its internal type argument.</summary>
public interface IModuleDualReport
{
    string Intake { get; }

    /// <summary>Gets a value that tells if the two service types have the same instance.</summary>
    bool HaveTheSameCore { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDualReport)], Tags = [ModuleTags.Module])]
internal sealed class ModuleDualReport(IModuleIntake<ModuleDto> intake, IModuleExhaust<ModuleDto> exhaust) : IModuleDualReport
{
    public string Intake => intake.Describe();

    public bool HaveTheSameCore => ReferenceEquals(intake.Core, exhaust.Core);
}
