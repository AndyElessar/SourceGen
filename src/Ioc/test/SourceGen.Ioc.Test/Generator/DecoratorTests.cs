using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Decorators (Semantics.spec, "Decorators"; Annotations.spec, "Other checks"; Analysis.Model.spec, "Decorators",
/// "Disposable Transient"; Container.Output.spec, "Service types", "Order"; ServiceCollection.Output.spec, "Decorator chain").
/// </summary>
public class DecoratorTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        """;

    private const string Services = Usings + """
        public interface ILog;
        public interface IService;
        public interface IOther;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
        public sealed class Log : ILog;

        // Retry is the outermost layer. IOther has no decorator: neither one has a parameter of that type
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService), typeof(IOther)], Decorators = [typeof(Retry), typeof(Logging)])]
        public sealed class Service : IService, IOther;

        public sealed class Retry(IService inner) : IService;

        public sealed class Logging(ILog log, IService inner) : IService, IDisposable
        {
            [IocInject]
            public void Initialize(ILog other) { }

            public void Dispose() { }
        }

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IScopedService)], Decorators = [typeof(ScopedDecorator)])]
        public sealed class ScopedService : IScopedService;
        public interface IScopedService;
        public sealed class ScopedDecorator(IScopedService inner) : IScopedService, IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ITransientService)], Decorators = [typeof(TransientDecorator)], Key = "k")]
        public sealed class TransientService : ITransientService;
        public interface ITransientService;
        public sealed class TransientDecorator(ITransientService inner, [ServiceKey] string key) : ITransientService;

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(IService service, IOther other, Lazy<IScopedService> scoped, [FromKeyedServices("k")] ITransientService transient, IEnumerable<IService> all);

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private static readonly GeneratorRunOptions Options = new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    public async Task Decorator_Container_BuildsEachChainAroundTheSharedInstance()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(
            result.GetGeneratedSource("AppContainer.g.cs")!,
            ["__DisposeInstances"],
            "__Chain_", "__CreateChain_", "__Decorate_", "__Layer", "__Get_Consumer_", "__All_IService_", "__CreateAll_IService_"));
    }

    [Test]
    public async Task Decorator_ServiceCollectionExtension_RegistersAHolderForEachChain()
    {
        GeneratorTestResult result = await RunAsync(Services, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs"));
    }

    [Test]
    public async Task Decorator_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Services + Container, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]"],
            Options);

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task Decorator_ThreadSafeStrategy_Compiles(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Services + $$"""
            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}}, EagerResolveOptions = EagerResolveOptions.SingletonAndScoped)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task Decorator_SingletonWithTwoChains_TheInstanceAndEachChainHaveALockOfTheirOwn(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            public interface IFirst;
            public interface ISecond;
            public interface IScoped;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFirst), typeof(ISecond)], Decorators = [typeof(FirstLayer), typeof(SecondLayer)])]
            public sealed class Service : IFirst, ISecond;
            public sealed class FirstLayer(IFirst inner) : IFirst;
            public sealed class SecondLayer(ISecond inner) : ISecond;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IScoped)], Decorators = [typeof(ScopedLayer)])]
            public sealed class ScopedService : IScoped;
            public sealed class ScopedLayer(IScoped inner) : IScoped;

            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}})]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string first = SnapshotHelper.MembersByPrefix(source, [], "__CreateChain_Service_IFirst_");
        string second = SnapshotHelper.MembersByPrefix(source, [], "__CreateChain_Service_ISecond_");
        string scoped = SnapshotHelper.MembersByPrefix(source, [], "__CreateChain_ScopedService_IScoped_");
        bool locks = strategy == 1;

        // A thread that builds one chain does not hold the lock of the instance or of the other chain: with one lock for
        // the closed definition, two threads that create the objects in opposite sequences can block each other
        // (Container.Output.spec, "Thread safety"). The Scoped services of one container share one lock
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__Create_Service_").Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsEqualTo(locks);
        await Assert.That(first.Contains("lock(s.__lockOf_c0_Service_IFirst_", StringComparison.Ordinal)).IsEqualTo(locks);
        await Assert.That(second.Contains("lock(s.__lockOf_c0_Service_ISecond_", StringComparison.Ordinal)).IsEqualTo(locks);
        await Assert.That(scoped.Contains("lock(__scopedLock)", StringComparison.Ordinal)).IsEqualTo(locks);
        await Assert.That(source.Split("global::System.Threading.Lock __lock").Length - 1).IsEqualTo(locks ? 3 : 0);
    }

    [Test]
    public async Task Decorator_ServiceTypeWithoutInnerParameter_GetsTheImplementationInstance()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        string consumer = SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__Get_Consumer_");
        await Assert.That(consumer).Contains("(global::App.IOther)c.__Get_Service_");
        await Assert.That(consumer).Contains("c.__Chain_Service_IService_");
    }

    [Test]
    public async Task Decorator_KeyedParameterOfTheServiceType_IsAnOrdinaryDependency()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "fallback")]
            public sealed class Fallback : IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Switch)])]
            public sealed class Service : IService;

            public sealed class Switch(IService inner, [FromKeyedServices("fallback")] IService fallback) : IService;

            """ + Container);

        await result.VerifyCompilableAsync();
        string layer = SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__Layer");
        await Assert.That(layer).Contains("c.__Get_Fallback_");
    }

    [Test]
    public async Task SGIOC012_DecoratorWithoutInnerParameter_ReportedAndSkipsTheDefinition()
    {
        // The dependency on IService finds the error node: no other diagnostic
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;
            public interface ILog;

            [{|SGIOC012:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])|}]
            public sealed class Service : IService;

            public sealed class Logging(ILog log) : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IService service);

            """ + Container);

        await Assert.That(Message(result, "SGIOC012")).IsEqualTo("Decorator 'App.Logging' has no constructor parameter of any service type of 'App.Service'");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC013_DecoratorWithTwoInnerParameters_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [{|SGIOC013:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Both)])|}]
            public sealed class Service : IService;

            public sealed class Both(IService first, IService second) : IService;
            """);

        await Assert.That(Message(result, "SGIOC013")).IsEqualTo("Decorator 'App.Both' has more than one constructor parameter of type 'App.IService'");
    }

    [Test]
    public async Task SGIOC015_DecoratorsWithoutAServiceType_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [{|SGIOC015:IocRegister(ServiceLifetime.Singleton, Decorators = [typeof(Logging)])|}]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;
            """);

        await Assert.That(Message(result, "SGIOC015")).IsEqualTo("'App.Service' specifies Decorators but has no service type other than itself");
    }

    [Test]
    public async Task SGIOC015_ServiceTypeFromAnotherAttribute_NotReported()
    {
        // The check uses the instance definition after merging
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, Decorators = [typeof(Logging)])]
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;

            """ + Container);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC001_TwoAttributesWithDifferentDecorators_ReportedOnEach()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [{|SGIOC001:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])|}]
            [{|SGIOC001:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])|}]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;
            """);

        await Assert.That(Message(result, "SGIOC001")).IsEqualTo("'App.Service' is registered with different Decorators; all attributes for the same implementation and key must agree");
    }

    [Test]
    public async Task SGIOC003_AbstractDecorator_ReportedOnTheElement()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [{|SGIOC003:typeof(Logging)|}])]
            public sealed class Service : IService;

            public abstract class Logging(IService inner) : IService;
            """);

        await Assert.That(Message(result, "SGIOC003")).IsEqualTo("'App.Logging' cannot be an implementation or decorator type: it is abstract");
    }

    [Test]
    public async Task SGIOC002_DecoratorWithTwoPublicConstructors_ReportedOnTheElement()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [{|SGIOC002:typeof(Logging)|}])]
            public sealed class Service : IService;

            public sealed class Logging : IService
            {
                public Logging(IService inner) { }
                public Logging(IService inner, int level) { }
            }
            """);

        await Assert.That(result.GetDiagnostic("SGIOC002").GetMessage(CultureInfo.InvariantCulture)).Contains("App.Logging");
    }

    [Test]
    public async Task SGIOC023_DecoratorWithServiceKeyOnRegistrationWithoutKey_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [{|SGIOC023:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])|}]
            public sealed class Service : IService;

            public sealed class Logging(IService inner, [ServiceKey] string key) : IService;
            """);

        await Assert.That(result.GetDiagnostic("SGIOC023")).IsNotNull();
    }

    [Test]
    public async Task SGIOC021_InjectMemberOfATypeThatIsOnlyADecorator_Reported()
    {
        GeneratorTestResult result = await RunAsync("""
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            [assembly: {|SGIOC021:IocInjectMember(typeof(App.Logging), nameof(App.Logging.Log))|}]
            namespace App;

            public interface IService;
            public interface ILog;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService
            {
                public ILog? Log { get; set; }
            }
            """);

        await Assert.That(result.GetDiagnostic("SGIOC021")).IsNotNull();
    }

    [Test]
    public async Task SGIOC402_MissingDependencyOfADecorator_NamesTheInstanceDefinition()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;
            public interface ILog;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner, ILog log) : IService;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);

        await Assert.That(Message(result, "SGIOC402")).IsEqualTo("'App.Service → log' requires 'App.ILog', which is not registered");
    }

    [Test]
    public async Task SGIOC302_ScopedDependencyOfADecoratorOfASingleton_ReportedAtTheParameter()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner, {|SGIOC302:Session session|}) : IService;
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("'App.Service'");
    }

    [Test]
    public async Task SGIOC302_TwoKeysWithDifferentDecorators_ReportedAtTheParameterOfItsOwnDecorator()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "a", Decorators = [typeof(First)])]
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "b", Decorators = [typeof(Second)])]
            public sealed class Service : IService;

            public sealed class First(IService inner) : IService;

            public sealed class Second({|SGIOC302:Session session|}, IService inner) : IService;
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("""'App.Service (Key: "b")'""");
    }

    [Test]
    public async Task Decorator_WrappersPairsAndDictionaries_TakeTheOutermostLayer()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)], Key = "k")]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(
                [FromKeyedServices("k")] Func<IService> func,
                [FromKeyedServices("k")] Lazy<IService> lazy,
                [FromKeyedServices("k")] KeyValuePair<string, IService> pair,
                IEnumerable<KeyValuePair<string, IService>> pairs,
                IReadOnlyDictionary<string, IService> dictionary);

            """ + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string members = SnapshotHelper.MembersByPrefix(source, [], "__Wrap_", "__CreateWrap_", "__Pair_", "__Keyed_", "__CreateKeyed_");
        await Assert.That(members.Split("__Chain_Service_IService_").Length - 1).IsEqualTo(5);
        await Assert.That(members).DoesNotContain("__Get_Service_");
    }

    [Test]
    public async Task Decorator_PartialAccessor_ReturnsTheOutermostLayer()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IService Current { get; }

                public partial IService GetCurrent();
            }
            """,
            new GeneratorRunOptions { AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" } });

        await result.VerifyCompilableAsync();
        string accessors = SnapshotHelper.Members(result.GetGeneratedSource("AppContainer.g.cs")!, "Current", "GetCurrent");
        await Assert.That(accessors.Split("return __Chain_Service_IService_").Length - 1).IsEqualTo(2);
    }

    [Test]
    public async Task SGIOC301_DecoratorThatDependsOnTheImplementationTypeOfItsOwnDefinition_Reported()
    {
        // A dependency of a decorator belongs to the closed definition, so this is an edge from the definition to itself
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner, {|SGIOC301:Service raw|}) : IService;
            """);

        await Assert.That(Message(result, "SGIOC301")).Contains("App.Service → App.Service");
    }

    [Test]
    public async Task SGIOC301_DecoratorThatDependsOnAnotherChainOfItsOwnDefinition_Reported()
    {
        // For IA the parameter "b" is an ordinary dependency, and for IB the parameter "a" is: each chain needs the other
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IA;
            public interface IB;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IA), typeof(IB)], Decorators = [typeof(Both)])]
            public sealed class Service : IA, IB;

            public sealed class Both({|SGIOC301:IA a|}, IB b) : IA, IB;
            """);

        await Assert.That(Message(result, "SGIOC301")).Contains("App.Service → App.Service");
    }

    [Test]
    public async Task SGIOC403_TransientWithDisposableDecorator_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService, IDisposable
            {
                public void Dispose() { }
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC403:AppContainer|};
            """);

        await Assert.That(Message(result, "SGIOC403")).IsEqualTo("Transient 'App.Service' is disposable (IDisposable); the container does not track transient services");
    }

    [Test]
    public async Task SGIOC403_TransientWithDisposableDecorator_ServiceCollectionExtensionIsGenerated()
    {
        // MS.DI disposes the service: the holder of the chain owns the middle layer and the implementation instance
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Outer), typeof(Logging)])]
            public sealed class Service : IService, IDisposable
            {
                public void Dispose() { }
            }

            public sealed class Outer(IService inner) : IService;

            public sealed class Logging(IService inner) : IService, IDisposable
            {
                public void Dispose() { }
            }
            """, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs"));
    }

    [Test]
    public async Task Decorator_FuncWithArguments_DecoratesTheCreatedInstance()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service(int level) : IService;

            public sealed class Logging(IService inner) : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Func<int, IService> create);

            """ + Container, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        await Assert.That(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__Wrap_", "__CreateWrap_")).Contains("__Decorate_Service_IService_");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).Contains("__Decorate_Service_IService_");

        // Nothing in this chain is disposable, so it has no holder
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).DoesNotContain("IocHolder.Deferred");
    }

    [Test]
    public async Task Decorator_KeyedFuncWithArgumentsAndTwoChains_EachChainHasItsOwnEmptyHolder()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;
            public interface IOther;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService), typeof(IOther)], Decorators = [typeof(Logging), typeof(OtherLogging)], Key = "k")]
            public sealed class Service(int level) : IService, IOther, IAsyncDisposable
            {
                public ValueTask DisposeAsync() => default;
            }

            public sealed class Logging(IService inner) : IService;

            public sealed class OtherLogging(IOther inner) : IOther;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(
                [FromKeyedServices("k")] Func<int, IService> service,
                [FromKeyedServices("k")] Func<int, IOther> other,
                [FromKeyedServices("k")] Func<int, Service> self);
            """, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;

        // One layer: the holder owns only the implementation instance
        await Assert.That(source).Contains("global::SourceGen.Ioc.IocHolder.Deferred<global::App.IService>()");
        await Assert.That(source).Contains("global::SourceGen.Ioc.IocHolder.Deferred<global::App.IOther>()");
        await Assert.That(source).Contains("return holder.Fill((global::App.IService)l0, instance);");
        await Assert.That(source).Contains("return holder.Fill((global::App.IOther)l0, instance);");

        // The implementation type has no chain: the caller of the Func disposes the instance
        await Assert.That(source).DoesNotContain("IocHolder.Deferred<global::App.Service>");
    }

    [Test]
    public async Task Decorator_FuncWithArgumentsAndDisposableInnerObjects_AHolderOwnsTheMiddleLayerAndTheInstance()
    {
        // No factory delegate returns the middle layer or the implementation instance of a chain that a Func with
        // arguments builds. An empty holder that MS.DI tracks takes them; the caller of the Func disposes the outermost layer
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Outer), typeof(Logging)])]
            public sealed class Service(int level) : IService, IDisposable
            {
                public void Dispose() { }
            }

            public sealed class Outer(IService inner) : IService;

            public sealed class Logging(IService inner) : IService, IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Func<int, IService> create, Func<int, Task<IService>> createTask);
            """, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).Contains("global::SourceGen.Ioc.IocHolder.Deferred<global::App.IService>()");
        await Assert.That(source).Contains(".Fill((global::App.IService)l0, l1, instance);");
        await Verify(source);
    }
}
