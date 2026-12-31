namespace SourceGen.Ioc.TestCase;

// The requests of this module for open generics that it has no registration of. The open registrations are in the
// composition root and in a module that imports this one, so this module cannot close them. The type arguments are
// internal types of this module. The module gives an accept entry for each of those types, and the composition root
// closes the open registrations through it (Module.Output.spec, "Accept entry", "Closing by the composition root").

/// <summary>The types of this file that a test asks for by <see cref="Type"/>.</summary>
public static class ModuleHarbors
{
    /// <summary>Gets a closed service type that the composition root cannot write.</summary>
    public static Type BerthOfGuest => typeof(IModuleBerth<ModuleGuest>);

    /// <summary>Gets the collection of that service type.</summary>
    public static Type BerthsOfGuest => typeof(IEnumerable<IModuleBerth<ModuleGuest>>);
}

/// <summary>A service of open registrations of the composition root.</summary>
public interface IModuleBerth<T> : IModuleText;

/// <summary>A service of an asynchronous open registration of the composition root.</summary>
public interface IModuleDock<T> : IModuleText;

/// <summary>A service of an open registration of a module that imports this one.</summary>
public interface IModulePier<T> : IModuleText;

/// <summary>A service of an open registration of the composition root with type constraints.</summary>
public interface IModuleCove<T> : IModuleText;

/// <summary>A service of an open registration of the composition root with two type parameters.</summary>
public interface IModuleTide<TAsk, TAnswer> : IModuleText;

/// <summary>A service of an open registration of the composition root with an annotated type parameter.</summary>
public interface IModuleQuay<T> : IModuleText;

/// <summary>A service of an open registration of the composition root that depends on <c>Lazy&lt;T&gt;</c> of its type parameter.</summary>
public interface IModuleDefer<T> : IModuleText;

/// <summary>An interface that an open registration of the composition root has as a constraint.</summary>
public interface IModuleBuoyed;

/// <summary>An interface with a type argument: the constraint of one type parameter mentions another one.</summary>
public interface IModuleAsk<TAnswer>;

/// <summary>
/// An internal class: a type argument of the requests. The visitor interface has its interfaces as constraints. The
/// one that mentions the internal reply is a constraint only in the accept entry of the two types together.
/// </summary>
internal sealed class ModuleGuest : IModuleBuoyed, IModuleAsk<ModuleReply>;

/// <summary>
/// An internal service without a public constructor without parameters: a type argument of a request, and the value of
/// the <c>Lazy&lt;T&gt;</c> that the open registration of the composition root gets.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
internal sealed class ModuleCargo(ModuleJournal journal) : IModuleText
{
    public string Describe() => journal is null ? "no journal" : "cargo";
}

/// <summary>An internal class: the second type argument of a request.</summary>
internal sealed class ModuleReply;

/// <summary>An internal value type: a type argument of the requests.</summary>
internal readonly struct ModuleSeat;

/// <summary>The closed forms of the open registrations that this module does not see.</summary>
public interface IModuleHarbor
{
    IModuleText Guest { get; }

    /// <summary>Gets the berth whose type argument is a value type.</summary>
    IModuleText Seat { get; }

    IModuleText Main { get; }

    IModuleText Pier { get; }

    /// <summary>Gets the pier whose type argument is a value type.</summary>
    IModuleText SeatPier { get; }

    /// <summary>Gets the berth whose type argument is an array of the internal class.</summary>
    IModuleText Guests();

    /// <summary>Gets the berth whose type argument has the internal class in a larger type.</summary>
    IModuleText List();

    /// <summary>Gets the number of berths of the internal class without a key.</summary>
    int Count { get; }

    Task Dock();

    Task<string> DockAsync();

    /// <summary>Gets the closed form of an open registration with type constraints.</summary>
    IModuleText Cove { get; }

    /// <summary>Gets the closed form of an open registration with two internal types.</summary>
    IModuleText Tide { get; }

    /// <summary>Gets the closed form of an open registration whose type parameter has an annotation. The type argument is a class.</summary>
    IModuleText Quay { get; }

    /// <summary>Gets the quay whose type argument is a value type.</summary>
    IModuleText SeatQuay { get; }

    /// <summary>Gets the closed form of an open registration that depends on a <c>Lazy&lt;T&gt;</c> of the internal service.</summary>
    IModuleText Defer { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleHarbor)], Tags = [ModuleTags.Module])]
internal sealed class ModuleHarbor(
    IModuleBerth<ModuleGuest> guest,
    IModuleBerth<ModuleSeat> seat,
    [IocInject(Key = ModuleKit.Main)] IModuleBerth<ModuleGuest> main,
    IModulePier<ModuleGuest> pier,
    IModulePier<ModuleSeat> seatPier,
    Func<IModuleBerth<ModuleGuest[]>> guests,
    Lazy<IModuleBerth<List<ModuleGuest>>> list,
    IEnumerable<IModuleBerth<ModuleGuest>> all,
    Func<Task<IModuleDock<ModuleGuest>>> dock,
    IModuleCove<ModuleGuest> cove,
    IModuleTide<ModuleGuest, ModuleReply> tide,
    IModuleQuay<ModuleReply> quay,
    IModuleQuay<ModuleSeat> seatQuay,
    IModuleDefer<ModuleCargo> defer) : IModuleHarbor
{
    public IModuleText Defer => defer;

    public IModuleText Quay => quay;

    public IModuleText SeatQuay => seatQuay;

    public IModuleText Cove => cove;

    public IModuleText Tide => tide;

    public IModuleText Guest => guest;

    public IModuleText Seat => seat;

    public IModuleText Main => main;

    public IModuleText Pier => pier;

    public IModuleText SeatPier => seatPier;

    public IModuleText Guests() => guests();

    public IModuleText List() => list.Value;

    public int Count => all.Count();

    public Task Dock() => dock();

    public async Task<string> DockAsync() => (await dock()).Describe();
}
