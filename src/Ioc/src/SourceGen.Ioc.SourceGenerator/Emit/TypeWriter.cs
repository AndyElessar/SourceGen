using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// Writes the types of one output as C# source. In a composition root (a container or a service collection extension), a
/// type with an inaccessible node of another assembly that an imported definition or demand brings is erased to
/// <see cref="object"/>, and its <c>Type</c> comes from the type entry of its module (Module.Output.spec, "Parameter
/// types", "Type entry and wrapper entry"; Container.Output.spec, "Imported instance definitions";
/// ServiceCollection.Output.spec, "Registration for each lifetime"). A type that the composition root can write through
/// <c>InternalsVisibleTo</c> is not erased (Analysis.Model.spec, "Accessibility").
/// </summary>
internal sealed class TypeWriter
{
    private readonly HashSet<NamedTypeRef> erased;
    private readonly Dictionary<TypeRef, ImportedTypeEntry> byType;

    // IEnumerable<T> by its element, and Task<T> by its result: the composition root has the inner type and not the
    // type of the wrapper
    private readonly Dictionary<TypeRef, ImportedTypeEntry> byElement;
    private readonly Dictionary<TypeRef, ImportedTypeEntry> byResult;

    // The stand-in IocTask<S> by its service type (ADR IocRewrite/0033)
    private readonly Dictionary<TypeRef, ImportedTypeEntry> byStandIn;

    // The names of the type parameters of a generic entry of a module, or null
    private readonly ImmutableEquatableArray<string>? parameters;

    // The name of the type parameter that stands for each hidden type in a closing entry of the composition root, or null
    private readonly Dictionary<NamedTypeRef, string>? substitutions;

    private TypeWriter(HashSet<NamedTypeRef> erased, IEnumerable<ImportedTypeEntry> entries, ImmutableEquatableArray<string>? parameters = null, Dictionary<NamedTypeRef, string>? substitutions = null)
    {
        this.erased = erased;
        this.parameters = parameters;
        this.substitutions = substitutions;
        ImportedTypeEntry[] all = [.. entries];
        byType = Index(all, static t => t);
        byElement = Index(
            all.Where(static e => e.Type is NamedTypeRef { MetadataName: WrapperRequest.Enumerable, Arguments.Length: 1 }),
            static t => ((NamedTypeRef)t).Arguments![0]);
        byResult = Index(
            all.Where(static e => e.Type is NamedTypeRef { MetadataName: TaskName, Arguments.Length: 1 }),
            static t => ((NamedTypeRef)t).Arguments![0]);
        byStandIn = Index(
            all.Where(static e => e.Type is NamedTypeRef { MetadataName: Analysis.TaskCollectionTypes.StandInName, Arguments.Length: 1 }),
            static t => ((NamedTypeRef)t).Arguments![0]);
    }

    private const string TaskName = "System.Threading.Tasks.Task`1";

    /// <summary>
    /// Gets the writer that erases nothing: the entries of the module output that this assembly creates, and a
    /// composition root without imported definitions and demands.
    /// </summary>
    public static TypeWriter Plain { get; } = new([], []);

    /// <summary>
    /// Gets the writer of a generic entry of a module: it erases nothing, and it writes each type parameter with its name.
    /// </summary>
    /// <param name="parameters">The names of the type parameters, by index.</param>
    /// <returns>The writer.</returns>
    public static TypeWriter Generic(ImmutableEquatableArray<string> parameters) => new([], [], parameters);

    /// <summary>
    /// The writer of a composition root. A module is one for the derived registrations of the open registrations of the
    /// modules that it imports (Module.Output.spec, "Closing entry").
    /// </summary>
    /// <param name="assembly">The simple name of the assembly of the composition root.</param>
    /// <param name="definitions">The closed definitions of the composition root.</param>
    /// <param name="demandEntries">The type entries of the demands of the imported modules.</param>
    /// <param name="internalsVisible">
    /// Whether the output writes a type through <c>InternalsVisibleTo</c>. The entries of a module that call the entries
    /// of another module do not.
    /// </param>
    /// <returns>The writer.</returns>
    public static TypeWriter For(string assembly, IEnumerable<ClosedDefinition> definitions, IEnumerable<ImportedTypeEntry> demandEntries, bool internalsVisible = true)
    {
        ClosedDefinition[] imported = [.. definitions.Where(static d => d.Module is not null)];
        ImportedTypeEntry[] demanded = [.. demandEntries];
        if(imported.Length == 0 && demanded.Length == 0)
        {
            return Plain;
        }

        HashSet<NamedTypeRef> nodes = [];
        foreach(TypeRef type in imported.SelectMany(TypesOf).Concat(demanded.Select(static e => e.Type)))
        {
            AddNodes(nodes, type, assembly, internalsVisible, null);
        }

        return new TypeWriter(nodes, imported.SelectMany(static d => d.TypeEntries).Concat(demanded));
    }

