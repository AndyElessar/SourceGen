using SourceGen.Ioc;
using SourceGen.Ioc.TestCase;

// A concrete registration of a closed form of an open registration of the module. It suppresses the derived
// registration in each composition root (Analysis.Model.spec, "Suppression")
[assembly: IocRegisterFor(typeof(ModuleCrate<byte>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleCrate<byte>)], Tags = [ModuleTags.Module])]

// The module closes this form itself, and the tag of the concrete registration is not the tag of the derived one. The
// module then outputs the two registrations, and each composition root applies the suppression after it filters the tags
[assembly: IocRegisterFor(typeof(ModuleCrate<ModuleDraft>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleCrate<ModuleDraft>)], Tags = [ModuleTags.Suppressor])]

// Only this attribute asks for the closed form with the internal type argument (see ModuleGenericLocator)
[assembly: IocDiscover(typeof(IModuleStage<List<ModuleDto>>))]

namespace SourceGen.Ioc.TestCase;

// The open registrations of the module (Module.Output.spec, "Type parameters of a generic entry" and "Closing entry").
// The composition root closes each one with the generic entries, for the type arguments that it can write. The module
// closes the forms with its own internal type arguments, and gives a closing entry for each one. Each service puts
// its type arguments into its text: the text shows which closed type the composition root created.

/// <summary>The keys, the types and the helpers that the tests of the open registrations use.</summary>
public static class ModuleGenerics
{
    public const string Scoped = "scoped";

    public const string Transient = "transient";

    public const string Async = "async";

    public const string Main = "main";

    /// <summary>Gets an internal service type that the composition root closes, for a request by <see cref="Type"/>.</summary>
    public static Type SlotOfInt32 => typeof(IHiddenSlot<int>);

    /// <summary>Gets a service type with an internal type argument. The module closes it.</summary>
    public static Type CrateOfDto => typeof(IModuleCrate<ModuleDto>);

    /// <summary>Gets the collection type of <see cref="CrateOfDto"/>.</summary>
    public static Type CratesOfDto => typeof(IEnumerable<IModuleCrate<ModuleDto>>);

    /// <summary>Gets the type that only <c>IocDiscover</c> of the module asks for. The module closes it.</summary>
    public static Type StageOfDtoList => typeof(IModuleStage<List<ModuleDto>>);

    /// <summary>Gets the text of <paramref name="service"/> when it is the stage of <see cref="StageOfDtoList"/>.</summary>
    public static string? DescribeStage(object? service) => (service as IModuleStage<List<ModuleDto>>)?.Describe();

    /// <summary>Gets the text of <paramref name="service"/> when it is a slot of <see cref="int"/>.</summary>
    public static string? DescribeSlot(object? service) => (service as IHiddenSlot<int>)?.Describe();

    /// <summary>Gets the text of each crate when <paramref name="service"/> is a crate with the internal type argument, or a collection of them.</summary>
    public static string? DescribeCrates(object? service) => service switch
    {
        IModuleCrate<ModuleDto> crate => crate.Describe(),
        IEnumerable<IModuleCrate<ModuleDto>> crates => string.Join(";", crates.Select(static crate => crate.Describe())),
        _ => null,
    };

    /// <summary>Adds the log of the internal type argument. Only the host supplies a log, and it cannot write this type.</summary>
    public static void AddExternalLog(IServiceCollection services) => services.AddSingleton<IHostLog<ModuleDto>>(new ExternalDtoLog());

    internal static string Name<T>() => Name(typeof(T));

    private static string Name(Type type) => type switch
    {
        { IsArray: true } => $"{Name(type.GetElementType()!)}[]",
        { IsGenericType: true } => $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(",", type.GetGenericArguments().Select(Name))}>",
        _ => type.Name,
    };

    private sealed class ExternalDtoLog : IHostLog<ModuleDto>;
}

/// <summary>An internal type argument: the composition root cannot write a type that has it.</summary>
internal sealed class ModuleDto;

