using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>
/// Builds the closed definitions and the demands of an imported module from its module info (Module.Output.spec, "How
/// the importer resolves types", "How the importer uses entries"). Each accessible type is resolved to a symbol of the
/// importer and built again from it, so that it is equal to the same type of this compilation.
/// </summary>
internal static class ImportedDefinitions
{
    /// <summary>Builds the definitions and the demands of one module.</summary>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="module">The module class.</param>
    /// <param name="info">The module info.</param>
    /// <param name="definitions">The list that gets the definitions.</param>
    /// <param name="demands">The list that gets the demands.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The type that the importer cannot resolve (SGIOC204), or <see langword="null"/>.</returns>
    public static TypeRef? Add(Compilation compilation, NamedTypeRef module, ModuleInfo info, List<ClosedDefinition> definitions, List<Demand> demands, CancellationToken cancellationToken)
    {
        Builder builder = new(compilation, module);
        foreach(ModuleDefinition definition in info.Definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Not supported yet: derived registrations and inaccessible types (12d), open registrations (12e),
            // decorators (12c-4). The module side does not write them yet either
            if(definition is not { Derived: false, TypeParameters: null, Decorators.Length: 0 } || !Accessible(definition))
            {
                continue;
            }

            if(Unresolved(compilation, TypesOf(definition)) is { } unresolved)
            {
                return unresolved;
            }

            definitions.Add(builder.Definition(definition));
        }

        foreach(ModuleDemand demand in info.Demands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(!demand.Type.IsFullyAccessible || (demand.Key is not null && !Accessible(demand.Key)))
            {
                continue;
            }

            if(Unresolved(compilation, [demand.Type, .. TypesOf(demand.Key)]) is { } unresolved)
            {
                return unresolved;
            }

            demands.Add(builder.Demand(demand));
        }

        return null;
    }

    /// <summary>The first type that the importer cannot resolve, or <see langword="null"/>: the builder can then resolve each type.</summary>
    private static TypeRef? Unresolved(Compilation compilation, IEnumerable<TypeRef> types)
    {
        foreach(TypeRef type in types)
        {
            if(TypeResolver.ResolveType(compilation, type, out NamedTypeRef? failed) is null)
            {
                return failed ?? type;
            }
        }

        return null;
    }

    private static IEnumerable<TypeRef> TypesOf(ModuleDefinition definition)
        => new[] { definition.Id.Type }
            .Concat(definition.Id.Parameters)
            .Concat(definition.InstanceType is { } instance ? [instance] : [])
            .Concat(definition.ServiceTypes)
            .Concat(TypesOf(definition.Key))
            .Concat(definition.Dependencies.SelectMany(static d => TypesOf(d.Key).Prepend(d.Type)));

    private static IEnumerable<TypeRef> TypesOf(ModuleKey? key)
        => key is null ? [] : key.ValueType is { } valueType ? [key.Type, valueType] : [key.Type];

    private static bool Accessible(ModuleDefinition definition)
        => definition.Id.Type.IsFullyAccessible
            && definition.Id.Parameters.All(static t => t.IsFullyAccessible)
            && definition.InstanceType is null or { IsFullyAccessible: true }
            && definition.ServiceTypes.All(static t => t.IsFullyAccessible)
            && (definition.Key is null || Accessible(definition.Key))
            && definition.Dependencies.All(static d => d.Type.IsFullyAccessible && (d.Key is null || Accessible(d.Key)));

    private static bool Accessible(ModuleKey key) => key.Type.IsFullyAccessible && key.ValueType is null or { IsFullyAccessible: true };

    private sealed class Builder(Compilation compilation, NamedTypeRef module)
    {
        public ClosedDefinition Definition(ModuleDefinition definition)
        {
            NamedTypeRef type = (NamedTypeRef)Type(definition.Id.Type);
            DefinitionSource source = definition.Kind switch
            {
                SourceKind.Implementation => DefinitionSource.Of(type),
                SourceKind.Factory => new DefinitionSource(
                    SourceKind.Factory,
                    type,
                    definition.Id.Member!,
                    definition.Id.Parameters.Select((p, i) => new SourceParameter(Type(p), Prefix(definition.Id.RefKinds[i]))).ToImmutableEquatableArray(),
                    definition.Id.Arity),
                _ => new DefinitionSource(SourceKind.Instance, type, definition.Id.Member!, []),
            };
            TypeRef instanceType = definition.InstanceType is { } instance ? Type(instance) : type;
            IEnumerable<TypeRef> others = definition.ServiceTypes
                .Select(Type)
                .Where(t => definition.Kind != SourceKind.Implementation || !t.Equals(type))
                .Distinct()
                .OrderBy(static t => t.SortName, StringComparer.Ordinal)
                .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal);
            ImmutableEquatableArray<TypeRef> serviceTypes = definition.Kind == SourceKind.Implementation ? [type, .. others] : [.. others];

            List<Dependency> dependencies = [];
            List<int> constructorSites = [];
            for(int i = 0; i < definition.Dependencies.Length; i++)
            {
                ModuleDependency dependency = definition.Dependencies[i];
                ITypeSymbol symbol = Symbol(dependency.Type);
                KeyRef? key = Key(dependency.Key);
                dependencies.Add(new Dependency(
                    Build(symbol),
                    dependency.Name,
                    ByReference: false,
                    dependency.Optional ? OptionalMode.Default : OptionalMode.Required,
                    IsValueType: symbol.IsValueType,
                    KeyMode: key is null ? SiteKeyMode.None : SiteKeyMode.Specified,
                    Key: key));
                if(dependency.Constructor)
                {
                    constructorSites.Add(i);
                }
            }

            Disposal disposal = (definition.Disposable == ModuleDisposal.Yes ? Disposal.Sync : Disposal.None)
                | (definition.AsyncDisposable == ModuleDisposal.Yes ? Disposal.Async : Disposal.None)
                | (definition.Disposable == ModuleDisposal.Runtime || definition.AsyncDisposable == ModuleDisposal.Runtime ? Disposal.Runtime : Disposal.None);
            return new ClosedDefinition(
                source,
                instanceType,
                Key(definition.Key),
                definition.Lifetime,
                serviceTypes,
                new EntryCreation(module, definition.Entry, dependencies.ToImmutableEquatableArray(), constructorSites.ToImmutableEquatableArray(), definition.Async),
                disposal,
                [],
                definition.Tags.Length == 0 ? null : definition.Tags,
                // The entry returns the task of the result of the factory: its service types are cast as for a factory of this assembly
                IsAsyncFactory: definition.Async && definition.Kind == SourceKind.Factory);
        }

        public Demand Demand(ModuleDemand demand) => new(Type(demand.Type), demand.Mode switch
        {
            DemandMode.AllKeyed => KeyReader.AnyKey(compilation),
            DemandMode.Key => Key(demand.Key),
            _ => null,
        });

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

        private TypeRef Type(TypeRef type) => Build(Symbol(type));

        // Add has checked that each type can be resolved
        private ITypeSymbol Symbol(TypeRef type) => TypeResolver.ResolveType(compilation, type, out _)!;

        private TypeRef Build(ITypeSymbol symbol) => TypeRefFactory.Create(symbol, compilation)!;
    }
}
