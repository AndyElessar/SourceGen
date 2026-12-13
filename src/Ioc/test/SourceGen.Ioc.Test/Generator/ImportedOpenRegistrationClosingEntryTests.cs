using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The closing entries of a module for the open registrations of a module that it imports: the module closes them with
/// its own inaccessible types, and each closing entry calls the generic construction entry of the other module
/// (Module.Output.spec, "Closing entry").
/// </summary>
public class ImportedOpenRegistrationClosingEntryTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    // The module of the open registrations
    private const string Library = Usings + """
        namespace Lib;

        public interface IClock;
        public interface IHandler<T>;
        public interface ISource<T>;
        public interface IMaker<T>;
        public interface ILoader<T>;
        public interface IStore<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // Optional dependencies: the closing entry passes the flag and the value on to the generic entry
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
        public sealed class Handler<T>(IClock clock, ISource<T>? source = null, int retries = 3) : IHandler<T>;

        public static class Makers
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IMaker<T> Create<T>(IClock clock) => null!;
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
        public sealed class Loader<T> : ILoader<T>
        {
            [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
        }

        // An internal implementation type: the closing would need a type with inaccessible nodes of both modules
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
        internal sealed class Store<T> : IStore<T>;

        [IocModule]
        public partial class LibModule;
        """;

    // The module that closes them with its internal type
    private const string Middle = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocDiscover(typeof(Lib.IHandler<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Lib.IMaker<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Task<Lib.ILoader<Mid.Hidden>>))]

        namespace Mid;

        internal sealed class Hidden;

        [IocModule]
        public partial class MidModule;
        """;

    private const string StoreDemand = "[assembly: SourceGen.Ioc.IocDiscover(typeof(Lib.IStore<Mid.Hidden>))]\n";

    private const string HintName = "Mid.MidModule-IocModule.g.cs";

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string Container = Usings + """
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
        }
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static (ReferencedAssembly Lib, ReferencedAssembly Mid) Compile(string middle = Middle, string library = Library)
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(library, new GeneratorRunOptions { AssemblyName = "Lib" });
        ReferencedAssembly mid = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(middle, new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
        return (lib, mid);
    }

    private static GeneratorTestResult Run((ReferencedAssembly Lib, ReferencedAssembly Mid) modules, params string[] sources)
        => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(sources, Options with { References = [modules.Lib.Image, modules.Mid.Image] });

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Mid.MidModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_ClosingEntryCallsItsGenericEntry()
    {
        GeneratorTestResult result = Compile().Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_ModuleInfoHasTheDerivedRegistrations()
    {
        ModuleInfo info = Info(Compile(Middle.Replace("[assembly: IocImportModule", StoreDemand + "[assembly: IocImportModule")).Mid.Result);

        // Only the derived registrations of this module: none of Lib itself. Store<Hidden> needs a type with an
        // inaccessible node of Lib, so the module does not output it
        await Assert.That(info.Definitions.All(static d => d.Derived)).IsTrue();
        await Assert.That(info.Definitions.Select(static d => d.Id.Member is { } member ? $"{d.Id.Type.SortName}.{member}" : d.Id.Type.SortName))
            .IsEquivalentTo(["Lib.Handler`1<Mid.Hidden>", "Lib.Loader`1<Mid.Hidden>", "Lib.Makers.Create"]);
        await Assert.That(info.Definitions.Single(static d => d.Id.Member is not null).Id.Arguments!.Single().SortName).IsEqualTo("Mid.Hidden");
        await Assert.That(info.Definitions.Single(static d => d.Id.Type.SortName == "Lib.Loader`1<Mid.Hidden>").Async).IsTrue();
        await Assert.That(info.Imports.Select(static i => i.SortName)).IsEquivalentTo(["Lib.LibModule"]);
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_CreatedWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(), Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Create_", "__CreateAsync_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_RegisteredWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(), Usings + Import + Extension);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).Contains("global::Mid.MidModule.__IocModule.Create_Handler_");
        await Assert.That(source).DoesNotContain("global::Lib.LibModule.__IocModule.Create_Handler_");
    }

    [Test]
    public async Task SGIOC405_ClosingNeedsInaccessibleNodesOfBothModules_ReportedInTheCompositionRoot()
    {
        // The module does not support a closing whose types have inaccessible nodes of the imported module too
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Import, Container.Replace("partial class AppContainer", "partial class {|SGIOC405:AppContainer|}")]);
        GeneratorTestResult result = Run(Compile(Middle.Replace("[assembly: IocImportModule", StoreDemand + "[assembly: IocImportModule")), [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("'Lib.Store<> [module Lib.LibModule]' must be closed with 'Mid.Hidden', which is not accessible from this assembly");
    }

    [Test]
    public async Task Module_OptionalStructDependencyThatIsNotSupplied_ClosingEntryKeepsTheDefaultValue()
    {
        // The composition root passes false and null for a missing optional dependency. The closing entry does not
        // cast null to the struct: the generic entry of Lib then uses the default value
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(library: Library
            .Replace("public interface IClock;", "public interface IClock;\npublic readonly struct Box<T>;")
            .Replace("ISource<T>? source = null, int retries = 3", "Box<T> box = default"));
        using MemoryStream libStream = new();
        using MemoryStream midStream = new();
        await Assert.That(lib.Result.OutputCompilation.Emit(libStream).Success).IsTrue();
        await Assert.That(mid.Result.OutputCompilation.Emit(midStream).Success).IsTrue();
        AssemblyLoadContext context = new("ClosingEntry", isCollectible: true);
        try
        {
            libStream.Position = 0;
            Assembly libAssembly = context.LoadFromStream(libStream);
            context.Resolving += (_, name) => name.Name == "Lib" ? libAssembly : null;
            midStream.Position = 0;
            Assembly midAssembly = context.LoadFromStream(midStream);
            MethodInfo entry = midAssembly.GetType("Mid.MidModule+__IocModule")!.GetMethods().Single(static m => m.Name.StartsWith("Create_Handler_", StringComparison.Ordinal));

            object? instance = entry.Invoke(null, [null, false, null]);

            await Assert.That(instance?.GetType().FullName).StartsWith("Lib.Handler`1[[Mid.Hidden");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Container_OptionalDependencyThatIsSupplied_ClosingEntryGetsTheFlag()
    {
        // Lib registers ISource<>: Mid closes it with Hidden too, and the composition root supplies it to Handler<Hidden>
        GeneratorTestResult result = Run(
            Compile(library: Library.Replace("public static class Makers", "[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISource<>)])]\npublic sealed class Source<T> : ISource<T>;\n\npublic static class Makers")),
            Import,
            Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(result.GetGeneratedSource(ContainerHint)!, @"Mid\.MidModule\.__IocModule\.Create_Handler_\w+\([^;]*\), true, ")).IsTrue();
    }

    [Test]
    public async Task Module_OptionalDependencyOfATypeParameter_ClosingEntriesPassItOnWithoutNullableWarnings()
    {
        // The value parameter of the closing entry is annotated, and the one of the generic entry is a type parameter
        const string library = Usings + """
            namespace Lib;

            public interface IClock;
            public interface IPair<T1, T2>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPair<,>)], Decorators = [typeof(Logging<,>)])]
            public sealed class Pair<T1, T2>(T2? value = null) : IPair<T1, T2> where T2 : class;

            public sealed class Logging<A, B>(IPair<A, B> inner, B? extra = null) : IPair<A, B> where B : class;

            [IocModule]
            public partial class LibModule;
            """;
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IPair<Mid.Hidden, Lib.IClock>))]

            namespace Mid;

            internal sealed class Hidden;

            [IocModule]
            public partial class MidModule;
            """;
        GeneratorTestResult result = Compile(middle, library).Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Container_ImportsBothModules_NoSGIOC205()
    {
        // Lib has the open registration, Mid has the derived registration: two definitions with other identities
        GeneratorTestResult result = Run(Compile(), "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n" + Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_SameInputGivesTheSameOutput()
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Library, new GeneratorRunOptions { AssemblyName = "Lib" });

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Middle], new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_SameInputGivesTheSameOutput()
    {
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile();

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container], Options with { References = [lib.Image, mid.Image] });
    }
}