/// <summary>An internal type argument of a closed form that also has a concrete registration with another tag.</summary>
internal sealed class ModuleDraft;

/// <summary>A service of open registrations with each lifetime, with and without a key.</summary>
public interface IModuleCrate<T>
{
    /// <summary>Gets the name of the closed type, and the key that the instance received.</summary>
    string Describe();
}

// The declarations are not in the order of the names, and the names are not in the order of the keys: a collection has
// the order of the specification (Analysis.Model.spec, "Ordering")
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleCrate<>)], Key = ModuleGenerics.Scoped, Tags = [ModuleTags.Module])]
internal sealed class ScopedCrate<T>(ModuleJournal journal, [ServiceKey] string key) : IModuleCrate<T>, IDisposable
{
    public string Describe() => $"scoped-crate<{ModuleGenerics.Name<T>()}>:{key}";

    public void Dispose() => journal.OnDisposed(Describe());
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleCrate<>)], Key = ModuleGenerics.Transient, Tags = [ModuleTags.Module])]
internal sealed class ModuleParcel<T>([ServiceKey] string key) : IModuleCrate<T>
{
    public string Describe() => $"parcel<{ModuleGenerics.Name<T>()}>:{key}";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleCrate<T>(ModuleJournal journal) : IModuleCrate<T>, IDisposable
{
    public string Describe() => $"crate<{ModuleGenerics.Name<T>()}>";

    public void Dispose() => journal.OnDisposed(Describe());
}

/// <summary>
/// A concrete registration of a closed service type. It wins for a request for one service. In a collection it is
/// after the derived registration, and its name is before that name.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<string>)], Tags = [ModuleTags.Module])]
internal sealed class AlphaCrate : IModuleCrate<string>
{
    public string Describe() => "alpha-crate";
}

/// <summary>The same with a key: it wins in a dictionary over the derived registration with that key.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<string>)], Key = ModuleGenerics.Scoped, Tags = [ModuleTags.Module])]
internal sealed class KeyedAlphaCrate([ServiceKey] string key) : IModuleCrate<string>
{
    public string Describe() => $"alpha-crate:{key}";
}

/// <summary>The same for the form that the module closes itself.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<ModuleDto>)], Tags = [ModuleTags.Module])]
internal sealed class AlphaDtoCrate : IModuleCrate<ModuleDto>
{
    public string Describe() => "alpha-dto-crate";
}

public interface IModulePair<TLeft, TRight>
{
    string Describe();
}

/// <summary>
/// The type parameters are not in the order of the service type, and each dependency closes another open registration
/// with one of them.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModulePair<,>)], Tags = [ModuleTags.Module])]
internal sealed class ModulePair<TRight, TLeft>(IModuleCrate<TLeft> left, IModuleCrate<TRight> right) : IModulePair<TLeft, TRight>
{
    public string Describe() => $"pair<{ModuleGenerics.Name<TLeft>()},{ModuleGenerics.Name<TRight>()}>({left.Describe()},{right.Describe()})";
}

/// <summary>A service whose open registrations have their type parameters inside a type argument of the service type.</summary>
public interface IModuleStage<T>
{
    string Describe();
}

/// <summary>
/// A Transient chain. The mapping gives the generic decorator a type argument that has the type parameter of the open
/// registration inside it.
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleStage<>)], Decorators = [typeof(StageFrame<>)], Tags = [ModuleTags.Module])]
internal sealed class ListStage<T>(IModuleCrate<T> item, IModuleCrate<List<T>> list) : IModuleStage<List<T>>
{
    public string Describe() => $"list-stage<{ModuleGenerics.Name<T>()}>({item.Describe()},{list.Describe()})";
}

internal sealed class StageFrame<Q>(IModuleStage<Q> inner) : IModuleStage<Q>
{
    public string Describe() => $"frame<{ModuleGenerics.Name<Q>()}>({inner.Describe()})";
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleStage<>)], Tags = [ModuleTags.Module])]
internal sealed class MapStage<TValue, TKey> : IModuleStage<Dictionary<TKey, TValue[]>>
    where TKey : notnull
{
    public string Describe() => $"map-stage<{ModuleGenerics.Name<TKey>()},{ModuleGenerics.Name<TValue>()}>";
}

