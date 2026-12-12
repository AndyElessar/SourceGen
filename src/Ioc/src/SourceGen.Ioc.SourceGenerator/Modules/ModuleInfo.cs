using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Modules;

/// <summary>
/// The module info (Module.Json.spec): the content of the JSON string on the carrier type. The writer writes it, and
/// the reader gives it. It holds only what the JSON holds: the importer resolves the types and builds the instance
/// definitions from it.
/// </summary>
/// <param name="Version">The format version.</param>
/// <param name="Imports">The module classes that the module imports at assembly scope.</param>
/// <param name="Demands">The demands of the assembly that belong to no instance definition.</param>
/// <param name="Definitions">The instance definitions, in the order of the module info.</param>
/// <param name="Types">The type entries.</param>
internal sealed record ModuleInfo(
    int Version,
    ImmutableEquatableArray<TypeRef> Imports,
    ImmutableEquatableArray<ModuleDemand> Demands,
    ImmutableEquatableArray<ModuleDefinition> Definitions,
    ImmutableEquatableArray<ModuleTypeEntry> Types)
{
    /// <summary>The format version that this generator writes and reads.</summary>
    public const int CurrentVersion = 1;
}

/// <summary>The key state of a demand (Module.Json.spec, "Demands").</summary>
internal enum DemandMode
{
    /// <summary>No key.</summary>
    None,

    /// <summary>A specified key.</summary>
    Key,

    /// <summary>All keyed registrations of the type.</summary>
    AllKeyed,
}

/// <summary>A demand (Module.Json.spec, "Demands").</summary>
/// <param name="Type">The requested type. It can be a wrapper type.</param>
/// <param name="Mode">The key state.</param>
/// <param name="Key">The key, only for <see cref="DemandMode.Key"/>.</param>
internal sealed record ModuleDemand(TypeRef Type, DemandMode Mode = DemandMode.None, ModuleKey? Key = null);

/// <summary>A key (Module.Json.spec, "Key").</summary>
/// <param name="Kind">The kind of the key.</param>
/// <param name="Type">For a value key, the type of the value. For a symbol key, the type that contains the member.</param>
/// <param name="Text">For a value key, the text of the value. For a symbol key, the member name.</param>
/// <param name="ValueType">For a symbol key, the declared type of the member. <see langword="null"/> for a value key.</param>
internal sealed record ModuleKey(KeyKind Kind, TypeRef Type, string Text, TypeRef? ValueType);

/// <summary>A disposal state of an instance definition or a decorator (Module.Json.spec, "Instance definitions").</summary>
internal enum ModuleDisposal
{
    /// <summary>No disposal is necessary.</summary>
    No,

    /// <summary>Dispose.</summary>
    Yes,

    /// <summary>Check at run time. Only for a factory.</summary>
    Runtime,
}

/// <summary>The ref kind of a parameter of a factory method in its id.</summary>
internal enum ModuleRefKind
{
    /// <summary>A parameter by value.</summary>
    None,

    /// <summary><c>in</c>.</summary>
    In,

    /// <summary><c>ref readonly</c>.</summary>
    RefReadonly,

    /// <summary><c>ref</c>.</summary>
    Ref,

    /// <summary><c>out</c>.</summary>
    Out,
}

/// <summary>The id of an instance definition (Module.Json.spec, "Instance definitions"). Its form follows the kind.</summary>
/// <param name="Type">The implementation type, or the type that contains the factory method or the instance member.</param>
/// <param name="Member">The name of the factory method or of the instance member. <see langword="null"/> for an implementation.</param>
internal sealed record ModuleId(TypeRef Type, string? Member = null)
{
    /// <summary>Gets the number of type parameters of the factory method.</summary>
    public int Arity { get; init; }

    /// <summary>Gets the parameter types of the factory method.</summary>
    public ImmutableEquatableArray<TypeRef> Parameters { get; init; } = [];

    /// <summary>
    /// Gets the ref kind of each parameter of the factory method. It MUST have one value for each parameter: the writer
    /// omits a list of <see cref="ModuleRefKind.None"/> values, and the reader gives that list back.
    /// </summary>
    public ImmutableEquatableArray<ModuleRefKind> RefKinds { get; init; } = [];

    /// <summary>
    /// Gets the type arguments of a derived registration of a generic factory method, or <see langword="null"/>. It is
    /// never empty: the reader reads an empty list as <see langword="null"/>.
    /// </summary>
    public ImmutableEquatableArray<TypeRef>? Arguments { get; init; }
}

/// <summary>An instance definition (Module.Json.spec, "Instance definitions").</summary>
/// <param name="Kind">The kind of the source.</param>
/// <param name="Id">The id.</param>
/// <param name="Lifetime">The lifetime.</param>
/// <param name="Entry">The method name of the construction entry.</param>
internal sealed record ModuleDefinition(SourceKind Kind, ModuleId Id, Lifetime Lifetime, string Entry)
{
    /// <summary>Gets whether this is a derived registration that the module closes itself.</summary>
    public bool Derived { get; init; }

    /// <summary>Gets the key, or <see langword="null"/> for no key.</summary>
    public ModuleKey? Key { get; init; }

    /// <summary>Gets the instance type of a factory or an instance. <see langword="null"/> for an implementation.</summary>
    public TypeRef? InstanceType { get; init; }

