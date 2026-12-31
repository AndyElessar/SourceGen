using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Modules;

/// <summary>The result of a read of the module info (Module.Json.spec, "Read rules").</summary>
internal enum ModuleInfoReadStatus
{
    /// <summary>The reader read the module info.</summary>
    Success,

    /// <summary>The version is an integer that the reader does not know (<c>SGIOC202</c>).</summary>
    UnknownVersion,

    /// <summary>The module info is not valid (<c>SGIOC206</c>).</summary>
    FormatError,
}

/// <summary>The result of a read of the module info.</summary>
/// <param name="Status">The result.</param>
/// <param name="Info">The module info, only for <see cref="ModuleInfoReadStatus.Success"/>.</param>
/// <param name="Version">The version, for <see cref="ModuleInfoReadStatus.Success"/> and <see cref="ModuleInfoReadStatus.UnknownVersion"/>.</param>
/// <param name="Error">The reason of a format error.</param>
internal sealed record ModuleInfoReadResult(ModuleInfoReadStatus Status, ModuleInfo? Info, int Version, string? Error);

/// <summary>
/// Reads the module info from JSON (Module.Json.spec, "Read rules"). It checks the structure only: the importer checks
/// the rules that need an understanding of the types. It never throws.
/// </summary>
internal static class ModuleInfoReader
{
    /// <summary>Reads the module info.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The result.</returns>
    public static ModuleInfoReadResult Read(string json)
    {
        int version = 0;
        try
        {
            JsonObject? root = new JsonParser(json).ParseRoot(static v => v == ModuleInfo.CurrentVersion, out version);
            return root is null
                ? new ModuleInfoReadResult(ModuleInfoReadStatus.UnknownVersion, null, version, null)
                : new ModuleInfoReadResult(ModuleInfoReadStatus.Success, Root(new Properties(root, string.Empty), version), version, null);
        }
        catch(ModuleInfoFormatException e)
        {
            return new ModuleInfoReadResult(ModuleInfoReadStatus.FormatError, null, version, e.Message);
        }
    }

    private static ModuleInfo Root(Properties root, int version)
    {
        ImmutableEquatableArray<TypeRef> imports = root.Array("imports", static (n, p) => Type(n, p, 0));
        ImmutableEquatableArray<ModuleDemand> demands = root.Array("demands", static (n, p) => Demand(new Properties(n, p)));
        ImmutableEquatableArray<ModuleDefinition> definitions = root.Array("definitions", static (n, p) => Definition(new Properties(n, p)));
        ImmutableEquatableArray<ModuleTypeEntry> types = root.Array("types", (n, p) => TypeEntry(new Properties(n, p), definitions));
        return new ModuleInfo(version, imports, demands, definitions, types)
        {
            Visitors = root.Array("visitors", static (n, p) => Visitor(new Properties(n, p))),
        };
    }

    // The hidden types of an accept entry cannot contain a type parameter. The constraints point to its own type parameters
    private static ModuleVisitor Visitor(Properties visitor)
    {
        ImmutableEquatableArray<TypeRef> types = visitor.RequiredArray("types", static (n, p) => Type(n, p, 0));
        ImmutableEquatableArray<ModuleTypeParameter> typeParameters = TypeParameters(visitor) ?? (visitor.Optional("typeParameters") is null ? throw visitor.Missing("typeParameters") : []);
        if(types.Length == 0)
        {
            throw visitor.Error("types", "is an empty array");
        }

        if(types.Length != typeParameters.Length)
        {
            throw visitor.Error("typeParameters", "does not have one item for each item of 'types'");
        }

        return new ModuleVisitor(types, visitor.String("interface"), visitor.String("entry"), typeParameters);
    }

    private static ModuleDemand Demand(Properties demand)
    {
        TypeRef type = Type(demand.Required("type"), demand.Path("type"), 0);
        DemandMode mode = demand.Enum("mode", DemandMode.None, ("none", DemandMode.None), ("key", DemandMode.Key), ("allKeyed", DemandMode.AllKeyed));
        ModuleKey? key = Key(demand);
        return (mode == DemandMode.Key, key is null) switch
        {
            (true, true) => throw demand.Missing("key"),
            (false, false) => throw demand.Error("key", "cannot appear when 'mode' is not \"key\""),
            _ => new ModuleDemand(type, mode, key),
        };
    }

