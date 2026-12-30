using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>The construction entry of one instance definition of the module (Module.Output.spec, "Construction entry").</summary>
/// <param name="Definition">The closed definition.</param>
/// <param name="Name">The method name of the entry.</param>
/// <param name="Decorators">
/// The decorators of the module info: those of the declaration, before the mapping, or the closed decorators of the
/// mapping (Module.Output.spec, "Closing entry"). A generic decorator of the declaration is open, and the composition
/// root decides its mapping (Module.Json.spec, "Decorators").
/// </param>
internal sealed record ModuleEntry(ClosedDefinition Definition, string Name, ImmutableEquatableArray<Decorator> Decorators);

/// <summary>
/// The decorator entry of one decorator type and the way that it is created: in this assembly, or by the entry of an
/// imported module (Module.Output.spec, "Decorator entry").
/// </summary>
/// <param name="Decorator">The decorator of the module info, as the first instance definition that uses it has it.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleDecoratorEntry(Decorator Decorator, string Name);

/// <summary>Everything that the code of the module output needs.</summary>
/// <param name="Module">The module class.</param>
/// <param name="Info">The module info.</param>
/// <param name="Entries">The construction entries, in the order of the definitions of the module info.</param>
/// <param name="Decorators">The decorator entries, one for each decorator type, by the sort name of the type.</param>
internal sealed record ModulePlan(ModuleModel Module, ModuleInfo Info, ImmutableEquatableArray<ModuleEntry> Entries, ImmutableEquatableArray<ModuleDecoratorEntry> Decorators)
{
    /// <summary>
    /// Gets the hidden types that can get an accept entry (Module.Output.spec, "Accept entry"), by the type sort key. The
    /// conditions that need the symbol are not checked yet (see <see cref="ModuleBuilder.WithVisitors"/>).
    /// </summary>
    public ImmutableEquatableArray<NamedTypeRef> HiddenTypes { get; init; } = [];
}

/// <summary>Builds the module output from the assembly view (Module.Output.spec; Module.Json.spec).</summary>
internal static class ModuleBuilder
{
    /// <summary>The prefix of the name of a construction entry.</summary>
    public const string CreatePrefix = "Create_";

    /// <summary>The prefix of the name of a decorator entry.</summary>
    public const string DecoratePrefix = "Decorate_";

    /// <summary>The prefix of the name of a type entry.</summary>
    public const string TypePrefix = "Type_";

    /// <summary>The prefix of the name of a wrapper entry.</summary>
    public const string WrapPrefix = "Wrap_";

    /// <summary>The prefix of the name of an accept entry.</summary>
    public const string AcceptPrefix = "Accept_";

    /// <summary>The prefix of the name of a visitor interface.</summary>
    public const string VisitorPrefix = "IVisitor_";

