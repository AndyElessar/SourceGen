using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>An <c>IocImportModuleAttribute</c> (Module.Output.spec, "Read sequence").</summary>
/// <param name="Scope">The registration scope: an <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
/// <param name="Module">The module class that the attribute names, or <see langword="null"/> for a type that is not a named type.</param>
/// <param name="Name">The display name of the type that the attribute names.</param>
/// <param name="Target">The target of the attribute for the message of SGIOC104: the class, or the name of the assembly.</param>
/// <param name="FilePath">The path of the syntax tree of the attribute.</param>
/// <param name="Span">The span of the attribute.</param>
internal sealed record ImportDeclaration(NamedTypeRef? Scope, NamedTypeRef? Module, string Name, string Target, string FilePath, TextSpan Span);

/// <summary>What the <c>IocImportModuleAttribute</c>s of one target give.</summary>
/// <param name="Declarations">The imports.</param>
/// <param name="Diagnostics">SGIOC025.</param>
internal sealed record ImportDeclarationResult(ImmutableEquatableArray<ImportDeclaration> Declarations, ImmutableEquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>Reads <c>IocImportModuleAttribute</c> (Annotations.spec, "Modules and containers"; Semantics.spec, "Registration scope").</summary>
internal static class ImportReader
{
    /// <summary>The metadata name of <c>IocImportModuleAttribute</c>.</summary>
    public const string Attribute = "SourceGen.Ioc.IocImportModuleAttribute";

    /// <summary>Reads the imports of one target.</summary>
    /// <param name="context">The context of the attributes.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The imports, or SGIOC025 for a class that is neither a module nor a container.</returns>
    public static ImportDeclarationResult Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Compilation compilation = context.SemanticModel.Compilation;
        bool onPlainClass = DeclarationReader.IsPlainClass(context.TargetSymbol);
        NamedTypeRef? scope = DeclarationReader.ScopeOf(context.TargetSymbol, compilation);
        string target = context.TargetSymbol is INamedTypeSymbol type ? type.ToDisplayString() : compilation.AssemblyName ?? string.Empty;
        List<ImportDeclaration> declarations = [];
        List<DiagnosticInfo> diagnostics = [];
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is not { } syntax)
            {
                continue;
            }

            if(onPlainClass)
            {
                diagnostics.Add(DiagnosticInfo.Create(Descriptors.AttributeOnPlainClass.Id, syntax, "IocImportModule"));
                continue;
            }

            // A type that does not bind, also inside an array or a type argument, is an error of the compiler. A type that
            // is not a named type is not a module (SGIOC201)
            if(attribute.ConstructorArguments is [{ Value: ITypeSymbol module }] && !HasError(module))
            {
                NamedTypeRef? reference = module is INamedTypeSymbol ? TypeRefFactory.Create(module, compilation) as NamedTypeRef : null;
                declarations.Add(new ImportDeclaration(scope, reference, module.ToDisplayString(), target, syntax.SyntaxTree.FilePath, syntax.Span));
            }
        }

        return new(declarations.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray());
    }

    private static bool HasError(ITypeSymbol type) => type switch
    {
        { TypeKind: TypeKind.Error } => true,
        IArrayTypeSymbol array => HasError(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(HasError),
        _ => false,
    };
}