public interface IModuleRepo<T>
{
    /// <summary>Gets the dependencies that the instance received, in the order of the parameters and then of the injected members.</summary>
    string Describe();
}

/// <summary>
/// Optional dependencies of an open registration. The generic entry gets a flag and a value for each one. The module
/// registers no log. A rule is a candidate only when the type argument fits its constraint.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleRepo<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleRepo<T>(
    IModuleCrate<T> crate,
    IHostLog<T>? log = null,
    [IocInject(Key = ModuleRules.Struct)] IModuleRule<T>? structRule = null,
    [IocInject(Key = ModuleRules.HiddenClass)] IModuleRule<T>? classRule = null,
    T? seed = default) : IModuleRepo<T>
{
    private IModuleCrate<T>? scoped;

    [IocInject]
    internal void SetScoped([IocInject(Key = ModuleGenerics.Scoped)] IModuleCrate<T> value) => scoped = value;

    public string Describe()
    {
        string rules = $"{ModuleDecorated.NameOf(structRule)},{ModuleDecorated.NameOf(classRule)}";
        return $"repo<{ModuleGenerics.Name<T>()}>[{crate.Describe()},{ModuleDecorated.NameOf(log)},{rules},{seed?.ToString() ?? "null"},{scoped?.Describe()}]";
    }
}

/// <summary>A type constraint of the rules and of the links.</summary>
public interface IModuleMarked;

/// <summary>A base class constraint of the rules.</summary>
public abstract class ModuleShape;

/// <summary>
/// A service of open registrations with a different key for each constraint: the keys of a dictionary show which
/// constraints the type argument fits (Analysis.Model.spec, "Check of generic constraints").
/// </summary>
public interface IModuleRule<T>;

public static class ModuleRules
{
    public const string Class = "class";

    public const string Struct = "struct";

    public const string New = "new";

    public const string Marked = "marked";

    public const string Equatable = "equatable";

    public const string Unmanaged = "unmanaged";

    public const string Sequence = "sequence";

    public const string Based = "based";

    /// <summary>The key of the rule of <see cref="IModuleRefRule{T}"/> whose type parameter has <c>allows ref struct</c>.</summary>
    public const string Ref = "ref";

    /// <summary>The key of the rule of <see cref="IModuleRefRule{T}"/> whose type parameter has not <c>allows ref struct</c>.</summary>
    public const string Strict = "strict";

    /// <summary>The key of the rule of <see cref="IModuleRefRule{T}"/> with an interface constraint and <c>allows ref struct</c>.</summary>
    public const string MarkedRef = "markedref";

    /// <summary>The start of the key of each rule whose implementation type is internal.</summary>
    public const string Hidden = "hidden-";

    public const string HiddenClass = Hidden + Class;

    public const string HiddenStruct = Hidden + Struct;

    public const string HiddenNew = Hidden + New;

    public const string HiddenMarked = Hidden + Marked;

    public const string HiddenEquatable = Hidden + Equatable;

    public const string HiddenUnmanaged = Hidden + Unmanaged;

    public const string HiddenSequence = Hidden + Sequence;

    public const string HiddenBased = Hidden + Based;

    public const string HiddenRef = Hidden + Ref;

    public const string HiddenStrict = Hidden + Strict;

    public const string HiddenMarkedRef = Hidden + MarkedRef;
}

// The implementation types are public: the composition root reads their constraints from the symbols

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Class, Tags = [ModuleTags.Module])]
public sealed class ClassRule<T> : IModuleRule<T>
    where T : class;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Struct, Tags = [ModuleTags.Module])]
public sealed class StructRule<T> : IModuleRule<T>
    where T : struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.New, Tags = [ModuleTags.Module])]
