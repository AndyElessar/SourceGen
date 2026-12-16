using Microsoft.CodeAnalysis.Text;
using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>One resolve call.</summary>
/// <param name="Demand">The demand of the call.</param>
/// <param name="FileType">
/// Where the call names its type, when a part of the type is a <c>file</c> type. Such a call is not a demand: the
/// generated code cannot name the type. It is an error when an open registration matches it (SGIOC004).
/// </param>
/// <param name="KeySite">The key argument, when the call has a key that another assembly cannot write.</param>
/// <param name="Site">Where the call names its type, for <c>SGIOC507</c>. A call with a <c>file</c> type has none.</param>
/// <param name="Hidden">
/// The type that the generated code cannot name, when it is not a part of the core service type. Such a call is not a
/// demand: no registration names that type. <c>SGIOC507</c> reports it when a view has a candidate.
/// </param>
internal readonly record struct ResolveCall(Demand Demand, FileTypeSite? FileType = null, KeySite? KeySite = null, ResolveCallSite? Site = null, string? Hidden = null);

/// <summary>Where a resolve call names its type: the type argument, or the type in <c>typeof()</c>.</summary>
/// <param name="Demand">The type and the key of the call.</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the type.</param>
internal sealed record ResolveCallSite(Demand Demand, string FilePath, TextSpan Span);

/// <summary>The position of the type of a resolve call that uses a <c>file</c> type.</summary>
/// <param name="Display">The requested type, for the message.</param>
/// <param name="FilePath">The path of the syntax tree.</param>
/// <param name="Span">The span of the type.</param>
internal sealed record FileTypeSite(string Display, string FilePath, TextSpan Span);

/// <summary>
/// Reads the resolve calls in source as demands (Analysis.Model.spec, "Resolve calls"). A resolve call is not a
/// dependency site: it causes no diagnostic of the dependency graph. When a view has a candidate for it, but no output
/// generates it, the generator reports a Warning (SGIOC507, "Resolve call that no output generates").
/// </summary>
internal static class ResolveCallReader
{
    private const string GetServices = "GetServices";
    private const string GetKeyedService = "GetKeyedService";
    private const string GetRequiredKeyedService = "GetRequiredKeyedService";
    private const string GetKeyedServices = "GetKeyedServices";

    /// <summary>
    /// The syntax filter. It does not use the semantic model: the method name is one of the resolve methods, and the
    /// call has one type argument, or a first or second argument that is a <c>typeof()</c> expression. The second
    /// position is for the static form of an extension method: <c>GetRequiredService(sp, typeof(T))</c>.
    /// </summary>
    /// <param name="node">The syntax node.</param>
    /// <returns>Whether the node can be a resolve call.</returns>
    public static bool IsCandidate(SyntaxNode node)
        => node is InvocationExpressionSyntax invocation
            && NameOf(invocation) is { } name
            && name.Identifier.ValueText is "GetService" or "GetRequiredService" or GetServices or GetKeyedService or GetRequiredKeyedService or GetKeyedServices
            && (name is GenericNameSyntax generic
                ? generic.TypeArgumentList.Arguments.Count == 1
                : invocation.ArgumentList.Arguments is [{ Expression: TypeOfExpressionSyntax }, ..] or [_, { Expression: TypeOfExpressionSyntax }, ..]);