    /// <summary>Builds the module output.</summary>
    /// <param name="module">The module class.</param>
    /// <param name="definitions">The closed definitions of the assembly view.</param>
    /// <param name="merged">The instance definitions of the assembly scope before closing, the open registrations included.</param>
    /// <param name="demands">The demands of the assembly that are not dependency sites.</param>
    /// <param name="imports">The module classes that the assembly scope imports, in the order of the type sort key.</param>
    /// <param name="wellKnown">
    /// The definitions of <c>IEnumerable&lt;T&gt;</c> and <c>Task&lt;T&gt;</c> of the compilation, for the type entries of
    /// <c>IEnumerable&lt;S&gt;</c> and <c>Task&lt;S&gt;</c>, or <see langword="null"/> when the compilation does not have them.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The plan of the module output, or <see langword="null"/> when a key is not accessible (SGIOC105).</returns>
    public static ModulePlan? Build(ModuleModel module, ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<ClosedDefinition> merged, ImmutableEquatableArray<Demand> demands, ImmutableEquatableArray<NamedTypeRef> imports, TaskCollectionTypes? wellKnown, CancellationToken cancellationToken)
    {
        if(InaccessibleKeys(merged).Any() || InaccessibleConstraints(merged).Any() || demands.Any(static d => d.Key is { IsAccessible: false }))
        {
            return null;
        }

        // The derived registrations come first (Module.Json.spec, "Write rules"). The open registrations come from the
        // definitions before closing: closing does not keep them
        List<ModuleEntry> entries = [];
        List<ModuleDefinition> infos = [];

        // One decorator entry for each decorator type and the module whose entry creates it, whatever the number of
        // definitions that use it: the dependencies of the module info of an imported decorator can differ from the
        // ones that this assembly sees, for example an internal injected member
        Dictionary<(NamedTypeRef Type, NamedTypeRef? Module), ModuleDecoratorEntry> decorators = [];
        string assembly = module.Type.Assembly;

        // The concrete registrations of this assembly before closing have the decorators of the declaration
        Dictionary<(DefinitionSource, KeyRef?), ClosedDefinition> declared = merged
            .Where(static d => d is { Module: null, IsOpen: false })
            .GroupBy(static d => (d.Source, d.Key))
            .ToDictionary(static g => g.Key, static g => g.First());
        foreach(ClosedDefinition definition in definitions
            .Where(d => IsSupported(d, assembly))
            .Concat(merged.Where(IsSupportedOpen))
            .OrderBy(static d => d.IsDerived ? 0 : 1)
            .ThenBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Each concrete registration of this assembly is in merged: closing only maps its decorators. An open
            // registration comes from merged, and a derived registration has its closed decorators. A concrete
            // registration whose generic decorator gets a type argument that another assembly cannot write has the
            // closed decorators of its mapping too (Module.Output.spec, "Closing entry")
            ImmutableEquatableArray<Decorator> declaration = definition is { IsOpen: false, IsDerived: false }
                ? declared[(definition.Source, definition.Key)].Decorators
                : definition.Decorators;
            if(!AreDecoratorsWritable(definition, declaration))
            {
                declaration = definition.Decorators;
            }

            ModuleEntry entry = new(definition, GeneratedNames.For(CreatePrefix, definition), declaration);
            entries.Add(entry);
            foreach(Decorator decorator in declaration)
            {
                (NamedTypeRef, NamedTypeRef?) key = (decorator.Type, ModuleOf(decorator));
                if(!decorators.ContainsKey(key))
                {
                    decorators[key] = new ModuleDecoratorEntry(decorator, GeneratedNames.For(DecoratePrefix, decorator.Type, ModuleOf(decorator)));
                }
            }

            infos.Add(Definition(entry, decorators));
        }

        ImmutableEquatableArray<ModuleDemand> moduleDemands = Demands(demands);
        ModuleInfo info = new(
            ModuleInfo.CurrentVersion,
            [.. imports],
            moduleDemands,
            infos.ToImmutableEquatableArray(),
            TypeEntries(entries, moduleDemands, wellKnown));
        ImmutableEquatableArray<ModuleDecoratorEntry> decoratorEntries = decorators.Values
            .OrderBy(static d => d.Decorator.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static d => d.Decorator.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static d => ModuleOf(d.Decorator)?.CanonicalString, StringComparer.Ordinal)
            .ToImmutableEquatableArray();
        return new ModulePlan(module, info, entries.ToImmutableEquatableArray(), decoratorEntries) { HiddenTypes = HiddenTypes(entries, moduleDemands, assembly) };
    }

