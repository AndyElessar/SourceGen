using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Asynchronous factories: a factory method that returns <c>Task&lt;T&gt;</c> (Semantics.spec, "Asynchronous services";
/// Annotations.spec, "Service types of a factory"; Analysis.Model.spec, "Asynchronous classification", "Disposal kind";
/// Container.Output.spec and ServiceCollection.Output.spec, "Asynchronous closed definitions").
/// </summary>
public class AsyncFactoryTests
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
        public interface IRepo;
        public interface IJob;
        public sealed class SystemClock : IClock;
        public sealed class Repo : IRepo;
        public sealed class Job : IJob;
        public sealed class Handle : IDisposable { public void Dispose() { } }

        [IocRegister(ServiceLifetime.Singleton)]
        public sealed class Settings;

        public static class Factories
        {
            // IClock is an interface: the disposal tests the type of the result at run time
            [IocFactory(ServiceLifetime.Singleton)]
            public static Task<IClock> CreateClockAsync(Settings settings) => Task.FromResult<IClock>(new SystemClock());

            [IocFactory(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo)], Key = "main")]
            public static Task<Repo> CreateRepoAsync([ServiceKey] string key, in Settings settings) => Task.FromResult(new Repo());

            [IocFactory(ServiceLifetime.Singleton)]
            public static Task<Handle> CreateHandleAsync() => Task.FromResult(new Handle());

            [IocFactory(ServiceLifetime.Transient)]
            public static Task<IJob> CreateJobAsync() => Task.FromResult<IJob>(new Job());
        }

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Consumer(
            Task<IClock> clock,
            [FromKeyedServices("main")] Task<IRepo> repo,
            Task<Handle> handle,
            Func<Task<IJob>> job,
            IEnumerable<Task<IClock>> clocks);

        """;

    private const string Container = """

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" },
    };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    private static bool HasSource(GeneratorTestResult result, string name) => result.GeneratedSources.Any(s => s.HintName.Contains(name, StringComparison.Ordinal));

    [Test]
    public async Task AsyncFactory_Container_AwaitsTheMethodChecksNullAndCachesTheTask()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(
            result.GetGeneratedSource("AppContainer.g.cs")!,
            ["__Singletons", "__lookup", "__BuildKeyedLookup", "__DisposeInstances", "DisposeAsync"],
            "__Get_Factories_", "__Create_Factories_", "__CreateAsync_", "__Task_", "__CreateTask_"));
    }

    [Test]
    public async Task AsyncFactory_ServiceCollectionExtension_RegistersAnOwnerAndAStandInForEachServiceType()
    {
        GeneratorTestResult result = await RunAsync(Services, Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AsyncFactory_ThreadSafeStrategy_Compiles(int strategy)
    {
        GeneratorTestResult result = await RunAsync(Services + $$"""

            [IocContainer(IntegrateServiceProvider = false, ThreadSafeStrategy = (ThreadSafeStrategy){{strategy}})]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncFactory_ContainerWithFallbackProvider_Compiles()
    {
        GeneratorTestResult result = await RunAsync(Services + """

            [IocContainer]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task AsyncFactory_FactoryFor_IsAsynchronousToo()
    {
        GeneratorTestResult result = await RunAsync("""
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            [assembly: IocFactoryFor(nameof(App.Clocks.CreateAsync), ServiceLifetime.Singleton)]
            namespace App;

            public interface IClock;
            public sealed class SystemClock : IClock;

            public static class Clocks
            {
                public static Task<IClock> CreateAsync() => Task.FromResult<IClock>(new SystemClock());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<IClock> clock);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("await (global::App.Clocks.CreateAsync() ?? throw");
    }

    [Test]
    public async Task SGIOC303_SynchronousDependencyOnAnAsyncFactory_ReportedAtTheSiteAndNothingIsGenerated()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IClock;
            public sealed class SystemClock : IClock;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static Task<IClock> CreateAsync() => Task.FromResult<IClock>(new SystemClock());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC303:IClock clock|}, Lazy<Task<IClock>> valid);
            """ + Container,
            Extension);

        await Assert.That(Message(result, "SGIOC303"))
            .IsEqualTo("'App.Factories.CreateAsync()' is initialized asynchronously because its factory method returns Task<T>; 'App.Consumer → clock' must depend on Task<App.IClock>");
        await Assert.That(HasSource(result, "AppContainer")).IsFalse();
        await Assert.That(HasSource(result, "ServiceCollectionExtensions")).IsFalse();
    }

    [Test]
    [Arguments("Task<int>", "int", "SGIOC004", "it is a value type")]
    [Arguments("Task<IServiceProvider>", "System.IServiceProvider", "SGIOC004", "it is a built-in service")]
    public async Task SGIOC004_ResultOfTheTaskIsNotAServiceType_Reported(string returnType, string display, string id, string reason)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            public static class Factories
            {
                [{|{{id}}:IocFactory(ServiceLifetime.Singleton)|}]
                public static {{returnType}} CreateAsync() => null!;
            }
            """);

        await Assert.That(Message(result, id)).Contains($"'{display}'").And.Contains(reason);
    }

    [Test]
    public async Task SGIOC006_TaskOfAWrapperType_Reported()
    {
        await RunAsync(Usings + """
            public interface IClock;

            public static class Factories
            {
                [{|SGIOC006:IocFactory(ServiceLifetime.Singleton)|}]
                public static Task<Task<IClock>> CreateAsync() => null!;
            }
            """);
    }

    [Test]
    public async Task SGIOC004_GenericAsyncFactoryThatReturnsItsTypeParameter_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [{|SGIOC004:IocFactory(ServiceLifetime.Singleton)|}]
                public static Task<T> CreateAsync<T>() where T : class => null!;
            }
            """);

        await Assert.That(Message(result, "SGIOC004")).Contains("it is a type parameter");
    }

    [Test]
    public async Task SGIOC403_TransientAsyncFactoryOfDisposableType_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Handle : IDisposable { public void Dispose() { } }
            public interface IClock;
            public sealed class SystemClock : IClock;

            public static class Factories
            {
                // The disposal kind comes from the result type of the task
                [IocFactory(ServiceLifetime.Transient)]
                public static Task<Handle> CreateHandleAsync() => Task.FromResult(new Handle());

                // The disposal kind is "run-time check": not reported, and the container does not track the object
                [IocFactory(ServiceLifetime.Transient)]
                public static Task<IClock> CreateClockAsync() => Task.FromResult<IClock>(new SystemClock());
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC403:AppContainer|};
            """);

        await Assert.That(Message(result, "SGIOC403")).IsEqualTo("Transient 'App.Factories.CreateHandleAsync()' is disposable (IDisposable); the container does not track transient services");
    }

    [Test]
    public async Task AsyncFactory_SealedResultThatIsNotDisposable_HasNoDisposal()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Settings;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static Task<Settings> CreateAsync() => Task.FromResult(new Settings());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<Settings> settings);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain("__DisposeLaterAsync").And.DoesNotContain("__DisposeLostAsync");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).DoesNotContain("__DisposeLostAsync");
    }

    [Test]
    public async Task GenericAsyncFactory_BothOutputs_CallTheMethodWithTheTypeArgumentsOfEachClosedType()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IRepo<T>;
            public sealed class Repo<T> : IRepo<T>;
            public interface IEntity;
            public sealed class Order : IEntity;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static Task<IRepo<T>> CreateAsync<T>() where T : IEntity => Task.FromResult<IRepo<T>>(new Repo<T>());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<IRepo<Order>> orders, IEnumerable<Task<IRepo<int>>> none);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        const string Call = "await (global::App.Factories.CreateAsync<global::App.Order>() ?? throw";
        await Assert.That(container).Contains(Call).And.DoesNotContain("CreateAsync<int>");
        await Assert.That(extension).Contains(Call).And.DoesNotContain("CreateAsync<int>");
    }

    [Test]
    public async Task SGIOC303_SynchronousDependencyOnAGenericAsyncFactory_Reported()
    {
        await RunAsync(Usings + """
            public interface IRepo<T>;
            public sealed class Repo<T> : IRepo<T>;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static Task<IRepo<T>> CreateAsync<T>() => Task.FromResult<IRepo<T>>(new Repo<T>());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> repo);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC303:AppContainer|};
            """);
    }

    [Test]
    public async Task AsyncFactory_ServiceTypeThatIsNotABaseOfTheResult_ConvertsWithTheStaticCast()
    {
        // ITimer is not a base of IClock: the projection casts as a synchronous factory does, and the cast runs at run time
        GeneratorTestResult result = await RunAsync(
            Usings + """
            public interface IClock;
            public interface ITimer;
            public sealed class SystemClock : IClock, ITimer;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Scoped, ServiceTypes = [typeof(IClock), typeof(ITimer)])]
                public static Task<IClock> CreateAsync() => Task.FromResult<IClock>(new SystemClock());
            }

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Consumer(Task<IClock> clock, Task<ITimer> timer);
            """ + Container,
            Extension);

        await result.VerifyCompilableAsync();
        const string Cast = "static r => (global::App.ITimer)r)";
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains(Cast);
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains(Cast);

        // The disposal of the scope tests the type of the result at run time
        await Assert.That(SnapshotHelper.MembersByPrefix(container, ["__DisposeInstances"])).Contains("is global::System.IDisposable disposable");
    }

    [Test]
    public async Task SGIOC026_GenericAsyncFactoryInAnOpenGenericType_ARequiredDependencyFindsTheErrorNode()
    {
        // The error node has the result type of the task: the dependency on its Task causes no other diagnostic
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IPair<TFirst, TSecond>;

            public static class Factories<T>
            {
                [{|SGIOC026:IocFactory(ServiceLifetime.Singleton)|}]
                public static Task<IPair<T, U>> CreateAsync<U>() => null!;

                [{|SGIOC026:IocFactory(ServiceLifetime.Singleton)|}]
                public static Task<U> CreateAnyAsync<U>() where U : class => null!;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<IPair<int, string>> pair);
            """ + Container);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task AsyncFactory_Deterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [DiagnosticMarkup.Parse(Services + Container).Sources[0], Extension]);
}
