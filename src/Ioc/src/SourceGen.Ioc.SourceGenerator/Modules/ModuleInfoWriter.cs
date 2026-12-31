using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Modules;

/// <summary>
/// Writes the module info as JSON (Module.Json.spec, "Write rules"). It writes the properties in the order of the
/// tables of the specification and omits a property that has its default value, except a required property. It does
/// not sort: the model already has the order of the module info.
/// </summary>
internal static class ModuleInfoWriter
{
    /// <summary>Writes the module info.</summary>
    /// <param name="info">The module info.</param>
    /// <returns>The JSON, without whitespace.</returns>
    public static string Write(ModuleInfo info)
    {
        JsonWriter writer = new();
        writer.StartObject();
        writer.Name("version");
        writer.Number(info.Version);
        Array(writer, "imports", info.Imports, Type);
        Array(writer, "demands", info.Demands, Demand);
        Array(writer, "definitions", info.Definitions, Definition);
        Array(writer, "types", info.Types, TypeEntry);
        Array(writer, "visitors", info.Visitors, Visitor);
        writer.EndObject();
        return writer.ToString();
    }

    private static void Visitor(JsonWriter writer, ModuleVisitor visitor)
    {
        writer.StartObject();
        Array(writer, "types", visitor.Types, Type, required: true);
        writer.Name("interface");
        writer.String(visitor.Interface);
        writer.Name("entry");
        writer.String(visitor.Entry);
        TypeParameters(writer, visitor.TypeParameters);
        writer.EndObject();
    }

    private static void Demand(JsonWriter writer, ModuleDemand demand)
    {
        writer.StartObject();
        Type(writer, "type", demand.Type);
        if(demand.Mode != DemandMode.None)
        {
            writer.Name("mode");
            writer.String(demand.Mode == DemandMode.Key ? "key" : "allKeyed");
        }

        Key(writer, demand.Key);
        writer.EndObject();
    }

    private static void Definition(JsonWriter writer, ModuleDefinition definition)
    {
        writer.StartObject();
        writer.Name("kind");
        writer.String(definition.Kind switch
        {
            SourceKind.Factory => "factory",
            SourceKind.Instance => "instance",
            _ => "implementation",
        });
        writer.Name("id");
        Id(writer, definition.Kind, definition.Id);
        Flag(writer, "derived", definition.Derived);
        Key(writer, definition.Key);
        writer.Name("lifetime");
        writer.String(definition.Lifetime.ToString());
        if(definition.InstanceType is { } instanceType)
        {
            Type(writer, "instanceType", instanceType);
        }

        Array(writer, "serviceTypes", definition.ServiceTypes, Type);
        Array(writer, "tags", definition.Tags, static (w, t) => w.String(t));
        Flag(writer, "async", definition.Async);
        Disposal(writer, "disposable", definition.Disposable);
        Disposal(writer, "asyncDisposable", definition.AsyncDisposable);
        TypeParameters(writer, definition.TypeParameters);
        writer.Name("entry");
        writer.String(definition.Entry);
        Array(writer, "dependencies", definition.Dependencies, Dependency);
        Array(writer, "decorators", definition.Decorators, Decorator);
        writer.EndObject();
    }

    private static void Id(JsonWriter writer, SourceKind kind, ModuleId id)
    {
        if(kind == SourceKind.Implementation)
        {
            Type(writer, id.Type);
            return;
        }

        writer.StartObject();
        Type(writer, "type", id.Type);
        writer.Name("member");
        writer.String(id.Member ?? string.Empty);
        if(kind == SourceKind.Factory)
        {
            if(id.Arity != 0)
            {
                writer.Name("arity");
                writer.Number(id.Arity);
            }

            Array(writer, "parameters", id.Parameters, Type);
            if(id.RefKinds.Any(static r => r != ModuleRefKind.None))
            {
                Array(writer, "refKinds", id.RefKinds, static (w, r) => w.String(r switch
                {
                    ModuleRefKind.In => "in",
                    ModuleRefKind.RefReadonly => "refReadonly",
                    ModuleRefKind.Ref => "ref",
                    ModuleRefKind.Out => "out",
                    _ => "none",
                }));
            }

            if(id.Arguments is { } arguments)
            {
                Array(writer, "arguments", arguments, Type);
            }
        }

        writer.EndObject();
    }

    private static void TypeParameters(JsonWriter writer, ImmutableEquatableArray<ModuleTypeParameter>? parameters)
    {
        if(parameters is not { Length: > 0 })
        {
            return;
        }

        writer.Name("typeParameters");
        writer.StartArray();
        foreach(ModuleTypeParameter parameter in parameters)
        {
            writer.StartObject();
            writer.Name("name");
            writer.String(parameter.Name);
            writer.Name("constraints");
            writer.StartArray();
            foreach(ModuleConstraint constraint in parameter.Constraints)
            {
                if(constraint.Type is { } type)
                {
                    Type(writer, type);
                    continue;
                }

                writer.String(constraint.Kind switch
                {
                    ConstraintKind.Class => "class",
                    ConstraintKind.Struct => "struct",
                    ConstraintKind.Unmanaged => "unmanaged",
                    ConstraintKind.NotNull => "notnull",
                    ConstraintKind.New => "new",
                    _ => "allowsRefStruct",
                });
            }

            writer.EndArray();
            if(parameter.DynamicallyAccessedMembers != 0)
            {
                writer.Name("dynamicallyAccessedMembers");
                writer.Number(parameter.DynamicallyAccessedMembers);
            }

            writer.EndObject();
        }

        writer.EndArray();
    }

