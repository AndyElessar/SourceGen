using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Asynchronous services (Semantics.spec, "Asynchronous services"; Analysis.Model.spec, "Asynchronous classification";
/// Container.Output.spec and ServiceCollection.Output.spec, "Asynchronous closed definitions").
/// </summary>
public class AsyncServiceTests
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
        public interface IClock;
        public interface IService;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class SystemClock : IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
        public sealed class Service(IClock clock) : IService, IDisposable
        {
            [IocInject] public Task WarmAsync() => Task.CompletedTask;
            [IocInject] public void Init(IClock clock) { }
            [IocInject] public Task InitAsync(IClock clock, IServiceProvider provider) => Task.CompletedTask;
            public void Dispose() { }
        }

        [IocRegister(ServiceLifetime.Scoped, Key = "s")]
        public sealed class Session : IAsyncDisposable
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
            public ValueTask DisposeAsync() => default;
        }

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Job
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Consumer(
            Task<IService> service,
            Task<Service> self,
            Lazy<Task<IService>> lazy,
            Func<Task<Job>> job,
            [FromKeyedServices("s")] Task<Session> session,
            Task<IClock> clock);

        """;

    private const string Container = """

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            parsed,
            new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    private static bool HasSource(GeneratorTestResult result, string name) => result.GeneratedSources.Any(s => s.HintName.Contains(name, StringComparison.Ordinal));

    [Test]
    public async Task AsyncInjectionMethod_Container_CachesTheTaskAndAwaitsTheMethodsInOrder()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Verify(SnapshotHelper.MembersByPrefix(
            source,
            ["__Singletons", "__lookup", "__BuildKeyedLookup", "__DisposeInstances", "DisposeAsync", "__Cast", "__DisposeLostAsync", "__DisposeLaterAsync"],
            "__Get_Service_", "__Create_Service_", "__CreateAsync_", "__Task_", "__Get_Session_", "__Create_Session_", "__CreateTask_", "__Get_Job_", "__Wrap_", "__CreateWrap_", "__All_"));
    }

    [Test]
    public async Task AsyncInjectionMethod_ServiceCollectionExtension_RegistersAnOwnerAndAStandInForEachServiceType()
    {
        GeneratorTestResult result = await RunAsync(Services, Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!);
    }

    [Test]
    public async Task AsyncInjectionMethod_ServiceCollectionExtension_ASingletonOrScopedTaskOfAServiceTypeHasAHolder()
    {
        // The holder keeps one Task<S> for each scope. The task of the owner already is the Task<S> of the instance type,
        // and a Transient creates a new instance for each request
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IService;
            public interface IOther;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Single : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IOther)], Key = "k", Tags = ["t"])]
            public sealed class Tagged : IOther
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IOther)])]
            public sealed class Job : IOther
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer(
                Lazy<Task<IService>> lazy,
                Task<Single> self,
                Func<Task<IOther>> jobs,
                [FromKeyedServices("k")] KeyValuePair<string, Task<IOther>> pair);
            """,
            Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AsyncInjectionMethod_ThreadSafeStrategy_Compiles(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Services + $$"""

            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}})]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;

        // An asynchronous closed definition uses a lock for each strategy but None: a Singleton its own lock, a Scoped the lock of its container
        await Assert.That(source.Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
        await Assert.That(source.Contains("lock(__scopedLock)", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AsyncInjectionMethod_ThreadSafeStrategy_ALockOfItsOwnProtectsTheProjectionOfASingleton(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Services + $$"""

            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}})]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string create = SnapshotHelper.MembersByPrefix(source, [], "__CreateTask_");
        string instance = SnapshotHelper.MembersByPrefix(source, [], "__Create_Service_");

        // The step "create and store the projection" uses a lock for each strategy but None, as for the task of the
        // instance. The projection of a Singleton has a lock of its own: a thread that holds it does not block the
        // creation of the other objects of the closed definition. The method reads the field again before it creates
        // the projection
        await Assert.That(create.Contains("lock(s.__lockOf_t_Service_IService_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
        await Assert.That(create.Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsFalse();
        await Assert.That(instance.Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
        await Assert.That(source.Contains("Lock __lockOf_t_Service_IService_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
        await Assert.That(create.Contains("if(s.__t_Service_IService_", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AsyncInjectionMethod_ResolverStoresACachedTask_ObservesItWhenTheDisposalStarted()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string singleton = SnapshotHelper.MembersByPrefix(source, [], "__Create_Service_");
        string scoped = SnapshotHelper.MembersByPrefix(source, [], "__Create_Session_");
        string projection = SnapshotHelper.MembersByPrefix(source, [], "__CreateTask_Service_IService_");

        // A disposal reads the cached tasks one time. A resolver that stores a task later reads the mark of the disposal
        // after the store, and observes the task itself (Container.Output.spec, "Asynchronous closed definitions" under
        // "Disposal"; ADR IocRewrite/0020). A Singleton reads the mark of the root
        await Assert.That(source).Contains("private int __disposing;");
        await AssertObservesAfterTheStoreAsync(singleton, "ref s.__f_Service_", "Volatile.Read(ref s.Root.__disposing) != 0", "__ObserveLate(instance);");
        await AssertObservesAfterTheStoreAsync(scoped, "ref __f_Session_", "Volatile.Read(ref __disposing) != 0", "__ObserveLate(instance);");
        await AssertObservesAfterTheStoreAsync(projection, "ref s.__t_Service_IService_", "Volatile.Read(ref s.Root.__disposing) != 0", "__ObserveLate(created);");

        static async Task AssertObservesAfterTheStoreAsync(string method, string store, string mark, string observe)
        {
            int stored = method.IndexOf($"Interlocked.Exchange({store}", StringComparison.Ordinal);
            int read = method.IndexOf(mark, StringComparison.Ordinal);
            await Assert.That(stored).IsGreaterThan(0);
            await Assert.That(read).IsGreaterThan(stored);
            await Assert.That(method.IndexOf(observe, StringComparison.Ordinal)).IsGreaterThan(read);
        }
    }

    [Test]
    public async Task AsyncInjectionMethod_Disposal_RemovesTheTaskOfAServiceTypeOnlyWhenItDisposesTheInstance()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;
            public interface IPlain;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Service : IService, IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IPlain)])]
            public sealed class Plain : IPlain
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer(Task<IService> service, Task<IPlain> plain);
            """ + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string dispose = SnapshotHelper.MembersByPrefix(source, ["__DisposeInstances"]);
        string disposeAsync = SnapshotHelper.MembersByPrefix(source, ["DisposeAsync"]);

        // The disposal disposes the instance of Service, so it removes its Task<IService> too. Plain needs no disposal:
        // its instance and its Task<IPlain> stay
        await Assert.That(dispose.Contains("ref s.__t_Service_IService_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(disposeAsync.Contains("ref s.__t_Service_IService_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(dispose.Contains("__t_Plain_", StringComparison.Ordinal)).IsFalse();
        await Assert.That(disposeAsync.Contains("__t_Plain_", StringComparison.Ordinal)).IsFalse();

        // Only a task that the disposal removes is removed by the side that stores it after the disposal started
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__CreateTask_Service_").Contains("__disposed", StringComparison.Ordinal)).IsTrue();
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__CreateTask_Plain_").Contains("__disposed", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task AsyncInjectionMethod_ContainerWithFallbackProvider_TheServiceItselfDoesNotGoToTheFallback()
    {
        GeneratorTestResult result = await RunAsync(Services + """

            [IocContainer]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Verify(SnapshotHelper.Members(source, "__async", "__asyncKeyed", "__lookup", "__BuildKeyedLookup", "IsService", "IsKeyedService", "__IsAsyncOnly"));
    }

    [Test]
    public async Task AsyncInjectionMethod_NotEager()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        string constructors = SnapshotHelper.Constructors(result.GetGeneratedSource("AppContainer.g.cs")!);
        await Assert.That(constructors).Contains("__Get_SystemClock_").And.DoesNotContain("__Get_Service_");
    }

    [Test]
    public async Task AsyncInjectionMethod_ByInjectMemberAttribute_IsAsynchronousToo()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class External
            {
                public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC303:External external|});
            """,
            "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.External), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton)]",
            "[assembly: SourceGen.Ioc.IocInjectMember(typeof(App.External), nameof(App.External.InitAsync))]");

        await Assert.That(Message(result, "SGIOC303"))
            .IsEqualTo("'App.External' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → external' must depend on Task<App.External>");
    }

    [Test]
    public async Task SGIOC303_SynchronousDependencyOnADefiniteEdge_ReportedAtTheSiteAndNothingIsGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Service : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC303:IService service|}, {|SGIOC303:Lazy<Service> lazy|}, Func<Task<IService>> valid);
            """ + Container,
            Extension);

        await Assert.That(Message(result, "SGIOC303"))
            .IsEqualTo("'App.Service' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → service' must depend on Task<App.IService>");
        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC303")).IsEqualTo(2);
        await Assert.That(HasSource(result, "AppContainer")).IsFalse();
        await Assert.That(HasSource(result, "ServiceCollectionExtensions")).IsFalse();
    }

    [Test]
    public async Task SGIOC303_EdgeThatIsNotDefinite_ReportedOnTheContainerOnly()
    {
        // A candidate with tags, a collection, a pair and a dictionary are not definite edges. Each site has its own
        // message, and the markup cannot nest, so the test counts the diagnostics
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [
                Usings + """
                public interface IService;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "k", Tags = ["t"])]
                public sealed class Service : IService
                {
                    [IocInject] public Task InitAsync() => Task.CompletedTask;
                }

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Consumer(
                    [FromKeyedServices("k")] IService service,
                    [FromKeyedServices("k")] IEnumerable<IService> all,
                    [FromKeyedServices("k")] KeyValuePair<string, IService> pair,
                    IDictionary<string, IService> map,
                    [FromKeyedServices("k")] IEnumerable<Task<IService>> valid,
                    IDictionary<string, Task<IService>> validMap);

                [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["t"])]
                public partial class AppContainer;
                """,
                Extension,
            ],
            new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        string[] messages = [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC303").Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)];
        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(4);
        await Assert.That(messages).IsEquivalentTo((string[])[
            "'App.Service (Key: \"k\")' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → all' must depend on Task<App.IService>",
            "'App.Service (Key: \"k\")' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → map' must depend on Task<App.IService>",
            "'App.Service (Key: \"k\")' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → pair' must depend on Task<App.IService>",
            "'App.Service (Key: \"k\")' is initialized asynchronously because it has an asynchronous injection method; 'App.Consumer → service' must depend on Task<App.IService>",
        ]);
        await Assert.That(result.ReportedDiagnostics.All(static d => d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan) == "AppContainer")).IsTrue();
        await Assert.That(HasSource(result, "AppContainer")).IsFalse();
        await Assert.That(HasSource(result, "ServiceCollectionExtensions")).IsTrue();
    }

    [Test]
    public async Task Asynchrony_DoesNotSpread()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class B
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class A(Task<B> b);

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class C(A a);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncInjectionMethod_FuncWithArguments_CreatesTheTask()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IJob;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)])]
            public sealed class Job(int level) : IJob
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Func<int, Task<IJob>> create);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Verify(SnapshotHelper.MembersByPrefix(container, [], "__CreateWith_", "__Wrap_", "__CreateWrap_")
            + Environment.NewLine
            + SnapshotHelper.MembersByPrefix(extension, ["AddApp"], "__CreateWith_"));
    }

    [Test]
    public async Task SGIOC303_FuncWithArgumentsOfAnAsynchronousService_Reported()
    {
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Job(int level)
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC303:Func<int, Job> create|});
            """ + Container);
    }

    [Test]
    public async Task AsyncInjectionMethod_CollectionsPairsAndDictionaries_TakeTheTaskOfEachCandidate()
    {
        // A synchronous candidate is a completed task in the same collection
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "a")]
            public sealed class Slow : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "b")]
            public sealed class Fast : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(
                [FromKeyedServices("a")] Task<IService> single,
                [FromKeyedServices("a")] KeyValuePair<string, Task<IService>> pair,
                [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IService>> all,
                IReadOnlyList<KeyValuePair<string, Task<IService>>> pairs,
                IDictionary<string, Lazy<Task<IService>>> map);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Verify(SnapshotHelper.MembersByPrefix(source, ["__BuildKeyedLookup"], "__All_Task", "__Pair_", "__Keyed_"));
    }

    [Test]
    public async Task AsyncInjectionMethod_OpenGenericAndPartialAccessor_TheDerivedRegistrationIsAsynchronous()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Usings + """
            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T>
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial Task<IRepo<int>> Numbers { get; }
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC303:Other|}
            {
                public partial IRepo<int> Numbers { get; }
            }
            """);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, new() { AllowedInputErrors = new HashSet<string> { "CS9248" } });
        await result.VerifyDiagnosticsAsync(expected);

        // The container that has the error is not generated, so the output does not compile as a whole
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("return __Wrap_TaskIRepo_");
        await Assert.That(Message(result, "SGIOC303"))
            .StartsWith("'App.Repo`1<System.Int32>' is initialized asynchronously because it has an asynchronous injection method; 'App.Other → Numbers' must depend on Task<App.IRepo<");
        await Assert.That(HasSource(result, "Other")).IsFalse();
    }

    [Test]
    public async Task AsyncInjectionMethod_OptionalSitesKeysAndDemands_Compile()
    {
        // An optional site, a keyed parameter and [ServiceKey] of an asynchronous method, eager Scoped, and demands
        // that are not dependency sites: no output generates the service itself or Lazy<S>, so the attributes get
        // SGIOC508, and the resolve calls for S and Func<S> get SGIOC507
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IClock;
            public interface IService;
            public interface IMissing;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = "utc")]
            public sealed class UtcClock : IClock;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Key = "k")]
            public sealed class Service : IService, IDisposable
            {
                [IocInject] public Task InitAsync([FromKeyedServices("utc")] IClock clock, [ServiceKey] string key, IMissing? missing = null) => Task.CompletedTask;
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer([FromKeyedServices("k")] Task<IService>? service = null, Task<IMissing>? missing = null, Lazy<Task<IMissing>>? lazy = null);

            [IocDiscover({|SGIOC508:typeof(IService)|}, Key = "k")]
            [IocDiscover({|SGIOC508:typeof(Lazy<IService>)|}, Key = "k")]
            [IocDiscover(typeof(IEnumerable<IService>), Key = "k")]
            [IocContainer(IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.SingletonAndScoped)]
            public partial class AppContainer;

            public static class Calls
            {
                public static object? Run(IServiceProvider sp) => sp.GetKeyedService<{|SGIOC507:IService|}>("k") ?? (object?)sp.GetKeyedService<{|SGIOC507:Func<IService>|}>("k");
            }
            """,
            Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        string constructors = SnapshotHelper.Constructors(container);
        await Assert.That(constructors).Contains("__Get_Consumer_").And.DoesNotContain("__Get_Service_");
        await Assert.That(container).DoesNotContain("global::System.Lazy<global::App.IService>").And.DoesNotContain("global::System.Func<global::App.IService>");
    }

    [Test]
    public async Task AsyncInjectionMethod_TwoCandidates_TheLookupOfTheServiceAndOfItsTaskThrow()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Slow : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Fast : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IEnumerable<Task<IService>> all);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        string lookup = SnapshotHelper.Members(result.GetGeneratedSource("AppContainer.g.cs")!, "__lookup");
        await Assert.That(lookup)
            .Contains("{ typeof(global::App.IService), static c => throw new global::System.InvalidOperationException(\"More than one registration provides 'App.IService': App.Fast, App.Slow.\") },")
            .And.Contains("{ typeof(global::System.Threading.Tasks.Task<global::App.IService>), static c => throw new global::System.InvalidOperationException(\"More than one registration provides 'App.IService': App.Fast, App.Slow.\") },");
    }

    [Test]
    public async Task SGIOC303_ExplicitOnlyContainer_ReportedByTheFullCheckOnly()
    {
        await RunAsync(Usings + """
            public sealed class Store
            {
                public Task InitAsync() => Task.CompletedTask;
            }

            public sealed class User(Store store);

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Store), ServiceLifetime.Singleton)]
            [IocInjectMember(typeof(Store), nameof(Store.InitAsync))]
            [IocRegisterFor(typeof(User), ServiceLifetime.Singleton)]
            public partial class {|SGIOC303:AppContainer|};
            """);
    }

    [Test]
    public async Task AsyncInjectionMethod_EagerFailure_DisposesTheTaskThatADependencyCreated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Store : IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class User(Task<Store> store) : IDisposable
            {
                public void Dispose() { }
            }
            """ + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.Constructors(result.GetGeneratedSource("AppContainer.g.cs")!));
    }

    private const string Mixed = Usings + """
        public interface IService;
        public interface IPlain;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
        public sealed class Slow : IService
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService), typeof(IPlain)])]
        public sealed class Fast : IService, IPlain;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Key = "a")]
        public sealed class KeyedSlow : IService
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService), typeof(IPlain)], Key = "b")]
        public sealed class KeyedFast : IService, IPlain;

        """;

    [Test]
    public async Task AsyncCandidate_Container_TheCollectionOfTasksIsInTheLookupWithoutADemand()
    {
        // No dependency site asks for a collection. IPlain has no asynchronous candidate, so it has no collection of tasks
        GeneratorTestResult result = await RunAsync(Mixed + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain("global::System.Threading.Tasks.Task<global::App.IPlain>");

        // The collection of tasks belongs to the service type: the key "b" has it too, with its synchronous candidate
        const string Collection = "typeof(global::System.Collections.Generic.IEnumerable<global::System.Threading.Tasks.Task<global::App.IService>>)";
        await Assert.That(source).Contains($"{Collection}, k0,").And.Contains($"{Collection}, k1,");
        await Verify(SnapshotHelper.MembersByPrefix(source, ["__lookup", "__BuildKeyedLookup"], "__All_Task"));
    }

    [Test]
    public async Task AsyncCandidate_ServiceCollectionExtension_ASynchronousCandidateOfTheSameServiceHasAStandInToo()
    {
        // The site of Task<IService> and the collections of tasks read IocTask<IService>: each candidate must have one
        GeneratorTestResult result = await RunAsync(
            Mixed + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer(
                {|SGIOC504:Task<IService> last|},
                IEnumerable<Task<IService>> all,
                [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IService>> keyed,
                Task<IPlain> plain);
            """,
            Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).DoesNotContain("IocTask<global::App.IPlain>");

        // A request by Type with AnyKey gets the tasks of all keys: MS.DI has no registration of Task<S> to collect
        await Assert.That(source).Contains("AddKeyedTransient<global::System.Collections.Generic.IEnumerable<global::System.Threading.Tasks.Task<global::App.IService>>>(services, global::Microsoft.Extensions.DependencyInjection.KeyedService.AnyKey, static (sp, key) =>");
        await Verify(SnapshotHelper.Members(source, "AddApp"));
    }

    [Test]
    public async Task AsyncCandidate_ServiceCollectionExtension_TheCollectionOfTasksIsRegisteredWithoutADemand()
    {
        // As in the container: without a key and for all keys. IPlain has no asynchronous candidate
        GeneratorTestResult result = await RunAsync(Mixed, Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        const string Collection = "Transient<global::System.Collections.Generic.IEnumerable<global::System.Threading.Tasks.Task<global::App.IService>>>(services, ";
        await Assert.That(source).Contains($".TryAdd{Collection}static sp =>").And.Contains($".TryAddKeyed{Collection}global::Microsoft.Extensions.DependencyInjection.KeyedService.AnyKey, static (sp, key) =>");
        await Assert.That(source).DoesNotContain("global::System.Threading.Tasks.Task<global::App.IPlain>");
    }

    [Test]
    public async Task AsyncCandidate_ServiceCollectionExtensionWithAKeyEqualOnlyAtRunTime_TheSiteReadsTheStandInWhenTheKeysAreEqual()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public static class Keys
            {
                public static readonly string A = "a";
            }

            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], KeyType = KeyType.Csharp, Key = nameof(Keys.A))]
            public sealed class Slow : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(
                [IocInject(Key = "a")] Task<IService> task,
                [IocInject(Key = "a")] IEnumerable<Task<IService>> tasks);
            """,
            Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Verify(SnapshotHelper.MembersByPrefix(source, ["AddApp"], "__Create_Consumer_"));
    }

    [Test]
    public async Task AsyncCandidate_ServiceCollectionExtension_EachKindOfSynchronousCandidateHasAStandIn()
    {
        // A disposable Transient (through its private holder), a decorator chain, an instance, a factory, and a candidate
        // inside the condition of its tag
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Tags = ["slow"])]
            public sealed class Slow : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)])]
            public sealed class Disposable : IService, IDisposable { public void Dispose() { } }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Decorated : IService;

            public sealed class Logging(IService inner) : IService;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Tags = ["fast"])]
            public sealed class Tagged : IService;

            public sealed class Fixed : IService;

            public static class Sources
            {
                [IocInstance(ServiceTypes = [typeof(IService)])]
                public static readonly Fixed Instance = new();

                [IocFactory(ServiceLifetime.Singleton)]
                public static IService Create() => new Fixed();
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IEnumerable<Task<IService>> all);
            """,
            Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        string[] standIns = [.. source.Split('\n').Where(static l => l.Contains("<global::SourceGen.Ioc.IocTask<global::App.IService>>(services", StringComparison.Ordinal))];
        await Assert.That(standIns.Length).IsEqualTo(6);
        await Assert.That(standIns.Count(static l => l.Contains("Task.FromResult<global::App.IService>(", StringComparison.Ordinal))).IsEqualTo(5);

        // The disposable Transient comes from its tracked holder, and the decorated one from the holder of its chain
        await Assert.That(standIns.Any(static l => l.Contains("__kt_Disposable_IService_", StringComparison.Ordinal))).IsTrue();
        await Assert.That(standIns.Any(static l => l.Contains("AddSingleton<", StringComparison.Ordinal) && l.Contains("__k_Decorated_IService_", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AsyncInjectionMethod_Deterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Services + Container, Extension],
            new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });
}
