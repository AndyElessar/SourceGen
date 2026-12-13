using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// Writes a <see cref="TypeRef"/> as C# source, qualified with <c>global::</c>. While a composition root is written (see
/// <see cref="Erase"/>), a type that its code cannot write is erased to <see cref="object"/>, and its <c>Type</c> comes
/// from the type entry of its module (Module.Output.spec, "Parameter types", "Type entry and wrapper entry").
/// </summary>
internal static class TypeNames
{
    // The erasure of the composition root that the current thread writes. Each output is written on one thread
    [ThreadStatic]
    private static Erasure? erasure;

    /// <summary>Gets the C# name of <paramref name="type"/>, for example <c>global::Ns.Outer&lt;int&gt;.Inner&lt;string&gt;[]</c>.</summary>
    /// <param name="type">A closed type.</param>
    /// <returns>The C# name, or <c>object</c> for a type that the composition root cannot write.</returns>
    public static string CSharp(TypeRef type) => IsErased(type) ? "object" : Name(type);

    /// <summary>Gets the name of <paramref name="type"/> for a message: the C# display format without <c>global::</c>. It is never erased.</summary>
    /// <param name="type">A closed type.</param>
    /// <returns>The name, for example <c>App.IRepo</c>.</returns>
    public static string Display(TypeRef type) => Name(type).Replace("global::", string.Empty);

    /// <summary>
    /// Starts to write a composition root: until the scope ends, a type with an inaccessible node of another assembly
    /// that comes from an imported definition is erased. <c>InternalsVisibleTo</c> lets the composition root use an
    /// internal type of another assembly in its own registrations, and such a type is not erased.
    /// </summary>
    /// <param name="assembly">The simple name of the assembly of the composition root.</param>
    /// <param name="definitions">The closed definitions of the composition root.</param>
    /// <returns>The scope.</returns>
    public static ErasureScope Erase(string assembly, IEnumerable<ClosedDefinition> definitions)
    {
        Erasure? previous = erasure;
        ClosedDefinition[] imported = [.. definitions.Where(static d => d.Module is not null)];
        HashSet<NamedTypeRef> nodes = [];
        foreach(TypeRef type in imported.SelectMany(TypesOf))
        {
            AddNodes(nodes, type, assembly);
        }

        erasure = new Erasure(nodes, imported.SelectMany(static d => d.TypeEntries));
        return new ErasureScope(previous);
    }

    /// <summary>Whether the composition root that is written cannot write <paramref name="type"/>.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type is erased to <see cref="object"/>.</returns>
    public static bool IsErased(TypeRef type) => erasure is { } current && current.Erases(type);

    private static IEnumerable<TypeRef> TypesOf(ClosedDefinition definition)
        => definition.ServiceTypes
            .Append(definition.InstanceType)
            .Append(definition.Source.Type)
            .Concat(definition.Source.Parameters.Select(static p => p.Type))
            .Concat(definition.Dependencies.Select(static d => d.Type))
            .Concat(definition.Decorators.Select(static d => d.Type));

    // The inaccessible nodes of another assembly, without their type arguments
    private static void AddNodes(HashSet<NamedTypeRef> nodes, TypeRef type, string assembly)
    {
        switch(type)
        {
            case ArrayTypeRef array:
                AddNodes(nodes, array.Element, assembly);
                break;
            case NamedTypeRef named:
                if(!named.IsAccessible && named.Assembly != assembly)
                {
                    nodes.Add(named.Definition);
                }

                foreach(TypeRef argument in named.Arguments ?? [])
                {
                    AddNodes(nodes, argument, assembly);
                }

                break;
        }
    }

    /// <summary>The expression of the <c>Type</c> of <paramref name="type"/>: <c>typeof</c>, or the call of its type entry.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The expression.</returns>
    public static string TypeOf(TypeRef type) => IsErased(type) ? Call(erasure!.Find(type), static e => e.Entry, string.Empty) : $"typeof({Name(type)})";

    /// <summary>The expression of the <c>Type</c> of <c>IEnumerable&lt;T&gt;</c> of <paramref name="element"/>.</summary>
    /// <param name="element">The element type.</param>
    /// <returns>The expression.</returns>
    public static string EnumerableOf(TypeRef element)
        => IsErased(element) ? Call(erasure!.FindEnumerable(element), static e => e.Entry, string.Empty) : $"typeof(global::System.Collections.Generic.IEnumerable<{Name(element)}>)";

    /// <summary>
    /// The expression that creates <c>IEnumerable&lt;T&gt;</c> of an erased element with the wrapper entry of its module:
    /// an array of the element type.
    /// </summary>
    /// <param name="element">The element type, which is erased.</param>
    /// <param name="items">The expression of the elements as an array of <see cref="object"/>.</param>
    /// <returns>The expression.</returns>
    public static string WrapEnumerable(TypeRef element, string items) => Call(erasure!.FindEnumerable(element), static e => e.Wrap!, items);

    private static string Call(ImportedTypeEntry entry, Func<ImportedTypeEntry, string> method, string arguments)
        => $"{Name(entry.Module)}.__IocModule.{method(entry)}({arguments})";

