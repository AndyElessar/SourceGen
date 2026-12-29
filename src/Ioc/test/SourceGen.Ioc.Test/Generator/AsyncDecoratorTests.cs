using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The decorator chain of an asynchronous service (Semantics.spec, "Asynchronous services", "Decorators";
/// Container.Output.spec, "Asynchronous closed definitions"; ServiceCollection.Output.spec, "Asynchronous decorator chain").
/// </summary>
public class AsyncDecoratorTests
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
        public sealed class Service : IService, IOther, IDisposable
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
            public void Dispose() { }
        }

        public sealed class Retry(IService inner) : IService;

        public sealed class Logging(ILog log, IService inner) : IService, IDisposable
        {
            [IocInject]
            public void Initialize(ILog other) { }

            public void Dispose() { }
        }

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IScopedService)], Decorators = [typeof(ScopedDecorator)])]
        public sealed class ScopedService : IScopedService
        {
            [IocInject] public Task InitAsync(ILog log) => Task.CompletedTask;
        }

        public interface IScopedService;
        public sealed class ScopedDecorator(IScopedService inner, ILog log) : IScopedService, IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ITransientService)], Decorators = [typeof(TransientDecorator)], Key = "k")]
        public sealed class TransientService : ITransientService
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        public interface ITransientService;
        public sealed class TransientDecorator(ITransientService inner, [ServiceKey] string key) : ITransientService;

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(
            Task<IService> service,
            Task<IOther> other,
            Task<Service> self,
            Lazy<Task<IScopedService>> scoped,
            [FromKeyedServices("k")] Task<ITransientService> transient,
            IEnumerable<Task<IService>> all);

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static readonly GeneratorRunOptions Options = new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    [Test]
    public async Task AsyncChain_Container_BuildsTheChainAfterTheTaskOfTheInstance()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(
            result.GetGeneratedSource("AppContainer.g.cs")!,
            ["__Singletons", "__DisposeInstances", "DisposeAsync"],
            "__Task_", "__CreateTask_", "__CreateChainAsync_", "__DecorateAsync_", "__Layer", "__Get_Consumer_"));
    }

    [Test]
    public async Task Disposal_CachedTasksOfAsynchronousDefinitions_ObservesEachOneThatIsNotCompleteBeforeTheDisposedState()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        // The task of the instance, of each projection and of each chain, for each lifetime. A Transient caches no task
        // (Container.Output.spec, "Asynchronous closed definitions" under "Disposal"; ADR IocRewrite/0020)
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string disposeAsync = SnapshotHelper.MembersByPrefix(source, ["DisposeAsync"]);
        int observe = disposeAsync.IndexOf("__ObservePendingTasks();", StringComparison.Ordinal);
        await Assert.That(observe).IsGreaterThan(0);
        await Assert.That(observe).IsLessThan(disposeAsync.IndexOf("Interlocked.Exchange(ref __disposed, 1)", StringComparison.Ordinal));
        // The method sets the mark that a resolver reads after it stores a task, before it reads the cached tasks. The
        // mark is not the guard of a second call: with two disposals at the same time, the one that sets the disposed
        // state must read the cached tasks first
        string pending = SnapshotHelper.MembersByPrefix(source, ["__ObservePendingTasks"]);
        int mark = pending.IndexOf("Interlocked.Exchange(ref __disposing, 1);", StringComparison.Ordinal);
        int guard = pending.IndexOf("Volatile.Read(ref __disposed) != 0", StringComparison.Ordinal);
        await Assert.That(mark).IsGreaterThan(0);
        await Assert.That(guard).IsGreaterThan(mark);
        await Assert.That(pending.IndexOf("__Observe(", StringComparison.Ordinal)).IsGreaterThan(guard);
        await Assert.That(pending).DoesNotContain("Interlocked.Exchange(ref __disposing, 1) != 0");
        await Verify(SnapshotHelper.MembersByPrefix(source, ["Dispose", "__ObservePendingTasks", "__Observe", "__ObserveLate"]));
    }

    [Test]
    public async Task Disposal_NoCachedTaskOfAnAsynchronousDefinition_ObservesNothing()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IJob;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Plain : IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)])]
            public sealed class Job : IJob
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(Plain plain, Task<IJob> job);

            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("__Observe");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("__disposing");
    }

    [Test]
    public async Task AsyncChain_ServiceCollectionExtension_RegistersAnOwnerOfEachChain()
    {
        GeneratorTestResult result = await RunAsync(Services, Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs"));
    }

    [Test]
    public async Task AsyncChain_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Services + Container, Extension], Options);

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AsyncChain_ThreadSafeStrategy_Compiles(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Services + $$"""
            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}}, EagerResolveOptions = EagerResolveOptions.SingletonAndScoped)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;

        // The chain is built one time: a lock protects its task for each strategy but None. The task of the chain of a
        // Singleton has a lock of its own
        await Assert.That(source.Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
        await Assert.That(source.Contains("lock(s.__lockOf_t_Service_IService_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
    }

    [Test]
    public async Task AsyncChain_EagerFailure_DisposesTheLayersAndTheTask()
    {
        // A Singleton that depends on Task<IService> is eager: the catch disposes the layers and the task that it created
        GeneratorTestResult result = await RunAsync(Services + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Starter(Task<IService> service);

            [IocContainer(IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.Singleton)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string constructor = SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, ["AppContainer"]);
        await Assert.That(constructor).Contains("__DisposeLost(i");
        await Assert.That(constructor).Contains("__DisposeLaterAsync(i");

        // The catch observes each cached task that is not complete, as a disposal does, before it sets the disposed state
        int observe = constructor.IndexOf("__ObservePendingTasks();", StringComparison.Ordinal);
        await Assert.That(observe).IsGreaterThan(0);
        await Assert.That(observe).IsLessThan(constructor.IndexOf("Interlocked.Exchange(ref __disposed, 1)", StringComparison.Ordinal));
    }

    [Test]
    public async Task AsyncChain_FuncWithArguments_BuildsTheChainAroundTheTask()
    {
        // The Transient chain of a Func with arguments. Its middle layer and its instance are disposable, so the service
        // collection extension gives them to an empty holder
        const string Source = Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Outer), typeof(Middle)])]
            public sealed class Service(string name) : IService, IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            public sealed class Outer(IService inner) : IService;

            public sealed class Middle(IService inner) : IService, IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(Func<string, Task<IService>> create);

            """;
        GeneratorTestResult extension = await RunAsync(Source, Extension);
        await extension.VerifyCompilableAsync();
        string generated = extension.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(generated).Contains("Deferred<global::App.IService>()");
        await Assert.That(generated).Contains("return holder.Fill((global::App.IService)l0, l1, instance);");

        // The container: a Transient with a disposable instance is an error there, so its types are not disposable
        GeneratorTestResult container = await RunAsync(Source.Replace(", IDisposable", string.Empty, StringComparison.Ordinal) + Container);
        await container.VerifyCompilableAsync();
        await Assert.That(container.GetGeneratedSource("AppContainer.g.cs")!).Contains("__DecorateAsync_Service_IService_");
    }

    [Test]
    public async Task AsyncChain_DecoratorWithOptionalMembersAndFallbackProvider_Compiles()
    {
        // Each dependency of a layer is resolved before the first await: also a member that keeps its initializer, a
        // dependency by reference and [ServiceKey]
        const string Source = Usings + """
            public interface IService;
            public interface IMissing;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Key = 7, Decorators = [typeof(Decorator)])]
            public sealed class Service : IService
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            public sealed class Decorator(IService inner, in IServiceProvider provider, [ServiceKey] int key, IMissing? missing = null) : IService
            {
                [IocInject] public IMissing? Kept { get; set; } = null;
                [IocInject] public required IServiceProvider Required { get; init; }
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer([FromKeyedServices(7)] Task<IService> service);

            """;
        GeneratorTestResult withFallback = await RunAsync(Source + """
            [IocContainer]
            public partial class AppContainer;
            """);
        await withFallback.VerifyCompilableAsync();

        GeneratorTestResult withoutFallback = await RunAsync(Source + Container, Extension);
        await withoutFallback.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncChain_OtherShapes_Compile()
    {
        // An open generic chain, two service types with chains on one closed definition, and keyed chains with tags
        const string Source = Usings + """
            public interface IRepo<T>;
            public interface ILeft;
            public interface IRight;
            public interface IKeyed;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(RepoLayer<>)])]
            public sealed class Repo<T> : IRepo<T>, IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            public sealed class RepoLayer<T>(IRepo<T> inner) : IRepo<T>, IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(ILeft), typeof(IRight)], Decorators = [typeof(LeftLayer), typeof(RightLayer)])]
            public sealed class Pair : ILeft, IRight, IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            public sealed class LeftLayer(ILeft inner) : ILeft, IDisposable
            {
                public void Dispose() { }
            }

            public sealed class RightLayer(IRight inner, Task<IRepo<int>> repo) : IRight, IAsyncDisposable
            {
                public ValueTask DisposeAsync() => default;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IKeyed)], Key = "a", Tags = ["t"], Decorators = [typeof(KeyedLayer)])]
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IKeyed)], Key = "b", Decorators = [typeof(KeyedLayer)])]
            public sealed class Keyed : IKeyed
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }

            public sealed class KeyedLayer(IKeyed inner, [ServiceKey] string key) : IKeyed, IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer(
                Task<IRepo<string>> repo,
                Task<ILeft> left,
                Task<IRight> right,
                [FromKeyedServices("b")] Task<IKeyed> keyed,
                IDictionary<string, Task<IKeyed>> all);

            """;
        GeneratorTestResult result = await RunAsync(Source + """
            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["t"])]
            public partial class AppContainer;
            """, Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("__CreateChainAsync_Pair_ILeft_");
        await Assert.That(container).Contains("__CreateChainAsync_Pair_IRight_");
        await Assert.That(container).Contains("__CreateChainAsync_Repo_IRepo_");
    }

    [Test]
    public async Task AsyncChain_FuncWithArguments_ADependencyOfALayerFails_TheTaskOfTheInstanceIsNotLeft()
    {
        // The task of the instance runs before the chain resolves the dependencies of its layers. The service
        // collection extension disposes a disposable instance; the container only waits for the task
        const string Source = Usings + """
            public interface IService;
            public interface ILog;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service(int number) : IService, IDisposable
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            public sealed class Logging(IService inner, ILog log) : IService;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(Func<int, Task<IService>> create);

            """;
        GeneratorTestResult extension = await RunAsync(Source, Extension);
        await extension.VerifyCompilableAsync();
        await Assert.That(extension.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("await __DisposeLostAsync(await task.ConfigureAwait(false)).ConfigureAwait(false);");

        GeneratorTestResult container = await RunAsync(Source.Replace(", IDisposable", string.Empty, StringComparison.Ordinal).Replace("public void Dispose() { }", string.Empty, StringComparison.Ordinal) + Container);
        await container.VerifyCompilableAsync();
        string decorate = SnapshotHelper.MembersByPrefix(container.GetGeneratedSource("AppContainer.g.cs")!, [], "__DecorateAsync_");
        await Assert.That(decorate).Contains("        await task.ConfigureAwait(false);");
    }

    [Test]
    public async Task AsyncChain_ByInjectMemberAttribute_IsGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            "[assembly: SourceGen.Ioc.IocInjectMember(typeof(App.Service), nameof(App.Service.InitAsync))]",
            Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService
            {
                public Task InitAsync() => Task.CompletedTask;
            }

            public sealed class Logging(IService inner) : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<IService> service);

            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("__CreateChainAsync_Service_IService_");
    }

    private const string DecoratorServices = Usings + """
        public interface ILog;
        public interface IService;
        public interface IOther;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
        public sealed class Log : ILog;

        // The instance is synchronous: only its decorator makes the closed definition asynchronous
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService), typeof(IOther)], Decorators = [typeof(Warming)])]
        public sealed class Service(ILog log) : IService, IOther, IDisposable
        {
            [IocInject] public void Init(ILog log) { }
            public void Dispose() { }
        }

        public sealed class Warming(IService inner) : IService, IDisposable
        {
            [IocInject] public Task WarmAsync(ILog log) => Task.CompletedTask;
            public void Dispose() { }
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)], Decorators = [typeof(JobWarming)])]
        public sealed class Job : IJob;
        public interface IJob;
        public sealed class JobWarming(IJob inner) : IJob
        {
            [IocInject] public Task WarmAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(Task<IService> service, Task<IOther> other, Task<Service> self, Task<IJob> job);

        """;

    [Test]
    public async Task AsyncDecorator_Container_MakesTheClosedDefinitionAsynchronous()
    {
        GeneratorTestResult result = await RunAsync(DecoratorServices + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(
            result.GetGeneratedSource("AppContainer.g.cs")!,
            ["__lookup"],
            "__CreateAsync_", "__Get_Job_", "__Task_", "__CreateChainAsync_", "__DecorateAsync_", "__Layer"));
    }

    [Test]
    public async Task AsyncDecorator_ServiceCollectionExtension_MakesTheClosedDefinitionAsynchronous()
    {
        GeneratorTestResult result = await RunAsync(DecoratorServices, Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs"));
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AsyncDecorator_ThreadSafeStrategyAndScoped_Compile(int strategy)
    {
        GeneratorTestResult result = await RunAsync(
            DecoratorServices.Replace("ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)", "ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)", StringComparison.Ordinal) + $$"""
            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}}, EagerResolveOptions = EagerResolveOptions.SingletonAndScoped)]
            public partial class AppContainer;
            """,
            Extension);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncDecorator_SynchronousDependency_SGIOC303()
    {
        // The service type that has no chain is asynchronous too: the unit is the closed definition
        GeneratorTestResult result = await RunAsync(DecoratorServices + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Wrong({|SGIOC303:IOther other|});

            """ + Container);

        await Assert.That(result.ReportedDiagnostics.Single(d => d.Id == "SGIOC303").GetMessage(CultureInfo.InvariantCulture))
            .StartsWith("'App.Service' is initialized asynchronously because its decorator 'App.Warming' has an asynchronous injection method; 'App.Wrong → other' must depend on Task<App.IOther>");
    }

    [Test]
    public async Task AsyncDecorator_CollectionOfTheService_SGIOC303OnTheContainerOnly()
    {
        // A collection is not a definite edge: only the full check of the container reports it, with the same cause
        GeneratorTestResult result = await RunAsync(DecoratorServices + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class All(IEnumerable<IService> all);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC303:AppContainer|};
            """);

        await Assert.That(result.ReportedDiagnostics.Single(d => d.Id == "SGIOC303").GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("'App.Service' is initialized asynchronously because its decorator 'App.Warming' has an asynchronous injection method; 'App.All → all' must depend on Task<App.IService>");
    }

    [Test]
    public async Task AsyncDecorator_RemovedByItsConstraints_TheClosedTypeStaysSynchronous()
    {
        // The asynchronous decorator stays on the chain of IRepo<string> only: IRepo<int> is synchronous
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Warming<>)])]
            public sealed class Repo<T> : IRepo<T>;

            public sealed class Warming<T>(IRepo<T> inner) : IRepo<T> where T : class
            {
                [IocInject] public Task WarmAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers, Task<IRepo<string>> names);

            """ + Container, Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("__CreateChainAsync_Repo_IRepo_");
    }

    [Test]
    public async Task AsyncDecorator_SynchronousCandidateOfTheSameService_HasAStandIn()
    {
        GeneratorTestResult result = await RunAsync(DecoratorServices.Replace("Task<IService> service, ", string.Empty, StringComparison.Ordinal) + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
            public sealed class Plain : IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class All(IEnumerable<Task<IService>> all);

            """ + Container, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("new global::SourceGen.Ioc.IocTask<global::App.IService>(global::System.Threading.Tasks.Task.FromResult<global::App.IService>(");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("typeof(global::System.Collections.Generic.IEnumerable<global::System.Threading.Tasks.Task<global::App.IService>>)");
    }

    [Test]
    public async Task AsyncDecorator_FuncWithArgumentsAndFallbackProvider_Compile()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;
            public interface IMissing;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IService)], Decorators = [typeof(Warming)])]
            public sealed class Service(string name) : IService;

            public sealed class Warming(IService inner) : IService
            {
                [IocInject] public Task WarmAsync(IMissing? missing = null) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(Func<string, Task<IService>> create);

            [IocContainer]
            public partial class AppContainer;
            """, Extension);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncDecorator_KeyedTaggedAndExplicitOnly_Compile()
    {
        // A keyed Scoped definition with an asynchronous decorator on one chain and a synchronous disposable decorator on
        // the other; the same type in an ExplicitOnly container, and a tagged definition in a container with IncludeTags
        const string Source = Usings + """
            public interface IA;
            public interface IB;
            public interface IC;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IA), typeof(IB)], Key = "k", Decorators = [typeof(AsyncA), typeof(PlainB)])]
            public sealed class Both : IA, IB;

            public interface ID;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ID)], Key = "d")]
            public sealed class Dee : ID;

            public sealed class AsyncA(IA inner, [ServiceKey] string key) : IA
            {
                [IocInject] public Task<IC>? Other { get; set; } = null;
                [IocInject] public Task WarmAsync([FromKeyedServices("d")] ID d) => Task.CompletedTask;
            }

            public sealed class PlainB(IB inner) : IB, IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IC)], Tags = ["t"], Decorators = [typeof(AsyncC)])]
            public sealed class Tagged : IC;

            public sealed class AsyncC(IC inner) : IC
            {
                [IocInject] public Task WarmAsync() => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer([FromKeyedServices("k")] Task<IA> a, [FromKeyedServices("k")] Task<IB> b);

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["t"])]
            public partial class AppContainer;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Both), ServiceLifetime.Scoped, ServiceTypes = [typeof(IA), typeof(IB)], Key = "k", Decorators = [typeof(AsyncA), typeof(PlainB)])]
            [IocRegisterFor(typeof(Dee), ServiceLifetime.Singleton, ServiceTypes = [typeof(ID)], Key = "d")]
            public partial class ExplicitContainer
            {
                [IocInject(Key = "k")] public partial Task<IA> A { get; }
            }
            """;
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Source, Extension],
            new() { GlobalOptions = Options.GlobalOptions, AllowedInputErrors = new HashSet<string> { "CS9248" } });
        await result.VerifyDiagnosticsAsync([]);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("ExplicitContainer.g.cs")!).Contains("__CreateChainAsync_Both_IA_");
    }

    [Test]
    public async Task AsyncDecorator_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([DecoratorServices + Container, Extension], Options);
}
