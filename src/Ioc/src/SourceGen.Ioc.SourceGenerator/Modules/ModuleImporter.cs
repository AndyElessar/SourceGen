using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>A module that the importer read.</summary>
/// <param name="Module">The module class.</param>
/// <param name="Info">The module info.</param>
internal sealed record ImportedModule(NamedTypeRef Module, ModuleInfo Info);

/// <summary>The imports of one registration scope. It holds no position.</summary>
/// <param name="Scope">The <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Failed">
/// Whether a read failed: the outputs that depend on the imports of the scope are not generated (Diagnostics.spec,
/// "Import problems").
/// </param>
/// <param name="Imports">The module classes that the attributes of the scope name, in the order of the type sort key.</param>
/// <param name="Modules">The modules that the scope reads, the indirect imports included, each one once.</param>
internal sealed record ScopeImports(NamedTypeRef? Scope, bool Failed, ImmutableEquatableArray<NamedTypeRef> Imports, ImmutableEquatableArray<ImportedModule> Modules);

/// <summary>The result of the import stage.</summary>
/// <param name="Scopes">The imports of each registration scope that has an import: the assembly scope first.</param>
/// <param name="Diagnostics">The import problems, on the attributes.</param>
internal sealed record ImportResult(ImmutableEquatableArray<ScopeImports> Scopes, ImmutableEquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>
/// Reads the module info of each import and walks the imports of each module recursively (Module.Output.spec, "Read
/// sequence"). Each registration scope reads its imports separately, and it reports each problem one time
/// (Diagnostics.spec, "Import problems"; ADR IocRewrite/0032).
/// </summary>
internal static class ModuleImporter
{
    private const string ModuleAttribute = "SourceGen.Ioc.IocModuleAttribute";
    private const string ModuleInfoAttribute = "SourceGen.Ioc.IocModuleInfoAttribute";

    /// <summary>Reads the imports of all registration scopes.</summary>
    /// <param name="declarations">The <c>IocImportModuleAttribute</c>s of the assembly.</param>
    /// <param name="compilation">The compilation of the importer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The imports and the problems.</returns>
    public static ImportResult Read(ImmutableArray<ImportDeclaration> declarations, Compilation compilation, CancellationToken cancellationToken)
    {
        if(declarations.IsEmpty)
        {
            return new([], []);
        }

        List<ScopeImports> scopes = [];
        List<DiagnosticInfo> diagnostics = [];
        foreach(IGrouping<NamedTypeRef?, ImportDeclaration> group in declarations
            .GroupBy(static d => d.Scope)
            .OrderBy(static g => g.Key is null ? 0 : 1)
            .ThenBy(static g => g.Key?.CanonicalString, StringComparer.Ordinal))
        {
            Walk walk = new(compilation, cancellationToken);
            foreach(ImportDeclaration declaration in group.OrderBy(static d => d.FilePath, StringComparer.Ordinal).ThenBy(static d => d.Span.Start))
            {
                walk.Import(declaration);
            }

            ImmutableEquatableArray<NamedTypeRef> imports = group
                .Select(static d => d.Module)
                .OfType<NamedTypeRef>()
                .Distinct()
                .OrderBy(static t => t.SortName, StringComparer.Ordinal)
                .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal)
                .ToImmutableEquatableArray();
            scopes.Add(new ScopeImports(group.Key, walk.Diagnostics.Count > 0, imports, walk.Modules.ToImmutableEquatableArray()));
            diagnostics.AddRange(walk.Diagnostics);
        }

        return new(scopes.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray());
    }

    /// <summary>The walk of the imports of one registration scope.</summary>
    private sealed class Walk(Compilation compilation, CancellationToken cancellationToken)
    {
        // The modules that the walk has entered, by the canonical string of the module class (assembly and name)
        private readonly HashSet<string> visited = [];
        private readonly List<(string Id, string Name)> path = [];
        private readonly HashSet<(string, ImmutableEquatableArray<string>)> reported = [];
        private ImportDeclaration declaration = null!;

        public List<ImportedModule> Modules { get; } = [];

        public List<DiagnosticInfo> Diagnostics { get; } = [];

        public void Import(ImportDeclaration import)
        {
            declaration = import;
            if(import.Module is null || TypeResolver.Resolve(compilation, import.Module) is not { } module)
            {
                Report(Descriptors.MissingModuleInfo.Id, import.Name);
                return;
            }

            // The generator does not see its own output, so it cannot read the module of its own assembly
            if(SymbolEqualityComparer.Default.Equals(module.ContainingAssembly, compilation.Assembly)
                && module.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is ModuleAttribute))
            {
                Report(Descriptors.ImportsOwnModule.Id, import.Target, module.ToDisplayString());
                return;
            }

            Visit(module);
        }

        private void Visit(INamedTypeSymbol module)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(TypeRefFactory.Create(module, compilation) is not NamedTypeRef reference)
            {
                return;
            }

            string id = reference.CanonicalString;
            string name = module.ToDisplayString();
            int start = path.FindIndex(p => p.Id == id);
            if(start >= 0)
            {
                Report(Descriptors.CircularModuleImport.Id, string.Join(" → ", path.Skip(start).Select(static p => p.Name).Append(name)));
                return;
            }

            if(!visited.Add(id))
            {
                return;
            }

            if(Json(module) is not { } json)
            {
                Report(Descriptors.MissingModuleInfo.Id, name);
                return;
            }

            ModuleInfoReadResult read = ModuleInfoReader.Read(json);
            switch(read.Status)
            {
                case ModuleInfoReadStatus.UnknownVersion:
                    Report(Descriptors.UnknownModuleInfoVersion.Id, name, read.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    return;
                case ModuleInfoReadStatus.FormatError:
                    Report(Descriptors.MalformedModuleInfo.Id, name, read.Error!);
                    return;
            }

            ModuleInfo info = read.Info!;
            Modules.Add(new ImportedModule(reference, info));
            path.Add((id, name));
            for(int i = 0; i < info.Imports.Length; i++)
            {
                // The reader checks only the structure: an import that is not a named type is a format error of the content
                if(info.Imports[i] is not NamedTypeRef named)
                {
                    Report(Descriptors.MalformedModuleInfo.Id, name, $"'imports[{i}]' is not a named type");
                }
                else if(TypeResolver.Resolve(compilation, named) is { } imported)
                {
                    Visit(imported);
                }
                else
                {
                    Report(Descriptors.MissingAssemblyReference.Id, name, Emit.TypeNames.Display(named), named.Assembly);
                }
            }

            path.RemoveAt(path.Count - 1);
        }

        /// <summary>
        /// The string of <c>IocModuleInfoAttribute</c> on the carrier type (Module.Output.spec, "Carrier type"). A module
        /// class is a top-level type that is not generic (SGIOC107), so another type has no carrier type, also when a
        /// module class with the same name exists.
        /// </summary>
        private static string? Json(INamedTypeSymbol module)
        {
            if(module.ContainingType is not null || module.IsGenericType)
            {
                return null;
            }

            string carrier = module.ContainingNamespace is { IsGlobalNamespace: false } ns
                ? $"{ns.ToDisplayString()}.{module.MetadataName}__IocModuleInfo"
                : $"{module.MetadataName}__IocModuleInfo";
            AttributeData? attribute = module.ContainingAssembly.GetTypeByMetadataName(carrier)?.GetAttributes()
                .FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() is ModuleInfoAttribute);
            return attribute is { ConstructorArguments: [{ Value: string json }] } ? json : null;
        }

        private void Report(string id, params string[] arguments)
        {
            ImmutableEquatableArray<string> values = arguments.ToImmutableEquatableArray();
            if(reported.Add((id, values)))
            {
                Diagnostics.Add(new DiagnosticInfo(id, values, declaration.FilePath, declaration.Span));
            }
        }
    }
}
