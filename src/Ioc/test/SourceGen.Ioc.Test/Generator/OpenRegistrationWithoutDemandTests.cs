using System.Globalization;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC506: no demand matches an open registration of the assembly in any output view (Analysis.Model.spec, "Open
/// registration without a demand"; ADR IocRewrite/0038).
/// </summary>
public class OpenRegistrationWithoutDemandTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IRepo<T>;

        """;

    private const string Repo = """
        [{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
        public sealed class Repo<T> : IRepo<T>;

        """;

    private const string UsedRepo = """
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
        public sealed class Repo<T> : IRepo<T>;

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string Message = "No demand closes the open registration 'App.Repo<>'; the generator closes an open registration only for the closed types that it finds at compile time; add [IocDiscover(typeof(...))] for each closed type that is resolved at run time";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources) => await RunAsync(Options, sources);

    private static async Task<GeneratorTestResult> RunAsync(GeneratorRunOptions options, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static IEnumerable<string> Messages(GeneratorTestResult result)
        => result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC506").Select(static d => d.GetMessage(CultureInfo.InvariantCulture));

    [Test]
    public async Task SGIOC506_ContainerWithoutDemand_ReportedOnTheAttributeAndGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + Repo + Container);

        await Assert.That(Messages(result).Single()).IsEqualTo(Message);
        await Assert.That(result.GetDiagnostic("SGIOC506").Severity).IsEqualTo(DiagnosticSeverity.Warning);
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC506_ServiceCollectionExtensionWithoutDemand_ReportedAndGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + Repo, Extension);

        await Assert.That(Messages(result).Single()).IsEqualTo(Message);
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC506_ContainerAndServiceCollectionExtensionWithoutDemand_ReportedOneTime()
    {
        // The markup expects one diagnostic: the generator checks all output views together
        await RunAsync(Usings + Repo + Container, Extension);
    }

    [Test]
    public async Task SGIOC506_GenericFactoryWithAKey_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Repo<T> : IRepo<T>;

            public static class Factories
            {
                [{|SGIOC506:IocFactory(ServiceLifetime.Singleton, Key = "k")|}]
                public static IRepo<T> Create<T>() => new Repo<T>();
            }

            """ + Container);

        await Assert.That(Messages(result).Single()).Contains("'App.Factories.Create<>() (Key: \"k\")'");
    }

    [Test]
    public async Task SGIOC506_TwoAttributesOfOneOpenRegistration_ReportedOnEach()
    {
        await RunAsync(
            Usings + """
                [{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
                public sealed class Repo<T> : IRepo<T>;

                """ + Container,
            "[assembly: {|SGIOC506:SourceGen.Ioc.IocRegisterFor(typeof(App.Repo<>), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<>)])|}]\n");
    }

    [Test]
    [Arguments("""
        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(IRepo<int> repo);
        """)]
    [Arguments("""
        public static class Calls
        {
            public static object? Get(IServiceProvider services) => services.GetService<IRepo<int>>();
        }
        """)]
    [Arguments("""
        public static class Calls
        {
            public static IEnumerable<IRepo<int>> Get(IServiceProvider services) => services.GetServices<IRepo<int>>();
        }
        """)]
    public async Task SGIOC506_ContainerWithADemand_NotReported(string demand)
    {
        GeneratorTestResult result = await RunAsync(Usings + UsedRepo + Container + demand);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC506_IocDiscover_NotReported()
    {
        await RunAsync(Usings + UsedRepo, Extension, "[assembly: SourceGen.Ioc.IocDiscover(typeof(App.IRepo<int>))]\n");
    }

    [Test]
    public async Task SGIOC506_PartialAccessorOfOneOfTwoContainers_NotReported()
    {
        await RunAsync(Usings + UsedRepo + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<int> Numbers { get; }
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class OtherContainer;
            """);
    }

    [Test]
    public async Task SGIOC506_ConcreteRegistrationSuppressesTheDerivedRegistration_NotReported()
    {
        // The demand matches Repo<>, and the concrete Repo<int> suppresses the derived registration
        GeneratorTestResult result = await RunAsync(
            Usings + UsedRepo + Container + """
                [IocRegister(ServiceLifetime.Transient)]
                public sealed class Consumer(IRepo<int> repo);
                """,
            "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Repo<int>), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Scoped, ServiceTypes = [typeof(App.IRepo<int>)])]\n");

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC506_ConstraintDoesNotFitTheOnlyDemand_Reported()
    {
        await RunAsync(Usings + """
            [{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
            public sealed class Repo<T> : IRepo<T> where T : class;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IRepo<int>? repo = null);

            """ + Container);
    }

    [Test]
    public async Task SGIOC506_ReachedOnlyFromAChainThatAConcreteRegistrationEnds_Reported()
    {
        // The first pass of closing derives Node<int> and matches Extra<> with its dependency. Node<> is infinitely recursive,
        // so closing starts again, and the factory ends the chain: no derived registration reaches Extra<> any more
        await RunAsync(Usings + """
            public interface INode<T>;
            public interface IExtra<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            public sealed class Node<T>(IExtra<T> extra, Lazy<INode<List<T>>> next) : INode<T>;

            [{|SGIOC506:IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IExtra<>)])|}]
            public sealed class Extra<T> : IExtra<T>;

            public sealed class IntNode : INode<int>;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Transient)]
                public static INode<int> Create() => new IntNode();
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(INode<int> node);

            """ + Container);
    }

    [Test]
    public async Task SGIOC506_ReachedOnlyFromADependencyOfADerivedRegistration_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IStore<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T>(IStore<T> store) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
            public sealed class Store<T> : IStore<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IRepo<int> repo);

            """ + Container);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC506_GenericDecoratorWithoutADemand_NotReported()
    {
        // A generic decorator is not an open registration
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Decorators = [typeof(Logged<>)])]
            public sealed class IntRepo : IRepo<int>;

            public sealed class Logged<T>(IRepo<T> inner) : IRepo<T>;

            """ + Container);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC506_ContainerWithAConfigurationError_NotAnOutputView()
    {
        await RunAsync(Usings + UsedRepo + """
            [{|SGIOC107:IocContainer(IntegrateServiceProvider = false)|}]
            public partial class AppContainer(int value);
            """);
    }

    [Test]
    public async Task SGIOC506_ContainerStoppedByAnErrorOfTheDependencyGraph_StillAnOutputView()
    {
        // The warning does not depend on the other errors
        GeneratorTestResult result = await RunAsync(Usings + Repo + """
            public interface IMissing;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IMissing missing);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);

        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC506_Module_NotReported()
    {
        // An importer can close the open registration with its own demands
        await RunAsync(Usings + UsedRepo + Container + """
            [IocModule]
            public partial class AppModule;
            """);
    }

    [Test]
    public async Task SGIOC506_NoContainerAndNoServiceCollectionExtension_NotReported()
    {
        await RunAsync(Usings + UsedRepo);
    }

    [Test]
    public async Task SGIOC506_TagsExcludeTheOpenRegistrationFromTheOnlyContainer_NotReported()
    {
        // No output view contains the open registration
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Tags = ["a"])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["b"])]
            public partial class AppContainer;
            """);
    }

    [Test]
    public async Task SGIOC506_ExplicitOnlyContainer_ReportedOnlyForItsOwnRegistration()
    {
        // The assembly scope has a demand for Repo<>. The ExplicitOnly container has its own Repo<>, and the dependency
        // sites of the assembly scope are not in its view
        await RunAsync(
            Usings + UsedRepo + """
                [IocRegister(ServiceLifetime.Transient)]
                public sealed class Consumer(IRepo<int> repo);

                [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
                [{|SGIOC506:IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
                public partial class PrivateContainer;
                """,
            Extension);
    }

    [Test]
    public async Task SGIOC506_ServiceCollectionExtensionWithAnInvalidName_NotAnOutputView()
    {
        await RunAsync(Usings + UsedRepo, "[assembly: {|SGIOC108:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"123\")|}]\n");
    }

    [Test]
    public async Task SGIOC506_FailedImportOfTheAssemblyScope_NotAnOutputView()
    {
        // The demands of the module are missing, so the view of the service collection extension does not count
        await RunAsync(Usings + UsedRepo, Extension + "[assembly: {|SGIOC201:SourceGen.Ioc.IocImportModule(typeof(object))|}]\n");
    }

    [Test]
    public async Task SGIOC506_OpenRegistrationOfAnImportedModule_NotReported()
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            """
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            namespace Lib;

            public interface IStore<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
            public sealed class Store<T> : IStore<T>;

            [IocModule]
            public partial class LibModule;
            """,
            new GeneratorRunOptions { AssemblyName = "Lib" });

        GeneratorTestResult result = await RunAsync(
            Options with { References = [lib.Image] },
            Usings + Container,
            "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n");

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC506_SeverityOptions_SuppressedOrRaisedWithoutChangingTheOutput()
    {
        string source = Usings + UsedRepo + Container;

        GeneratorTestResult suppressed = await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC506"] = ReportDiagnostic.Suppress } }, source);
        GeneratorTestResult raised = await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC506"] = ReportDiagnostic.Error } }, Usings + Repo + Container);
        GeneratorTestResult disabledInFile = await RunAsync(
            Options with { FileDiagnosticOptions = new Dictionary<string, IReadOnlyDictionary<string, ReportDiagnostic>> { [SourceGeneratorTestHelper.FilePath(0)] = new Dictionary<string, ReportDiagnostic> { ["SGIOC506"] = ReportDiagnostic.Suppress } } },
            source);

        await Assert.That(raised.GetDiagnostic("SGIOC506").Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(suppressed.GetGeneratedSource(ContainerHint)).IsNotNull();
        await Assert.That(raised.GetGeneratedSource(ContainerHint)).IsEqualTo(suppressed.GetGeneratedSource(ContainerHint));
        await Assert.That(disabledInFile.GetGeneratedSource(ContainerHint)).IsEqualTo(suppressed.GetGeneratedSource(ContainerHint));
    }

    [Test]
    public async Task SGIOC506_Pragma_Suppressed()
    {
        await RunAsync(Usings + """
            #pragma warning disable SGIOC506
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            #pragma warning restore SGIOC506
            public sealed class Repo<T> : IRepo<T>;

            """ + Container);
    }

    [Test]
    public async Task SGIOC506_Deterministic()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [
                Usings + UsedRepo.Replace("class Repo<T>", "class First<T>", StringComparison.Ordinal) + Container,
                "namespace App;\n[SourceGen.Ioc.IocRegister(Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]\npublic sealed class Second<T> : IRepo<T>;\n",
                Extension,
            ],
            Options);
    }
}
