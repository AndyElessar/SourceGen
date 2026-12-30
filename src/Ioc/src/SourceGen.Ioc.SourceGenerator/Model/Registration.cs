namespace SourceGen.Ioc.Model;

/// <summary>The lifetime of an instance definition. The values are the same as <c>ServiceLifetime</c>.</summary>
internal enum Lifetime
{
    /// <summary>One instance for the root.</summary>
    Singleton = 0,

    /// <summary>One instance for each scope.</summary>
    Scoped = 1,

    /// <summary>A new instance for each resolution.</summary>
    Transient = 2,
}

/// <summary>The disposal kind of the object that a source gives (Analysis.Model.spec, "Disposal kind").</summary>
[Flags]
internal enum Disposal
{
    /// <summary>No disposal is necessary.</summary>
    None = 0,

    /// <summary>The type implements <c>IDisposable</c>.</summary>
    Sync = 1,

    /// <summary>The type implements <c>IAsyncDisposable</c>.</summary>
    Async = 2,

    /// <summary>
    /// The return type of a factory does not show whether the object implements one of the interfaces: the disposal
    /// tests the type of the object at run time.
    /// </summary>
    Runtime = 4,
}

/// <summary>The kind of the source of an instance definition (Constitution, "Terms").</summary>
internal enum SourceKind
{
    /// <summary>An implementation type, created with <c>new</c>.</summary>
    Implementation,

    /// <summary>A static factory method.</summary>
    Factory,

    /// <summary>A static field or property that holds the instance.</summary>
    Instance,
}

