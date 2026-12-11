using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Parse;

/// <summary>
/// One member that <c>IocInjectMemberAttribute</c> adds to all instance definitions of an implementation type.
/// </summary>
/// <param name="Implementation">The implementation type.</param>
/// <param name="Member">
/// The member, or <see langword="null"/> when the attribute is invalid: all instance definitions of the type are then
/// skipped as error nodes (Diagnostics.spec, "Consequences").
/// </param>
/// <param name="Unsupported">
/// The member is a shape of a later slice (an asynchronous injection method) and has no diagnostic. The instance
/// definitions of the type are then left out, and not kept as error nodes: an error node needs an error, because the
/// outputs replace a dependency on it with an expression that throws.
/// </param>
internal sealed record InjectMemberDeclaration(NamedTypeRef Implementation, InjectedMember? Member, bool Unsupported = false, NamedTypeRef? Scope = null);

/// <summary>Where an <c>IocInjectMemberAttribute</c> is written, for the checks that need the registrations.</summary>
/// <param name="Implementation">The implementation type.</param>
/// <param name="NoRegistration">SGIOC021, reported when the type has no registration attribute.</param>
/// <param name="ServiceKeyWithoutKey">
/// SGIOC023, reported when the member has a required <c>[ServiceKey]</c> parameter and the type has a registration
/// without a key, or <see langword="null"/>.
/// </param>
/// <param name="Member">The member, or <see langword="null"/> when the attribute is invalid.</param>
/// <param name="Conflict">SGIOC024, reported when another attribute names the same member with other settings.</param>
internal sealed record InjectMemberSite(NamedTypeRef Implementation, DiagnosticInfo NoRegistration, DiagnosticInfo? ServiceKeyWithoutKey, InjectedMember? Member, DiagnosticInfo Conflict, NamedTypeRef? Scope = null);

