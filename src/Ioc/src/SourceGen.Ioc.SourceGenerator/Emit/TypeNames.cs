using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>Writes a <see cref="TypeRef"/> as C# source, qualified with <c>global::</c>.</summary>
internal static class TypeNames
{
    /// <summary>Gets the C# name of <paramref name="type"/>, for example <c>global::Ns.Outer&lt;int&gt;.Inner&lt;string&gt;[]</c>.</summary>
    /// <param name="type">A closed type.</param>
    /// <returns>The C# name.</returns>
    public static string CSharp(TypeRef type)
    {
        StringBuilder builder = new();
        Append(builder, type);
        return builder.ToString();
    }

    /// <summary>Gets the C# name of a type that mentions type parameters, for example in a generic entry of a module.</summary>
    /// <param name="type">The type.</param>
    /// <param name="parameters">The names of the type parameters, by index.</param>
    /// <returns>The C# name, for example <c>global::Ns.IRepo&lt;T&gt;</c>.</returns>
    public static string CSharp(TypeRef type, ImmutableEquatableArray<string> parameters)
    {
        StringBuilder builder = new();
        Append(builder, type, parameters);
        return builder.ToString();
    }

    /// <summary>
    /// Gets the C# name of a type in a generic method of the composition root that stands for a hidden type
    /// (Module.Output.spec, "Closing by the composition root"): a type of <paramref name="substitutions"/> is written
    /// with the name of the type parameter that stands for it.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="substitutions">The name of the type parameter of each hidden type.</param>
    /// <returns>The C# name, for example <c>global::Ns.IRepo&lt;__T0&gt;</c>.</returns>
    public static string CSharp(TypeRef type, IReadOnlyDictionary<NamedTypeRef, string> substitutions)
    {
        StringBuilder builder = new();
        Append(builder, type, substitutions: substitutions);
        return builder.ToString();
    }

    /// <summary>Gets the name of <paramref name="type"/> for a message: the C# display format without <c>global::</c>.</summary>
    /// <param name="type">A closed type.</param>
    /// <returns>The name, for example <c>App.IRepo</c>.</returns>
    public static string Display(TypeRef type) => Display(type, []);

    /// <summary>Gets the name of a type that mentions type parameters, for a message.</summary>
    /// <param name="type">The type.</param>
    /// <param name="parameters">The names of the type parameters, by index.</param>
    /// <returns>The name, for example <c>App.IRepo&lt;T&gt;</c>.</returns>
    public static string Display(TypeRef type, ImmutableEquatableArray<string> parameters)
    {
        StringBuilder builder = new();
        Append(builder, type, parameters, display: true);
        return builder.Replace("global::", string.Empty).ToString();
    }

    private static void Append(StringBuilder builder, TypeRef type, ImmutableEquatableArray<string>? parameters = null, bool display = false, IReadOnlyDictionary<NamedTypeRef, string>? substitutions = null)
    {
        switch(type)
        {
            case NamedTypeRef named when substitutions is not null && substitutions.TryGetValue(named, out string? name):
                builder.Append(name);
                break;
            case NamedTypeRef named:
                AppendNamed(builder, named, parameters, display, substitutions);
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

                Append(builder, element, parameters, display, substitutions);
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

    private static void AppendNamed(StringBuilder builder, NamedTypeRef named, ImmutableEquatableArray<string>? parameters, bool display, IReadOnlyDictionary<NamedTypeRef, string>? substitutions)
    {
        string[] levels = named.MetadataName.Split('+');
        int ns = levels[0].LastIndexOf('.');
        builder.Append("global::");
        if(ns >= 0)
        {
            foreach(string part in levels[0][..ns].Split('.'))
            {
                builder.Append(Identifier(part, display)).Append('.');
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
            builder.Append(Identifier(tick >= 0 ? level[..tick] : level, display));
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

                Append(builder, named.Arguments[argument++], parameters, display, substitutions);
            }

            builder.Append('>');
        }
    }

    /// <summary>The C# display format escapes only the reserved keywords and <c>record</c>. The generated code needs more.</summary>
    private static string Identifier(string name, bool display)
        => display && name != "record" && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : KeyNames.Identifier(name);
}