/// <summary>
/// The source of an instance definition. With the key, it is the identity of the instance definition (Analysis.Model.spec,
/// "Identity").
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="Type">The implementation type, or the type that contains the factory method or the instance member.</param>
/// <param name="Member">The name of the factory method or of the instance member. Empty for an implementation type.</param>
/// <param name="Parameters">The parameters of the factory method. Empty for the other kinds.</param>
/// <param name="Arity">The number of type parameters of the factory method.</param>
/// <param name="Arguments">
/// The type arguments of a derived registration of a generic factory method. <see langword="null"/> for the open
/// registration itself and for the other sources.
/// </param>
internal sealed record DefinitionSource(SourceKind Kind, NamedTypeRef Type, string Member, ImmutableEquatableArray<SourceParameter> Parameters, int Arity = 0, ImmutableEquatableArray<TypeRef>? Arguments = null)
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DefinitionSource"/> class for a <c>with</c> expression. It copies the
    /// members but not the cached strings: the copy can have other members, so it builds its own.
    /// </summary>
    /// <param name="original">The original.</param>
    private DefinitionSource(DefinitionSource original)
    {
        Kind = original.Kind;
        Type = original.Type;
        Member = original.Member;
        Parameters = original.Parameters;
        Arity = original.Arity;
        Arguments = original.Arguments;
    }

    /// <summary>
    /// Gets a value indicating whether the source is a template that closing makes derived registrations from: an
    /// unbound generic implementation type, or a generic factory method without type arguments.
    /// </summary>
    public bool IsOpen => Kind switch
    {
        SourceKind.Implementation => Type.IsUnboundGeneric,
        SourceKind.Factory => Arity > 0 && Arguments is null,
        _ => false,
    };

    /// <summary>
    /// Gets the source of the open registration that a derived registration comes from, or the source itself. The
    /// dependency sites of a derived registration are the sites of its open registration.
    /// </summary>
    public DefinitionSource Open => this switch
    {
        { Kind: SourceKind.Implementation, Type.Arguments: not null } => Of(Type.Definition),
        { Kind: SourceKind.Factory, Arguments: not null } => this with { Arguments = null },
        _ => this,
    };

    /// <summary>Gets the source of an implementation type.</summary>
    /// <param name="implementation">The implementation type.</param>
    /// <returns>The source.</returns>
    public static DefinitionSource Of(NamedTypeRef implementation) => new(SourceKind.Implementation, implementation, string.Empty, []);

    /// <summary>
    /// Gets the sort name (Analysis.Model.spec, "Ordering"): the sort name of the implementation type,
    /// <c>{containing type}.{method name}({parameter type,...})</c> for a factory, <c>{containing type}.{member name}</c>
    /// for an instance. A derived registration of a generic factory method has its type arguments after the method
    /// name, and in place of the type parameters in the parameter types.
    /// </summary>
    /// <remarks>The string is built on the first read and cached. The cache is not part of the equality.</remarks>
    public string SortName => field ??= Build(withAssembly: false);

    /// <summary>Gets the sort name written with the full canonical strings, which the ordering compares last.</summary>
    /// <remarks>The string is built on the first read and cached. The cache is not part of the equality.</remarks>
    public string CanonicalString => field ??= Build(withAssembly: true);

    /// <summary>Compares by value. The cached strings are not part of the equality.</summary>
    /// <param name="other">The other source.</param>
    /// <returns>Whether the sources are equal.</returns>
    public bool Equals(DefinitionSource? other)
        => other is not null && Kind == other.Kind && Arity == other.Arity && Member == other.Member && Type.Equals(other.Type) && Parameters.Equals(other.Parameters)
            && (Arguments is null ? other.Arguments is null : other.Arguments is not null && Arguments.Equals(other.Arguments));

    /// <inheritdoc/>
    public override int GetHashCode() => ((((((int)Kind * 397) ^ Type.GetHashCode()) * 397) ^ Member.GetHashCode()) * 397) ^ (Arguments?.GetHashCode() ?? 0);

    private string Build(bool withAssembly)
    {
        string type = withAssembly ? Type.CanonicalString : Type.SortName;
        return Kind switch
        {
            SourceKind.Implementation => type,
            SourceKind.Factory => $"{type}.{Member}{(Arity > 0 ? $"`{Arity}" : string.Empty)}{(Arguments is null ? string.Empty : $"<{string.Join(",", Arguments.Select(Name))}>")}({string.Join(",", Parameters.Select(p => p.Prefix + Name(Close(p.Type))))})",
            _ => $"{type}.{Member}",
        };

        string Name(TypeRef reference) => withAssembly ? reference.CanonicalString : reference.SortName;
    }

    /// <summary>A parameter type with the type arguments of a derived registration in place of the type parameters.</summary>
    private TypeRef Close(TypeRef type) => Arguments is null ? type : type switch
    {
        TypeParameterRef parameter when parameter.Index < Arguments.Length => Arguments[parameter.Index],
        ArrayTypeRef array => array with { Element = Close(array.Element) },
        NamedTypeRef { Arguments: { } own } named => named with { Arguments = own.Select(Close).ToImmutableEquatableArray() },
        _ => type,
    };
}

/// <summary>A parameter of a factory method in the identity of its source.</summary>
/// <param name="Type">The parameter type.</param>
/// <param name="Prefix">The ref kind: empty, <c>in </c>, <c>ref readonly </c>, <c>ref </c>, or <c>out </c>.</param>
internal readonly record struct SourceParameter(TypeRef Type, string Prefix)
{
    /// <summary>The prefix of a ref kind.</summary>
    /// <param name="kind">The ref kind of the parameter.</param>
    /// <returns>The prefix, or the empty string for a parameter that is passed by value.</returns>
    public static string PrefixOf(RefKind kind) => kind switch
    {
        RefKind.In => "in ",
        RefKind.RefReadOnlyParameter => "ref readonly ",
        RefKind.Ref => "ref ",
        RefKind.Out => "out ",
        _ => string.Empty,
    };
}

/// <summary>
/// How a closed definition or a decorator creates its object. The dependency graph reads only <see cref="Dependencies"/>,
/// and the mapping of a <c>Func</c> and the choice of the inner parameter read <see cref="ConstructorSites"/>. Only the
/// code that writes the creation reads the rest.
/// </summary>
internal closed record Creation
{
    /// <summary>Initializes a new instance of the <see cref="Creation"/> class.</summary>
    protected Creation()
    {
    }

    /// <summary>Gets all dependency sites, in the order of the creation.</summary>
    public abstract ImmutableEquatableArray<Dependency> Dependencies { get; }

    /// <summary>Gets the indexes in <see cref="Dependencies"/> of the constructor parameters, in their order.</summary>
    public abstract ImmutableEquatableArray<int> ConstructorSites { get; }

    /// <summary>Whether a step after <c>new</c> can throw, so that the caller must dispose the instance.</summary>
    public abstract bool HasStepsAfterNew { get; }

    /// <summary>Whether the creation awaits: it is written in an <c>async</c> method.</summary>
    public abstract bool HasAsyncMethod { get; }

    /// <summary>Copies the creation with each dependency changed, for example with the type arguments of a closed type.</summary>
    /// <param name="parameter">The change of a constructor parameter, with its position among the constructor parameters.</param>
    /// <param name="member">The change of another dependency.</param>
    /// <returns>The copy.</returns>
    public abstract Creation Select(Func<Dependency, int, Dependency> parameter, Func<Dependency, Dependency> member);

    /// <summary>
    /// The dependency site at <paramref name="index"/> of <see cref="Dependencies"/>, or <see langword="null"/> when the
    /// index is after the last site. <paramref name="index"/> then has the number of sites subtracted.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <param name="decorator">The decorator type without its type arguments, for a site of a decorator.</param>
    /// <returns>The site.</returns>
    public abstract SitePosition? SiteOf(ref int index, NamedTypeRef? decorator);
}

/// <summary>
/// How a source of this assembly creates its object (Annotations.spec, "Order"): the parameters of the selected
/// constructor and the injected members. The dependency graph reads only <see cref="Dependencies"/>, and the mapping of
/// a <c>Func</c> and the choice of the inner parameter read <see cref="ConstructorParameters"/>. Only the code that writes
/// the creation reads the steps.
/// </summary>
/// <param name="ConstructorParameters">The parameters of the selected constructor, in order.</param>
/// <param name="Members">The injected members, in the order of the steps (Annotations.spec, "Order").</param>
internal sealed record SourceCreation(ImmutableEquatableArray<Dependency> ConstructorParameters, ImmutableEquatableArray<InjectedMember> Members) : Creation
{
    /// <summary>Gets the creation without parameters and members: a factory without parameters, an instance, or an invalid declaration.</summary>
    public static SourceCreation Empty { get; } = new([], []);

    /// <summary>Gets the parameters of the selected constructor, in order.</summary>
    /// <remarks>A copy with other parameters builds its own <see cref="Dependencies"/>.</remarks>
    public ImmutableEquatableArray<Dependency> ConstructorParameters
    {
        get;
        init
        {
            field = value;
            dependencies = AllDependencies(value, Members);
            constructorSites = Sites(value);
        }
    } = ConstructorParameters;

    /// <summary>Gets the injected members, in the order of the steps.</summary>
    /// <remarks>A copy with other members builds its own <see cref="Dependencies"/>.</remarks>
    public ImmutableEquatableArray<InjectedMember> Members
    {
        get;
        init
        {
            field = value;
            dependencies = AllDependencies(ConstructorParameters, value);
        }
    } = Members;

    // Built with the creation, and again when a with expression gives a copy other parameters or members
    private ImmutableEquatableArray<Dependency> dependencies = AllDependencies(ConstructorParameters, Members);
    private ImmutableEquatableArray<int> constructorSites = Sites(ConstructorParameters);

    /// <summary>All dependency sites: the constructor parameters, then the dependencies of the members in their order.</summary>
    /// <remarks>
    /// The list is built with the creation, and again when a <c>with</c> expression gives a copy other parameters or
    /// members.
    /// </remarks>
    public override ImmutableEquatableArray<Dependency> Dependencies => dependencies;

    /// <summary>Gets the indexes of the constructor parameters: they come first in <see cref="Dependencies"/>.</summary>
    public override ImmutableEquatableArray<int> ConstructorSites => constructorSites;

    private static ImmutableEquatableArray<Dependency> AllDependencies(ImmutableEquatableArray<Dependency> parameters, ImmutableEquatableArray<InjectedMember> members)
        => [.. parameters, .. members.SelectMany(static m => m.Dependencies)];

    private static ImmutableEquatableArray<int> Sites(ImmutableEquatableArray<Dependency> parameters)
        => Enumerable.Range(0, parameters.Length).ToImmutableEquatableArray();

    /// <summary>Whether a step after <c>new</c> can throw: an assignment or an injection method.</summary>
    public override bool HasStepsAfterNew => Members.Any(static m => m.Kind != MemberKind.Initializer);

    /// <summary>Whether an injection method is asynchronous: the creation is written in an <c>async</c> method.</summary>
    public override bool HasAsyncMethod => Members.Any(static m => m.Kind == MemberKind.AsyncMethod);

    /// <summary>Copies the creation with each dependency changed, for example with the type arguments of a closed type.</summary>
    /// <param name="parameter">The change of a constructor parameter, with its position.</param>
    /// <param name="member">The change of a dependency of an injected member.</param>
    /// <returns>The copy.</returns>
    public override Creation Select(Func<Dependency, int, Dependency> parameter, Func<Dependency, Dependency> member)
        => new SourceCreation(
            ConstructorParameters.Select(parameter).ToImmutableEquatableArray(),
            Members.Select(m => m with { Dependencies = m.Dependencies.Select(member).ToImmutableEquatableArray() }).ToImmutableEquatableArray());

    /// <summary>
    /// The dependency site at <paramref name="index"/> of <see cref="Dependencies"/>, or <see langword="null"/> when the
    /// index is after the last site. <paramref name="index"/> then has the number of sites subtracted.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <param name="decorator">The decorator type without its type arguments, for a site of a decorator.</param>
    /// <returns>The site.</returns>
    public override SitePosition? SiteOf(ref int index, NamedTypeRef? decorator)
    {
        if(index < ConstructorParameters.Length)
        {
            return new SitePosition(-1, 0, index, decorator);
        }

        index -= ConstructorParameters.Length;
        foreach(InjectedMember member in Members)
        {
            if(index < member.Dependencies.Length)
            {
                return new SitePosition(member.Depth, member.Index, index, decorator);
            }

            index -= member.Dependencies.Length;
        }

        return null;
    }
}

/// <summary>
/// How an imported closed definition or decorator creates its object: a call of the entry of the module
/// (Module.Output.spec, "Construction entry", "How the importer uses entries"). The arguments follow
/// <see cref="Dependencies"/>: a required dependency is one argument, an optional one is a flag and a value.
/// </summary>
/// <param name="Module">The module class that has the entry.</param>
/// <param name="Entry">The name of the entry method in <c>__IocModule</c>.</param>
/// <param name="Dependencies">The dependencies of the module info, in the order of the parameters of the entry.</param>
/// <param name="ConstructorSites">The indexes of the dependencies that are constructor parameters (the <c>constructor</c> flag).</param>
/// <param name="IsAsync">Whether the entry returns a task (the <c>async</c> of the module info).</param>
internal sealed record EntryCreation(NamedTypeRef Module, string Entry, ImmutableEquatableArray<Dependency> Dependencies, ImmutableEquatableArray<int> ConstructorSites, bool IsAsync) : Creation
{
    /// <summary>Gets the dependencies, in the order of the parameters of the entry.</summary>
    public override ImmutableEquatableArray<Dependency> Dependencies { get; } = Dependencies;

    /// <summary>Gets the indexes of the dependencies that are constructor parameters.</summary>
    public override ImmutableEquatableArray<int> ConstructorSites { get; } = ConstructorSites;

    /// <summary>The entry disposes the instance itself when a step after <c>new</c> throws.</summary>
    public override bool HasStepsAfterNew => false;

    /// <inheritdoc/>
    public override bool HasAsyncMethod => IsAsync;

    /// <summary>
    /// Gets the type arguments of the call of a generic entry: closing gave them to an open registration of the module
    /// (Module.Output.spec, "How the importer uses entries"). <see langword="null"/> for an entry that is not generic.
    /// </summary>
    public ImmutableEquatableArray<TypeRef>? TypeArguments { get; init; }

    /// <summary>
    /// Gets a value indicating whether the entry returns <see cref="object"/> (or a task of it): the instance type, or
    /// the decorator type, is inaccessible in the module (Module.Output.spec, "Parameter types"). When the composition
    /// root writes that type, it casts the result (Module.Output.spec, "How the importer uses entries").
    /// </summary>
    public bool ReturnsObject { get; init; }

    /// <summary>
    /// Gets a value indicating whether the composition root generates the entry itself: a closing entry that calls an
    /// accept entry (Module.Output.spec, "Closing by the composition root"). <see cref="Module"/> is then the class that
    /// contains the entry class, and <see cref="Owner"/> is the module of the open registration.
    /// </summary>
    public bool IsOwnEntry { get; init; }

    /// <summary>
    /// Gets the module class of the open registration or of the decorator of an entry that the composition root
    /// generates itself, or <see langword="null"/> when it is of this assembly. A message names it.
    /// </summary>
    public NamedTypeRef? Owner { get; init; }

    /// <inheritdoc/>
    public override Creation Select(Func<Dependency, int, Dependency> parameter, Func<Dependency, Dependency> member)
    {
        Dependency[] dependencies = [.. Dependencies.Select(member)];
        for(int position = 0; position < ConstructorSites.Length; position++)
        {
            int site = ConstructorSites[position];
            dependencies[site] = parameter(Dependencies[site], position);
        }

        return new EntryCreation(Module, Entry, dependencies.ToImmutableEquatableArray(), ConstructorSites, IsAsync) { TypeArguments = TypeArguments, ReturnsObject = ReturnsObject, IsOwnEntry = IsOwnEntry, Owner = Owner };
    }

    /// <summary>The site of an imported dependency is its position among the parameters of the entry.</summary>
    /// <param name="index">The index.</param>
    /// <param name="decorator">The decorator type without its type arguments, for a site of a decorator.</param>
    /// <returns>The site.</returns>
    public override SitePosition? SiteOf(ref int index, NamedTypeRef? decorator)
    {
        if(index < Dependencies.Length)
        {
            return new SitePosition(-1, 0, index, decorator);
        }

        index -= Dependencies.Length;
        return null;
    }
}

/// <summary>
/// A registration declaration (Annotations.spec, "Registration declarations"), with its creation.
/// </summary>
/// <param name="Source">The source: the identity of the declaration, with the key.</param>
/// <param name="InstanceType">The type of the object that the source gives: the implementation type.</param>
/// <param name="Key">The key, or <see langword="null"/> for no key.</param>
/// <param name="Lifetime">The lifetime.</param>
/// <param name="ServiceTypes">The service types that the attribute gives. The implementation type itself is not in the list.</param>
/// <param name="Creation">The constructor parameters and the injected members.</param>
/// <param name="Disposal">The disposal kind of the object that the source gives.</param>
/// <param name="IsError">
/// Whether the declaration is invalid. It keeps only the valid service types and has no parameters. It makes the complete instance
/// definition an error node.
/// </param>
/// <param name="Decorators">The decorators, in the order of the attribute: the first one is the outermost layer.</param>
/// <param name="Scope">
/// The registration scope (Semantics.spec, "Registration scope"): the <c>ExplicitOnly</c> container class that has the
/// attribute, or <see langword="null"/> for the whole assembly.
/// </param>
/// <param name="Tags">The tags as a set: without repeated tags, in ordinal order. <see langword="null"/> for no tags.</param>
/// <param name="HasConstraints">
/// Whether a type parameter of an open implementation type, of a generic factory method, or of a decorator has a
/// constraint that closing must check.
/// </param>
/// <param name="IsAsyncFactory">
/// Whether the source is a factory method that returns <c>Task&lt;T&gt;</c>: <paramref name="InstanceType"/> is then <c>T</c>.
/// </param>
internal sealed record RegistrationDeclaration(
    DefinitionSource Source,
    TypeRef InstanceType,
    KeyRef? Key,
    Lifetime Lifetime,
    ImmutableEquatableArray<TypeRef> ServiceTypes,
    SourceCreation Creation,
    Disposal Disposal = Disposal.None,
    bool IsError = false,
    ImmutableEquatableArray<Decorator>? Decorators = null,
    NamedTypeRef? Scope = null,
    ImmutableEquatableArray<string>? Tags = null,
    bool HasConstraints = false,
    bool IsAsyncFactory = false)
{
    /// <summary>Gets the tags as a set: without repeated tags, in ordinal order. Or an empty list.</summary>
    public ImmutableEquatableArray<string> TagList => Tags ?? [];

    /// <summary>Gets the decorators, or an empty list.</summary>
    public ImmutableEquatableArray<Decorator> DecoratorList => Decorators ?? [];

    /// <summary>
    /// Gets the type parameters and their constraints of an open implementation type or a generic factory method, or
    /// <see langword="null"/>. It is never empty.
    /// </summary>
    public ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters { get; init; }

    /// <summary>Gets all service types: the implementation type itself first, then <see cref="ServiceTypes"/>.</summary>
    public IEnumerable<TypeRef> AllServiceTypes => Source.Kind == SourceKind.Implementation ? ServiceTypes.Prepend(InstanceType) : ServiceTypes;
}

/// <summary>A closed definition after merging: the input of the analysis and of the generated code.</summary>
/// <param name="Source">The source: the identity, with the key.</param>
/// <param name="InstanceType">The type of the object that the source gives: the implementation type.</param>
/// <param name="Key">The key, or <see langword="null"/> for no key.</param>
/// <param name="Lifetime">The lifetime.</param>
/// <param name="ServiceTypes">The service types: the implementation type first, then the others by sort name.</param>
/// <param name="Creation">The constructor parameters and the injected members.</param>
/// <param name="Disposal">The disposal kind of the object that the source gives.</param>
/// <param name="Decorators">
/// The decorators, in the order of the attribute: the first one is the outermost layer. After closing they have their
/// mapping (Analysis.Model.spec, "Mapping for a closed definition"), and an open generic decorator is closed: one
/// decorator for each set of type arguments that a decorator chain gives it.
/// </param>
/// <param name="Tags">The tags as a set, in ordinal order. <see langword="null"/> for no tags.</param>
/// <param name="IsDerived">Whether it is a derived registration: the result of an open registration with type arguments (Analysis.Model.spec, "Shape").</param>
/// <param name="SuppressorTags">
/// For a derived registration of the assembly view that has a suppressor with tags: the tags of the suppressor
/// (Analysis.Model.spec, "Suppression"). The derived registration exists only when none of them is selected.
/// <see langword="null"/> for a closed definition without a suppressor.
/// </param>
/// <param name="IsAsyncFactory">
/// Whether the source is a factory method that returns <c>Task&lt;T&gt;</c>: <paramref name="InstanceType"/> is then <c>T</c>.
/// </param>
internal sealed record ClosedDefinition(
    DefinitionSource Source,
    TypeRef InstanceType,
    KeyRef? Key,
    Lifetime Lifetime,
    ImmutableEquatableArray<TypeRef> ServiceTypes,
    Creation Creation,
    Disposal Disposal,
    ImmutableEquatableArray<Decorator> Decorators,
    ImmutableEquatableArray<string>? Tags = null,
    bool IsDerived = false,
    ImmutableEquatableArray<string>? SuppressorTags = null,
    bool IsAsyncFactory = false)
{
    /// <summary>
    /// Gets whether it is an open registration: a template that closing makes derived registrations from. It is not a
    /// node of the dependency graph (Analysis.Model.spec, "Shape").
    /// </summary>
    public bool IsOpen => Source.IsOpen;

    /// <summary>
    /// The number of type parameters of an open registration: of the open implementation type, or of the generic
    /// factory method.
    /// </summary>
    public int TypeParameterCount => Source.Kind == SourceKind.Factory ? Source.Arity : ((NamedTypeRef)InstanceType).Arguments?.Length ?? 0;

    /// <summary>
    /// Gets whether the definition has tags. In the assembly view such a definition is conditional: it can exist or not
    /// exist (Analysis.Model.spec, "Tags").
    /// </summary>
    public bool HasTags => Tags is { Length: > 0 };

    /// <summary>
    /// Gets whether the definition can exist or not exist in the assembly view: it has tags, or it is a derived
    /// registration that has a suppressor (Analysis.Model.spec, "Tags").
    /// </summary>
    public bool IsConditional => HasTags || SuppressorTags is not null;

    /// <summary>Whether a container with <paramref name="includeTags"/> has the definition (Semantics.spec, "Tags").</summary>
    /// <param name="includeTags">The tags that the container includes.</param>
    /// <returns>Whether the definition has no tags, or at least one of the tags.</returns>
    public bool IsIncludedBy(ImmutableEquatableArray<string> includeTags) => Tags is not { Length: > 0 } tags || tags.Any(includeTags.Contains);

    /// <summary>Gets the constructor parameters and the injected members.</summary>
    /// <remarks>A copy with another creation builds its own <see cref="Dependencies"/>.</remarks>
    public Creation Creation
    {
        get;
        init
        {
            field = value;
            Dependencies = AllDependencies(value, Decorators);
        }
    } = Creation;

    /// <summary>Gets the decorators, in the order of the attribute: the first one is the outermost layer.</summary>
    /// <remarks>A copy with other decorators builds its own <see cref="Dependencies"/>.</remarks>
    public ImmutableEquatableArray<Decorator> Decorators
    {
        get;
        init
        {
            field = value;
            Dependencies = AllDependencies(Creation, value);
        }
    } = Decorators;

    /// <summary>
    /// All dependency sites: the constructor parameters, then the dependencies of the members in their order, then the
    /// same for each decorator. An index into this list identifies a dependency site of the definition.
    /// </summary>
    /// <remarks>
    /// The list is built with the definition, and again when a <c>with</c> expression gives a copy another creation or
    /// other decorators.
    /// </remarks>
    public ImmutableEquatableArray<Dependency> Dependencies { get; private init; } = AllDependencies(Creation, Decorators);

    private static ImmutableEquatableArray<Dependency> AllDependencies(Creation creation, ImmutableEquatableArray<Decorator> decorators)
        => [.. creation.Dependencies, .. decorators.SelectMany(static d => d.Dependencies)];

    /// <summary>The index in <see cref="Dependencies"/> of the first dependency site of a decorator.</summary>
    /// <param name="decorator">The index of the decorator.</param>
    /// <returns>The index.</returns>
    public int DecoratorOffset(int decorator)
    {
        int offset = Creation.Dependencies.Length;
        for(int d = 0; d < decorator; d++)
        {
            offset += Decorators[d].Dependencies.Length;
        }

        return offset;
    }

    /// <summary>
    /// The decorator chain of a service type (Analysis.Model.spec, "Decorator chain"): the indexes of the decorators that
    /// apply to it, the outermost layer first. Empty for the implementation type itself and for a service type that no
    /// decorator applies to.
    /// </summary>
    /// <param name="serviceType">The service type.</param>
    /// <returns>The indexes in <see cref="Decorators"/>.</returns>
    public int[] ChainOf(TypeRef serviceType)
    {
        if(Decorators.Length == 0)
        {
            return [];
        }

        for(int service = 1; service < ServiceTypes.Length; service++)
        {
            if(ServiceTypes[service].Equals(serviceType))
            {
                return [.. Enumerable.Range(0, Decorators.Length).Where(d => Decorators[d].Inner![service] >= 0)];
            }
        }

        return [];
    }

    /// <summary>The disposal kinds of the implementation instance and of all decorators together.</summary>
    public Disposal AllDisposal => Decorators.Aggregate(Disposal, static (all, d) => all | d.Disposal);

    /// <summary>The key of the dependency site at <paramref name="index"/> of <see cref="Dependencies"/>.</summary>
    /// <param name="index">The index.</param>
    /// <returns>The key.</returns>
    public SitePosition SiteOf(int index)
    {
        if(Creation.SiteOf(ref index, null) is { } own)
        {
            return own;
        }

        foreach(Decorator decorator in Decorators)
        {
            if(decorator.Creation.SiteOf(ref index, decorator.Type.Definition) is { } site)
            {
                return site;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(index));
    }

    /// <summary>
    /// Gets whether the closed definition is asynchronous (Analysis.Model.spec, "Asynchronous classification"): the
    /// creation of the instance is asynchronous (see <see cref="HasAsyncCreation"/>), or a decorator that stays on one of
    /// its chains has an asynchronous injection method. All its service types are then resolved as <c>Task</c>.
    /// </summary>
    /// <remarks>A decorator has its mapping only after closing: before, it does not count.</remarks>
    public bool IsAsync => HasAsyncCreation || Decorators.Any(static d => d.Inner is not null && d.IsAsync);

    /// <summary>
    /// Gets whether the creation of the instance itself awaits: the implementation type has an asynchronous injection
    /// method, or the factory method returns <c>Task&lt;T&gt;</c>. An asynchronous closed definition without it creates the
    /// instance synchronously and gives a completed task.
    /// </summary>
    public bool HasAsyncCreation => IsAsyncFactory || Creation.HasAsyncMethod;

    /// <summary>Whether a step after <c>new</c> can throw: an assignment or an injection method.</summary>
    public bool HasStepsAfterNew => Creation.HasStepsAfterNew;

    /// <summary>
    /// Gets the type parameters and their constraints of an open registration (Module.Json.spec, "Type parameters"), or
    /// <see langword="null"/>. A derived registration does not have them.
    /// </summary>
    public ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters { get; init; }

    /// <summary>Gets the module class of an imported closed definition, or <see langword="null"/> for one of this assembly.</summary>
    public NamedTypeRef? Module => Creation is EntryCreation entry ? entry.Module : null;

    /// <summary>
    /// Gets the type entries of the module that the generated code of the composition root needs for this imported closed
    /// definition: one for each type that it cannot write (Module.Output.spec, "Type entry and wrapper entry"). Empty for
    /// a closed definition of this assembly.
    /// </summary>
    public ImmutableEquatableArray<ImportedTypeEntry> TypeEntries { get; init; } = [];

    /// <summary>
    /// Gets the accept entry through which the composition root closes this derived registration, or
    /// <see langword="null"/>: a type argument has a hidden type that the composition root cannot write
    /// (Module.Output.spec, "Closing by the composition root").
    /// </summary>
    public ImportedVisitor? Visitor { get; init; }
}

/// <summary>
/// An accept entry of an imported module with its visitor interface (Module.Json.spec, "Accept entries"): the
/// composition root uses the hidden types of the module as type arguments with it.
/// </summary>
/// <param name="Types">
/// The hidden types, built again by the importer (Module.Output.spec, "How the importer resolves types"): one for each
/// type parameter of the method of the visitor interface.
/// </param>
/// <param name="Module">The module class that has the accept entry.</param>
/// <param name="Interface">The name of the visitor interface in <c>__IocModule</c>.</param>
/// <param name="Entry">The method name of the accept entry.</param>
/// <param name="TypeParameters">
/// The type parameters of the method of the visitor interface, with their constraints in the order of C# syntax. A
/// constraint points to a type parameter of this list where the hidden type of that parameter occurs.
/// </param>
internal sealed record ImportedVisitor(ImmutableEquatableArray<NamedTypeRef> Types, NamedTypeRef Module, string Interface, string Entry, ImmutableEquatableArray<ModuleTypeParameter> TypeParameters)
{
    /// <summary>
    /// Gets a type of a constraint that the importer cannot resolve, or <see langword="null"/>: the assembly of the
    /// type is not a reference of the composition root. The composition root cannot implement the visitor interface
    /// then, so a closing that needs this accept entry reports <c>SGIOC405</c>. <see cref="TypeParameters"/> then has
    /// the constraints as the module info gives them.
    /// </summary>
    public NamedTypeRef? Missing { get; init; }

    /// <summary>Whether a type has one of the hidden types of this accept entry.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type needs the accept entry.</returns>
    public bool IsIn(TypeRef type) => Types.Any(t => Analysis.Closing.Contains(type, t));
}

/// <summary>
/// A type entry of an imported module (Module.Json.spec, "Type entries"): the composition root gets the <c>Type</c> of a
/// type that it cannot write with it, and creates a wrapper type with the wrapper entry.
/// </summary>
/// <param name="Type">The type, built again by the importer (Module.Output.spec, "How the importer resolves types").</param>
/// <param name="Module">The module class that has the entries.</param>
/// <param name="Entry">The name of the type entry.</param>
/// <param name="Wrap">The name of the wrapper entry, or <see langword="null"/> for a type that is not a wrapper type.</param>
internal sealed record ImportedTypeEntry(TypeRef Type, NamedTypeRef Module, string Entry, string? Wrap)
{
    /// <summary>
    /// Gets the type arguments of a generic entry: the entry belongs to an open registration, and closing gave
    /// <see cref="Type"/> its type arguments (Module.Json.spec, "Type entries"). <see langword="null"/> for an entry without an owner.
    /// </summary>
    public ImmutableEquatableArray<TypeRef>? Arguments { get; init; }
}

/// <summary>The step of an injected member (Annotations.spec, "Order").</summary>
internal enum MemberKind
{
    /// <summary>A <c>required</c> or <c>init</c> property or field: assigned in the object initializer.</summary>
    Initializer,

    /// <summary>A field or property that is assigned after construction.</summary>
    Assignment,

    /// <summary>A synchronous injection method.</summary>
    Method,

    /// <summary>An asynchronous injection method: it returns <c>Task</c>, and the generated code awaits it.</summary>
    AsyncMethod,
}

/// <summary>An injected member (Annotations.spec, "Injected members").</summary>
/// <param name="Kind">The step.</param>
/// <param name="Name">The name of the member, as a C# identifier (a keyword has <c>@</c>).</param>
/// <param name="Dependencies">The dependency of a field or property, or the parameters of a method.</param>
/// <param name="Depth">
/// The number of base classes of the type that declares the member. With <paramref name="Index"/>, it identifies the
/// member and gives its order inside one step: base members first (Annotations.spec, "Order").
/// </param>
/// <param name="Index">The position of the member in <c>GetMembers()</c> of the type that declares it.</param>
internal sealed record InjectedMember(MemberKind Kind, string Name, ImmutableEquatableArray<Dependency> Dependencies, int Depth, int Index);

/// <summary>
/// Identifies a dependency site of an implementation type, independent of which other members are injected: a
/// constructor parameter, or a parameter of an injected member (a field or property has one, at position 0).
/// </summary>
/// <param name="Depth">The <see cref="InjectedMember.Depth"/> of the member, or -1 for a constructor parameter.</param>
/// <param name="Member">The <see cref="InjectedMember.Index"/> of the member, or 0 for a constructor parameter.</param>
/// <param name="Parameter">The position of the parameter.</param>
/// <param name="Decorator">
/// For a site of a decorator, the decorator type without its type arguments: a closed decorator has the sites of its
/// declaration. Two instance definitions of one implementation type (two keys) can have different decorators, so the
/// index of the decorator does not identify the site.
/// </param>
internal readonly record struct SitePosition(int Depth, int Member, int Parameter, NamedTypeRef? Decorator = null);

/// <summary>A decorator of an instance definition, with its creation.</summary>
/// <param name="Type">The decorator type.</param>
/// <param name="Creation">The constructor parameters and the injected members.</param>
/// <param name="Disposal">The disposal kind of the decorator.</param>
/// <param name="Inner">
/// The mapping (Analysis.Model.spec, "Mapping for a closed definition"): for each service type of the closed definition,
/// the position of the inner parameter, or -1 when the decorator does not apply to it. <see langword="null"/> in a
/// declaration and in an instance definition before closing.
/// </param>
/// <param name="TypeParameters">
/// The type parameters of an open generic decorator and their constraints in the order of C# syntax, before the
/// mapping: <see cref="Type"/> is then an unbound generic, and the dependencies are written in terms of these type
/// parameters. <see langword="null"/> for a decorator that is not generic or that is closed.
/// </param>
/// <param name="HasConstraints">Whether a type parameter of an open generic decorator has a constraint that the mapping must check.</param>
internal sealed record Decorator(
    NamedTypeRef Type,
    Creation Creation,
    Disposal Disposal,
    ImmutableEquatableArray<int>? Inner = null,
    ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters = null,
    bool HasConstraints = false)
{
    /// <summary>All dependency sites: the constructor parameters, then the dependencies of the members in their order.</summary>
    public ImmutableEquatableArray<Dependency> Dependencies => Creation.Dependencies;

    /// <summary>Whether a step after <c>new</c> can throw: an assignment or an injection method.</summary>
    public bool HasStepsAfterNew => Creation.HasStepsAfterNew;

    /// <summary>Whether the decorator has an asynchronous injection method: its layer is created in an <c>async</c> method.</summary>
    public bool IsAsync => Creation.HasAsyncMethod;

    /// <summary>
    /// Gets the parameters that can be the inner parameter of a decorator of an imported module, before the mapping: the
    /// inner parameters of its <c>chains</c> (Module.Json.spec, "Decorators"). <see langword="null"/> for a decorator of
    /// this assembly: its keys and types decide.
    /// </summary>
    public ImmutableEquatableArray<int>? InnerSites { get; init; }

    /// <summary>
    /// Gets the type entries of the module that the dependencies of a decorator of an imported module need, before the
    /// mapping. An entry that belongs to a generic decorator is written with its type parameters. The mapping gives them
    /// the type arguments and moves them to the closed definition (see <see cref="ClosedDefinition.TypeEntries"/>).
    /// </summary>
    public ImmutableEquatableArray<ImportedTypeEntry> TypeEntries { get; init; } = [];
}

/// <summary>The optional mode of a dependency site (Annotations.spec, "Extraction of dependency sites").</summary>
internal enum OptionalMode
{
    /// <summary>A required dependency.</summary>
    Required,

    /// <summary>A partial accessor that returns a reference type annotated as nullable: it gets <see langword="null"/> when no service is found.</summary>
    Nullable,

    /// <summary>A parameter with a default value: it gets the default value when no service is found.</summary>
    Default,

    /// <summary>
    /// An injected field or property with an initializer: it is not assigned when no service is found, so the initial
    /// value stays.
    /// </summary>
    KeepInitializer,
}

/// <summary>The key specification of a dependency site (Annotations.spec, "Key specification").</summary>
internal enum SiteKeyMode
{
    /// <summary>No key.</summary>
    None,

    /// <summary>The key that the site specifies.</summary>
    Specified,

    /// <summary>The key of the instance definition that owns the site: <c>InheritKey</c>. Resolved with the definition.</summary>
    Inherit,

    /// <summary><c>[ServiceKey]</c>: not a dependency. The parameter receives the key of the instance definition.</summary>
    ServiceKey,

    /// <summary>
    /// The inner parameter of a decorator on each service type that the decorator applies to: not a dependency. It
    /// receives the inner instance (Analysis.Model.spec, "Mapping for a closed definition").
    /// </summary>
    Inner,
}

/// <summary>
/// A dependency site of a closed definition: a constructor parameter, an injected field or property, or a parameter of
/// an injection method.
/// </summary>
/// <param name="Type">The requested type.</param>
/// <param name="Name">The name of the parameter or member, for the messages of diagnostics.</param>
/// <param name="ByReference">
/// Whether it is an <c>in</c> or <c>ref readonly</c> parameter. The generated code passes it a local variable with
/// <c>in</c>: a value passed to a <c>ref readonly</c> parameter gives warning CS9193.
/// </param>
/// <param name="Optional">The optional mode.</param>
/// <param name="DefaultValue">
/// For <see cref="OptionalMode.Default"/>, the C# expression of the default value, without a cast to the parameter type.
/// </param>
/// <param name="IsValueType">Whether the type is a value type: the generic <c>GetService&lt;T&gt;()</c> cannot ask for it.</param>
/// <param name="KeyMode">The key specification.</param>
/// <param name="Key">The key, for <see cref="SiteKeyMode.Specified"/>.</param>
internal sealed record Dependency(
    TypeRef Type,
    string Name,
    bool ByReference,
    OptionalMode Optional = OptionalMode.Required,
    string? DefaultValue = null,
    bool IsValueType = false,
    SiteKeyMode KeyMode = SiteKeyMode.None,
    KeyRef? Key = null)
{
    /// <summary>Gets whether the site asks the container for a service: not <c>[ServiceKey]</c> and not an inner parameter.</summary>
    public bool IsSite => KeyMode is not (SiteKeyMode.ServiceKey or SiteKeyMode.Inner);

    /// <summary>The key that the site asks for in <paramref name="owner"/>: <c>InheritKey</c> takes the key of the owner.</summary>
    /// <param name="owner">The closed definition that owns the site.</param>
    /// <returns>The key, or <see langword="null"/> for no key.</returns>
    public KeyRef? KeyIn(ClosedDefinition owner) => KeyMode switch
    {
        SiteKeyMode.Specified => Key,
        SiteKeyMode.Inherit => owner.Key,
        _ => null,
    };
}

/// <summary>The settings of the service collection extension, read from <c>IocServiceCollectionExtensionsAttribute</c>.</summary>
/// <param name="Name">The <c>{Name}</c> part, already reduced to identifier characters.</param>
/// <param name="Namespace">The namespace of the generated class.</param>
/// <param name="AssemblyName">The name of this assembly.</param>
internal sealed record ServiceCollectionExtensionSettings(string Name, string Namespace, string AssemblyName);

/// <summary>Everything that the code of the service collection extension needs.</summary>
/// <param name="Settings">The settings.</param>
/// <param name="Definitions">The closed definitions in their ordering.</param>
/// <param name="Demands">The demands of the assembly view that are not dependency sites.</param>
/// <param name="TaskCollections">The types that make <c>IEnumerable&lt;Task&lt;S&gt;&gt;</c>, or <see langword="null"/> when the compilation does not have them.</param>
internal sealed record ServiceCollectionExtensionModel(
    ServiceCollectionExtensionSettings Settings,
    ImmutableEquatableArray<ClosedDefinition> Definitions,
    ImmutableEquatableArray<Analysis.Demand> Demands,
    Analysis.TaskCollectionTypes? TaskCollections);
