using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PolyType.Roslyn;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The generic decorators and the decorators on open registrations of an imported module: the mapping that the
/// composition root decides from <c>chains</c>, the check of the constraints of a decorator, and the calls of the
/// generic decorator entries and of the type entries that belong to a decorator (Module.Json.spec, "Decorators",
/// "Type entries"; Analysis.Model.spec, "Mapping for a closed definition", "Decorator chain"; ADR IocRewrite/0029).
/// </summary>
public class ImportedGenericDecoratorTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Types = """
        namespace Lib;

        public interface ILog;
        public interface IHandler<T>;
        public interface IRepo<T>;
        internal interface IAudit<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
        public sealed class Log : ILog;

        // A concrete registration with a generic decorator: Logging<int> and Logging<string>
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<int>), typeof(IHandler<string>)], Decorators = [typeof(Logging<>)])]
        public sealed class Handler : IHandler<int>, IHandler<string>;

        // An open registration with an open generic decorator, a closed decorator, and two decorators with a constraint:
        // the importer checks the internal one with the module info and the public one with its symbol
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "open", Decorators = [typeof(Logging<>), typeof(IntOnly), typeof(Structs<>), typeof(Classes<>)])]
        public sealed class OpenHandler<T> : IHandler<T>;

        public sealed class Logging<Q>(IHandler<Q> inner, ILog log, [ServiceKey] string? key = null) : IHandler<Q>;

        public sealed class IntOnly(IHandler<int> inner) : IHandler<int>;

        internal sealed class Structs<Q>(IHandler<Q> inner) : IHandler<Q> where Q : struct;

        public sealed class Classes<Q>(IHandler<Q> inner) : IHandler<Q> where Q : class;

        // An internal asynchronous generic decorator with dependencies of an internal type that mentions its type
        // parameter, on a concrete registration and on an open registration
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "int", Decorators = [typeof(Audited<>)])]
        public sealed class IntRepo : IRepo<int>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "audited", Decorators = [typeof(Audited<>)])]
        public sealed class AuditedRepo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAudit<>)])]
        internal sealed class Audit<T> : IAudit<T>;

        internal sealed class Audited<Q>(IRepo<Q> inner, IAudit<Q> audit, Lazy<IAudit<Q>> lazy) : IRepo<Q> where Q : notnull
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        """;

    private const string Library = Usings + Types + """
        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    // The importer can close with its own internal type
    private const string Services = """
                public partial Lib.IHandler<int> HandlerInt { get; }
                public partial Lib.IHandler<string> HandlerString { get; }
                [IocInject(Key = "open")] public partial Lib.IHandler<int> OpenInt { get; }
                [IocInject(Key = "open")] public partial Lib.IHandler<string> OpenString { get; }
                [IocInject(Key = "int")] public partial Task<Lib.IRepo<int>> IntRepo { get; }
                [IocInject(Key = "audited")] internal partial Task<Lib.IRepo<Order>> AuditedRepo { get; }
        """;

    private const string Demands = """
        [assembly: IocDiscover(typeof(Lib.IHandler<int>))]
        [assembly: IocDiscover(typeof(Lib.IHandler<string>))]
        [assembly: IocDiscover(typeof(Lib.IHandler<int>), Key = "open")]
        [assembly: IocDiscover(typeof(Lib.IHandler<string>), Key = "open")]
        [assembly: IocDiscover(typeof(Task<Lib.IRepo<int>>), Key = "int")]
        [assembly: IocDiscover(typeof(Task<Lib.IRepo<App.Order>>), Key = "audited")]

        """;

    private const string Order = "namespace App { internal sealed class Order; }\n";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
        // SGIOC508 has its own tests (DiscoverWithoutOutputTests). An attribute for Task<T> closes an open registration
        // here, and the service collection extension never registers Task<T> alone
        DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC508"] = ReportDiagnostic.Suppress },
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

    private static string Container(string members) => Usings + $$"""
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
        {{members}}
            }
        }
        """;

    // An entry name ends with a hash: the call of a generic entry with its type arguments
    private static bool Calls(string source, string entry, string arguments)
        => Regex.IsMatch(source, $@"\.{entry}_[0-9a-f]{{8}}<{Regex.Escape(arguments)}>\(");

    private static async Task AssertChainsAsync(string source)
    {
        // A concrete registration: one closed decorator for each service type
        await Assert.That(Calls(source, "Decorate_Logging", "global::System.Int32")).IsTrue();
        await Assert.That(Calls(source, "Decorate_Logging", "global::System.String")).IsTrue();

        // The constraint of the internal decorator comes from the module info: only IHandler<int>. The public one
        // comes from its symbol: only IHandler<string>
        await Assert.That(Calls(source, "Decorate_Structs", "global::System.Int32")).IsTrue();
        await Assert.That(Calls(source, "Decorate_Structs", "global::System.String")).IsFalse();
        await Assert.That(Calls(source, "Decorate_Classes", "global::System.String")).IsTrue();
        await Assert.That(Calls(source, "Decorate_Classes", "global::System.Int32")).IsFalse();
        await Assert.That(Regex.IsMatch(source, @"\.Decorate_IntOnly_[0-9a-f]{8}\(")).IsTrue();

        // The generic decorator entry and its type entries get the type argument, also an internal type of the importer
        await Assert.That(Calls(source, "Decorate_Audited", "global::System.Int32")).IsTrue();
        await Assert.That(Calls(source, "Decorate_Audited", "global::App.Order")).IsTrue();
        await Assert.That(Calls(source, "Wrap_Lazy", "global::App.Order")).IsTrue();
    }

    [Test]
    public async Task Container_ImportedGenericDecorators_CalledThroughTheGenericDecoratorEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Order, Container(Services));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await AssertChainsAsync(source);
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Layer", "__CreateChain_", "__Chain_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_ImportedGenericDecorators_CalledThroughTheGenericDecoratorEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import + Extension, Usings + Demands, Order);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await AssertChainsAsync(source);
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Layer", "__Chain_"));
    }

    [Test]
    public async Task SGIOC205_ImporterRegistersADefinitionWithAGenericDecorator_Reported()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(
            "[assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))|}]\n",
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Handler), ServiceLifetime.Transient)]\n",
            Container(string.Empty));
        GeneratorTestResult result = Run([lib.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).IsEqualTo("'Lib.Handler' is registered in both 'Lib' and 'TestAssembly'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC206_TypeEntryOfAGenericDecoratorMissingInTheModuleInfo_Reported()
    {
        // The module info of the library without the type entries that belong to a decorator
        GeneratorTestResult generated = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Library], new GeneratorRunOptions { AssemblyName = "Lib" });
        INamedTypeSymbol carrier = generated.OutputCompilation.GetTypeByMetadataName("Lib.LibModule__IocModuleInfo")!;
        ModuleInfo info = ModuleInfoReader.Read((string)carrier.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute").ConstructorArguments[0].Value!).Info!;
        await Assert.That(info.Types.Any(static t => t.Decorator is not null)).IsTrue();
        string json = ModuleInfoWriter.Write(info with { Types = info.Types.Where(static t => t.Decorator is null).ToImmutableEquatableArray() });
        ReferencedAssembly lib = Compile(Usings + Types + $$"""
            #pragma warning disable SGIOCEXP001
            [IocModule]
            public partial class LibModule;

            [IocModuleInfo({{SymbolDisplay.FormatLiteral(json, quote: true)}})]
            public static class LibModule__IocModuleInfo;
            """, "Lib", generate: false);

        GeneratorTestResult result = Run([lib.Image], Import, Container(string.Empty));

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id)).IsEquivalentTo(["SGIOC206"]);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).Contains("'types' has no entry for 'Lib.IAudit<Q>'");
    }

    private const string PairLibrary = Usings + """
        namespace Lib;

        public interface IPair<A, B>;
        internal sealed class Hidden;

        // The pattern has an internal type of the module: closing Repo<int> maps the decorator to PairDec<Hidden, int>
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPair<,>)], Decorators = [typeof(PairDec<,>)])]
        public sealed class Repo<T> : IPair<Hidden, T>;

        public sealed class PairDec<A, B>(IPair<A, B> inner) : IPair<A, B>;

        [IocRegister(ServiceLifetime.Singleton)]
        internal sealed class Consumer(IPair<Hidden, int> pair);

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task SGIOC405_MappingOfAnImportedDecoratorNeedsAnInaccessibleTypeArgument_ReportedForTheContainer()
    {
        // The module gives no accept entry for Hidden: the container cannot write PairDec<Hidden, int>
        ReferencedAssembly lib = ModuleInfoTestHelper.CompileWithoutAcceptEntries(PairLibrary);

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Import, Usings + """
            namespace App
            {
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class {|SGIOC405:AppContainer|};
            }
            """);
        GeneratorTestResult result = Run([lib.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("'Lib.PairDec<,> [module Lib.LibModule]' must be closed with 'Lib.Hidden', which is not accessible from this assembly: no module gives an accept entry for 'Lib.Hidden'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC405_MappingOfAnImportedDecoratorNeedsAnInaccessibleTypeArgument_ReportedForTheServiceCollectionExtension()
    {
        ReferencedAssembly lib = ModuleInfoTestHelper.CompileWithoutAcceptEntries(PairLibrary);

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(
            Import + "[assembly: {|SGIOC405:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")|}]\n");
        GeneratorTestResult result = Run([lib.Image], [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("'Lib.PairDec<,> [module Lib.LibModule]' must be closed with 'Lib.Hidden', which is not accessible from this assembly: no module gives an accept entry for 'Lib.Hidden'");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNull();
    }

    [Test]
    public async Task Mapping_ImportedDecoratorNeedsAnInaccessibleTypeArgument_ClosesThroughTheAcceptEntry()
    {
        // Consumer asks for IPair<Hidden, int>, so the module gives an accept entry for Hidden: the composition root
        // creates PairDec<Hidden, int> through it (Module.Output.spec, "Closing by the composition root")
        ReferencedAssembly lib = Compile(PairLibrary, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Extension, Container(string.Empty));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::Lib.LibModule.__IocModule.Decorate_PairDec_");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("<__T0, global::System.Int32>(");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("<__T0, global::System.Int32>(");
    }

    [Test]
    public async Task SGIOC405_MappingOfAnImportedDecoratorWithAnInternalTypeOfAFriendModule_NotReported()
    {
        // The module gives InternalsVisibleTo to this assembly: the composition root writes PairDec<Hidden, int>
        ReferencedAssembly lib = Compile(PairLibrary.Replace("namespace Lib;", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace Lib;", StringComparison.Ordinal), "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Extension, Container(string.Empty));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("<global::Lib.Hidden, global::System.Int32>(");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("<global::Lib.Hidden, global::System.Int32>(");
    }

    [Test]
    public async Task Container_TwoGenericDecoratorsNeedTheSameTypeOrNoneApplies_Compiles()
    {
        // Two internal generic decorators need the type entries of IStore<int> and IAudit<int>. A decorator whose
        // constraint fits no service type of a concrete registration is not on a chain: the definition stays synchronous
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            internal interface IStore<T>;
            internal interface IAudit<T>;
            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)], Decorators = [typeof(First<>), typeof(Second<>)])]
            internal sealed class Store<T> : IStore<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAudit<>)])]
            internal sealed class Audit<T> : IAudit<T>;

            internal sealed class First<Q>(IStore<Q> inner, IAudit<Q> audit) : IStore<Q>;

            internal sealed class Second<Q>(IStore<Q> inner, IAudit<Q> audit) : IStore<Q>;

            [IocRegister(ServiceLifetime.Singleton)]
            internal sealed class Consumer(IStore<int> store);

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Decorators = [typeof(AsyncClasses<>)])]
            public sealed class Plain : IRepo<int>;

            internal sealed class AsyncClasses<Q>(IRepo<Q> inner) : IRepo<Q> where Q : class
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = Run([lib.Image], Import, Container("        public partial Lib.IRepo<int> Plain { get; }"));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(Calls(source, "Decorate_First", "global::System.Int32")).IsTrue();
        await Assert.That(Calls(source, "Decorate_Second", "global::System.Int32")).IsTrue();
        await Assert.That(source).DoesNotContain("Decorate_AsyncClasses");
    }

    [Test]
    public async Task Import_GenericDecoratorsDeterministic()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import + Extension, Usings + Demands, Order, Container(Services)], Options with { References = [lib.Image] });
    }
}