    private static void Dependency(JsonWriter writer, ModuleDependency dependency)
    {
        writer.StartObject();
        Type(writer, "type", dependency.Type);
        writer.Name("name");
        writer.String(dependency.Name);
        Key(writer, dependency.Key);
        Flag(writer, "optional", dependency.Optional);
        Flag(writer, "constructor", dependency.Constructor);
        Flag(writer, "serviceKey", dependency.ServiceKey);
        writer.EndObject();
    }

    private static void Decorator(JsonWriter writer, ModuleDecorator decorator)
    {
        writer.StartObject();
        Type(writer, "type", decorator.Type);
        TypeParameters(writer, decorator.TypeParameters);
        writer.Name("entry");
        writer.String(decorator.Entry);
        Flag(writer, "async", decorator.Async);
        Disposal(writer, "disposable", decorator.Disposable);
        Disposal(writer, "asyncDisposable", decorator.AsyncDisposable);
        Array(writer, "dependencies", decorator.Dependencies, Dependency, required: true);
        Array(writer, "chains", decorator.Chains, static (w, c) =>
        {
            w.StartObject();
            w.Name("service");
            w.Number(c.Service);
            w.Name("inner");
            w.Number(c.Inner);
            w.EndObject();
        }, required: true);
        writer.EndObject();
    }

    private static void TypeEntry(JsonWriter writer, ModuleTypeEntry entry)
    {
        writer.StartObject();
        Type(writer, "type", entry.Type);
        writer.Name("entry");
        writer.String(entry.Entry);
        if(entry.Wrap is { } wrap)
        {
            writer.Name("wrap");
            writer.String(wrap);
        }

        if(entry.Definition is { } definition)
        {
            writer.Name("definition");
            writer.Number(definition);
        }

        if(entry.Decorator is { } decorator)
        {
            writer.Name("decorator");
            writer.Number(decorator);
        }

        writer.EndObject();
    }

    private static void Key(JsonWriter writer, ModuleKey? key)
    {
        if(key is null)
        {
            return;
        }

        writer.Name("key");
        writer.StartObject();
        writer.Name("kind");
        writer.String(key.Kind == KeyKind.Value ? "value" : "symbol");
        Type(writer, "type", key.Type);
        if(key.Kind == KeyKind.Value)
        {
            writer.Name("value");
            writer.String(key.Text);
        }
        else
        {
            writer.Name("member");
            writer.String(key.Text);
            Type(writer, "valueType", key.ValueType!);
        }

        writer.EndObject();
    }

    private static void Type(JsonWriter writer, string name, TypeRef type)
    {
        writer.Name(name);
        Type(writer, type);
    }

    private static void Type(JsonWriter writer, TypeRef type)
    {
        writer.StartObject();
        switch(type)
        {
            case NamedTypeRef named:
                writer.Name("definition");
                writer.String(named.MetadataName);
                writer.Name("assembly");
                writer.String(named.Assembly);
                if(!named.IsAccessible)
                {
                    writer.Name("accessible");
                    writer.Boolean(false);
                }

                if(named.Arguments is { } arguments)
                {
                    Array(writer, "arguments", arguments, Type);
                }

                break;
            case ArrayTypeRef array:
                Type(writer, "array", array.Element);
                if(array.Rank != 1)
                {
                    writer.Name("rank");
                    writer.Number(array.Rank);
                }

                break;
            case TypeParameterRef parameter:
                writer.Name("parameter");
                writer.Number(parameter.Index);
                break;
        }

        writer.EndObject();
    }

    private static void Disposal(JsonWriter writer, string name, ModuleDisposal disposal)
    {
        if(disposal != ModuleDisposal.No)
        {
            writer.Name(name);
            writer.String(disposal == ModuleDisposal.Yes ? "yes" : "runtime");
        }
    }

    private static void Flag(JsonWriter writer, string name, bool value)
    {
        if(value)
        {
            writer.Name(name);
            writer.Boolean(true);
        }
    }

    // An empty array is omitted, unless the property is required
    private static void Array<T>(JsonWriter writer, string name, ImmutableEquatableArray<T> items, Action<JsonWriter, T> item, bool required = false)
    {
        if(items.Length == 0 && !required)
        {
            return;
        }

        writer.Name(name);
        writer.StartArray();
        foreach(T value in items)
        {
            item(writer, value);
        }

        writer.EndArray();
    }
}
