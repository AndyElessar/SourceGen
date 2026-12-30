using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Modules;

/// <summary>The imports of one registration scope. It holds no position.</summary>
/// <param name="Scope">The <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Failed">
/// Whether a read failed: the outputs that depend on the imports of the scope are not generated (Diagnostics.spec,
/// "Import problems").
/// </param>
/// <param name="Imports">The module classes that the attributes of the scope name, in the order of the type sort key.</param>
/// <param name="Definitions">
/// The closed definitions of the modules that the scope reads, the indirect imports included, in their ordering. Each
/// one creates its object with the entry of its module (<see cref="EntryCreation"/>).
/// </param>
/// <param name="Demands">The demands of those modules.</param>
internal sealed record ScopeImports(NamedTypeRef? Scope, bool Failed, ImmutableEquatableArray<NamedTypeRef> Imports, ImmutableEquatableArray<ClosedDefinition> Definitions, ImmutableEquatableArray<Demand> Demands)
{
    /// <summary>Gets the accept entries of those modules, by the number and the type sort keys of their hidden types.</summary>
    public ImmutableEquatableArray<ImportedVisitor> Visitors { get; init; } = [];
}

/// <summary>The attribute that brings a module into a registration scope: the first one whose import leads to it.</summary>
/// <param name="Scope">The <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Module">The module class.</param>
/// <param name="FilePath">The path of the syntax tree of the attribute.</param>
/// <param name="Span">The span of the attribute.</param>
internal sealed record ImportSite(NamedTypeRef? Scope, NamedTypeRef Module, string FilePath, TextSpan Span);

