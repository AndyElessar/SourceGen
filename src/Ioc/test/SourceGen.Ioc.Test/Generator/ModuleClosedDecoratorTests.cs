using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The closed decorators of the module output: a derived registration that the module closes itself, and a concrete
/// registration whose generic decorator gets a type argument that another assembly cannot write. Each closed decorator
/// has a non-generic decorator entry. For an open registration of an imported module, the entry calls the generic
/// decorator entry of that module (Module.Output.spec, "Closing entry", "Decorator entry").
/// </summary>
public class ModuleClosedDecoratorTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Module = Usings + """
        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface ILog;
            public interface IHandler<T>;
            internal sealed class Dto;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            // Closing Handler<Dto> gives a derived registration with Logging<Dto> and DtoOnly
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Decorators = [typeof(Logging<>), typeof(DtoOnly)])]
            public sealed class Handler<T> : IHandler<T>;

            public sealed class Logging<Q>(IHandler<Q> inner, ILog log, [ServiceKey] string? key = null) : IHandler<Q>;

            internal sealed class DtoOnly(IHandler<Dto> inner) : IHandler<Dto>
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            internal sealed class Consumer(Task<IHandler<Dto>> handler);

            // The mapping of a concrete registration gives Logging<Dto>
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<Dto>)], Key = "concrete", Decorators = [typeof(Logging<>)])]
            internal sealed class DtoHandler : IHandler<Dto>;

            [IocRegister(ServiceLifetime.Singleton)]
            internal sealed class KeyedConsumer([IocInject(Key = "concrete")] IHandler<Dto> handler);
        }
        """;

    private const string HintName = "Mod.ModModule-IocModule.g.cs";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string Container = Usings + """
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial Mod.ILog Log { get; }
            }
        }
        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ModuleInfo Info(GeneratorTestResult result, string carrier)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName(carrier)!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    private static string Chains(ModuleDecorator decorator) => string.Join(",", decorator.Chains.Select(static c => $"{c.Service}:{c.Inner}"));

    [Test]
    public async Task Module_DerivedAndConcreteRegistrationsWithClosedDecorators_HaveNonGenericDecoratorEntries()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Module]);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Decorate_"));
    }

    [Test]
    public async Task Module_DerivedAndConcreteRegistrationsWithClosedDecorators_ModuleInfoHasTheClosedDecorators()
    {
        ModuleInfo info = Info(SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Module]), "Mod.ModModule__IocModuleInfo");

        // The derived registration has the closed decorators of its mapping, with non-generic entries
        ModuleDefinition derived = info.Definitions.Single(static d => d.Derived);
        await Assert.That(derived.Id.Type.SortName).IsEqualTo("Mod.Handler`1<Mod.Dto>");
        await Assert.That(derived.Decorators.Select(static d => d.Type.SortName)).IsEquivalentTo(["Mod.Logging`1<Mod.Dto>", "Mod.DtoOnly"]);
        await Assert.That(derived.Decorators.All(static d => d.TypeParameters is null)).IsTrue();
        await Assert.That(derived.Decorators.Select(Chains)).IsEquivalentTo(["0:0", "0:0"]);
        await Assert.That(derived.Decorators[1].Async).IsTrue();

        // The concrete registration has the same closed decorator and its entry. The open registration keeps the generic one
        ModuleDefinition concrete = info.Definitions.Single(static d => d.Id.Type.SortName == "Mod.DtoHandler");
        await Assert.That(concrete.Decorators.Single().Type.SortName).IsEqualTo("Mod.Logging`1<Mod.Dto>");
        await Assert.That(concrete.Decorators.Single().Entry).IsEqualTo(derived.Decorators[0].Entry);
        ModuleDefinition open = info.Definitions.Single(static d => d.Id.Type.SortName == "Mod.Handler`1");
        await Assert.That(open.Decorators[0].TypeParameters).IsNotNull();
        await Assert.That(open.Decorators[0].Entry).IsNotEqualTo(derived.Decorators[0].Entry);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Importer_DerivedAndConcreteRegistrationsWithClosedDecorators_CallTheClosedDecoratorEntries(bool extension)
    {
        ReferencedAssembly mod = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Module, new GeneratorRunOptions { AssemblyName = "Mod" });

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Mod.ModModule))]\n" + (extension ? Extension : string.Empty), Container],
            Options with { References = [mod.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(extension ? ExtensionHint : ContainerHint)!;
        ModuleInfo info = Info(mod.Result, "Mod.ModModule__IocModuleInfo");
        foreach(ModuleDecorator decorator in info.Definitions.Where(static d => !d.Id.Type.SortName.StartsWith("Mod.Handler`1<", StringComparison.Ordinal) || d.Derived).SelectMany(static d => d.Decorators).Where(static d => d.TypeParameters is null))
        {
            await Assert.That(source).Contains($"__IocModule.{decorator.Entry}(");
        }
    }

    // The module of the open registrations
    private const string Library = Usings + """
        namespace Lib;

        public interface ILog;
        public interface IHandler<T>;
        public interface IStore<T>;
        public interface ISource<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
        public sealed class Log : ILog;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "k", Decorators = [typeof(Logging<>)])]
        public sealed class Handler<T> : IHandler<T>;

        // An optional dependency and a [ServiceKey] parameter: the decorator entry passes them on
        public sealed class Logging<Q>(IHandler<Q> inner, ILog log, ISource<Q>? source = null, [ServiceKey] string? key = null) : IHandler<Q>;

        // An internal decorator: the closed decorator has an inaccessible node of Lib and one of the module that closes it
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)], Decorators = [typeof(Audit<>)])]
        public sealed class Store<T> : IStore<T>;

        internal sealed class Audit<Q>(IStore<Q> inner) : IStore<Q>;

        [IocModule]
        public partial class LibModule;
        """;

    // The module that closes them with its internal type
    private const string Middle = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocDiscover(typeof(Lib.IHandler<Mid.Hidden>), Key = "k")]

        namespace Mid;

        internal sealed class Hidden;

        [IocModule]
        public partial class MidModule;
        """;

    private static (ReferencedAssembly Lib, ReferencedAssembly Mid) Compile(string middle = Middle)
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Library, new GeneratorRunOptions { AssemblyName = "Lib" });
        ReferencedAssembly mid = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(middle, new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
        return (lib, mid);
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModuleWithADecorator_DecoratorEntryCallsItsGenericDecoratorEntry()
    {
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile();

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await mid.Result.VerifyCompilableAsync();
        string source = mid.Result.GetGeneratedSource("Mid.MidModule-IocModule.g.cs")!;
        await Assert.That(Regex.IsMatch(source, @"global::Lib\.LibModule\.__IocModule\.Decorate_Logging_[0-9a-f]{8}<global::Mid\.Hidden>\(")).IsTrue();
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "Decorate_"));

        // The composition root uses the derived registration and its closed decorator
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n" + Extension, Container.Replace("Mod.ILog", "Lib.ILog")],
            Options with { References = [lib.Image, mid.Image] });
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        ModuleDecorator closed = Info(mid.Result, "Mid.MidModule__IocModuleInfo").Definitions.Single().Decorators.Single();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains($"global::Mid.MidModule.__IocModule.{closed.Entry}(");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains($"global::Mid.MidModule.__IocModule.{closed.Entry}(");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Importer_ClosingNeedsAnInternalDecoratorOfTheImportedModule_DecoratorEntryGivesTheLayerAsObject(bool extension)
    {
        // Mid cannot write Audit<Hidden>: its decorator entry returns the layer of the entry of Lib as an object
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(Middle.Replace("namespace Mid;", "[assembly: IocDiscover(typeof(Lib.IStore<Mid.Hidden>))]\n\nnamespace Mid;"));

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await mid.Result.VerifyCompilableAsync();
        ModuleInfo info = Info(mid.Result, "Mid.MidModule__IocModuleInfo");
        await Assert.That(info.Definitions.Select(static d => d.Id.Type.SortName)).IsEquivalentTo(["Lib.Handler`1<Mid.Hidden>", "Lib.Store`1<Mid.Hidden>"]);
        ModuleDecorator audit = info.Definitions.Single(static d => d.Id.Type.SortName == "Lib.Store`1<Mid.Hidden>").Decorators.Single();
        await Assert.That(audit.Type.SortName).IsEqualTo("Lib.Audit`1<Mid.Hidden>");
        await Assert.That(Regex.IsMatch(
            mid.Result.GetGeneratedSource("Mid.MidModule-IocModule.g.cs")!,
            $@"public static object {audit.Entry}\(object a0\)\s*\{{\s*object instance = global::Lib\.LibModule\.__IocModule\.Decorate_Audit_[0-9a-f]{{8}}<global::Mid\.Hidden>\(\(global::Lib\.IStore<global::Mid\.Hidden>\)a0\);")).IsTrue();

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n" + (extension ? Extension : string.Empty), Container.Replace("Mod.ILog", "Lib.ILog")],
            Options with { References = [lib.Image, mid.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(extension ? ExtensionHint : ContainerHint)).Contains($"global::Mid.MidModule.__IocModule.{audit.Entry}(");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Importer_SameClosedDecoratorFromAnImportedModuleAndFromThisAssembly_EachHasItsOwnEntry(bool extension)
    {
        // Lib sees its internal injection method, Mid does not: Mid closes Lib.Logging<Hidden> for the open registration
        // of Lib with the dependencies of Lib, and for its own concrete registration with the dependencies that it sees
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Usings + """
            namespace Lib;

            public interface ILog;
            public interface IHandler<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "k", Decorators = [typeof(Logging<>)])]
            public sealed class Handler<T> : IHandler<T>;

            public sealed class Logging<Q>(IHandler<Q> inner) : IHandler<Q>
            {
                [IocInject] internal void Init(ILog log) { }
            }

            [IocModule]
            public partial class LibModule;
            """, new GeneratorRunOptions { AssemblyName = "Lib" });
        ReferencedAssembly mid = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IHandler<Mid.Hidden>), Key = "k")]
            [assembly: IocDiscover(typeof(Lib.IHandler<Mid.Hidden>))]

            namespace Mid;

            internal sealed class Hidden;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHandler<Hidden>)], Decorators = [typeof(Lib.Logging<>)])]
            internal sealed class HiddenHandler : Lib.IHandler<Hidden>;

            [IocModule]
            public partial class MidModule;
            """, new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        ModuleInfo info = Info(mid.Result, "Mid.MidModule__IocModuleInfo");
        ModuleDecorator[] closed = [.. info.Definitions.Select(static d => d.Decorators.Single())];
        await Assert.That(closed.Select(static d => d.Type.SortName).Distinct()).IsEquivalentTo(["Lib.Logging`1<Mid.Hidden>"]);
        await Assert.That(closed.Select(static d => d.Entry).Distinct().Count()).IsEqualTo(2);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n" + (extension ? Extension : string.Empty), Container.Replace("Mod.ILog", "Lib.ILog")],
            Options with { References = [lib.Image, mid.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Importer_ClosedDecoratorWithAnInheritKeyInnerParameter_CallsTheClosedEntry()
    {
        // The closed decorator of a keyed concrete registration: the inner parameter has no key in the module info
        ReferencedAssembly mod = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Usings + """
            namespace Mod
            {
                [IocModule]
                public partial class ModModule;

                public interface ILog;
                public interface IHandler<T>;
                internal sealed class Dto;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
                public sealed class Log : ILog;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<Dto>)], Key = "k", Decorators = [typeof(Keyed<>)])]
                internal sealed class KeyedHandler : IHandler<Dto>;

                public sealed class Keyed<Q>([IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] IHandler<Q> inner, [IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] ILog? log = null) : IHandler<Q>;

                [IocRegister(ServiceLifetime.Singleton)]
                internal sealed class Consumer([IocInject(Key = "k")] IHandler<Dto> handler);
            }
            """, new GeneratorRunOptions { AssemblyName = "Mod" });
        ModuleDecorator decorator = Info(mod.Result, "Mod.ModModule__IocModuleInfo").Definitions.Single(static d => d.Id.Type.SortName == "Mod.KeyedHandler").Decorators.Single();
        await Assert.That(decorator.Type.SortName).IsEqualTo("Mod.Keyed`1<Mod.Dto>");
        await Assert.That(decorator.Dependencies.Select(static d => d.Key?.Text)).IsEquivalentTo([null, "k"]);
        await Assert.That(Chains(decorator)).IsEqualTo("0:0");

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Mod.ModModule))]\n", Container],
            Options with { References = [mod.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains($"__IocModule.{decorator.Entry}(inner, false, default(global::Mod.ILog)!)");
    }

    [Test]
    public async Task Module_ClosedDecoratorsDeterministic()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Module]);
    }
}