    /// <summary>
    /// Adds the accept entries to the module info (Module.Output.spec, "Accept entry"): one for each hidden type that the
    /// entry class can name and that is not a ref struct. The type parameter of the visitor has the constraints
    /// <c>class</c>, <c>struct</c>, <c>unmanaged</c> and <c>new()</c> that the hidden type satisfies. These facts need
    /// the symbol, so this step reads the compilation. Its result is a value.
    /// </summary>
    /// <param name="plan">The plan of the module output.</param>
    /// <param name="compilation">The compilation, or <see langword="null"/> when the plan has no hidden type.</param>
    /// <returns>The plan with the accept entries.</returns>
    public static ModulePlan WithVisitors(ModulePlan plan, Compilation? compilation)
    {
        if(compilation is null || plan.HiddenTypes.Length == 0)
        {
            return plan;
        }

        List<ModuleVisitor> visitors = [];
        foreach(NamedTypeRef hidden in plan.HiddenTypes)
        {
            if(TypeResolver.ResolveType(compilation, hidden, out _) is not INamedTypeSymbol symbol
                || symbol.IsRefLikeType
                || !(symbol.IsReferenceType || symbol.IsValueType)
                || !DiscoverReader.IsNameable(symbol))
            {
                continue;
            }

            // The order of the module info (Module.Json.spec, "Write rules")
            ImmutableEquatableArray<ModuleConstraint> constraints = symbol switch
            {
                { IsReferenceType: true } when ConstraintCheck.HasPublicParameterlessConstructor(symbol) => [new ModuleConstraint(ConstraintKind.Class), new ModuleConstraint(ConstraintKind.New)],
                { IsReferenceType: true } => [new ModuleConstraint(ConstraintKind.Class)],
                { IsUnmanagedType: true } => [new ModuleConstraint(ConstraintKind.Unmanaged)],
                _ => [new ModuleConstraint(ConstraintKind.Struct)],
            };
            visitors.Add(new ModuleVisitor(
                [hidden],
                GeneratedNames.ForType(VisitorPrefix, hidden),
                GeneratedNames.ForType(AcceptPrefix, hidden),
                [new ModuleTypeParameter("__T0", constraints)]));
        }

        return visitors.Count == 0 ? plan : plan with { Info = plan.Info with { Visitors = visitors.ToImmutableEquatableArray() } };
    }

    /// <summary>
    /// The hidden types in the type arguments of the core service type of each requested type of the module output: the
    /// dependencies of the instance definitions and of their decorators, and the demands. Each inaccessible node of a
    /// hidden type is a type of this assembly, and it mentions no type parameter.
    /// </summary>
    private static ImmutableEquatableArray<NamedTypeRef> HiddenTypes(List<ModuleEntry> entries, ImmutableEquatableArray<ModuleDemand> demands, string assembly)
    {
        List<NamedTypeRef> found = [];
        IEnumerable<TypeRef> requested = entries
            .SelectMany(static e => e.Definition.Creation.Dependencies.Concat(e.Decorators.SelectMany(static d => d.Dependencies)))
            .Where(static d => d.KeyMode != SiteKeyMode.ServiceKey)
            .Select(static d => d.Type)
            .Concat(demands.Select(static d => d.Type));
        foreach(TypeRef type in requested)
        {
            if(WrapperRequest.Parse(type) is not { Core: NamedTypeRef { Arguments: { } arguments } })
            {
                continue;
            }

            foreach(TypeRef argument in arguments)
            {
                Closing.CollectHiddenTypes(argument, static n => n.IsAccessible, found);
            }
        }

        return found
            .Where(t => !Closing.IsPattern(t) && Closing.IsWritableIn(t, assembly, internalsVisible: false))
            .OrderBy(static t => t.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal)
            .ToImmutableEquatableArray();
    }

    /// <summary>
    /// The keys of the instance definitions of the assembly scope that another assembly cannot write (SGIOC105): the key
    /// of the definition, and each key that a dependency site specifies, also of a decorator. An <c>InheritKey</c> is the
    /// key of the definition. The check covers each definition of the assembly scope before closing: an open registration
    /// is in the module output also when nothing closes it, and a key has no type parameter, so the derived registrations
    /// have the keys of their open registration.
    /// </summary>
    /// <param name="definitions">The instance definitions of the assembly scope before closing.</param>
    /// <returns>The definition, the index of the site in <see cref="ClosedDefinition.Dependencies"/> or -1 for the key of the definition, and the key.</returns>
    public static IEnumerable<(ClosedDefinition Definition, int Site, KeyRef Key)> InaccessibleKeys(ImmutableEquatableArray<ClosedDefinition> definitions)
    {
        foreach(ClosedDefinition definition in definitions)
        {
            if(definition.Key is { IsAccessible: false } key)
            {
                yield return (definition, -1, key);
            }

            for(int i = 0; i < definition.Dependencies.Length; i++)
            {
                if(definition.Dependencies[i] is { KeyMode: SiteKeyMode.Specified, Key: { IsAccessible: false } siteKey })
                {
                    yield return (definition, i, siteKey);
                }
            }
        }
    }

