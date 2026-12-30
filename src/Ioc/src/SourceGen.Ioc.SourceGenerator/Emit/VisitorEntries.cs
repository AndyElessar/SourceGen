using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// The closing entries that a composition root generates for the derived registrations that it closes through an accept
/// entry of a module (Module.Output.spec, "Closing by the composition root"). Each entry has the signature of the same
/// entry of a module, so the other generated code handles these derived registrations as imported instance definitions.
/// An entry has three parts: a generic method that does the work with a type parameter in the place of the hidden type,
/// a struct that implements the visitor interface, and the entry itself, which calls the accept entry.
/// </summary>
internal sealed class VisitorEntries
{
    /// <summary>The name of the private nested class that contains the entry class.</summary>
    public const string ClassName = "__IocVisitors";

    private const string Suffix = "__Visit";

    private const string Span = "global::System.ReadOnlySpan<";

    // The writer of the generic methods of each accept entry: only its hidden types are written as type parameters
    private readonly Dictionary<ImportedVisitor, TypeWriter> writers;
    private readonly List<(ModuleEntry Entry, ImportedVisitor Visitor)> entries = [];
    private readonly Dictionary<(NamedTypeRef Type, NamedTypeRef? Module), (ModuleDecoratorEntry Entry, ImportedVisitor Visitor)> decorators = [];
    private readonly Dictionary<TypeRef, (ModuleTypeEntry Entry, ImportedVisitor Visitor)> typeEntries = [];

    private VisitorEntries(Dictionary<ImportedVisitor, TypeWriter> writers) => this.writers = writers;

    // The type parameters of each generic method: one stands for each hidden type of the accept entry
    private static ImmutableEquatableArray<string> Names(ImportedVisitor visitor)
        => Enumerable.Range(0, visitor.Types.Length).Select(static i => $"__T{i}").ToImmutableEquatableArray();

    /// <summary>
    /// Gets the closed definitions of the composition root, in their order. Each derived registration that the
    /// composition root closes through an accept entry creates its object and its decorators with the entries of this
    /// class, and has their type entries.
    /// </summary>
    public ImmutableEquatableArray<ClosedDefinition> Definitions { get; private set; } = [];

    /// <summary>Builds the closing entries of a composition root.</summary>
    /// <param name="host">The class that gets the nested class: the container class, or the class of the service collection extension.</param>
    /// <param name="definitions">The closed definitions of the composition root, in their order.</param>
    /// <param name="wellKnown">The definitions of <c>IEnumerable&lt;T&gt;</c> and <c>Task&lt;T&gt;</c> of the compilation, or <see langword="null"/>.</param>
    /// <returns>The entries, or <see langword="null"/> when the composition root closes nothing through an accept entry.</returns>
    public static VisitorEntries? Create(NamedTypeRef host, IEnumerable<ClosedDefinition> definitions, TaskCollectionTypes? wellKnown)
    {
        ClosedDefinition[] closed = [.. definitions.Where(static d => d.Visitor is not null)];
        if(closed.Length == 0)
        {
            return null;
        }

        // The entry class is "{host}.__IocVisitors.__IocModule": the code that calls an entry of a module needs no other form
        NamedTypeRef module = host with { MetadataName = $"{host.MetadataName}+{ClassName}" };
        VisitorEntries result = new(closed
            .GroupBy(static d => d.Visitor!)
            .ToDictionary(static g => g.Key, g => TypeWriter.ForVisitor(host.Assembly, [.. g], g.Key.Types, Names(g.Key))));
        result.Definitions = definitions.Select(d => d.Visitor is null ? d : result.Add(d, module, wellKnown)).ToImmutableEquatableArray();
        return result;
    }