    private static ModuleDefinition Definition(Properties definition)
    {
        SourceKind kind = definition.Enum<SourceKind>("kind", null, ("implementation", SourceKind.Implementation), ("factory", SourceKind.Factory), ("instance", SourceKind.Instance));

        // The type parameters first: the other types of the definition can point to them
        ImmutableEquatableArray<ModuleTypeParameter>? typeParameters = TypeParameters(definition);
        int count = typeParameters?.Length ?? 0;
        ModuleId id = Id(definition, kind, count);
        TypeRef? instanceType = definition.Optional("instanceType") is { } node ? Type(node, definition.Path("instanceType"), count) : null;
        if(kind == SourceKind.Implementation && instanceType is not null)
        {
            throw definition.Error("instanceType", "cannot appear for an implementation");
        }

        if(kind != SourceKind.Implementation && instanceType is null)
        {
            throw definition.Missing("instanceType");
        }

        ImmutableEquatableArray<TypeRef> serviceTypes = definition.Array("serviceTypes", (n, p) => Type(n, p, count));
        return new ModuleDefinition(
            kind,
            id,
            definition.Enum<Lifetime>("lifetime", null, ("Singleton", Lifetime.Singleton), ("Scoped", Lifetime.Scoped), ("Transient", Lifetime.Transient)),
            definition.String("entry"))
        {
            Derived = definition.Boolean("derived"),
            Key = Key(definition),
            InstanceType = instanceType,
            ServiceTypes = serviceTypes,
            Tags = definition.Array("tags", static (n, p) => String(n, p)),
            Async = definition.Boolean("async"),
            Disposable = Disposal(definition, "disposable"),
            AsyncDisposable = Disposal(definition, "asyncDisposable"),
            TypeParameters = typeParameters,
            Dependencies = definition.Array("dependencies", (n, p) => Dependency(new Properties(n, p), count)),
            Decorators = definition.Array("decorators", (n, p) => Decorator(new Properties(n, p), serviceTypes.Length)),
        };
    }

    private static ModuleId Id(Properties definition, SourceKind kind, int count)
    {
        JsonNode node = definition.Required("id");
        string path = definition.Path("id");
        if(kind == SourceKind.Implementation)
        {
            TypeRef type = Type(node, path, count);
            return type is NamedTypeRef ? new ModuleId(type) : throw new ModuleInfoFormatException($"'{path}' is not a named type");
        }

        Properties id = new(node, path);
        TypeRef containing = Type(id.Required("type"), id.Path("type"), count);
        string member = id.String("member");
        if(kind == SourceKind.Instance)
        {
            foreach(string name in (string[])["parameters", "arguments"])
            {
                if(id.Optional(name) is not null)
                {
                    throw id.Error(name, "cannot appear for an instance");
                }
            }

            return new ModuleId(containing, member);
        }

        int arity = id.Integer("arity") ?? 0;
        if(arity < 0)
        {
            throw id.OutOfRange("arity");
        }

        // A parameter type points to the type parameters of the method, also in a derived registration, which has no
        // 'typeParameters' (Module.Json.spec, "Read rules")
        ImmutableEquatableArray<TypeRef> parameters = id.Array("parameters", (n, p) => Type(n, p, arity));
        ImmutableEquatableArray<ModuleRefKind> refKinds = id.Optional("refKinds") is null
            ? [.. parameters.Select(static _ => ModuleRefKind.None)]
            : id.Array("refKinds", static (n, p) => EnumValue(n, p, ("none", ModuleRefKind.None), ("in", ModuleRefKind.In), ("refReadonly", ModuleRefKind.RefReadonly), ("ref", ModuleRefKind.Ref), ("out", ModuleRefKind.Out)));
        if(refKinds.Length != parameters.Length)
        {
            throw id.Error("refKinds", "does not have one value for each parameter");
        }

        ImmutableEquatableArray<TypeRef> arguments = id.Array("arguments", (n, p) => Type(n, p, count));
        return new ModuleId(containing, member) { Arity = arity, Parameters = parameters, RefKinds = refKinds, Arguments = arguments.Length == 0 ? null : arguments };
    }

    private static ImmutableEquatableArray<ModuleTypeParameter>? TypeParameters(Properties owner)
    {
        if(owner.Optional("typeParameters") is not { } node)
        {
            return null;
        }

        // A constraint can point to a type parameter of the same list
        int count = owner.Array("typeParameters", static (n, _) => n).Length;
        ImmutableEquatableArray<ModuleTypeParameter> parameters = owner.Array("typeParameters", (n, p) =>
        {
            Properties parameter = new(n, p);
            return new ModuleTypeParameter(parameter.String("name"), parameter.RequiredArray("constraints", (c, q) => Constraint(c, q, count)), parameter.Integer("dynamicallyAccessedMembers") ?? 0);
        });
        return parameters.Length == 0 ? null : parameters;
    }

