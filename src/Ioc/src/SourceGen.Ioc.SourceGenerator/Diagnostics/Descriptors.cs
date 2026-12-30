namespace SourceGen.Ioc.Diagnostics;

/// <summary>
/// The descriptors of the IoC diagnostics (Diagnostics.spec). Each slice of the rewrite adds the descriptors that it
/// reports, together with a row in <c>AnalyzerReleases.Unshipped.md</c>.
/// </summary>
internal static class Descriptors
{
    /// <summary>The category of every descriptor.</summary>
    public const string Category = "SourceGen.Ioc";

    /// <summary>SGIOC001: the attributes of one instance definition do not agree.</summary>
    public static readonly DiagnosticDescriptor InconsistentRegistration = Create(
        "SGIOC001",
        "Inconsistent registration settings",
        "'{0}' is registered with different {1}; all attributes for the same implementation and key must agree",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC002: no single constructor can be selected.</summary>
    public static readonly DiagnosticDescriptor ConstructorNotDetermined = Create(
        "SGIOC002",
        "Constructor cannot be determined",
        "'{0}' has {1}; mark exactly one constructor with [IocInject]",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC003: the implementation type is not valid.</summary>
    public static readonly DiagnosticDescriptor InvalidImplementationType = Create(
        "SGIOC003",
        "Invalid implementation type",
        "'{0}' cannot be an implementation or decorator type: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC004: a service type is not valid.</summary>
    public static readonly DiagnosticDescriptor InvalidServiceType = Create(
        "SGIOC004",
        "Invalid service type",
        "'{0}' cannot be a service type of '{1}': {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC005: a type is nested in an open generic type.</summary>
    public static readonly DiagnosticDescriptor NestedOpenGeneric = Create(
        "SGIOC005",
        "Nested open generic is not supported",
        "'{0}' is nested in an open generic type",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC006: a wrapper type is given as a service type.</summary>
    public static readonly DiagnosticDescriptor WrapperServiceType = Create(
        "SGIOC006",
        "Wrapper type cannot be registered",
        "'{0}' is generated automatically and cannot be registered; wrap it in a class or depend on it directly",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC007: <c>KeyedService.AnyKey</c> is used as a registration key.</summary>
    public static readonly DiagnosticDescriptor AnyKeyRegistration = Create(
        "SGIOC007",
        "AnyKey cannot be used here",
        "KeyedService.AnyKey cannot be used {0}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC008: an implementation type of <c>IocRegisterBatchAttribute</c> does not implement a service type.</summary>
    public static readonly DiagnosticDescriptor BatchServiceTypeNotImplemented = Create(
        "SGIOC008",
        "Batch implementation does not implement service type",
        "'{0}' does not implement '{1}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC009: a generic factory specifies <c>ServiceTypes</c>.</summary>
    public static readonly DiagnosticDescriptor GenericFactoryServiceTypes = Create(
        "SGIOC009",
        "Generic factory cannot specify ServiceTypes",
        "Generic factory '{0}' always registers its return type; remove ServiceTypes",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC010: <c>nameof()</c> or a member name refers to overloaded methods.</summary>
    public static readonly DiagnosticDescriptor NameofOverloaded = Create(
        "SGIOC010",
        "nameof refers to overloaded members",
        "'{0}' has multiple overloads; nameof cannot choose one",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC011: an argument that needs a symbol is not a <c>nameof()</c> expression of the right member.</summary>
    public static readonly DiagnosticDescriptor NameofTargetNotFound = Create(
        "SGIOC011",
        "nameof target not found",
        "{0} must be a nameof() expression that refers to {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC012: a decorator has no inner parameter for any service type of the instance definition.</summary>
    public static readonly DiagnosticDescriptor DecoratorAppliesToNothing = Create(
        "SGIOC012",
        "Decorator applies to no service type",
        "Decorator '{0}' has no constructor parameter of any service type of '{1}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC013: more than one constructor parameter of a decorator can be the inner parameter.</summary>
    public static readonly DiagnosticDescriptor DecoratorMultipleInner = Create(
        "SGIOC013",
        "Decorator has multiple inner parameters",
        "Decorator '{0}' has more than one constructor parameter of type '{1}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC014: a type parameter of an open generic decorator does not occur in its inner parameter.</summary>
    public static readonly DiagnosticDescriptor DecoratorTypeParameterNotInferred = Create(
        "SGIOC014",
        "Decorator type parameter cannot be inferred",
        "Type parameter '{0}' of decorator '{1}' does not appear in its inner parameter",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC015: <c>Decorators</c> on an instance definition without a service type other than the implementation type.</summary>
    public static readonly DiagnosticDescriptor DecoratorsWithoutServiceType = Create(
        "SGIOC015",
        "Decorators require a service type",
        "'{0}' specifies Decorators but has no service type other than itself",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC016: an injection method has a shape that cannot be injected.</summary>
    public static readonly DiagnosticDescriptor InvalidInjectionMethod = Create(
        "SGIOC016",
        "Invalid injection method",
        "Method '{0}' cannot be injected: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC017: <c>LookupMode</c> <c>InheritKey</c> or <c>NullKey</c> together with <c>Key</c>.</summary>
    public static readonly DiagnosticDescriptor LookupModeWithKey = Create(
        "SGIOC017",
        "LookupMode conflicts with Key",
        "LookupMode '{0}' cannot be combined with Key",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC018: two of <c>[IocInject]</c>, <c>[FromKeyedServices]</c>, and <c>[ServiceKey]</c> on the same position.</summary>
    public static readonly DiagnosticDescriptor InjectAndFromKeyedServices = Create(
        "SGIOC018",
        "Conflicting key annotations",
        "'{0}' has both {1} and {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC019: <c>[IocInject]</c> on a constructor or an injection method sets <c>Key</c> or <c>LookupMode</c>.</summary>
    public static readonly DiagnosticDescriptor KeyOnConstructorOrMethod = Create(
        "SGIOC019",
        "Key specified on constructor or method",
        "[IocInject] on a {0} cannot specify Key or LookupMode; annotate the parameters instead",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC020: <c>IocInjectMemberAttribute</c> sets a key for a method.</summary>
    public static readonly DiagnosticDescriptor InjectMemberKeyOnMethod = Create(
        "SGIOC020",
        "IocInjectMember key on method",
        "Key cannot be specified for method '{0}'; use a factory registration",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC021: <c>IocInjectMemberAttribute</c> without a registration of the type in its scope.</summary>
    public static readonly DiagnosticDescriptor InjectMemberWithoutRegistration = Create(
        "SGIOC021",
        "IocInjectMember without registration in scope",
        "'{0}' has no registration attribute in the same assembly and scope as this [IocInjectMember]",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC022: the type of a key value is not supported.</summary>
    public static readonly DiagnosticDescriptor UnsupportedKey = Create(
        "SGIOC022",
        "Unsupported key value",
        "A key of type '{0}' is not supported",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC023: a required <c>[ServiceKey]</c> parameter on a registration without a key.</summary>
    public static readonly DiagnosticDescriptor ServiceKeyWithoutKey = Create(
        "SGIOC023",
        "ServiceKey on non-keyed registration",
        "Parameter '{0}' has [ServiceKey] but '{1}' is registered without a key",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC024: <c>IocInjectMemberAttribute</c> names a member that has another injection setting.</summary>
    public static readonly DiagnosticDescriptor InjectMemberAlreadyMarked = Create(
        "SGIOC024",
        "Member has two injection settings",
        "Member '{0}' already has another injection setting: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC025: an assembly-or-class attribute is on a class that is neither a module nor a container.</summary>
    public static readonly DiagnosticDescriptor AttributeOnPlainClass = Create(
        "SGIOC025",
        "Attribute on a class that is neither module nor container",
        "[{0}] on a class has effect only when the class has [IocModule] or [IocContainer]",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC026: a factory or instance member that the generated code cannot use (Annotations.spec, "Checks of a factory or instance member").</summary>
    public static readonly DiagnosticDescriptor InvalidFactoryOrInstance = Create(
        "SGIOC026",
        "Invalid factory or instance member",
        "'{0}' cannot be {1}: {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC027: an argument of a registration or of <c>[IocInject]</c> is not a defined value of its enum.</summary>
    public static readonly DiagnosticDescriptor UndefinedEnumValue = Create(
        "SGIOC027",
        "Undefined enum value",
        "'{0}' is not a defined value of {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC107: the class cannot be a module or a container.</summary>
    public static readonly DiagnosticDescriptor UnsupportedOutputClass = Create(
        "SGIOC107",
        "Unsupported module or container class",
        "'{0}' cannot be a {1}: {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC401: a single dependency has more than one candidate.</summary>
    public static readonly DiagnosticDescriptor AmbiguousDependency = Create(
        "SGIOC401",
        "Ambiguous dependency",
        "'{0}' requires a single '{1}' but {2} registrations provide it: {3}; use a key or depend on a collection",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC402: a required dependency has no candidate and the container has no fallback provider.</summary>
    public static readonly DiagnosticDescriptor MissingDependency = Create(
        "SGIOC402",
        "Missing dependency",
        "'{0}' requires '{1}', which is not registered",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC101: a container sets both <c>ExplicitOnly</c> and <c>IncludeTags</c>.</summary>
    public static readonly DiagnosticDescriptor ExplicitOnlyWithIncludeTags = Create(
        "SGIOC101",
        "ExplicitOnly with IncludeTags",
        "ExplicitOnly and IncludeTags cannot both be set on '{0}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC102: one class is a module and an <c>ExplicitOnly</c> container.</summary>
    public static readonly DiagnosticDescriptor ModuleIsExplicitOnlyContainer = Create(
        "SGIOC102",
        "Module is an ExplicitOnly container",
        "'{0}' cannot be both a module and an ExplicitOnly container",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC103: one assembly has more than one module class.</summary>
    public static readonly DiagnosticDescriptor MultipleModules = Create(
        "SGIOC103",
        "Multiple modules in one assembly",
        "Assembly '{0}' has more than one [IocModule] class: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC105: a key in the module output is not accessible from other assemblies.</summary>
    public static readonly DiagnosticDescriptor InaccessibleModuleKey = Create(
        "SGIOC105",
        "Inaccessible key in module output",
        "Key '{0}' of '{1}' is not accessible from other assemblies",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC106: a generic constraint in the module output refers to a type that is not accessible from other assemblies.</summary>
    public static readonly DiagnosticDescriptor InaccessibleModuleConstraint = Create(
        "SGIOC106",
        "Inaccessible constraint in module output",
        "Constraint '{0}' of '{1}' is not accessible from other assemblies",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC104: a registration scope imports the module of its own assembly.</summary>
    public static readonly DiagnosticDescriptor ImportsOwnModule = Create(
        "SGIOC104",
        "Import of the module of its own assembly",
        "'{0}' cannot import module '{1}' of its own assembly",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC201: the imported type has no module info.</summary>
    public static readonly DiagnosticDescriptor MissingModuleInfo = Create(
        "SGIOC201",
        "Module information is missing",
        "'{0}' has no module information; it is not an [IocModule] class or its project has errors",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC202: the module info has a version that this generator cannot read.</summary>
    public static readonly DiagnosticDescriptor UnknownModuleInfoVersion = Create(
        "SGIOC202",
        "Unrecognized module information version",
        "Module '{0}' uses module information version '{1}', which this version of SourceGen.Ioc cannot read; rebuild it with the same version",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC203: modules import each other in a cycle.</summary>
    public static readonly DiagnosticDescriptor CircularModuleImport = Create(
        "SGIOC203",
        "Circular module import",
        "Modules import each other in a cycle: {0}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC204: the importer cannot resolve a type of the module info.</summary>
    public static readonly DiagnosticDescriptor MissingAssemblyReference = Create(
        "SGIOC204",
        "Missing assembly reference",
        "Module '{0}' needs '{1}' from assembly '{2}', which is not referenced",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC205: two assemblies register an instance definition with the same identity.</summary>
    public static readonly DiagnosticDescriptor DuplicateRegistration = Create(
        "SGIOC205",
        "Registration declared in multiple assemblies",
        "'{0}' is registered in both '{1}' and '{2}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC206: the module info cannot be read.</summary>
    public static readonly DiagnosticDescriptor MalformedModuleInfo = Create(
        "SGIOC206",
        "Malformed module information",
        "Module '{0}' has module information that cannot be read: {1}; rebuild it with the same version of SourceGen.Ioc",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC207: more than one referenced assembly has the simple name of a type of the module info.</summary>
    public static readonly DiagnosticDescriptor AmbiguousAssemblyName = Create(
        "SGIOC207",
        "Ambiguous assembly name",
        "'{0}' cannot be resolved: more than one referenced assembly has the name '{1}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC108: the service collection extension has no valid name.</summary>
    public static readonly DiagnosticDescriptor InvalidServiceCollectionExtensionName = Create(
        "SGIOC108",
        "Invalid Add method name",
        "'{0}' does not give a valid name for the Add method: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC306: closing an open registration needs a deeper closed form of itself without end.</summary>
    public static readonly DiagnosticDescriptor InfinitelyRecursiveGeneric = Create(
        "SGIOC306",
        "Infinitely recursive generic",
        "Closing '{0}' requires '{1}', which nests type arguments without end; to end it, register a factory or an instance for '{2}'",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC109: an option of the container is not a defined value of its enum.</summary>
    public static readonly DiagnosticDescriptor UndefinedContainerOption = Create(
        "SGIOC109",
        "Undefined container option value",
        "'{0}' is not a defined value of {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC301: a cycle of dependencies that are not deferred.</summary>
    public static readonly DiagnosticDescriptor CircularDependency = Create(
        "SGIOC301",
        "Circular dependency",
        "Circular dependency: {0}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC302: a Singleton depends on a Scoped service, also through Transient services.</summary>
    public static readonly DiagnosticDescriptor CaptiveDependency = Create(
        "SGIOC302",
        "Captive dependency",
        "Singleton '{0}' depends on scoped '{1}'{2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC303: a dependency site asks for an asynchronous service without <c>Task&lt;T&gt;</c>.</summary>
    public static readonly DiagnosticDescriptor AsyncInjectedSynchronously = Create(
        "SGIOC303",
        "Asynchronous service injected synchronously",
        "'{0}' is initialized asynchronously because {3}; '{1}' must depend on Task<{2}>",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC304: a dependency site asks for a combination of wrapper types that the grammar does not allow.</summary>
    public static readonly DiagnosticDescriptor UnsupportedWrapper = Create(
        "SGIOC304",
        "Unsupported wrapper combination",
        "'{0}' is not a supported combination of wrapper types",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC305: a <c>Func&lt;A1, ..., An, T&gt;</c> does not meet the conditions of the mapping.</summary>
    public static readonly DiagnosticDescriptor InvalidFuncWithArguments = Create(
        "SGIOC305",
        "Invalid Func with arguments",
        "'{0}' cannot be generated: {1}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC403: a Transient closed definition is disposable, and the container does not track it.</summary>
    public static readonly DiagnosticDescriptor DisposableTransient = Create(
        "SGIOC403",
        "Disposable Transient",
        "Transient '{0}' is disposable ({1}); the container does not track transient services",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC404: one key of a dictionary has more than one candidate.</summary>
    public static readonly DiagnosticDescriptor DuplicateDictionaryKey = Create(
        "SGIOC404",
        "Duplicate dictionary key",
        "Dictionary of '{0}' has more than one registration for key '{1}': {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC405: closing in the composition root needs a type argument that it cannot write.</summary>
    public static readonly DiagnosticDescriptor UnwritableClosing = Create(
        "SGIOC405",
        "Open generic cannot be closed here",
        "'{0}' must be closed with '{1}', which is not accessible from this assembly: {2}",
        DiagnosticSeverity.Error);

    /// <summary>SGIOC501: a required dependency is not registered in the container and comes from the fallback provider.</summary>
    public static readonly DiagnosticDescriptor FallbackDependency = Create(
        "SGIOC501",
        "Dependency resolved from the fallback provider",
        "'{0}' requires '{1}', which is not registered in the container; it is resolved from the fallback service provider",
        DiagnosticSeverity.Info);

    /// <summary>SGIOC502: a Singleton holds a Transient instance.</summary>
    public static readonly DiagnosticDescriptor SingletonHoldsTransient = Create(
        "SGIOC502",
        "Singleton holds a transient service",
        "Singleton '{0}' holds transient '{1}' for the lifetime of the container; depend on Func<{2}> to create instances on demand",
        DiagnosticSeverity.Warning);

    /// <summary>SGIOC503: a Scoped service holds a Transient instance.</summary>
    public static readonly DiagnosticDescriptor ScopedHoldsTransient = Create(
        "SGIOC503",
        "Scoped service holds a transient service",
        "Scoped '{0}' holds transient '{1}' for the lifetime of the scope; depend on Func<{2}> to create instances on demand",
        DiagnosticSeverity.Warning);

    /// <summary>SGIOC504: two or more registrations without tags provide a single service in the service collection extension.</summary>
    public static readonly DiagnosticDescriptor DefiniteAmbiguity = Create(
        "SGIOC504",
        "Ambiguous registrations in Add method",
        "'{0}' requires a single '{1}' but {2} untagged registrations provide it: {3}; {4} resolves '{5}'",
        DiagnosticSeverity.Warning);

    /// <summary>
    /// SGIOC505: no registration has the key of a dependency site at compile time, but a registered key of the same
    /// service type can be equal to it at run time. The container matches by compile-time identity, so it does not match.
    /// </summary>
    public static readonly DiagnosticDescriptor KeyMatchesOnlyAtRunTime = Create(
        "SGIOC505",
        "Key can match only at run time",
        "'{0}' requires '{1}', and no registration has this key at compile time; at run time it can be equal to the key of these registrations, which the container does not match: {2}; use the same key member or a const key",
        DiagnosticSeverity.Warning);

    /// <summary>
    /// SGIOC506: no demand matches an open registration of the assembly in any output view (Analysis.Model.spec, "Open
    /// registration without a demand").
    /// </summary>
    public static readonly DiagnosticDescriptor OpenRegistrationWithoutDemand = Create(
        "SGIOC506",
        "Open registration without a demand",
        "No demand closes the open registration '{0}'; the generator closes an open registration only for the closed types that it finds at compile time; add [IocDiscover(typeof(...))] for each closed type that is resolved at run time",
        DiagnosticSeverity.Warning);

    /// <summary>
    /// SGIOC507: an output view has a candidate for a resolve call, but no output generates the requested type
    /// (Analysis.Model.spec, "Resolve call that no output generates").
    /// </summary>
    public static readonly DiagnosticDescriptor ResolveCallWithoutOutput = Create(
        "SGIOC507",
        "Resolve call that no output generates",
        "'{0}' is resolved in code, but no output of this assembly generates it; {1} does not generate it because {2}",
        DiagnosticSeverity.Warning);

    /// <summary>
    /// SGIOC508: no output view generates the type of an <c>IocDiscoverAttribute</c> (Analysis.Model.spec,
    /// "IocDiscoverAttribute that no output generates").
    /// </summary>
    public static readonly DiagnosticDescriptor DiscoverWithoutOutput = Create(
        "SGIOC508",
        "IocDiscover that no output generates",
        "IocDiscover asks for '{0}', but no output of this assembly generates it; {1} does not generate it because {2}",
        DiagnosticSeverity.Warning);

    /// <summary>Gets the descriptors by ID.</summary>
    public static IReadOnlyDictionary<string, DiagnosticDescriptor> ById { get; } = new[]
    {
        InconsistentRegistration,
        ConstructorNotDetermined,
        InvalidImplementationType,
        InvalidServiceType,
        NestedOpenGeneric,
        WrapperServiceType,
        AnyKeyRegistration,
        BatchServiceTypeNotImplemented,
        GenericFactoryServiceTypes,
        NameofOverloaded,
        NameofTargetNotFound,
        DecoratorAppliesToNothing,
        DecoratorMultipleInner,
        DecoratorTypeParameterNotInferred,
        DecoratorsWithoutServiceType,
        InvalidInjectionMethod,
        LookupModeWithKey,
        InjectAndFromKeyedServices,
        KeyOnConstructorOrMethod,
        InjectMemberKeyOnMethod,
        InjectMemberWithoutRegistration,
        UnsupportedKey,
        ServiceKeyWithoutKey,
        InjectMemberAlreadyMarked,
        AttributeOnPlainClass,
        InvalidFactoryOrInstance,
        UndefinedEnumValue,
        ExplicitOnlyWithIncludeTags,
        ModuleIsExplicitOnlyContainer,
        MultipleModules,
        ImportsOwnModule,
        MissingModuleInfo,
        UnknownModuleInfoVersion,
        CircularModuleImport,
        MissingAssemblyReference,
        DuplicateRegistration,
        MalformedModuleInfo,
        AmbiguousAssemblyName,
        InaccessibleModuleKey,
        InaccessibleModuleConstraint,
        UnsupportedOutputClass,
        InvalidServiceCollectionExtensionName,
        UndefinedContainerOption,
        CircularDependency,
        CaptiveDependency,
        AsyncInjectedSynchronously,
        UnsupportedWrapper,
        AmbiguousDependency,
        MissingDependency,
        InvalidFuncWithArguments,
        InfinitelyRecursiveGeneric,
        DisposableTransient,
        DuplicateDictionaryKey,
        UnwritableClosing,
        FallbackDependency,
        SingletonHoldsTransient,
        ScopedHoldsTransient,
        DefiniteAmbiguity,
        KeyMatchesOnlyAtRunTime,
        OpenRegistrationWithoutDemand,
        ResolveCallWithoutOutput,
        DiscoverWithoutOutput,
    }.ToDictionary(static d => d.Id);

    /// <summary>
    /// Creates a descriptor by the rules of Diagnostics.spec, "Descriptors": an Error has
    /// <see cref="WellKnownDiagnosticTags.NotConfigurable"/>, so that configuration cannot lower or disable it. A Warning
    /// or an Info does not have it, so that <c>#pragma</c> and the configuration work.
    /// </summary>
    /// <param name="id">The diagnostic ID.</param>
    /// <param name="title">The title.</param>
    /// <param name="messageFormat">The message format.</param>
    /// <param name="severity">The severity.</param>
    /// <returns>The descriptor.</returns>
    internal static DiagnosticDescriptor Create(string id, string title, string messageFormat, DiagnosticSeverity severity)
        => new(
            id,
            title,
            messageFormat,
            Category,
            severity,
            isEnabledByDefault: true,
            customTags: severity == DiagnosticSeverity.Error ? [WellKnownDiagnosticTags.NotConfigurable] : []);
}
