using System.Diagnostics.CodeAnalysis;
using SourceGen.Ioc;

namespace SourceGen.Ioc.TestCase;

// Open registrations whose type parameters have DynamicallyAccessedMembersAttribute (Module.Output.spec, "Type parameters
// of a generic entry"; ADR IocRewrite/0040). The generic entries copy the annotation. The composition root then closes
// them with its own types, and the trimmer keeps the members of those types. No other code uses those members.

/// <summary>The key and the helpers of the annotated open registrations.</summary>
public static class ModuleMembers
{
    public const string Made = "made";

    public const DynamicallyAccessedMemberTypes Kept = DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties;

    /// <summary>Gets the number of public properties of <typeparamref name="T"/> and the name of a new instance.</summary>
    public static string Describe<[DynamicallyAccessedMembers(Kept)] T>()
        => $"{typeof(T).GetProperties().Length}:{Create<T>()}";

    /// <summary>Gets the name of a new instance of <typeparamref name="T"/>.</summary>
    public static string Create<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>()
        => Activator.CreateInstance(typeof(T))!.GetType().Name;
}

/// <summary>A service of annotated open registrations of the module.</summary>
public interface IModuleMold<T> : IModuleText;

/// <summary>
/// An internal implementation type with an annotation: the composition root never writes the closed type, so only the
/// annotation of the generic entry tells the trimmer which members to keep.
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleMold<>)], Decorators = [typeof(ModuleMoldTrim<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleMold<[DynamicallyAccessedMembers(ModuleMembers.Kept)] T> : IModuleMold<T>
{
    public string Describe() => $"mold<{ModuleMembers.Describe<T>()}>";
}

/// <summary>A generic decorator with an annotation of its own.</summary>
internal sealed class ModuleMoldTrim<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(IModuleMold<T> inner) : IModuleMold<T>
{
    public string Describe() => $"trim[{typeof(T).GetFields().Length}]({inner.Describe()})";
}

/// <summary>A service of an open registration that has no annotation of its own.</summary>
public interface IModuleReader<T> : IModuleText;

/// <summary>An internal annotated type: the generic entries of an open registration that depends on it write its closed form.</summary>
internal interface IModuleGauge<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>
{
    int Count();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleGauge<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleGauge<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T> : IModuleGauge<T>
{
    public int Count() => typeof(T).GetProperties().Length;
}

/// <summary>
/// The type parameter has no annotation, and the code of this class needs none. The type entries and the wrapper
/// entries of its dependencies write <c>IModuleGauge&lt;T&gt;</c>, so the generic entries take the annotation of that type.
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleReader<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleReader<T>(IModuleGauge<T> gauge, Lazy<IModuleGauge<T>> lazy) : IModuleReader<T>
{
    public string Describe() => $"reader<{gauge.Count()},{lazy.Value.Count()}>";
}

public static class ModuleMolds
{
    /// <summary>A generic factory method with an annotation.</summary>
    [IocFactory(ServiceLifetime.Transient, Key = ModuleMembers.Made, Tags = [ModuleTags.Module])]
    public static IModuleMold<T> Make<[DynamicallyAccessedMembers(ModuleMembers.Kept)] T>() => new ModuleMold<T>();
}
