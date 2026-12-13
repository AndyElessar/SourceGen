using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>A class with <c>IocModuleAttribute</c> that can have the module output. It holds no position.</summary>
/// <param name="Type">The module class.</param>
/// <param name="Namespace">The namespace, or <see langword="null"/> for the global namespace.</param>
/// <param name="Name">The name of the class.</param>
internal sealed record ModuleModel(NamedTypeRef Type, string? Namespace, string Name)
{
    /// <summary>
    /// Gets the hint name of the generated file. The <c>-</c> cannot be in an identifier, so the name differs from the
    /// file of any container, also of a container class named <c>IocModule</c> nested in the module class. A hint name
    /// cannot contain <c>@</c>, which occurs in the namespace only as the escape of a keyword.
    /// </summary>
    public string HintName => Namespace is null ? $"{Name}-IocModule.g.cs" : $"{Namespace.Replace("@", string.Empty)}.{Name}-IocModule.g.cs";
}

/// <summary>The attribute of a module class, for <c>SGIOC103</c>.</summary>
/// <param name="Name">The display name of the class.</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the attribute.</param>
internal sealed record ModuleSite(string Name, string FilePath, TextSpan Span);

/// <summary>What one class with <c>IocModuleAttribute</c> gives.</summary>
/// <param name="Module">The module, or <see langword="null"/> when the class cannot have the module output.</param>
/// <param name="Site">The attribute, or <see langword="null"/> when it has no syntax.</param>
/// <param name="Diagnostics">SGIOC107 and SGIOC102.</param>
internal sealed record ModuleResult(ModuleModel? Module, ModuleSite? Site, ImmutableEquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>Reads <c>IocModuleAttribute</c> (Module.Output.spec, "Module class").</summary>
internal static class ModuleReader
{
    /// <summary>The metadata name of <c>IocModuleAttribute</c>.</summary>
    public const string Attribute = "SourceGen.Ioc.IocModuleAttribute";

    private const string ContainerAttribute = "SourceGen.Ioc.IocContainerAttribute";

    /// <summary>Reads the module class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The module, or SGIOC107.</returns>
    public static ModuleResult Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        INamedTypeSymbol type = (INamedTypeSymbol)context.TargetSymbol;
        SyntaxNode? syntax = context.Attributes[0].ApplicationSyntaxReference?.GetSyntax(cancellationToken);
        string name = type.ToDisplayString();
        ModuleSite? site = syntax is null ? null : new ModuleSite(name, syntax.SyntaxTree.FilePath, syntax.Span);

        // The entries must be callable from other assemblies, and the names of the generated types come from the class.
        // The entry class and the carrier type take names that the user can declare too
        string? reason = type.DeclaredAccessibility != Accessibility.Public ? "it is not public"
            : type.ContainingType is not null ? "it is nested"
            : type.Arity > 0 ? "it is generic"
            : ReservedMember(type) is { } reserved ? $"it declares a member named '{reserved}'"
            : ExistingCarrier(type, context.SemanticModel.Compilation) is { } carrier ? $"the type '{carrier}' already exists"
            : null;
        List<DiagnosticInfo> diagnostics = [];
        if(reason is not null && syntax is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(Descriptors.UnsupportedOutputClass.Id, syntax, name, "module", reason));
        }

        // SGIOC102: an ExplicitOnly container cannot be a module. The container is not generated either
        bool explicitOnly = type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == ContainerAttribute
            && a.NamedArguments.Any(static n => n is { Key: "ExplicitOnly", Value.Value: true }));
        if(explicitOnly && syntax is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(Descriptors.ModuleIsExplicitOnlyContainer.Id, syntax, name));
        }

        if(reason is not null || explicitOnly || TypeRefFactory.Create(type, context.SemanticModel.Compilation) is not NamedTypeRef typeRef)
        {
            return new(null, site, diagnostics.ToImmutableEquatableArray());
        }

        return new(new ModuleModel(typeRef, type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null, type.Name), site, []);
    }

    /// <summary>
    /// The first member that the class declares with a name that starts with <c>__</c>, or <see langword="null"/>. The
    /// generator declares the entry class <c>__IocModule</c> in the module class.
    /// </summary>
    private static string? ReservedMember(INamedTypeSymbol type)
        => type.GetMembers()
            .FirstOrDefault(static m => !m.IsImplicitlyDeclared
                && m is not IMethodSymbol { MethodKind: not MethodKind.Ordinary }
                && m.Name.StartsWith("__", StringComparison.Ordinal))
            ?.Name;

    /// <summary>
    /// The name of a type of this assembly that has the name of the carrier type (<c>{class}__IocModuleInfo</c> in the
    /// namespace of the module class), or <see langword="null"/>. The generator does not see its own output, so the
    /// carrier type itself is never found.
    /// </summary>
    private static string? ExistingCarrier(INamedTypeSymbol type, Compilation compilation)
        => compilation.Assembly.GetTypeByMetadataName(CarrierMetadataName(type))?.ToDisplayString();

    /// <summary>
    /// The full metadata name of the carrier type of a module class (Module.Output.spec, "Carrier type"). The names of
    /// the namespaces have no <c>@</c>, which the display string adds to a keyword.
    /// </summary>
    /// <param name="module">The module class, a top-level type.</param>
    /// <returns>The metadata name.</returns>
    public static string CarrierMetadataName(INamedTypeSymbol module)
    {
        string name = $"{module.MetadataName}__IocModuleInfo";
        for(INamespaceSymbol? ns = module.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            name = $"{ns.Name}.{name}";
        }

        return name;
    }

    /// <summary>SGIOC103 on each module class when the assembly has more than one (Module.Output.spec, "Module class").</summary>
    /// <param name="modules">The module classes of the assembly.</param>
    /// <param name="assembly">The name of the assembly.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<DiagnosticInfo> MultipleModules(IReadOnlyList<ModuleResult> modules, string assembly)
    {
        if(modules.Count < 2)
        {
            return [];
        }

        string names = string.Join(", ", modules.Select(static m => m.Site?.Name).OfType<string>().OrderBy(static n => n, StringComparer.Ordinal));
        return modules
            .Select(static m => m.Site)
            .OfType<ModuleSite>()
            .Select(s => new DiagnosticInfo(Descriptors.MultipleModules.Id, [assembly, names], s.FilePath, s.Span));
    }
}
