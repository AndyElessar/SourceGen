using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>The construction entry of one instance definition of the module (Module.Output.spec, "Construction entry").</summary>
/// <param name="Definition">The closed definition.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleEntry(ClosedDefinition Definition, string Name);

/// <summary>The decorator entry of one decorator type (Module.Output.spec, "Decorator entry").</summary>
/// <param name="Decorator">The decorator, as the first instance definition that uses it has it.</param>
/// <param name="Name">The method name of the entry.</param>
internal sealed record ModuleDecoratorEntry(Decorator Decorator, string Name);

/// <summary>Everything that the code of the module output needs.</summary>
/// <param name="Module">The module class.</param>
/// <param name="Info">The module info.</param>
/// <param name="Entries">The construction entries, in the order of the definitions of the module info.</param>
/// <param name="Decorators">The decorator entries, one for each decorator type, by the sort name of the type.</param>
internal sealed record ModulePlan(ModuleModel Module, ModuleInfo Info, ImmutableEquatableArray<ModuleEntry> Entries, ImmutableEquatableArray<ModuleDecoratorEntry> Decorators);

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

        // One decorator entry for each decorator type, whatever the number of definitions that use it
        Dictionary<NamedTypeRef, ModuleDecoratorEntry> decorators = [];
        string assembly = module.Type.Assembly;
        foreach(ClosedDefinition definition in definitions
            .Where(d => IsSupported(d, assembly))
            .Concat(merged.Where(IsSupportedOpen))
            .OrderBy(static d => d.IsDerived ? 0 : 1)
            .ThenBy(static d => d.Source.SortName, StringComparer.Ordinal)
            .ThenBy(static d => KeyRef.CanonicalOf(d.Key), StringComparer.Ordinal)
            .ThenBy(static d => d.Source.CanonicalString, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModuleEntry entry = new(definition, GeneratedNames.For(CreatePrefix, definition));
            entries.Add(entry);
            foreach(Decorator decorator in definition.Decorators)
            {
                if(!decorators.ContainsKey(decorator.Type))
                {
                    decorators[decorator.Type] = new ModuleDecoratorEntry(decorator, GeneratedNames.For(DecoratePrefix, decorator.Type));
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
            .ToImmutableEquatableArray();
        return new ModulePlan(module, info, entries.ToImmutableEquatableArray(), decoratorEntries);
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
    /// The type constraints of the open registrations of the assembly scope that another assembly cannot write
    /// (SGIOC106). The check covers each open registration of this assembly, also one that is not yet in the module
    /// output.
    /// </summary>
    /// <param name="definitions">The instance definitions of the assembly scope before closing.</param>
    /// <returns>The open registration and the constraint, once for each constraint.</returns>
    public static IEnumerable<(ClosedDefinition Definition, TypeRef Constraint)> InaccessibleConstraints(ImmutableEquatableArray<ClosedDefinition> definitions)
        => definitions
            .Where(static d => d.Module is null && d.TypeParameters is not null)
            .SelectMany(static d => d.TypeParameters!
                .SelectMany(static p => p.Constraints)
                .Where(static c => c.Type is { IsFullyAccessible: false })
                .Select(c => (d, c.Type!)));

    /// <summary>
    /// Whether the module output has the open registration: one of this assembly without decorators. The open
    /// registrations with decorators come in a later slice.
    /// </summary>
    private static bool IsSupportedOpen(ClosedDefinition definition)
        => definition is { Module: null, IsOpen: true, Decorators.Length: 0 };

    /// <summary>
    /// Whether the module output has the closed definition. The module output has only the definitions of this assembly,
    /// not those of the modules that it imports (Module.Json.spec, "Root object"): the concrete registrations, with
    /// decorators that are not generic, and the derived registrations whose type arguments contain an inaccessible type
    /// (Module.Output.spec, "Closing entry"). The composition root closes the other derived registrations itself. A
    /// derived registration of an open registration of an imported module is in the output only when this assembly can
    /// write each of its types. The derived registrations with decorators come in a later slice.
    /// </summary>
    /// <param name="definition">The closed definition of the assembly view.</param>
    /// <param name="assembly">The simple name of the assembly of the module.</param>
    private static bool IsSupported(ClosedDefinition definition, string assembly)
        => !definition.IsOpen
            && (definition.IsDerived
                ? definition.Decorators.Length == 0
                    && TypeArguments(definition)?.Any(static a => !a.IsFullyAccessible) == true
                    && (definition.Module is null || IsWritable(definition, assembly))
                : definition.Module is null && definition.Decorators.All(static d => d.Type.Arguments is null));

    /// <summary>
    /// Whether the closing entry and the type entries of a derived registration can write each of its types: the
    /// instance type, the service types, and the types of the dependencies. A type with an inaccessible node of the
    /// module of the open registration is not supported (Module.Output.spec, "Closing entry").
    /// </summary>
    private static bool IsWritable(ClosedDefinition definition, string assembly)
        => definition.ServiceTypes.Append(definition.InstanceType).Concat(definition.Dependencies.Select(static d => d.Type)).All(t => Closing.IsWritableIn(t, assembly));

    /// <summary>The type arguments of a derived registration: of its implementation type, or of its factory method.</summary>
    private static ImmutableEquatableArray<TypeRef>? TypeArguments(ClosedDefinition definition)
        => definition.Source.Kind == SourceKind.Factory ? definition.Source.Arguments : definition.Source.Type.Arguments;

    /// <summary>
    /// The type entries (Module.Output.spec, "Which types have a type entry"). Item 1: each inaccessible service type of a
    /// definition. The implementation type is one of them. Item 2: <c>IEnumerable&lt;S&gt;</c> for each one. For an
    /// asynchronous definition, also <c>Task&lt;S&gt;</c>, <c>IEnumerable&lt;Task&lt;S&gt;&gt;</c>, <c>IocTask&lt;S&gt;</c> and <c>IEnumerable&lt;IocTask&lt;S&gt;&gt;</c>. Item 3: each inaccessible layer of
    /// each requested type (see <see cref="AddLayers"/>). This covers the dependencies of the definitions and of their decorators
    /// (<see cref="ClosedDefinition.Dependencies"/> contains both), and the demands. A wrapper type also has a wrapper
    /// entry. A type that mentions a type parameter belongs to its open registration (Module.Json.spec, "Type entries"):
    /// the key of the removal of duplicates is the type and the owner, and the name of the entry has the owner too.
    /// </summary>
    /// <param name="entries">The construction entries, in the order of the definitions of the module info.</param>
    /// <param name="demands">The demands of the module info.</param>
    /// <param name="wellKnown">The definitions of the types of item 2, or <see langword="null"/>.</param>
    private static ImmutableEquatableArray<ModuleTypeEntry> TypeEntries(List<ModuleEntry> entries, ImmutableEquatableArray<ModuleDemand> demands, TaskCollectionTypes? wellKnown)
    {
        HashSet<(TypeRef Type, int? Owner)> types = [];
        for(int index = 0; index < entries.Count; index++)
        {
            ClosedDefinition definition = entries[index].Definition;
            HashSet<TypeRef> own = [];
            foreach(TypeRef serviceType in definition.ServiceTypes.Where(static t => !t.IsFullyAccessible))
            {
                own.Add(serviceType);
                if(wellKnown is null)
                {
                    continue;
                }

                // A request for IEnumerable<S> of an asynchronous definition throws, so the composition root needs it too
                own.Add(wellKnown.Enumerable with { Arguments = [serviceType] });
                if(definition.IsAsync)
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

            foreach(Dependency dependency in definition.Dependencies.Where(static d => d.KeyMode != SiteKeyMode.ServiceKey))
            {
                AddLayers(own, dependency.Type, wellKnown);
            }

            foreach(TypeRef type in own)
            {
                types.Add((type, Closing.IsPattern(type) ? index : null));
            }
        }

        HashSet<TypeRef> demanded = [];
        foreach(ModuleDemand demand in demands)
        {
            AddLayers(demanded, demand.Type, wellKnown);
        }

        types.UnionWith(demanded.Select(static t => (t, (int?)null)));
        return types
            .OrderBy(static t => t.Type.SortName, StringComparer.Ordinal)
            .ThenBy(static t => t.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static t => t.Owner ?? -1)
            .Select(t =>
            {
                string? owner = t.Owner is { } o ? entries[o].Name : null;
                return new ModuleTypeEntry(t.Type, GeneratedNames.ForType(TypePrefix, t.Type, owner))
                {
                    Wrap = HasWrapperEntry(t.Type) ? GeneratedNames.ForType(WrapPrefix, t.Type, owner) : null,
                    Definition = t.Owner,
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

    private static ModuleDefinition Definition(ModuleEntry entry, Dictionary<NamedTypeRef, ModuleDecoratorEntry> decorators)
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
            Decorators = definition.Decorators.Select(d => Decorator(definition, d, decorators[d.Type].Name)).ToImmutableEquatableArray(),
        };
    }

    /// <summary>
    /// A decorator of the definition (Module.Json.spec, "Decorators"): all its parameters and injected members, the inner
    /// parameter included, and one chain for each service type that it applies to.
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
            if(decorator.Inner?[s] is >= 0 and int inner)
            {
                chains.Add(new ModuleChain(s - implicitTypes, inner));
            }
        }

        return new ModuleDecorator(decorator.Type, entry, dependencies, chains.ToImmutableEquatableArray())
        {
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