public sealed class NewRule<T> : IModuleRule<T>
    where T : new();

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Marked, Tags = [ModuleTags.Module])]
public sealed class MarkedRule<T> : IModuleRule<T>
    where T : IModuleMarked;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Equatable, Tags = [ModuleTags.Module])]
public sealed class EquatableRule<T> : IModuleRule<T>
    where T : IEquatable<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Unmanaged, Tags = [ModuleTags.Module])]
public sealed class UnmanagedRule<T> : IModuleRule<T>
    where T : unmanaged;

/// <summary>A type argument fits this constraint also through a variance conversion.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Sequence, Tags = [ModuleTags.Module])]
public sealed class SequenceRule<T> : IModuleRule<T>
    where T : IEnumerable<IModuleMarked>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.Based, Tags = [ModuleTags.Module])]
public sealed class BasedRule<T> : IModuleRule<T>
    where T : ModuleShape;

// The implementation types are internal: the composition root has no symbol that it can use, and reads the
// constraints from the module info

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenClass, Tags = [ModuleTags.Module])]
internal sealed class HiddenClassRule<T> : IModuleRule<T>
    where T : class;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenStruct, Tags = [ModuleTags.Module])]
internal sealed class HiddenStructRule<T> : IModuleRule<T>
    where T : struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenNew, Tags = [ModuleTags.Module])]
internal sealed class HiddenNewRule<T> : IModuleRule<T>
    where T : new();

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenMarked, Tags = [ModuleTags.Module])]
internal sealed class HiddenMarkedRule<T> : IModuleRule<T>
    where T : IModuleMarked;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenEquatable, Tags = [ModuleTags.Module])]
internal sealed class HiddenEquatableRule<T> : IModuleRule<T>
    where T : IEquatable<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenUnmanaged, Tags = [ModuleTags.Module])]
internal sealed class HiddenUnmanagedRule<T> : IModuleRule<T>
    where T : unmanaged;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenSequence, Tags = [ModuleTags.Module])]
internal sealed class HiddenSequenceRule<T> : IModuleRule<T>
    where T : IEnumerable<IModuleMarked>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRule<>)], Key = ModuleRules.HiddenBased, Tags = [ModuleTags.Module])]
internal sealed class HiddenBasedRule<T> : IModuleRule<T>
    where T : ModuleShape;

// The service type of the rules for a ref struct. The first three implementation types are public, and the three after
// them are internal

/// <summary>
/// A service of open registrations whose type argument can be a ref struct. A ref struct fits a type parameter only
/// when the type parameter has <c>allows ref struct</c>, and it fits an interface constraint without a boxing conversion
/// (Analysis.Model.spec, "Check of generic constraints").
/// </summary>
public interface IModuleRefRule<T>
    where T : allows ref struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.Ref, Tags = [ModuleTags.Module])]
public sealed class RefRule<T> : IModuleRefRule<T>
    where T : allows ref struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.Strict, Tags = [ModuleTags.Module])]
public sealed class StrictRule<T> : IModuleRefRule<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.MarkedRef, Tags = [ModuleTags.Module])]
public sealed class MarkedRefRule<T> : IModuleRefRule<T>
    where T : IModuleMarked, allows ref struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.HiddenRef, Tags = [ModuleTags.Module])]
internal sealed class HiddenRefRule<T> : IModuleRefRule<T>
    where T : allows ref struct;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.HiddenStrict, Tags = [ModuleTags.Module])]
internal sealed class HiddenStrictRule<T> : IModuleRefRule<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleRefRule<>)], Key = ModuleRules.HiddenMarkedRef, Tags = [ModuleTags.Module])]
internal sealed class HiddenMarkedRefRule<T> : IModuleRefRule<T>
    where T : IModuleMarked, allows ref struct;

/// <summary>A service of two open registrations without a key. The constraint is between the type parameters.</summary>
public interface IModuleLink<TFrom, TTo>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleLink<,>)], Tags = [ModuleTags.Module])]
public sealed class ModuleLink<TFrom, TTo> : IModuleLink<TFrom, TTo>
    where TFrom : TTo;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleLink<,>)], Tags = [ModuleTags.Module])]