    private static ModuleConstraint Constraint(JsonNode node, string path, int count) => node is JsonString
        ? new ModuleConstraint(EnumValue(node, path, ("class", ConstraintKind.Class), ("struct", ConstraintKind.Struct), ("unmanaged", ConstraintKind.Unmanaged), ("notnull", ConstraintKind.NotNull), ("new", ConstraintKind.New), ("allowsRefStruct", ConstraintKind.AllowsRefStruct)))
        : new ModuleConstraint(ConstraintKind.Type, Type(node, path, count));

    private static ModuleDependency Dependency(Properties dependency, int count) => new(Type(dependency.Required("type"), dependency.Path("type"), count), dependency.String("name"))
    {
        Key = Key(dependency),
        Optional = dependency.Boolean("optional"),
        Constructor = dependency.Boolean("constructor"),
        ServiceKey = dependency.Boolean("serviceKey"),
    };

    private static ModuleDecorator Decorator(Properties decorator, int serviceTypes)
    {
        ImmutableEquatableArray<ModuleTypeParameter>? typeParameters = TypeParameters(decorator);
        int count = typeParameters?.Length ?? 0;
        TypeRef type = Type(decorator.Required("type"), decorator.Path("type"), count);
        string entry = decorator.String("entry");
        ImmutableEquatableArray<ModuleDependency> dependencies = decorator.RequiredArray("dependencies", (n, p) => Dependency(new Properties(n, p), count));
        ImmutableEquatableArray<ModuleChain> chains = decorator.RequiredArray("chains", (n, p) =>
        {
            Properties chain = new(n, p);
            return new ModuleChain(chain.Index("service", serviceTypes), chain.Index("inner", dependencies.Length));
        });
        return new ModuleDecorator(type, entry, dependencies, chains)
        {
            TypeParameters = typeParameters,
            Async = decorator.Boolean("async"),
            Disposable = Disposal(decorator, "disposable"),
            AsyncDisposable = Disposal(decorator, "asyncDisposable"),
        };
    }

    private static ModuleTypeEntry TypeEntry(Properties entry, ImmutableEquatableArray<ModuleDefinition> definitions)
    {
        int? definition = entry.Optional("definition") is null ? null : entry.Index("definition", definitions.Length);
        int? decorator = null;
        if(entry.Optional("decorator") is not null)
        {
            decorator = definition is { } owner
                ? entry.Index("decorator", definitions[owner].Decorators.Length)
                : throw entry.Error("decorator", "cannot appear without 'definition'");
        }

        // The type parameters of the entry come from its owner
        int count = (definition, decorator) switch
        {
            ({ } d, { } x) => definitions[d].Decorators[x].TypeParameters?.Length ?? 0,
            ({ } d, null) => definitions[d].TypeParameters?.Length ?? 0,
            _ => 0,
        };
        return new ModuleTypeEntry(Type(entry.Required("type"), entry.Path("type"), count), entry.String("entry"))
        {
            Wrap = entry.Optional("wrap") is { } wrap ? String(wrap, entry.Path("wrap")) : null,
            Definition = definition,
            Decorator = decorator,
        };
    }

    // The types in a key cannot contain a type parameter
    private static ModuleKey? Key(Properties owner)
    {
        if(owner.Optional("key", nullable: true) is not { } node)
        {
            return null;
        }

        Properties key = new(node, owner.Path("key"));
        KeyKind kind = key.Enum<KeyKind>("kind", null, ("value", KeyKind.Value), ("symbol", KeyKind.Symbol));
        TypeRef type = Type(key.Required("type"), key.Path("type"), 0);
        (string own, string[] others, string name) = kind == KeyKind.Value ? ("value", (string[])["member", "valueType"], "a value key") : ("member", ["value"], "a symbol key");
        foreach(string other in others)
        {
            if(key.Optional(other) is not null)
            {
                throw key.Error(other, $"cannot appear in {name}");
            }
        }

        string text = key.String(own);
        return kind == KeyKind.Value
            ? new ModuleKey(kind, type, text, null)
            : new ModuleKey(kind, type, text, Type(key.Required("valueType"), key.Path("valueType"), 0));
    }

