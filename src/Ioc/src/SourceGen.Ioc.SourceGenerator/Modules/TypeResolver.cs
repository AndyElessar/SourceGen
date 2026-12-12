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
    /// <returns>The symbol, or <see langword="null"/> when a step fails (SGIOC204).</returns>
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
}