    /// <summary>Gets the service types. For an implementation, the implementation type itself is not in the list.</summary>
    public ImmutableEquatableArray<TypeRef> ServiceTypes { get; init; } = [];

    /// <summary>Gets the tags.</summary>
    public ImmutableEquatableArray<string> Tags { get; init; } = [];

    /// <summary>Gets whether the instance itself is asynchronous. The decorators do not count.</summary>
    public bool Async { get; init; }

    /// <summary>Gets the disposal state for <c>IDisposable</c>.</summary>
    public ModuleDisposal Disposable { get; init; }

    /// <summary>Gets the disposal state for <c>IAsyncDisposable</c>.</summary>
    public ModuleDisposal AsyncDisposable { get; init; }

    /// <summary>Gets the type parameters of an open registration, or <see langword="null"/>. It is never empty.</summary>
    public ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters { get; init; }

    /// <summary>Gets the dependencies, in the parameter order of the entry.</summary>
    public ImmutableEquatableArray<ModuleDependency> Dependencies { get; init; } = [];

    /// <summary>Gets the decorators. The first one is the outermost layer.</summary>
    public ImmutableEquatableArray<ModuleDecorator> Decorators { get; init; } = [];
}

/// <summary>A type parameter of an open registration or of a generic decorator (Module.Json.spec, "Type parameters").</summary>
/// <param name="Name">The name.</param>
/// <param name="Constraints">The constraints, in the order of the module info.</param>
internal sealed record ModuleTypeParameter(string Name, ImmutableEquatableArray<ModuleConstraint> Constraints);

/// <summary>The kind of a constraint of a type parameter.</summary>
internal enum ConstraintKind
{
    /// <summary><c>class</c>.</summary>
    Class,

    /// <summary><c>struct</c>.</summary>
    Struct,

    /// <summary><c>unmanaged</c>.</summary>
    Unmanaged,

    /// <summary><c>notnull</c>.</summary>
    NotNull,

    /// <summary><c>new()</c>.</summary>
    New,

    /// <summary><c>allows ref struct</c>.</summary>
    AllowsRefStruct,

    /// <summary>A type constraint.</summary>
    Type,
}

/// <summary>A constraint of a type parameter.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Type">The type of a type constraint, or <see langword="null"/>.</param>
internal sealed record ModuleConstraint(ConstraintKind Kind, TypeRef? Type = null);

/// <summary>A dependency (Module.Json.spec, "Dependencies").</summary>
/// <param name="Type">The requested type.</param>
/// <param name="Name">The name of the parameter or the member, for diagnostic messages.</param>
internal sealed record ModuleDependency(TypeRef Type, string Name)
{
    /// <summary>Gets the key, or <see langword="null"/> for no key.</summary>
    public ModuleKey? Key { get; init; }

    /// <summary>Gets whether the dependency is optional.</summary>
    public bool Optional { get; init; }

    /// <summary>Gets whether the dependency is a constructor parameter.</summary>
    public bool Constructor { get; init; }

    /// <summary>Gets whether the parameter of a decorator has <c>[ServiceKey]</c>.</summary>
    public bool ServiceKey { get; init; }
}

/// <summary>A decorator (Module.Json.spec, "Decorators").</summary>
/// <param name="Type">The decorator type. A generic decorator is an unbound generic.</param>
/// <param name="Entry">The method name of the decorator entry.</param>
/// <param name="Dependencies">The parameters of the constructor and the injected members, in the parameter order of the entry.</param>
/// <param name="Chains">The service types that the decorator can apply to.</param>
internal sealed record ModuleDecorator(TypeRef Type, string Entry, ImmutableEquatableArray<ModuleDependency> Dependencies, ImmutableEquatableArray<ModuleChain> Chains)
{
    /// <summary>Gets the type parameters of a generic decorator, or <see langword="null"/>. It is never empty.</summary>
    public ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters { get; init; }

    /// <summary>Gets whether the decorator has an asynchronous injection method.</summary>
    public bool Async { get; init; }

    /// <summary>Gets the disposal state for <c>IDisposable</c>.</summary>
    public ModuleDisposal Disposable { get; init; }

    /// <summary>Gets the disposal state for <c>IAsyncDisposable</c>.</summary>
    public ModuleDisposal AsyncDisposable { get; init; }
}

/// <summary>A parameter of a decorator that can be the inner parameter for a service type.</summary>
/// <param name="Service">The index in the service types of the instance definition.</param>
/// <param name="Inner">The index in the dependencies of the decorator.</param>
internal readonly record struct ModuleChain(int Service, int Inner);

/// <summary>A type entry (Module.Json.spec, "Type entries").</summary>
/// <param name="Type">The inaccessible type.</param>
/// <param name="Entry">The name of the entry method that returns <c>System.Type</c>.</param>
internal sealed record ModuleTypeEntry(TypeRef Type, string Entry)
{
    /// <summary>Gets the method name of the wrapper entry, or <see langword="null"/>.</summary>
    public string? Wrap { get; init; }

    /// <summary>Gets the index of the instance definition that owns the entry, or <see langword="null"/>.</summary>
    public int? Definition { get; init; }

    /// <summary>Gets the index of the decorator of that instance definition that owns the entry, or <see langword="null"/>.</summary>
    public int? Decorator { get; init; }
}