    private static string Name(TypeRef type)
    {
        StringBuilder builder = new();
        Append(builder, type);
        return builder.ToString();
    }

    /// <summary>Gets the name of a type that mentions type parameters, for a message.</summary>
    /// <param name="type">The type.</param>
    /// <param name="parameters">The names of the type parameters, by index.</param>
    /// <returns>The name, for example <c>App.IRepo&lt;T&gt;</c>.</returns>
    public static string Display(TypeRef type, ImmutableEquatableArray<string> parameters)
    {
        StringBuilder builder = new();
        Append(builder, type, parameters);
        return builder.Replace("global::", string.Empty).ToString();
    }

    private static void Append(StringBuilder builder, TypeRef type, ImmutableEquatableArray<string>? parameters = null)
    {
        switch(type)
        {
            case NamedTypeRef named:
                AppendNamed(builder, named, parameters);
                break;
            case ArrayTypeRef array:
                // C# writes the ranks from the outermost array to the innermost: int[][,] is an array of int[,].
                // The canonical string writes them the other way, so the element cannot be written first.
                TypeRef element = array;
                List<int> ranks = [];
                while(element is ArrayTypeRef level)
                {
                    ranks.Add(level.Rank);
                    element = level.Element;
                }

                Append(builder, element, parameters);
                foreach(int rank in ranks)
                {
                    builder.Append('[').Append(',', rank - 1).Append(']');
                }

                break;
            case TypeParameterRef parameter when parameters is not null && parameter.Index < parameters.Length:
                builder.Append(parameters[parameter.Index]);
                break;
            case TypeParameterRef:
                throw new InvalidOperationException("A type parameter has no C# name without its declaration.");
        }
    }

    private static void AppendNamed(StringBuilder builder, NamedTypeRef named, ImmutableEquatableArray<string>? parameters)
    {
        string[] levels = named.MetadataName.Split('+');
        int ns = levels[0].LastIndexOf('.');
        builder.Append("global::");
        if(ns >= 0)
        {
            foreach(string part in levels[0][..ns].Split('.'))
            {
                AppendIdentifier(builder, part).Append('.');
            }

            levels[0] = levels[0][(ns + 1)..];
        }

        int argument = 0;
        for(int i = 0; i < levels.Length; i++)
        {
            if(i > 0)
            {
                builder.Append('.');
            }

            string level = levels[i];
            int tick = level.IndexOf('`');
            int arity = tick >= 0 ? int.Parse(level[(tick + 1)..], System.Globalization.CultureInfo.InvariantCulture) : 0;
            AppendIdentifier(builder, tick >= 0 ? level[..tick] : level);
            if(arity == 0 || named.Arguments is null)
            {
                continue;
            }

            builder.Append('<');
            for(int a = 0; a < arity; a++)
            {
                if(a > 0)
                {
                    builder.Append(", ");
                }

                Append(builder, named.Arguments[argument++], parameters);
            }

            builder.Append('>');
        }
    }

    private static StringBuilder AppendIdentifier(StringBuilder builder, string identifier)
        => SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ? builder.Append('@').Append(identifier) : builder.Append(identifier);

    /// <summary>Ends the erasure of a composition root (see <see cref="Erase"/>).</summary>
    /// <param name="previous">The erasure before the scope.</param>
    public readonly struct ErasureScope(object? previous) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => erasure = (Erasure?)previous;
    }

    /// <summary>The composition root that is written: the nodes that it erases, and the type entries by type.</summary>
    private sealed class Erasure(HashSet<NamedTypeRef> nodes, IEnumerable<ImportedTypeEntry> entries)
    {
        private readonly Dictionary<TypeRef, ImportedTypeEntry> byType = Index(entries, static t => t);

        // IEnumerable<T> by its element: the composition root has the element type and not the type of the collection
        private readonly Dictionary<TypeRef, ImportedTypeEntry> byElement = Index(
            entries.Where(static e => e.Type is NamedTypeRef { MetadataName: WrapperRequest.Enumerable, Arguments.Length: 1 }),
            static t => ((NamedTypeRef)t).Arguments![0]);

        /// <summary>Whether the type has a node that the composition root erases.</summary>
        public bool Erases(TypeRef type) => type switch
        {
            ArrayTypeRef array => Erases(array.Element),
            NamedTypeRef named => (!named.IsAccessible && nodes.Contains(named.Definition)) || (named.Arguments?.Any(Erases) ?? false),
            _ => false,
        };

        // The importer keeps only the definitions whose type entries the module info has (ImportedDefinitions)
        public ImportedTypeEntry Find(TypeRef type) => byType.TryGetValue(type, out ImportedTypeEntry? entry)
            ? entry
            : throw new InvalidOperationException($"No type entry for '{Display(type)}'.");

        public ImportedTypeEntry FindEnumerable(TypeRef element) => byElement.TryGetValue(element, out ImportedTypeEntry? entry)
            ? entry
            : throw new InvalidOperationException($"No type entry for 'IEnumerable<{Display(element)}>'.");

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
}
