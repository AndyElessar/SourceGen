using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Diagnostics;
using SourceGen.Ioc.Emit;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc;

/// <summary>
/// Generates the IoC container, the module output, and the service collection extension.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class IocSourceGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<DeclarationResult> register = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.RegisterAttribute,
                static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadRegister(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> registerFor = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.RegisterForAttribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadRegisterFor(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> registerBatch = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.RegisterBatchAttribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadRegisterBatch(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> factory = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.FactoryAttribute,
                // The other targets of AttributeTargets.Method are read too, so that SGIOC026 reports them
                static (node, _) => node is MethodDeclarationSyntax or OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax or DestructorDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax or LambdaExpressionSyntax,
                static (ctx, ct) => DeclarationReader.ReadFactory(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> factoryFor = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.FactoryForAttribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadFactoryFor(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> instance = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.InstanceAttribute,
                static (node, _) => node is VariableDeclaratorSyntax or PropertyDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadInstance(ctx, ct));

        IncrementalValuesProvider<DeclarationResult> instanceFor = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DeclarationReader.InstanceForAttribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DeclarationReader.ReadInstanceFor(ctx, ct));

        IncrementalValuesProvider<InjectMemberResult> injectMember = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                InjectMemberAttributeReader.Attribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => InjectMemberAttributeReader.Read(ctx, ct));

        IncrementalValuesProvider<DiscoverResult> discover = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DiscoverReader.Attribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => DiscoverReader.Read(ctx, ct));

        // The demands that are not dependency sites (Analysis.Model.spec, "Sources of demands"). They carry no position,
        // and they belong to the complete assembly: each view has them
        IncrementalValueProvider<ImmutableArray<Demand>> discovered = discover
            .SelectMany(static (r, _) => r.Demands)
            .Collect();

        // SGIOC508 (Analysis.Model.spec, "IocDiscoverAttribute that no output generates"): the positions of the attributes
        // join only in the last diagnostic step
        IncrementalValueProvider<ImmutableArray<DiscoverSite>> discoverSites = discover
            .SelectMany(static (r, _) => r.Sites)
            .Collect();

        // The resolve calls (Analysis.Model.spec, "Resolve calls"): the syntax filter does not use the semantic model
        IncrementalValuesProvider<ResolveCall> calls = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => ResolveCallReader.IsCandidate(node),
                static (ctx, ct) => ResolveCallReader.Read(ctx, ct))
            .Where(static c => c is not null)
            .Select(static (c, _) => c!.Value);

        // A call with a file type carries its position, and it is not a demand: it goes only to the diagnostics. A call
        // with a part outside the core service type that the generated code cannot name is not a demand either
        IncrementalValueProvider<ImmutableEquatableArray<Demand>> resolveCalls = calls
            .Where(static c => c.FileType is null && c.Hidden is null)
            .Select(static (c, _) => c.Demand)
            .WithTrackingName(TrackingNames.ResolveCalls)
            .Collect()
            .Select(static (all, _) => all.Distinct().ToImmutableEquatableArray());

        IncrementalValueProvider<ImmutableArray<ResolveCall>> fileTypeCalls = calls
            .Where(static c => c.FileType is not null)
            .Collect();

        // SGIOC507 (Analysis.Model.spec, "Resolve call that no output generates"): each view checks the calls with a part
        // that the generated code cannot name. The positions of the calls join only in the last diagnostic step
        IncrementalValueProvider<ImmutableEquatableArray<HiddenCall>> hiddenCalls = calls
            .Where(static c => c.Hidden is not null)
            .Select(static (c, _) => new HiddenCall(c.Demand, c.Hidden!))
            .Collect()
            .Select(static (all, _) => all
                .Distinct()
                .OrderBy(static h => h.Demand.Type.CanonicalString, StringComparer.Ordinal)
                .ThenBy(static h => KeyRef.CanonicalOf(h.Demand.Key), StringComparer.Ordinal)
                .ThenBy(static h => h.Hidden, StringComparer.Ordinal)
                .ToImmutableEquatableArray());

        IncrementalValueProvider<ImmutableArray<ResolveCallSite>> callSites = calls
            .Where(static c => c.Site is not null)
            .Select(static (c, _) => c.Site!)
            .Collect();

        // In a stable order, so that a call or an attribute that moves to another file changes nothing
        IncrementalValueProvider<ImmutableEquatableArray<Demand>> assemblyDemands = discovered
            .Combine(resolveCalls)
            .Select(static (input, _) => Definitions.OrderDemands(input.Left.Concat(input.Right)));

        // The import stage (Module.Output.spec, "Read sequence"). It reads the module info on the referenced assemblies, so
        // it runs again for each change of the compilation. Its result is a value, so the later stages stay cached
        IncrementalValuesProvider<ImportDeclarationResult> importAttributes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ImportReader.Attribute,
                static (node, _) => node is CompilationUnitSyntax or ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, ct) => ImportReader.Read(ctx, ct));

        IncrementalValueProvider<ImportResult> imports = importAttributes
            .SelectMany(static (r, _) => r.Declarations)
            .Collect()
            .Combine(context.CompilationProvider)
            .Select(static (input, ct) => ModuleImporter.Read(input.Left, input.Right, ct))
            .WithTrackingName(TrackingNames.Imports);

        context.RegisterSourceOutput(
            importAttributes.SelectMany(static (r, _) => r.Diagnostics).Collect().Combine(imports.Select(static (r, _) => r.Diagnostics)).Combine(context.CompilationProvider),
            static (spc, input) => DiagnosticReporter.Report(spc, input.Right, input.Left.Left.Concat(input.Left.Right)));

        // The selection drops the positions. A failed import stops the outputs of its registration scope
        IncrementalValueProvider<ImmutableEquatableArray<ScopeImports>> importScopes = imports.Select(static (r, _) => r.Scopes);

        // All registration attributes give the same result
        IncrementalValuesProvider<DeclarationResult>[] readers = [register, registerFor, registerBatch, factory, factoryFor, instance, instanceFor];

        // The generation pipeline takes only the declarations. The sites and the diagnostics carry positions, and a
        // change of position alone must not run the analysis again (Diagnostics.spec, "Two pipelines"). The sites and
        // the diagnostics of IocInjectMemberAttribute join as one more result, with the checks that need the registrations.
        IncrementalValueProvider<ImmutableEquatableArray<DeclarationResult>> results = CollectAll(readers, static r => r)
            .Combine(discover.Select(static (r, _) => r.Diagnostics).Where(static d => d.Length > 0).Collect())
            .Select(static (input, _) => input.Right.IsEmpty
                ? input.Left
                : input.Left.Append(new DeclarationResult([], [], [], input.Right.SelectMany(static d => d).ToImmutableEquatableArray(), [])).ToImmutableEquatableArray())
            .Combine(injectMember.Collect())
            .Select(static (input, _) =>
            {
                ImmutableEquatableArray<DeclarationResult> declared = input.Left;
                ImmutableArray<InjectMemberResult> injected = input.Right;
                if(injected.IsEmpty)
                {
                    return declared;
                }

                IEnumerable<DiagnosticInfo> checks = InjectMemberAttributeReader.Diagnostics(
                    injected.SelectMany(static r => r.Sites),
                    declared.SelectMany(static r => r.RegisteredTypes.Select(t => (t, r.Scope))),
                    declared.SelectMany(static r => r.Declarations));
                DeclarationResult members = new(
                    [],
                    [],
                    injected.SelectMany(static r => r.ParameterSites).ToImmutableEquatableArray(),
                    injected.SelectMany(static r => r.Diagnostics).Concat(checks).ToImmutableEquatableArray(),
                    []);
                return declared.Append(members).ToImmutableEquatableArray();
            });

        // Each reader selects its declarations before the collection, so that a change of position alone stops there
        IncrementalValueProvider<ImmutableEquatableArray<RegistrationDeclaration>> declarations = CollectAll(
                readers,
                static r => r.Select(static (d, _) => d.Declarations).WithTrackingName(TrackingNames.Declarations))
            .Combine(injectMember.Select(static (r, _) => r.Declarations).WithTrackingName(TrackingNames.Declarations).Collect())
            .Select(static (input, ct) => InjectMemberAttributeReader.Apply(
                input.Left.SelectMany(static d => d).ToImmutableEquatableArray(),
                input.Right.SelectMany(static d => d),
                ct));

        // The assembly view has the declarations of the whole-assembly scope. The declarations on an ExplicitOnly
        // container are private to that container (Analysis.Model.spec, "Views")
        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> merged = declarations
            .Select(static (d, ct) => Definitions.Merge(d.Where(static x => x.Scope is null), ct));

        // An imported definition with the identity of a declaration of the same scope stops the outputs of the scope
        // (SGIOC205, Analysis.Model.spec, "Merging")
        IncrementalValueProvider<ImmutableEquatableArray<ScopeImports>> scopes = importScopes
            .Combine(declarations)
            .Select(static (input, _) => ModuleImporter.WithLocalDuplicates(input.Left, input.Right));

        context.RegisterSourceOutput(
            imports.Combine(declarations).Combine(context.CompilationProvider),
            static (spc, input) => DiagnosticReporter.Report(spc, input.Right, ModuleImporter.LocalDuplicates(input.Left.Left, input.Left.Right, input.Right.AssemblyName ?? string.Empty)));

        // The assembly view has the definitions and the demands of the modules that the assembly scope imports
        // (Analysis.Model.spec, "Views"). A failed import adds nothing: its outputs are not generated
        IncrementalValueProvider<ScopeImports?> assemblyImports = scopes
            .Select(static ScopeImports? (s, _) => s.FirstOrDefault(static x => x is { Scope: null, Failed: false }));

        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> assemblyView = merged
            .Combine(assemblyImports)
            .Select(static (input, _) => input.Right is { Definitions.Length: > 0 } imported ? Definitions.Order(input.Left.Concat(imported.Definitions)) : input.Left);

        IncrementalValueProvider<ImmutableEquatableArray<Demand>> viewDemands = assemblyDemands
            .Combine(assemblyImports)
            .Select(static (input, _) => input.Right is { Demands.Length: > 0 } imported ? Definitions.OrderDemands(input.Left.Concat(imported.Demands)) : input.Left);

        // The assembly view closes its open registrations from the dependencies of its concrete registrations
        // (Analysis.Model.spec, "Closing")
        // The check of generic constraints needs the symbols (Analysis.Model.spec, "Check of generic constraints"), so
        // closing reads the compilation, but only when an open registration has a constraint. Closing then runs again
        // for each change of the compilation. Its result is a value, so the later stages stay cached
        // An open registration or a generic decorator of an imported module has its constraints in its type parameters.
        // A view with an accept entry reads the compilation too: closing through it checks the constraints of each
        // generic type that has the hidden type in a type argument (Module.Output.spec, "Closing by the composition root")
        IncrementalValueProvider<Compilation?> constraintCompilation = declarations
            .Select(static (d, _) => d.Any(static x => x.HasConstraints))
            .Combine(scopes.Select(static (s, _) => s.Any(static x => x.Visitors.Length > 0 || x.Definitions.Any(static d => d.TypeParameters?.Any(static p => p.Constraints.Length > 0) == true || d.Decorators.Any(static y => y.HasConstraints)))))
            .Combine(context.CompilationProvider)
            .Select(static (input, _) => input.Left.Left || input.Left.Right ? input.Right : null);

        IncrementalValueProvider<string> assemblyName = context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? string.Empty);

        // The accept entries of the modules that the assembly scope imports (Module.Output.spec, "Closing by the composition root")
        IncrementalValueProvider<ImmutableEquatableArray<ImportedVisitor>> assemblyVisitors = assemblyImports
            .Select(static (s, _) => s?.Visitors ?? []);

        IncrementalValueProvider<ClosingResult> closing = assemblyView
            .Combine(viewDemands)
            .Combine(constraintCompilation.Combine(assemblyName).Combine(assemblyVisitors))
            .Select(static (input, ct) => Closing.Close(input.Left.Left, input.Left.Right, input.Right.Left.Left, conditionalTags: true, input.Right.Left.Right, input.Right.Right, ct));

        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> definitions = closing
            .Select(static (c, _) => c.Definitions)
            .WithTrackingName(TrackingNames.Analysis);

        // The definite check of the assembly view (Analysis.Model.spec, "Two levels of checks"), with the problems of closing
        IncrementalValueProvider<ImmutableEquatableArray<GraphProblem>> definiteProblems = closing
            .Select(static (c, ct) => c.Problems.Concat(DependencyGraph.DefiniteCheck(c.Definitions, ct)).ToImmutableEquatableArray());

        IncrementalValueProvider<ImmutableArray<ServiceCollectionExtensionDeclaration>> extensionAttributes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ServiceCollectionExtensionReader.Attribute,
                static (node, _) => node is CompilationUnitSyntax,
                static (ctx, _) => ServiceCollectionExtensionReader.ReadAttribute(ctx))
            .Collect();

        // SGIOC504 at a dependency site of an imported module is reported on the attribute (ServiceCollection.Output.spec, "Definite ambiguity")
        IncrementalValueProvider<ServiceCollectionExtensionDeclaration?> extensionSite = extensionAttributes
            .Select(static ServiceCollectionExtensionDeclaration? (all, _) => all.IsEmpty ? null : all[0]);

        IncrementalValueProvider<(ServiceCollectionExtensionSettings? Settings, DiagnosticInfo? Diagnostic)> settings = extensionAttributes
            .Combine(context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? string.Empty))
            .Combine(context.AnalyzerConfigOptionsProvider.Select(static (o, _) =>
                o.GlobalOptions.TryGetValue("build_property.RootNamespace", out string? value) ? value : null))
            .Select(static (input, _) => input.Left.Left.IsEmpty
                ? (null, null)
                : ServiceCollectionExtensionReader.Decide(input.Left.Left[0], input.Left.Right, input.Right));

        // SGIOC504, only in an assembly that generates the service collection extension (ServiceCollection.Output.spec,
        // "Definite ambiguity"). It is a Warning of its own list: it stops no output and the full check does not repeat it
        IncrementalValueProvider<ImmutableEquatableArray<GraphProblem>> definiteAmbiguities = definitions
            .Combine(settings.Select(static (s, _) => s.Settings?.Name))
            .Select(static (input, ct) => input.Right is { } name ? DependencyGraph.DefiniteAmbiguities(input.Left, $"Add{name}", ct) : []);

        context.RegisterSourceOutput(
            results.Combine(definiteProblems.Combine(definiteAmbiguities)).Combine(imports.Combine(extensionSite).Combine(context.CompilationProvider)),
            static (spc, input) =>
            {
                ImmutableEquatableArray<DeclarationResult> declared = input.Left.Left;
                Sites sites = new(ParameterSites(declared), ModuleSites(input.Right.Left.Left));
                // One site can belong to more than one declaration (one type with several keys): each diagnostic once
                IEnumerable<DiagnosticInfo> diagnostics = declared.SelectMany(static r => r.Diagnostics)
                    .Concat(Definitions.CheckMerge(declared.SelectMany(static r => r.Sites), declared.SelectMany(static r => r.Declarations)))
                    .Concat(DefiniteDiagnostics(input.Left.Right.Left, sites))
                    .Concat(AmbiguityDiagnostics(input.Left.Right.Right, sites, input.Right.Left.Right))
                    .Distinct();
                DiagnosticReporter.Report(spc, input.Right.Right, diagnostics);
            });

        context.RegisterSourceOutput(
            settings.Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                if(input.Left.Diagnostic is { } diagnostic)
                {
                    DiagnosticReporter.Report(spc, input.Right, [diagnostic]);
                }
            });

        // An Error of the definite check stops the service collection extension (ServiceCollection.Output.spec, "Checks"),
        // and so does a failed import of the assembly scope (Diagnostics.spec, "Import problems")
        IncrementalValueProvider<bool> definiteErrors = definiteProblems
            .Select(static (problems, _) => problems.Any(static p => !ContainerAnalysis.IsWarning(p.Id)))
            .Combine(scopes)
            .Select(static (input, _) => input.Left || input.Right.Any(static s => s is { Scope: null, Failed: true }));

        // A type argument that the assembly cannot write stops the service collection extension (SGIOC405,
        // ServiceCollection.Output.spec, "Checks"). Only a composition root reports it, on its attribute
        IncrementalValueProvider<ImmutableEquatableArray<UnwritableClosing>> unwritable = closing.Select(static (c, _) => c.Unwritable);

        context.RegisterSourceOutput(
            unwritable.Combine(extensionSite.Combine(settings.Select(static (s, _) => s.Settings is not null))).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                // An attribute with invalid settings generates nothing, and it reports only its own problem (as for SGIOC504)
                if(input.Left.Right is ({ } site, true))
                {
                    DiagnosticReporter.Report(spc, input.Right, input.Left.Left.Select(u => new DiagnosticInfo(Descriptors.UnwritableClosing.Id, [u.Registration, u.Argument, u.Reason], site.FilePath, site.Span)));
                }
            });

        // IEnumerable<T> and Task<T> of the compilation: each output makes types with them
        IncrementalValueProvider<TaskCollectionTypes?> taskCollectionTypes = context.CompilationProvider.Select(static (c, _) => TaskCollectionTypes.Create(c));
        context.RegisterSourceOutput(
            settings.Select(static (s, _) => s.Settings).Combine(definitions.Combine(viewDemands)).Combine(definiteErrors.Combine(unwritable)).Combine(taskCollectionTypes),
            static (spc, source) =>
            {
                ((var input, var problems), TaskCollectionTypes? taskCollections) = source;
                if(input.Left is { } extensionSettings && !problems.Left && problems.Right.Length == 0)
                {
                    ServiceCollectionExtensionModel model = new(extensionSettings, input.Right.Left, input.Right.Right, taskCollections);
                    spc.AddSource(ServiceCollectionExtensionEmitter.HintName(extensionSettings), ServiceCollectionExtensionEmitter.Generate(model));
                }
            });

        IncrementalValueProvider<bool> isModule = InitializeModule(context, definitions, merged, assemblyDemands, definiteErrors, scopes, results, discover, calls, taskCollectionTypes);
        (IncrementalValueProvider<ImmutableArray<OutputViewMatches>> containerViews, IncrementalValueProvider<ImmutableArray<OutputViewOutcomes>> containerOutcomes) = InitializeContainers(context, results, declarations, merged, assemblyView, definiteProblems, constraintCompilation, assemblyDemands, viewDemands, fileTypeCalls, hiddenCalls, scopes, imports, taskCollectionTypes, assemblyVisitors);

        // SGIOC506 (Analysis.Model.spec, "Open registration without a demand"). The assembly view is an output view when
        // the service collection extension has valid settings and the import of the assembly scope did not fail. An Error
        // of the dependency graph does not change this. The generator checks all output views together
        IncrementalValueProvider<OutputViewMatches?> extensionView = closing
            .Select(static (c, _) => c.Open)
            .Combine(settings.Select(static (s, _) => s.Settings is not null))
            .Combine(scopes.Select(static (s, _) => s.Any(static x => x is { Scope: null, Failed: true })))
            .Select(static OutputViewMatches? (input, _) => input.Left.Right && !input.Right ? new OutputViewMatches(null, input.Left.Left) : null);

        // SGIOC507 (Analysis.Model.spec, "Resolve call that no output generates"). The service collection extension has
        // the outcomes of its registrations and of the calls that no view generates. The containers follow by full name
        // Only the calls that no view generates read the compilation, so the outcomes of the registrations stay cached
        IncrementalValueProvider<string?> extensionName = settings
            .Select(static (s, _) => s.Settings?.Name)
            .Combine(scopes.Select(static (s, _) => s.Any(static x => x is { Scope: null, Failed: true })))
            .Select(static (input, _) => input.Right ? null : input.Left);

        // The skipped instance definitions of the assembly view: the declarations that gave no definition, and the
        // derived registrations that closing did not produce. An attribute that asks for one of them gets no SGIOC508
        IncrementalValueProvider<ImmutableEquatableArray<ErrorNode>> extensionErrorNodes = declarations
            .Combine(merged)
            .Combine(closing.Select(static (c, _) => c.ErrorNodes))
            .Select(static (input, _) => ErrorNodes(input.Left.Left.Where(static d => d.Scope is null), input.Left.Right).Concat(input.Right).ToImmutableEquatableArray());

        IncrementalValueProvider<ImmutableEquatableArray<DemandOutcome>> extensionRegistrations = extensionName
            .Combine(definitions.Combine(viewDemands))
            .Combine(extensionErrorNodes)
            .Select(static (input, _) => input.Left.Left is null ? [] : ServiceCollectionExtensionEmitter.Outcomes(input.Left.Right.Left, input.Left.Right.Right, input.Right));

        IncrementalValueProvider<ImmutableEquatableArray<DemandOutcome>> extensionNever = extensionName
            .Combine(assemblyView.Combine(viewDemands))
            .Combine(hiddenCalls.Combine(constraintCompilation))
            .Select(static (input, _) => input.Left.Left is null ? [] : DemandOutcomes.NeverGenerated(input.Left.Right.Left, input.Left.Right.Right, input.Right.Left, input.Right.Right));

        IncrementalValueProvider<OutputViewOutcomes?> extensionOutcomes = extensionName
            .Combine(extensionRegistrations.Combine(extensionNever))
            .Select(static OutputViewOutcomes? (input, _) => input.Left is { } name ? new OutputViewOutcomes($"Add{name}", [.. input.Right.Left, .. input.Right.Right]) : null);

        context.RegisterSourceOutput(
            callSites.Combine(extensionOutcomes).Combine(containerOutcomes.Combine(isModule)).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                var ((sites, extension), (containers, module)) = input.Left;
                if(!module && !sites.IsEmpty)
                {
                    List<OutputViewOutcomes> outputs = extension is null ? [] : [extension];
                    outputs.AddRange(containers.OrderBy(static c => c.Name, StringComparer.Ordinal));
                    DiagnosticReporter.Report(spc, input.Right, DemandOutcomes.Diagnostics(sites, outputs));
                }
            });

        // SGIOC508 (Analysis.Model.spec, "IocDiscoverAttribute that no output generates"), with the same output views
        context.RegisterSourceOutput(
            discoverSites.Combine(extensionOutcomes).Combine(containerOutcomes.Combine(isModule)).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                var ((sites, extension), (containers, module)) = input.Left;
                if(!module && !sites.IsEmpty)
                {
                    List<OutputViewOutcomes> outputs = extension is null ? [] : [extension];
                    outputs.AddRange(containers.OrderBy(static c => c.Name, StringComparer.Ordinal));
                    DiagnosticReporter.Report(spc, input.Right, DemandOutcomes.DiscoverDiagnostics(sites, outputs));
                }
            });

        context.RegisterSourceOutput(
            extensionView.Combine(containerViews).Combine(isModule.Combine(results)).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                var ((extension, containers), (module, declared)) = input.Left;
                if(!module)
                {
                    IEnumerable<OutputViewMatches> outputs = extension is null ? containers : containers.Prepend(extension);
                    DiagnosticReporter.Report(spc, input.Right, UnclosedDiagnostics(outputs, declared).Distinct());
                }
            });
    }

    /// <summary>
    /// The module output (Module.Output.spec): one module class at most in the assembly (SGIOC103), and an Error of the
    /// definite check stops it (Module.Output.spec, "Checks on the module side").
    /// </summary>
    private static IncrementalValueProvider<bool> InitializeModule(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> definitions,
        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> merged,
        IncrementalValueProvider<ImmutableEquatableArray<Demand>> demands,
        IncrementalValueProvider<bool> definiteErrors,
        IncrementalValueProvider<ImmutableEquatableArray<ScopeImports>> importScopes,
        IncrementalValueProvider<ImmutableEquatableArray<DeclarationResult>> results,
        IncrementalValuesProvider<DiscoverResult> discover,
        IncrementalValuesProvider<ResolveCall> calls,
        IncrementalValueProvider<TaskCollectionTypes?> taskCollectionTypes)
    {
        IncrementalValuesProvider<ModuleResult> modules = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ModuleReader.Attribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => ModuleReader.Read(ctx, ct));

        context.RegisterSourceOutput(
            modules.Collect().Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                IEnumerable<DiagnosticInfo> diagnostics = input.Left.SelectMany(static m => m.Diagnostics)
                    .Concat(ModuleReader.MultipleModules(input.Left, input.Right.AssemblyName ?? string.Empty));
                DiagnosticReporter.Report(spc, input.Right, diagnostics);
            });

        // The selection drops the positions, so a move of code does not build the module output again
        IncrementalValueProvider<ModuleModel?> module = modules
            .Select(static (m, _) => m.Module)
            .Collect()
            .Select(static (all, _) => all.Length == 1 ? all[0] : null);

        // The import list holds the module classes that the assembly scope imports (Module.Json.spec, "Root object")
        IncrementalValueProvider<ImmutableEquatableArray<NamedTypeRef>> moduleImports = importScopes
            .Select(static (scopes, _) => scopes.FirstOrDefault(static s => s.Scope is null)?.Imports ?? []);

        IncrementalValueProvider<ModulePlan?> built = module
            .Combine(definitions.Combine(demands))
            .Combine(merged.Combine(definiteErrors))
            .Combine(moduleImports.Combine(taskCollectionTypes))
            .Select(static (input, ct) => input.Left.Left.Left is { } valid && !input.Left.Right.Right
                ? ModuleBuilder.Build(valid, input.Left.Left.Right.Left, input.Left.Right.Left, input.Left.Left.Right.Right, input.Right.Left, input.Right.Right, ct)
                : null)
            .WithTrackingName(TrackingNames.Module);

        // The accept entries need the symbol of each hidden type (Module.Output.spec, "Accept entry"), so this step reads
        // the compilation, but only when the module has a hidden type. Its result is a value, so the output stays cached
        IncrementalValueProvider<Compilation?> hiddenCompilation = built
            .Select(static (p, _) => p is { HiddenTypes.Length: > 0 })
            .Combine(context.CompilationProvider)
            .Select(static (input, _) => input.Left ? input.Right : null);

        IncrementalValueProvider<ModulePlan?> plan = built
            .Combine(hiddenCompilation)
            .Select(static (input, _) => input.Left is { } valid ? ModuleBuilder.WithVisitors(valid, input.Right) : null);

        context.RegisterSourceOutput(plan, static (spc, plan) =>
        {
            if(plan is not null)
            {
                spc.AddSource(plan.Module.HintName, ModuleEmitter.Generate(plan));
            }
        });

        // SGIOC105, only in an assembly that has the module output. The positions come from the sites, so a move of code
        // does not run the analysis again
        IncrementalValueProvider<ImmutableEquatableArray<KeySite>> demandKeys = discover
            .SelectMany(static (r, _) => r.KeySites)
            .Collect()
            .Combine(calls.Where(static c => c.KeySite is not null).Select(static (c, _) => c.KeySite!).Collect())
            .Select(static (input, _) => input.Left.Concat(input.Right).ToImmutableEquatableArray());

        context.RegisterSourceOutput(
            module.Combine(merged).Combine(results.Combine(demandKeys)).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                if(input.Left.Left.Left is null)
                {
                    return;
                }

                ImmutableEquatableArray<DeclarationResult> declared = input.Left.Right.Left;
                DiagnosticReporter.Report(spc, input.Right, InaccessibleKeyDiagnostics(input.Left.Left.Right, declared, input.Left.Right.Right).Concat(InaccessibleConstraintDiagnostics(input.Left.Left.Right, declared)).Distinct());
            });

        // An importer can close the open registrations of a module, so SGIOC506 does not apply to it
        return modules.Collect().Select(static (all, _) => !all.IsEmpty);
    }

    /// <summary>
    /// SGIOC105 for each key of the module output that another assembly cannot write: at the registration attribute,
    /// at the dependency site, at <c>IocDiscoverAttribute</c>, or at the key argument of a resolve call.
    /// </summary>
    private static IEnumerable<DiagnosticInfo> InaccessibleKeyDiagnostics(ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<DeclarationResult> declared, ImmutableEquatableArray<KeySite> demandKeys)
    {
        (ClosedDefinition Definition, int Site, KeyRef Key)[] keys = [.. ModuleBuilder.InaccessibleKeys(definitions)];
        if(keys.Length == 0 && demandKeys.Length == 0)
        {
            yield break;
        }

        string id = Descriptors.InaccessibleModuleKey.Id;
        Dictionary<(DefinitionSource, SitePosition), ParameterSite> sites = ParameterSites(declared);
        MergeSite[] attributes = [.. declared.SelectMany(static r => r.Sites).Where(static s => s.Scope is null)];
        foreach((ClosedDefinition definition, int site, KeyRef key) in keys)
        {
            string display = KeyNames.Display(key);
            if(site < 0)
            {
                foreach(MergeSite attribute in attributes.Where(a => a.Source.Equals(definition.Source.Open) && Equals(a.Key, key)))
                {
                    yield return new DiagnosticInfo(id, [display, OwnerName(definition.Source.Open)], attribute.FilePath, attribute.Span);
                }

                continue;
            }

            // A site of a decorator is named with the decorator type
            SitePosition position = definition.SiteOf(site);
            string owner = position.Decorator is { } decorator ? UnboundName(decorator) : OwnerName(definition.Source.Open);
            if(sites.TryGetValue((definition.Source, position), out ParameterSite? parameter) || sites.TryGetValue((definition.Source.Open, position), out parameter))
            {
                yield return new DiagnosticInfo(id, [display, $"{owner}.{definition.Dependencies[site].Name}"], parameter.FilePath, parameter.Span);
            }
        }

        foreach(KeySite demand in demandKeys)
        {
            yield return new DiagnosticInfo(id, [KeyNames.Display(demand.Key), demand.Owner], demand.FilePath, demand.Span);
        }
    }

    /// <summary>
    /// SGIOC106 for each type constraint of an open registration or of a generic decorator of the assembly scope that
    /// another assembly cannot write, at each registration attribute of the instance definition.
    /// </summary>
    private static IEnumerable<DiagnosticInfo> InaccessibleConstraintDiagnostics(ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<DeclarationResult> declared)
    {
        (ClosedDefinition Definition, Decorator? Decorator, TypeRef Constraint)[] constraints = [.. ModuleBuilder.InaccessibleConstraints(definitions)];
        if(constraints.Length == 0)
        {
            yield break;
        }

        MergeSite[] attributes = [.. declared.SelectMany(static r => r.Sites).Where(static s => s.Scope is null)];
        foreach((ClosedDefinition definition, Decorator? decorator, TypeRef constraint) in constraints)
        {
            string display = TypeNames.Display(constraint, (decorator?.TypeParameters ?? definition.TypeParameters)!.Select(static p => p.Name).ToImmutableEquatableArray());
            string owner = decorator is null ? OwnerName(definition.Source) : UnboundName(decorator.Type);
            foreach(MergeSite attribute in attributes.Where(a => a.Source.Equals(definition.Source) && Equals(a.Key, definition.Key)))
            {
                yield return new DiagnosticInfo(Descriptors.InaccessibleModuleConstraint.Id, [display, owner], attribute.FilePath, attribute.Span);
            }
        }
    }

    /// <summary>The source in a message, with the C# names of its types: the implementation type, or the type and the member.</summary>
    private static string OwnerName(DefinitionSource source)
        => source.Kind == SourceKind.Implementation ? UnboundName(source.Type) : $"{UnboundName(source.Type)}.{source.Member}";

    // An unbound generic is written as in typeof, each level of nesting with its own arity: Mod.Outer<>.Inner<,>
    private static string UnboundName(NamedTypeRef type)
    {
        if(!type.IsUnboundGeneric)
        {
            return TypeNames.Display(type);
        }

        return string.Join(".", type.MetadataName.Split('+').Select(static part => part.IndexOf('`') is int tick and >= 0
            && int.TryParse(part[(tick + 1)..], out int arity)
                ? $"{part[..tick]}<{new string(',', arity - 1)}>"
                : part));
    }

    /// <summary>
    /// SGIOC506 for each open registration of the assembly that no demand matches in any output view that contains it,
    /// at each registration attribute that declares it (Analysis.Model.spec, "Open registration without a demand"). An
    /// open registration of an imported module has no registration attribute in this assembly.
    /// </summary>
    /// <param name="views">The output views.</param>
    /// <param name="declared">The results of the registration attributes, with their sites.</param>
    /// <returns>The diagnostics.</returns>
    private static IEnumerable<DiagnosticInfo> UnclosedDiagnostics(IEnumerable<OutputViewMatches> views, ImmutableEquatableArray<DeclarationResult> declared)
    {
        OutputViewMatches[] all = [.. views];
        HashSet<(NamedTypeRef?, DefinitionSource, KeyRef?)> matched = [.. all.SelectMany(static v => v.Open.Where(static o => o.Matched).Select(o => (v.Scope, o.Source, o.Key)))];
        HashSet<(NamedTypeRef?, DefinitionSource, KeyRef?)> unmatched = [.. all.SelectMany(static v => v.Open.Where(static o => !o.Matched).Select(o => (v.Scope, o.Source, o.Key))).Where(u => !matched.Contains(u))];
        if(unmatched.Count == 0)
        {
            yield break;
        }

        foreach(MergeSite site in declared.SelectMany(static r => r.Sites))
        {
            if(unmatched.Contains((site.Scope, site.Source, site.Key)))
            {
                yield return new DiagnosticInfo(Descriptors.OpenRegistrationWithoutDemand.Id, [KeyNames.OpenName(KeyNames.Definition(site.Source, site.Key))], site.FilePath, site.Span);
            }
        }
    }

    /// <summary>Collects the values of each provider and joins them in the order of <paramref name="providers"/>.</summary>
    /// <typeparam name="TValue">The value of each provider after <paramref name="select"/>.</typeparam>
    /// <param name="providers">The providers.</param>
    /// <param name="select">The step that each provider runs before its collection.</param>
    /// <returns>All values.</returns>
    private static IncrementalValueProvider<ImmutableEquatableArray<TValue>> CollectAll<TValue>(
        IncrementalValuesProvider<DeclarationResult>[] providers,
        Func<IncrementalValuesProvider<DeclarationResult>, IncrementalValuesProvider<TValue>> select)
        where TValue : IEquatable<TValue>
    {
        IncrementalValueProvider<ImmutableEquatableArray<TValue>> all = select(providers[0]).Collect()
            .Select(static (values, _) => values.ToImmutableEquatableArray());
        foreach(IncrementalValuesProvider<DeclarationResult> provider in providers.Skip(1))
        {
            all = all.Combine(select(provider).Collect())
                .Select(static (input, _) => input.Left.Concat(input.Right).ToImmutableEquatableArray());
        }

        return all;
    }

    /// <summary>
    /// The skipped instance definitions of one registration scope: a dependency on one of them, by the implementation
    /// type or by a known service type with the same key, is not a missing dependency.
    /// </summary>
    private static ImmutableEquatableArray<ErrorNode> ErrorNodes(IEnumerable<RegistrationDeclaration> declarations, ImmutableEquatableArray<ClosedDefinition> definitions)
    {
        HashSet<(DefinitionSource, KeyRef?)> generated = [.. definitions.Select(static d => (d.Source, d.Key))];
        return declarations
            .Where(d => !generated.Contains((d.Source, d.Key)))
            .SelectMany(static d => d.AllServiceTypes.Select(t => new ErrorNode(t, d.Key is { IsInvalid: true } ? ErrorNode.AnyKey : KeyRef.CanonicalOf(d.Key))))
            .Distinct()
            .OrderBy(static n => n.Type.CanonicalString, StringComparer.Ordinal)
            .ThenBy(static n => n.Key, StringComparer.Ordinal)
            .ToImmutableEquatableArray();
    }

    /// <summary>
    /// The site of each dependency site of the assembly scope, for the definite check. A site declared in source wins
    /// over the attribute of a declaration. The sites of an ExplicitOnly container are not included: its full check
    /// reports on the container class.
    /// </summary>
    private static Dictionary<(DefinitionSource, SitePosition), ParameterSite> ParameterSites(ImmutableEquatableArray<DeclarationResult> results)
    {
        Dictionary<(DefinitionSource, SitePosition), ParameterSite> sites = [];
        foreach(ParameterSite site in results.SelectMany(static r => r.ParameterSites)
            .Where(static s => s.Scope is null)
            .OrderBy(static s => s.InSource ? 0 : 1)
            .ThenBy(static s => s.FilePath, StringComparer.Ordinal)
            .ThenBy(static s => s.Span.Start))
        {
            if(!sites.ContainsKey((site.Source, site.Key)))
            {
                sites[(site.Source, site.Key)] = site;
            }
        }

        return sites;
    }

    /// <summary>The positions where the definite check reports: the dependency sites, and the attributes that bring the modules.</summary>
    /// <param name="Parameters">The dependency sites of this assembly.</param>
    /// <param name="Modules">The attribute that brings each module into the assembly scope.</param>
    private sealed record Sites(Dictionary<(DefinitionSource, SitePosition), ParameterSite> Parameters, Dictionary<NamedTypeRef, ImportSite> Modules);

    /// <summary>The first attribute of the assembly scope that brings each module, by file path and then by position.</summary>
    private static Dictionary<NamedTypeRef, ImportSite> ModuleSites(ImportResult imports)
    {
        Dictionary<NamedTypeRef, ImportSite> sites = [];
        foreach(ImportSite site in imports.Sites
            .Where(static s => s.Scope is null)
            .OrderBy(static s => s.FilePath, StringComparer.Ordinal)
            .ThenBy(static s => s.Span.Start))
        {
            if(!sites.ContainsKey(site.Module))
            {
                sites[site.Module] = site;
            }
        }

        return sites;
    }

    /// <summary>
    /// The problems of the definite check at their dependency sites. A dependency site from metadata is reported at the
    /// registration attribute, and a dependency site of an imported module at the <c>IocImportModuleAttribute</c> that
    /// brings the module (Analysis.Model.spec, "Two levels of checks"; Diagnostics.spec, "Location").
    /// </summary>
    private static IEnumerable<DiagnosticInfo> DefiniteDiagnostics(ImmutableEquatableArray<GraphProblem> problems, Sites sites)
        => Reported(problems, sites).Select(static r => new DiagnosticInfo(r.Problem.Id, r.Problem.Arguments, r.FilePath, r.Span));

    private static IEnumerable<(GraphProblem Problem, string FilePath, Microsoft.CodeAnalysis.Text.TextSpan Span)> Reported(ImmutableEquatableArray<GraphProblem> problems, Sites sites)
    {
        foreach(GraphProblem problem in problems)
        {
            // A site of an imported definition has the position of an entry parameter, which a site of this assembly
            // can also have: only the module decides where it is reported
            if(problem.Module is { } module)
            {
                // The module has checked the Warnings of its own sites. A registration of the importer can change the
                // target of the edge, so the full check of a container still reports them
                if(!ContainerAnalysis.IsWarning(problem.Id) && sites.Modules.TryGetValue(module, out ImportSite? imported))
                {
                    yield return (problem, imported.FilePath, imported.Span);
                }
            }

            else if(LocalSite(problem, sites) is { } site)
            {
                yield return (problem, site.FilePath, site.Span);
            }
        }
    }

    /// <summary>The dependency site of this assembly: the sites of a derived registration are the sites of its open registration.</summary>
    private static ParameterSite? LocalSite(GraphProblem problem, Sites sites)
        => sites.Parameters.TryGetValue((problem.Source, problem.Site), out ParameterSite? site)
            || sites.Parameters.TryGetValue((problem.Source.Open, problem.Site), out site)
            ? site
            : null;

    /// <summary>
    /// SGIOC504 at its dependency site, one diagnostic for each dependency. A site of an imported module is reported on
    /// <c>IocServiceCollectionExtensionsAttribute</c> (ServiceCollection.Output.spec, "Definite ambiguity").
    /// </summary>
    private static IEnumerable<DiagnosticInfo> AmbiguityDiagnostics(ImmutableEquatableArray<GraphProblem> problems, Sites sites, ServiceCollectionExtensionDeclaration? attribute)
    {
        foreach(GraphProblem problem in problems)
        {
            if(problem.Module is not null)
            {
                if(attribute is not null)
                {
                    yield return new DiagnosticInfo(problem.Id, problem.Arguments, attribute.FilePath, attribute.Span);
                }
            }
            else if(LocalSite(problem, sites) is { } site)
            {
                yield return new DiagnosticInfo(problem.Id, problem.Arguments, site.FilePath, site.Span);
            }
        }
    }

    /// <summary>Whether a read of an import of the registration scope failed (Diagnostics.spec, "Import problems").</summary>
    /// <param name="scopes">The imports of each registration scope.</param>
    /// <param name="scope">The <c>ExplicitOnly</c> container class, or <see langword="null"/> for the whole assembly.</param>
    /// <returns>Whether the outputs of the scope are not generated.</returns>
    private static bool ImportFailed(ImmutableEquatableArray<ScopeImports> scopes, NamedTypeRef? scope)
    {
        foreach(ScopeImports imports in scopes)
        {
            if(imports.Failed && Equals(imports.Scope, scope))
            {
                return true;
            }
        }

        return false;
    }

    private static (IncrementalValueProvider<ImmutableArray<OutputViewMatches>> Matches, IncrementalValueProvider<ImmutableArray<OutputViewOutcomes>> Outcomes) InitializeContainers(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ImmutableEquatableArray<DeclarationResult>> results,
        IncrementalValueProvider<ImmutableEquatableArray<RegistrationDeclaration>> declarations,
        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> merged,
        IncrementalValueProvider<ImmutableEquatableArray<ClosedDefinition>> assemblyView,
        IncrementalValueProvider<ImmutableEquatableArray<GraphProblem>> definiteProblems,
        IncrementalValueProvider<Compilation?> constraintCompilation,
        IncrementalValueProvider<ImmutableEquatableArray<Demand>> demands,
        IncrementalValueProvider<ImmutableEquatableArray<Demand>> viewDemands,
        IncrementalValueProvider<ImmutableArray<ResolveCall>> fileTypeCalls,
        IncrementalValueProvider<ImmutableEquatableArray<HiddenCall>> hiddenCalls,
        IncrementalValueProvider<ImmutableEquatableArray<ScopeImports>> importScopes,
        IncrementalValueProvider<ImportResult> imports,
        IncrementalValueProvider<TaskCollectionTypes?> taskCollectionTypes,
        IncrementalValueProvider<ImmutableEquatableArray<ImportedVisitor>> assemblyVisitors)
    {
        IncrementalValuesProvider<ContainerResult> containers = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ContainerReader.Attribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => ContainerReader.Read(ctx, ct));

        IncrementalValueProvider<ImmutableEquatableArray<ErrorNode>> errorNodes = declarations
            .Combine(merged)
            .Select(static (input, _) => ErrorNodes(input.Left.Where(static d => d.Scope is null), input.Right));

        // The view of each ExplicitOnly container that has a registration: only the declarations that are on it
        // The first step selects them, so that a change in the assembly scope does not merge them again
        IncrementalValueProvider<ImmutableEquatableArray<ContainerView>> explicitViews = declarations
            .Select(static (all, _) => all.Where(static d => d.Scope is not null).ToImmutableEquatableArray())
            .Select(static (onContainers, ct) => onContainers
                .GroupBy(static d => d.Scope!)
                .OrderBy(static g => g.Key.CanonicalString, StringComparer.Ordinal)
                .Select(g =>
                {
                    ImmutableEquatableArray<ClosedDefinition> scoped = Definitions.Merge(g, ct);
                    return new ContainerView(g.Key, scoped, ErrorNodes(g, scoped));
                })
                .ToImmutableEquatableArray())
            .WithTrackingName(TrackingNames.ScopedDefinitions);

        // The imports of each ExplicitOnly container. A failed one stops the container, so it is not used
        IncrementalValueProvider<ImmutableEquatableArray<ScopeImports>> explicitImports = importScopes
            .Select(static (scopes, _) => scopes.Where(static s => s is { Scope: not null, Failed: false }).ToImmutableEquatableArray());

        // A resolve call with a file type is an error when an open registration of a view closes it (Analysis.Model.spec,
        // "Sources of demands"). The views include the open registrations of their imported modules. It reads the
        // compilation only when such a call exists
        context.RegisterSourceOutput(
            fileTypeCalls.Combine(assemblyView.Combine(explicitViews.Combine(explicitImports))).Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                if(!input.Left.Left.IsEmpty)
                {
                    var (assembly, (explicitList, explicitImported)) = input.Left.Right;
                    IEnumerable<ClosedDefinition> definitions = assembly
                        .Concat(explicitList.SelectMany(static v => v.Definitions))
                        .Concat(explicitImported.SelectMany(static s => s.Definitions));
                    DiagnosticReporter.Report(spc, input.Right, ResolveCallReader.FileTypeDiagnostics(input.Left.Left, definitions, input.Right).Distinct());
                }
            });

        // The selection of the view is a step of its own, so that a change in another view stops there. An ordinary
        // container filters the assembly view by its IncludeTags before anything else (Analysis.Model.spec, "Tags").
        // Then the view closes its open registrations: the partial accessors of the container are demands too
        // A failed import stops the containers of its registration scope (Diagnostics.spec, "Import problems"). Such a
        // container has no full check either: the definitions of the module that it cannot read are missing
        IncrementalValuesProvider<(ContainerModel Container, ContainerView View, ImmutableEquatableArray<Demand> Demands, ImmutableEquatableArray<DemandOutcome> Never)> views = containers
            .Select(static (r, _) => r.Container)
            .Where(static c => c is not null)
            .Combine(importScopes)
            .Where(static pair => !ImportFailed(pair.Right, pair.Left!.ExplicitOnly ? pair.Left.Type : null))
            .Select(static (pair, _) => pair.Left)
            .Combine(assemblyView.Combine(errorNodes).Combine(explicitViews.Combine(explicitImports)))
            .Combine(demands.Combine(viewDemands))
            .Combine(constraintCompilation.Combine(hiddenCalls).Combine(assemblyVisitors))
            .Select(static (pair, ct) =>
            {
                var ((model, ((assembly, errors), (explicitList, explicitImported))), (local, assemblyDemands)) = pair.Left;
                ((Compilation? compilation, ImmutableEquatableArray<HiddenCall> hidden), ImmutableEquatableArray<ImportedVisitor> visitors) = pair.Right;
                ContainerModel container = model!;

                // The demands of the assembly belong to each view, also to an ExplicitOnly container. Each view has the
                // definitions and the demands of the modules that its registration scope imports (Analysis.Model.spec, "Views")
                ImmutableEquatableArray<Demand> discovered = assemblyDemands;
                ContainerView view;
                if(!container.ExplicitOnly)
                {
                    view = new ContainerView(container.Type, assembly.Where(d => d.IsIncludedBy(container.IncludeTags)).ToImmutableEquatableArray(), errors);
                }
                else
                {
                    view = explicitList.FirstOrDefault(v => v.Scope.Equals(container.Type)) ?? new ContainerView(container.Type, [], []);
                    discovered = local;
                    visitors = [];
                    if(explicitImported.FirstOrDefault(s => container.Type.Equals(s.Scope)) is { } imported)
                    {
                        view = view with { Definitions = Definitions.Order(view.Definitions.Concat(imported.Definitions)) };
                        discovered = Definitions.OrderDemands(local.Concat(imported.Demands));
                        visitors = imported.Visitors;
                    }
                }

                // SGIOC507: the calls that no view generates need the open registrations, so the view checks them before closing
                ImmutableEquatableArray<DemandOutcome> never = DemandOutcomes.NeverGenerated(view.Definitions, discovered, hidden, compilation);
                ClosingResult closed = Closing.Close(view.Definitions, container.Accessors.Select(static a => new Demand(a.Type, a.Key)).Concat(discovered), compilation, conditionalTags: false, container.Type.Assembly, visitors, ct);
                return (Container: container, View: view with { Definitions = closed.Definitions, ErrorNodes = view.ErrorNodes.Concat(closed.ErrorNodes).ToImmutableEquatableArray(), Problems = closed.Problems, Unwritable = closed.Unwritable, Open = closed.Open }, Demands: discovered, Never: never);
            })
            .WithTrackingName(TrackingNames.Views);

        IncrementalValuesProvider<ContainerAnalysisResult> analyses = views
            .Combine(taskCollectionTypes)
            .Select(static (pair, ct) => ContainerAnalysis.Analyze(pair.Left.Container, pair.Left.View.Definitions, pair.Left.View.ErrorNodes, pair.Left.View.ProblemList, pair.Left.View.Unwritable, pair.Left.Demands, pair.Left.Never, pair.Right, ct))
            .WithTrackingName(TrackingNames.Analysis);

        // Only the plan: an outcome of a resolve call (SGIOC507) does not change the generated code
        context.RegisterSourceOutput(analyses.Select(static (a, _) => a.Plan), static (spc, plan) =>
        {
            if(plan is not null)
            {
                spc.AddSource(plan.Container.HintName, ContainerEmitter.Generate(plan));
            }
        });

        // The full check reports on the identifier of the container class. The positions come from the sites, so a
        // move of code does not run the analysis again.
        context.RegisterSourceOutput(
            containers.Collect().Combine(analyses.Collect()).Combine(results.Combine(definiteProblems)).Combine(imports.Combine(context.CompilationProvider)),
            static (spc, input) =>
            {
                ImmutableArray<ContainerResult> containerResults = input.Left.Left.Left;
                Sites parameterSites = new(ParameterSites(input.Left.Right.Left), ModuleSites(input.Right.Left));
                HashSet<(string, DefinitionSource, SitePosition, ImmutableEquatableArray<string>)> reportedByDefiniteCheck = [.. Reported(input.Left.Right.Right, parameterSites)
                    .Select(static r => (r.Problem.Id, r.Problem.Source, r.Problem.Site, r.Problem.Arguments))];
                List<DiagnosticInfo> diagnostics = [.. containerResults.SelectMany(static r => r.Diagnostics)];
                Dictionary<NamedTypeRef, ContainerSite> sites = [];
                foreach(ContainerSite site in containerResults.Select(static r => r.Site).OfType<ContainerSite>())
                {
                    sites[site.Type] = site;
                }

                // The definitions of an ExplicitOnly container are not in the assembly view: its full check reports
                // all their problems (Analysis.Model.spec, "Two levels of checks")
                HashSet<NamedTypeRef> explicitOnly = [.. containerResults.Select(static r => r.Container).OfType<ContainerModel>().Where(static c => c.ExplicitOnly).Select(static c => c.Type)];

                foreach(ContainerAnalysisResult analysis in input.Left.Left.Right)
                {
                    if(!sites.TryGetValue(analysis.Type, out ContainerSite? site))
                    {
                        continue;
                    }

                    // The same diagnostic with the same message at the same edge, which the definite check reports, is not reported again.
                    // All problems of a container have the same location, so the same message from two sites is reported one time
                    HashSet<(string, ImmutableEquatableArray<string>)> reported = [];
                    diagnostics.AddRange(analysis.Problems
                        .Where(p => p.Source is null || explicitOnly.Contains(analysis.Type) || !reportedByDefiniteCheck.Contains((p.Id, p.Source, p.Site, p.Arguments)))
                        .Where(p => reported.Add((p.Id, p.Arguments)))
                        .Select(p => new DiagnosticInfo(p.Id, p.Arguments, site.FilePath, site.Span)));
                }

                DiagnosticReporter.Report(spc, input.Right.Right, diagnostics);
            });

        // The open registrations of each container view (Analysis.Model.spec, "Open registration without a demand"). The
        // view of an ordinary container has the registrations of the whole assembly
        return (
            views
                .Select(static (v, _) => new OutputViewMatches(v.Container.ExplicitOnly ? v.Container.Type : null, v.View.Open))
                .Collect(),
            analyses
                .Select(static (a, _) => new OutputViewOutcomes(TypeNames.Display(a.Type), a.Outcomes))
                .Collect());
    }
}
