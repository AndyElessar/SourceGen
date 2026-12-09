using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>The key specification of a dependency site, or the diagnostics that skip the declaration.</summary>
/// <param name="Mode">The key specification.</param>
/// <param name="Key">The key, for <see cref="SiteKeyMode.Specified"/>.</param>
/// <param name="Errors">The diagnostics. Not empty means that the site is invalid.</param>
internal readonly record struct SiteKey(SiteKeyMode Mode, KeyRef? Key, List<DiagnosticInfo> Errors);

/// <summary>
/// Reads the key of a dependency site from <c>[IocInject]</c>, <c>[FromKeyedServices]</c>, and <c>[ServiceKey]</c>
/// (Annotations.spec, "Key specification").
/// </summary>
internal static class SiteKeyReader
{
    private const string FromKeyedServices = "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute";
    private const string ServiceKey = "Microsoft.Extensions.DependencyInjection.ServiceKeyAttribute";

    /// <summary>The values of <c>ServiceKeyLookupMode</c>.</summary>
    private const int InheritKey = 0;
    private const int NullKey = 1;
    private const int ExplicitKey = 2;

    /// <summary>Reads the key of a parameter, a field, a property, or a partial accessor.</summary>
    /// <param name="attributes">The attributes of the site.</param>
    /// <param name="type">The requested type: only a collection or a dictionary can be asked for with <c>AnyKey</c>.</param>
    /// <param name="name">The name of the site, for SGIOC018.</param>
    /// <param name="fallbackLocation">
    /// Where a diagnostic goes when the attribute has no syntax: a site of a type from metadata is reported at the
    /// registration attribute (Diagnostics.spec, "Location").
    /// </param>
    /// <param name="compilation">The compilation.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The key specification.</returns>
    public static SiteKey Read(ImmutableArray<AttributeData> attributes, ITypeSymbol type, string name, SyntaxNode? fallbackLocation, Compilation compilation, CancellationToken cancellationToken)
    {
        AttributeData? inject = null;
        AttributeData? fromKeyed = null;
        AttributeData? serviceKey = null;
        foreach(AttributeData attribute in attributes)
        {
            switch(attribute.AttributeClass?.ToDisplayString())
            {
                case DeclarationReader.InjectAttribute:
                    inject = attribute;
                    break;
                case FromKeyedServices:
                    fromKeyed = attribute;
                    break;
                case ServiceKey:
                    serviceKey = attribute;
                    break;
            }
        }

        // Two key annotations on one position (SGIOC018). It is reported on [IocInject], or on [ServiceKey] without it
        List<DiagnosticInfo> errors = [];
        if((inject, fromKeyed, serviceKey) switch
        {
            ({ } i, { }, _) => (i, "[IocInject]", "[FromKeyedServices]"),
            ({ } i, null, { }) => (i, "[IocInject]", "[ServiceKey]"),
            (null, { }, { } s) => (s, "[FromKeyedServices]", "[ServiceKey]"),
            _ => ((AttributeData, string, string)?)null,
        } is var (at, first, second))
        {
            errors.Add(Create(Descriptors.InjectAndFromKeyedServices.Id, at, fallbackLocation, compilation, cancellationToken, name, first, second));
            return new SiteKey(SiteKeyMode.None, null, errors);
        }

        if(serviceKey is not null)
        {
            return new SiteKey(SiteKeyMode.ServiceKey, null, errors);
        }

        // [FromKeyedServices] without arguments is InheritKey, and with null it is no key. Its argument is always a value key
        if(fromKeyed is not null)
        {
            if(fromKeyed.ConstructorArguments is not [TypedConstant argument])
            {
                return new SiteKey(SiteKeyMode.Inherit, null, errors);
            }

            // SGIOC022 goes on the argument, as on the Key argument of [IocInject]
            SyntaxNode? syntax = SyntaxOf(fromKeyed, compilation, cancellationToken);
            SyntaxNode? location = (SyntaxNode?)(syntax as AttributeSyntax)?.ArgumentList?.Arguments.FirstOrDefault() ?? syntax;
            return FromResult(KeyReader.ReadValue(argument, location ?? fallbackLocation, compilation), fallbackLocation, errors);
        }

        if(inject is null)
        {
            return new SiteKey(SiteKeyMode.None, null, errors);
        }

        // KeyType is checked here too: with InheritKey or NullKey the key is not read
        AttributeSyntax? injectSyntax = SyntaxOf(inject, compilation, cancellationToken) as AttributeSyntax;
        if(KeyReader.UndefinedKeyType(inject, injectSyntax) is { } undefinedKeyType)
        {
            return FromResult(undefinedKeyType, fallbackLocation, errors);
        }

        int? lookupMode = null;
        bool hasKey = false;
        foreach(KeyValuePair<string, TypedConstant> argument in inject.NamedArguments)
        {
            switch(argument.Key)
            {
                case "LookupMode":
                    lookupMode = argument.Value.Value as int?;
                    break;
                case "Key":
                    hasKey = true;
                    break;
            }
        }

        if(lookupMode is { } mode and not (InheritKey or NullKey or ExplicitKey))
        {
            errors.Add(Create(Descriptors.UndefinedEnumValue.Id, inject, fallbackLocation, compilation, cancellationToken, mode.ToString(System.Globalization.CultureInfo.InvariantCulture), "ServiceKeyLookupMode"));
            return new SiteKey(SiteKeyMode.None, null, errors);
        }

        if(lookupMode is InheritKey or NullKey)
        {
            if(hasKey)
            {
                errors.Add(Create(Descriptors.LookupModeWithKey.Id, inject, fallbackLocation, compilation, cancellationToken, lookupMode == InheritKey ? "InheritKey" : "NullKey"));
                return new SiteKey(SiteKeyMode.None, null, errors);
            }

            return new SiteKey(lookupMode == InheritKey ? SiteKeyMode.Inherit : SiteKeyMode.None, null, errors);
        }

        string? anyKeyNotAllowed = WrapperTypes.IsCollectionOrDictionary(type) ? null : KeyReader.SingleService;
        return FromResult(KeyReader.Read(inject, injectSyntax, compilation, anyKeyNotAllowed), fallbackLocation, errors);
    }

