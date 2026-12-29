using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>
/// Where a demand writes a key that another assembly cannot write: <c>SGIOC105</c> when the assembly has the module
/// output (Module.Output.spec, "Checks on the module side").
/// </summary>
/// <param name="Key">The key.</param>
/// <param name="Owner">The requested type, for the message.</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the attribute or of the key argument.</param>
internal sealed record KeySite(KeyRef Key, string Owner, string FilePath, TextSpan Span);

/// <summary>Where an <c>IocDiscoverAttribute</c> names its type: <c>SGIOC508</c> is reported there.</summary>
/// <param name="Demand">The demand of the attribute.</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the type argument.</param>
internal sealed record DiscoverSite(Demand Demand, string FilePath, TextSpan Span);

/// <summary>What the <c>IocDiscoverAttribute</c>s of one attribute target give.</summary>
/// <param name="Demands">The demands of the valid attributes.</param>
/// <param name="Diagnostics">The diagnostics of the invalid attributes.</param>
/// <param name="KeySites">The attributes of the demands whose key another assembly cannot write.</param>
/// <param name="Sites">The type argument of each valid attribute.</param>
internal sealed record DiscoverResult(ImmutableEquatableArray<Demand> Demands, ImmutableEquatableArray<DiagnosticInfo> Diagnostics, ImmutableEquatableArray<KeySite> KeySites, ImmutableEquatableArray<DiscoverSite> Sites);

/// <summary>
/// Reads <c>IocDiscoverAttribute</c> (Analysis.Model.spec, "Sources of demands"). The demand is not a dependency site:
/// only the attribute itself can have a diagnostic. It is not a registration either, so it has no registration scope: on
/// each allowed target it is a demand of the complete assembly, the same as a resolve call
/// (ADR IocRewrite/0026).
/// </summary>
internal static class DiscoverReader
{
    /// <summary>The metadata name of <c>IocDiscoverAttribute</c>.</summary>
    public const string Attribute = "SourceGen.Ioc.IocDiscoverAttribute";

    /// <summary>Reads each <c>IocDiscoverAttribute</c> on the assembly or on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The demands and the diagnostics.</returns>
    public static DiscoverResult Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Compilation compilation = context.SemanticModel.Compilation;
        List<Demand> demands = [];
        List<DiagnosticInfo> diagnostics = [];
        List<KeySite> keySites = [];
        List<DiscoverSite> sites = [];
        bool onPlainClass = DeclarationReader.IsPlainClass(context.TargetSymbol);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                diagnostics.Add(Create(Descriptors.AttributeOnPlainClass.Id, syntax, "IocDiscover"));
                continue;
            }

            // KeyedService.AnyKey asks for all keyed registrations of the type
            KeyResult key = KeyReader.Read(attribute, syntax, compilation, anyKeyNotAllowed: null);
            if(key.ErrorId is { } keyError)
            {
                diagnostics.Add(Create(keyError, key.ErrorNode, key.ErrorArguments ?? []));
                continue;
            }

            // The compiler already reports an error type
            if(attribute.ConstructorArguments is not [{ Value: ITypeSymbol type }] || type.TypeKind == TypeKind.Error)
            {
                continue;
            }

            // The attribute is an explicit setting: a type that can be a demand in no view is an error. The generated
            // code cannot name a file type, and the compile error in the generated file would not show the cause.
            // Another type that is not accessible (a private nested type) is an error that the compiler reports
            // (Constitution, "Diagnostic policy")
            SyntaxNode? typeSyntax = (SyntaxNode?)syntax?.ArgumentList?.Arguments.FirstOrDefault(static a => a.NameEquals is null)?.Expression ?? syntax;
            string? reason = ContainsPointer(type) || type.SpecialType == SpecialType.System_Void ? "it is a pointer or void"
                : !IsClosed(type) ? "it is an unbound generic type"
                : DeclarationReader.ContainsFileLocal(type) ? "it uses a file type"
                : TaskTypes.IsValueTask(type) ? "ValueTask is not supported"
                : type.IsValueType && !WrapperTypes.IsWrapper(type) ? "it is a value type"
                : null;
            if(reason is not null)
            {
                diagnostics.Add(Create(Descriptors.InvalidServiceType.Id, typeSyntax, type.ToDisplayString(), "IocDiscover", reason));
                continue;
            }

            if(TypeRefFactory.Create(type, compilation) is not { } typeRef)
            {
                continue;
            }

            if(WrapperRequest.Parse(typeRef) is null)
            {
                diagnostics.Add(Create(Descriptors.UnsupportedWrapper.Id, typeSyntax, Emit.TypeNames.Display(typeRef)));
                continue;
            }

            Demand demand = new(typeRef, key.Key, Explicit: true);
            demands.Add(demand);
            if(typeSyntax is not null)
            {
                sites.Add(new DiscoverSite(demand, typeSyntax.SyntaxTree.FilePath, typeSyntax.Span));
            }

            if(key.Key is { IsAccessible: false } inaccessible && syntax is not null)
            {
                keySites.Add(new KeySite(inaccessible, Emit.TypeNames.Display(typeRef), syntax.SyntaxTree.FilePath, syntax.Span));
            }
        }

        return new DiscoverResult(demands.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray(), keySites.ToImmutableEquatableArray(), sites.ToImmutableEquatableArray());
    }

    /// <summary>Whether a part of a type is a pointer or a function pointer.</summary>
    private static bool ContainsPointer(ITypeSymbol type) => type switch
    {
        IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
        IArrayTypeSymbol array => ContainsPointer(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsPointer),
        _ => false,
    };

    /// <summary>Whether a type has no type parameter and no unbound generic in any part.</summary>
    internal static bool IsClosed(ITypeSymbol type) => type switch
    {
        { TypeKind: TypeKind.Error } => false,
        IArrayTypeSymbol array => IsClosed(array.ElementType),
        INamedTypeSymbol named => !named.IsUnboundGenericType
            && named.TypeArguments.All(IsClosed)
            && (named.ContainingType is not { } outer || IsClosed(outer)),
        _ => false,
    };

    /// <summary>
    /// Whether the generated code can name each part of a type: a <c>file</c> type, and a <c>private</c> or
    /// <c>protected</c> nested type, have no name in the generated file.
    /// </summary>
    internal static bool IsNameable(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => IsNameable(array.ElementType),
        INamedTypeSymbol named => !named.IsFileLocal
            && named.DeclaredAccessibility is not (Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
            && named.TypeArguments.All(IsNameable)
            && (named.ContainingType is not { } outer || IsNameable(outer)),
        _ => true,
    };

    private static DiagnosticInfo Create(string id, SyntaxNode? node, params string[] arguments)
        => node is null ? DiagnosticInfo.Create(id, (Location?)null, arguments) : DiagnosticInfo.Create(id, node, arguments);
}