    /// <summary>Confirms a candidate with the semantic model and reads its demand.</summary>
    /// <param name="context">The context of the candidate.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The call, or <see langword="null"/> when it is outside discovery.</returns>
    public static ResolveCall? Read(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;
        SimpleNameSyntax name = NameOf(invocation)!;
        SemanticModel model = context.SemanticModel;
        Compilation compilation = model.Compilation;
        SymbolInfo symbol = model.GetSymbolInfo(invocation, cancellationToken);
        IMethodSymbol? method = symbol.Symbol as IMethodSymbol;
        bool isGeneric = name is GenericNameSyntax;
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

        // The strongly typed methods of a container are generated, so a call to them does not bind during analysis. The
        // type of the receiver then decides
        if(method is null && !IsContainer(ReceiverType(invocation, model, cancellationToken)))
        {
            // The static form of an extension method with a container as the provider does not bind either: the
            // container implements IServiceProvider in its generated part. The candidate with the shape of the call
            // gives the parameters
            method = StaticCandidate(symbol, isGeneric, arguments.Count);
            if(method is null
                || Argument(arguments, method.Parameters[0], "provider", 0) is not { } provider
                || !IsContainer(model.GetTypeInfo(provider, cancellationToken).Type))
            {
                return null;
            }
        }

        if(method is not null && !IsResolveMethod(method))
        {
            return null;
        }

        TypeSyntax? typeSyntax = name is GenericNameSyntax generic
            ? generic.TypeArgumentList.Arguments[0]
            : (Argument(arguments, method?.Parameters.FirstOrDefault(static p => p.Name == "serviceType"), "serviceType", 0) as TypeOfExpressionSyntax)?.Type;

        // The requested type must be a direct typeof() or a type argument, and a concrete closed type
        if(typeSyntax is null || model.GetTypeInfo(typeSyntax, cancellationToken).Type is not { } type || !DiscoverReader.IsClosed(type))
        {
            return null;
        }

        string methodName = name.Identifier.ValueText;
        KeyRef? key = null;
        SyntaxNode? keyNode = null;
        if(methodName is GetKeyedService or GetRequiredKeyedService or GetKeyedServices)
        {
            if(KeyArgument(arguments, method, isGeneric) is not { } keyExpression)
            {
                return null;
            }

            keyNode = keyExpression;

            // A constant that is null gives no key, another constant a specified key, and anything else all keyed. A
            // constant of a type that cannot be a value key also gives all keyed: a symbol key can be equal to it
            // The generated code writes a value key with its type, so a type that it cannot name also gives all keyed
            Optional<object?> constant = model.GetConstantValue(keyExpression, cancellationToken);
            if(!constant.HasValue || constant.Value is not null)
            {
                key = (constant is { HasValue: true, Value: { } value } && model.GetTypeInfo(keyExpression, cancellationToken).Type is { } keyType && DiscoverReader.IsNameable(keyType)
                        ? KeyReader.FromConstant(keyType, value, compilation)
                        : null)
                    ?? KeyReader.AnyKey(compilation);
                if(key is null)
                {
                    return null;
                }
            }
        }

        string requested = type.ToDisplayString();
        if(methodName is GetServices or GetKeyedServices)
        {
            type = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T).Construct(type);
        }

        if(TypeRefFactory.Create(type, compilation) is not { } typeRef)
        {
            return null;
        }

        // The generated code cannot name a file type, or a private or protected nested type (Analysis.Model.spec,
        // "Sources of demands"). Such a type must be a part of the core service type: only then a registration of the
        // core service type makes the generated code name it. In another part (the TKey of a dictionary, an argument
        // of a Func), no registration names it, and the call is outside discovery
        List<INamedTypeSymbol> hidden = [];
        CollectUnnameable(type, hidden);
        KeySite? keySite = key is { IsAccessible: false } && keyNode is not null
            ? new KeySite(key, Emit.TypeNames.Display(typeRef), keyNode.SyntaxTree.FilePath, keyNode.Span)
            : null;
        if(hidden.Count == 0)
        {
            Demand demand = new(typeRef, key);
            return new ResolveCall(demand, KeySite: keySite, Site: new ResolveCallSite(demand, typeSyntax.SyntaxTree.FilePath, typeSyntax.Span));
        }

        // A part outside the core service type: the call is outside discovery, and SGIOC507 can report it
        WrapperRequest? request = WrapperRequest.Parse(typeRef);
        foreach(INamedTypeSymbol part in hidden)
        {
            if(request is null || TypeRefFactory.Create(part, compilation) is not { } partRef || !Contains(request.Core, partRef))
            {
                Demand outside = new(typeRef, key);
                return new ResolveCall(outside, Site: new ResolveCallSite(outside, typeSyntax.SyntaxTree.FilePath, typeSyntax.Span), Hidden: part.ToDisplayString());
            }
        }

