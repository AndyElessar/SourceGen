using System.Globalization;
using Microsoft.CodeAnalysis;
using PolyType.Roslyn;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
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

    // The module with the given constraints on the type parameter of each accept entry of one hidden type. The module
    // assembly has the visitor interfaces: the composition root reads their constraints from the symbols
    private static ReferencedAssembly WithConstraints(string source, params ModuleConstraint[] constraints)
    {
        string where = string.Join(", ", constraints.Select(static c => c.Kind switch
        {
            ConstraintKind.Class => "class",
            ConstraintKind.Struct => "struct",
            ConstraintKind.New => "new()",
            _ => $"global::{c.Type!.SortName}",
        }).OrderBy(static c => c == "new()" ? 1 : 0));
        return ModuleInfoTestHelper.CompileWithModuleInfo(
            source,
            "Lib",
            "Lib.LibModule",
            info => info with { Visitors = info.Visitors.Select(v => v with { TypeParameters = [new ModuleTypeParameter("__T0", constraints.ToImmutableEquatableArray())] }).ToImmutableEquatableArray() },
            info => string.Join(Environment.NewLine, info.Visitors.Select(v => $$"""
                public partial class LibModule
                {
                    public static class __IocModule
                    {
                        public interface {{v.Interface}}
                        {
                            object Visit<__T0>() where __T0 : {{where}};
                        }
                    }
                }
                """)));
    }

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

    private const string PairLibrary = Usings + """
        [assembly: IocDiscover(typeof(Lib.IPair<Lib.Hidden, Lib.Other>))]

        namespace Lib;

        public interface IPair<A, B>;
        internal sealed class Hidden;
        internal sealed class Other;

        [IocModule]
        public partial class LibModule;
        """;

    private const string LocalPair = Usings + """
        namespace App
        {
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IPair<,>)])]
            public sealed class Pair<A, B> : Lib.IPair<A, B>;
        }
        """;

    [Test]
    public async Task SGIOC405_ClosingWithTwoHiddenTypesOfOneRequest_NotReported()
    {
        // The module gives an accept entry for the two types together
        GeneratorTestResult result = await RunAsync(Compile(PairLibrary), Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal), LocalPair);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Pair<__T0, __T1>()");
    }

    [Test]
    public async Task SGIOC405_NoAcceptEntryGivesTheTwoHiddenTypesTogether_Reported()
    {
        // The module info has an accept entry for each type, and none for the two types together
        ReferencedAssembly lib = ModuleInfoTestHelper.CompileWithModuleInfo(PairLibrary, "Lib", "Lib.LibModule", static info => info with { Visitors = info.Visitors.Where(static v => v.Types.Length == 1).ToImmutableEquatableArray() });

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), LocalPair);

        await Assert.That(Message(result)).IsEqualTo("'App.Pair<,>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: no module gives an accept entry for 'Lib.Hidden', 'Lib.Other'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    [Arguments("where T : Lib.IMarker")]
    [Arguments("where T : class, Lib.IMarker, new()")]
    public async Task SGIOC405_TypeConstraintThatTheVisitorInterfaceGives_NotReported(string constraints)
    {
        // Hidden implements IMarker, and the type parameter of the visitor interface has that constraint
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", "public interface IMarker;\ninternal sealed class Hidden : IMarker;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", $"public sealed class Repo<T> : Lib.IRepo<T> {constraints};", StringComparison.Ordinal), Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("where __T0 : class, global::Lib.IMarker, new()");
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
    public async Task SGIOC405_NewConstraintOnATypeArgumentThatContainsTheHiddenType_NotReported()
    {
        // List<T> has a public parameterless constructor for each T
        ReferencedAssembly lib = Compile(Library.Replace("typeof(Lib.IRepo<Lib.Hidden>)", "typeof(Lib.IRepo<List<Lib.Hidden>>)", StringComparison.Ordinal).Replace("typeof(Lazy<Lib.IRepo<Lib.Hidden>>)", "typeof(Lazy<Lib.IRepo<List<Lib.Hidden>>>)", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", "public sealed class Repo<T> : Lib.IRepo<T> where T : new();", StringComparison.Ordinal), Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<global::System.Collections.Generic.List<__T0>>()");
    }

    private const string PageLibrary = Usings + """
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Page<Lib.Hidden>>))]

        namespace Lib;

        public interface IRepo<T>;
        public interface IEntity;
        public sealed class Page<T> where T : IEntity;
        internal sealed class Hidden : IEntity;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task SGIOC405_HiddenTypeInAGenericTypeWithATypeConstraintThatTheVisitorInterfaceGives_NotReported()
    {
        // The generated code writes Page<__T0>, and the type parameter of the visitor has the constraint of Page<T>
        GeneratorTestResult result = await RunAsync(Compile(PageLibrary), Import, LocalRepo, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<global::Lib.Page<__T0>>()");
    }

    [Test]
    public async Task SGIOC405_HiddenTypeInAGenericTypeWithATypeConstraintThatTheVisitorInterfaceDoesNotGive_Reported()
    {
        // The accept entry of the module info has only the constraint class: the generated code cannot write Page<__T0>
        ReferencedAssembly lib = WithConstraints(PageLibrary, new ModuleConstraint(ConstraintKind.Class));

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

    private const string CheckedRepo = Usings + """
        namespace App
        {
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)], Decorators = [typeof(Checked<>)])]
            public sealed class Repo<T> : Lib.IRepo<T>;

            public sealed class Checked<T>(Lib.IRepo<T> inner) : Lib.IRepo<T> where T : Lib.IMarker, new();
        }
        """;

    [Test]
    public async Task SGIOC405_ConstraintsOfAGenericDecoratorThatTheVisitorInterfaceGives_NotReported()
    {
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", "public interface IMarker;\ninternal sealed class Hidden : IMarker;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal), CheckedRepo);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Checked<__T0>(");
    }

    [Test]
    [Arguments(true, "Lib.IMarker")]
    [Arguments(false, "new()")]
    public async Task SGIOC405_ConstraintOfAGenericDecoratorThatTheVisitorInterfaceDoesNotGive_Reported(bool withoutInterface, string missing)
    {
        // The real type fits the decorator. The accept entry of the module info does not give the constraint
        string library = Library.Replace("internal sealed class Hidden;", "public interface IMarker;\ninternal sealed class Hidden : IMarker;", StringComparison.Ordinal);
        ReferencedAssembly lib = withoutInterface
            ? WithConstraints(library, new ModuleConstraint(ConstraintKind.Class), new ModuleConstraint(ConstraintKind.New))
            : WithConstraints(library, new ModuleConstraint(ConstraintKind.Class), new ModuleConstraint(ConstraintKind.Type, new NamedTypeRef("Lib", "Lib.IMarker", null, IsAccessible: true)));

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), CheckedRepo);

        await Assert.That(Message(result)).IsEqualTo($"'App.Repo<>' must be closed with 'Lib.Hidden', which is not accessible from this assembly: the accept entry of 'Lib.Hidden' does not give the constraint '{missing}' of 'T' in 'App.Checked<>'");
    }

    [Test]
    public async Task SGIOC405_UnmanagedConstraintOnATypeArgumentThatContainsTheHiddenType_NotReported()
    {
        // KeyValuePair<int, T> is unmanaged when T is: the type parameter of the visitor has the constraint unmanaged
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<KeyValuePair<int, Lib.Point>>))]

            namespace Lib;

            public interface IRepo<T>;
            internal readonly struct Point;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo.Replace("public sealed class Repo<T> : Lib.IRepo<T>;", "public sealed class Repo<T> : Lib.IRepo<T> where T : unmanaged;", StringComparison.Ordinal), Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
    }

    private const string Annotation = "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers";

    private const string Members = "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes";

    // The open registration of the composition root with an annotation on its type parameter
    private static string AnnotatedRepo(string members) => LocalRepo.Replace("class Repo<T>", $"class Repo<[{Annotation}({members})] T>", StringComparison.Ordinal);

    private static string WithoutAnnotation(string declaration, string argument = "Lib.Hidden", string hidden = "Lib.Hidden", string registration = "App.Repo<>")
        => $"'{registration}' must be closed with '{argument}', which is not accessible from this assembly: the accept entry of '{hidden}' does not give the 'DynamicallyAccessedMembers' annotation of 'T' in '{declaration}'";

    [Test]
    [Arguments(Members + ".PublicProperties")]
    [Arguments(Members + ".PublicConstructors")]
    [Arguments(Members + ".PublicParameterlessConstructor | " + Members + ".PublicMethods")]
    [Arguments(Members + ".All")]
    public async Task SGIOC405_AnnotationOfATypeParameterThatTheAcceptEntryDoesNotGive_Reported(string members)
    {
        // The generic method of the closing entry cannot give the members to the trimmer: its type parameter has no
        // annotation, because the visitor interface of the module has none (ADR IocRewrite/0040)
        GeneratorTestResult result = await RunAsync(Compile(Library), Import, AnnotatedRepo(members), Container());

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Repo<>"));
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    [Arguments("internal sealed class Hidden;", "where __T0 : class, new()")]
    [Arguments("internal readonly struct Hidden;", "where __T0 : unmanaged")]
    [Arguments("internal struct Hidden { public string Name; }", "where __T0 : struct")]
    public async Task SGIOC405_AnnotationForThePublicParameterlessConstructorAndAConstraintThatGivesIt_NotReported(string hidden, string where)
    {
        // The trimmer takes new(), struct and unmanaged as the annotation for the public parameterless constructor
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", hidden, StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, AnnotatedRepo(Members + ".PublicParameterlessConstructor"), Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains($"__Visit<__T0>() {where}");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<__T0>()");
    }

    [Test]
    public async Task SGIOC405_AnnotationForThePublicParameterlessConstructorOfAClassWithoutOne_Reported()
    {
        // The visitor interface has no new(): the type parameter does not give the annotation
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", "internal sealed class Hidden { private Hidden() { } }", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, AnnotatedRepo(Members + ".PublicParameterlessConstructor"), Container());

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Repo<>"));
    }

    [Test]
    public async Task SGIOC405_AnnotatedTypeParameterClosedWithANullableOfTheHiddenType_Reported()
    {
        // An annotation on Nullable<T> applies to T, and the constraint struct does not give it there
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Point?>))]

            namespace Lib;

            public interface IRepo<T>;
            internal readonly struct Point;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, AnnotatedRepo(Members + ".PublicParameterlessConstructor"), Container());

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Repo<>", "System.Nullable<Lib.Point>", "Lib.Point"));
    }

    [Test]
    public async Task SGIOC405_AnnotatedTypeParameterClosedWithATypeThatContainsTheHiddenType_NotReported()
    {
        // The trimmer knows the members of List<T> and of an array for each T
        ReferencedAssembly lib = Compile(Library.Replace("typeof(Lib.IRepo<Lib.Hidden>)", "typeof(Lib.IRepo<List<Lib.Hidden>>)", StringComparison.Ordinal).Replace("typeof(Lazy<Lib.IRepo<Lib.Hidden>>)", "typeof(Lib.IRepo<Lib.Hidden[]>)", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, AnnotatedRepo(Members + ".All"), Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<global::System.Collections.Generic.List<__T0>>()");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<__T0[]>()");
    }

    [Test]
    public async Task SGIOC405_AnnotationOfAGenericDecoratorThatTheAcceptEntryDoesNotGive_Reported()
    {
        GeneratorTestResult result = await RunAsync(Compile(Library), Import, Container(), Usings + $$"""
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)], Decorators = [typeof(Checked<>)])]
                public sealed class Repo<T> : Lib.IRepo<T>;

                public sealed class Checked<[{{Annotation}}({{Members}}.PublicMethods)] T>(Lib.IRepo<T> inner) : Lib.IRepo<T>;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Checked<>"));
    }

    [Test]
    public async Task SGIOC405_HiddenTypeInAGenericTypeWithAnAnnotationThatTheAcceptEntryDoesNotGive_Reported()
    {
        // The generated code cannot write Page<__T0> without a trim warning
        ReferencedAssembly lib = Compile(PageLibrary.Replace("Page<T> where T : IEntity", $"Page<[{Annotation}({Members}.PublicFields)] T> where T : IEntity", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, Container());

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("Lib.Page<>", "Lib.Page<Lib.Hidden>"));
    }

    [Test]
    [Arguments("PublicProperties", true)]
    [Arguments("PublicParameterlessConstructor", false)]
    public async Task SGIOC405_AnnotationOfAnOpenRegistrationOfAnotherModule_ReportedWhenTheAcceptEntryDoesNotGiveIt(string members, bool reported)
    {
        // The generic entry of the other module has the annotation, and the generic method of the closing entry calls it
        ReferencedAssembly lib = Compile(Library);
        ReferencedAssembly infra = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            Usings + $$"""
            namespace Infra;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
            internal sealed class Repo<[{{Annotation}}({{Members}}.{{members}})] T> : Lib.IRepo<T>;

            [IocModule]
            public partial class InfraModule;
            """,
            new GeneratorRunOptions { AssemblyName = "Infra", References = [lib.Image] });
        string container = reported ? Container() : Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal);
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Import, "[assembly: SourceGen.Ioc.IocImportModule(typeof(Infra.InfraModule))]\n", container]);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = [lib.Image, infra.Image] });

        await result.VerifyDiagnosticsAsync(expected);
        if(reported)
        {
            await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("Infra.Repo<>", registration: "Infra.Repo<> [module Infra.InfraModule]"));
        }
        else
        {
            await result.VerifyCompilableAsync();
            await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::Infra.InfraModule.__IocModule.Create_Repo_");
        }
    }

    [Test]
    public async Task SGIOC405_AnnotationOfAGenericDecoratorOfAnotherModule_Reported()
    {
        // The value comes from the type parameters of the decorator in the module info
        ReferencedAssembly lib = Compile(Library);
        ReferencedAssembly infra = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            Usings + $$"""
            namespace Infra;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)], Decorators = [typeof(Traced<>)])]
            internal sealed class Repo<T> : Lib.IRepo<T>;

            internal sealed class Traced<[{{Annotation}}({{Members}}.PublicMethods)] T>(Lib.IRepo<T> inner) : Lib.IRepo<T>;

            [IocModule]
            public partial class InfraModule;
            """,
            new GeneratorRunOptions { AssemblyName = "Infra", References = [lib.Image] });
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Import, "[assembly: SourceGen.Ioc.IocImportModule(typeof(Infra.InfraModule))]\n", Container()]);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = [lib.Image, infra.Image] });

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("Infra.Traced<>", registration: "Infra.Repo<> [module Infra.InfraModule]"));
    }

    [Test]
    public async Task SGIOC405_AnnotatedTypeParameterThatGetsATypeOfTheCompositionRoot_NotReported()
    {
        // Only the other type parameter gets the hidden type
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IPair<Lib.Hidden, string>))]

            namespace Lib;

            public interface IPair<A, B>;
            internal sealed class Hidden;

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal), Usings + $$"""
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IPair<,>)])]
                public sealed class Pair<A, [{{Annotation}}({{Members}}.All)] B> : Lib.IPair<A, B>;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Pair<__T0, global::System.String>()");
    }

    [Test]
    public async Task SGIOC405_AnnotationThatTheAcceptEntryDoesNotGive_ReportedOnTheServiceCollectionExtension()
    {
        GeneratorTestResult result = await RunAsync(
            Compile(Library),
            Import + "[assembly: {|SGIOC405:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")|}]\n",
            AnnotatedRepo(Members + ".PublicProperties"));

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Repo<>"));
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_DependencyWithAnAnnotatedTypeOfTheTypeParameter_Reported()
    {
        // Repo<T> has no annotation, but the closing entries write IValidator<__T0> for its dependency
        ReferencedAssembly lib = Compile(Library.Replace("internal sealed class Hidden;", $"public interface IValidator<[{Annotation}({Members}.PublicProperties)] T>;\ninternal sealed class Hidden;", StringComparison.Ordinal));

        GeneratorTestResult result = await RunAsync(lib, Import, Container(), LocalRepo.Replace("class Repo<T> :", "class Repo<T>(Lib.IValidator<T> validator) :", StringComparison.Ordinal));

        await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("App.Repo<>"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SGIOC405_LazyOfAHiddenTypeWithoutAPublicParameterlessConstructor_NotReported(bool extension)
    {
        // Lazy<T> has an annotation for the public parameterless constructor. The generated code gives each Lazy<T> a
        // factory, so the constructor is not necessary, and the generic methods suppress the trim warning
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Order>))]

            namespace Lib;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Clock;

            [IocRegister(ServiceLifetime.Singleton)]
            internal sealed class Order(Clock clock);

            [IocModule]
            public partial class LibModule;
            """);
        string root = extension
            ? "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n"
            : Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal);

        GeneratorTestResult result = await RunAsync(lib, Import, root, LocalRepo.Replace("class Repo<T> :", "class Repo<T>(Lazy<T> inner) :", StringComparison.Ordinal) + "\n");

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(extension ? ExtensionHint : ContainerHint)!;
        const string Suppression = "[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"ReflectionAnalysis\", \"IL2091\", Justification = ";

        // The type entry and the wrapper entry of Lazy<__T0>, and the construction entry that casts to it
        await Assert.That(source).Contains("=> typeof(global::System.Lazy<__T0>);");
        await Assert.That(source).Contains("=> new global::System.Lazy<__T0>(() => (__T0)resolve(), mode);");
        await Assert.That(source.Split('\n').Where(static line => line.Contains("global::System.Lazy<__T0>", StringComparison.Ordinal) && line.Contains("__Visit<__T0>(", StringComparison.Ordinal)).All(static line => line.TrimStart().StartsWith(Suppression, StringComparison.Ordinal))).IsTrue();
        await Assert.That(source.Split(Suppression).Length - 1).IsEqualTo(3);
    }

    [Test]
    [Arguments("internal sealed class Order(Clock clock);", true)]
    [Arguments("internal sealed class Order;", false)]
    public async Task SGIOC405_LazyOfAHiddenTypeInATypeArgumentOfTheService_ReportedWithoutTheConstructor(string order, bool reported)
    {
        // The generated code does not create this Lazy<T>, so it cannot know that it has a factory: the annotation of
        // Lazy<T> applies, as for each generic type that has the hidden type in a type argument
        ReferencedAssembly lib = Compile(Usings + $$"""
            [assembly: IocDiscover(typeof(Lib.IRepo<Lazy<Lib.Order>>))]

            namespace Lib;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Clock;

            {{order}}

            [IocModule]
            public partial class LibModule;
            """);

        GeneratorTestResult result = await RunAsync(lib, Import, LocalRepo, reported ? Container() : Container().Replace("{|SGIOC405:AppContainer|}", "AppContainer", StringComparison.Ordinal));

        if(reported)
        {
            await Assert.That(Message(result)).IsEqualTo(WithoutAnnotation("System.Lazy<>", "System.Lazy<Lib.Order>", "Lib.Order"));
        }
        else
        {
            await result.VerifyCompilableAsync();
            await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::App.Repo<global::System.Lazy<__T0>>()");
        }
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