internal sealed class HiddenLink<TFrom, TTo> : IModuleLink<TFrom, TTo>
    where TFrom : TTo;

/// <summary>A service of generic factory methods.</summary>
public interface IModuleLens<T>
{
    string Describe();
}

/// <summary>Its service type does not show that it is disposable: the owner decides at run time.</summary>
internal sealed class ModuleLens<T>(ModuleJournal journal, string name, string received) : IModuleLens<T>, IDisposable
{
    public string Describe() => $"{Name}[{received}]";

    public void Dispose() => journal.OnDisposed(Name);

    private string Name => $"{name}<{ModuleGenerics.Name<T>()}>";
}

/// <summary>
/// Generic factory methods. The generic entry of each one has the type parameters and the constraints of the method.
/// The composition root has a symbol for the public method. A reference assembly has no internal method: the
/// composition root then reads the constraints of the other methods from the module info.
/// </summary>
public static class ModuleLenses
{
    /// <summary>Creates the lens of a value type.</summary>
    [IocFactory(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
    public static IModuleLens<T> CreateValue<T>(ModuleJournal journal, IModuleCrate<T> crate, IHostLog<T>? log = null)
        where T : struct
        => new ModuleLens<T>(journal, "value-lens", $"{crate.Describe()},{ModuleDecorated.NameOf(log)}");

    [IocFactory(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
    internal static IModuleLens<T> CreateReference<T>(ModuleJournal journal)
        where T : class
        => new ModuleLens<T>(journal, "reference-lens", string.Empty);

    [IocFactory(ServiceLifetime.Scoped, Key = ModuleGenerics.Async, Tags = [ModuleTags.Module])]
    internal static async Task<IModuleLens<T>> CreateAsync<T>(ModuleJournal journal, IModuleCrate<T> crate, [ServiceKey] string key)
    {
        await Task.Yield();
        return new ModuleLens<T>(journal, "async-lens", $"{key},{crate.Describe()}");
    }
}

public interface IModuleLoader<T>
{
    string Describe();
}

/// <summary>An open registration with an asynchronous injection method: its generic entry returns a task.</summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLoader<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleLoader<T>(ModuleJournal journal) : IModuleLoader<T>, IAsyncDisposable
{
    private string state = "not ready";

    [IocInject]
    internal async Task InitAsync(IModuleCrate<T> crate, IHostLog<T>? log = null)
    {
        await Task.Yield();
        state = $"{crate.Describe()},{ModuleDecorated.NameOf(log)}";
    }

    public string Describe() => $"loader<{ModuleGenerics.Name<T>()}>[{state}]";

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed($"loader<{ModuleGenerics.Name<T>()}>");
        return default;
    }
}

/// <summary>A service of an open registration with a required dependency that the module does not register.</summary>
public interface IModuleClaim<T>
{
    string Describe();
}

/// <summary>
/// Only a host supplies the log, so only a composition root with a fallback provider or with the registration of a user
/// can have a closed form of this open registration.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleClaim<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleClaim<T>(IHostLog<T> log) : IModuleClaim<T>
{
    public string Describe() => $"claim<{ModuleGenerics.Name<T>()}>[{ModuleDecorated.NameOf(log)}]";
}

/// <summary>
/// An internal service type of open registrations. The composition root cannot write a closed form of it: it gets
/// the <see cref="Type"/> from a generic type entry, and creates each wrapper type with a generic wrapper entry
/// (Module.Output.spec, "Type entry and wrapper entry").
/// </summary>
internal interface IHiddenSlot<T>
{
    string Describe();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHiddenSlot<>)], Tags = [ModuleTags.Module])]