        if(hidden.Any(DeclarationReader.ContainsFileLocal))
        {
            return new ResolveCall(new Demand(typeRef, key), new FileTypeSite(requested, typeSyntax.SyntaxTree.FilePath, typeSyntax.Span));
        }

        Demand unnameable = new(typeRef, key, Unnameable: true);
        return new ResolveCall(unnameable, KeySite: keySite, Site: new ResolveCallSite(unnameable, typeSyntax.SyntaxTree.FilePath, typeSyntax.Span));
    }

    /// <summary>
    /// SGIOC004 for each resolve call with a <c>file</c> type that an open registration matches: without the
    /// <c>file</c> type the call closes that registration, and a compile error in the generated file would not show the
    /// cause. A call that matches no registration is ignored, as each demand without a registration is.
    /// </summary>
    /// <param name="calls">The resolve calls that use a <c>file</c> type.</param>
    /// <param name="definitions">
    /// The instance definitions after merging, before closing: of the assembly view, and of the view of each
    /// <c>ExplicitOnly</c> container, with the definitions of their imported modules.
    /// </param>
    /// <param name="compilation">The compilation, for the check of generic constraints.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<Diagnostics.DiagnosticInfo> FileTypeDiagnostics(IEnumerable<ResolveCall> calls, IEnumerable<ClosedDefinition> definitions, Compilation compilation)
    {
        ClosedDefinition[] open = [.. definitions.Where(static d => d.IsOpen)];
        ConstraintCheck constraints = new(compilation);
        foreach(ResolveCall call in calls)
        {
            if(call.FileType is not { } site || WrapperRequest.Parse(call.Demand.Type) is not { } request)
            {
                continue;
            }

            KeyRef? key = call.Demand.Key;
            // The same key mode as closing
            if(open.FirstOrDefault(d => Closing.KeyFits(d, request, key)
                && d.ServiceTypes.Any(pattern => Closes(d, pattern, request.Core, constraints))) is { } registration)
            {
                yield return new Diagnostics.DiagnosticInfo(
                    Diagnostics.Descriptors.InvalidServiceType.Id,
                    [site.Display, Emit.KeyNames.OpenName(Emit.KeyNames.Definition(registration)), "it uses a file type"],
                    site.FilePath,
                    site.Span);
            }
        }
    }

    /// <summary>Whether closing derives a registration from an open registration for a core service type: the pattern matches and the constraints fit.</summary>
    private static bool Closes(ClosedDefinition registration, TypeRef pattern, TypeRef core, ConstraintCheck constraints)
    {
        TypeRef?[] arguments = new TypeRef?[registration.TypeParameterCount];
        return Closing.Match(pattern, core, arguments) && constraints.Fits(registration, arguments!);
    }

    /// <summary>The outermost named types in <paramref name="type"/> that the generated code cannot name.</summary>
    private static void CollectUnnameable(ITypeSymbol type, List<INamedTypeSymbol> found)
    {
        switch(type)
        {
            case IArrayTypeSymbol array:
                CollectUnnameable(array.ElementType, found);
                break;
            case INamedTypeSymbol named when !IsOwnNameable(named):
                found.Add(named);
                break;
            case INamedTypeSymbol named:
                // Also the type arguments of the containing types: Box<Hidden>.Item
                for(INamedTypeSymbol? level = named; level is not null; level = level.ContainingType)
                {
                    foreach(ITypeSymbol argument in level.TypeArguments)
                    {
                        CollectUnnameable(argument, found);
                    }
                }

                break;
        }
    }

    /// <summary>Whether the generated code can name a type and its containing types, without a look at its type arguments.</summary>
    private static bool IsOwnNameable(INamedTypeSymbol type)
    {
        for(INamedTypeSymbol? level = type; level is not null; level = level.ContainingType)
        {
            if(level.IsFileLocal || level.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="part"/> occurs in <paramref name="type"/>.</summary>
    private static bool Contains(TypeRef type, TypeRef part) => type.Equals(part) || type switch
    {
        ArrayTypeRef array => Contains(array.Element, part),
        NamedTypeRef { Arguments: { } arguments } => arguments.Any(a => Contains(a, part)),
        _ => false,
    };

    /// <summary>The name of the invoked method, with or without a receiver.</summary>
    private static SimpleNameSyntax? NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name,
        MemberBindingExpressionSyntax binding => binding.Name,
        SimpleNameSyntax simple => simple,
        _ => null,
    };

    /// <summary>
    /// Whether a method is a resolve method: a member of the provider interfaces or of <c>IIocContainer</c>, an extension
    /// method of MS.DI, or a member of a container class.
    /// </summary>
    private static bool IsResolveMethod(IMethodSymbol method)
    {
        INamedTypeSymbol containing = (method.ReducedFrom ?? method).ContainingType;

        // The name first: this runs for each candidate call when the compilation changes
        return (containing.Name is "IServiceProvider" or "ISupportRequiredService" or "IKeyedServiceProvider" or "ServiceProviderServiceExtensions" or "ServiceProviderKeyedServiceExtensions" or "IIocContainer"
                && containing.ToDisplayString() is "System.IServiceProvider"
                    or "Microsoft.Extensions.DependencyInjection.ISupportRequiredService"
                    or "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider"
                    or "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions"
                    or "Microsoft.Extensions.DependencyInjection.ServiceProviderKeyedServiceExtensions"
                    or "SourceGen.Ioc.IIocContainer")
            || IsContainer(containing);
    }

    private static bool IsContainer(ITypeSymbol? type)
        => type is not null
            && type.GetAttributes().Any(static a => a.AttributeClass is { Name: "IocContainerAttribute" } c && c.ToDisplayString() == ContainerReader.Attribute);

    /// <summary>The type of the receiver of a call: the expression before the member, or the type that contains the call.</summary>
    private static ITypeSymbol? ReceiverType(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax access => model.GetTypeInfo(access.Expression, cancellationToken).Type,
        MemberBindingExpressionSyntax when invocation.Parent is ConditionalAccessExpressionSyntax conditional => model.GetTypeInfo(conditional.Expression, cancellationToken).Type,
        SimpleNameSyntax => model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken)?.ContainingType,
        _ => null,
    };

    /// <summary>
    /// For a call that does not bind: the extension method of MS.DI among the candidates that has the shape of the
    /// call, or <see langword="null"/>. Its first parameter is the provider.
    /// </summary>
    private static IMethodSymbol? StaticCandidate(SymbolInfo symbol, bool isGeneric, int argumentCount)
    {
        foreach(ISymbol candidate in symbol.CandidateSymbols)
        {
            if(candidate is IMethodSymbol { IsExtensionMethod: true, ReducedFrom: null, Parameters.Length: > 0 } method
                && method.IsGenericMethod == isGeneric
                && method.Parameters.Length == argumentCount
                && IsResolveMethod(method))
            {
                return method;
            }
        }

        return null;
    }

    /// <summary>
    /// The key argument: by the parameter of the method, or by position when the call does not bind (after the
    /// <c>typeof()</c> argument of the non-generic form).
    /// </summary>
    private static ExpressionSyntax? KeyArgument(SeparatedSyntaxList<ArgumentSyntax> arguments, IMethodSymbol? method, bool isGeneric)
    {
        IParameterSymbol? parameter = method?.Parameters.FirstOrDefault(static p => p.Name is "serviceKey" or "key");
        return method is not null && parameter is null ? null : Argument(arguments, parameter, "serviceKey", isGeneric ? 0 : 1);
    }

    /// <summary>
    /// The argument of a parameter: by its name, or by its position. The parameter of a bound method gives both. For a
    /// call that does not bind, the caller gives them. The static form of an extension method binds to the method that
    /// is not reduced, so the position counts the provider too.
    /// </summary>
    private static ExpressionSyntax? Argument(SeparatedSyntaxList<ArgumentSyntax> arguments, IParameterSymbol? parameter, string name, int position)
    {
        if(parameter is not null)
        {
            name = parameter.Name;
            position = parameter.Ordinal;
        }

        return (arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == name)
            ?? (position < arguments.Count && arguments[position].NameColon is null ? arguments[position] : null))?.Expression;
    }
}