    private static TypeRef Type(JsonNode node, string path, int count)
    {
        Properties type = new(node, path);
        JsonNode? definition = type.Optional("definition");
        JsonNode? array = type.Optional("array");
        JsonNode? parameter = type.Optional("parameter");
        if((definition is null ? 0 : 1) + (array is null ? 0 : 1) + (parameter is null ? 0 : 1) != 1)
        {
            throw new ModuleInfoFormatException($"'{path}' is not exactly one form of a type reference");
        }

        if(definition is not null)
        {
            ImmutableEquatableArray<TypeRef>? arguments = null;
            if(type.Optional("arguments") is not null)
            {
                arguments = type.Array("arguments", (n, p) => Type(n, p, count));
                if(arguments.Length == 0)
                {
                    throw type.Error("arguments", "is an empty array");
                }
            }

            return new NamedTypeRef(type.String("assembly"), String(definition, type.Path("definition")), arguments, type.Optional("accessible") is null || type.Boolean("accessible"));
        }

        if(array is not null)
        {
            TypeRef element = Type(array, type.Path("array"), count);
            int rank = type.Integer("rank") ?? 1;
            return rank >= 1 ? new ArrayTypeRef(element, rank) : throw type.OutOfRange("rank");
        }

        int ordinal = Integer(parameter!, type.Path("parameter"));
        return ordinal >= 0 && ordinal < count ? new TypeParameterRef(ordinal) : throw type.OutOfRange("parameter");
    }

    private static ModuleDisposal Disposal(Properties owner, string name)
        => owner.Enum(name, ModuleDisposal.No, ("yes", ModuleDisposal.Yes), ("no", ModuleDisposal.No), ("runtime", ModuleDisposal.Runtime));

    private static string String(JsonNode node, string path)
        => node is JsonString s ? s.Value : throw new ModuleInfoFormatException($"'{path}' is not a string");

    private static int Integer(JsonNode node, string path)
        => node is JsonNumber { Integer: { } value } ? value : throw new ModuleInfoFormatException($"'{path}' is not an integer");

    private static T EnumValue<T>(JsonNode node, string path, params (string Name, T Value)[] values)
    {
        string text = String(node, path);
        foreach((string name, T value) in values)
        {
            if(name == text)
            {
                return value;
            }
        }

        throw new ModuleInfoFormatException($"'{path}' has the unknown value '{text}'");
    }

    /// <summary>The properties of one object, with the path for the messages.</summary>
    private sealed class Properties
    {
        private readonly Dictionary<string, JsonNode> values;

        private readonly string path;

        public Properties(JsonNode node, string path)
        {
            values = node is JsonObject o ? o.Properties : throw new ModuleInfoFormatException($"'{path}' is not an object");
            this.path = path;
        }

        public string Path(string name) => path.Length == 0 ? name : $"{path}.{name}";

        // An explicit null is a format error. Only a key accepts it, as no key
        public JsonNode? Optional(string name, bool nullable = false)
        {
            if(!values.TryGetValue(name, out JsonNode? node))
            {
                return null;
            }

            return node is not JsonNull ? node : nullable ? null : throw Error(name, "is null");
        }

        public JsonNode Required(string name) => Optional(name) ?? throw Missing(name);

        public string String(string name) => ModuleInfoReader.String(Required(name), Path(name));

        public bool Boolean(string name) => Optional(name) switch
        {
            null => false,
            JsonBoolean b => b.Value,
            _ => throw Error(name, "is not a boolean"),
        };

        public int? Integer(string name) => Optional(name) is { } node ? ModuleInfoReader.Integer(node, Path(name)) : null;

        public int Index(string name, int count)
        {
            int value = ModuleInfoReader.Integer(Required(name), Path(name));
            return value >= 0 && value < count ? value : throw OutOfRange(name);
        }

        public T Enum<T>(string name, T? fallback, params (string Name, T Value)[] names)
            where T : struct
            => Optional(name) is { } node ? EnumValue(node, Path(name), names) : fallback ?? throw Missing(name);

        public ImmutableEquatableArray<T> Array<T>(string name, Func<JsonNode, string, T> item)
            => Optional(name) is { } node ? Items(node, name, item) : [];

        public ImmutableEquatableArray<T> RequiredArray<T>(string name, Func<JsonNode, string, T> item) => Items(Required(name), name, item);

        public ModuleInfoFormatException Missing(string name) => Error(name, "is missing");

        public ModuleInfoFormatException OutOfRange(string name) => Error(name, "is out of range");

        public ModuleInfoFormatException Error(string name, string problem) => new($"'{Path(name)}' {problem}");

        private ImmutableEquatableArray<T> Items<T>(JsonNode node, string name, Func<JsonNode, string, T> item)
        {
            if(node is not JsonArray array)
            {
                throw Error(name, "is not an array");
            }

            List<T> items = new(array.Items.Count);
            for(int i = 0; i < array.Items.Count; i++)
            {
                string at = $"{Path(name)}[{i}]";
                items.Add(array.Items[i] is JsonNull ? throw new ModuleInfoFormatException($"'{at}' is null") : item(array.Items[i], at));
            }

            return items.ToImmutableEquatableArray();
        }
    }
}
