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

        // The chain is built one time: the lock of the lifetime protects it for each strategy but None
        await Assert.That(source.Contains("lock(s.__lock_Service_", StringComparison.Ordinal)).IsEqualTo(strategy != 0);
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
}