    /// <summary>
    /// The type constraints of the open registrations and of the generic decorators of the assembly scope that another
    /// assembly cannot write (SGIOC106). The check covers each instance definition of this assembly, also one that is
    /// not yet in the module output.
    /// </summary>
    /// <param name="definitions">The instance definitions of the assembly scope before closing.</param>
    /// <returns>
    /// The instance definition, the generic decorator or <see langword="null"/> for the open registration itself, and
    /// the constraint, once for each constraint.
    /// </returns>
    public static IEnumerable<(ClosedDefinition Definition, Decorator? Decorator, TypeRef Constraint)> InaccessibleConstraints(ImmutableEquatableArray<ClosedDefinition> definitions)
        => definitions
            .Where(static d => d.Module is null)
            .SelectMany(static d => Inaccessible(d.TypeParameters).Select(c => (d, (Decorator?)null, c))
                .Concat(d.Decorators.SelectMany(x => Inaccessible(x.TypeParameters).Select(c => (d, (Decorator?)x, c)))));

    private static IEnumerable<TypeRef> Inaccessible(ImmutableEquatableArray<ModuleTypeParameter>? parameters)
        => parameters?.SelectMany(static p => p.Constraints).Select(static c => c.Type).Where(static t => t is { IsFullyAccessible: false }).OfType<TypeRef>() ?? [];

    /// <summary>Whether the module output has the open registration: one of this assembly.</summary>
    private static bool IsSupportedOpen(ClosedDefinition definition)
        => definition is { Module: null, IsOpen: true };

    /// <summary>
    /// Whether the module output has the closed definition. The module output has only the definitions of this assembly,
    /// not those of the modules that it imports (Module.Json.spec, "Root object"): the concrete registrations, and the
    /// derived registrations whose type arguments contain an inaccessible type
    /// (Module.Output.spec, "Closing entry"). The composition root closes the other derived registrations itself. A
    /// derived registration of an open registration of an imported module is in the output too: its entries call the
    /// entries of that module for each type that this assembly cannot write. The module output does not use
    /// <c>InternalsVisibleTo</c>: the assembly view closes an open registration with an internal type of another
    /// assembly that gives this assembly its internals, but the module output does not have that derived registration.
    /// </summary>
    /// <param name="definition">The closed definition of the assembly view.</param>
    /// <param name="assembly">The simple name of the assembly of the module.</param>
    private static bool IsSupported(ClosedDefinition definition, string assembly)
        => !definition.IsOpen
            && (definition.IsDerived
                ? TypeArguments(definition)?.Any(static a => !a.IsFullyAccessible) == true
                    && IsClosedWithoutInternalsVisibleTo(definition, assembly)
                : definition.Module is null);

    /// <summary>
    /// Whether another assembly can write the type arguments of each generic decorator of a concrete registration that
    /// the mapping of this assembly gives. The composition root must call the generic decorator entry with them. When it
    /// cannot, the module outputs the closed decorators of the mapping, each with a non-generic decorator entry.
    /// </summary>
    /// <param name="definition">The closed definition of the assembly view, with the mapped decorators.</param>
    /// <param name="declaration">The decorators of its declaration.</param>
    private static bool AreDecoratorsWritable(ClosedDefinition definition, ImmutableEquatableArray<Decorator> declaration)
        => definition.Decorators.All(d => d.Type.Arguments?.All(static a => a.IsFullyAccessible) != false
            || !declaration.Any(x => x.TypeParameters is not null && x.Type.Equals(d.Type.Definition)));