internal sealed class HiddenSlot<T> : IHiddenSlot<T>
{
    public string Describe() => $"slot<{ModuleGenerics.Name<T>()}>";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHiddenSlot<>)], Key = ModuleHost.Right, Tags = [ModuleTags.Module])]
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHiddenSlot<>)], Key = ModuleHost.Left, Tags = [ModuleTags.Module])]
internal sealed class KeyedSlot<T>([ServiceKey] string key) : IHiddenSlot<T>
{
    public string Describe() => $"slot<{ModuleGenerics.Name<T>()}>:{key}";
}

/// <summary>An internal service type of an asynchronous open registration.</summary>
internal interface IHiddenFeed<T>
{
    string Describe();
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHiddenFeed<>)], Decorators = [typeof(FeedSeal<>)], Tags = [ModuleTags.Module])]
internal sealed class HiddenFeed<T> : IHiddenFeed<T>
{
    private bool ready;

    [IocInject]
    internal async Task InitAsync()
    {
        await Task.Yield();
        ready = true;
    }

    public string Describe() => $"feed<{ModuleGenerics.Name<T>()}>:{ready}";
}

/// <summary>A generic layer of an asynchronous instance whose service type is internal.</summary>
internal sealed class FeedSeal<Q>(IHiddenFeed<Q> inner) : IHiddenFeed<Q>
{
    public string Describe() => $"seal({inner.Describe()})";
}

/// <summary>The requests of an open registration for the internal service types, with its type parameter.</summary>
public interface IModuleRack<T>
{
    string Slot { get; }

    /// <summary>Gets the names of the requests that give the same object as the request for one service.</summary>
    string HaveTheSameSlot { get; }

    /// <summary>Gets the text of each slot of the dictionary, with the keys in order.</summary>
    string Dictionary { get; }

    /// <summary>Gets the text of each slot with a key, in the order of the collection.</summary>
    string AnyKey { get; }

    string Pair { get; }

    object SlotOfFunc();

    Task Feed { get; }

    Task FeedOfFunc();

    Task<string> DescribeFeedAsync();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleRack<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleRack<T>(
    IHiddenSlot<T> slot,
    Lazy<IHiddenSlot<T>> lazy,
    Func<IHiddenSlot<T>> func,
    IEnumerable<IHiddenSlot<T>> all,
    IHiddenSlot<T>[] array,
    Task<IHiddenSlot<T>> task,
    IReadOnlyDictionary<string, IHiddenSlot<T>> dictionary,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IHiddenSlot<T>> anyKey,
    [IocInject(Key = ModuleHost.Left)] KeyValuePair<string, IHiddenSlot<T>> pair,
    Task<IHiddenFeed<T>> feed,
    Func<Task<IHiddenFeed<T>>> funcFeed) : IModuleRack<T>
{
    public string Slot => slot.Describe();

    public string HaveTheSameSlot
    {
        get
        {
            (string Name, bool Same)[] requests =
            [
                ("lazy", ReferenceEquals(lazy.Value, slot)),
                ("func", ReferenceEquals(func(), slot)),
                ("collection", all.Count() == 1 && ReferenceEquals(all.First(), slot)),
                ("array", array.Length == 1 && ReferenceEquals(array[0], slot)),
                ("task", task.IsCompletedSuccessfully && ReferenceEquals(task.Result, slot)),
            ];
            return string.Join(",", requests.Where(static request => request.Same).Select(static request => request.Name));
        }
    }

    public string Dictionary
        => string.Join(",", dictionary.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));

    public string AnyKey => string.Join(",", anyKey.Select(static slot => slot.Describe()));

    public string Pair => $"{pair.Key}={pair.Value.Describe()}";

    public object SlotOfFunc() => func();

    public Task Feed => feed;

    public Task FeedOfFunc() => funcFeed();

    public async Task<string> DescribeFeedAsync() => (await feed).Describe();
}

/// <summary>
/// The requests of the module for the closed forms with its internal type arguments. Each one is a demand that makes
/// the module close the open registration and give a closing entry.
/// </summary>
public interface IModuleLedger
{
    /// <summary>Gets the text of the crate that a request for one service gives.</summary>
    string Crate { get; }

