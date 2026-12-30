using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The accept entries of a module, and the closing of an open registration through them in a composition root
/// (Module.Output.spec, "Accept entry", "Closing by the composition root"; ADR IocRewrite/0039).
/// </summary>
public class AcceptEntryTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    // A module that asks for IRepo<T> with its internal class and its internal struct. It has no registration of IRepo<>
    private const string Library = Usings + """
        namespace Lib;

        public interface IRepo<T>
        {
            string Describe();
        }

        public interface IConsumer
        {
            string Describe();
        }

        internal sealed class Hidden;

        internal readonly struct Point;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(IRepo<Hidden> hidden, IRepo<Point> point) : IConsumer
        {
            public string Describe() => $"{hidden.Describe()}|{point.Describe()}";
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    // The open registration of the composition root
    private const string LocalRepo = Usings + """
        namespace App
        {
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
            internal sealed class Repo<T> : Lib.IRepo<T>
            {
                public string Describe() => typeof(Repo<T>).ToString();
            }
        }
        """;

    private const string Container = Usings + """
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
        }
        """;

    private const string ModuleHint = "Lib.LibModule-IocModule.g.cs";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source, string name = "Lib", params ReferencedAssembly[] references)
        => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions { AssemblyName = name, References = [.. references.Select(static r => r.Image)] });

    private static async Task<GeneratorTestResult> RunAsync(ReferencedAssembly[] modules, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options with { References = [.. modules.Select(static m => m.Image)] });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static ModuleInfo Info(GeneratorTestResult result, string carrier = "Lib.LibModule__IocModuleInfo")
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName(carrier)!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    // Loads the assemblies of the modules and of the composition root, in that order, and gives the last one
    private static Assembly Load(AssemblyLoadContext context, params Compilation[] compilations)
    {
        Dictionary<string, Assembly> loaded = [];
        context.Resolving += (_, name) => name.Name is { } simple && loaded.TryGetValue(simple, out Assembly? found) ? found : null;
        Assembly last = null!;
        foreach(Compilation compilation in compilations)
        {
            using MemoryStream stream = new();
            if(!compilation.Emit(stream).Success)
            {
                throw new InvalidOperationException($"The assembly '{compilation.AssemblyName}' does not compile.");
            }

            stream.Position = 0;
            last = context.LoadFromStream(stream);
            loaded[compilation.AssemblyName!] = last;
        }

        return last;
    }

    private static string Describe(object service) => (string)service.GetType().GetMethod("Describe")!.Invoke(service, [])!;

    [Test]
    public async Task Module_HiddenTypesInDependencies_GivesAnAcceptEntryForEachOne()
    {
        GeneratorTestResult result = Compile(Library).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ModuleHint)!, [], "IVisitor_", "Accept_"));
    }

    [Test]
    public async Task Module_HiddenTypesInDependencies_ModuleInfoHasTheAcceptEntries()
    {
        ModuleInfo info = Info(Compile(Library).Result);

        await Assert.That(info.Visitors.Select(static v => $"{v.Types.Single()}: {string.Join(", ", v.TypeParameters.Single().Constraints.Select(static c => c.Kind))}"))
            .IsEquivalentTo(["[Lib]Lib.Hidden: Class, New", "[Lib]Lib.Point: Unmanaged"]);
        await Assert.That(info.Visitors.All(static v => v.Interface.StartsWith("IVisitor_", StringComparison.Ordinal) && v.Entry.StartsWith("Accept_", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Container_LocalOpenRegistrationWithAHiddenTypeOfAModule_ClosesThroughTheAcceptEntry()
    {
        GeneratorTestResult result = await RunAsync([Compile(Library)], Import, LocalRepo, Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.Members(result.GetGeneratedSource(ContainerHint)!, "__IocVisitors"));
    }

    [Test]
    public async Task Extension_LocalOpenRegistrationWithAHiddenTypeOfAModule_ClosesThroughTheAcceptEntry()
    {
        GeneratorTestResult result = await RunAsync([Compile(Library)], Import + Extension, LocalRepo);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.Members(result.GetGeneratedSource(ExtensionHint)!, "__IocVisitors"));
    }

    [Test]
    public async Task Container_LocalOpenRegistrationWithAHiddenTypeOfAModule_CreatesTheClosedTypesAtRunTime()
    {
        ReferencedAssembly lib = Compile(Library);
        GeneratorTestResult result = await RunAsync([lib], Import, LocalRepo, Container);
        AssemblyLoadContext context = new(nameof(Container_LocalOpenRegistrationWithAHiddenTypeOfAModule_CreatesTheClosedTypesAtRunTime), isCollectible: true);
        try
        {
            Assembly app = Load(context, lib.Result.OutputCompilation, result.OutputCompilation);
            Type consumer = context.Assemblies.Single(static a => a.GetName().Name == "Lib").GetType("Lib.IConsumer")!;
            IServiceProvider container = (IServiceProvider)Activator.CreateInstance(app.GetType("App.AppContainer")!)!;

            await Assert.That(Describe(container.GetService(consumer)!)).IsEqualTo("App.Repo`1[Lib.Hidden]|App.Repo`1[Lib.Point]");
        }
        finally
        {
            context.Unload();
        }
    }

    // Each kind of hidden type: the visitor interface has the constraints that the type satisfies
    private const string Kinds = Usings + """
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Sealed>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Abstract>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.IInternal>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.WithParameter>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.WithRequired>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Managed>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Level>))]
        [assembly: IocDiscover(typeof(Lazy<Lib.IRepo<Lib.Box<int>>>))]
        [assembly: IocDiscover(typeof(Lib.IRepo<List<Lib.Listed[]>>))]

        namespace Lib;

        public interface IRepo<T>;
        internal sealed class Sealed;
        internal abstract class Abstract;
        internal interface IInternal;
        internal sealed class WithParameter(int value);
        internal sealed class WithRequired { public required int Value { get; init; } }
        internal struct Managed { public string Name; }
        internal enum Level { Low }
        internal sealed class Box<T>;
        internal sealed class Listed;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task Module_HiddenTypesOfEachKind_HaveTheConstraintsThatTheySatisfy()
    {
        GeneratorTestResult result = Compile(Kinds).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        // The special constraints. The type constraints are in AcceptEntryConstraintTests
        await Assert.That(Info(result).Visitors.Select(static v => $"{v.Types.Single().SortName}: {string.Join(", ", v.TypeParameters.Single().Constraints.Where(static c => c.Kind != global::SourceGen.Ioc.Model.ConstraintKind.Type).Select(static c => c.Kind))}"))
            .IsEquivalentTo([
                "Lib.Abstract: Class",
                "Lib.Box`1<System.Int32>: Class, New",
                "Lib.IInternal: Class",
                "Lib.Level: Unmanaged",
                "Lib.Listed: Class, New",
                "Lib.Managed: Struct",
                "Lib.Sealed: Class, New",
                "Lib.WithParameter: Class",
                "Lib.WithRequired: Class",
            ]);
    }

    [Test]
    public async Task Module_TypesThatCannotBeTheTypeArgumentOfAVisitor_GetNoAcceptEntry()
    {
        // A ref struct, a type with a type parameter of an open registration, and an accessible type
        GeneratorTestResult result = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IRefRepo<Lib.Chars>))]
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Visible>))]

            namespace Lib;

            public interface IRepo<T>;
            public interface IRefRepo<T> where T : allows ref struct;
            public interface IHandler<T>;
            public sealed class Visible;
            internal ref struct Chars;
            internal sealed class Wrap<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)])]
            internal sealed class Handler<T>(IRepo<Wrap<T>> wrapped) : IHandler<T>;

            [IocModule]
            public partial class LibModule;
            """).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(Info(result).Visitors).IsEmpty();
        await Assert.That(result.GetGeneratedSource(ModuleHint)).DoesNotContain("Accept_");
    }

    [Test]
    public async Task Module_WithoutAHiddenType_ModuleInfoHasNoVisitors()
    {
        GeneratorTestResult result = Compile(Usings + """
            namespace Lib;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            [IocModule]
            public partial class LibModule;
            """).Result;

        INamedTypeSymbol carrier = result.OutputCompilation.GetTypeByMetadataName("Lib.LibModule__IocModuleInfo")!;
        await Assert.That((string)carrier.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute").ConstructorArguments[0].Value!).DoesNotContain("visitors");
    }

    [Test]
    public async Task ExplicitOnlyContainer_ImportedModuleWithAHiddenType_ClosesThroughTheAcceptEntry()
    {
        GeneratorTestResult result = await RunAsync([Compile(Library)], Usings + """
            namespace App
            {
                public sealed class Repo<T> : Lib.IRepo<T>
                {
                    public string Describe() => string.Empty;
                }

                [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                [IocImportModule(typeof(Lib.LibModule))]
                [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
                public partial class PrivateContainer;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains("global::Lib.LibModule.__IocModule.Accept_Hidden_");
    }

    [Test]
    public async Task CompositionRoot_ModuleThatImportsTheModuleOfTheHiddenType_DoesNotCloseAndTheRootDoes()
    {
        // Mid has the open registration and imports Lib. It cannot write Hidden, so its module output has no derived
        // registration. The composition root closes through the accept entry of Lib and the generic entry of Mid
        ReferencedAssembly lib = Compile(Library);
        ReferencedAssembly mid = Compile(Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]

            namespace Mid;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
            internal sealed class Repo<T> : Lib.IRepo<T>
            {
                public string Describe() => typeof(Repo<T>).ToString();
            }

            [IocModule]
            public partial class MidModule;
            """, "Mid", lib);

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await Assert.That(Info(mid.Result, "Mid.MidModule__IocModuleInfo").Definitions.Any(static d => d.Derived)).IsFalse();

        GeneratorTestResult result = await RunAsync([lib, mid], "[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n" + Extension, Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("global::Mid.MidModule.__IocModule.Create_Repo_");
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("<__T0>(");
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("global::Lib.LibModule.__IocModule.Accept_Point_");
    }

    [Test]
    public async Task Container_DependencyOfTheClosedTypeFromTheFallbackProvider_GetsItsTypeThroughTheAcceptEntry()
    {
        // ILog<Repo<Hidden>> has no registration: the container asks the fallback provider with the Type of its own type entry
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Import, Usings + """
            namespace App
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
                internal sealed class Repo<T>(Lib.ILog<Repo<T>> log) : Lib.IRepo<T>
                {
                    public string Describe() => string.Empty;
                }

                [IocContainer(IntegrateServiceProvider = true)]
                public partial class AppContainer;
            }
            """],
            Options with { References = [Compile(Library.Replace("public interface IConsumer", "public interface ILog<T>;\n\npublic interface IConsumer", StringComparison.Ordinal)).Image] });

        // One Info for each closed type: the dependency comes from the fallback provider
        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id)).IsEquivalentTo(["SGIOC501", "SGIOC501"]);
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("__IocVisitors.__IocModule.Type_ILog_");
    }

    [Test]
    public async Task Extension_TaggedOpenRegistrationWithAHiddenTypeOfAModule_ClosesThroughTheAcceptEntry()
    {
        GeneratorTestResult result = await RunAsync(
            [Compile(Library)],
            Import + Extension,
            LocalRepo.Replace("ServiceTypes = [typeof(Lib.IRepo<>)])]", "ServiceTypes = [typeof(Lib.IRepo<>)], Tags = [\"data\"])]", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).Contains("__IocVisitors.__IocModule.Create_Repo_");
    }

    [Test]
    public async Task CompositionRoot_ClosingThroughAnAcceptEntry_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import + Extension, LocalRepo, Container], Options with { References = [Compile(Library).Image] });

    // Open registrations of the composition root with a key, a factory, an injection method, optional dependencies, and
    // an asynchronous injection method
    private const string VariedLibrary = Usings + """
        [assembly: IocDiscover(typeof(Task<Lib.IAsync<Lib.Hidden>>))]

        namespace Lib;

        public interface IDescribe
        {
            string Describe();
        }

        public interface IKeyed<T> : IDescribe;
        public interface IMade<T> : IDescribe;
        public interface IInit<T> : IDescribe;
        public interface IOptional<T> : IDescribe;
        public interface IAsync<T> : IDescribe;
        public interface IUnused;
        internal sealed class Hidden;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IDescribe)])]
        internal sealed class Consumer([IocInject(Key = "k")] IKeyed<Hidden> keyed, IMade<Hidden> made, IInit<Hidden> init, IOptional<Hidden> optional) : IDescribe
        {
            public string Describe() => string.Join("|", keyed.Describe(), made.Describe(), init.Describe(), optional.Describe());
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string VariedApp = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocServiceCollectionExtensions(Name = "App")]

        namespace App;

        [IocRegister(ServiceLifetime.Singleton)]
        internal sealed class Settings;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IKeyed<>)], Key = "k")]
        internal sealed class Keyed<T>([ServiceKey] string key) : Lib.IKeyed<T>
        {
            public string Describe() => $"Keyed<{typeof(T).Name}>[{key}]";
        }

        internal static class Factories
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static Lib.IMade<T> Make<T>(Settings settings) => new Made<T>(settings);
        }

        internal sealed class Made<T>(Settings settings) : Lib.IMade<T>
        {
            public string Describe() => $"Made<{typeof(T).Name}>:{settings is not null}";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IInit<>)])]
        internal sealed class Init<T> : Lib.IInit<T>, IDisposable
        {
            private bool initialized;

            [IocInject]
            public void Initialize(Settings settings) => initialized = settings is not null;

            public void Dispose()
            {
            }

            public string Describe() => $"Init<{typeof(T).Name}>:{initialized}";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IOptional<>)])]
        internal sealed class Optional<T>(Lib.IUnused? unused = null, int retries = 3) : Lib.IOptional<T>
        {
            [IocInject]
            public Settings? Settings { get; set; }

            [IocInject]
            public Lib.IUnused? Kept { get; set; } = new Unused();

            public string Describe() => $"Optional<{typeof(T).Name}>({unused is null},{retries},{Settings is not null},{Kept is not null})";
        }

        internal sealed class Unused : Lib.IUnused;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IAsync<>)])]
        internal sealed class Async<T> : Lib.IAsync<T>
        {
            private bool loaded;

            [IocInject]
            public async Task LoadAsync(Settings settings)
            {
                await Task.Yield();
                loaded = settings is not null;
            }

            public string Describe() => $"Async<{typeof(T).Name}>:{loaded}";
        }

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        public static class Runner
        {
            public static string Container()
            {
                using AppContainer container = new();
                return container.GetRequiredService<Lib.IDescribe>().Describe();
            }

            public static string Extension()
            {
                ServiceCollection services = new();
                services.AddApp();
                using ServiceProvider provider = services.BuildServiceProvider();
                return provider.GetRequiredService<Lib.IDescribe>().Describe();
            }

            public static async Task<string> AsyncAsync(Type task)
            {
                await using AppContainer container = new();
                Task loading = (Task)container.GetRequiredService(task);
                await loading;
                return ((Lib.IDescribe)task.GetProperty("Result")!.GetValue(loading)!).Describe();
            }
        }
        """;

    private const string VariedExpected = "Keyed<Hidden>[k]|Made<Hidden>:True|Init<Hidden>:True|Optional<Hidden>(True,3,True,True)";

    private static GeneratorTestResult Varied(out ReferencedAssembly lib)
    {
        lib = Compile(VariedLibrary);

        // The source uses the members that the generator generates
        return SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([VariedApp], Options with { References = [lib.Image], AllowedInputErrors = new HashSet<string> { "CS9248", "CS1061", "CS1674", "CS1929", "CS8410" } });
    }

    [Test]
    public async Task CompositionRoot_OwnOpenRegistrationsOfEachForm_NoDiagnosticsAndCompilable()
    {
        GeneratorTestResult result = Varied(out _);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "Create_Keyed_", "Create_Factories_Make_", "Create_Init_", "Create_Optional_", "Create_Async_"));
    }

    [Test]
    [Arguments("Container")]
    [Arguments("Extension")]
    public async Task CompositionRoot_OwnOpenRegistrationsOfEachForm_CreateTheClosedTypesAtRunTime(string output)
    {
        GeneratorTestResult result = Varied(out ReferencedAssembly lib);
        AssemblyLoadContext context = new(nameof(CompositionRoot_OwnOpenRegistrationsOfEachForm_CreateTheClosedTypesAtRunTime) + output, isCollectible: true);
        try
        {
            Assembly app = Load(context, lib.Result.OutputCompilation, result.OutputCompilation);

            await Assert.That((string)app.GetType("App.Runner")!.GetMethod(output)!.Invoke(null, [])!).IsEqualTo(VariedExpected);
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Container_OwnAsynchronousOpenRegistration_GivesTheTaskOfTheClosedServiceType()
    {
        GeneratorTestResult result = Varied(out ReferencedAssembly lib);
        AssemblyLoadContext context = new(nameof(Container_OwnAsynchronousOpenRegistration_GivesTheTaskOfTheClosedServiceType), isCollectible: true);
        try
        {
            Assembly app = Load(context, lib.Result.OutputCompilation, result.OutputCompilation);
            Assembly library = context.Assemblies.Single(static a => a.GetName().Name == "Lib");
            Type task = typeof(Task<>).MakeGenericType(library.GetType("Lib.IAsync`1")!.MakeGenericType(library.GetType("Lib.Hidden")!));

            await Assert.That(await (Task<string>)app.GetType("App.Runner")!.GetMethod("AsyncAsync")!.Invoke(null, [task])!).IsEqualTo("Async<Hidden>:True");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Module_EditOfAnotherFileWithAHiddenType_DoesNotBuildTheModuleOutputAgain()
    {
        // The accept entries read the compilation in a step of their own: the plan of the module output stays cached
        GeneratorTestResult first = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Library, "// Another file" + Environment.NewLine], new() { AssemblyName = "Lib", TrackSteps = true });

        GeneratorTestResult second = IncrementalTestHelper.RunAgainWithEdit(first, 1, "// The other file changes" + Environment.NewLine);

        await IncrementalTestHelper.VerifyNotRunAgainAsync(second, TrackingNames.Module);
        await Assert.That(IncrementalTestHelper.FindForbiddenValues(first, TrackingNames.Module)).IsEmpty();
        await Assert.That(second.GetGeneratedSource(ModuleHint)).IsEqualTo(first.GetGeneratedSource(ModuleHint));
        await Assert.That(second.GetGeneratedSource(ModuleHint)).Contains("Accept_Hidden_");
    }

    // The closing with Order has a dependency with Line, the hidden type of another closing
    private const string CrossLibrary = Usings + """
        namespace Lib;

        public interface IRepo<T>
        {
            string Describe();
        }

        public interface IHandler<T>
        {
            string Describe();
        }

        public interface IValidator<T>
        {
            string Describe();
        }

        public interface IConsumer
        {
            string Describe();
        }

        internal sealed class Order;

        internal sealed class Line;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
        internal sealed class Repo<T>(IValidator<Line> validator) : IRepo<T>
        {
            public string Describe() => $"Repo<{typeof(T).Name}>({validator.Describe()})";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class Consumer(IHandler<Order> handler) : IConsumer
        {
            public string Describe() => handler.Describe();
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string CrossApp = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocServiceCollectionExtensions(Name = "App")]

        namespace App;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IHandler<>)])]
        internal sealed class Handler<T>(Lib.IRepo<T> repo) : Lib.IHandler<T>
        {
            public string Describe() => $"Handler({repo.Describe()})";
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IValidator<>)])]
        internal sealed class Validator<T> : Lib.IValidator<T>
        {
            public string Describe() => $"Validator<{typeof(T).Name}>";
        }

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        public static class Runner
        {
            public static string Container()
            {
                using AppContainer container = new();
                return container.GetRequiredService<Lib.IConsumer>().Describe();
            }

            public static string Extension()
            {
                ServiceCollection services = new();
                services.AddApp();
                using ServiceProvider provider = services.BuildServiceProvider();
                return provider.GetRequiredService<Lib.IConsumer>().Describe();
            }
        }
        """;

    [Test]
    [Arguments("Container")]
    [Arguments("Extension")]
    public async Task CompositionRoot_ClosingWithADependencyOnTheHiddenTypeOfAnotherClosing_KeepsTheTwoTypesApart(string output)
    {
        // Each generic method writes only its own hidden type as its type parameter: IValidator<Line> stays an object
        // in the method of Order, and is not cast to IValidator<Order>
        ReferencedAssembly lib = Compile(CrossLibrary);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([CrossApp], Options with { References = [lib.Image], AllowedInputErrors = new HashSet<string> { "CS9248", "CS1061", "CS1674", "CS1929", "CS8410" } });
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        AssemblyLoadContext context = new(nameof(CompositionRoot_ClosingWithADependencyOnTheHiddenTypeOfAnotherClosing_KeepsTheTwoTypesApart) + output, isCollectible: true);
        try
        {
            Assembly app = Load(context, lib.Result.OutputCompilation, result.OutputCompilation);

            await Assert.That((string)app.GetType("App.Runner")!.GetMethod(output)!.Invoke(null, [])!).IsEqualTo("Handler(Repo<Order>(Validator<Line>))");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Module_PrivateNestedTypeInADependency_GetsNoAcceptEntry()
    {
        // The entry class cannot name a private nested type, so the module gives no accept entry for it. The compiler
        // reports the entries of such a registration: the generator reports no diagnostic for an inaccessible member
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Usings + """
            namespace Lib;

            public interface IRepo<T>;

            public sealed class Outer
            {
                private sealed class Secret;

                [IocRegister(ServiceLifetime.Singleton)]
                private sealed class Inner(IRepo<Secret> secrets);
            }

            [IocModule]
            public partial class LibModule;
            """],
            new GeneratorRunOptions { AssemblyName = "Lib" });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(result.GetGeneratedSource(ModuleHint)).Contains("Create_Inner_");
        await Assert.That(result.GetGeneratedSource(ModuleHint)).DoesNotContain("Accept_");
    }
}
