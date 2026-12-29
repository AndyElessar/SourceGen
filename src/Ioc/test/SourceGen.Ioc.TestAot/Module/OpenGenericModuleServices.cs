using System.Diagnostics.CodeAnalysis;
using SourceGen.Ioc;
using SourceGen.Ioc.TestAot.Module;
using SourceGen.Ioc.TestCase;

// Only this attribute asks for the type: the test hides its request from the generator
[assembly: IocDiscover(typeof(IModuleStage<List<HostMarked>>))]

// A concrete registration of the composition root for a closed form of a public open registration of the module. It
// suppresses the derived registration (Analysis.Model.spec, "Suppression")
[assembly: IocRegisterFor(typeof(ModuleLink<long, long>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLink<long, long>)], Tags = [ModuleTags.Module])]

namespace SourceGen.Ioc.TestAot.Module;

// The type arguments and the dependency sites of the composition root for the open registrations of the module. Each
// registration has ModuleTags.Module for the service collection extension, and the two containers of the module
// register it themselves

/// <summary>A public type argument: a class with a public constructor without parameters.</summary>
public sealed class HostMarked : IModuleMarked;

/// <summary>
/// An internal type argument of the composition root. The composition root can write it, so it closes the open
/// registrations of the module with it. A record implements <see cref="IEquatable{T}"/>, and this one has no
/// constructor without parameters.
/// </summary>
internal sealed record HostHidden(string Name) : IModuleMarked;

/// <summary>An internal value type that is not an unmanaged type.</summary>
internal readonly record struct HostPoint(string Label) : IModuleMarked;

/// <summary>A type argument with the base class of a constraint, and a public constructor without parameters.</summary>
public class HostShape : ModuleShape;

/// <summary>A <see langword="required"/> member: the type does not fit <c>new()</c>, although it has the constructor.</summary>
public class HostRequired : ModuleShape
{
    public required string Name { get; init; }
}

/// <summary>The constructor sets the inherited <see langword="required"/> member, so the type fits <c>new()</c>.</summary>
public sealed class HostSetsRequired : HostRequired
{
    [SetsRequiredMembers]
    public HostSetsRequired() => Name = "set";
}

/// <summary>It only inherits the <see langword="required"/> member: the type does not fit <c>new()</c>.</summary>
public sealed class HostInheritsRequired : HostRequired;

/// <summary>A value type with a <see langword="required"/> member does not fit <c>new()</c>.</summary>
public struct HostRequiredValue
{
    public required int Value;
}

/// <summary>A ref struct that implements the interface of a constraint.</summary>
public ref struct HostSpan : IModuleMarked;

/// <summary>A ref struct without an interface.</summary>
public ref struct HostBareSpan;

/// <summary>A concrete registration of the composition root for a closed service type of the module.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<Guid>)], Tags = [ModuleTags.Module])]
public sealed class HostGuidCrate : IModuleCrate<Guid>
{
    public string Describe() => "host-crate";
}

/// <summary>The collections of the closed forms of the crates.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostCrateLists(
    IEnumerable<IModuleCrate<string>> strings,
    IEnumerable<IModuleCrate<Guid>> guids,
    IEnumerable<IModuleCrate<byte>> bytes,
    IReadOnlyDictionary<string, IModuleCrate<int>> dictionary,
    IReadOnlyDictionary<string, IModuleCrate<string>> stringDictionary,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IModuleCrate<int>> anyKey,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IModuleCrate<string>> stringAnyKey)
{
    public string Strings => Describe(strings);

    public string Guids => Describe(guids);

    public IEnumerable<IModuleCrate<byte>> Bytes => bytes;

    public IReadOnlyDictionary<string, IModuleCrate<int>> Dictionary => dictionary;

    /// <summary>Gets the text of each crate of the dictionary, with the keys in order.</summary>
    public string StringDictionary
        => string.Join(";", stringDictionary.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));

    public string AnyKey => Describe(anyKey);

    public string StringAnyKey => Describe(stringAnyKey);

    private static string Describe<T>(IEnumerable<IModuleCrate<T>> crates) => string.Join(";", crates.Select(static crate => crate.Describe()));
}

