using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// A composition root closes open registrations of its own assembly and of a module with the internal types of another
/// module that imports none of them (Module.Output.spec, "Closing by the composition root"). The tests run the generated
/// container and the generated service collection extension.
/// </summary>
public class AcceptEntryScenarioTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Contracts = Usings + """
        namespace Contracts;

        public interface IDescribe
        {
            string Describe();
        }

        public interface IRepo<T> : IDescribe;
        public interface IStore<T> : IDescribe;
        public interface IValidator<T> : IDescribe;
        public interface ICache<T> : IDescribe;
        public interface IMaker<T> : IDescribe;
        public interface ILoader<T> : IDescribe;
        public interface IClock;
        public interface IUnused;
        """;

    // The module of the open registrations: internal implementation types, an internal dependency, a generic decorator,
    // a key, a generic factory, and an asynchronous injection method
    private const string Infra = Usings + """
        using Contracts;

        namespace Infra;

        internal interface IDb
        {
            string Name { get; }
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IDb)])]
        internal sealed class Db : IDb
        {
            public string Name => "db";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IStore<>)], Decorators = [typeof(Audit<>)])]
        internal sealed class Store<T>(IDb db, IValidator<T> validator, Lazy<IValidator<T>> lazy, IEnumerable<IValidator<T>> all, Func<IValidator<T>> make, IReadOnlyDictionary<string, IValidator<T>> map, IEnumerable<KeyValuePair<string, IValidator<T>>> pairs, IClock? clock = null, IUnused? missing = null) : IStore<T>
        {
            public string Describe() => $"Store<{typeof(T).Name}>({db.Name},{validator.Describe()},{ReferenceEquals(lazy.Value, validator)},{all.Count()},{ReferenceEquals(make(), validator)},{clock is not null},{missing is null},{map["strict"].Describe()},{pairs.Single().Key})";
        }

        internal sealed class Audit<T>(IStore<T> inner, IDb db) : IStore<T>
        {
            public string Describe() => $"Audit[{db.Name}]({inner.Describe()})";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICache<>)], Key = "main")]
        internal sealed class Cache<T>([ServiceKey] string key) : ICache<T>
        {
            public string Describe() => $"Cache<{typeof(T).Name}>[{key}]";
        }

        public static class Makers
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IMaker<T> Create<T>(IClock clock) => new Maker<T>();
        }

        internal sealed class Maker<T> : IMaker<T>
        {
            public string Describe() => $"Maker<{typeof(T).Name}>";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
        internal sealed class Loader<T> : ILoader<T>
        {
            private bool loaded;

            [IocInject]
            public async Task LoadAsync(IDb db)
            {
                await Task.Yield();
                loaded = db is not null;
            }

            public string Describe() => $"Loader<{typeof(T).Name}>:{loaded}";
        }

        [IocModule]
        public partial class InfraModule;
        """;

    // The module of the internal types. It references only the contracts
    private const string Orders = Usings + """
        using Contracts;

        [assembly: IocDiscover(typeof(Task<ILoader<Orders.Order>>))]

        namespace Orders;

        internal sealed class Order;

        internal readonly struct Line;

        public interface IReport
        {
            string Describe();
        }

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IReport)])]
        internal sealed class Report(
            IRepo<Order> repo,
            IRepo<Line> lines,
            IRepo<List<Order>> list,
            IRepo<Order[]> array,
            IStore<Order> store,
            [IocInject(Key = "main")] ICache<Order> cache,
            IMaker<Line> maker,
            IEnumerable<IRepo<Order>> repos,
            Lazy<IStore<Line>> lazyStore) : IReport
        {
            public string Describe() => string.Join("\n", repo.Describe(), lines.Describe(), list.Describe(), array.Describe(), store.Describe(), cache.Describe(), maker.Describe(), repos.Count().ToString(), lazyStore.Value.Describe());
        }

        [IocModule]
        public partial class OrdersModule;
        """;

    // The composition root: its own open registrations, with a generic decorator and a dependency of its own
    private const string App = Usings + """
        using Contracts;

        [assembly: IocImportModule(typeof(Infra.InfraModule))]
        [assembly: IocImportModule(typeof(Orders.OrdersModule))]
        [assembly: IocServiceCollectionExtensions(Name = "App")]

        namespace App;

        [IocRegister(ServiceLifetime.Singleton)]
        internal sealed class Settings
        {
            public string Name => "settings";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Logging<>)])]
        internal sealed class Repo<T>(Settings settings) : IRepo<T>
        {
            [IocInject]
            public IClock Clock { get; set; } = null!;

            public string Describe() => $"Repo<{typeof(T)}>({settings.Name},{Clock is not null})";
        }

        internal sealed class Logging<T>(IRepo<T> inner) : IRepo<T>
        {
            public string Describe() => $"Logging({inner.Describe()})";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
        internal sealed class Validator<T> : IValidator<T>
        {
            public string Describe() => $"Validator<{typeof(T).Name}>";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)], Key = "strict")]
        internal sealed class StrictValidator<T> : IValidator<T>
        {
            public string Describe() => $"Strict<{typeof(T).Name}>";
        }

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        public static class Runner
        {
            public static string Container()
            {
                using AppContainer container = new();
                using IServiceScope scope = container.CreateScope();
                return scope.ServiceProvider.GetRequiredService<Orders.IReport>().Describe();
            }

            public static string Extension()
            {
                ServiceCollection services = new();
                services.AddApp();
                using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
                using IServiceScope scope = provider.CreateScope();
                return scope.ServiceProvider.GetRequiredService<Orders.IReport>().Describe();
            }

            public static async Task<string> LoaderAsync(Type task)
            {
                await using AppContainer container = new();
                Task loader = (Task)container.GetRequiredService(task);
                await loader;
                return ((IDescribe)task.GetProperty("Result")!.GetValue(loader)!).Describe();
            }
        }
        """;

    private const string Expected = """
        Logging(Repo<Orders.Order>(settings,True))
        Logging(Repo<Orders.Line>(settings,True))
        Logging(Repo<System.Collections.Generic.List`1[Orders.Order]>(settings,True))
        Logging(Repo<Orders.Order[]>(settings,True))
        Audit[db](Store<Order>(db,Validator<Order>,True,1,True,True,True,Strict<Order>,strict))
        Cache<Order>[main]
        Maker<Line>
        1
        Audit[db](Store<Line>(db,Validator<Line>,True,1,True,True,True,Strict<Line>,strict))
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        // The source uses the members that the generator generates
        AllowedInputErrors = new HashSet<string> { "CS9248", "CS1061", "CS1674", "CS1929", "CS8410" },
    };

    private static ReferencedAssembly Compile(string source, string name, params ReferencedAssembly[] references)
        => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions { AssemblyName = name, References = [.. references.Select(static r => r.Image)] });

    private static (ReferencedAssembly[] Modules, GeneratorTestResult App) Build()
    {
        ReferencedAssembly contracts = Compile(Contracts, "Contracts");
        ReferencedAssembly infra = Compile(Infra, "Infra", contracts);
        ReferencedAssembly orders = Compile(Orders, "Orders", contracts);
        ReferencedAssembly[] modules = [contracts, infra, orders];
        return (modules, SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([App], Options with { References = [.. modules.Select(static m => m.Image)] }));
    }

    // Loads the assemblies in the order of their references, and gives the last one
    private static Assembly Load(AssemblyLoadContext context, IEnumerable<Compilation> compilations)
    {
        Dictionary<string, Assembly> loaded = [];
        context.Resolving += (_, name) => name.Name is { } simple && loaded.TryGetValue(simple, out Assembly? found) ? found : null;
        Assembly last = null!;
        foreach(Compilation compilation in compilations)
        {
            using MemoryStream stream = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emit = compilation.Emit(stream);
            if(!emit.Success)
            {
                throw new InvalidOperationException($"The assembly '{compilation.AssemblyName}' does not compile:{Environment.NewLine}{string.Join(Environment.NewLine, emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Take(20))}");
            }

            stream.Position = 0;
            last = context.LoadFromStream(stream);
            loaded[compilation.AssemblyName!] = last;
        }

        return last;
    }

    private static async Task<T> RunAsync<T>(Func<Assembly, AssemblyLoadContext, Task<T>> run, string name)
    {
        (ReferencedAssembly[] modules, GeneratorTestResult app) = Build();
        AssemblyLoadContext context = new(name, isCollectible: true);
        try
        {
            return await run(Load(context, modules.Select(static m => m.Result.OutputCompilation).Append(app.OutputCompilation)), context);
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task CompositionRoot_OpenRegistrationsOfItselfAndOfAModule_NoDiagnosticsAndCompilable()
    {
        (_, GeneratorTestResult app) = Build();

        await Assert.That(app.ReportedDiagnostics).IsEmpty();
        await app.VerifyCompilableAsync();
    }

    [Test]
    public async Task Container_OpenRegistrationsOfItselfAndOfAModule_CreatesEachClosedType()
    {
        string described = await RunAsync(static (app, _) => Task.FromResult((string)app.GetType("App.Runner")!.GetMethod("Container")!.Invoke(null, [])!), nameof(Container_OpenRegistrationsOfItselfAndOfAModule_CreatesEachClosedType));

        await Assert.That(described.ReplaceLineEndings("\n")).IsEqualTo(Expected.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task Extension_OpenRegistrationsOfItselfAndOfAModule_CreatesEachClosedType()
    {
        string described = await RunAsync(static (app, _) => Task.FromResult((string)app.GetType("App.Runner")!.GetMethod("Extension")!.Invoke(null, [])!), nameof(Extension_OpenRegistrationsOfItselfAndOfAModule_CreatesEachClosedType));

        await Assert.That(described.ReplaceLineEndings("\n")).IsEqualTo(Expected.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task Container_AsynchronousOpenRegistrationOfAModule_GivesTheTaskOfTheClosedServiceType()
    {
        string described = await RunAsync(
            static async (app, context) =>
            {
                Assembly contracts = context.Assemblies.Single(static a => a.GetName().Name == "Contracts");
                Type order = context.Assemblies.Single(static a => a.GetName().Name == "Orders").GetType("Orders.Order")!;
                Type task = typeof(Task<>).MakeGenericType(contracts.GetType("Contracts.ILoader`1")!.MakeGenericType(order));
                return await (Task<string>)app.GetType("App.Runner")!.GetMethod("LoaderAsync")!.Invoke(null, [task])!;
            },
            nameof(Container_AsynchronousOpenRegistrationOfAModule_GivesTheTaskOfTheClosedServiceType));

        await Assert.That(described).IsEqualTo("Loader<Order>:True");
    }
}
