using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The decorators of imported instance definitions: the mapping from <c>chains</c> and the calls of the decorator
/// entries (Module.Output.spec, "Decorator entry", "How the importer uses entries"; Module.Json.spec, "Decorators";
/// Container.Output.spec, "Imported instance definitions"; ServiceCollection.Output.spec, "Decorator chain").
/// </summary>
public class ImportedDecoratorTests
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
        public interface IRepo;
        public interface IReader;
        public interface IHandler;
        public interface IStore;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // Two layers on IRepo only. The outer one gets the key, the inner one has an optional dependency and is disposable
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo), typeof(IReader)], Key = "main", Decorators = [typeof(KeyedRepo), typeof(LoggingRepo)])]
        public sealed class Repo : IRepo, IReader;

        public sealed class KeyedRepo([ServiceKey] string key, IRepo inner) : IRepo;

        public sealed class LoggingRepo(IRepo inner, IClock clock, ILogger? logger = null) : IRepo, IDisposable
        {
            public void Dispose()
            {
            }
        }

        // A synchronous instance with an asynchronous decorator
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IHandler)], Decorators = [typeof(InitHandler)])]
        public sealed class Handler : IHandler;

        // Optional dependencies of an asynchronous layer: one without a candidate, one with a candidate
        public sealed class InitHandler(IHandler inner, ILogger? logger = null, IClock? backup = null) : IHandler
        {
            [IocInject] public Task InitAsync(IClock clock) => Task.CompletedTask;
        }

        // The inner parameter has a default value: the importer always supplies it. The definition has no key, so the
        // optional [ServiceKey] parameter is not supplied
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IStore)], Decorators = [typeof(CachedStore)])]
        public sealed class Store : IStore;

        public sealed class CachedStore(IStore? inner = null, [ServiceKey] string? key = null) : IStore;

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string AllServices = """
                [IocInject(Key = "main")] public partial Lib.IRepo Repo { get; }
                [IocInject(Key = "main")] public partial Lib.IReader Reader { get; }
                public partial Task<Lib.IHandler> Handler { get; }
                public partial Lib.IStore Store { get; }
        """;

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

    private static string Container(string members, bool fallback = false) => Usings + $$"""
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
            public partial class AppContainer
            {
        {{members}}
            }
        }
        """;

    [Test]
    public async Task Container_ImportedDecorators_CalledThroughTheDecoratorEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(AllServices));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        // The decorators apply only to the service types of their chains
        await Assert.That(source).DoesNotContain("__Layer0_Repo_IReader");
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Layer", "__CreateChain_", "__Chain_"));
    }

    [Test]
    public async Task Container_OptionalDependencyOfAnImportedDecorator_FallbackProviderDecidesTheFlag()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(AllServices, fallback: true));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        // A synchronous layer asks inline. An asynchronous layer asks before the first await and passes the result as object
        await Assert.That(source).Contains("object? o2 = c.__Fallback().GetService(typeof(global::Lib.ILogger));");
        await Assert.That(source).Contains("o2 is not null, o2 is global::Lib.ILogger v2 ? (global::Lib.ILogger)v2 : default(global::Lib.ILogger)!");
        await Assert.That(source).Contains("d1 = c.__Fallback().GetService(typeof(global::Lib.ILogger));");
        await Assert.That(source).Contains("(inner, d1 is not null, d1 is global::Lib.ILogger v1 ? (global::Lib.ILogger)v1 : default(global::Lib.ILogger)!, true, d2, d3)");
    }

    [Test]
    public async Task ServiceCollectionExtension_ImportedDecorators_CalledThroughTheDecoratorEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        // The synchronous entry of Handler gives a completed task: only its decorator is asynchronous
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Layer", "__Chain_", "__Create_Handler_"));
    }

    [Test]
    public async Task ImportedDecorators_AsynchronousInstanceWithASynchronousLayer_Compile()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IClock;
            public interface ILogger;
            public interface ISession;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISession)], Decorators = [typeof(TracedSession)])]
            public sealed class Session : ISession
            {
                [IocInject] public Task OpenAsync(IClock clock) => Task.CompletedTask;
            }

            public sealed class TracedSession(ISession inner, ILogger? logger = null) : ISession;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension, Container("        public partial Task<Lib.ISession> Session { get; }", fallback: true));

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task ServiceCollectionExtension_ImportedTransientChainForAFuncWithArguments_FillsAnEmptyHolder()
    {
        // The middle layer is disposable, so the chain has a holder. A Func with arguments builds the chain itself
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IClock;
            public interface ILogger;
            public interface IJob;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)], Decorators = [typeof(TimedJob), typeof(LoggedJob)])]
            public sealed class Job(string name) : IJob;

            public sealed class TimedJob(IJob inner, IClock clock) : IJob;

            public sealed class LoggedJob(IJob inner, ILogger? logger = null) : IJob, IDisposable
            {
                public void Dispose()
                {
                }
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
                    public sealed class Consumer(Func<string, Lib.IJob> job);
                }
                """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("Deferred<global::Lib.IJob>()");
    }

    [Test]
    public async Task SGIOC402_DependencyOfAnImportedDecorator_NamesTheModule()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IRepo;
            public interface IAudit;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)], Decorators = [typeof(AuditRepo)])]
            public sealed class Repo : IRepo;

            public sealed class AuditRepo(IRepo inner, IAudit audit) : IRepo;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import,
            Container("        public partial Lib.IRepo Repo { get; }").Replace("public partial class AppContainer", "public partial class {|SGIOC402:AppContainer|}"));

        await Assert.That(Message(result, "SGIOC402")).Contains("[module Lib.LibModule]");
        await Assert.That(Message(result, "SGIOC402")).Contains("'Lib.IAudit'");
    }

    [Test]
    public async Task SGIOC205_ImporterRegistersADecoratedDefinitionOfTheModule_Reported()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            "[assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))|}]\n",
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Handler), ServiceLifetime.Transient)]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC205")).IsEqualTo("'Lib.Handler' is registered in both 'Lib' and 'TestAssembly'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Import_ChainOfTheImplementationTypeItself_Ignored()
    {
        // serviceTypes of an implementation does not hold the implementation type itself. A hand-written module info can
        // still name it: a decorator never applies to the implementation type itself
        ReferencedAssembly a = Compile(
            HandWritten("A", "AModule", """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Repo","assembly":"A"},"lifetime":"Singleton","serviceTypes":[{"definition":"A.Repo","assembly":"A"},{"definition":"A.IRepo","assembly":"A"}],"entry":"Create_Repo","decorators":[{"type":{"definition":"A.Wrap","assembly":"A"},"entry":"Decorate_Wrap","dependencies":[{"type":{"definition":"A.IRepo","assembly":"A"},"name":"inner","constructor":true}],"chains":[{"service":0,"inner":0},{"service":1,"inner":0}]}]}]}""")
                + "\nnamespace A { public interface IRepo; public sealed class Repo : IRepo; public sealed class Wrap(IRepo inner) : IRepo; }",
            "A",
            generate: false);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n", Container("        public partial A.IRepo Repo { get; }\n        public partial A.Repo Self { get; }")],
            Options with { References = [a.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source).Contains("global::A.AModule.__IocModule.Decorate_Wrap(inner)");
        await Assert.That(source).DoesNotContain("__Layer0_Repo_Repo");
    }

    [Test]
    public async Task ImportedDecorator_OptionalServiceKeyOnAKeyedDefinition_KeySupplied()
    {
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "k", Decorators = [typeof(CachedStore)])]
            public sealed class Store : IStore;

            public sealed class CachedStore(IStore inner, [ServiceKey] string? key = null) : IStore;

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension, Container("""        [IocInject(Key = "k")] public partial Lib.IStore Store { get; }"""));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("(inner, true, \"k\")");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("(inner, true, \"k\")");
    }

    [Test]
    public async Task Import_ChainWhoseInnerTypeIsNotTheServiceType_DecoratorDoesNotApply()
    {
        // A hand-written module info names a parameter of another type as the inner parameter. The element of chains
        // does not match the service type, so the decorator does not apply
        ReferencedAssembly a = Compile(
            HandWritten("A", "AModule", """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Repo","assembly":"A"},"lifetime":"Singleton","serviceTypes":[{"definition":"A.IRepo","assembly":"A"}],"entry":"Create_Repo","decorators":[{"type":{"definition":"A.Wrap","assembly":"A"},"entry":"Decorate_Wrap","dependencies":[{"type":{"definition":"A.IRepo","assembly":"A"},"name":"inner","constructor":true},{"type":{"definition":"A.IClock","assembly":"A"},"name":"clock","constructor":true}],"chains":[{"service":0,"inner":1}]}]}]}""")
                + "\nnamespace A { public interface IRepo; public interface IClock; public sealed class Repo : IRepo; public sealed class Wrap(IRepo inner, IClock clock) : IRepo; }",
            "A",
            generate: false);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n", Container("        public partial A.IRepo Repo { get; }")],
            Options with { References = [a.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).DoesNotContain("Decorate_Wrap");
    }

    [Test]
    public async Task Import_DecoratorsDeterministic()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Extension, Container(AllServices)], Options with { References = [lib.Image] });
    }
}
