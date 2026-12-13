using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Modules;

/// <summary>
/// Finds the symbol of a named type of the module info in the compilation of the importer (Module.Output.spec, "How the
/// importer resolves types"). It uses the assembly of the type: a lookup in the whole compilation can return another
/// type with the same name.
/// </summary>
internal static class TypeResolver
{
    /// <summary>Finds the definition of <paramref name="type"/>. The type arguments are not used.</summary>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="type">The type.</param>
    /// <returns>The symbol, or <see langword="null"/> when a step fails (SGIOC204, or SGIOC207 when <see cref="IsAmbiguous"/>).</returns>
    public static INamedTypeSymbol? Resolve(Compilation compilation, NamedTypeRef type)
    {
        IAssemblySymbol? assembly = null;
        foreach(IAssemblySymbol candidate in compilation.SourceModule.ReferencedAssemblySymbols.Prepend(compilation.Assembly))
        {
            if(candidate.Name != type.Assembly)
            {
                continue;
            }

            // More than one assembly with the name: the step fails
            if(assembly is not null)
            {
                return null;
            }

            assembly = candidate;
        }

        if(assembly is null)
        {
            return null;
        }

        // The same type is a definition for one target framework and a forwarded type for another. A forwarded type
        // is found only by its top-level name, so the nested types are found one level at a time
        string[] parts = type.MetadataName.Split('+');
        INamedTypeSymbol? current = assembly.GetTypeByMetadataName(parts[0]) ?? assembly.ResolveForwardedType(parts[0]);
        for(int i = 1; i < parts.Length && current is not null; i++)
        {
            current = current.GetTypeMembers().FirstOrDefault(t => t.MetadataName == parts[i]);
        }

        return current is null or { TypeKind: TypeKind.Error } ? null : current;
    }

    /// <summary>
    /// Whether more than one assembly of the compilation has the simple name <paramref name="assembly"/>. Then the first
    /// step of <see cref="Resolve"/> fails (SGIOC207).
    /// </summary>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="assembly">The simple name of the assembly.</param>
    /// <returns>Whether the name is ambiguous.</returns>
    public static bool IsAmbiguous(Compilation compilation, string assembly)
        => compilation.SourceModule.ReferencedAssemblySymbols.Prepend(compilation.Assembly).Count(a => a.Name == assembly) > 1;

    /// <summary>
    /// Finds the symbol of a type reference that has no type parameter, with its type arguments. Each named type is
    /// found by its assembly, and the type arguments of each level of nesting are applied to that level.
    /// </summary>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="type">The type.</param>
    /// <param name="failed">The named type that a step did not find (SGIOC204), or <see langword="null"/>.</param>
    /// <returns>The symbol, or <see langword="null"/> when a step fails or the type has a type parameter.</returns>
    public static ITypeSymbol? ResolveType(Compilation compilation, TypeRef type, out NamedTypeRef? failed)
    {
        failed = null;
        switch(type)
        {
            case ArrayTypeRef array:
                return ResolveType(compilation, array.Element, out failed) is { } element ? compilation.CreateArrayTypeSymbol(element, array.Rank) : null;
            case NamedTypeRef named:
                ITypeSymbol[] arguments = new ITypeSymbol[named.Arguments?.Length ?? 0];
                for(int i = 0; i < arguments.Length; i++)
                {
                    if(ResolveType(compilation, named.Arguments![i], out failed) is not { } argument)
                    {
                        return null;
                    }

                    arguments[i] = argument;
                }

                if(Construct(compilation, named, arguments) is { } symbol)
                {
                    return symbol;
                }

                failed = named;
                return null;
            default:
                return null;
        }
    }

    private static INamedTypeSymbol? Construct(Compilation compilation, NamedTypeRef type, ITypeSymbol[] arguments)
    {
        if(Resolve(compilation, type.Definition) is not { } definition)
        {
            return null;
        }

        // The type arguments are flat, those of the outer types first: each level takes its own
        List<INamedTypeSymbol> chain = [];
        for(INamedTypeSymbol? level = definition; level is not null; level = level.ContainingType)
        {
            chain.Insert(0, level);
        }

        if(chain.Sum(static l => l.Arity) != arguments.Length)
        {
            return null;
        }

        INamedTypeSymbol? current = null;
        int used = 0;
        foreach(INamedTypeSymbol level in chain)
        {
            INamedTypeSymbol? found = current is null ? level : current.GetTypeMembers(level.Name, level.Arity).FirstOrDefault();
            if(found is null)
            {
                return null;
            }

            current = level.Arity == 0 ? found : found.Construct([.. arguments.Skip(used).Take(level.Arity)]);
            used += level.Arity;
        }

        return current;
    }
}
