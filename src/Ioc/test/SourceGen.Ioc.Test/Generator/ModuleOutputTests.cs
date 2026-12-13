using System.Globalization;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The module output of the module side (Module.Output.spec, "Module class", "Carrier type", "Construction entry",
/// "Checks on the module side"; Module.Json.spec). The types that another assembly cannot write are in
/// <see cref="ModuleTypeEntryTests"/>.
/// </summary>
public class ModuleOutputTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Module = """
        namespace Mod
        {
            [IocModule]
            public partial class ModModule;
        }

        """;

    private const string Services = """
        namespace Mod
        {
            public interface IClock;
            public interface IRepo;
            public interface IWorker;
            public interface IReport;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            // Constructor parameters: required, keyed, and optional. A member that keeps its initializer, and a method
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo)], Tags = ["web", "api"])]
            public sealed class Repo([IocInject(Key = "utc")] IClock utc, IClock clock, int retries = 3) : IRepo, IDisposable
            {
                [IocInject] public IClock Backup { get; set; } = new Clock();
                [IocInject] public void Initialize(IClock clock) { }
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = "utc")]
            public sealed class UtcClock : IClock;

            // [ServiceKey] is not a dependency: the entry supplies the key. InheritKey takes the key of the definition
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IWorker)], Key = "utc")]
            public sealed class Worker([ServiceKey] string key, [IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] IClock clock) : IWorker;

            public sealed class Report : IReport
            {
                [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
            }

            public static class Reports
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IReport Create(IClock clock) => new Report();

                [IocFactory(ServiceLifetime.Singleton, Key = "async")]
                public static Task<IReport> CreateAsync() => Task.FromResult<IReport>(new Report());

                [IocInstance(Key = "fixed")]
                public static readonly IClock Fixed = new Clock();
            }

            // A disposable type with an asynchronous injection method: the entry disposes it with DisposeAsync when the method throws
            [IocRegister(ServiceLifetime.Singleton, Key = "asyncRepo")]
            public sealed class AsyncRepo : IAsyncDisposable
            {
                [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
                public ValueTask DisposeAsync() => default;
            }

            [IocRegister(ServiceLifetime.Singleton, Key = "loaded")]
            public sealed class LoadedReport : IReport
            {
                [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
            }
        }

        """;

    private const string HintName = "Mod.ModModule-IocModule.g.cs";

    private static async Task<GeneratorTestResult> RunAsync(string source)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(source);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    /// <summary>The module info in the attribute of the carrier type, read back with the reader.</summary>
    private static ModuleInfo Info(GeneratorTestResult result, string carrier = "Mod.ModModule__IocModuleInfo")
    {
        Compilation compilation = result.OutputCompilation;
        INamedTypeSymbol type = compilation.GetTypeByMetadataName(carrier)!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    [Test]
    public async Task Module_NoAttribute_GeneratesNoModuleOutput()
    {
        GeneratorTestResult result = await RunAsync(Usings + Services);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task Module_EachKindOfSource_GeneratesTheCarrierTypeAndTheConstructionEntries()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + Services);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource(HintName));
    }

    [Test]
    public async Task Module_ModuleInfo_HasTheDefinitionsInTheirOrderWithTheirDependencies()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + Services);

        ModuleInfo info = Info(result);
        await Assert.That(info.Version).IsEqualTo(1);
        await Assert.That(string.Join(",", info.Definitions.Select(static d => d.Id.Member is null ? ((NamedTypeRef)d.Id.Type).MetadataName : $"{((NamedTypeRef)d.Id.Type).MetadataName}.{d.Id.Member}")))
            .IsEqualTo("Mod.AsyncRepo,Mod.Clock,Mod.LoadedReport,Mod.Repo,Mod.Reports.Create,Mod.Reports.CreateAsync,Mod.Reports.Fixed,Mod.UtcClock,Mod.Worker");

        ModuleDefinition repo = info.Definitions[3];
        await Assert.That(repo.Kind).IsEqualTo(SourceKind.Implementation);
        await Assert.That(repo.Lifetime).IsEqualTo(Lifetime.Scoped);
        await Assert.That(repo.InstanceType).IsNull();
        await Assert.That(repo.ServiceTypes.Select(static t => ((NamedTypeRef)t).MetadataName)).IsEquivalentTo(["Mod.IRepo"]);
        await Assert.That(repo.Tags).IsEquivalentTo(["api", "web"]);
        await Assert.That(repo.Disposable).IsEqualTo(ModuleDisposal.Yes);
        await Assert.That(repo.Dependencies.Select(static d => (d.Key?.Text, d.Optional, d.Constructor))).IsEquivalentTo([("utc", false, true), (null, false, true), (null, true, true), (null, true, false), (null, false, false)]);

        // The [ServiceKey] parameter is not a dependency, and InheritKey is replaced with the key of the definition
        ModuleDefinition worker = info.Definitions[8];
        await Assert.That(worker.Key!.Text).IsEqualTo("utc");
        await Assert.That(worker.Dependencies.Select(static d => d.Key?.Text)).IsEquivalentTo(["utc"]);

        // A factory parameter is not a constructor parameter. The instance type of an asynchronous factory is T
        ModuleDefinition create = info.Definitions[4];
        await Assert.That(create.Kind).IsEqualTo(SourceKind.Factory);
        await Assert.That(create.InstanceType is NamedTypeRef { MetadataName: "Mod.IReport" }).IsTrue();
        await Assert.That(create.Id.Parameters.Select(static t => ((NamedTypeRef)t).MetadataName)).IsEquivalentTo(["Mod.IClock"]);
        await Assert.That(create.Dependencies.Single().Constructor).IsFalse();
        await Assert.That(create.Disposable).IsEqualTo(ModuleDisposal.Runtime);
        await Assert.That(info.Definitions[5].Async).IsTrue();
        await Assert.That(info.Definitions[2].Async).IsTrue();
        await Assert.That(info.Definitions[6].Kind).IsEqualTo(SourceKind.Instance);
        await Assert.That(info.Definitions[0].AsyncDisposable).IsEqualTo(ModuleDisposal.Yes);

        // Each entry is a public static method of __IocModule
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;
        foreach(ModuleDefinition definition in info.Definitions)
        {
            await Assert.That(entries.GetMembers(definition.Entry).OfType<IMethodSymbol>().Single() is { IsStatic: true, DeclaredAccessibility: Accessibility.Public }).IsTrue();
        }
    }

    [Test]
    public async Task Module_DemandsOfTheAssembly_AreInTheModuleInfo()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(System.Lazy<Mod.IRepo>))]\n" + Module + Services + """
            namespace Mod
            {
                public static class Code
                {
                    public static object Get(IServiceProvider sp) => sp.GetRequiredKeyedService<IClock>("utc");
                }
            }
            """);

        ModuleInfo info = Info(result);
        await Assert.That(info.Demands.Select(static d => (d.Type.SortName, d.Mode, d.Key?.Text))).IsEquivalentTo([("Mod.IClock", DemandMode.Key, "utc"), ("System.Lazy`1<Mod.IRepo>", DemandMode.None, (string?)null)]);
    }

    [Test]
    public async Task Module_DefinitionsWithDecorators_AreInTheOutput()
    {
        // Open registrations, inaccessible types, generic decorators, open registrations with decorators, derived
        // registrations with decorators, and concrete registrations whose generic decorators get a type argument that
        // another assembly cannot write are in the output
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                public interface IClock;
                public interface IHandler<T>;
                internal interface IInternal;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
                public sealed class Clock : IClock;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = "internal")]
                internal sealed class InternalClock : IClock;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IInternal)])]
                public sealed class Internal : IInternal;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)])]
                public sealed class Handler<T> : IHandler<T>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<int>)], Decorators = [typeof(LoggingHandler<>)])]
                public sealed class IntHandler : IHandler<int>;

                public sealed class LoggingHandler<T>(IHandler<T> inner) : IHandler<T>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Key = "decorated", Decorators = [typeof(LoggingHandler<>)])]
                public sealed class DecoratedHandler<T> : IHandler<T>;

                // Closing DecoratedHandler<Dto> gives a derived registration with a decorator
                internal sealed class Dto;

                // The mapping of a generic decorator gives a type argument that another assembly cannot write: the
                // closed decorator has a non-generic entry. So has a decorator that the declaration closes
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<Dto>)], Key = "dto", Decorators = [typeof(LoggingHandler<>)])]
                internal sealed class DtoHandler : IHandler<Dto>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<Dto>)], Key = "closed", Decorators = [typeof(LoggingHandler<Dto>)])]
                internal sealed class ClosedDtoHandler : IHandler<Dto>;

                [IocRegister(ServiceLifetime.Singleton)]
                internal sealed class Consumer([IocInject(Key = "decorated")] IHandler<Dto> handler);
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(Info(result).Definitions.Select(static d => ((NamedTypeRef)d.Id.Type).MetadataName))
            .IsEquivalentTo(["Mod.Clock", "Mod.ClosedDtoHandler", "Mod.Consumer", "Mod.DecoratedHandler`1", "Mod.DecoratedHandler`1", "Mod.DtoHandler", "Mod.Handler`1", "Mod.IntHandler", "Mod.Internal", "Mod.InternalClock"]);

        await Assert.That(Info(result).Definitions.Single(static d => ((NamedTypeRef)d.Id.Type).MetadataName == "Mod.DtoHandler").Decorators.Single().Type.SortName).IsEqualTo("Mod.LoggingHandler`1<Mod.Dto>");
        ModuleDecorator closed = Info(result).Definitions.Single(static d => ((NamedTypeRef)d.Id.Type).MetadataName == "Mod.ClosedDtoHandler").Decorators.Single();
        await Assert.That(closed.TypeParameters).IsNull();
        await Assert.That(closed.Type.SortName).IsEqualTo("Mod.LoggingHandler`1<Mod.Dto>");
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;
        await Assert.That(entries.GetMembers(closed.Entry).OfType<IMethodSymbol>().Single().Arity).IsEqualTo(0);
    }

    private const string Decorated = """
        namespace Mod
        {
            public interface IRepo;
            public interface IStore;
            public interface ILog;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)], Key = "main")]
            public sealed class MainLog : ILog;

            // Logging applies to IRepo, Caching to IStore
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo), typeof(IStore)], Key = "main", Decorators = [typeof(Logging), typeof(Caching)])]
            public sealed class Repo : IRepo, IStore;

            // The same decorator on a second definition shares its entry
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)], Decorators = [typeof(Logging), typeof(Warming)])]
            public sealed class OtherRepo(ILog log) : IRepo;

            // Each shape of a dependency of a decorator, on a definition without a key
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Decorators = [typeof(Tracing)])]
            public sealed class PlainStore : IStore;

            public sealed class Tracing(IStore? inner = null, [IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] ILog log = null!, in Log exact = null!) : IStore
            {
                [IocInject] public ILog Kept { get; set; } = new Log();
                [IocInject] public required ILog Required { get; init; }
            }

            public sealed class Logging(IRepo inner, ILog log, [ServiceKey] string? key = null) : IRepo, IDisposable
            {
                [IocInject] public void Initialize(ILog log) { }
                public void Dispose() { }
            }

            public sealed class Caching(IStore inner, [IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] ILog log) : IStore;

            public sealed class Warming(IRepo inner) : IRepo, IAsyncDisposable
            {
                [IocInject] public Task WarmAsync() => Task.CompletedTask;
                public ValueTask DisposeAsync() => default;
            }
        }
        """;

    [Test]
    public async Task Decorator_EachDecoratorType_HasOneDecoratorEntry()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + Decorated);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_OtherRepo", "Create_Repo", "Decorate_", "__DisposeLost"));
    }

    [Test]
    public async Task Decorator_RequiredServiceKeyParameter_AnnotatedAndPassedOn()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                public interface IRepo;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)], Key = "main", Decorators = [typeof(Keyed)])]
                public sealed class Repo : IRepo;

                public sealed class Keyed(IRepo inner, [ServiceKey] string key) : IRepo;
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(HintName)!;
        await Assert.That(source).Contains("(global::Mod.IRepo a0, global::System.String? a1)");
        await Assert.That(source).Contains("a1!)");
    }

    [Test]
    public async Task Decorator_ModuleInfo_HasTheDecoratorsWithTheirChainsAndDependencies()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + Decorated);

        ModuleInfo info = Info(result);
        await Assert.That(string.Join(",", info.Definitions.Select(static d => ((NamedTypeRef)d.Id.Type).MetadataName))).IsEqualTo("Mod.Log,Mod.MainLog,Mod.OtherRepo,Mod.PlainStore,Mod.Repo");

        // The outermost layer first. Each chain points to a service type without the implementation type, and to the inner parameter
        // The dependencies of a definition are its own: the decorators have theirs
        ModuleDefinition repo = info.Definitions[4];
        await Assert.That(repo.Dependencies).IsEmpty();
        await Assert.That(string.Join(",", info.Definitions[2].Dependencies.Select(static d => ((NamedTypeRef)d.Type).MetadataName))).IsEqualTo("Mod.ILog");
        await Assert.That(repo.ServiceTypes.Select(static t => ((NamedTypeRef)t).MetadataName)).IsEquivalentTo(["Mod.IRepo", "Mod.IStore"]);
        await Assert.That(repo.Decorators.Select(static d => ((NamedTypeRef)d.Type).MetadataName)).IsEquivalentTo(["Mod.Logging", "Mod.Caching"]);
        ModuleDecorator logging = repo.Decorators[0];
        await Assert.That(logging.Chains).IsEquivalentTo([new ModuleChain(0, 0)]);
        await Assert.That(logging.Disposable).IsEqualTo(ModuleDisposal.Yes);
        await Assert.That(string.Join(",", logging.Dependencies.Select(static d => $"{((NamedTypeRef)d.Type).MetadataName}:{d.Optional}:{d.Constructor}:{d.ServiceKey}")))
            .IsEqualTo("Mod.IRepo:False:True:False,Mod.ILog:False:True:False,System.String:True:True:True,Mod.ILog:False:False:False");
        ModuleDecorator caching = repo.Decorators[1];
        await Assert.That(caching.Chains).IsEquivalentTo([new ModuleChain(1, 0)]);

        // InheritKey takes the key of the decorated definition
        await Assert.That(caching.Dependencies[1].Key!.Text).IsEqualTo("main");

        // InheritKey on a definition without a key gives no key. The inner parameter with a default value is optional
        ModuleDecorator tracing = info.Definitions[3].Decorators.Single();
        await Assert.That(string.Join(",", tracing.Dependencies.Select(static d => $"{((NamedTypeRef)d.Type).MetadataName}:{d.Key?.Text}:{d.Optional}:{d.Constructor}")))
            .IsEqualTo("Mod.IStore::True:True,Mod.ILog::True:True,Mod.Log::True:True,Mod.ILog::False:False,Mod.ILog::True:False");
        await Assert.That(tracing.Chains).IsEquivalentTo([new ModuleChain(0, 0)]);

        ModuleDefinition other = info.Definitions[2];
        await Assert.That(other.Decorators[0].Entry).IsEqualTo(logging.Entry);
        await Assert.That(other.Decorators[1].Async).IsTrue();
        await Assert.That(other.Decorators[1].AsyncDisposable).IsEqualTo(ModuleDisposal.Yes);
        await Assert.That(other.Async).IsFalse();

        // Each decorator entry is a public static method of __IocModule
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;
        await Assert.That(entries.GetMembers().Count(static m => m.Name.StartsWith("Decorate_", StringComparison.Ordinal))).IsEqualTo(4);
        foreach(ModuleDecorator decorator in info.Definitions.SelectMany(static d => d.Decorators))
        {
            await Assert.That(entries.GetMembers(decorator.Entry).OfType<IMethodSymbol>().Single() is { IsStatic: true, DeclaredAccessibility: Accessibility.Public }).IsTrue();
        }
    }

    [Test]
    public async Task Module_AlsoAContainer_GeneratesBothOutputs()
    {
        GeneratorTestResult result = await RunAsync(Usings + Services + """
            namespace Mod
            {
                [IocModule]
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class ModModule;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(HintName)).IsNotNull();
        await Assert.That(result.GetGeneratedSource("Mod.ModModule.g.cs")).IsNotNull();
    }

    [Test]
    public async Task Module_GlobalNamespace_HasNoNamespace()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocModule]
            public partial class GlobalModule;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Clock;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(Info(result, "GlobalModule__IocModuleInfo").Definitions.Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("[{|SGIOC107:IocModule|}]\ninternal partial class ModModule;", "'Mod.ModModule' cannot be a module: it is not public")]
    [Arguments("public partial class Outer\n{\n    [{|SGIOC107:IocModule|}]\n    public partial class ModModule;\n}", "'Mod.Outer.ModModule' cannot be a module: it is nested")]
    [Arguments("[{|SGIOC107:IocModule|}]\npublic partial class ModModule<T>;", "'Mod.ModModule<T>' cannot be a module: it is generic")]
    [Arguments("[{|SGIOC107:IocModule|}]\npublic partial class ModModule\n{\n    public static class __IocModule;\n}", "'Mod.ModModule' cannot be a module: it declares a member named '__IocModule'")]
    [Arguments("[{|SGIOC107:IocModule|}]\npublic partial class ModModule\n{\n    private int __count;\n}", "'Mod.ModModule' cannot be a module: it declares a member named '__count'")]
    [Arguments("[{|SGIOC107:IocModule|}]\npublic partial class ModModule;\npublic static class ModModule__IocModuleInfo;", "'Mod.ModModule' cannot be a module: the type 'Mod.ModModule__IocModuleInfo' already exists")]
    public async Task SGIOC107_UnsupportedModuleClass_ReportedOnTheAttributeAndNotGenerated(string declaration, string message)
    {
        GeneratorTestResult result = await RunAsync(Usings + "namespace Mod;\n" + declaration + "\n[IocRegister(ServiceLifetime.Singleton)]\npublic sealed class Clock;");

        await Assert.That(Message(result, "SGIOC107")).IsEqualTo(message);
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    [Arguments("public partial class ModModule\n{\n    private int _count;\n    public static class IocModule;\n}")]
    [Arguments("public partial class ModModule;\npublic static class ModModule__IocModuleInfo<T>;")]
    [Arguments("public partial class ModModule;\nnamespace Other { public static class ModModule__IocModuleInfo; }")]
    [Arguments("public partial class ModModule : Base;\npublic class Base { protected int __count; }")]
    public async Task SGIOC107_SimilarNamesInOtherPlaces_NotReportedAndGenerated(string declaration)
    {
        // A name without the prefix, a carrier name with another arity or in another namespace, and a member of a base class
        GeneratorTestResult result = await RunAsync(Usings + "namespace Mod\n{\n[IocModule]\n" + declaration + "\n[IocRegister(ServiceLifetime.Singleton)]\npublic sealed class Clock;\n}");

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNotNull();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Module_ResolveCallForAPrivateTypeWithoutRegistration_NotInTheDemands()
    {
        // Another assembly cannot write the private type, so the demand is left out of the module info
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                public interface IPlain<T>;

                public static class Calls
                {
                    public static void Run(IServiceProvider sp)
                    {
                        sp.GetService<IPlain<Hidden>>();
                        sp.GetService<IPlain<int>>();
                    }

                    private sealed class Hidden;
                }
            }
            """);

        await result.VerifyCompilableAsync();
        string demands = string.Join(",", Info(result).Demands.Select(static d => d.Type.SortName));
        await Assert.That(demands).Contains("IPlain");
        await Assert.That(demands).DoesNotContain("Hidden");
    }

    [Test]
    public async Task Module_ResolveCallForAPrivateTypeThatAnOpenRegistrationMatches_ClosingEntryIsGeneratedAndTheCompilerReportsIt()
    {
        // The same policy as for the other outputs: the generator writes the type, and the compiler reports CS0122
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                public interface IRepo<T>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
                public sealed class Repo<T> : IRepo<T>;

                public static class Calls
                {
                    public static void Run(IServiceProvider sp) => sp.GetService<IRepo<Hidden>>();

                    private sealed class Hidden;
                }
            }
            """);

        await Assert.That(result.GetGeneratedSource(HintName)!).Contains("new global::Mod.Repo<global::Mod.Calls.Hidden>()");
        await Assert.That(string.Join(",", Info(result).Demands.Select(static d => d.Type.SortName))).DoesNotContain("Hidden");
        await Assert.That(result.OutputCompilation.GetDiagnostics().Any(static d => d.Id == "CS0122")).IsTrue();
    }

    [Test]
    public async Task SGIOC107_CarrierNameTakenInANamespaceThatIsAKeyword_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace @event
            {
                [{|SGIOC107:IocModule|}]
                public partial class ModModule;

                public static class ModModule__IocModuleInfo;
            }
            """);

        await Assert.That(Message(result, "SGIOC107")).IsEqualTo("'@event.ModModule' cannot be a module: the type '@event.ModModule__IocModuleInfo' already exists");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC103_TwoModules_ReportedOnEachAttributeAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace Mod;

            [{|SGIOC103:IocModule|}]
            public partial class FirstModule;

            [{|SGIOC103:IocModule|}]
            public partial class SecondModule;
            """);

        await Assert.That(Message(result, "SGIOC103")).IsEqualTo("Assembly 'TestAssembly' has more than one [IocModule] class: Mod.FirstModule, Mod.SecondModule");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC103_OneOfTheModulesIsNotValid_CountsBoth()
    {
        // The markup cannot put two diagnostics on one span, so the test counts them
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            namespace Mod;

            [IocModule]
            internal partial class FirstModule;

            [IocModule]
            public partial class SecondModule;
            """);

        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC103")).IsEqualTo(2);
        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC107")).IsEqualTo(1);
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task Module_FactoryOfAnInterfaceThatIsDisposable_TheKnownInterfaceIsYesAndTheOtherIsRuntime()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                public interface IRepo : IDisposable;

                public sealed class Repo : IRepo
                {
                    public void Dispose() { }
                }

                public static class Repos
                {
                    [IocFactory(ServiceLifetime.Singleton)]
                    public static IRepo Create() => new Repo();
                }
            }
            """);

        ModuleDefinition create = Info(result).Definitions.Single();
        await Assert.That(create.Disposable).IsEqualTo(ModuleDisposal.Yes);
        await Assert.That(create.AsyncDisposable).IsEqualTo(ModuleDisposal.Runtime);
    }

    [Test]
    public async Task Module_ContainerNamedIocModuleInTheModuleClass_BothFilesAreGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace Mod
            {
                [IocModule]
                public partial class ModModule
                {
                    [IocContainer(IntegrateServiceProvider = false)]
                    public partial class IocModule;
                }

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Clock;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(HintName)).IsNotNull();
        await Assert.That(result.GetGeneratedSource("Mod.ModModule.IocModule.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC102_ContainerThatIsNotValidForAnotherReason_StillReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace Mod;

            [{|SGIOC102:IocModule|}]
            [{|SGIOC107:IocContainer(ExplicitOnly = true)|}]
            public partial class ModModule
            {
                public ModModule() { }
            }
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task Module_MoveOfCode_DoesNotBuildTheModuleOutputAgain()
    {
        GeneratorTestResult first = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Usings + Module, Usings + Services], new() { TrackSteps = true });

        GeneratorTestResult second = IncrementalTestHelper.RunAgainWithEdit(first, 0, "// A comment moves the module class" + Environment.NewLine + Usings + Module);

        await IncrementalTestHelper.VerifyNotRunAgainAsync(second, TrackingNames.Module);
        await Assert.That(IncrementalTestHelper.FindForbiddenValues(first, TrackingNames.Module)).IsEmpty();
    }

    [Test]
    public async Task SGIOC102_ModuleIsAnExplicitOnlyContainer_NoModuleOutput()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace Mod;

            [{|SGIOC102:IocModule|}]
            [IocContainer(ExplicitOnly = true)]
            public partial class ModModule;
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
        await Assert.That(result.GetGeneratedSource("Mod.ModModule.g.cs")).IsNull();
    }

    [Test]
    public async Task Module_ErrorOfTheDefiniteCheck_NoModuleOutput()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class A({|SGIOC301:B b|});

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class B(A a);
            }
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task Module_WarningOfTheDefiniteCheck_ModuleOutputIsGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + Module + """
            namespace Mod
            {
                [IocRegister(ServiceLifetime.Transient)]
                public sealed class Clock;

                [IocRegister(ServiceLifetime.Scoped)]
                public sealed class Service({|SGIOC503:Clock clock|});
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(HintName)).IsNotNull();
    }

    [Test]
    public async Task Module_SameInput_GivesTheSameOutput()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Usings + Module, Usings + Services]);
    }
}