    /// <summary>
    /// Whether this assembly can write the type arguments of a derived registration, and those of its decorators of
    /// imported modules, without <c>InternalsVisibleTo</c>.
    /// </summary>
    private static bool IsClosedWithoutInternalsVisibleTo(ClosedDefinition definition, string assembly)
        => TypeArguments(definition)!.All(a => Closing.IsWritableIn(a, assembly, internalsVisible: false))
            && definition.Decorators.All(d => d is not { Creation: EntryCreation } || d.Type.Arguments?.All(a => Closing.IsWritableIn(a, assembly, internalsVisible: false)) != false);

    /// <summary>The type arguments of a derived registration: of its implementation type, or of its factory method.</summary>
    private static ImmutableEquatableArray<TypeRef>? TypeArguments(ClosedDefinition definition)
        => definition.Source.Kind == SourceKind.Factory ? definition.Source.Arguments : definition.Source.Type.Arguments;

    /// <summary>
    /// The type entries (Module.Output.spec, "Which types have a type entry"). Item 1: each inaccessible service type of a
    /// definition. The implementation type is one of them. Item 2: <c>IEnumerable&lt;S&gt;</c> for each one. For an
    /// asynchronous definition, also <c>Task&lt;S&gt;</c>, <c>IEnumerable&lt;Task&lt;S&gt;&gt;</c>, <c>IocTask&lt;S&gt;</c> and <c>IEnumerable&lt;IocTask&lt;S&gt;&gt;</c>. Item 3: each inaccessible layer of
    /// each requested type (see <see cref="AddLayers"/>). This covers the dependencies of the definitions, of the
    /// decorators of the module info, and the demands. A wrapper type also has a wrapper entry. A type that mentions a
    /// type parameter belongs to its open registration, or to its generic decorator (Module.Json.spec, "Type entries"):
    /// the key of the removal of duplicates is the type and the owner, and the name of the entry has the owner too.
    /// </summary>
    /// <param name="entries">The construction entries, in the order of the definitions of the module info.</param>
    /// <param name="demands">The demands of the module info.</param>
    /// <param name="wellKnown">The definitions of the types of item 2, or <see langword="null"/>.</param>
    private static ImmutableEquatableArray<ModuleTypeEntry> TypeEntries(List<ModuleEntry> entries, ImmutableEquatableArray<ModuleDemand> demands, TaskCollectionTypes? wellKnown)
    {
        HashSet<(TypeRef Type, int? Owner, int? Decorator)> types = [];

        // The type entries of the dependencies of a generic decorator belong to the decorator: to the first definition
        // that uses the decorator type
        Dictionary<NamedTypeRef, (int Definition, int Decorator)> owners = [];
        for(int index = 0; index < entries.Count; index++)
        {
            ClosedDefinition definition = entries[index].Definition;
            HashSet<TypeRef> own = [];

            // A decorator of an open registration that has an asynchronous injection method can make it asynchronous
            bool async = definition.IsAsync || (definition.IsOpen && entries[index].Decorators.Any(static d => d.IsAsync));
            foreach(TypeRef serviceType in definition.ServiceTypes.Where(static t => !t.IsFullyAccessible))
            {
                own.Add(serviceType);
                if(wellKnown is null)
                {
                    continue;
                }

                // A request for IEnumerable<S> of an asynchronous definition throws, so the composition root needs it too
                own.Add(wellKnown.Enumerable with { Arguments = [serviceType] });
                if(async)
                {
                    TypeRef task = wellKnown.Task with { Arguments = [serviceType] };
                    own.Add(task);
                    own.Add(wellKnown.Enumerable with { Arguments = [task] });

                    // The stand-in that the service collection extension registers, and the collection of them (ADR IocRewrite/0033)
                    if(wellKnown.StandIn is { } standIn)
                    {
                        TypeRef stand = standIn with { Arguments = [serviceType] };
                        own.Add(stand);
                        own.Add(wellKnown.Enumerable with { Arguments = [stand] });
                    }
                }
            }

            foreach(Dependency dependency in definition.Creation.Dependencies.Where(static d => d.KeyMode != SiteKeyMode.ServiceKey))
            {
                AddLayers(own, dependency.Type, wellKnown);
            }

            ImmutableEquatableArray<Decorator> decorators = entries[index].Decorators;
            for(int x = 0; x < decorators.Length; x++)
            {
                Decorator decorator = decorators[x];
                HashSet<TypeRef> layers = [];
                foreach(Dependency dependency in decorator.Dependencies.Where(static d => d.KeyMode != SiteKeyMode.ServiceKey))
                {
                    AddLayers(layers, dependency.Type, wellKnown);
                }

                // A decorator that is not generic has no type parameters, so its types have no owner
                if(decorator.TypeParameters is null)
                {
                    types.UnionWith(layers.Select(static t => (t, (int?)null, (int?)null)));
                    continue;
                }

                if(!owners.TryGetValue(decorator.Type, out (int Definition, int Decorator) owner))
                {
                    owners[decorator.Type] = owner = (index, x);
                }

                types.UnionWith(layers.Select(t => Closing.IsPattern(t) ? (t, (int?)owner.Definition, (int?)owner.Decorator) : (t, null, null)));
            }

            foreach(TypeRef type in own)
            {
                types.Add((type, Closing.IsPattern(type) ? index : null, null));
            }
        }

        HashSet<TypeRef> demanded = [];
        foreach(ModuleDemand demand in demands)
        {
            AddLayers(demanded, demand.Type, wellKnown);
        }

        types.UnionWith(demanded.Select(static t => (t, (int?)null, (int?)null)));
        return types
            .OrderBy(static t => t.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static t => t.Owner ?? -1)
            .ThenBy(static t => t.Decorator ?? -1)
            .Select(t =>
            {
                string? owner = t switch
                {
                    { Owner: { } o, Decorator: { } x } => GeneratedNames.For(DecoratePrefix, entries[o].Decorators[x].Type),
                    { Owner: { } o } => entries[o].Name,
                    _ => null,
                };
                return new ModuleTypeEntry(t.Type, GeneratedNames.ForType(TypePrefix, t.Type, owner))
                {
                    Wrap = HasWrapperEntry(t.Type) ? GeneratedNames.ForType(WrapPrefix, t.Type, owner) : null,
                    Definition = t.Owner,
                    Decorator = t.Decorator,
                };
            })
            .ToImmutableEquatableArray();
    }