    /// <summary>
    /// The writer of the generic methods of the closing entries that a composition root generates (Module.Output.spec,
    /// "Closing by the composition root") for one accept entry. It writes each hidden type of that accept entry as its
    /// type parameter. It erases each other type that the composition root cannot write, also a hidden type of another
    /// accept entry, and uses the entries of the module of that type.
    /// </summary>
    /// <param name="assembly">The simple name of the assembly of the composition root.</param>
    /// <param name="definitions">The derived registrations that the composition root closes through the accept entry.</param>
    /// <param name="hiddenTypes">The hidden types of the accept entry.</param>
    /// <param name="parameters">The names of the type parameters, in the order of the hidden types.</param>
    /// <returns>The writer.</returns>
    public static TypeWriter ForVisitor(string assembly, IReadOnlyList<ClosedDefinition> definitions, IReadOnlyList<NamedTypeRef> hiddenTypes, IReadOnlyList<string> parameters)
    {
        Dictionary<NamedTypeRef, string> hidden = [];
        for(int i = 0; i < hiddenTypes.Count; i++)
        {
            hidden[hiddenTypes[i]] = parameters[i];
        }

        HashSet<NamedTypeRef> nodes = [];
        foreach(TypeRef type in definitions.SelectMany(TypesOf))
        {
            AddNodes(nodes, type, assembly, internalsVisible: true, hidden);
        }

        return new TypeWriter(nodes, definitions.SelectMany(static d => d.TypeEntries), null, hidden);
    }

    /// <summary>
    /// Whether <paramref name="type"/> has <c>Lazy&lt;T&gt;</c> with a type parameter of the generic method as <c>T</c>:
    /// a type parameter of a generic entry, or a hidden type in a closing entry of a composition root. A generic method
    /// that writes such a type suppresses the trim warning for it (Module.Output.spec, "Annotation of a type parameter").
    /// </summary>
    /// <param name="type">A type that the generic method writes.</param>
    /// <returns>Whether the type has such a node.</returns>
    public bool HasLazyOfParameter(TypeRef type) => type switch
    {
        ArrayTypeRef array => HasLazyOfParameter(array.Element),
        NamedTypeRef { Arguments: { } arguments } named
            => (named.MetadataName == "System.Lazy`1" && arguments is [TypeRef value] && IsParameter(value)) || arguments.Any(HasLazyOfParameter),
        _ => false,
    };

    private bool IsParameter(TypeRef type) => type switch
    {
        TypeParameterRef => parameters is not null,
        NamedTypeRef named => substitutions?.ContainsKey(named) == true,
        _ => false,
    };

    /// <summary>Gets the C# name of <paramref name="type"/>.</summary>
    /// <param name="type">A closed type.</param>
    /// <returns>The C# name, or <c>object</c> for an erased type.</returns>
    public string CSharp(TypeRef type) => IsErased(type) ? "object" : Name(type);

    // A type that the output writes: with the names of the type parameters of a generic entry, or with the type parameter of a hidden type
    private string Name(TypeRef type)
        => substitutions is not null ? TypeNames.CSharp(type, substitutions) : parameters is null ? TypeNames.CSharp(type) : TypeNames.CSharp(type, parameters);

    /// <summary>Whether the output cannot write <paramref name="type"/>: the type has a node that it erases.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type is erased to <see cref="object"/>.</returns>
    public bool IsErased(TypeRef type) => erased.Count > 0 && Erases(type);