    /// <summary>Writes the nested class with the entries.</summary>
    /// <param name="writer">The writer.</param>
    public void Write(SourceWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static class {ClassName}");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        writer.WriteLine("internal static class __IocModule");
        writer.WriteLine('{');
        writer.Indentation++;
        bool first = true;
        foreach((ModuleEntry entry, ImportedVisitor visitor) in entries.OrderBy(static e => e.Entry.Name, StringComparer.Ordinal))
        {
            Separate(writer, ref first);
            WriteClosing(writer, entry.Name, ModuleEmitter.WriteEntry(writer, entry, Form(visitor, allParameters: true)), visitor);
        }

        foreach((ModuleDecoratorEntry entry, ImportedVisitor visitor) in decorators.Values.OrderBy(static d => d.Entry.Name, StringComparer.Ordinal))
        {
            Separate(writer, ref first);
            WriteClosing(writer, entry.Name, ModuleEmitter.WriteDecoratorEntry(writer, entry, Form(visitor)), visitor);
        }

        foreach((ModuleTypeEntry entry, ImportedVisitor visitor) in typeEntries.Values.OrderBy(static t => t.Entry.Entry, StringComparer.Ordinal))
        {
            Separate(writer, ref first);

            // A type with an inaccessible node of another module comes from the generic entry of that module
            TypeWriter types = writers[visitor];
            (EntrySignature type, EntrySignature? wrap) = types.IsErased(entry.Type) && types.HasEntry(entry.Type)
                ? ModuleEmitter.WriteForwardedTypeEntry(writer, entry, Form(visitor))
                : ModuleEmitter.WriteTypeEntry(writer, entry, Form(visitor));
            WriteClosing(writer, entry.Entry, type, visitor);
            if(wrap is not null)
            {
                WriteClosing(writer, entry.Wrap!, wrap, visitor);
            }
        }

        ModuleEmitter.WriteDisposeLost(writer, entries.Select(static e => (e.Entry.Definition.Disposal, e.Entry.Definition.Creation))
            .Concat(decorators.Values.Select(static d => (d.Entry.Decorator.Disposal, d.Entry.Decorator.Creation))));
        writer.Indentation--;
        writer.WriteLine('}');
        writer.Indentation--;
        writer.WriteLine('}');
    }

    private static void Separate(SourceWriter writer, ref bool first)
    {
        if(!first)
        {
            writer.WriteLine();
        }

        first = false;
    }

    /// <summary>
    /// Adds the entries of one derived registration, and gives the derived registration as the other generated code
    /// uses it: its creation and the creation of its decorators call the entries, and its type entries are the ones of
    /// this class for each type that needs the hidden type.
    /// </summary>
    private ClosedDefinition Add(ClosedDefinition definition, NamedTypeRef module, TaskCollectionTypes? wellKnown)
    {
        ImportedVisitor visitor = definition.Visitor!;
        string name = GeneratedNames.For(ModuleBuilder.CreatePrefix, definition);
        entries.Add((new ModuleEntry(definition, name, []), visitor));

        // A decorator of this assembly gets an entry too: the derived registration then has only entries, as an imported one has
        Decorator[] mapped = [.. definition.Decorators.Select(decorator =>
        {
            NamedTypeRef? owner = (decorator.Creation as EntryCreation)?.Module;
            if(owner is not null && !Needs(decorator, visitor))
            {
                return decorator;
            }

            if(!decorators.TryGetValue((decorator.Type, owner), out (ModuleDecoratorEntry Entry, ImportedVisitor Visitor) entry))
            {
                decorators[(decorator.Type, owner)] = entry = (new ModuleDecoratorEntry(decorator, GeneratedNames.For(ModuleBuilder.DecoratePrefix, decorator.Type, owner)), visitor);
            }

            return decorator with
            {
                Creation = new EntryCreation(module, entry.Entry.Name, decorator.Dependencies, decorator.Creation.ConstructorSites, decorator.IsAsync)
                {
                    ReturnsObject = !decorator.Type.IsFullyAccessible,
                    IsOwnEntry = true,
                    Owner = owner,
                },
            };
        })];

        // The types that the composition root uses by Type or creates with a wrapper entry (Module.Output.spec, "Which
        // types have a type entry"). A type that has the hidden type needs an entry of this class. So does a type whose
        // entry is a generic entry of a module that takes the hidden type as a type argument
        HashSet<TypeRef> needed = ImportedDefinitions.NeededTypes(definition, wellKnown);
        foreach(Dependency dependency in definition.Decorators.SelectMany(static d => d.Dependencies).Where(static d => d.KeyMode != SiteKeyMode.ServiceKey))
        {
            ModuleBuilder.AddLayers(needed, dependency.Type, wellKnown);
        }

        HashSet<TypeRef> own = [.. needed.Where(visitor.IsIn)];
        own.UnionWith(definition.TypeEntries.Where(e => e.Arguments?.Any(visitor.IsIn) == true).Select(static e => e.Type));
        List<ImportedTypeEntry> imported = [.. definition.TypeEntries.Where(e => !own.Contains(e.Type))];
        foreach(TypeRef type in own.OrderBy(static t => t.SortName, StringComparer.Ordinal).ThenBy(static t => t.CanonicalString, StringComparer.Ordinal))
        {
            if(!typeEntries.TryGetValue(type, out (ModuleTypeEntry Entry, ImportedVisitor Visitor) entry))
            {
                typeEntries[type] = entry = (new ModuleTypeEntry(type, GeneratedNames.ForType(ModuleBuilder.TypePrefix, type))
                {
                    Wrap = ModuleBuilder.HasWrapperEntry(type) ? GeneratedNames.ForType(ModuleBuilder.WrapPrefix, type) : null,
                }, visitor);
            }

            imported.Add(new ImportedTypeEntry(type, module, entry.Entry.Entry, entry.Entry.Wrap));
        }

        return definition with
        {
            // Each dependency site is a parameter of the entry, in the same order: the arguments of the construction plan stay valid
            Creation = new EntryCreation(module, name, definition.Creation.Dependencies, definition.Creation.ConstructorSites, definition.HasAsyncCreation)
            {
                ReturnsObject = true,
                IsOwnEntry = true,
                Owner = definition.Module,
            },
            Decorators = mapped.ToImmutableEquatableArray(),
            TypeEntries = imported.ToImmutableEquatableArray(),
        };
    }

