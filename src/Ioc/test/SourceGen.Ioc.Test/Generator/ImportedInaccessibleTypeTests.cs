using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Imported definitions with types that the composition root cannot write: the type references that the importer builds,
/// the erasure to object in the container, and the type entries and wrapper entries that it calls (Module.Output.spec,
/// "How the importer resolves types", "How the importer uses entries"; Container.Output.spec, "Imported instance
/// definitions", "Contents of the table").
/// </summary>
public class ImportedInaccessibleTypeTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Library = Usings + """
        namespace Lib;

        public interface IClock;
        public interface ILogger;
        public interface IRepo;
        internal interface IStore;
        public interface IAsyncThing;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // An internal service type with an internal, disposable implementation
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        internal sealed class Store : IStore, IDisposable
        {
            public void Dispose()
            {
            }
        }

        // An internal implementation of a public service type: it depends on the internal service and on its collection.
        // Its decorator is internal too
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo)], Decorators = [typeof(LoggingRepo)])]
        internal sealed class Repo(IStore store, IEnumerable<IStore> all, ILogger? logger = null) : IRepo;

        internal sealed class LoggingRepo(IRepo inner, IStore store) : IRepo;

        // A public definition that depends on the public service type of an internal implementation
        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Report(IRepo repo, IClock clock);

        // An asynchronous definition with an internal type comes in a later slice
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncThing)])]
        internal sealed class AsyncThing : IAsyncThing
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source, string name, bool generate = true)
    {
        GeneratorRunOptions options = new() { AssemblyName = name };
        return generate
            ? SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, options)
            : SourceGeneratorTestHelper.CompileReference<FakeGenerator>(source, options);
    }

    private static async Task<GeneratorTestResult> RunAsync(IEnumerable<MetadataReference> references, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = references });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    private static string Container(string members, bool fallback = false) => Usings + $$"""
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
            public partial class AppContainer
            {
        {{members}}
            }
        }
        """;

    private const string Services = """
                public partial Lib.IRepo Repo { get; }
                public partial Lib.Report Report { get; }
                public partial IEnumerable<Lib.IRepo> Repos { get; }
        """;

    [Test]
    public async Task Container_InaccessibleTypes_ErasedToObjectAndCreatedWithTheEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(Services));

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Get_Store", "__Create_Store", "__Get_Repo", "__Create_Repo", "__Layer", "__Chain_Repo", "__CreateChain_Repo", "__All_IStore", "__CreateAll_IStore", "__All_Repo", "__CreateAll_Repo"));
    }

    [Test]
    public async Task Container_InaccessibleTypes_LookupTableUsesTheTypeEntries()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(Services));

        string source = result.GetGeneratedSource(ContainerHint)!;
        // The internal service type, the internal implementation type itself, and IEnumerable<S> of each
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_IStore_");
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_Store_");
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_Repo_");
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_IEnumerable_");
        await Assert.That(source).DoesNotContain("typeof(object)");
    }

    [Test]
    public async Task Container_InaccessibleTypesInOtherShapes_Compile()
    {
        // Keyed, a factory with a disposal decided at run time, an instance, a Func with an argument, accessible wrappers
        // and collections of pairs whose candidates have erased types, eager resolution, and each thread-safety strategy
        ReferencedAssembly lib = Compile(Usings + """
            namespace Lib;

            public interface IRepo;
            public interface IJob;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)], Key = "a", Decorators = [typeof(DisposableLayer)])]
            internal sealed class KeyedRepo : IRepo, IDisposable
            {
                public void Dispose()
                {
                }
            }

            internal static class Repos
            {
                [IocFactory(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo)], Key = "b")]
                internal static IRepo Make() => new KeyedRepo();

                [IocInstance(ServiceTypes = [typeof(IRepo)], Key = "c")]
                internal static readonly IRepo Fixed = new KeyedRepo();
            }

            internal sealed class DisposableLayer(IRepo inner) : IRepo, IDisposable
            {
                public void Dispose()
                {
                }
            }

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)])]
            internal sealed class Job(string name) : IJob;

            [IocModule]
            public partial class LibModule;
            """, "Lib");
        string members = """
                    [IocInject(Key = "a")] public partial Lib.IRepo A { get; }
                    [IocInject(Key = "b")] public partial Lazy<Lib.IRepo> B { get; }
                    [IocInject(Key = "c")] public partial Func<Lib.IRepo> C { get; }
                    public partial Func<string, Lib.IJob> Job { get; }
                    public partial IReadOnlyDictionary<string, Lib.IRepo> All { get; }
                    public partial IEnumerable<KeyValuePair<string, Lib.IRepo>> Pairs { get; }
                    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] public partial IEnumerable<Lib.IRepo> Any { get; }
            """;

        foreach(string strategy in new[] { "Lock", "CompareExchange", "None" })
        {
            GeneratorTestResult result = await RunAsync(
                [lib.Image],
                Import,
                Container(members).Replace("IntegrateServiceProvider = false", $"IntegrateServiceProvider = false, ThreadSafeStrategy = ThreadSafeStrategy.{strategy}, EagerResolveOptions = EagerResolveOptions.Singleton | EagerResolveOptions.Scoped"));

            await result.VerifyCompilableAsync();
        }
    }

    [Test]
    public async Task Container_InaccessibleTypesWithFallbackProvider_Compile()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(Services, fallback: true));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).DoesNotContain("typeof(object)");
    }

    [Test]
    public async Task Container_AsynchronousDefinitionWithAnInaccessibleImplementationType_ProjectedWithACast()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container("        public partial Task<Lib.IAsyncThing> Thing { get; }"));

        await result.VerifyCompilableAsync();
        // The instance type is erased, so the projection to the accessible service type casts at run time
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("__Cast<object, global::Lib.IAsyncThing>(");
    }

    private const string AsyncLibrary = Usings + """
        namespace Lib;

        public interface IThing;
        internal interface IInner;
        internal interface IRunner;
        internal interface IMade;
        public interface IPub;
        internal interface IJob;
        internal sealed class Arg;
        public interface IConsumer;

        // An internal asynchronous implementation of a public and an internal service type
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IThing), typeof(IInner)])]
        internal sealed class Thing : IThing, IInner, IAsyncDisposable
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;

            public ValueTask DisposeAsync() => default;
        }

        // A synchronous candidate of the same internal service type: a completed task in Task<IInner> and IEnumerable<Task<IInner>>
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IInner)], Key = "sync")]
        internal sealed class SyncInner : IInner;

        // A public asynchronous implementation of an internal service type
        internal interface IHidden;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHidden)])]
        public sealed class Hidden : IHidden
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        // Scoped, with an internal decorator
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRunner)], Decorators = [typeof(LoggingRunner)])]
        internal sealed class Runner : IRunner, IDisposable
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;

            public void Dispose()
            {
            }
        }

        internal sealed class LoggingRunner(IRunner inner) : IRunner;

        internal sealed class Made : IMade;

        internal static class Factories
        {
            [IocFactory(ServiceLifetime.Transient, ServiceTypes = [typeof(IMade)])]
            internal static Task<IMade> MakeAsync() => Task.FromResult<IMade>(new Made());
        }

        // A synchronous implementation with an asynchronous internal decorator
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPub)], Decorators = [typeof(AsyncLayer)])]
        internal sealed class Pub : IPub;

        internal sealed class AsyncLayer(IPub inner) : IPub
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)])]
        internal sealed class Job(Arg arg) : IJob
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        // An asynchronous definition with accessible types, whose dependency and decorator are internal
        internal interface ISink;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISink)])]
        internal sealed class Sink : ISink;

        public interface IAsyncPub;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncPub)], Decorators = [typeof(AsyncPubLayer)])]
        public sealed class AsyncPub : IAsyncPub
        {
            [IocInject]
            internal AsyncPub(ISink sink)
            {
            }

            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        internal sealed class AsyncPubLayer(IAsyncPub inner, ISink sink) : IAsyncPub;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(
            Task<IThing> thing,
            Task<IInner> inner,
            Lazy<Task<IInner>> lazy,
            IEnumerable<Task<IInner>> all,
            [IocInject(Key = "sync")] Task<IInner> syncInner,
            [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IInner>> any,
            Task<IHidden> hidden,
            Task<IRunner> runner,
            Task<IMade> made,
            Task<IPub> pub,
            Func<Arg, Task<IJob>> job) : IConsumer;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task Container_AsynchronousDefinitionsWithInaccessibleTypes_TaskCreatedWithTheWrapperEntry()
    {
        ReferencedAssembly lib = Compile(AsyncLibrary, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(string.Empty));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;

        // The lookup table gives the real Task<S> of each erased service type, not the task of object: the erased task
        // of an asynchronous candidate, or the wrapper of a synchronous candidate
        string[] lookup = [.. source.Split('\n').Where(static l => l.Contains("__IocModule.Type_Task_", StringComparison.Ordinal) && l.Contains("static", StringComparison.Ordinal) && !l.Contains("throw", StringComparison.Ordinal))];
        await Assert.That(lookup.Where(static l => l.Contains("static c => c.__ErasedTask_", StringComparison.Ordinal))).IsNotEmpty();
        await Assert.That(lookup.Where(static l => !l.Contains("__ErasedTask_", StringComparison.Ordinal) && !l.Contains("__Wrap_Task", StringComparison.Ordinal))).IsEmpty();

        // The disposal removes an erased task when it disposes its result: the instance, or the outermost layer of the
        // chain (Container.Output.spec, "After disposal, and concurrency")
        string dispose = SnapshotHelper.MembersByPrefix(source, ["__DisposeInstances", "DisposeAsync"]);
        await Assert.That(dispose).Contains("Volatile.Write(ref s.__et_Thing_Thing_");
        await Assert.That(dispose).Contains("Volatile.Write(ref __et_Runner_Runner_");
        await Assert.That(dispose).DoesNotContain("__et_Runner_IRunner_");
        await Assert.That(dispose).DoesNotContain("__et_Hidden_");

        // The disposal observes each erased task that is not complete, also one that it keeps (ADR IocRewrite/0020)
        string observe = SnapshotHelper.MembersByPrefix(source, ["__ObservePendingTasks"]);
        await Assert.That(observe).Contains("__Observe(global::System.Threading.Volatile.Read(ref s.__et_Thing_Thing_");
        await Assert.That(observe).Contains("__Observe(global::System.Threading.Volatile.Read(ref __et_Runner_Runner_");
        await Assert.That(observe).Contains("__Observe(global::System.Threading.Volatile.Read(ref __et_Runner_IRunner_");
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Task_", "__CreateTask_", "__ErasedTask_", "__CreateErasedTask_", "__Wrap_", "__CreateWrap_", "__All_", "__CreateAll_"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_AsynchronousDefinitionsWithInaccessibleTypesInOtherShapes_Compile(bool fallback)
    {
        ReferencedAssembly lib = Compile(AsyncLibrary, "Lib");

        foreach(string strategy in new[] { "Lock", "CompareExchange", "None" })
        {
            GeneratorTestResult result = await RunAsync(
                [lib.Image],
                Import,
                Container(string.Empty, fallback).Replace(
                    $"IntegrateServiceProvider = {(fallback ? "true" : "false")}",
                    $"IntegrateServiceProvider = {(fallback ? "true" : "false")}, ThreadSafeStrategy = ThreadSafeStrategy.{strategy}, EagerResolveOptions = EagerResolveOptions.Singleton | EagerResolveOptions.Scoped"));

            await result.VerifyCompilableAsync();
            string source = result.GetGeneratedSource(ContainerHint)!;
            await Assert.That(source).DoesNotContain("typeof(object)");
            await Assert.That(source).DoesNotContain("Task<object>)");
        }
    }

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    // Stand-ins of internal service types with keys, synchronous candidates, optional sites and collections of tasks
    private const string KeyedAsyncLibrary = Usings + """
        namespace Lib;

        internal interface IA;
        internal interface IB;
        public interface IConsumer;

        // With a tag, so that the two candidates of IA are not a definite ambiguity (SGIOC504)
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IA)], Tags = ["sync"])]
        internal sealed class SyncA : IA;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IA)])]
        internal sealed class AsyncA : IA
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IB)], Key = "k")]
        internal sealed class AsyncB : IB
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IB)], Key = "s")]
        internal sealed class SyncB : IB;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(
            Task<IA> a,
            IEnumerable<Task<IA>> allA,
            IReadOnlyList<Task<IA>> listA,
            Func<Task<IA>> funcA,
            Lazy<Task<IA>> lazyA,
            [IocInject(Key = "k")] Task<IB> b,
            [IocInject(Key = "k")] IEnumerable<Task<IB>> allB,
            [IocInject(Key = "k")] Lazy<Task<IB>> lazyB,
            [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<Task<IB>> anyB,
            [IocInject(Key = "s")] Task<IB> syncB,
            [IocInject(Key = "missing")] Task<IB>? optB = null,
            Task<IA>? optA = null) : IConsumer;

        [IocModule]
        public partial class LibModule;
        """;

    // The key of the sites is equal to the key of the internal asynchronous service only at run time: the generated code
    // compares the keys, and both sources of the Task<S> go through the wrapper entries
    private const string SymbolKeyLibrary = Usings + """
        namespace Lib;

        public static class Keys
        {
            public static readonly string A = "a";
        }

        internal interface IA;
        public interface IConsumer;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IA)], KeyType = KeyType.Csharp, Key = nameof(Keys.A))]
        internal sealed class AsyncA : IA
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(
            [IocInject(Key = "a")] Task<IA> task,
            [IocInject(Key = "a")] Lazy<Task<IA>> lazy,
            [IocInject(Key = "a")] IEnumerable<Task<IA>> all,
            [IocInject(Key = "a")] IReadOnlyDictionary<string, Task<IA>> dictionary,
            [IocInject(Key = "a")] Task<IA>? optional = null) : IConsumer;

        [IocModule]
        public partial class LibModule;
        """;

    private static string LibraryNamed(string name) => name switch
    {
        nameof(SymbolKeyLibrary) => SymbolKeyLibrary,
        nameof(KeyedAsyncLibrary) => KeyedAsyncLibrary,
        nameof(Library) => Library,
        nameof(WrapperLibrary) => WrapperLibrary,
        nameof(CollectionLibrary) => CollectionLibrary,
        nameof(AsyncLibrary) => AsyncLibrary,
        _ => DemandLibrary,
    };

    [Test]
    [Arguments(nameof(Library))]
    [Arguments(nameof(WrapperLibrary))]
    [Arguments(nameof(CollectionLibrary))]
    [Arguments(nameof(AsyncLibrary))]
    [Arguments(nameof(KeyedAsyncLibrary))]
    [Arguments(nameof(SymbolKeyLibrary))]
    [Arguments(nameof(DemandLibrary))]
    public async Task ServiceCollectionExtension_InaccessibleTypes_RegisteredWithTheTypeEntriesAndWrapperEntries(string library)
    {
        ReferencedAssembly lib = Compile(LibraryNamed(library), "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).DoesNotContain("typeof(object)");
        await Verify(SnapshotHelper.Members(source, "AppServiceCollectionExtensions"));
    }

    [Test]
    public async Task Import_AccessibleNodeOfAnotherTargetFramework_MatchesTheTypeEntry()
    {
        // The module writes IEnumerable in the assembly netstandard. The importer builds the accessible node again from
        // its symbol, so the type entry matches the IEnumerable<S> that the container builds itself
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Store","assembly":"A","accessible":false},"lifetime":"Singleton","entry":"Create_Store"}],"types":[{"type":{"definition":"A.Store","assembly":"A","accessible":false},"entry":"Type_Store"},{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"netstandard","arguments":[{"definition":"A.Store","assembly":"A","accessible":false}]},"entry":"Type_All","wrap":"Wrap_All"}]}""".Replace('§', (char)96);
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json, quote: true) + ")] public static class AModule__IocModuleInfo; internal sealed class Store; }",
            "A",
            generate: false);

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(A.AModule))]\n", Container(string.Empty)],
            Options with { References = [a.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source).Contains("global::A.AModule.__IocModule.Type_All()");
        await Assert.That(source).Contains("global::A.AModule.__IocModule.Wrap_All(");
    }

    private const string FriendLibrary = """
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TestAssembly")]

        namespace Lib
        {
            internal interface IHidden;
            internal sealed class Hidden : IHidden;
        }
        """;

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_InternalTypeOfAFriendAssemblyWithoutImport_NotErased(bool fallback)
    {
        // InternalsVisibleTo lets this assembly write the type, so it is not erased
        ReferencedAssembly lib = Compile(FriendLibrary, "Lib");
        string registration = fallback ? string.Empty : "[assembly: IocRegisterFor(typeof(Lib.Hidden), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHidden)])]\n";

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + registration + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Singleton)]
                    internal sealed class Consumer(Lib.IHidden hidden);
                }
                """,
            Container("        internal partial App.Consumer Consumer { get; }", fallback)
                .Replace("public partial class AppContainer", fallback ? "internal partial class {|SGIOC501:AppContainer|}" : "internal partial class AppContainer"));

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task ServiceCollectionExtension_InternalTypeOfAFriendAssemblyWithoutImport_Registered()
    {
        ReferencedAssembly lib = Compile(FriendLibrary, "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Hidden), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHidden)])]\n[assembly: IocServiceCollectionExtensions(Name = \"App\")]\n");

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("global::Lib.Hidden");
    }

    private const string FriendAttribute = "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace Lib;";

    // The library gives InternalsVisibleTo to this assembly
    private static string Friend(string library) => library.Replace("namespace Lib;", FriendAttribute, StringComparison.Ordinal);

    [Test]
    [Arguments(nameof(Library))]
    [Arguments(nameof(WrapperLibrary))]
    [Arguments(nameof(CollectionLibrary))]
    [Arguments(nameof(AsyncLibrary))]
    [Arguments(nameof(KeyedAsyncLibrary))]
    [Arguments(nameof(DemandLibrary))]
    public async Task Container_InaccessibleTypesOfAFriendModule_WrittenWithoutTypeEntriesAndWrapperEntries(string library)
    {
        // The container writes the internal types of the module. It casts the result of an entry that returns object,
        // and it creates the wrappers itself
        ReferencedAssembly lib = Compile(Friend(LibraryNamed(library)), "Lib");

        foreach(bool fallback in new[] { false, true })
        {
            GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(string.Empty, fallback));

            await result.VerifyCompilableAsync();
            string source = result.GetGeneratedSource(ContainerHint)!;
            await Assert.That(source).DoesNotContain("__IocModule.Type_");
            await Assert.That(source).DoesNotContain("__IocModule.Wrap_");
            await Assert.That(source).DoesNotContain("Task<object>");
        }
    }

    [Test]
    [Arguments(nameof(Library))]
    [Arguments(nameof(WrapperLibrary))]
    [Arguments(nameof(CollectionLibrary))]
    [Arguments(nameof(AsyncLibrary))]
    [Arguments(nameof(KeyedAsyncLibrary))]
    [Arguments(nameof(DemandLibrary))]
    public async Task ServiceCollectionExtension_InaccessibleTypesOfAFriendModule_WrittenWithoutTypeEntriesAndWrapperEntries(string library)
    {
        ReferencedAssembly lib = Compile(Friend(LibraryNamed(library)), "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).DoesNotContain("__IocModule.Type_");
        await Assert.That(source).DoesNotContain("__IocModule.Wrap_");
    }

    [Test]
    public async Task Container_InaccessibleTypesOfAFriendModule_CastsTheResultOfTheEntries()
    {
        ReferencedAssembly lib = Compile(Friend(Library), "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(Services));

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Get_Store", "__Create_Store", "__Get_Repo", "__Create_Repo", "__Layer", "__Chain_Repo", "__CreateChain_Repo", "__CreateTask_AsyncThing"));
    }

    [Test]
    public async Task Import_InternalTypeOfAFriendModuleInALocalRegistration_NotErased()
    {
        // An imported definition and a registration of this assembly use the same internal type of the module
        ReferencedAssembly lib = Compile(Friend(Library), "Lib");

        GeneratorTestResult result = await RunAsync(
            [lib.Image],
            Import + Extension,
            Usings + """
                namespace App
                {
                    [IocRegister(ServiceLifetime.Singleton)]
                    internal sealed class Consumer(Lib.IStore store, Lazy<Lib.IStore> lazy, IEnumerable<Lib.IStore> all);
                }
                """,
            Container("        internal partial App.Consumer Consumer { get; }"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).DoesNotContain("__IocModule.Type_");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).DoesNotContain("__IocModule.Type_");
    }

    [Test]
    public async Task Import_InstanceOfAnInternalTypeOfAFriendModule_CastAfterTheEntry()
    {
        // The service type of the instance is its internal member type: the entry returns object
        ReferencedAssembly lib = Compile(Usings + FriendAttribute + """

            internal sealed class Hidden;

            internal static class Instances
            {
                [IocInstance]
                internal static readonly Hidden Fixed = new();

                [IocInstance(Key = "k")]
                internal static readonly Hidden Keyed = new();
            }

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import + Extension, Container("        internal partial Lib.Hidden Fixed { get; }"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("(global::Lib.Hidden)global::Lib.LibModule.__IocModule.Create_");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("(global::Lib.Hidden)global::Lib.LibModule.__IocModule.Create_");
    }

    [Test]
    public async Task Module_OpenRegistrationClosedWithAnInternalTypeOfAFriendAssembly_NotInTheModuleOutput()
    {
        // The assembly view closes Validator<C.Internal> through InternalsVisibleTo, and its dependency closes
        // Helper<Dto>. The module outputs the closing entry of Helper<Dto>, which it writes without InternalsVisibleTo,
        // and not the derived registration with C.Internal
        ReferencedAssembly c = Compile("[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace C { internal sealed class Internal; }", "C");

        GeneratorTestResult result = await RunAsync(
            [c.Image],
            Usings + """
                [assembly: IocDiscover(typeof(App.IValidator<C.Internal>))]

                namespace App
                {
                    public interface IValidator<T>;
                    public interface IHelper<T>;
                    internal sealed class Dto;

                    [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
                    internal sealed class Validator<T>(IHelper<Dto> helper) : IValidator<T>;

                    [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHelper<>)])]
                    public sealed class Helper<T> : IHelper<T>;

                    [IocModule]
                    public partial class AppModule;
                }
                """);

        await result.VerifyCompilableAsync();
        INamedTypeSymbol carrier = result.OutputCompilation.GetTypeByMetadataName("App.AppModule__IocModuleInfo")!;
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)carrier.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute").ConstructorArguments[0].Value!);
        string[] derived = [.. read.Info!.Definitions.Where(static d => d.Derived).Select(static d => d.Id.Type.SortName)];
        await Assert.That(derived.Length).IsEqualTo(1);
        await Assert.That(derived[0]).IsEqualTo("App.Helper`1<App.Dto>");
    }

    [Test]
    public async Task Module_InternalTypeOfAFriendAssembly_ErasedInTheEntries()
    {
        // InternalsVisibleTo does not change the module output: the signatures of the entries only use public types
        ReferencedAssembly a = Compile("[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace A { internal sealed class Internal; }", "A");

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            Usings + """
                [assembly: IocRegisterFor(typeof(A.Internal), ServiceLifetime.Singleton)]

                namespace App
                {
                    [IocModule]
                    public partial class AppModule;
                }
                """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppModule-IocModule.g.cs")).Contains("public static object Create_Internal_");
    }

    [Test]
    [Arguments("", "'types' has no entry for 'System.Collections.Generic.IEnumerable<A.Store>'")]
    [Arguments(",{\"type\":{\"definition\":\"System.Collections.Generic.IEnumerable§1\",\"assembly\":\"System.Runtime\",\"arguments\":[{\"definition\":\"A.Store\",\"assembly\":\"A\",\"accessible\":false}]},\"entry\":\"Type_All\"}", "the entry of 'System.Collections.Generic.IEnumerable<A.Store>' in 'types' has no 'wrap'")]
    public async Task SGIOC206_TypeEntryMissingInTheModuleInfo_ReportedAndOutputsNotGenerated(string enumerable, string reason)
    {
        // A hand-written module info without the type entry of IEnumerable<A.Store>, or without its wrapper entry
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"A.Store","assembly":"A","accessible":false},"lifetime":"Singleton","entry":"Create_Store"}],"types":[{"type":{"definition":"A.Store","assembly":"A","accessible":false},"entry":"Type_Store"}""" + enumerable.Replace('§', (char)96) + "]}";
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json, quote: true) + ")] public static class AModule__IocModuleInfo; internal sealed class Store; }",
            "A",
            generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            "[assembly: {|SGIOC206:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC206")).IsEqualTo($"Module 'A.AModule' has module information that cannot be read: {reason}; rebuild it with the same version of SourceGen.Ioc");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    [Arguments("System.Collections.Generic.IEnumerable<System.Threading.Tasks.Task<A.Hidden>>")]
    [Arguments("System.Threading.Tasks.Task<A.Hidden>")]
    [Arguments("SourceGen.Ioc.IocTask<A.Hidden>")]
    [Arguments("System.Collections.Generic.IEnumerable<SourceGen.Ioc.IocTask<A.Hidden>>")]
    public async Task SGIOC206_TaskEntryOfAnAsynchronousDefinitionMissing_Reported(string missing)
    {
        // A hand-written module info of an asynchronous definition without one of the type entries that it needs
        string hidden = """{"definition":"A.Hidden","assembly":"A","accessible":false}""";
        string task = """{"definition":"System.Threading.Tasks.Task§1","assembly":"System.Runtime","arguments":[""" + hidden + "]}";
        string standIn = """{"definition":"SourceGen.Ioc.IocTask§1","assembly":"SourceGen.Ioc","arguments":[""" + hidden + "]}";
        (string Name, string Json)[] entries =
        [
            ("System.Collections.Generic.IEnumerable<A.Hidden>", """{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + hidden + """]},"entry":"Type_All","wrap":"Wrap_All"}"""),
            ("System.Collections.Generic.IEnumerable<System.Threading.Tasks.Task<A.Hidden>>", """{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + task + """]},"entry":"Type_Tasks","wrap":"Wrap_Tasks"}"""),
            ("System.Threading.Tasks.Task<A.Hidden>", """{"type":""" + task + ""","entry":"Type_Task","wrap":"Wrap_Task"}"""),
            ("SourceGen.Ioc.IocTask<A.Hidden>", """{"type":""" + standIn + ""","entry":"Type_StandIn","wrap":"Wrap_StandIn"}"""),
            ("System.Collections.Generic.IEnumerable<SourceGen.Ioc.IocTask<A.Hidden>>", """{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + standIn + """]},"entry":"Type_StandIns","wrap":"Wrap_StandIns"}"""),
        ];
        string types = string.Concat(entries.Where(e => e.Name != missing).Select(static e => "," + e.Json));
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":""" + hidden + ""","lifetime":"Singleton","entry":"Create_Hidden","async":true}],"types":[{"type":""" + hidden + ""","entry":"Type_Hidden"}""" + types + "]}";
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json.Replace('§', (char)96), quote: true) + ")] public static class AModule__IocModuleInfo; internal sealed class Hidden; }",
            "A",
            generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            "[assembly: {|SGIOC206:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC206")).Contains($"'types' has no entry for '{missing}'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task SGIOC206_WrapperEntryOfTheStandInMissing_Reported()
    {
        // The type entry of IocTask<A.Hidden> has no wrapper entry
        string hidden = """{"definition":"A.Hidden","assembly":"A","accessible":false}""";
        string task = """{"definition":"System.Threading.Tasks.Task§1","assembly":"System.Runtime","arguments":[""" + hidden + "]}";
        string standIn = """{"definition":"SourceGen.Ioc.IocTask§1","assembly":"SourceGen.Ioc","arguments":[""" + hidden + "]}";
        string json = """{"version":1,"definitions":[{"kind":"implementation","id":""" + hidden + ""","lifetime":"Singleton","entry":"Create_Hidden","async":true}],"types":[{"type":""" + hidden + ""","entry":"Type_Hidden"}"""
            + """,{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + hidden + """]},"entry":"Type_All","wrap":"Wrap_All"}"""
            + """,{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + task + """]},"entry":"Type_Tasks","wrap":"Wrap_Tasks"}"""
            + """,{"type":""" + task + ""","entry":"Type_Task","wrap":"Wrap_Task"}"""
            + """,{"type":""" + standIn + ""","entry":"Type_StandIn"}"""
            + """,{"type":{"definition":"System.Collections.Generic.IEnumerable§1","assembly":"System.Runtime","arguments":[""" + standIn + """]},"entry":"Type_StandIns","wrap":"Wrap_StandIns"}]}""";
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json.Replace('§', (char)96), quote: true) + ")] public static class AModule__IocModuleInfo; internal sealed class Hidden; }",
            "A",
            generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            "[assembly: {|SGIOC206:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC206")).Contains("the entry of 'SourceGen.Ioc.IocTask<A.Hidden>' in 'types' has no 'wrap'");
    }

    [Test]
    public async Task SGIOC205_TwoModulesRegisterTheSameInternalType_Reported()
    {
        // B is a friend of A and registers the internal type of A too
        ReferencedAssembly a = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Usings + """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("B")]
            [assembly: IocRegisterFor(typeof(A.Internal), ServiceLifetime.Singleton)]

            namespace A
            {
                internal sealed class Internal;

                [IocModule]
                public partial class AModule;
            }
            """, new GeneratorRunOptions { AssemblyName = "A" });
        ReferencedAssembly b = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Usings + """
            [assembly: IocRegisterFor(typeof(A.Internal), ServiceLifetime.Singleton)]

            namespace B
            {
                [IocModule]
                public partial class BModule;
            }
            """, new GeneratorRunOptions { AssemblyName = "B", References = [a.Image] });

        GeneratorTestResult result = await RunAsync(
            [a.Image, b.Image],
            """
            [assembly: {|SGIOC205:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]
            [assembly: SourceGen.Ioc.IocImportModule(typeof(B.BModule))]
            """,
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC205")).IsEqualTo("'A.Internal' is registered in both 'A' and 'B'");
    }

    private const string WrapperLibrary = Usings + """
        namespace Lib;

        internal interface IStore;
        internal interface IJob;
        internal sealed class Arg;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        internal sealed class Store : IStore;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IStore)], Key = "k")]
        internal sealed class KeyedStore : IStore;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IJob)])]
        internal sealed class Job(Arg arg) : IJob;

        public interface IConsumer;

        // Each kind of wrapper, collection and dictionary of an internal service type
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(
            Lazy<IStore> lazy,
            Func<IStore> func,
            Task<IStore> task,
            Lazy<Task<IStore>> lazyTask,
            Func<Arg, IJob> job,
            [IocInject(Key = "k")] KeyValuePair<string, IStore> pair,
            [IocInject(Key = "k")] Lazy<IStore> keyedLazy,
            IReadOnlyList<IStore> list,
            IStore[] array,
            IEnumerable<Lazy<IStore>> lazies,
            IReadOnlyDictionary<string, IStore> dictionary,
            Dictionary<string, Lazy<IStore>> lazyDictionary,
            IEnumerable<KeyValuePair<string, IStore>> pairs) : IConsumer;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task Container_InaccessibleWrapperTypes_CreatedWithTheWrapperEntries()
    {
        ReferencedAssembly lib = Compile(WrapperLibrary, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container("        public partial Lib.IConsumer Consumer { get; }"));

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Wrap_", "__CreateWrap_", "__CreateWith_", "__Pair_", "__Keyed_", "__CreateKeyed_", "__All_", "__CreateAll_"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_InaccessibleWrapperTypesInOtherShapes_Compile(bool fallback)
    {
        ReferencedAssembly lib = Compile(WrapperLibrary, "Lib");

        foreach(string strategy in new[] { "Lock", "CompareExchange", "None" })
        {
            GeneratorTestResult result = await RunAsync(
                [lib.Image],
                Import,
                Container("        public partial Lib.IConsumer Consumer { get; }", fallback).Replace(
                    $"IntegrateServiceProvider = {(fallback ? "true" : "false")}",
                    $"IntegrateServiceProvider = {(fallback ? "true" : "false")}, ThreadSafeStrategy = ThreadSafeStrategy.{strategy}, EagerResolveOptions = EagerResolveOptions.Singleton | EagerResolveOptions.Scoped"));

            await result.VerifyCompilableAsync();
            string source = result.GetGeneratedSource(ContainerHint)!;
            await Assert.That(source).DoesNotContain("typeof(object)");
            await Assert.That(source).DoesNotContain("Lazy<object>");
            await Assert.That(source).Contains("() => global::Lib.LibModule.__IocModule.Wrap_KeyValuePair_");

            // A collection of wrappers does not merge with the fallback provider, also for a key without a registration,
            // and it keeps its cache
            await Assert.That(source).Contains("__all_Lazy_");
            await Assert.That(source).DoesNotContain("Wrap_IEnumerable_2e21cd0e(__Merge");
            await Assert.That(source).DoesNotContain("__Fallback(), key, global::Lib.LibModule.__IocModule.Type_IEnumerable_2e21cd0e()");
        }
    }

    private const string CollectionLibrary = Usings + """
        namespace Lib;

        internal interface IStore;

        // No registration: only the fallback provider has it
        internal interface ILog;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        internal sealed class Store : IStore;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "k")]
        internal sealed class KeyedStore : IStore;

        public interface IConsumer;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(
            IEnumerable<IStore> all,
            [IocInject(Key = "k")] IEnumerable<IStore> keyed,
            [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IReadOnlyList<IStore> any,
            IReadOnlyList<ILog> logs) : IConsumer;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_InaccessibleElementTypes_MergedWithTheFallbackProviderByTheTypeEntry(bool fallback)
    {
        ReferencedAssembly lib = Compile(CollectionLibrary, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container("        public partial Lib.IConsumer Consumer { get; }", fallback));

        await result.VerifyCompilableAsync();
        // With a fallback provider each collection of the service merges, so it has no cache
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], fallback ? ["__All_"] : ["__All_", "__CreateAll_"]));
    }

    private const string DemandLibrary = Usings + """
        [assembly: IocDiscover(typeof(IReadOnlyList<Lib.IStore>))]
        [assembly: IocDiscover(typeof(Lazy<Lib.IStore>))]

        namespace Lib;

        internal interface IStore;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        internal sealed class Store : IStore;

        internal static class Uses
        {
            internal static object? Get(IServiceProvider sp) => sp.GetService<Func<IStore>>();
        }

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task Container_DemandsOfInaccessibleTypes_InTheLookupTable()
    {
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(IReadOnlyList<Lib.IStore>))]

            namespace Lib;

            internal interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
            internal sealed class Store : IStore;

            internal static class Uses
            {
                internal static object? Get(IServiceProvider sp) => sp.GetService<Lazy<IStore>>();
            }

            [IocModule]
            public partial class LibModule;
            """, "Lib");

        GeneratorTestResult result = await RunAsync([lib.Image], Import, Container(string.Empty));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_Lazy_");
        await Assert.That(source).Contains("{ global::Lib.LibModule.__IocModule.Type_IReadOnlyList_");
        await Assert.That(source).Contains("global::Lib.LibModule.__IocModule.Wrap_Lazy_");
    }

    [Test]
    public async Task SGIOC206_EnumerableOfACollectionLayerMissing_Reported()
    {
        // A demand of IReadOnlyList<A.Hidden>: the module info has no type entry of IEnumerable<A.Hidden>
        string hidden = """{"definition":"A.Hidden","assembly":"A","accessible":false}""";
        string json = """{"version":1,"demands":[{"type":{"definition":"System.Collections.Generic.IReadOnlyList§1","assembly":"System.Runtime","arguments":[""" + hidden + """]}}],"types":[{"type":""" + hidden + ""","entry":"Type_Hidden"},{"type":{"definition":"System.Collections.Generic.IReadOnlyList§1","assembly":"System.Runtime","arguments":[""" + hidden + """]},"entry":"Type_List","wrap":"Wrap_List"}]}""";
        ReferencedAssembly a = Compile(
            "#pragma warning disable SGIOCEXP001\nnamespace A { [SourceGen.Ioc.IocModule] public partial class AModule; [SourceGen.Ioc.IocModuleInfo(" + SymbolDisplay.FormatLiteral(json.Replace('§', (char)96), quote: true) + ")] public static class AModule__IocModuleInfo; internal sealed class Hidden; }",
            "A",
            generate: false);

        GeneratorTestResult result = await RunAsync(
            [a.Image],
            "[assembly: {|SGIOC206:SourceGen.Ioc.IocImportModule(typeof(A.AModule))|}]\n",
            Container(string.Empty));

        await Assert.That(Message(result, "SGIOC206")).Contains("'types' has no entry for 'System.Collections.Generic.IEnumerable<A.Hidden>'");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNull();
    }

    [Test]
    public async Task Import_InaccessibleWrapperTypesDeterministic()
    {
        ReferencedAssembly lib = Compile(WrapperLibrary, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container("        public partial Lib.IConsumer Consumer { get; }", fallback: true)], Options with { References = [lib.Image] });
    }

    [Test]
    public async Task Import_AsynchronousDefinitionsWithInaccessibleTypesDeterministic()
    {
        ReferencedAssembly lib = Compile(AsyncLibrary, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container(string.Empty, fallback: true)], Options with { References = [lib.Image] });
    }

    [Test]
    public async Task Import_ServiceCollectionExtensionWithInaccessibleTypesDeterministic()
    {
        ReferencedAssembly lib = Compile(WrapperLibrary, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import + Extension], Options with { References = [lib.Image] });
    }

    [Test]
    public async Task Import_InaccessibleTypesOfAFriendModuleDeterministic()
    {
        ReferencedAssembly lib = Compile(Friend(Library), "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Extension, Container(Services, fallback: true)], Options with { References = [lib.Image] });
    }

    [Test]
    public async Task Import_InaccessibleTypesDeterministic()
    {
        ReferencedAssembly lib = Compile(Library, "Lib");

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container(Services, fallback: true)], Options with { References = [lib.Image] });
    }
}
