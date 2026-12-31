using System.Diagnostics.CodeAnalysis;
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
[assembly: IocRegisterFor(typeof(HostCove<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCove<>)], Tags = [ModuleTags.Module])]
[assembly: IocRegisterFor(typeof(HostTide<,>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleTide<,>)], Tags = [ModuleTags.Module])]
[assembly: IocRegisterFor(typeof(HostQuay<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleQuay<>)], Tags = [ModuleTags.Module])]
[assembly: IocRegisterFor(typeof(HostDefer<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDefer<>)], Tags = [ModuleTags.Module])]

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

/// <summary>
/// An open registration with a type constraint and <c>new()</c>: the type parameter of the visitor interface has them,
/// so the generic method of the closing entry can create the closed type and the instance of the type argument.
/// </summary>
public sealed class HostCove<T> : IModuleCove<T>
    where T : class, IModuleBuoyed, new()
{
    private readonly IModuleBuoyed made = new T();

    public string Describe() => $"cove<{HostNames.Of<T>()}>[{HostNames.Of<T>() == made.GetType().Name}]";
}

/// <summary>
/// An open registration with two type parameters. The constraint of the first one mentions the second one: the accept
/// entry of the two internal types together gives it.
/// </summary>
public sealed class HostTide<TAsk, TAnswer>(IModuleBerth<TAsk> berth) : IModuleTide<TAsk, TAnswer>
    where TAsk : IModuleBuoyed, IModuleAsk<TAnswer>
    where TAnswer : class
{
    public string Describe() => $"tide<{HostNames.Of<TAsk>()},{HostNames.Of<TAnswer>()}>({berth.Describe()})";
}

/// <summary>
/// An open registration whose type parameter has an annotation for the public constructor without parameters. The type
/// parameter of the visitor interface has <c>new()</c> for the internal class and <c>struct</c> for the internal value
/// type, and the trimmer takes each of them as that annotation (ADR IocRewrite/0040).
/// </summary>
public sealed class HostQuay<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T> : IModuleQuay<T>
{
    public string Describe() => $"quay<{ModuleMembers.Create<T>()}>";
}

/// <summary>
/// An open registration that depends on <c>Lazy&lt;T&gt;</c> of its type parameter. The type argument is an internal
/// service of the module without a public constructor without parameters. The closing entries write
/// <c>Lazy&lt;__T0&gt;</c> with a factory, so they suppress the trim warning for it (ADR IocRewrite/0040).
/// </summary>
public sealed class HostDefer<T>(Lazy<T> inner) : IModuleDefer<T>
    where T : class, IModuleText
{
    public string Describe() => $"defer({inner.Value.Describe()})";
}

[IocRegisterFor(typeof(HostBerth<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleBerth<>)], Decorators = [typeof(HostBerthRail<>)])]
[IocRegisterFor(typeof(HostMainBerth<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBerth<>)], Key = ModuleKit.Main)]
[IocRegisterFor(typeof(HostDock<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDock<>)])]
[IocRegisterFor(typeof(HostCove<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCove<>)])]
[IocRegisterFor(typeof(HostTide<,>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleTide<,>)])]
[IocRegisterFor(typeof(HostQuay<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleQuay<>)])]
[IocRegisterFor(typeof(HostDefer<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDefer<>)])]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostBerth<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleBerth<>)], Decorators = [typeof(HostBerthRail<>)])]
[IocRegisterFor(typeof(HostMainBerth<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBerth<>)], Key = ModuleKit.Main)]
[IocRegisterFor(typeof(HostDock<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDock<>)])]
[IocRegisterFor(typeof(HostCove<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCove<>)])]
[IocRegisterFor(typeof(HostTide<,>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleTide<,>)])]
[IocRegisterFor(typeof(HostQuay<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleQuay<>)])]
[IocRegisterFor(typeof(HostDefer<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleDefer<>)])]
public partial class ModuleFallbackContainer;
