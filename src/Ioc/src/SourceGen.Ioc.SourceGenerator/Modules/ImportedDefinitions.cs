using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>
/// Builds the closed definitions and the demands of an imported module from its module info (Module.Output.spec, "How
/// the importer resolves types", "How the importer uses entries"). Each accessible node of a type is resolved to a
/// symbol of the importer and built again from it, so that it is equal to the same type of this compilation. An
/// inaccessible node comes from the module info as it is. The exception is an inaccessible node that the importer can
/// write through <c>InternalsVisibleTo</c>: it is built again from its symbol too.
/// </summary>
internal static class ImportedDefinitions
{
    /// <summary>Builds the definitions and the demands of one module.</summary>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="module">The module class.</param>
    /// <param name="info">The module info.</param>
    /// <param name="definitions">The list that gets the definitions.</param>
    /// <param name="demands">The list that gets the demands.</param>
    /// <param name="visitors">The list that gets the accept entries.</param>
    /// <param name="malformed">
    /// The reason that the module info breaks a rule that needs the types (SGIOC206, Module.Json.spec, "Read rules"), or
    /// <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The type that the importer cannot resolve (SGIOC204), or <see langword="null"/>.</returns>
    public static TypeRef? Add(Compilation compilation, NamedTypeRef module, ModuleInfo info, List<ClosedDefinition> definitions, List<Demand> demands, List<ImportedVisitor> visitors, out string? malformed, CancellationToken cancellationToken)
    {
        malformed = null;
        if(Unresolved(compilation, info.Types.Select(static t => t.Type)) is { } unresolvedEntry)
        {
            return unresolvedEntry;
        }

        Builder builder = new(compilation, module, info);
        for(int index = 0; index < info.Definitions.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModuleDefinition definition = info.Definitions[index];

            // Only an implementation type has decorators. An inaccessible key does not occur: the module reports SGIOC105
            if((definition.Kind != SourceKind.Implementation && definition.Decorators.Length > 0)
                || !KeysAccessible(definition))
            {
                continue;
            }

            if(Unresolved(compilation, TypesOf(definition)) is { } unresolved)
            {
                return unresolved;
            }

            if(builder.Definition(definition, index, out malformed) is not { } closed)
            {
                return null;
            }

            definitions.Add(closed);
        }

        foreach(ModuleDemand demand in info.Demands)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // An inaccessible key does not occur: the module reports SGIOC105
            if(demand.Key is not null && !Accessible(demand.Key))
            {
                continue;
            }

            if(Unresolved(compilation, [demand.Type, .. TypesOf(demand.Key)]) is { } unresolved)
            {
                return unresolved;
            }

            if(builder.Demand(demand, out malformed) is not { } built)
            {
                return null;
            }

            demands.Add(built);
        }

        foreach(ModuleVisitor visitor in info.Visitors)
        {
            // A hidden type is a named type (Module.Json.spec, "Accept entries")
            if(visitor.Types.Any(static t => t is not NamedTypeRef))
            {
                continue;
            }

            if(Unresolved(compilation, visitor.Types) is { } unresolved)
            {
                return unresolved;
            }

            // A constraint of the visitor interface can be a type of an assembly that the importer does not reference.
            // This is not an import problem: only a closing that needs the accept entry cannot use it (SGIOC405)
            visitors.Add(builder.Visitor(visitor, Unresolved(compilation, TypesOf(visitor.TypeParameters)) as NamedTypeRef));
        }