    /// <summary>Whether the type entry of <paramref name="type"/> has a wrapper entry: a wrapper type, or the stand-in <c>IocTask&lt;X&gt;</c>.</summary>
    /// <param name="type">The type of the type entry.</param>
    /// <returns>Whether it has a wrapper entry.</returns>
    public static bool HasWrapperEntry(TypeRef type) => WrapperTypes.IsWrapper(type) || type is NamedTypeRef { MetadataName: TaskCollectionTypes.StandInName };

    /// <summary>
    /// Adds the inaccessible layers of a requested type that have a type entry (Module.Output.spec, "Which types have a
    /// type entry", item 3): the requested type, each wrapper layer, and the core service type. A collection layer also
    /// adds <c>IEnumerable&lt;X&gt;</c> of its element: the composition root creates each collection type with its wrapper
    /// entry and merges with the fallback provider by its <c>Type</c>. The importer uses the same rule for the types that
    /// it needs.
    /// </summary>
    /// <param name="types">The set that gets the types.</param>
    /// <param name="type">The requested type.</param>
    /// <param name="wellKnown">The definition of <c>IEnumerable&lt;T&gt;</c>, or <see langword="null"/> when the compilation does not have it.</param>
    public static void AddLayers(HashSet<TypeRef> types, TypeRef type, TaskCollectionTypes? wellKnown)
    {
        while(true)
        {
            if(!type.IsFullyAccessible)
            {
                types.Add(type);
                if(wellKnown is not null && WrapperRequest.ElementOf(type) is { } element)
                {
                    types.Add(wellKnown.Enumerable with { Arguments = [element] });
                }
            }

            if(!WrapperTypes.IsWrapper(type))
            {
                return;
            }

            // The inner layer is the element of an array, or the last type argument: the value of a pair or a
            // dictionary, and the result of a Func
            type = type is ArrayTypeRef array ? array.Element : ((NamedTypeRef)type).Arguments![^1];
        }
    }