    // Whether the entry of a decorator of a module cannot be called outside a visitor: a type or a type argument has the hidden type
    private static bool Needs(Decorator decorator, ImportedVisitor visitor)
        => visitor.IsIn(decorator.Type)
            || decorator.Dependencies.Any(d => visitor.IsIn(d.Type))
            || (decorator.Creation as EntryCreation)?.TypeArguments?.Any(visitor.IsIn) == true;

    private EntryForm Form(ImportedVisitor visitor, bool allParameters = false)
    {
        ImmutableEquatableArray<string> names = Names(visitor);
        return new(writers[visitor], $"<{string.Join(", ", names)}>", ModuleEmitter.WhereClauses(visitor.TypeParameters, names), "private static", Suffix, allParameters);
    }

    /// <summary>
    /// Writes the struct that implements the visitor interface, and the entry. The struct keeps the arguments of the
    /// entry, and its method calls the generic method. A struct cannot keep a span, so it keeps an array.
    /// </summary>
    private static void WriteClosing(SourceWriter writer, string name, EntrySignature signature, ImportedVisitor visitor)
    {
        string module = $"{TypeNames.CSharp(visitor.Module)}.__IocModule";
        ImmutableEquatableArray<string> typeParameters = Names(visitor);
        string generic = string.Join(", ", typeParameters);
        string where = ModuleEmitter.WhereClauses(visitor.TypeParameters, typeParameters);
        string fields = string.Join(", ", signature.Parameters.Select(static p => p.Type.StartsWith(Span, StringComparison.Ordinal) ? $"{p.Type[Span.Length..^1]}[] {p.Name}" : $"{p.Type} {p.Name}"));
        string names = string.Join(", ", signature.Parameters.Select(static p => p.Name));
        writer.WriteLine();
        if(signature.Parameters.Count == 0)
        {
            writer.WriteLine($"private readonly struct {name}__Visitor : {module}.{visitor.Interface}");
        }
        else
        {
            writer.WriteLine($"private readonly struct {name}__Visitor({fields}) : {module}.{visitor.Interface}");
        }

        writer.WriteLine('{');
        writer.WriteLine($"    public object Visit<{generic}>(){where} => {name}{Suffix}<{generic}>({names});");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine($"public static {signature.ReturnType} {name}({string.Join(", ", signature.Parameters.Select(static p => $"{p.Type} {p.Name}"))})");
        writer.WriteLine('{');
        if(signature.Parameters.Count == 0)
        {
            writer.WriteLine($"    {name}__Visitor visitor = default;");
        }
        else
        {
            writer.WriteLine($"    {name}__Visitor visitor = new({string.Join(", ", signature.Parameters.Select(static p => p.Type.StartsWith(Span, StringComparison.Ordinal) ? $"{p.Name}.ToArray()" : p.Name))});");
        }

        if(signature.ReturnType == "object")
        {
            writer.WriteLine($"    return {module}.{visitor.Entry}(ref visitor);");
        }
        else
        {
            writer.WriteLine($"    return ({signature.ReturnType}){module}.{visitor.Entry}(ref visitor);");
        }

        writer.WriteLine('}');
    }
}