        return null;
    }

    /// <summary>
    /// The first type that the importer cannot resolve, or <see langword="null"/>: the builder can then resolve each
    /// type. Only the accessible nodes are resolved: an inaccessible node has no symbol in the importer.
    /// </summary>
    private static TypeRef? Unresolved(Compilation compilation, IEnumerable<TypeRef> types)
    {
        foreach(TypeRef type in types)
        {
            if(Unresolved(compilation, type) is { } failed)
            {
                return failed;
            }
        }

        return null;
    }

    private static TypeRef? Unresolved(Compilation compilation, TypeRef type)
    {
        // An open registration: its id is an unbound generic, and its types point to its type parameters
        if(type is NamedTypeRef { IsUnboundGeneric: true } unbound)
        {
            return unbound.IsAccessible && TypeResolver.Resolve(compilation, unbound) is null ? unbound : null;
        }

        if(type.IsFullyAccessible && !Closing.IsPattern(type))
        {
            return TypeResolver.ResolveType(compilation, type, out NamedTypeRef? failed) is null ? failed ?? type : null;
        }

        switch(type)
        {
            case ArrayTypeRef array:
                return Unresolved(compilation, array.Element);
            case NamedTypeRef named:
                // A type that mentions a type parameter has no name in a message: its definition names the missing type
                if(named.IsAccessible && TypeResolver.Resolve(compilation, named.Definition) is null)
                {
                    return Closing.IsPattern(named) ? named.Definition : named;
                }

                return named.Arguments is { } arguments ? Unresolved(compilation, arguments) : null;
            default:
                return null;
        }
    }

    private static IEnumerable<TypeRef> TypesOf(ModuleDefinition definition)
        => new[] { definition.Id.Type }
            .Concat(definition.Id.Parameters)
            .Concat(definition.Id.Arguments ?? [])
            .Concat(definition.InstanceType is { } instance ? [instance] : [])
            .Concat(definition.ServiceTypes)
            .Concat(TypesOf(definition.Key))
            .Concat(definition.Dependencies.SelectMany(static d => TypesOf(d.Key).Prepend(d.Type)))
            .Concat(definition.Decorators.SelectMany(static d => d.Dependencies.SelectMany(static x => TypesOf(x.Key).Prepend(x.Type)).Prepend(d.Type).Concat(TypesOf(d.TypeParameters))))
            .Concat(TypesOf(definition.TypeParameters));

    private static IEnumerable<TypeRef> TypesOf(ImmutableEquatableArray<ModuleTypeParameter>? parameters)
        => parameters?.SelectMany(static p => p.Constraints).Select(static c => c.Type).OfType<TypeRef>() ?? [];

    private static IEnumerable<TypeRef> TypesOf(ModuleKey? key)
        => key is null ? [] : key.ValueType is { } valueType ? [key.Type, valueType] : [key.Type];

    private static bool KeysAccessible(ModuleDefinition definition)
        => (definition.Key is null || Accessible(definition.Key))
            && definition.Dependencies.Concat(definition.Decorators.SelectMany(static d => d.Dependencies)).All(static d => d.Key is null || Accessible(d.Key));

    private static bool Accessible(ModuleKey key) => key.Type.IsFullyAccessible && key.ValueType is null or { IsFullyAccessible: true };

    /// <summary>
    /// The types of a definition that the composition root cannot write and must use by <c>Type</c> or create with a
    /// wrapper entry (Module.Output.spec, "Which types have a type entry"). The decorators have their own types.
    /// </summary>
    /// <param name="closed">The definition.</param>
    /// <param name="wellKnown">The definitions of <c>IEnumerable&lt;T&gt;</c> and <c>Task&lt;T&gt;</c>, or <see langword="null"/>.</param>
    /// <returns>The types.</returns>
    public static HashSet<TypeRef> NeededTypes(ClosedDefinition closed, TaskCollectionTypes? wellKnown)
    {
        HashSet<TypeRef> needed = [];

        // A decorator of an open registration that has an asynchronous injection method can make it asynchronous
        bool async = closed.IsAsync || (closed.IsOpen && closed.Decorators.Any(static d => d.IsAsync));
        foreach(TypeRef serviceType in closed.ServiceTypes.Where(static t => !t.IsFullyAccessible))
        {
            needed.Add(serviceType);
            if(wellKnown is null)
            {
                continue;
            }

            needed.Add(wellKnown.Enumerable with { Arguments = [serviceType] });

            // The Task<S> of an asynchronous definition, and the collection of the tasks that the lookup table has.
            // The service collection extension registers the stand-in IocTask<S> and collects it (ADR IocRewrite/0033)
            if(async)
            {
                needed.Add(wellKnown.Task with { Arguments = [serviceType] });
                needed.Add(wellKnown.Of(serviceType));
                if(wellKnown.StandIn is { } standIn)
                {
                    TypeRef stand = standIn with { Arguments = [serviceType] };
                    needed.Add(stand);
                    needed.Add(wellKnown.Enumerable with { Arguments = [stand] });
                }
            }
        }

        // The decorators have their own type entries
        foreach(Dependency dependency in closed.Creation.Dependencies.Where(static d => d.IsSite))
        {
            ModuleBuilder.AddLayers(needed, dependency.Type, wellKnown);
        }

        return needed;
    }

    private sealed class Builder(Compilation compilation, NamedTypeRef module, ModuleInfo info)
    {
        private readonly TaskCollectionTypes? wellKnown = TaskCollectionTypes.Create(compilation);

        // The type entries by their type and their owner, built again as each type of a definition is: the composition
        // root compares them by structure (Module.Json.spec, "Type entries")
        private Dictionary<(TypeRef Type, int? Owner), ModuleTypeEntry>? entries;

        // The type entries that belong to a decorator, by their type and the decorator type: the composition root does
        // not compare the index of the instance definition
        private Dictionary<(TypeRef Type, TypeRef Decorator), ModuleTypeEntry>? decoratorEntries;

        // The check of the constraints of the generic decorators of the concrete registrations, created when one has a constraint
        private ConstraintCheck? constraints;

        /// <summary>
        /// Builds the closed definition, with the type entries that the composition root needs for it. A type that
        /// mentions a type parameter of an open registration has the entry that belongs to the registration.
        /// </summary>
        /// <param name="definition">The instance definition of the module info.</param>
        /// <param name="index">The index of the definition in the module info.</param>
        /// <param name="missing">The reason when the module info has no type entry or no wrapper entry that the definition needs.</param>
        /// <returns>The closed definition, or <see langword="null"/> with <paramref name="missing"/>.</returns>
        public ClosedDefinition? Definition(ModuleDefinition definition, int index, out string? missing)
        {
            if(Build(definition, out missing) is not { } closed)
            {
                return null;
            }

            // A concrete registration gets the mapping of its decorators here, as in the module: whether it is
            // asynchronous decides the type entries that it needs. Closing maps the derived registrations of an open one
            if(!closed.IsOpen && closed.Decorators.Length > 0)
            {
                constraints ??= closed.Decorators.Any(static d => d.HasConstraints) ? new ConstraintCheck(compilation) : null;
                closed = Definitions.MapDecorators(closed, constraints);
            }

            ImmutableEquatableArray<string>? names = definition.TypeParameters?.Select(static p => p.Name).ToImmutableEquatableArray();
            return Entries(NeededTypes(closed), index, names, out missing) is { } entries
                ? closed with { TypeEntries = closed.TypeEntries.Concat(entries).GroupBy(static e => e.Type).Select(static g => g.First()).ToImmutableEquatableArray() }
                : null;
        }

        /// <summary>
        /// The types of a definition that the composition root cannot write and must use by <c>Type</c> or create with a
        /// wrapper entry: each inaccessible service type, its <c>IEnumerable&lt;S&gt;</c> (for an asynchronous definition also
        /// <c>Task&lt;S&gt;</c>, <c>IocTask&lt;S&gt;</c> and the collections of them), and each inaccessible layer of a requested type
        /// (Module.Output.spec, "Which types have a type entry").
        /// </summary>
        private HashSet<TypeRef> NeededTypes(ClosedDefinition closed) => ImportedDefinitions.NeededTypes(closed, wellKnown);

        /// <summary>The type entries that a set of types needs, in the order of the sort name.</summary>
        /// <param name="types">The types.</param>
        /// <param name="owner">The index of the definition: the owner of the entries of the types that mention a type parameter.</param>
        /// <param name="names">The names of the type parameters of the definition for a message, or <see langword="null"/>.</param>
        /// <param name="missing">The reason when an entry is missing.</param>
        private ImmutableEquatableArray<ImportedTypeEntry>? Entries(HashSet<TypeRef> types, int? owner, ImmutableEquatableArray<string>? names, out string? missing)
        {
            List<ImportedTypeEntry> entries = [];
            foreach(TypeRef type in types
                .OrderBy(static t => t.SortName, StringComparer.Ordinal)
                .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal))
            {
                if(Entry(type, Closing.IsPattern(type) ? owner : null, names, out missing) is not { } entry)
                {
                    return null;
                }

                entries.Add(entry);
            }

            missing = null;
            return entries.ToImmutableEquatableArray();
        }

        // A type that mentions a type parameter is written with the names of the type parameters of its definition
        private static string Display(TypeRef type, ImmutableEquatableArray<string>? names)
            => names is null ? Emit.TypeNames.Display(type) : Emit.TypeNames.Display(type, names);

        /// <summary>The type entry of a type and its owner. A wrapper type needs its wrapper entry too.</summary>
        private ImportedTypeEntry? Entry(TypeRef type, int? owner, ImmutableEquatableArray<string>? names, out string? missing)
        {
            entries ??= info.Types.Where(static t => t.Decorator is null).GroupBy(t => (Type(t.Type), t.Definition)).ToDictionary(static g => g.Key, static g => g.First());
            return Found(entries.TryGetValue((type, owner), out ModuleTypeEntry? entry) ? entry : null, type, names, out missing);
        }

        /// <summary>
        /// The type entry of a type of a decorator: one that belongs to the decorator type when the type mentions a type
        /// parameter of the decorator, and one without an owner when it does not (Module.Json.spec, "Type entries").
        /// <paramref name="decorator"/> is the decorator type of the module info.
        /// </summary>
        private ImportedTypeEntry? DecoratorEntry(TypeRef type, TypeRef decorator, ImmutableEquatableArray<string>? names, out string? missing)
        {
            if(!Closing.IsPattern(type))
            {
                return Entry(type, null, null, out missing);
            }

            // The decorator type of the module info as it is: the importer does not resolve the decorators of the other
            // definitions before it checks them
            decoratorEntries ??= info.Types
                .Where(static t => t is { Definition: not null, Decorator: not null })
                .GroupBy(t => (Type(t.Type), info.Definitions[t.Definition!.Value].Decorators[t.Decorator!.Value].Type))
                .ToDictionary(static g => g.Key, static g => g.First());
            return Found(decoratorEntries.TryGetValue((type, decorator), out ModuleTypeEntry? entry) ? entry : null, type, names, out missing);
        }

        private ImportedTypeEntry? Found(ModuleTypeEntry? entry, TypeRef type, ImmutableEquatableArray<string>? names, out string? missing)
        {
            missing = entry is null ? $"'types' has no entry for '{Display(type, names)}'"
                : entry.Wrap is null && ModuleBuilder.HasWrapperEntry(type) ? $"the entry of '{Display(type, names)}' in 'types' has no 'wrap'"
                : null;
            return missing is null ? new ImportedTypeEntry(type, module, entry!.Entry, entry.Wrap) : null;
        }

        private ClosedDefinition? Build(ModuleDefinition definition, out string? missing)
        {
            missing = null;
            NamedTypeRef type = (NamedTypeRef)Type(definition.Id.Type);

            // The id of an open implementation type is an unbound generic. The instance type points to the type parameters
            NamedTypeRef implementation = definition is { Kind: SourceKind.Implementation, TypeParameters: { } parameters }
                ? type with { Arguments = Enumerable.Range(0, parameters.Length).Select(static i => (TypeRef)new TypeParameterRef(i)).ToImmutableEquatableArray() }
                : type;
            DefinitionSource source = definition.Kind switch
            {
                SourceKind.Implementation => DefinitionSource.Of(type),
                SourceKind.Factory => new DefinitionSource(
                    SourceKind.Factory,
                    type,
                    definition.Id.Member!,
                    definition.Id.Parameters.Select((p, i) => new SourceParameter(Type(p), Prefix(definition.Id.RefKinds[i]))).ToImmutableEquatableArray(),
                    definition.Id.Arity,
                    definition.Id.Arguments?.Select(Type).ToImmutableEquatableArray()),
                _ => new DefinitionSource(SourceKind.Instance, type, definition.Id.Member!, []),
            };
            TypeRef instanceType = definition.InstanceType is { } instance ? Type(instance) : implementation;
            TypeRef[] listed = [.. definition.ServiceTypes.Select(Type)];
            IEnumerable<TypeRef> others = listed
                .Where(t => definition.Kind != SourceKind.Implementation || !t.Equals(implementation))
                .Distinct()
                .OrderBy(static t => t.SortName, StringComparer.Ordinal)
                .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal);
            ImmutableEquatableArray<TypeRef> serviceTypes = definition.Kind == SourceKind.Implementation ? [implementation, .. others] : [.. others];

            List<Decorator> decorators = [];
            foreach(ModuleDecorator decorator in definition.Decorators)
            {
                if(Decorator(decorator, out missing) is not { } built)
                {
                    return null;
                }

                decorators.Add(built);
            }

            return new ClosedDefinition(
                source,
                instanceType,
                Key(definition.Key),
                definition.Lifetime,
                serviceTypes,
                Creation(definition.Entry, definition.Dependencies, definition.Async, !(definition.InstanceType ?? definition.Id.Type).IsFullyAccessible),
                DisposalOf(definition.Disposable, definition.AsyncDisposable),
                decorators.ToImmutableEquatableArray(),
                definition.Tags.Length == 0 ? null : definition.Tags,
                // A derived registration that the module closes itself has a closing entry (Module.Output.spec, "Closing entry")
                IsDerived: definition.Derived,
                // The entry returns the task of the result of the factory: its service types are cast as for a factory of this assembly
                IsAsyncFactory: definition.Async && definition.Kind == SourceKind.Factory)
            {
                // The constraints of an open registration, for the check of its type arguments when its type is inaccessible
                TypeParameters = TypeParameters(definition.TypeParameters),
            };
        }

        /// <summary>An accept entry, with its hidden types and its constraints built again in the importer.</summary>
        /// <param name="visitor">The accept entry of the module info.</param>
        /// <param name="missing">The type of a constraint that the importer cannot resolve, or <see langword="null"/>.</param>
        /// <returns>The accept entry.</returns>
        public ImportedVisitor Visitor(ModuleVisitor visitor, NamedTypeRef? missing)
            => new(visitor.Types.Select(t => (NamedTypeRef)Type(t)).ToImmutableEquatableArray(), module, visitor.Interface, visitor.Entry, missing is null ? TypeParameters(visitor.TypeParameters)! : visitor.TypeParameters)
            {
                Missing = missing,
            };

        // The type parameters of the module info, with the constraint types built again in the importer
        private ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters(ImmutableEquatableArray<ModuleTypeParameter>? parameters)
            => parameters?
                .Select(p => p with { Constraints = p.Constraints.Select(c => c.Type is { } t ? c with { Type = Type(t) } : c).ToImmutableEquatableArray() })
                .ToImmutableEquatableArray();

        /// <summary>
        /// A decorator of the module info before the mapping (Module.Json.spec, "Decorators"). The importer does not decide
        /// which parameters can be the inner parameter: the key of the module info has already replaced
        /// <c>InheritKey</c>, so the dependencies do not show it. The inner parameters of <c>chains</c> are the parameters
        /// that can be the inner parameter. The mapping matches each closed service type against their types, as for a
        /// decorator of this assembly (see <see cref="Definitions.MapDecorators"/>). A parameter that can be the inner
        /// parameter of one service type pattern can match a closed type of that pattern only, so the importer needs no
        /// service index. The type entries of the dependencies come with the decorator.
        /// </summary>
        /// <param name="decorator">The decorator of the module info.</param>
        /// <param name="missing">The reason when the module info has no type entry or no wrapper entry that the decorator needs.</param>
        /// <returns>The decorator, or <see langword="null"/> with <paramref name="missing"/>.</returns>
        private Decorator? Decorator(ModuleDecorator decorator, out string? missing)
        {
            NamedTypeRef type = (NamedTypeRef)Type(decorator.Type);
            EntryCreation creation = Creation(decorator.Entry, decorator.Dependencies, decorator.Async, !decorator.Type.IsFullyAccessible);
            ImmutableEquatableArray<ModuleTypeParameter>? parameters = TypeParameters(decorator.TypeParameters);
            ImmutableEquatableArray<string>? names = parameters?.Select(static p => p.Name).ToImmutableEquatableArray();
            HashSet<TypeRef> needed = [];
            foreach(Dependency dependency in creation.Dependencies.Where(static d => d.KeyMode != SiteKeyMode.ServiceKey))
            {
                ModuleBuilder.AddLayers(needed, dependency.Type, wellKnown);
            }

            List<ImportedTypeEntry> typeEntries = [];
            foreach(TypeRef needs in needed.OrderBy(static t => t.SortName, StringComparer.Ordinal).ThenBy(static t => t.CanonicalString, StringComparer.Ordinal))
            {
                if(DecoratorEntry(needs, decorator.Type, names, out missing) is not { } entry)
                {
                    return null;
                }

                typeEntries.Add(entry);
            }

            missing = null;
            return new Decorator(
                type,
                creation,
                DisposalOf(decorator.Disposable, decorator.AsyncDisposable),
                TypeParameters: parameters,
                HasConstraints: parameters?.Any(static p => p.Constraints.Length > 0) == true)
            {
                InnerSites = decorator.Chains.Select(static c => c.Inner).Distinct().OrderBy(static i => i).ToImmutableEquatableArray(),
                TypeEntries = typeEntries.ToImmutableEquatableArray(),
            };
        }

        /// <summary>The call of an entry with the dependencies of the module info, in the order of its parameters.</summary>
        /// <param name="entry">The name of the entry.</param>
        /// <param name="moduleDependencies">The dependencies.</param>
        /// <param name="isAsync">Whether the entry returns a task.</param>
        /// <param name="returnsObject">Whether the entry returns <see cref="object"/>: the instance type of the module info is inaccessible.</param>
        private EntryCreation Creation(string entry, ImmutableEquatableArray<ModuleDependency> moduleDependencies, bool isAsync, bool returnsObject)
        {
            List<Dependency> dependencies = [];
            List<int> constructorSites = [];
            for(int i = 0; i < moduleDependencies.Length; i++)
            {
                ModuleDependency dependency = moduleDependencies[i];
                TypeRef type = Type(dependency.Type);
                KeyRef? key = Key(dependency.Key);
                dependencies.Add(new Dependency(
                    type,
                    dependency.Name,
                    ByReference: false,
                    dependency.Optional ? OptionalMode.Default : OptionalMode.Required,
                    IsValueType: type is NamedTypeRef { IsValueType: true },
                    KeyMode: dependency.ServiceKey ? SiteKeyMode.ServiceKey
                        : key is null ? SiteKeyMode.None
                        : SiteKeyMode.Specified,
                    Key: dependency.ServiceKey ? null : key));
                if(dependency.Constructor)
                {
                    constructorSites.Add(i);
                }
            }

            return new EntryCreation(module, entry, dependencies.ToImmutableEquatableArray(), constructorSites.ToImmutableEquatableArray(), isAsync) { ReturnsObject = returnsObject };
        }

        private static Disposal DisposalOf(ModuleDisposal disposable, ModuleDisposal asyncDisposable)
            => (disposable == ModuleDisposal.Yes ? Disposal.Sync : Disposal.None)
                | (asyncDisposable == ModuleDisposal.Yes ? Disposal.Async : Disposal.None)
                | (disposable == ModuleDisposal.Runtime || asyncDisposable == ModuleDisposal.Runtime ? Disposal.Runtime : Disposal.None);

        /// <summary>
        /// Builds a demand, with the type entries of each inaccessible layer of its type: the composition root creates
        /// the wrapper types of the demand and adds them to its lookup table (Module.Output.spec, "Which types have a
        /// type entry", item 3).
        /// </summary>
        /// <param name="demand">The demand of the module info.</param>
        /// <param name="missing">The reason when the module info has no type entry or no wrapper entry that the demand needs.</param>
        /// <returns>The demand, or <see langword="null"/> with <paramref name="missing"/>.</returns>
        public Demand? Demand(ModuleDemand demand, out string? missing)
        {
            TypeRef type = Type(demand.Type);
            HashSet<TypeRef> needed = [];
            ModuleBuilder.AddLayers(needed, type, wellKnown);
            if(Entries(needed, null, null, out missing) is not { } entries)
            {
                return null;
            }

            KeyRef? key = demand.Mode switch
            {
                DemandMode.AllKeyed => KeyReader.AnyKey(compilation),
                DemandMode.Key => Key(demand.Key),
                _ => null,
            };
            return new Demand(type, key) { TypeEntries = entries.Length == 0 ? null : entries };
        }

        private static string Prefix(ModuleRefKind kind) => kind switch
        {
            ModuleRefKind.In => "in ",
            ModuleRefKind.RefReadonly => "ref readonly ",
            ModuleRefKind.Ref => "ref ",
            ModuleRefKind.Out => "out ",
            _ => string.Empty,
        };

        private KeyRef? Key(ModuleKey? key)
        {
            if(key is null)
            {
                return null;
            }

            ITypeSymbol type = Symbol(key.Type);
            if(key.Kind == KeyKind.Symbol)
            {
                return new KeyRef(KeyKind.Symbol, Build(type), key.Text, Type(key.ValueType!));
            }

            TypeRef reference = Build(type);
            return new KeyRef(KeyKind.Value, reference, key.Text, reference, LiteralOf(type));
        }

        // The kind of literal follows the type of the value, as for a key of this compilation (KeyReader.FromConstant)
        private static KeyLiteral LiteralOf(ITypeSymbol type) => type.TypeKind == TypeKind.Enum ? KeyLiteral.Enum : type.SpecialType switch
        {
            SpecialType.System_Boolean => KeyLiteral.Boolean,
            SpecialType.System_Char => KeyLiteral.Char,
            SpecialType.System_String => KeyLiteral.String,
            SpecialType.System_Single => KeyLiteral.Single,
            SpecialType.System_Double => KeyLiteral.Double,
            _ => KeyLiteral.Integer,
        };

        /// <summary>
        /// Builds a type of the module info again in the importer. A fully accessible type comes from its symbol. In a
        /// type with an inaccessible node, each accessible node comes from its symbol. An inaccessible node comes from
        /// the module info, or from its symbol when the importer can write it through <c>InternalsVisibleTo</c>
        /// (Module.Output.spec, "How the importer resolves types").
        /// </summary>
        private TypeRef Type(TypeRef type) => type switch
        {
            // A type parameter of an open registration, and the unbound generic of its id
            TypeParameterRef => type,
            NamedTypeRef { IsUnboundGeneric: true, IsAccessible: true } unbound => ((NamedTypeRef)Build(TypeResolver.Resolve(compilation, unbound)!)).Definition,
            _ when type.IsFullyAccessible && !Closing.IsPattern(type) => Build(Symbol(type)),
            ArrayTypeRef array => array with { Element = Type(array.Element) },
            NamedTypeRef { IsAccessible: false } named => InternalsVisible(named) with { Arguments = named.Arguments?.Select(Type).ToImmutableEquatableArray() },
            NamedTypeRef named => (NamedTypeRef)Build(TypeResolver.Resolve(compilation, named.Definition)!) with { Arguments = named.Arguments?.Select(Type).ToImmutableEquatableArray() },
            _ => type,
        };

        // An inaccessible node of an assembly that gives its internals to the importer, built again from its symbol as
        // the types of this compilation are. Without the symbol, the node stays as the module info gives it
        private NamedTypeRef InternalsVisible(NamedTypeRef named)
            => TypeResolver.Resolve(compilation, named.Definition) is { } symbol && Build(symbol) is NamedTypeRef { IsInternalsVisible: true } visible
                ? visible.Definition
                : named;

        // Add has checked that each type can be resolved
        private ITypeSymbol Symbol(TypeRef type) => TypeResolver.ResolveType(compilation, type, out _)!;

        private TypeRef Build(ITypeSymbol symbol) => TypeRefFactory.Create(symbol, compilation)!;
    }
}