/// <summary>
/// What the <c>IocInjectMemberAttribute</c>s of one attribute target give. The generation pipeline uses only
/// <see cref="Declarations"/>.
/// </summary>
/// <param name="Declarations">The members.</param>
/// <param name="Sites">The positions of the valid attributes.</param>
/// <param name="ParameterSites">The dependency sites of the members, all at the attribute.</param>
/// <param name="Diagnostics">The diagnostics of the invalid attributes.</param>
internal sealed record InjectMemberResult(
    ImmutableEquatableArray<InjectMemberDeclaration> Declarations,
    ImmutableEquatableArray<InjectMemberSite> Sites,
    ImmutableEquatableArray<ParameterSite> ParameterSites,
    ImmutableEquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>Reads <c>IocInjectMemberAttribute</c> (Annotations.spec, "Types that the user does not own").</summary>
internal static class InjectMemberAttributeReader
{
    /// <summary>The metadata name of <c>IocInjectMemberAttribute</c>.</summary>
    public const string Attribute = "SourceGen.Ioc.IocInjectMemberAttribute";

    /// <summary>Reads each <c>IocInjectMemberAttribute</c> on the assembly or on a class.</summary>
    /// <param name="context">The context of the attribute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The members, the sites, and the diagnostics.</returns>
    public static InjectMemberResult Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        Compilation compilation = context.SemanticModel.Compilation;
        List<InjectMemberDeclaration> declarations = [];
        List<InjectMemberSite> sites = [];
        List<ParameterSite> parameterSites = [];
        List<DiagnosticInfo> diagnostics = [];
        bool onPlainClass = DeclarationReader.IsPlainClass(context.TargetSymbol);

        // The attribute applies to the registrations of its own registration scope (Semantics.spec, "Registration scope")
        NamedTypeRef? scope = DeclarationReader.ScopeOf(context.TargetSymbol, compilation);
        foreach(AttributeData attribute in context.Attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeSyntax? syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
            if(onPlainClass)
            {
                Report(diagnostics, Descriptors.AttributeOnPlainClass.Id, syntax, "IocInjectMember");
                continue;
            }

            // The compiler already reports an error type. The model cannot represent the other shapes
            if(attribute.ConstructorArguments is not [{ Value: INamedTypeSymbol type }, { Value: string name }]
                || type.TypeKind == TypeKind.Error
                || TypeRefFactory.Create(type, compilation) is not NamedTypeRef implementation)
            {
                continue;
            }

            // An unbound generic names an open registration: its members are read from the definition of the type, so
            // their dependencies are written in terms of its type parameters (Annotations.spec, "Types that the user
            // does not own")
            if(type.IsUnboundGenericType)
            {
                type = type.OriginalDefinition;
            }

            string typeName = type.ToDisplayString();
            DiagnosticInfo noRegistration = Create(Descriptors.InjectMemberWithoutRegistration.Id, syntax, typeName);
            (InjectedMember? member, DiagnosticInfo? serviceKeyWithoutKey, string memberName) = ReadMember(type, implementation, name, attribute, syntax, compilation, diagnostics, out bool unsupported, cancellationToken);
            declarations.Add(new InjectMemberDeclaration(implementation, member, unsupported, scope));
            DiagnosticInfo conflict = Create(Descriptors.InjectMemberAlreadyMarked.Id, syntax, memberName, "another [IocInjectMember]");
            sites.Add(new InjectMemberSite(implementation, noRegistration, serviceKeyWithoutKey, member, conflict, scope));
            if(member is not null && syntax is not null)
            {
                for(int i = 0; i < member.Dependencies.Length; i++)
                {
                    parameterSites.Add(new ParameterSite(DefinitionSource.Of(implementation), new SitePosition(member.Depth, member.Index, i), true, syntax.SyntaxTree.FilePath, syntax.Span, scope));
                }
            }
        }

        return new InjectMemberResult(declarations.ToImmutableEquatableArray(), sites.ToImmutableEquatableArray(), parameterSites.ToImmutableEquatableArray(), diagnostics.ToImmutableEquatableArray());
    }

    /// <summary>
    /// Adds the members to the declarations of their implementation types. An invalid attribute makes each declaration
    /// of its type an error node. A member with a required <c>[ServiceKey]</c> parameter makes each declaration without a
    /// key an error node (SGIOC023, see <see cref="Diagnostics"/>). A member that the model cannot represent leaves each
    /// declaration of its type out.
    /// </summary>
    /// <param name="declarations">The registration declarations.</param>
    /// <param name="members">The members of all attributes.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The declarations with the members.</returns>
    public static ImmutableEquatableArray<RegistrationDeclaration> Apply(ImmutableEquatableArray<RegistrationDeclaration> declarations, IEnumerable<InjectMemberDeclaration> members, CancellationToken cancellationToken)
    {
        Dictionary<(NamedTypeRef, NamedTypeRef?), List<InjectedMember>?> byType = [];
        HashSet<(NamedTypeRef, NamedTypeRef?)> unsupported = [];
        foreach(InjectMemberDeclaration declaration in members)
        {
            (NamedTypeRef, NamedTypeRef?) target = (declaration.Implementation, declaration.Scope);
            if(declaration.Unsupported)
            {
                unsupported.Add(target);
                continue;
            }

            if(!byType.TryGetValue(target, out List<InjectedMember>? list))
            {
                byType[target] = list = [];
            }

            // An invalid attribute, or two settings of one member (SGIOC024), skips the type. The same setting twice counts once.
            InjectedMember? same = declaration.Member is { } member && list is not null ? list.Find(m => m.Depth == member.Depth && m.Index == member.Index) : null;
            if(list is null || declaration.Member is null || (same is not null && !same.Equals(declaration.Member)))
            {
                byType[target] = null;
            }
            else if(same is null)
            {
                list.Add(declaration.Member);
            }
        }

        if(byType.Count == 0 && unsupported.Count == 0)
        {
            return declarations;
        }

        List<RegistrationDeclaration> result = [];
        foreach(RegistrationDeclaration declaration in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (NamedTypeRef, NamedTypeRef?) type = (declaration.Source.Type, declaration.Scope);
            List<InjectedMember>? added = null;
            bool hasMembers = declaration.Source.Kind == SourceKind.Implementation && byType.TryGetValue(type, out added);
            bool isUnsupported = declaration.Source.Kind == SourceKind.Implementation && unsupported.Contains(type);
            if(declaration.IsError || (!hasMembers && !isUnsupported))
            {
                result.Add(declaration);
            }
            else if(hasMembers && (added is null || (declaration.Key is null && added.Any(RequiresServiceKey))))
            {
                result.Add(declaration with { ConstructorParameters = [], Members = [], IsError = true });
            }
            else if(!isUnsupported && !(declaration.DecoratorList.Length > 0 && added!.Any(static m => m.Kind == MemberKind.AsyncMethod)))
            {
                // The decorator chain of an asynchronous service comes in a later slice: until then the declaration is left out
                List<InjectedMember> all = [.. declaration.Members, .. added!];
                InjectedMembers.Sort(all);
                result.Add(declaration with { Members = all.ToImmutableEquatableArray() });
            }

            // Otherwise the declaration is left out, also when the type has valid members
        }

        return result.ToImmutableEquatableArray();
    }

    /// <summary>The checks that need all attributes: SGIOC021, SGIOC023, and SGIOC024 between two attributes.</summary>
    /// <param name="sites">The sites of the attributes.</param>
    /// <param name="registeredTypes">The types that a registration attribute of the assembly names, each with its registration scope.</param>
    /// <param name="declarations">The registration declarations of the assembly, also the invalid ones.</param>
    /// <returns>The diagnostics.</returns>
    public static IEnumerable<DiagnosticInfo> Diagnostics(IEnumerable<InjectMemberSite> sites, IEnumerable<(NamedTypeRef Type, NamedTypeRef? Scope)> registeredTypes, IEnumerable<RegistrationDeclaration> declarations)
    {
        HashSet<(NamedTypeRef, NamedTypeRef?)> registered = [.. registeredTypes];
        HashSet<(NamedTypeRef, NamedTypeRef?)> withoutKey = [.. declarations.Where(static d => d is { Key: null, Source.Kind: SourceKind.Implementation }).Select(static d => (d.Source.Type, d.Scope))];
        foreach(InjectMemberSite site in sites)
        {
            if(!registered.Contains((site.Implementation, site.Scope)))
            {
                yield return site.NoRegistration;
            }
            else if(withoutKey.Contains((site.Implementation, site.Scope)) && site.ServiceKeyWithoutKey is { } serviceKey)
            {
                yield return serviceKey;
            }
        }

        // Each attribute of a member that has more than one setting
        foreach(IGrouping<(NamedTypeRef, NamedTypeRef?, int, int), InjectMemberSite> group in sites
            .Where(static s => s.Member is not null)
            .GroupBy(static s => (s.Implementation, s.Scope, s.Member!.Depth, s.Member.Index)))
        {
            if(group.Select(static s => s.Member).Distinct().Skip(1).Any())
            {
                foreach(InjectMemberSite site in group)
                {
                    yield return site.Conflict;
                }
            }
        }
    }

    private static bool RequiresServiceKey(InjectedMember member)
        => member.Dependencies.Any(static d => d is { KeyMode: SiteKeyMode.ServiceKey, Optional: OptionalMode.Required });

    /// <summary>Finds and reads the member. An invalid one is reported, and the result is <see langword="null"/>.</summary>
    /// <returns>The member, SGIOC023 for it, and its name for a message.</returns>
    private static (InjectedMember? Member, DiagnosticInfo? ServiceKeyWithoutKey, string Name) ReadMember(
        INamedTypeSymbol type,
        NamedTypeRef implementation,
        string name,
        AttributeData attribute,
        AttributeSyntax? syntax,
        Compilation compilation,
        List<DiagnosticInfo> diagnostics,
        out bool unsupported,
        CancellationToken cancellationToken)
    {
        unsupported = false;

        // The argument "member": by name, or the second positional argument
        SeparatedSyntaxList<AttributeArgumentSyntax>? arguments = syntax?.ArgumentList?.Arguments;
        SyntaxNode? memberSyntax = (SyntaxNode?)(arguments?.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "member")
            ?? arguments?.Where(static a => a.NameEquals is null).ElementAtOrDefault(1))?.Expression ?? syntax;
        (ISymbol? found, int depth, int index, bool overloaded) = InjectedMemberReader.Lookup(type, name);
        if(overloaded)
        {
            Report(diagnostics, Descriptors.NameofOverloaded.Id, memberSyntax, $"{type.ToDisplayString()}.{name}");
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        if(found is null)
        {
            Report(diagnostics, Descriptors.NameofTargetNotFound.Id, memberSyntax, "Member", $"a field, property, or method of '{type.ToDisplayString()}'");
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        string memberName = $"{found.ContainingType.ToDisplayString()}.{found.Name}";
        if(InjectedMemberReader.InjectOwner(found) is not null)
        {
            Report(diagnostics, Descriptors.InjectMemberAlreadyMarked.Id, syntax, memberName, "[IocInject]");
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        bool hasKey = attribute.NamedArguments.Any(static a => a is { Key: "Key", Value.IsNull: false });
        if(found is IMethodSymbol && hasKey)
        {
            Report(diagnostics, Descriptors.InjectMemberKeyOnMethod.Id, syntax, memberName);
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        // A method reads no key, but KeyType must still be a defined value (SGIOC027)
        if(found is IMethodSymbol && KeyReader.UndefinedKeyType(attribute, syntax) is { ErrorId: { } undefinedId } undefinedKeyType)
        {
            Report(diagnostics, undefinedId, undefinedKeyType.ErrorNode ?? syntax, undefinedKeyType.ErrorArguments ?? []);
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        InjectedMembers read = InjectedMemberReader.ReadNamed(
            found,
            depth,
            index,
            memberType => SiteKeyReader.FromResult(
                KeyReader.Read(attribute, syntax, compilation, WrapperTypes.IsCollectionOrDictionary(memberType) ? null : KeyReader.SingleService),
                syntax,
                []),
            syntax,
            compilation,
            cancellationToken);
        if(read.Errors.Count > 0 || read.Unsupported)
        {
            // A member with a type that the model cannot represent skips its types without a diagnostic
            unsupported = read.Errors.Count == 0;
            diagnostics.AddRange(read.Errors);
            return (null, null, $"{type.ToDisplayString()}.{name}");
        }

        InjectedMember member = read.Members[0];
        DiagnosticInfo? serviceKeyWithoutKey = RequiresServiceKey(member)
            ? Create(Descriptors.ServiceKeyWithoutKey.Id, syntax, member.Dependencies.First(static d => d is { KeyMode: SiteKeyMode.ServiceKey, Optional: OptionalMode.Required }).Name, KeyNames.Definition(DefinitionSource.Of(implementation), null))
            : null;
        return (member, serviceKeyWithoutKey, memberName);
    }

    private static void Report(List<DiagnosticInfo> diagnostics, string id, SyntaxNode? node, params string[] arguments)
        => diagnostics.Add(Create(id, node, arguments));

    private static DiagnosticInfo Create(string id, SyntaxNode? node, params string[] arguments)
        => node is null ? DiagnosticInfo.Create(id, (Location?)null, arguments) : DiagnosticInfo.Create(id, node, arguments);
}
