using SourceGen.Ioc;
using SourceGen.Ioc.TestAot.Module;
using SourceGen.Ioc.TestCase;

// The open registrations of the composition root for the service types that TestCaseModule asks for with its internal
// types. The composition root cannot write those types: it closes each open registration through the accept entry of
// the module (Module.Output.spec, "Closing by the composition root"). Each registration has ModuleTags.Module for the
// service collection extension, and the two containers of the module register it themselves
[assembly: IocRegisterFor(typeof(HostBerth<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleBerth<>)], Decorators = [typeof(HostBerthRail<>)], Tags = [ModuleTags.Module])]
[assembly: IocRegisterFor(typeof(HostMainBerth<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBerth<>)], Key = ModuleKit.Main, Tags = [ModuleTags.Module])]
[assembly: IocRegisterFor(typeof(HostDock<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDock<>)], Tags = [ModuleTags.Module])]

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>The names of the type arguments of the open registrations of this file.</summary>
public static class HostNames
{
    public static string Of<T>() => Of(typeof(T));

    private static string Of(Type type) => type switch
    {
        { IsArray: true } => $"{Of(type.GetElementType()!)}[]",
        { IsGenericType: true } => $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(",", type.GetGenericArguments().Select(Of))}>",
        _ => type.Name,
    };
}

/// <summary>An open registration with a dependency, an injected member, a decorator, and a disposal.</summary>
public sealed class HostBerth<T>(ModuleJournal journal) : IModuleBerth<T>, IDisposable
{
    [IocInject]
    public ModuleJournal? Injected { get; set; }

    public string Describe() => $"berth<{HostNames.Of<T>()}>[{ReferenceEquals(Injected, journal)}]";

    public void Dispose() => journal.OnDisposed($"berth<{HostNames.Of<T>()}>");
}

public sealed class HostBerthRail<T>(IModuleBerth<T> inner) : IModuleBerth<T>
{
    public string Describe() => $"rail({inner.Describe()})";
}

/// <summary>An open registration with a key: the entry gets the key as an argument.</summary>
public sealed class HostMainBerth<T>([ServiceKey] string key) : IModuleBerth<T>
{
    public string Describe() => $"berth<{HostNames.Of<T>()}>:{key}";
}

/// <summary>An asynchronous open registration.</summary>
public sealed class HostDock<T> : IModuleDock<T>
{
    private string state = "closed";

    [IocInject]
    public async Task OpenAsync(ModuleJournal journal)
    {
        await Task.Yield();
        state = journal is null ? "no journal" : "open";
    }

    public string Describe() => $"dock<{HostNames.Of<T>()}>[{state}]";
}

[IocRegisterFor(typeof(HostBerth<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleBerth<>)], Decorators = [typeof(HostBerthRail<>)])]
[IocRegisterFor(typeof(HostMainBerth<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBerth<>)], Key = ModuleKit.Main)]
[IocRegisterFor(typeof(HostDock<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDock<>)])]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostBerth<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleBerth<>)], Decorators = [typeof(HostBerthRail<>)])]
[IocRegisterFor(typeof(HostMainBerth<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBerth<>)], Key = ModuleKit.Main)]
[IocRegisterFor(typeof(HostDock<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDock<>)])]
public partial class ModuleFallbackContainer;