    /// <summary>
    /// The dependencies of the entry: the dependency sites of the instance itself but the <c>[ServiceKey]</c> parameters,
    /// which the entry supplies. The sites of the decorators belong to their own entries.
    /// </summary>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The index of each dependency in <see cref="ClosedDefinition.Dependencies"/>, in the parameter order of the entry.</returns>
    public static IEnumerable<int> EntryDependencies(ClosedDefinition definition)
        => Enumerable.Range(0, definition.Creation.Dependencies.Length).Where(i => definition.Dependencies[i].KeyMode != SiteKeyMode.ServiceKey);

    // The module class whose entry creates a decorator, or null for a decorator that this assembly creates
    private static NamedTypeRef? ModuleOf(Decorator decorator) => (decorator.Creation as EntryCreation)?.Module;

    private static ModuleDefinition Definition(ModuleEntry entry, Dictionary<(NamedTypeRef Type, NamedTypeRef? Module), ModuleDecoratorEntry> decorators)
    {
        ClosedDefinition definition = entry.Definition;
        DefinitionSource source = definition.Source;
        ModuleId id = source.Kind switch
        {
            SourceKind.Implementation => new ModuleId(source.Type),
            SourceKind.Factory => new ModuleId(source.Type, source.Member)
            {
                Arity = source.Arity,
                Parameters = source.Parameters.Select(static p => p.Type).ToImmutableEquatableArray(),
                RefKinds = source.Parameters.Select(static p => RefKind(p.Prefix)).ToImmutableEquatableArray(),
                Arguments = source.Arguments,
            },
            _ => new ModuleId(source.Type, source.Member),
        };

        bool implementation = source.Kind == SourceKind.Implementation;
        ImmutableEquatableArray<int> constructorSites = implementation ? definition.Creation.ConstructorSites : [];
        return new ModuleDefinition(source.Kind, id, definition.Lifetime, entry.Name)
        {
            Derived = definition.IsDerived,
            Key = Key(definition.Key),
            TypeParameters = JsonOrder(definition.TypeParameters),
            InstanceType = implementation ? null : definition.InstanceType,

            // The implementation type itself is implicit: it is the id (Module.Json.spec, "Instance definitions")
            ServiceTypes = implementation ? definition.ServiceTypes.Skip(1).ToImmutableEquatableArray() : definition.ServiceTypes,
            Tags = definition.Tags ?? [],
            Async = definition.HasAsyncCreation,
            Disposable = DisposalOf(definition.Disposal, Disposal.Sync),
            AsyncDisposable = DisposalOf(definition.Disposal, Disposal.Async),
            Dependencies = EntryDependencies(definition).Select(i =>
            {
                Dependency dependency = definition.Dependencies[i];
                return new ModuleDependency(dependency.Type, dependency.Name)
                {
                    // InheritKey is already the key of the definition (Module.Json.spec, "Dependencies")
                    Key = Key(dependency.KeyIn(definition)),
                    Optional = dependency.Optional != OptionalMode.Required,
                    Constructor = constructorSites.Contains(i),
                };
            }).ToImmutableEquatableArray(),
            Decorators = entry.Decorators.Select(d => Decorator(definition, d, decorators[(d.Type, ModuleOf(d))].Name)).ToImmutableEquatableArray(),
        };
    }