    /// <summary>Gets the text of each crate of the collection, in its order.</summary>
    string Crates { get; }

    string Scoped { get; }

    string Pair { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLedger)], Tags = [ModuleTags.Module])]
internal sealed class ModuleLedger(
    IModuleCrate<ModuleDto> crate,
    IEnumerable<IModuleCrate<ModuleDto>> crates,
    [IocInject(Key = ModuleGenerics.Scoped)] IModuleCrate<ModuleDto> scoped,
    IModulePair<ModuleDto, int> pair) : IModuleLedger
{
    public string Crate => crate.Describe();

    public string Crates => string.Join(";", crates.Select(static crate => crate.Describe()));

    public string Scoped => scoped.Describe();

    public string Pair => pair.Describe();
}

/// <summary>
/// The requests for the closed form that also has a concrete registration with another tag. The lifetime shows which
/// registration a composition root has: the derived one is a Singleton, and the concrete one is Scoped.
/// </summary>
public interface IModuleDrafts
{
    object Crate { get; }

    int Count { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDrafts)], Tags = [ModuleTags.Module])]
internal sealed class ModuleDrafts(IModuleCrate<ModuleDraft> crate, IEnumerable<IModuleCrate<ModuleDraft>> crates) : IModuleDrafts
{
    public object Crate => crate;

    public int Count => crates.Count();
}

/// <summary>The same for the other kinds of open registrations. Each request is behind a <c>Func</c>: a test creates only what it needs.</summary>
public interface IModuleArchive
{
    string Repo();

    string Lens();

    string Rack();

    Task<string> LoaderAsync();

    Task<string> AsyncLensAsync();

    Task<string> FeedAsync();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleArchive)], Tags = [ModuleTags.Module])]
internal sealed class ModuleArchive(
    Func<IModuleRepo<ModuleDto>> repo,
    Func<IModuleLens<ModuleDto>> lens,
    Func<IModuleRack<ModuleDto>> rack,
    Func<Task<IModuleLoader<ModuleDto>>> loader,
    [IocInject(Key = ModuleGenerics.Async)] Func<Task<IModuleLens<ModuleDto>>> asyncLens) : IModuleArchive
{
    public string Repo() => repo().Describe();

    public string Lens() => lens().Describe();

    public string Rack()
    {
        IModuleRack<ModuleDto> created = rack();
        return $"{created.Slot}|{created.HaveTheSameSlot}|{created.Dictionary}|{created.AnyKey}|{created.Pair}";
    }

    public async Task<string> LoaderAsync() => (await loader()).Describe();

    public async Task<string> AsyncLensAsync() => (await asyncLens()).Describe();

    public Task<string> FeedAsync() => rack().DescribeFeedAsync();
}

/// <summary>
/// Requests by resolve calls of the module for closed forms of its open registrations. Each call is a demand of the
/// module, without a tag. The module closes the form with its internal type argument, and the composition root closes
/// the other one from the demand list of the module info.
/// </summary>
public interface IModuleGenericLocator
{
    string StageOfDtoArrays { get; }

    string StageOfGuids { get; }

    /// <summary>Gets the text of the stage that only <c>IocDiscover</c> asks for.</summary>
    string? DiscoveredStage { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleGenericLocator)], Tags = [ModuleTags.Module])]
internal sealed class ModuleGenericLocator(IServiceProvider provider) : IModuleGenericLocator
{
    public string StageOfDtoArrays => provider.GetRequiredService<IModuleStage<Dictionary<string, ModuleDto[]>>>().Describe();

    public string StageOfGuids => provider.GetRequiredService<IModuleStage<List<Guid>>>().Describe();

    public string? DiscoveredStage
    {
        get
        {
            // The variable hides the type from the generator, so only IocDiscover is a demand for it
            Type stage = ModuleGenerics.StageOfDtoList;
            return ModuleGenerics.DescribeStage(provider.GetService(stage));
        }
    }
}