    /// <summary>
    /// Whether <c>[IocInject]</c> on a constructor or a method sets <c>Key</c> or <c>LookupMode</c> (SGIOC019), or a
    /// <c>KeyType</c> that is not defined (SGIOC027).
    /// </summary>
    /// <param name="attributes">The attributes of the constructor or method.</param>
    /// <param name="kind">"constructor" or "method".</param>
    /// <param name="fallbackLocation">Where the diagnostic goes when the attribute has no syntax.</param>
    /// <param name="compilation">The compilation.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The diagnostic, or <see langword="null"/>.</returns>
    public static DiagnosticInfo? CheckMember(ImmutableArray<AttributeData> attributes, string kind, SyntaxNode? fallbackLocation, Compilation compilation, CancellationToken cancellationToken)
    {
        foreach(AttributeData attribute in attributes)
        {
            if(attribute.AttributeClass?.ToDisplayString() != DeclarationReader.InjectAttribute)
            {
                continue;
            }

            if(attribute.NamedArguments.Any(static a => a.Key is "Key" or "LookupMode"))
            {
                return Create(Descriptors.KeyOnConstructorOrMethod.Id, attribute, fallbackLocation, compilation, cancellationToken, kind);
            }

            // KeyType alone reads no key, but its value must still be defined (SGIOC027)
            if(KeyReader.UndefinedKeyType(attribute, null) is { ErrorArguments: { } arguments })
            {
                return Create(Descriptors.UndefinedEnumValue.Id, attribute, fallbackLocation, compilation, cancellationToken, arguments);
            }
        }

        return null;
    }

    /// <summary>The key specification of a key that <see cref="KeyReader"/> read.</summary>
    /// <param name="result">The key or its error.</param>
    /// <param name="fallbackLocation">Where the error goes when it has no node.</param>
    /// <param name="errors">Receives the error.</param>
    /// <returns>The key specification.</returns>
    public static SiteKey FromResult(KeyResult result, SyntaxNode? fallbackLocation, List<DiagnosticInfo> errors)
    {
        if(result.ErrorId is { } id)
        {
            SyntaxNode? location = result.ErrorNode ?? fallbackLocation;
            errors.Add(location is null ? DiagnosticInfo.Create(id, (Location?)null, result.ErrorArguments ?? []) : DiagnosticInfo.Create(id, location, result.ErrorArguments ?? []));
            return new SiteKey(SiteKeyMode.None, null, errors);
        }

        return new SiteKey(result.Key is null ? SiteKeyMode.None : SiteKeyMode.Specified, result.Key, errors);
    }

    /// <summary>
    /// The syntax of an attribute, only when it is in this compilation. A type of a project reference in an IDE also has
    /// syntax, but a position in a file of another assembly is not a position of this compilation, and its tree has no
    /// semantic model here. The site is then read as a site from metadata (Diagnostics.spec, "Location").
    /// </summary>
    private static SyntaxNode? SyntaxOf(AttributeData attribute, Compilation compilation, CancellationToken cancellationToken)
        => attribute.ApplicationSyntaxReference is { } reference && compilation.ContainsSyntaxTree(reference.SyntaxTree)
            ? reference.GetSyntax(cancellationToken)
            : null;

    private static DiagnosticInfo Create(string id, AttributeData attribute, SyntaxNode? fallbackLocation, Compilation compilation, CancellationToken cancellationToken, params string[] arguments)
        => (SyntaxOf(attribute, compilation, cancellationToken) ?? fallbackLocation) is { } node
            ? DiagnosticInfo.Create(id, node, arguments)
            : DiagnosticInfo.Create(id, (Location?)null, arguments);
}
