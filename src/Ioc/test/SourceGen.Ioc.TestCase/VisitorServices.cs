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

/// <summary>An internal class: a type argument of the requests.</summary>
internal sealed class ModuleGuest;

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
    Func<Task<IModuleDock<ModuleGuest>>> dock) : IModuleHarbor
{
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