    /// <summary>
    /// A decorator of the definition (Module.Json.spec, "Decorators"): all its parameters and injected members, the inner
    /// parameter included, and one chain for each parameter that can be the inner parameter of a service type. A
    /// decorator of the declaration has the chains of its service type patterns, and a generic one is the unbound
    /// generic with its type parameters. A closed decorator of the mapping has the chains of its inner parameters.
    /// </summary>
    private static ModuleDecorator Decorator(ClosedDefinition definition, Decorator decorator, string entry)
    {
        ImmutableEquatableArray<int> constructorSites = decorator.Creation.ConstructorSites;
        ImmutableEquatableArray<ModuleDependency> dependencies = decorator.Dependencies.Select((dependency, i) => new ModuleDependency(dependency.Type, dependency.Name)
        {
            Key = Key(dependency.KeyIn(definition)),
            Optional = dependency.Optional != OptionalMode.Required,
            Constructor = constructorSites.Contains(i),
            ServiceKey = dependency.KeyMode == SiteKeyMode.ServiceKey,
        }).ToImmutableEquatableArray();

        // The service types of the module info do not have the implementation type itself
        int implicitTypes = definition.Source.Kind == SourceKind.Implementation ? 1 : 0;
        List<ModuleChain> chains = [];
        for(int s = implicitTypes; s < definition.ServiceTypes.Length; s++)
        {
            IEnumerable<int> inners = decorator.Inner is { } mapped
                ? mapped[s] >= 0 ? [mapped[s]] : []
                : Definitions.InnerCandidates(decorator, definition.ServiceTypes, s);
            foreach(int inner in inners)
            {
                chains.Add(new ModuleChain(s - implicitTypes, inner));
            }
        }

        return new ModuleDecorator(decorator.Type, entry, dependencies, chains.ToImmutableEquatableArray())
        {
            TypeParameters = JsonOrder(decorator.TypeParameters),
            Async = decorator.IsAsync,
            Disposable = DisposalOf(decorator.Disposal, Disposal.Sync),
            AsyncDisposable = DisposalOf(decorator.Disposal, Disposal.Async),
        };
    }

    /// <summary>
    /// The type parameters with their constraints in the order of the module info (Module.Json.spec, "Write rules"): the
    /// special constraints first, in the order of <see cref="ConstraintKind"/>, then the type constraints by the type sort
    /// key. The model has them in the order of C# syntax, which the where clauses of the entries need.
    /// </summary>
    private static ImmutableEquatableArray<ModuleTypeParameter>? JsonOrder(ImmutableEquatableArray<ModuleTypeParameter>? parameters)
        => parameters?.Select(static p => p with
        {
            Constraints = p.Constraints
                .OrderBy(static c => c.Kind == ConstraintKind.Type ? 1 : 0)
                .ThenBy(static c => c.Kind)
                .ThenBy(static c => c.Type?.SortName, StringComparer.Ordinal)
                .ThenBy(static c => c.Type?.CanonicalString, StringComparer.Ordinal)
                .ToImmutableEquatableArray(),
        }).ToImmutableEquatableArray();

    // An interface that the type is known to implement is "yes", also when a factory checks the others at run time
    private static ModuleDisposal DisposalOf(Disposal disposal, Disposal known)
        => (disposal & known) != 0 ? ModuleDisposal.Yes : (disposal & Disposal.Runtime) != 0 ? ModuleDisposal.Runtime : ModuleDisposal.No;

    private static ImmutableEquatableArray<ModuleDemand> Demands(ImmutableEquatableArray<Demand> demands)
        => demands
            .Where(static d => !d.Unnameable)
            .Select(static d => new ModuleDemand(d.Type, d.Key is null ? DemandMode.None : d.Key.IsAnyKey ? DemandMode.AllKeyed : DemandMode.Key, d.Key is { IsAnyKey: false } key ? Key(key) : null))
            .Distinct()
            .OrderBy(static d => d.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static d => d.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static d => d.Mode)
            .ThenBy(static d => d.Key is null ? string.Empty : $"{(d.Key.Kind == KeyKind.Value ? 'V' : 'S')}|{d.Key.Type.CanonicalString}|{d.Key.Text}", StringComparer.Ordinal)
            .ToImmutableEquatableArray();

    private static ModuleKey? Key(KeyRef? key)
        => key is null ? null : new ModuleKey(key.Kind, key.Type, key.Text, key.Kind == KeyKind.Symbol ? key.ValueType : null);

    private static ModuleRefKind RefKind(string prefix) => prefix switch
    {
        "in " => ModuleRefKind.In,
        "ref readonly " => ModuleRefKind.RefReadonly,
        "ref " => ModuleRefKind.Ref,
        "out " => ModuleRefKind.Out,
        _ => ModuleRefKind.None,
    };
}
