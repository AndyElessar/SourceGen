using System.Globalization;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC405: closing in the composition root needs a type argument that it cannot write, an inaccessible type of another
/// assembly (Module.Output.spec, "Closing entry"; Diagnostics.spec, "Errors that only the composition root can find").
/// </summary>
public class UnwritableClosingTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    // A module that asks for IRepo<Hidden> and IHandler<Hidden>. Hidden is internal
    private const string Library = Usings + """
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Hidden>))]
        [assembly: IocDiscover(typeof(Lazy<Lib.IRepo<Lib.Hidden>>))]

        namespace Lib;

        public interface IRepo<T>;
        public interface IHandler<T>;
        internal sealed class Hidden;

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string LocalRepo = Usings + """
        namespace App
        {
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
            public sealed class Repo<T> : Lib.IRepo<T>;
        }
        """;

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source) => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions { AssemblyName = "Lib" });

    private static async Task<GeneratorTestResult> RunAsync(ReferencedAssembly lib, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = [lib.Image] });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Container(bool fallback = false) => Usings + $$"""
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
            public partial class {|SGIOC405:AppContainer|};
        }
        """;

    private static string Message(GeneratorTestResult result) => result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture);

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SGIOC405_LocalOpenRegistrationClosedWithAnInaccessibleTypeOfAModule_ReportedOnTheContainerOneTime(bool fallback)
    {
        // Two demands of the module need Repo<Hidden>: one diagnostic. A fallback provider does not help: the container has the open registration
        GeneratorTestResult result = await RunAsync(Compile(Library), Import, LocalRepo, Container(fallback));

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_ServiceCollectionExtension_ReportedOnTheAttributeAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            Compile(Library),
            Import + "[assembly: {|SGIOC405:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")|}]\n",
            LocalRepo);

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_ImportedOpenRegistrationThatTheModuleClosesItself_NotReported()
    {
        // The module closes IHandler<Hidden> itself: the composition root uses its derived registration
        ReferencedAssembly lib = Compile(Library.Replace("[assembly: IocDiscover(typeof(Lazy<Lib.IRepo<Lib.Hidden>>))]", "[assembly: IocDiscover(typeof(Lib.IHandler<Lib.Hidden>))]") + """

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
            public sealed class Handler<T> : IHandler<T>;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("__IocModule.Create_Handler_");
    }

    [Test]
    public async Task SGIOC405_ModuleDoesNotCloseItsOpenRegistrationBecauseOfAConstraint_NotReported()
    {
        // Hidden does not implement IComparable: the module produces no derived registration. The composition root checks
        // the constraint with the symbol of Hidden in the metadata, and closes nothing either
        ReferencedAssembly lib = Compile(Library.Replace("[assembly: IocDiscover(typeof(Lazy<Lib.IRepo<Lib.Hidden>>))]", "[assembly: IocDiscover(typeof(Lib.IHandler<Lib.Hidden>))]") + """

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
            public sealed class Handler<T> : IHandler<T> where T : IComparable;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).DoesNotContain("__IocModule.Create_Handler_");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SGIOC405_DependencySiteOnTheSkippedDerivedRegistration_NoMissingDependency(bool fallback)
    {
        // Lib.Consumer depends on IRepo<Hidden>: the skipped Repo<Hidden> is an error node, so no SGIOC402 or SGIOC501 follows
        ReferencedAssembly lib = Compile(Library + """

            [IocRegister(ServiceLifetime.Scoped)]
            internal sealed class Consumer(IRepo<Hidden> repo);
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, Container(fallback));

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly");
    }

    [Test]
    public async Task SGIOC405_ExplicitOnlyContainer_ReportedOnItsClass()
    {
        GeneratorTestResult result = await RunAsync(Compile(Library), Usings + """
            namespace App
            {
                public sealed class Repo<T> : Lib.IRepo<T>;

                [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                [IocImportModule(typeof(Lib.LibModule))]
                [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
                public partial class {|SGIOC405:PrivateContainer|};
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC405_ServiceCollectionExtensionWithAnInvalidName_OnlyTheNameIsReported()
    {
        // The service collection extension is not generated anyway: SGIOC108 alone, as for SGIOC504
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Import + "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"1\")]\n", LocalRepo],
            Options with { References = [Compile(Library).Image] });

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id)).IsEquivalentTo(["SGIOC108"]);
    }

    [Test]
    public async Task SGIOC405_ConcreteRegistrationOfTheModuleSuppressesTheDerivedRegistration_NotReported()
    {
        // The module registers Handler<Hidden> itself, so the composition root has nothing to close
        ReferencedAssembly lib = Compile(Library.Replace("[assembly: IocDiscover(typeof(Lazy<Lib.IRepo<Lib.Hidden>>))]", "[assembly: IocDiscover(typeof(Lib.IHandler<Lib.Hidden>))]\n[assembly: IocRegisterFor(typeof(Lib.Handler<Lib.Hidden>), ServiceLifetime.Scoped, ServiceTypes = [typeof(Lib.IHandler<Lib.Hidden>)])]").Replace("[assembly: IocDiscover(typeof(Lib.IRepo<Lib.Hidden>))]\n", string.Empty) + """

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
            public sealed class Handler<T> : IHandler<T>;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC405_TypeArgumentDoesNotFitTheConstraints_NotReported()
    {
        // No demand fits the constraint, so SGIOC506 reports the open registration
        GeneratorTestResult result = await RunAsync(
            Compile(Library),
            Import,
            LocalRepo
                .Replace("public sealed class Repo<T> : Lib.IRepo<T>;", "public sealed class Repo<T> : Lib.IRepo<T> where T : struct;")
                .Replace("[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]", "[{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])|}]"),
            Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC405_AssemblyWithoutAContainerOrAServiceCollectionExtension_NotReported()
    {
        // A module is not a composition root: it does not close the type and reports nothing
        GeneratorTestResult result = await RunAsync(Compile(Library), Import, LocalRepo, Usings + "namespace App { [IocModule] public partial class AppModule; }");

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppModule-IocModule.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC405_InternalTypeOfAFriendModule_IsWritable()
    {
        // The module gives InternalsVisibleTo to this assembly: the composition root closes its own open registration
        // with the internal type of the module
        ReferencedAssembly lib = Compile(Library.Replace("namespace Lib;", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace Lib;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import + "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n", LocalRepo, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::App.Repo<global::Lib.Hidden>");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("global::App.Repo<global::Lib.Hidden>");
    }

    [Test]
    public async Task SGIOC405_ImportedOpenRegistrationClosedWithAnInternalTypeOfAFriendModule_ClosedByTheCompositionRoot()
    {
        // The implementation type is internal too: the generic entry returns object, and the composition root casts it
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TestAssembly")]

            namespace Lib;

            public interface IHandler<T>;
            internal sealed class Hidden;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
            internal sealed class Handler<T> : IHandler<T>;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import + "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n[assembly: SourceGen.Ioc.IocDiscover(typeof(Lib.IHandler<Lib.Hidden>))]\n", Usings + """
            namespace App
            {
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class AppContainer
                {
                    internal partial Lib.IHandler<Lib.Hidden> Handler { get; }
                }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("(global::Lib.Handler<global::Lib.Hidden>)global::Lib.LibModule.__IocModule.Create_Handler_");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("<global::Lib.Hidden>(");
    }

    [Test]
    public async Task SGIOC405_InternalTypeOfTheCompositionRoot_IsWritable()
    {
        // The composition root writes its own internal type: it closes the open registration of the module as usual
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IHandler<T>;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
            public sealed class Handler<T> : IHandler<T>;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Usings + """
            namespace App
            {
                internal sealed class Secret;

                [IocContainer(IntegrateServiceProvider = false)]
                public partial class AppContainer
                {
                    internal partial Lib.IHandler<Secret> Handler { get; }
                }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("Create_Handler_");
    }
}
