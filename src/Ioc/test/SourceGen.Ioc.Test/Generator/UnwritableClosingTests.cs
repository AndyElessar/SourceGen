using System.Globalization;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC405: closing in the composition root needs a type argument that it cannot write, an inaccessible type of another
/// assembly, and it cannot close through an accept entry (Module.Output.spec, "Closing entry", "Closing by the
/// composition root"; Diagnostics.spec, "Errors that only the composition root can find").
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

    // The module info has no accept entries: the composition root cannot use Hidden as a type argument
    private static ReferencedAssembly CompileWithoutAcceptEntries(string source) => ModuleInfoTestHelper.CompileWithoutAcceptEntries(source);

    private const string NoAcceptEntry = "'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: no module gives an accept entry for 'Lib.Hidden'";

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
    public async Task SGIOC405_ModuleWithoutAnAcceptEntry_ReportedOnTheContainerOneTime(bool fallback)
    {
        // Two demands of the module need Repo<Hidden>: one diagnostic. A fallback provider does not help: the container has the open registration
        GeneratorTestResult result = await RunAsync(CompileWithoutAcceptEntries(Library), Import, LocalRepo, Container(fallback));

        await Assert.That(Message(result)).IsEqualTo(NoAcceptEntry);
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_ServiceCollectionExtension_ReportedOnTheAttributeAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            CompileWithoutAcceptEntries(Library),
            Import + "[assembly: {|SGIOC405:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")|}]\n",
            LocalRepo);

        await Assert.That(Message(result)).IsEqualTo(NoAcceptEntry);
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
        ReferencedAssembly lib = CompileWithoutAcceptEntries(Library.Replace("[IocModule]", """
            [IocRegister(ServiceLifetime.Scoped)]
            internal sealed class Consumer(IRepo<Hidden> repo);

            [IocModule]
            """, StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, Container(fallback));

        await Assert.That(Message(result)).IsEqualTo(NoAcceptEntry);
    }

    [Test]
    public async Task SGIOC405_ExplicitOnlyContainer_ReportedOnItsClass()
    {
        GeneratorTestResult result = await RunAsync(CompileWithoutAcceptEntries(Library), Usings + """
            namespace App
            {
                public sealed class Repo<T> : Lib.IRepo<T>;

                [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                [IocImportModule(typeof(Lib.LibModule))]
                [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
                public partial class {|SGIOC405:PrivateContainer|};
            }
            """);

        await Assert.That(Message(result)).IsEqualTo(NoAcceptEntry);
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC405_ServiceCollectionExtensionWithAnInvalidName_OnlyTheNameIsReported()
    {
        // The service collection extension is not generated anyway: SGIOC108 alone, as for SGIOC504
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Import + "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"1\")]\n", LocalRepo],
            Options with { References = [CompileWithoutAcceptEntries(Library).Image] });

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
    public async Task SGIOC405_ClosingNeedsMoreThanOneHiddenType_Reported()
    {
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IPair<Lib.Hidden, Lib.Other>))]

            namespace Lib;

            public interface IPair<A, B>;
            internal sealed class Hidden;
            internal sealed class Other;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), Usings + """
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IPair<,>)])]
                public sealed class Pair<A, B> : Lib.IPair<A, B>;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("'App.Pair<,>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: the closing needs more than one hidden type: 'Lib.Hidden', 'Lib.Other'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    [Arguments("where T : Lib.IMarker", "Lib.IMarker")]
    [Arguments("where T : class, Lib.IMarker, new()", "Lib.IMarker")]
    public async Task SGIOC405_TypeConstraintOnTheTypeParameterOfTheHiddenType_Reported(string constraints, string constraint)
    {
        // Hidden implements IMarker, so the closing fits. The visitor interface has no type constraint, so the generated code cannot write it
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", "public interface IMarker;\ninternal sealed class Hidden : IMarker;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", $"public sealed class Repo<T> : Lib.IRepo<T> {constraints};", StringComparison.Ordinal), Container());

        await Assert.That(Message(result)).IsEqualTo($"'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint '{constraint}' of 'T' in 'App.Repo<>'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_TypeConstraintThatMentionsTheTypeParameterOfTheHiddenType_Reported()
    {
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IPair<Lib.Hidden, Lib.Wrap>))]

            namespace Lib;

            public interface IPair<A, B>;
            public interface IOf<T>;
            internal sealed class Hidden;
            public sealed class Wrap : IOf<Hidden>;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), Usings + """
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IPair<,>)])]
                public sealed class Pair<A, B> : Lib.IPair<A, B> where B : Lib.IOf<A>;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("'App.Pair<,>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint 'Lib.IOf<A>' of 'B' in 'App.Pair<,>'");
    }

    [Test]
    public async Task SGIOC405_NewConstraintOnATypeArgumentThatContainsTheHiddenType_Reported()
    {
        // List<Hidden> has a public parameterless constructor, so the closing fits. The generator does not decide new() for a larger type
        ReferencedAssembly lib = Compile(Library.Replace("typeof(Lib.IRepo<Lib.Hidden>)", "typeof(Lib.IRepo<List<Lib.Hidden>>)", StringComparison.Ordinal).Replace("typeof(Lazy<Lib.IRepo<Lib.Hidden>>)", "typeof(Lazy<Lib.IRepo<List<Lib.Hidden>>>)", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", "public sealed class Repo<T> : Lib.IRepo<T> where T : new();", StringComparison.Ordinal), Container());

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'System.Collections.Generic.List<Lib.Hidden>', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint 'new()' of 'T' in 'App.Repo<>'");
    }

    [Test]
    public async Task SGIOC405_HiddenTypeInAGenericTypeWithATypeConstraint_Reported()
    {
        // Page<Order> fits Repo<T>, which has no constraint. The generated code must write Page<__T0>, and the type
        // parameter of the visitor does not have the constraint of Page<T>
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Page<Lib.Hidden>>))]

            namespace Lib;

            public interface IRepo<T>;
            public interface IEntity;
            public sealed class Page<T> where T : IEntity;
            internal sealed class Hidden : IEntity;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, Container());

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Page<Lib.Hidden>', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint 'Lib.IEntity' of 'T' in 'Lib.Page<>'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_HiddenTypeInAGenericTypeWithAConstraintThatTheAcceptEntryGives_NotReported()
    {
        // Nullable<T> has the constraint struct, and the accept entry of the internal struct gives it
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Point?>))]
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Holder<Lib.Hidden>>))]

            namespace Lib;

            public interface IRepo<T>;
            public sealed class Holder<T> where T : class, new();
            internal sealed class Hidden;
            internal readonly struct Point;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::App.Repo<global::System.Nullable<__T0>>");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::App.Repo<global::Lib.Holder<__T0>>");
    }

    [Test]
    public async Task SGIOC405_TypeConstraintOfAGenericDecoratorOnTheHiddenType_Reported()
    {
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", "public interface IMarker;\ninternal sealed class Hidden : IMarker;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), Usings + """
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)], Decorators = [typeof(Checked<>)])]
                public sealed class Repo<T> : Lib.IRepo<T>;

                public sealed class Checked<T>(Lib.IRepo<T> inner) : Lib.IRepo<T> where T : Lib.IMarker;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint 'Lib.IMarker' of 'T' in 'App.Checked<>'");
    }

    [Test]
    public async Task SGIOC405_UnmanagedConstraintOnATypeArgumentThatContainsTheHiddenType_Reported()
    {
        // KeyValuePair<int, Point> is unmanaged, so the closing fits. The generator does not decide unmanaged for a larger type
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<KeyValuePair<int, Lib.Point>>))]

            namespace Lib;

            public interface IRepo<T>;
            internal readonly struct Point;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", "public sealed class Repo<T> : Lib.IRepo<T> where T : unmanaged;", StringComparison.Ordinal), Container());

        await Assert.That(Message(result)).EndsWith(": the accept entry of 'Lib.Point' does not give the constraint 'unmanaged' of 'T' in 'App.Repo<>'");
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
