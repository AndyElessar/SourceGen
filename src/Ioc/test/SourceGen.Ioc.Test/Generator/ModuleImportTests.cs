using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The read sequence of the importer and the import problems (Module.Output.spec, "Import rules", "Read sequence";
/// Diagnostics.spec, "Import problems", SGIOC104; ADR IocRewrite/0032). The imported definitions do not enter a view yet.
/// </summary>
public class ModuleImportTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string Container = """
        using SourceGen.Ioc;

        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
        }

        """;

    private const string PrivateContainer = """
        using SourceGen.Ioc;

        namespace App
        {
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            public partial class PrivateContainer;
        }

        """;

    private const string ContainerHint = "App.AppContainer.g.cs";
    private const string PrivateHint = "App.PrivateContainer.g.cs";
    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";
    private const string ModuleHint = "App.AppModule-IocModule.g.cs";

    // A partial accessor has no implementation when its container is not generated
    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    /// <summary>A module that the generator builds, with one registration.</summary>
    private static string ModuleSource(string ns, string name) => Usings + $$"""
        namespace {{ns}};

        public interface I{{name}}Service;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(I{{name}}Service)])]
        public sealed class {{name}}Service : I{{name}}Service;

        [IocModule]
        public partial class {{name}}Module;
        """;

    /// <summary>A module class with a carrier type that the test writes, so that the module info can be anything.</summary>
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

    /// <summary>Compiles a referenced assembly. Without the generator, a module class has no carrier type.</summary>
    private static ReferencedAssembly Library(string source, string name, bool generate = true, params MetadataReference[] references)
    {
        GeneratorRunOptions options = new() { AssemblyName = name, References = references };
        return generate
            ? SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, options)
            : SourceGeneratorTestHelper.CompileReference<FakeGenerator>(source, options);
    }

    private static async Task<GeneratorTestResult> RunAsync(IEnumerable<MetadataReference> references, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = references });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("App.AppModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    // A public key for public signing: two versions of a strong-named assembly with one simple name can be referenced side by side
    private static readonly System.Collections.Immutable.ImmutableArray<byte> PublicKey = [.. typeof(Compilation).Assembly.GetName().GetPublicKey()!];

    /// <summary>A library with a strong name and <paramref name="version"/>, built with the generator.</summary>
    private static MetadataReference SignedLibrary(string source, string name, string version, params MetadataReference[] references)
    {
        GeneratorRunOptions options = new() { AssemblyName = name, References = references };
        CSharpCompilation compilation = SourceGeneratorTestHelper.CreateCompilation([source, $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]"], options);
        compilation = compilation.WithOptions(compilation.Options.WithPublicSign(true).WithCryptoPublicKey(PublicKey));
        GeneratorDriver driver = SourceGeneratorTestHelper.CreateDriver(new IocSourceGenerator(), options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);
        using MemoryStream stream = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emit = output.Emit(stream);
        if(!emit.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        }

        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    private static MetadataReference Reference(ReferencedAssembly library, bool image) => image ? library.Image : library.CompilationReference;

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Import_ModuleOfAReferencedAssembly_NoDiagnosticAndOutputsGenerated(bool image)
    {
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib");

        GeneratorTestResult result = await RunAsync(
            [Reference(lib, image)],
            Usings + Extension + "[assembly: IocImportModule(typeof(Lib.LibModule))]\n",
            Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNotNull();
    }

    [Test]
    public async Task Import_ModuleOutput_WritesTheImportsOfTheAssemblyScopeInTheirOrder()
    {
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib");
        ReferencedAssembly zed = Library(ModuleSource("Zed", "Zed"), "Zed");
        ReferencedAssembly other = Library(ModuleSource("Other", "Other"), "Other");

        // The same module twice gives one item. The import of an ExplicitOnly container is not in the list
        GeneratorTestResult result = await RunAsync(
            [lib.Image, zed.Image, other.Image],
            Usings + """
                [assembly: IocImportModule(typeof(Zed.ZedModule))]

                namespace App
                {
                    [IocModule]
                    [IocImportModule(typeof(Lib.LibModule))]
                    public partial class AppModule;

                    [IocContainer(IntegrateServiceProvider = false)]
                    [IocImportModule(typeof(Lib.LibModule))]
                    public partial class AppContainer;

                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [IocImportModule(typeof(Other.OtherModule))]
                    public partial class PrivateContainer;
                }
                """);

        await result.VerifyCompilableAsync();
        ModuleInfo info = Info(result);
        await Assert.That(info.Imports.Count).IsEqualTo(2);
        await Assert.That(info.Imports[0]).IsEqualTo(new NamedTypeRef("Lib", "Lib.LibModule", null, true));
        await Assert.That(info.Imports[1]).IsEqualTo(new NamedTypeRef("Zed", "Zed.ZedModule", null, true));
        // An ExplicitOnly container can import the module of another assembly
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNotNull();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SGIOC201_ModuleWithoutCarrierType_ReportedAndAssemblyOutputsNotGenerated(bool image)
    {
        // The module project has errors, or its generator has not run: the class has IocModuleAttribute and no carrier type
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [Reference(lib, image)],
            Usings + Extension + "[assembly: {|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]\n",
            Container,
            PrivateContainer,
            """
            namespace App
            {
                [SourceGen.Ioc.IocModule]
                public partial class AppModule;
            }
            """);

        await Assert.That(Message(result, "SGIOC201")).IsEqualTo("'Lib.LibModule' has no module information; it is not an [IocModule] class or its project has errors");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ModuleHint)).IsNull();
        // An ExplicitOnly container does not see the imports of the assembly scope
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC201_TypeIsNotAModule_Reported()
    {
        ReferencedAssembly lib = Library("namespace Lib; public class Plain;", "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + """
                [assembly: {|SGIOC201:IocImportModule(typeof(Lib.Plain))|}]
                [assembly: {|SGIOC201:IocImportModule(typeof(App.Local))|}]

                namespace App
                {
                    public class Local;
                }
                """,
            Container);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray()).IsEquivalentTo(
            [
                "'App.Local' has no module information; it is not an [IocModule] class or its project has errors",
                "'Lib.Plain' has no module information; it is not an [IocModule] class or its project has errors",
            ]);
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC202_UnknownVersion_Reported()
    {
        ReferencedAssembly lib = Library(HandWritten("Lib", "LibModule", """{"version":2,"definitions":"not read"}"""), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + "[assembly: {|SGIOC202:IocImportModule(typeof(Lib.LibModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC202")).IsEqualTo("Module 'Lib.LibModule' uses module information version '2', which this version of SourceGen.Ioc cannot read; rebuild it with the same version");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC206_MalformedModuleInfo_ReportedWithTheReasonOfTheReader()
    {
        const string json = """{"version":1,"definitions":3}""";
        ReferencedAssembly lib = Library(HandWritten("Lib", "LibModule", json), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + "[assembly: {|SGIOC206:IocImportModule(typeof(Lib.LibModule))|}]\n",
            Container);

        string reason = ModuleInfoReader.Read(json).Error!;
        await Assert.That(Message(result, "SGIOC206")).IsEqualTo($"Module 'Lib.LibModule' has module information that cannot be read: {reason}; rebuild it with the same version of SourceGen.Ioc");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC203_ModulesImportEachOther_ReportedWithThePath()
    {
        // Two assemblies cannot reference each other, but their module info can name each other
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"B.BModule","assembly":"B"}]}"""), "A", generate: false);
        ReferencedAssembly b = Library(HandWritten("B", "BModule", """{"version":1,"imports":[{"definition":"A.AModule","assembly":"A"}]}"""), "B", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image],
            Usings + "[assembly: {|SGIOC203:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC203")).IsEqualTo("Modules import each other in a cycle: A.AModule → B.BModule → A.AModule");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC203_ModuleImportsItself_Reported()
    {
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"A.AModule","assembly":"A"}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            Usings + "[assembly: {|SGIOC203:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC203")).IsEqualTo("Modules import each other in a cycle: A.AModule → A.AModule");
    }

    [Test]
    [Arguments("C", "C.CModule")]
    [Arguments("Lib", "Lib.Missing")]
    public async Task SGIOC204_IndirectImportCannotBeResolved_Reported(string assembly, string definition)
    {
        // The assembly is not referenced, or it does not define the type
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib");
        ReferencedAssembly a = Library(HandWritten("A", "AModule", $$"""{"version":1,"imports":[{"definition":"{{definition}}","assembly":"{{assembly}}"}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, lib.Image],
            Usings + "[assembly: {|SGIOC204:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC204")).IsEqualTo($"Module 'A.AModule' needs '{definition}' from assembly '{assembly}', which is not referenced");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Import_ModuleInANamespaceThatIsAKeyword_Read()
    {
        ReferencedAssembly lib = Library(ModuleSource("@event", "Ev"), "Ev");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + "[assembly: IocImportModule(typeof(@event.EvModule))]\n",
            Container);

        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC207_ImportedModuleInTwoAssembliesWithOneName_Reported()
    {
        // The second version has an alias, so the attribute refers to the first one without ambiguity for the compiler
        MetadataReference first = SignedLibrary(ModuleSource("Lib", "Lib"), "Lib", "1.0.0.0");
        MetadataReference second = SignedLibrary(ModuleSource("Lib", "Lib"), "Lib", "2.0.0.0").WithAliases(["v2"]);

        GeneratorTestResult result = await RunAsync(
            [first, second],
            Usings + "[assembly: {|SGIOC207:IocImportModule(typeof(Lib.LibModule))|}]\n",
            Container,
            PrivateContainer);

        await Assert.That(Message(result, "SGIOC207")).IsEqualTo("'Lib.LibModule' cannot be resolved: more than one referenced assembly has the name 'Lib'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();

        // An output whose registration scope has no import problem is still generated
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC207_IndirectImportInTwoAssembliesWithOneName_Reported()
    {
        MetadataReference first = SignedLibrary(ModuleSource("Lib", "Lib"), "Lib", "1.0.0.0");
        MetadataReference second = SignedLibrary(ModuleSource("Lib", "Lib"), "Lib", "2.0.0.0").WithAliases(["v2"]);
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"Lib.LibModule","assembly":"Lib"}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, first, second],
            Usings + "[assembly: {|SGIOC207:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC207")).IsEqualTo("'Lib.LibModule' cannot be resolved: more than one referenced assembly has the name 'Lib'");
        await Assert.That(result.ReportedDiagnostics.Any(static d => d.Id is "SGIOC201" or "SGIOC204")).IsFalse();
    }

    [Test]
    public async Task SGIOC207_TypeOfTheModuleInfoInTwoAssembliesWithOneName_Reported()
    {
        // The module registers a service type of Lib. The importer references both versions of Lib
        MetadataReference first = SignedLibrary(Usings + "namespace Lib;\npublic interface IClock;", "Lib", "1.0.0.0");
        MetadataReference second = SignedLibrary(Usings + "namespace Lib;\npublic interface IClock;", "Lib", "2.0.0.0").WithAliases(["v2"]);
        ReferencedAssembly a = Library(Usings + """
            namespace A;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IClock)])]
            public sealed class Clock : Lib.IClock;

            [IocModule]
            public partial class AModule;
            """, "A", generate: true, first);

        GeneratorTestResult result = await RunAsync(
            [a.Image, first, second],
            Usings + "[assembly: {|SGIOC207:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC207")).IsEqualTo("'Lib.IClock' cannot be resolved: more than one referenced assembly has the name 'Lib'");
        await Assert.That(result.ReportedDiagnostics.Any(static d => d.Id is "SGIOC201" or "SGIOC204")).IsFalse();
    }

    [Test]
    public async Task SGIOC207_TwoAssembliesWithOneNameThatTheModuleInfoDoesNotUse_NotReported()
    {
        MetadataReference first = SignedLibrary(Usings + "namespace Lib;\npublic interface IClock;", "Lib", "1.0.0.0");
        MetadataReference second = SignedLibrary(Usings + "namespace Lib;\npublic interface IClock;", "Lib", "2.0.0.0").WithAliases(["v2"]);
        ReferencedAssembly a = Library(ModuleSource("A", "A"), "A");

        GeneratorTestResult result = await RunAsync(
            [a.Image, first, second],
            Usings + "[assembly: IocImportModule(typeof(A.AModule))]\n",
            Container);

        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Import_IndirectImportOfAForwardedType_ResolvesThroughTheForwarder(bool generate)
    {
        // The module info names the assembly that the module saw. Here that assembly forwards the type to another one
        ReferencedAssembly target = Library(ModuleSource("New", "New"), "New", generate);
        ReferencedAssembly forwarder = Library("[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(New.NewModule))]", "Old", generate: false, target.Image);
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"New.NewModule","assembly":"Old"}]}"""), "A", generate: false);

        // Without a carrier type, SGIOC201 shows that the importer found the module class through the forwarder
        string import = generate ? "IocImportModule(typeof(A.AModule))" : "{|SGIOC201:IocImportModule(typeof(A.AModule))|}";
        GeneratorTestResult result = await RunAsync(
            [a.Image, forwarder.Image, target.Image],
            Usings + $"[assembly: {import}]\n",
            Container);

        if(!generate)
        {
            await Assert.That(Message(result, "SGIOC201")).IsEqualTo("'New.NewModule' has no module information; it is not an [IocModule] class or its project has errors");
        }

        await Assert.That(result.GetGeneratedSource(ContainerHint) is not null).IsEqualTo(generate);
    }

    [Test]
    public async Task Import_ModuleOnTwoPathsInOneScope_ReportedOnceOnTheFirstAttribute()
    {
        // A and B both import C, and C has no carrier type
        ReferencedAssembly c = Library(ModuleSource("C", "C"), "C", generate: false);
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"C.CModule","assembly":"C"}]}"""), "A", generate: false);
        ReferencedAssembly b = Library(HandWritten("B", "BModule", """{"version":1,"imports":[{"definition":"C.CModule","assembly":"C"}]}"""), "B", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image, c.Image],
            Usings + """
                [assembly: {|SGIOC201:IocImportModule(typeof(A.AModule))|}]
                [assembly: IocImportModule(typeof(B.BModule))]
                """,
            Container);

        await Assert.That(Message(result, "SGIOC201")).IsEqualTo("'C.CModule' has no module information; it is not an [IocModule] class or its project has errors");
    }

    [Test]
    public async Task Import_ProblemInTwoScopes_ReportedInEachScope()
    {
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + Extension + """
                [assembly: {|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]

                namespace App
                {
                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [{|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]
                    public partial class PrivateContainer;
                }
                """,
            Container);

        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
    }

    [Test]
    public async Task Import_ProblemOnAnExplicitOnlyContainer_OnlyThatContainerNotGenerated()
    {
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + Extension + """
                namespace App
                {
                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [{|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]
                    public partial class PrivateContainer;
                }
                """,
            Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC104_AssemblyAttributeImportsTheModuleOfItsAssembly_ReportedAndAssemblyOutputsNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            [],
            Usings + Extension + """
                [assembly: {|SGIOC104:IocImportModule(typeof(App.AppModule))|}]

                namespace App
                {
                    [IocModule]
                    public partial class AppModule;
                }
                """,
            Container,
            PrivateContainer);

        await Assert.That(Message(result, "SGIOC104")).IsEqualTo("'TestAssembly' cannot import module 'App.AppModule' of its own assembly");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(ModuleHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC104_OrdinaryContainerImportsTheModuleOfItsAssembly_Reported()
    {
        GeneratorTestResult result = await RunAsync(
            [],
            Usings + """
                namespace App
                {
                    [IocModule]
                    public partial class AppModule;

                    [IocContainer(IntegrateServiceProvider = false)]
                    [{|SGIOC104:IocImportModule(typeof(AppModule))|}]
                    public partial class AppContainer;
                }
                """);

        await Assert.That(Message(result, "SGIOC104")).IsEqualTo("'App.AppContainer' cannot import module 'App.AppModule' of its own assembly");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC025_ImportOnAPlainClass_ReportedAndImportIgnored()
    {
        ReferencedAssembly lib = Library("namespace Lib; public class Plain;", "Lib", generate: false);

        // The import has no effect, so the type that is not a module gives no SGIOC201
        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + """
                namespace App
                {
                    [{|SGIOC025:IocImportModule(typeof(Lib.Plain))|}]
                    public class Plain;
                }
                """,
            Container);

        await Assert.That(Message(result, "SGIOC025")).IsEqualTo("[IocImportModule] on a class has effect only when the class has [IocModule] or [IocContainer]");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC201_NestedTypeWithTheNameOfAModule_Reported()
    {
        // A module class is a top-level type, so a nested type does not use the carrier type of Lib.Inner
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Inner") + "\npublic static class Outer { public class Inner; }", "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + "[assembly: {|SGIOC201:IocImportModule(typeof(Lib.Outer.Inner))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC201")).IsEqualTo("'Lib.Outer.Inner' has no module information; it is not an [IocModule] class or its project has errors");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC201_TypeIsNotANamedType_Reported()
    {
        GeneratorTestResult result = await RunAsync(
            [],
            Usings + "[assembly: {|SGIOC201:IocImportModule(typeof(int[]))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC201")).IsEqualTo("'int[]' has no module information; it is not an [IocModule] class or its project has errors");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Import_TypeThatDoesNotBindInsideAnArray_OnlyTheCompilerReports()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Usings + "[assembly: IocImportModule(typeof(Missing[]))]\n", Container],
            Options with { AllowedInputErrors = new HashSet<string> { "CS0246" } });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC206_ImportThatIsNotANamedType_Reported()
    {
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"array":{"definition":"B.BModule","assembly":"B"}}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            Usings + "[assembly: {|SGIOC206:IocImportModule(typeof(A.AModule))|}]\n",
            Container);

        await Assert.That(Message(result, "SGIOC206")).IsEqualTo("Module 'A.AModule' has module information that cannot be read: 'imports[0]' is not a named type; rebuild it with the same version of SourceGen.Ioc");
    }

    [Test]
    [Arguments("New.Outer+Inner", "SGIOC201", "'New.Outer.Inner' has no module information; it is not an [IocModule] class or its project has errors")]
    [Arguments("New.Outer+Missing", "SGIOC204", "Module 'A.AModule' needs 'New.Outer.Missing' from assembly 'Old', which is not referenced")]
    public async Task Import_NestedTypeThroughAForwarder_ResolvedOneLevelAtATime(string definition, string id, string message)
    {
        // The forwarder forwards only the top-level type. A nested type is never a module, so a found type gives SGIOC201
        ReferencedAssembly target = Library("namespace New; public static class Outer { public class Inner; }", "New", generate: false);
        ReferencedAssembly forwarder = Library("[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(New.Outer))]", "Old", generate: false, target.Image);
        ReferencedAssembly a = Library(HandWritten("A", "AModule", $$"""{"version":1,"imports":[{"definition":"{{definition}}","assembly":"Old"}]}"""), "A", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, forwarder.Image, target.Image],
            Usings + $"[assembly: {{|{id}:IocImportModule(typeof(A.AModule))|}}]\n",
            Container);

        await Assert.That(Message(result, id)).IsEqualTo(message);
    }

    [Test]
    public async Task Import_FailedScope_ContainersHaveNoFullCheck()
    {
        // The definitions of the module that cannot be read are missing, so the missing dependencies are not reported
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib", generate: false);

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + """
                [assembly: {|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]

                namespace App
                {
                    public interface IMissing;

                    [IocContainer(IntegrateServiceProvider = false)]
                    public partial class AppContainer
                    {
                        public partial IMissing Missing { get; }
                    }

                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [{|SGIOC201:IocImportModule(typeof(Lib.LibModule))|}]
                    public partial class PrivateContainer
                    {
                        public partial IMissing Missing { get; }
                    }
                }
                """);

        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
        await Assert.That(result.GetGeneratedSource(PrivateHint)).IsNull();
    }

    [Test]
    public async Task Import_AttributesInTwoFiles_ReportedOnTheFirstFileAlsoWhenItsPositionIsLater()
    {
        // A and B both import C, and C has no carrier type. The file path comes before the position
        ReferencedAssembly c = Library(ModuleSource("C", "C"), "C", generate: false);
        ReferencedAssembly a = Library(HandWritten("A", "AModule", """{"version":1,"imports":[{"definition":"C.CModule","assembly":"C"}]}"""), "A", generate: false);
        ReferencedAssembly b = Library(HandWritten("B", "BModule", """{"version":1,"imports":[{"definition":"C.CModule","assembly":"C"}]}"""), "B", generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image, c.Image],
            Container,
            """
            // A comment that moves the attribute of this file after the attribute of the next file
            [assembly: {|SGIOC201:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]
            """,
            "[assembly: SourceGen.Ioc.IocImportModule(typeof(B.BModule))]\n");

        await Assert.That(result.ReportedDiagnostics.Single().Location.GetLineSpan().Path).IsEqualTo(SourceGeneratorTestHelper.FilePath(1));
    }

    [Test]
    public async Task Import_Deterministic()
    {
        ReferencedAssembly lib = Library(ModuleSource("Lib", "Lib"), "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Usings + "[assembly: IocImportModule(typeof(Lib.LibModule))]\n", Container, "namespace App { [SourceGen.Ioc.IocModule] public partial class AppModule; }"],
            Options with { References = [lib.Image] });
    }
}