    /// <summary>Whether an imported module has a type entry for <paramref name="type"/>.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether <see cref="TypeOf"/> and <see cref="Wrap"/> find the entry of an erased type.</returns>
    public bool HasEntry(TypeRef type) => byType.ContainsKey(type);

    /// <summary>The expression of the <c>Type</c> of <paramref name="type"/>: <c>typeof</c>, or the call of its type entry.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The expression.</returns>
    public string TypeOf(TypeRef type) => IsErased(type) ? Call(Find(type), static e => e.Entry, string.Empty) : $"typeof({Name(type)})";

    /// <summary>The expression of the <c>Type</c> of <c>IEnumerable&lt;T&gt;</c> of <paramref name="element"/>.</summary>
    /// <param name="element">The element type.</param>
    /// <returns>The expression.</returns>
    public string EnumerableOf(TypeRef element)
        => IsErased(element) ? Call(FindEnumerable(element), static e => e.Entry, string.Empty) : $"typeof(global::System.Collections.Generic.IEnumerable<{Name(element)}>)";

    /// <summary>
    /// The expression that creates <c>IEnumerable&lt;T&gt;</c> of an erased element with the wrapper entry of its module:
    /// an array of the element type.
    /// </summary>
    /// <param name="element">The element type, which is erased.</param>
    /// <param name="items">The expression of the elements as an array of <see cref="object"/>.</param>
    /// <returns>The expression.</returns>
    public string WrapEnumerable(TypeRef element, string items) => Call(FindEnumerable(element), static e => e.Wrap!, items);

    /// <summary>The expression of the <c>Type</c> of <c>Task&lt;T&gt;</c> of <paramref name="result"/>.</summary>
    /// <param name="result">The type of the result.</param>
    /// <returns>The expression.</returns>
    public string TaskOf(TypeRef result)
        => IsErased(result)
            ? Call(byResult.TryGetValue(result, out ImportedTypeEntry? entry) ? entry : throw new InvalidOperationException($"No type entry for 'Task<{TypeNames.Display(result)}>'."), static e => e.Entry, string.Empty)
            : $"typeof(global::System.Threading.Tasks.Task<{Name(result)}>)";

    /// <summary>
    /// The expression that converts a task of <see cref="object"/> to <c>Task&lt;T&gt;</c> of an erased result type, with the
    /// wrapper entry of its module.
    /// </summary>
    /// <param name="result">The type of the result, which is erased.</param>
    /// <param name="task">The expression of the task of <see cref="object"/>.</param>
    /// <returns>The expression, of the type <see cref="object"/>.</returns>
    public string WrapTask(TypeRef result, string task)
        => Call(byResult.TryGetValue(result, out ImportedTypeEntry? entry) && entry.Wrap is not null ? entry : throw new InvalidOperationException($"No wrapper entry for 'Task<{TypeNames.Display(result)}>'."), static e => e.Wrap!, task);

    /// <summary>The expression of the <c>Type</c> of the stand-in <c>IocTask&lt;S&gt;</c> of an erased service type (ADR IocRewrite/0033).</summary>
    /// <param name="service">The service type, which is erased.</param>
    /// <returns>The expression.</returns>
    public string StandInOf(TypeRef service) => Call(FindStandIn(service), static e => e.Entry, string.Empty);

    /// <summary>The expression of the <c>Type</c> of <c>IEnumerable&lt;IocTask&lt;S&gt;&gt;</c> of an erased service type.</summary>
    /// <param name="service">The service type, which is erased.</param>
    /// <returns>The expression.</returns>
    public string StandInsOf(TypeRef service) => EnumerableOf(FindStandIn(service).Type);

    /// <summary>The expression that creates the stand-in <c>IocTask&lt;S&gt;</c> of an erased service type with its wrapper entry.</summary>
    /// <param name="service">The service type, which is erased.</param>
    /// <param name="task">The expression of the real <c>Task&lt;S&gt;</c>, as an <see cref="object"/>.</param>
    /// <returns>The expression, of the type <see cref="object"/>.</returns>
    public string WrapStandIn(TypeRef service, string task) => Call(FindStandIn(service), static e => e.Wrap!, task);

