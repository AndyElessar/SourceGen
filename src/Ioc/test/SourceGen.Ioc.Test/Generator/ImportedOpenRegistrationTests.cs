using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The open registrations of an imported module: closing in the composition root, the check of their constraints, and
/// the calls of the generic construction entries and the generic type entries (Module.Output.spec, "How the importer
/// uses entries", "How the importer resolves types"; Module.Json.spec, "Type entries"; Analysis.Model.spec, "Check of
/// generic constraints").
/// </summary>
public class ImportedOpenRegistrationTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Library = Usings + """
        namespace Lib;

        public interface IClock;
        public interface IHandler<T>;
        public interface IStore<TKey, TValue>;
        public interface IMaker<T>;
        public interface ILoader<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // A public open registration with a constraint and a dependency
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
        public sealed class Handler<T>(IClock clock) : IHandler<T> where T : class;

        // An internal open registration: the importer checks its constraints with the module info, and uses its generic
        // type entries
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<,>)])]
        internal sealed class Store<TKey, TValue> : IStore<TKey, TValue>, IDisposable
            where TKey : notnull
            where TValue : struct
        {
            public void Dispose() { }
        }

        // A generic factory method
        public static class Makers
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IMaker<T> Create<T>(IClock clock) where T : new() => null!;

            // An internal method: the metadata of the module has no symbol of it, so the importer checks the module info
            [IocFactory(ServiceLifetime.Singleton, Key = "internal")]
            internal static IMaker<T> CreateInternal<T>() where T : struct => null!;
        }

        // An asynchronous open registration
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
        public sealed class Loader<T> : ILoader<T>
        {
            [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string Types = Usings + """
        namespace App
        {
            public sealed class Order;
            internal sealed class Secret;
        }
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source, string name, bool generate = true)
    {
        GeneratorRunOptions options = new() { AssemblyName = name };
        return generate
            ? SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, options)
            : SourceGeneratorTestHelper.CompileReference<FakeGenerator>(source, options);
    }

    private static GeneratorTestResult Run(IEnumerable<MetadataReference> references, params string[] sources)
        => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(sources, Options with { References = references });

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

    private const string Services = """
                public partial Lib.IHandler<Order> Handler { get; }
                internal partial Lib.IHandler<Secret> SecretHandler { get; }
                public partial Lib.IStore<string, int> Store { get; }
                public partial IEnumerable<Lib.IStore<string, int>> Stores { get; }
                public partial Lib.IMaker<Order> Maker { get; }
                [IocInject(Key = "internal")] public partial Lib.IMaker<int> InternalMaker { get; }
                public partial Task<Lib.ILoader<Order>> Loader { get; }
        """;

    private const string Demands = """
        [assembly: IocDiscover(typeof(Lib.IHandler<App.Order>))]
        [assembly: IocDiscover(typeof(Lib.IStore<string, int>))]
        [assembly: IocDiscover(typeof(IEnumerable<Lib.IStore<string, int>>))]
        [assembly: IocDiscover(typeof(Lib.IMaker<App.Order>))]
        [assembly: IocDiscover(typeof(Task<Lib.ILoader<App.Order>>))]

        """;

    [Test]
    public async Task Container_ImportedOpenRegistrations_ClosedWithTheGenericEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Types, Container(Services));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;

        // The internal Store<string, int> is erased: its Type and its collection come from the generic entries of its owner
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(source, @"__IocModule\.Type_Store_\w+<global::System\.String, global::System\.Int32>\(\)")).IsTrue();
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(source, @"__IocModule\.Wrap_IEnumerable_\w+<global::System\.String, global::System\.Int32>\(")).IsTrue();
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Create_", "__CreateAsync_"));
    }

    [Test]
    public async Task Container_ImportedOpenRegistrations_ProjectReferenceGivesTheSameCode()
    {
        // A DLL reference (a command-line build) and a project reference (an IDE) give the same code
        ReferencedAssembly lib = Compile(Library, "Lib");

        string image = Run([lib.Image], Import, Types, Container(Services)).GetGeneratedSource(ContainerHint)!;
        string project = Run([lib.CompilationReference], Import, Types, Container(Services)).GetGeneratedSource(ContainerHint)!;

        await Assert.That(project).IsEqualTo(image);
    }

    [Test]
    public async Task ServiceCollectionExtension_ImportedOpenRegistrations_ClosedWithTheGenericEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Usings + Import + Extension + Demands, Types);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ExtensionHint)!, [], "__Create_"));
    }

    [Test]
    [Arguments("public partial Lib.IHandler<int> Handler { get; }", "Lib.IHandler<System.Int32>")]
    [Arguments("public partial Lib.IStore<string, string> Store { get; }", "Lib.IStore<System.String, System.String>")]
    [Arguments("public partial Lib.IMaker<string> Maker { get; }", "Lib.IMaker<System.String>")]
    [Arguments("[IocInject(Key = \"internal\")] public partial Lib.IMaker<string> Maker { get; }", "Lib.IMaker<System.String> (Key: \"internal\")")]
    public async Task Container_TypeArgumentDoesNotFitAConstraintOfAnImportedOpenRegistration_NoDerivedRegistration(string member, string missing)
    {
        // class (from the symbol), struct (from the module info: Store is internal), new() of a generic factory method,
        // and struct of an internal generic factory method (from the module info)
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Types, Container(member));

        Diagnostic diagnostic = result.ReportedDiagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("SGIOC402");
        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Contains($"'{missing}'");
    }

    [Test]
    public async Task Container_DemandOfTheModuleWithAnInaccessibleTypeArgument_ImporterDoesNotCloseIt()
    {
        // The module closes IHandler<Hidden> itself (a later slice): the importer cannot write Hidden
        ReferencedAssembly lib = Compile(Library.Replace("namespace Lib;", "[assembly: IocDiscover(typeof(Lib.IHandler<Lib.Hidden>))]\n\nnamespace Lib;\n\ninternal sealed class Hidden;"), "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Types, Container(string.Empty));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).DoesNotContain("__IocModule.Create_Handler_");
    }

    [Test]
    public async Task Container_LocalConcreteRegistrationOfTheSameClosedType_SuppressesTheImportedOpenRegistration()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run(
            [lib.Image],
            Import,
            Types,
            Usings + """
                [assembly: IocRegisterFor(typeof(Lib.Handler<App.Order>), ServiceLifetime.Scoped, ServiceTypes = [typeof(Lib.IHandler<App.Order>)])]
                """,
            Container("        public partial Lib.IHandler<Order> Handler { get; }"));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source).Contains("new global::Lib.Handler<global::App.Order>(");
        await Assert.That(source).DoesNotContain("__IocModule.Create_Handler_");
    }

    [Test]
    public async Task SGIOC004_ResolveCallWithAFileTypeThatAnImportedOpenRegistrationMatches_Reported()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + Extension + Import + """
            namespace App
            {
                public static class Calls
                {
                    public static void Run(IServiceProvider sp) { sp.GetService<{|SGIOC004:Lib.IHandler<FileOnly>|}>(); }
                }

                file sealed class FileOnly;
            }
            """]);
        GeneratorTestResult result = Run([lib.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        string message = result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).StartsWith("'Lib.IHandler<App.FileOnly>' cannot be a service type of 'Lib.Handler<>");
        await Assert.That(message).EndsWith("': it uses a file type");
    }

    [Test]
    public async Task SGIOC004_FileTypeDoesNotFitTheConstraintsInTheModuleInfo_NotReported()
    {
        // CreateInternal<T> needs a struct. The importer has no symbol of the internal method: the module info decides
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Usings + Extension + Import + """
            namespace App
            {
                public static class Calls
                {
                    public static void Run(IServiceProvider sp) { sp.GetKeyedService<Lib.IMaker<FileOnly>>("internal"); }
                }

                file sealed class FileOnly;
            }
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
    }

    [Test]
    public async Task SGIOC205_ImporterRegistersTheSameOpenRegistration_Reported()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([
            "[assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))|}]\n",
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Handler<>), ServiceLifetime.Scoped, ServiceTypes = [typeof(Lib.IHandler<>)])]\n",
            Types,
            Container("        public partial Lib.IHandler<Order> Handler { get; }")]);
        GeneratorTestResult result = Run([lib.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC204_PatternServiceTypeFromAnUnreferencedAssembly_ReportedWithoutACrash()
    {
        // A hand-written module info of an open registration whose service type pattern is in an assembly that the importer does not reference
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Store§1","assembly":"A"},"lifetime":"Singleton","serviceTypes":[{"definition":"X.IExtra§1","assembly":"X","arguments":[{"parameter":0}]}],"typeParameters":[{"name":"T","constraints":[]}],"entry":"Create_Store"}]}""".Replace('§', (char)96);
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json, quote: true) + ")] public static class AModule__IocModuleInfo; public sealed class Store<T>; }",
            "A",
            generate: false);

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(["[assembly: {|SGIOC204:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n", Container(string.Empty)]);
        GeneratorTestResult result = Run([a.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).Contains("'X.IExtra");
    }

    [Test]
    public async Task SGIOC206_OwnedTypeEntryMissingInTheModuleInfo_Reported()
    {
        // A hand-written module info of an internal open registration without the type entry of its implementation type
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Store§1","assembly":"A","accessible":false},"lifetime":"Singleton","serviceTypes":[{"definition":"A.IStore§1","assembly":"A","arguments":[{"parameter":0}]}],"typeParameters":[{"name":"T","constraints":[]}],"entry":"Create_Store"}]}""".Replace('§', (char)96);
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json, quote: true) + ")] public static class AModule__IocModuleInfo; public interface IStore<T>; internal sealed class Store<T> : IStore<T>; }",
            "A",
            generate: false);

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(["[assembly: {|SGIOC206:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n", Container(string.Empty)]);
        GeneratorTestResult result = Run([a.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).Contains("'types' has no entry for 'A.Store<T>'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Container_ImportedOpenRegistrations_SameInputGivesTheSameOutput()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Types, Container(Services)], Options with { References = [lib.Image] });
    }
}
