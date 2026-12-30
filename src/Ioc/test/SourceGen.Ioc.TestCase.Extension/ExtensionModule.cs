using SourceGen.Ioc;
using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

// Only this attribute asks for the closed form: a test asks for it by ExtensionHost.TrayOfMark
[assembly: IocDiscover(typeof(IModuleTray<ExtensionMark>))]

// A concrete registration of this module for a closed form of an open registration of the imported module, with the
// same key. It suppresses the derived registration (Analysis.Model.spec, "Suppression"), and this module creates the
// instance itself
[assembly: IocRegisterFor(
    typeof(KeyedTray<ExtensionDraft>),
    ServiceLifetime.Scoped,
    ServiceTypes = [typeof(IModuleTray<ExtensionDraft>)],
    Key = ModuleKit.Single,
    Tags = [ModuleTags.Module])]

namespace SourceGen.Ioc.TestCase.Extension;

/// <summary>
/// A module that imports <see cref="TestCaseModule"/>. It closes the open registrations of that module with its own
/// internal types: its closing entries and decorator entries call the generic entries of that module (Module.Output.spec,
/// "Closing entry", "Decorator entry"). Each registration has <see cref="ModuleTags.Module"/>, as the registrations of
/// the imported module have: a derived registration has the tags of its open registration, so one tag gives a
/// composition root the two modules together.
/// </summary>
[IocModule]
[IocImportModule(typeof(TestCaseModule))]
public partial class ExtensionModule;

/// <summary>The keys, the types and the helpers that the tests of this module use.</summary>
public static class ExtensionHost
{
    /// <summary>The key of the registrations of this module for a service type of the imported module.</summary>
    public const string Own = "own";

    public const string Left = "left";

    public const string Right = "right";

    /// <summary>Gets the type that only <c>IocDiscover</c> of this module asks for. This module closes it.</summary>
    public static Type TrayOfMark => typeof(IModuleTray<ExtensionMark>);

    /// <summary>Gets a closed implementation type that is internal to the imported module. This module cannot write it.</summary>
    public static Type VatOfDto => ModuleHidden.VatOf<ExtensionDto>();

    /// <summary>
    /// Adds the optional dependencies of the closed forms with the internal type arguments of this module. Only the host
    /// supplies them, and it cannot write these types.
    /// </summary>
    public static void AddExternalServices(IServiceCollection services)
    {
        services.AddSingleton<IHostLog<ExtensionDto>>(new ExternalLog<ExtensionDto>());
        services.AddSingleton<IHostLog<ExtensionPoint>>(new ExternalLog<ExtensionPoint>());
        services.AddSingleton(new ExtensionDto("external"));
        services.AddSingleton(typeof(ExtensionPoint), new ExtensionPoint(7));
    }

    internal static string Name<T>() => typeof(T).Name;

    internal static string NameOf(object? value) => value?.GetType().Name ?? "null";

    private sealed class ExternalLog<T> : IHostLog<T>;
}

/// <summary>An internal type argument: only this module can write a type that has it.</summary>
internal sealed class ExtensionDto(string name)
{
    public override string ToString() => name;
}

/// <summary>An internal value type as a type argument.</summary>
internal readonly record struct ExtensionPoint(int X)
{
    public override string ToString() => $"point:{X}";
}

/// <summary>
/// An internal type argument that only a resolve call of this module asks for. This module registers the type and a
/// log of it, so each composition root has a registration for these optional dependencies of the closed form.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, Tags = [ModuleTags.Module])]
internal sealed class ExtensionMemo
{
    public override string ToString() => "memo";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHostLog<ExtensionMemo>)], Tags = [ModuleTags.Module])]
internal sealed class MemoLog : IHostLog<ExtensionMemo>;

/// <summary>An internal type argument that only <c>IocDiscover</c> of this module asks for.</summary>
internal sealed class ExtensionMark;

/// <summary>An internal type argument of a closed form that has a concrete registration of this module.</summary>
internal sealed class ExtensionDraft;