    private ImportedTypeEntry FindStandIn(TypeRef service)
        => byStandIn.TryGetValue(service, out ImportedTypeEntry? entry) && entry.Wrap is not null ? entry : throw new InvalidOperationException($"No type entry for 'IocTask<{TypeNames.Display(service)}>'.");

    /// <summary>
    /// The expression that creates an erased wrapper type with the wrapper entry of its module (Module.Output.spec,
    /// "Type entry and wrapper entry"). The arguments are the inner values after erasure.
    /// </summary>
    /// <param name="type">The wrapper type, which is erased.</param>
    /// <param name="arguments">The arguments of the wrapper entry.</param>
    /// <returns>The expression, of the type <see cref="object"/>.</returns>
    public string Wrap(TypeRef type, string arguments) => Call(Find(type), static e => e.Wrap ?? throw new InvalidOperationException($"No wrapper entry for '{TypeNames.Display(e.Type)}'."), arguments);

    // The importer keeps only the definitions whose type entries the module info has (SGIOC206)
    private ImportedTypeEntry Find(TypeRef type)
        => byType.TryGetValue(type, out ImportedTypeEntry? entry) ? entry : throw new InvalidOperationException($"No type entry for '{TypeNames.Display(type)}'.");

    private ImportedTypeEntry FindEnumerable(TypeRef element)
        => byElement.TryGetValue(element, out ImportedTypeEntry? entry) ? entry : throw new InvalidOperationException($"No type entry for 'IEnumerable<{TypeNames.Display(element)}>'.");

    // A generic entry of an open registration gets the type arguments that closing gave it
    private string Call(ImportedTypeEntry entry, Func<ImportedTypeEntry, string> method, string arguments)
        => entry.Arguments is { } typeArguments
            ? $"{TypeNames.CSharp(entry.Module)}.__IocModule.{method(entry)}<{string.Join(", ", typeArguments.Select(Name))}>({arguments})"
            : $"{TypeNames.CSharp(entry.Module)}.__IocModule.{method(entry)}({arguments})";

    private bool Erases(TypeRef type) => type switch
    {
        ArrayTypeRef array => Erases(array.Element),
        NamedTypeRef named when substitutions?.ContainsKey(named) == true => false,
        NamedTypeRef named => (!named.IsAccessible && erased.Contains(named.Definition)) || (named.Arguments?.Any(Erases) ?? false),
        _ => false,
    };

    private static IEnumerable<TypeRef> TypesOf(ClosedDefinition definition)
        => definition.ServiceTypes
            .Append(definition.InstanceType)
            .Append(definition.Source.Type)
            .Concat(definition.Source.Parameters.Select(static p => p.Type))
            .Concat(definition.Dependencies.Select(static d => d.Type))
            .Concat(definition.Decorators.Select(static d => d.Type));

    // The inaccessible nodes of another assembly, without their type arguments. A node that the composition root can
    // write through InternalsVisibleTo is not erased
    private static void AddNodes(HashSet<NamedTypeRef> nodes, TypeRef type, string assembly, bool internalsVisible, Dictionary<NamedTypeRef, string>? hidden)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                AddNodes(nodes, array.Element, assembly, internalsVisible, hidden);
                break;
            case NamedTypeRef named when hidden?.ContainsKey(named) == true:
                // A hidden type is written as the type parameter that stands for it
                break;
            case NamedTypeRef named:
                if(!named.IsAccessible && !(internalsVisible && named.IsInternalsVisible) && named.Assembly != assembly)
                {
                    nodes.Add(named.Definition);
                }

                foreach(TypeRef argument in named.Arguments ?? [])
                {
                    AddNodes(nodes, argument, assembly, internalsVisible, hidden);
                }

                break;
        }
    }

    private static Dictionary<TypeRef, ImportedTypeEntry> Index(IEnumerable<ImportedTypeEntry> entries, Func<TypeRef, TypeRef> key)
    {
        Dictionary<TypeRef, ImportedTypeEntry> index = [];
        foreach(ImportedTypeEntry entry in entries)
        {
            // Two modules can give an entry for the same type: both entries give the same Type
            index[key(entry.Type)] = index.TryGetValue(key(entry.Type), out ImportedTypeEntry? first) ? first : entry;
        }

        return index;
    }
}