/// <summary>
/// The rules of each type argument. A rule is in a dictionary only when the type argument fits the constraint of its
/// open registration, and its key is the name of that constraint.
/// </summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
internal sealed class HostRulePanel(
    IReadOnlyDictionary<string, IModuleRule<int>> ofInt32,
    IReadOnlyDictionary<string, IModuleRule<string>> ofString,
    IReadOnlyDictionary<string, IModuleRule<int?>> ofNullable,
    IReadOnlyDictionary<string, IModuleRule<HostMarked>> ofMarked,
    IReadOnlyDictionary<string, IModuleRule<HostHidden>> ofHidden,
    IReadOnlyDictionary<string, IModuleRule<ModuleLevel>> ofLevel,
    IReadOnlyDictionary<string, IModuleRule<HostPoint>> ofPoint,
    IReadOnlyDictionary<string, IModuleRule<List<HostMarked>>> ofList,
    IReadOnlyDictionary<string, IModuleRule<HostPoint?>> ofNullablePoint,
    IReadOnlyDictionary<string, IModuleRule<ModuleShape>> ofBase,
    IReadOnlyDictionary<string, IModuleRule<HostShape>> ofShape,
    IReadOnlyDictionary<string, IModuleRule<HostRequired>> ofRequired,
    IReadOnlyDictionary<string, IModuleRule<HostSetsRequired>> ofSetsRequired,
    IReadOnlyDictionary<string, IModuleRule<HostInheritsRequired>> ofInheritsRequired,
    IReadOnlyDictionary<string, IModuleRule<HostRequiredValue>> ofRequiredValue,
    IReadOnlyDictionary<string, IModuleRefRule<HostSpan>> ofSpan,
    IReadOnlyDictionary<string, IModuleRefRule<HostBareSpan>> ofBareSpan,
    IReadOnlyDictionary<string, IModuleRefRule<int>> refOfInt32,
    IReadOnlyDictionary<string, IModuleRefRule<HostMarked>> refOfMarked,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IModuleRule<int>> anyKey)
{
    public string OfInt32 => Keys(ofInt32);

    public string OfString => Keys(ofString);

    public string OfNullable => Keys(ofNullable);

    public string OfMarked => Keys(ofMarked);

    public string OfHidden => Keys(ofHidden);

    public string OfLevel => Keys(ofLevel);

    public string OfPoint => Keys(ofPoint);

    public string OfList => Keys(ofList);

    public string OfNullablePoint => Keys(ofNullablePoint);

    public string OfBase => Keys(ofBase);

    public string OfShape => Keys(ofShape);

    public string OfRequired => Keys(ofRequired);

    public string OfSetsRequired => Keys(ofSetsRequired);

    public string OfInheritsRequired => Keys(ofInheritsRequired);

    public string OfRequiredValue => Keys(ofRequiredValue);

    public string OfSpan => Keys(ofSpan);

    public string OfBareSpan => Keys(ofBareSpan);

    public string RefOfInt32 => Keys(refOfInt32);

    public string RefOfMarked => Keys(refOfMarked);

    /// <summary>Gets the names of the types of the rules of <see cref="int"/>, in the order of the collection.</summary>
    public string AnyKey => string.Join(",", anyKey.Select(static rule => rule.GetType().Name));

    /// <summary>The order of a dictionary has no meaning, so the text has the keys in order.</summary>
    private static string Keys<TRule>(IReadOnlyDictionary<string, TRule> rules)
        where TRule : class
        => string.Join(",", rules.Select(static pair => IsTheRuleOf(pair.Key, pair.Value) ? pair.Key : $"{pair.Key}!").Order(StringComparer.Ordinal));

    /// <summary>The name of the implementation type of each rule starts with its key: <c>hidden-class</c> is the key of <c>HiddenClassRule</c>.</summary>
    private static bool IsTheRuleOf(string key, object rule)
        => rule.GetType().Name.StartsWith($"{key.Replace("-", string.Empty, StringComparison.Ordinal)}Rule", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The links of each pair of type arguments. The constraint of the two open registrations is between their type parameters.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
internal sealed class HostLinkLists(
    IEnumerable<IModuleLink<string, object>> reference,
    IEnumerable<IModuleLink<object, string>> reversed,
    IEnumerable<IModuleLink<int, object>> boxed,
    IEnumerable<IModuleLink<int, long>> numeric,
    IEnumerable<IModuleLink<HostHidden, IModuleMarked>> hidden,
    IEnumerable<IModuleLink<long, long>> same)
{
    public string Reference => Names(reference);

    public string Reversed => Names(reversed);

    public string Boxed => Names(boxed);

    public string Numeric => Names(numeric);

    public string Hidden => Names(hidden);

    public IModuleLink<long, long>[] Same => [.. same];

    private static string Names<TFrom, TTo>(IEnumerable<IModuleLink<TFrom, TTo>> links) => string.Join(",", links.Select(static link => link.GetType().Name));
}

/// <summary>
/// The tasks of the asynchronous open registrations, generic factory methods and generic decorators, one <c>Func</c>
/// for each closed type: a test creates only what it needs.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
internal sealed class HostGenericTasks(
    Func<Task<IModuleLoader<int>>> loader,
    Func<Task<IModuleLoader<HostHidden>>> hiddenLoader,
    [IocInject(Key = ModuleGenerics.Async)] Func<Task<IModuleLens<int>>> lens,
    [IocInject(Key = ModuleGenerics.Async)] Func<Task<IModuleLens<HostHidden>>> hiddenLens,
    Func<Task<IModuleDrain<int>>> drain,
    Func<Task<IModuleDrain<HostHidden>>> hiddenDrain)
{
    public Func<Task<IModuleLoader<int>>> Loader => loader;

    public Func<Task<IModuleLoader<HostHidden>>> HiddenLoader => hiddenLoader;

    public Func<Task<IModuleLens<int>>> Lens => lens;

    public Func<Task<IModuleLens<HostHidden>>> HiddenLens => hiddenLens;

    public Func<Task<IModuleDrain<int>>> Drain => drain;

    public Func<Task<IModuleDrain<HostHidden>>> HiddenDrain => hiddenDrain;
}

/// <summary>A wrapper type of a chain with generic decorators. It does not make MS.DI resolve the service type itself.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostPipePanel(Lazy<IModulePipe<int>> lazy)
{
    public Lazy<IModulePipe<int>> Lazy => lazy;
}

/// <summary>The chains of a closed service type that has a derived registration and a concrete registration.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostPipeLists(IEnumerable<IModulePipe<long>> ofInt64)
{
    public string OfInt64 => string.Join(";", ofInt64.Select(static pipe => pipe.Describe()));
}

[IocRegisterFor(typeof(HostGuidCrate), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<Guid>)])]
[IocRegisterFor(typeof(ModuleLink<long, long>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLink<long, long>)])]
[IocRegisterFor(typeof(HostCrateLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostRulePanel), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostLinkLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostGenericTasks), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPipePanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPipeLists), ServiceLifetime.Transient)]
public partial class ModuleContainer;

[IocRegisterFor(typeof(HostGuidCrate), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleCrate<Guid>)])]
[IocRegisterFor(typeof(ModuleLink<long, long>), ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleLink<long, long>)])]
[IocRegisterFor(typeof(HostCrateLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostRulePanel), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostLinkLists), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostGenericTasks), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPipePanel), ServiceLifetime.Scoped)]
[IocRegisterFor(typeof(HostPipeLists), ServiceLifetime.Transient)]
public partial class ModuleFallbackContainer;
