using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The imported instance definitions in the views of the importer and the calls of their construction entries
/// (Module.Output.spec, "How the importer resolves types", "How the importer uses entries"; Container.Output.spec,
/// "Imported instance definitions"; Analysis.Model.spec, "Merging", "Two levels of checks").
/// </summary>
public class ImportedDefinitionTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Library = Usings + """
        namespace Lib;

        public interface IClock;
        public interface ILogger;
        public interface IWorker;
        public interface IReport;
        public interface IRepo;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = "utc")]
        public sealed class UtcClock : IClock;

        // Optional dependencies: a parameter with a default value, and a member that keeps its initializer
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IWorker)])]
        public sealed class Worker(IClock clock, ILogger? logger = null, int retries = 3) : IWorker
        {
            [IocInject] public IClock Backup { get; set; } = new Clock();
        }

        public sealed class Report : IReport;

        public static class Reports
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IReport Create(IClock clock) => new Report();

            [IocFactory(ServiceLifetime.Singleton, Key = "async")]
            public static Task<IReport> CreateAsync() => Task.FromResult<IReport>(new Report());

            [IocInstance(Key = "fixed")]
            public static readonly IClock Fixed = new Clock();
        }

        [IocRegister(ServiceLifetime.Singleton, Key = "loaded")]
        public sealed class LoadedReport
        {
            [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
        }

        // Depends on a service that the importer registers
        [IocRegister(ServiceLifetime.Singleton)]
        public sealed class Store(IRepo repo);

        [IocModule]
        public partial class LibModule;
        """;

    private const string SmallLibrary = Usings + """
        namespace Lib;

        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source, string name, bool generate = true, params MetadataReference[] references)
    {
        GeneratorRunOptions options = new() { AssemblyName = name, References = references };
        return generate
            ? SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, options)
            : SourceGeneratorTestHelper.CompileReference<FakeGenerator>(source, options);
    }

    private static string HandWritten(string ns, string name, string json) => $$"""
        #pragma warning disable SGIOCEXP001
        namespace {{ns}}
        {
            [SourceGen.Ioc.IocModule]
            public partial class {{name}};

            [SourceGen.Ioc.IocModuleInfo({{SymbolDisplay.FormatLiteral(json, quote: true)}})]
            public static class {{name}}__IocModuleInfo;
        }
        """;

    private static async Task<GeneratorTestResult> RunAsync(IEnumerable<MetadataReference> references, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = references });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    private static string Container(string members, bool fallback = false, string attributes = "") => Usings + $$"""
        namespace App
        {
            {{attributes}}
            [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
            public partial class AppContainer
            {
        {{members}}
            }
        }
        """;

    private const string AllServices = """
                public partial Lib.IClock Clock { get; }
                [IocInject(Key = "utc")] public partial Lib.IClock Utc { get; }
                public partial Lib.IWorker Worker { get; }
                public partial Lib.IReport Created { get; }
                [IocInject(Key = "async")] public partial Task<Lib.IReport> AsyncReport { get; }
                [IocInject(Key = "fixed")] public partial Lib.IClock Fixed { get; }
                [IocInject(Key = "loaded")] public partial Task<Lib.LoadedReport> Loaded { get; }
                public partial Lib.Store Store { get; }
        """;

    private const string LocalRepo = Usings + """
        namespace App
        {
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo)])]
            public sealed class Repo : Lib.IRepo;
        }
        """;

    [Test]
    public async Task Container_ImportedDefinitions_CreatedWithTheEntriesOfTheModule()
    {
        // A DLL reference (a command-line build) and a project reference (an IDE) give the same code
        ReferencedAssembly lib = Compile(Library, "Lib");
        string[] sources = [.. new[] { lib.Image, lib.CompilationReference }.Select(reference =>
        {
            GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Import, LocalRepo, Container(AllServices)], Options with { References = [reference] });
            return result.GetGeneratedSource(ContainerHint)!;
        })];

        GeneratorTestResult image = await RunAsync([lib.Image], Import, LocalRepo, Container(AllServices));
        await image.VerifyCompilableAsync();
        await Assert.That(sources[1]).IsEqualTo(sources[0]);
        await Verify(SnapshotHelper.MembersByPrefix(sources[0], [], "__Create_", "__CreateAsync_", "__Get_Worker_", "__Get_Reports_Fixed_"));
    }

    [Test]
    public async Task Container_OptionalDependencyOfAnImportedDefinition_FallbackProviderDecidesTheFlag()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, LocalRepo, Container("        public partial Lib.IWorker Worker { get; }", fallback: true));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        // ILogger has no registration: the flag is true only when the fallback provider gives a service. int too
        await Assert.That(source).Contains("object? o1 = c.__Fallback().GetService(typeof(global::Lib.ILogger));");
        await Assert.That(source).Contains("o1 is not null, o1 is global::Lib.ILogger v1 ? (global::Lib.ILogger)v1 : default(global::Lib.ILogger)!");
        await Assert.That(source).Contains("o2 is not null, o2 is global::System.Int32 v2 ? (global::System.Int32)v2 : default(global::System.Int32)!");
    }

    [Test]
    public async Task Container_OptionalDependencyWithoutCandidate_NotSupplied()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, LocalRepo, Container("        public partial Lib.IWorker Worker { get; }"));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source).Contains("false, default(global::Lib.ILogger)!, false, default(global::System.Int32)!, true, ");
    }

    [Test]
    public async Task SGIOC402_DependencyOfAnImportedDefinition_NamesTheModuleAndTheSite()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Container("        public partial Lib.Store Store { get; }").Replace("public partial class AppContainer", "public partial class {|SGIOC402:AppContainer|}"));

        await Assert.That(Message(result, "SGIOC402")).IsEqualTo("'Lib.Store [module Lib.LibModule] → repo' requires 'Lib.IRepo', which is not registered");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Container_LocalDefinitionDependsOnAnImportedService_Resolved()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");
        // Lib.Store depends on Lib.IRepo: the full check of the container covers each definition of its view

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            LocalRepo,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Singleton)]
                    public sealed class Consumer([IocInject(Key = "utc")] Lib.IClock utc, Lib.IClock clock);
                }
                """,
            Container("        public partial App.Consumer Consumer { get; }"));

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Container_ImportedDefinitionWithTags_FilteredByIncludeTags()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Tags = ["web"])]
            public sealed class WebClock : IClock;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Usings + """
                namespace App
                {
                    [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["web"])]
                    public partial class WebContainer
                    {
                        public partial Lib.IClock Clock { get; }
                    }

                    [IocContainer(IntegrateServiceProvider = false)]
                    public partial class {|SGIOC402:AppContainer|}
                    {
                        public partial Lib.IClock Clock { get; }
                    }
                }
                """);

        await Assert.That(result.GetGeneratedSource("App.WebContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Container_ExplicitOnlyContainer_HasTheDefinitionsOfItsOwnImports()
    {
        ReferencedAssembly lib = Compile(SmallLibrary, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + """
                namespace App
                {
                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [IocImportModule(typeof(Lib.LibModule))]
                    public partial class PrivateContainer
                    {
                        public partial Lib.IClock Clock { get; }
                    }

                    [IocContainer(IntegrateServiceProvider = false)]
                    public partial class {|SGIOC402:AppContainer|}
                    {
                        public partial Lib.IClock Clock { get; }
                    }
                }
                """);

        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains("global::Lib.LibModule.__IocModule.Create_Clock_");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Container_DemandOfAnImportedModule_ClosesAnOpenRegistrationOfTheImporter()
    {
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IHandler<Lib.Order>))]

            namespace Lib;

            public interface IHandler<T>;
            public sealed class Order;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHandler<>)])]
                    public sealed class Handler<T> : Lib.IHandler<T>;
                }
                """,
            Container(string.Empty));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Handler<global::Lib.Order>()");
    }

    [Test]
    public async Task Container_FuncWithArgumentsForAnImportedDefinition_MapsTheConstructorParametersOfTheEntry()
    {
        // The [ServiceKey] parameter is not in the dependencies of the module info: the entry supplies the key
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Transient, Key = "named")]
            public sealed class Named([ServiceKey] string key, IClock clock, string name);

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Container("""        [IocInject(Key = "named")] public partial Func<string, Lib.Named> Create { get; }"""));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("__IocModule.Create_Named_");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains(", a0);");
    }

    [Test]
    public async Task ModuleOutput_ModuleThatImportsAnotherModule_HasOnlyItsOwnDefinitions()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            LocalRepo,
            "namespace App { [SourceGen.Ioc.IocModule] public partial class AppModule; }");

        await result.VerifyCompilableAsync();
        INamedTypeSymbol carrier = result.OutputCompilation.GetTypeByMetadataName("App.AppModule__IocModuleInfo")!;
        AttributeData attribute = carrier.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfo info = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!).Info!;
        await Assert.That(string.Join(",", info.Definitions.Select(static d => ((NamedTypeRef)d.Id.Type).MetadataName))).IsEqualTo("App.Repo");
    }

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    [Test]
    public async Task ServiceCollectionExtension_ImportedDefinitions_CreatedWithTheEntriesOfTheModule()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension, LocalRepo);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Create_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_ImportedInstance_ReadOneTimeThroughTheEntry()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension, LocalRepo);

        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("AddKeyedSingleton<global::Lib.IClock>(services, \"fixed\", global::Lib.LibModule.__IocModule.Create_Reports_Fixed_");
    }

    [Test]
    public async Task ServiceCollectionExtension_DemandOfAnImportedModule_ClosesAnOpenRegistrationOfTheImporter()
    {
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IHandler<Lib.Order>))]

            namespace Lib;

            public interface IHandler<T>;
            public sealed class Order;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import + Extension,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHandler<>)])]
                    public sealed class Handler<T> : Lib.IHandler<T>;
                }
                """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("new global::App.Handler<global::Lib.Order>()");
    }

    [Test]
    public async Task ServiceCollectionExtension_FuncWithArgumentsForAnImportedDefinition_MapsTheConstructorParametersOfTheEntry()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Transient, Key = "named")]
            public sealed class Named([ServiceKey] string key, IClock clock, string name);

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import + Extension,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Transient)]
                    public sealed class Consumer([IocInject(Key = "named")] Func<string, Lib.Named> create);
                }
                """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).Contains("__IocModule.Create_Named_");
        await Assert.That(source).Contains(", a0);");
    }

    [Test]
    public async Task ServiceCollectionExtension_OptionalDependenciesOfAnImportedDefinition_EachKindHasItsFlag()
    {
        // A keyed dependency asks with its key; a nullable value type tests the underlying type. A collection, a wrapper
        // that the site creates, and IServiceProvider are always supplied. A Func supplies the parameter that it maps
        ReferencedAssembly lib = Compile(Usings + """
            using System.Collections.Generic;

            namespace Lib;

            public interface IClock;
            public interface IMissing;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IClock)], Key = 5)]
            public sealed class FiveClock : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Opt(
                [IocInject(Key = 5)] IClock? keyed = null,
                [IocInject(Key = "n")] int? keyedValue = 7,
                int? nullable = 4,
                IServiceProvider? sp = null,
                IEnumerable<IClock>? all = null,
                Lazy<IMissing>? lazy = null,
                Func<IClock>? func = null,
                IReadOnlyList<IClock>? list = null,
                string name = "x");

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class AsyncThing(IClock clock, string label = "d")
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import + Extension,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Transient)]
                    public sealed class Consumer(Func<string, Lib.Opt> make, Func<string, Task<Lib.AsyncThing>> makeAsync, Task<Lib.AsyncThing> thing);
                }
                """);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ExtensionHint)!, [], "__Create_Opt_", "__CreateWith_"));
    }

    [Test]
    public async Task SGIOC504_SiteOfAnImportedModule_ReportedOnTheServiceCollectionExtensionsAttribute()
    {
        ReferencedAssembly shared = Compile("namespace Shared; public interface ITool;", "Shared", generate: false);
        ReferencedAssembly a = Compile(Usings + """
            namespace A;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Holder(Shared.ITool tool);

            [IocModule]
            public partial class AModule;
            """, "A", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, shared.Image],
            "[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n[assembly: {|SGIOC504:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")|}]\n",
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(Shared.ITool)])]
                    public sealed class FirstTool : Shared.ITool;

                    [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(Shared.ITool)])]
                    public sealed class SecondTool : Shared.ITool;
                }
                """);

        await Assert.That(Message(result, "SGIOC504")).StartsWith("'A.Holder [module A.AModule] → tool'");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC205_ImporterRegistersTheSameDefinition_ReportedAndOutputsNotGenerated()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            "[assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))|}]\n",
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Clock), ServiceLifetime.Singleton)]\n",
            Container("        public partial Lib.IClock Clock { get; }"));

        await Assert.That(Message(result, "SGIOC205")).IsEqualTo("'Lib.Clock' is registered in both 'Lib' and 'TestAssembly'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC205_TwoModulesRegisterTheSameDefinition_ReportedOnTheFirstImport()
    {
        ReferencedAssembly shared = Compile("namespace Shared; public interface IClock; public sealed class Clock : IClock;", "Shared", generate: false);
        string Module(string name) => Usings + $$"""
            [assembly: IocRegisterFor(typeof(Shared.Clock), ServiceLifetime.Singleton)]

            namespace {{name}};

            [IocModule]
            public partial class {{name}}Module;
            """;
        ReferencedAssembly a = Compile(Module("A"), "A", true, shared.Image);
        ReferencedAssembly b = Compile(Module("B"), "B", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image, shared.Image],
            """
            [assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]
            [assembly: SourceGen.Ioc.IocImportModule(typeof(B.BModule))]
            """,
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC205")).IsEqualTo("'Shared.Clock' is registered in both 'A' and 'B'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC204_TypeOfADefinitionFromAnUnreferencedAssembly_Reported()
    {
        ReferencedAssembly a = Compile(HandWritten("A", "AModule", """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"X.Clock","assembly":"X"},"lifetime":"Singleton","entry":"Create_Clock"}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            "[assembly: {|SGIOC204:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC204")).IsEqualTo("Module 'A.AModule' needs 'X.Clock' from assembly 'X', which is not referenced");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Import_TypeOfTheBaseClassLibraryFromAnotherTargetFramework_EqualsTheTypeOfTheImporter()
    {
        // A module for netstandard2.0 writes System.String in the assembly netstandard. The importer finds the type
        // through the forwarder, so the key equals the key "utc" of this compilation
        ReferencedAssembly a = Compile(
            HandWritten("A", "AModule", """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Clock","assembly":"A"},"key":{"kind":"value","type":{"definition":"System.String","assembly":"netstandard"},"value":"utc"},"lifetime":"Singleton","serviceTypes":[{"definition":"A.IClock","assembly":"A"}],"entry":"Create_Clock"}]}""")
                + "\nnamespace A { public interface IClock; public sealed class Clock : IClock; }",
            "A",
            generate: false);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n", Container("""        [IocInject(Key = "utc")] public partial A.IClock Clock { get; }""")],
            Options with { References = [a.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::A.AModule.__IocModule.Create_Clock()");
    }

    [Test]
    public async Task SGIOC301_CycleThroughTwoModules_ReportedAtTheImportOfTheModuleOfTheFirstEdge()
    {
        // Neither module sees the cycle: each one has no candidate for its dependency
        ReferencedAssembly shared = Compile("namespace Shared; public interface IA; public interface IB;", "Shared", generate: false);
        ReferencedAssembly a = Compile(Usings + """
            namespace A;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Shared.IA)])]
            public sealed class ServiceA(Shared.IB b) : Shared.IA;

            [IocModule]
            public partial class AModule;
            """, "A", true, shared.Image);
        ReferencedAssembly b = Compile(Usings + """
            namespace B;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Shared.IB)])]
            public sealed class ServiceB(Shared.IA a) : Shared.IB;

            [IocModule]
            public partial class BModule;
            """, "B", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image, shared.Image],
            """
            [assembly: {|SGIOC301:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]
            [assembly: SourceGen.Ioc.IocImportModule(typeof(B.BModule))]
            """,
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC301")).Contains("A.ServiceA [module A.AModule]");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC502_SiteOfAnImportedModule_ReportedOnlyByTheFullCheck()
    {
        // The definite check does not report a Warning at a site of a module. The full check of a container does
        ReferencedAssembly shared = Compile("namespace Shared; public interface ITool;", "Shared", generate: false);
        ReferencedAssembly a = Compile(Usings + """
            namespace A;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder(Shared.ITool tool);

            [IocModule]
            public partial class AModule;
            """, "A", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, shared.Image],
            "[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n",
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(Shared.ITool)])]
                    public sealed class Tool : Shared.ITool;

                    [IocContainer(IntegrateServiceProvider = false)]
                    public partial class {|SGIOC502:AppContainer|};
                }
                """);

        await Assert.That(Message(result, "SGIOC502")).Contains("A.Holder [module A.AModule]");
    }

    [Test]
    public async Task SGIOC502_ImportedSiteAndLocalRegistrationOfTheSameTypeWithAnotherKey_DefiniteCheckReportsOnlyTheLocalOne()
    {
        // The site of the imported Holder has the same position as the constructor parameter of the local Holder with
        // the key "k". The problem of the imported site is not a problem of the local declaration
        ReferencedAssembly shared = Compile("namespace Shared; public interface ITool;", "Shared", generate: false);
        ReferencedAssembly a = Compile(Usings + """
            namespace A;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder(Shared.ITool tool);

            [IocModule]
            public partial class AModule;
            """, "A", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, shared.Image],
            "[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n",
            Usings + "[assembly: {|SGIOC502:IocRegisterFor(typeof(A.Holder), ServiceLifetime.Singleton, Key = \"k\")|}]\n",
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(Shared.ITool)])]
                    public sealed class Tool : Shared.ITool;
                }
                """);

        await Assert.That(Message(result, "SGIOC502")).Contains("'A.Holder (Key: \"k\")'");
    }

    [Test]
    public async Task SGIOC205_ExplicitOnlyContainerRegistersADefinitionOfItsImport_OnlyThatContainerNotGenerated()
    {
        ReferencedAssembly lib = Compile(SmallLibrary, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Usings + """
                namespace App
                {
                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [{|SGIOC205:IocImportModule(typeof(Lib.LibModule))|}]
                    [IocRegisterFor(typeof(Lib.Clock), ServiceLifetime.Singleton)]
                    public partial class PrivateContainer;
                }
                """,
            Container("        public partial Lib.IClock Clock { get; }"));

        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC301_CycleThroughAnIndirectImport_ReportedAtTheImportThatBringsTheModule()
    {
        // A imports B. The cycle goes through B and C, so the site of B is reported at the attribute that imports A
        ReferencedAssembly shared = Compile("namespace Shared; public interface IA; public interface IB;", "Shared", generate: false);
        ReferencedAssembly b = Compile(Usings + """
            namespace B;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Shared.IB)])]
            public sealed class ServiceB(Shared.IA a) : Shared.IB;

            [IocModule]
            public partial class BModule;
            """, "B", true, shared.Image);
        ReferencedAssembly a = Compile(Usings + """
            [assembly: IocImportModule(typeof(B.BModule))]

            namespace A;

            [IocModule]
            public partial class AModule;
            """, "A", true, shared.Image, b.Image);
        ReferencedAssembly c = Compile(Usings + """
            namespace C;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Shared.IA)])]
            public sealed class ServiceA(Shared.IB b) : Shared.IA;

            [IocModule]
            public partial class CModule;
            """, "C", true, shared.Image);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image, c.Image, shared.Image],
            """
            [assembly: {|SGIOC301:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]
            [assembly: SourceGen.Ioc.IocImportModule(typeof(C.CModule))]
            """,
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC301")).StartsWith("Circular dependency: B.ServiceB [module B.BModule]");
    }

    [Test]
    public async Task Import_KeysOfEachKind_EqualTheKeysOfTheImporter()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public enum Color { Red, Blue }

            public static class Keys
            {
                public const long Big = 1L << 40;
                public static readonly string Main = "main";
            }

            public interface IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Color.Blue)]
            public sealed class EnumClock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = 'c')]
            public sealed class CharClock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = true)]
            public sealed class BoolClock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = 1.5)]
            public sealed class DoubleClock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Keys.Big)]
            public sealed class LongClock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], KeyType = KeyType.Csharp, Key = nameof(Keys.Main))]
            public sealed class SymbolClock : IClock;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Container("""
                        [IocInject(Key = Lib.Color.Blue)] public partial Lib.IClock Enum { get; }
                        [IocInject(Key = 'c')] public partial Lib.IClock Char { get; }
                        [IocInject(Key = true)] public partial Lib.IClock Bool { get; }
                        [IocInject(Key = 1.5)] public partial Lib.IClock Double { get; }
                        [IocInject(Key = Lib.Keys.Big)] public partial Lib.IClock Long { get; }
                        [IocInject(KeyType = KeyType.Csharp, Key = nameof(Lib.Keys.Main))] public partial Lib.IClock Symbol { get; }
                """));

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Import_Deterministic()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, LocalRepo, Container(AllServices)], Options with { References = [lib.Image] });
    }
}