/// <summary>The result of the import stage.</summary>
/// <param name="Scopes">The imports of each registration scope that has an import: the assembly scope first.</param>
/// <param name="Diagnostics">The import problems, on the attributes.</param>
/// <param name="Sites">The attribute that brings each module into each scope, for the diagnostics of its definitions.</param>
internal sealed record ImportResult(ImmutableEquatableArray<ScopeImports> Scopes, ImmutableEquatableArray<DiagnosticInfo> Diagnostics, ImmutableEquatableArray<ImportSite> Sites);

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
            return new([], [], []);
        }

        List<ScopeImports> scopes = [];
        List<DiagnosticInfo> diagnostics = [];
        List<ImportSite> sites = [];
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

            walk.CheckDuplicates();

            ImmutableEquatableArray<NamedTypeRef> imports = group
                .Select(static d => d.Module)
                .OfType<NamedTypeRef>()
                .Distinct()
                .OrderBy(static t => t.SortName, StringComparer.Ordinal)
                .ThenBy(static t => t.CanonicalString, StringComparer.Ordinal)
                .ToImmutableEquatableArray();
            scopes.Add(new ScopeImports(group.Key, walk.Diagnostics.Count > 0, imports, Definitions.Order(walk.Definitions), Definitions.OrderDemands(walk.Demands))
            {
                Visitors = walk.Visitors
                    .OrderBy(static v => v.Types.Length)
                    .ThenBy(static v => string.Join("|", v.Types.Select(static t => t.SortName)), StringComparer.Ordinal)
                    .ThenBy(static v => string.Join("|", v.Types.Select(static t => t.CanonicalString)), StringComparer.Ordinal)
                    .ToImmutableEquatableArray(),
            });
            diagnostics.AddRange(walk.Diagnostics);
            sites.AddRange(walk.Sites.Values.Select(d => new ImportSite(group.Key, d.Module, d.Declaration.FilePath, d.Declaration.Span)));
        }

        return new(scopes.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray(), sites.ToImmutableEquatableArray());
    }

    /// <summary>
    /// Marks a scope as failed when one of its imported definitions has the identity of a declaration of this assembly
    /// in the same scope (SGIOC205, Analysis.Model.spec, "Merging"). The outputs of the scope are then not generated.
    /// </summary>
    /// <param name="scopes">The imports of each registration scope.</param>
    /// <param name="declarations">The registration declarations of this assembly.</param>
    /// <returns>The imports, with the failures.</returns>
    public static ImmutableEquatableArray<ScopeImports> WithLocalDuplicates(ImmutableEquatableArray<ScopeImports> scopes, ImmutableEquatableArray<RegistrationDeclaration> declarations)
    {
        if(scopes.Length == 0)
        {
            return scopes;
        }

        HashSet<(NamedTypeRef?, DefinitionSource, KeyRef?)> local = [.. declarations.Select(static d => (d.Scope, d.Source, d.Key))];
        return scopes
            .Select(s => !s.Failed && s.Definitions.Any(d => !d.IsDerived && local.Contains((s.Scope, d.Source, d.Key))) ? s with { Failed = true } : s)
            .ToImmutableEquatableArray();
    }

    /// <summary>SGIOC205 for each imported definition that a declaration of this assembly in the same scope also registers.</summary>
    /// <param name="result">The result of the import stage.</param>
    /// <param name="declarations">The registration declarations of this assembly.</param>
    /// <param name="assembly">The name of this assembly.</param>
    /// <returns>The diagnostics, on the attribute that brings the module.</returns>
    public static IEnumerable<DiagnosticInfo> LocalDuplicates(ImportResult result, ImmutableEquatableArray<RegistrationDeclaration> declarations, string assembly)
    {
        HashSet<(NamedTypeRef?, DefinitionSource, KeyRef?)> local = [.. declarations.Select(static d => (d.Scope, d.Source, d.Key))];
        foreach(ScopeImports scope in result.Scopes)
        {
            foreach(ClosedDefinition definition in scope.Definitions.Where(d => !d.IsDerived && local.Contains((scope.Scope, d.Source, d.Key))))
            {
                ImportSite site = result.Sites.First(s => Equals(s.Scope, scope.Scope) && s.Module.Equals(definition.Module));
                string[] assemblies = [.. new[] { assembly, definition.Module!.Assembly }.OrderBy(static a => a, StringComparer.Ordinal)];
                yield return new DiagnosticInfo(Descriptors.DuplicateRegistration.Id, [KeyNames.Definition(definition.Source, definition.Key), assemblies[0], assemblies[1]], site.FilePath, site.Span);
            }
        }
    }

    /// <summary>The walk of the imports of one registration scope.</summary>
    private sealed class Walk(Compilation compilation, CancellationToken cancellationToken)
    {
        // The modules that the walk has entered, by the canonical string of the module class (assembly and name)
        private readonly HashSet<string> visited = [];
        private readonly List<(string Id, string Name)> path = [];
        private readonly HashSet<(string, ImmutableEquatableArray<string>)> reported = [];
        private ImportDeclaration declaration = null!;

        public List<ClosedDefinition> Definitions { get; } = [];

        public List<Demand> Demands { get; } = [];

        public List<ImportedVisitor> Visitors { get; } = [];

        // The attribute that brings each module, by the canonical string of the module class
        public Dictionary<string, (NamedTypeRef Module, ImportDeclaration Declaration)> Sites { get; } = [];

        public List<DiagnosticInfo> Diagnostics { get; } = [];

        public void Import(ImportDeclaration import)
        {
            declaration = import;
            if(import.Module is null || TypeResolver.Resolve(compilation, import.Module) is not { } module)
            {
                if(import.Module is { } reference && TypeResolver.IsAmbiguous(compilation, reference.Assembly))
                {
                    Report(Descriptors.AmbiguousAssemblyName.Id, import.Name, reference.Assembly);
                }
                else
                {
                    Report(Descriptors.MissingModuleInfo.Id, import.Name);
                }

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
            Sites[id] = (reference, declaration);
            if(ImportedDefinitions.Add(compilation, reference, info, Definitions, Demands, Visitors, out string? malformed, cancellationToken) is { } unresolved)
            {
                ReportUnresolved(name, unresolved);
            }
            else if(malformed is not null)
            {
                Report(Descriptors.MalformedModuleInfo.Id, name, malformed);
            }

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
                    ReportUnresolved(name, named);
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

            AttributeData? attribute = module.ContainingAssembly.GetTypeByMetadataName(Parse.ModuleReader.CarrierMetadataName(module))?.GetAttributes()
                .FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() is ModuleInfoAttribute);
            return attribute is { ConstructorArguments: [{ Value: string json }] } ? json : null;
        }

        /// <summary>
        /// SGIOC205 for an instance definition that two modules of the scope register (Analysis.Model.spec, "Merging"),
        /// on the first attribute whose import leads to it: the walk reaches the modules in the order of the attributes.
        /// </summary>
        public void CheckDuplicates()
        {
            // A derived registration that a module closes itself is not a registration: suppression decides it (Module.Output.spec, "Closing entry")
            foreach(IGrouping<(DefinitionSource, KeyRef?), ClosedDefinition> group in Definitions.Where(static d => !d.IsDerived).GroupBy(static d => (d.Source, d.Key)).Where(static g => g.Skip(1).Any()))
            {
                ClosedDefinition[] both = [.. group.Take(2)];
                declaration = Sites[both[0].Module!.CanonicalString].Declaration;
                string[] assemblies = [.. both.Select(static d => d.Module!.Assembly).OrderBy(static a => a, StringComparer.Ordinal)];
                Report(Descriptors.DuplicateRegistration.Id, KeyNames.Definition(both[0].Source, both[0].Key), assemblies[0], assemblies[1]);
            }
        }

        /// <summary>
        /// SGIOC204 for a type of the module info of <paramref name="module"/> that the importer cannot resolve, or SGIOC207
        /// when more than one referenced assembly has its simple name.
        /// </summary>
        private void ReportUnresolved(string module, TypeRef unresolved)
        {
            string assembly = (unresolved as NamedTypeRef)?.Assembly ?? string.Empty;
            if(TypeResolver.IsAmbiguous(compilation, assembly))
            {
                Report(Descriptors.AmbiguousAssemblyName.Id, TypeNames.Display(unresolved), assembly);
            }
            else
            {
                Report(Descriptors.MissingAssemblyReference.Id, module, TypeNames.Display(unresolved), assembly);
            }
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
