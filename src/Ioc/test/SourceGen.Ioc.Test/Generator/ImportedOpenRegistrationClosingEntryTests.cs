using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The closing entries of a module for the open registrations of a module that it imports: the module closes them with
/// its own inaccessible types, and each closing entry calls the generic construction entry of the other module
/// (Module.Output.spec, "Closing entry").
/// </summary>
public class ImportedOpenRegistrationClosingEntryTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    // The module of the open registrations
    private const string Library = Usings + """
        namespace Lib;

        public interface IClock;
        public interface IHandler<T>;
        public interface ISource<T>;
        public interface IMaker<T>;
        public interface ILoader<T>;
        public interface IStore<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // Optional dependencies: the closing entry passes the flag and the value on to the generic entry
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
        public sealed class Handler<T>(IClock clock, ISource<T>? source = null, int retries = 3) : IHandler<T>;

        public static class Makers
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IMaker<T> Create<T>(IClock clock) => null!;
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
        public sealed class Loader<T> : ILoader<T>
        {
            [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
        }

        // An internal implementation type: the closing would need a type with inaccessible nodes of both modules
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
        internal sealed class Store<T> : IStore<T>;

        [IocModule]
        public partial class LibModule;
        """;

    // The module that closes them with its internal type
    private const string Middle = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocDiscover(typeof(Lib.IHandler<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Lib.IMaker<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Task<Lib.ILoader<Mid.Hidden>>))]

        namespace Mid;

        internal sealed class Hidden;

        [IocModule]
        public partial class MidModule;
        """;

    private const string StoreDemand = "[assembly: SourceGen.Ioc.IocDiscover(typeof(Lib.IStore<Mid.Hidden>))]\n";

    // A module whose open registrations have inaccessible nodes: the implementation types, a decorator, the class of a
    // factory, and dependencies
    private const string HiddenLibrary = Usings + """
        namespace Lib;

        public interface IClock;
        public interface IStore<T>;
        public interface IFeed<T>;
        public interface IGauge<T>;
        public interface ILoader<T>;
        internal interface IDb;
        internal interface IIndex<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IDb)])]
        internal sealed class Db : IDb;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IIndex<>)])]
        internal sealed class Index<T> : IIndex<T>;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IStore<>)], Decorators = [typeof(Audit<>)])]
        internal sealed class Store<T>(IDb db, Lazy<IIndex<T>> index, IEnumerable<IIndex<T>> all, Func<IIndex<T>> make, IClock? clock = null, IIndex<T>? spare = null) : IStore<T>;

        internal sealed class Audit<T>(IStore<T> inner, IDb db) : IStore<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFeed<>)], Key = "main")]
        internal sealed class Feed<T>([ServiceKey] string key) : IFeed<T>;

        internal static class Gauges
        {
            [IocFactory(ServiceLifetime.Transient)]
            public static IGauge<T> Create<T>(IDb db) => null!;
        }

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
        internal sealed class Loader<T> : ILoader<T>
        {
            [IocInject] public Task LoadAsync(IDb db) => Task.CompletedTask;
        }

        [IocModule]
        public partial class LibModule;
        """;

    // The module that closes them with its internal types: a class and a struct
    private const string HiddenMiddle = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocDiscover(typeof(Lib.IStore<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Lib.IFeed<Mid.Point>), Key = "main")]
        [assembly: IocDiscover(typeof(Lib.IGauge<Mid.Hidden>))]
        [assembly: IocDiscover(typeof(Task<Lib.ILoader<Mid.Hidden>>))]

        namespace Mid;

        internal sealed class Hidden;

        internal readonly struct Point;

        [IocModule]
        public partial class MidModule;
        """;

    private const string HintName = "Mid.MidModule-IocModule.g.cs";

    // The wrapper entry of a dictionary: reflection cannot pass a span
    private delegate object WrapPairs(ReadOnlySpan<KeyValuePair<object, object>> items);

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Mid.MidModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string Container = Usings + """
        namespace App
        {
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
        }
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static (ReferencedAssembly Lib, ReferencedAssembly Mid) Compile(string middle = Middle, string library = Library)
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(library, new GeneratorRunOptions { AssemblyName = "Lib" });
        ReferencedAssembly mid = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(middle, new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
        return (lib, mid);
    }

    private static GeneratorTestResult Run((ReferencedAssembly Lib, ReferencedAssembly Mid) modules, params string[] sources)
        => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(sources, Options with { References = [modules.Lib.Image, modules.Mid.Image] });

    // Loads the two module assemblies, and gives the one of the middle
    private static Assembly Load(AssemblyLoadContext context, ReferencedAssembly lib, ReferencedAssembly mid)
    {
        using MemoryStream libStream = new();
        using MemoryStream midStream = new();
        if(!lib.Result.OutputCompilation.Emit(libStream).Success || !mid.Result.OutputCompilation.Emit(midStream).Success)
        {
            throw new InvalidOperationException("A module assembly does not compile.");
        }

        libStream.Position = 0;
        Assembly libAssembly = context.LoadFromStream(libStream);
        context.Resolving += (_, name) => name.Name == "Lib" ? libAssembly : null;
        midStream.Position = 0;
        return context.LoadFromStream(midStream);
    }

    private static ModuleInfo Info(GeneratorTestResult result, string carrier = "Mid.MidModule__IocModuleInfo")
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName(carrier)!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_ClosingEntryCallsItsGenericEntry()
    {
        GeneratorTestResult result = Compile().Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_ModuleInfoHasTheDerivedRegistrations()
    {
        ModuleInfo info = Info(Compile(Middle.Replace("[assembly: IocImportModule", StoreDemand + "[assembly: IocImportModule")).Mid.Result);

        // Only the derived registrations of this module: none of Lib itself. Store<Hidden> has an inaccessible node
        // of Lib and one of this module
        await Assert.That(info.Definitions.All(static d => d.Derived)).IsTrue();
        await Assert.That(info.Definitions.Select(static d => d.Id.Member is { } member ? $"{d.Id.Type.SortName}.{member}" : d.Id.Type.SortName))
            .IsEquivalentTo(["Lib.Handler`1<Mid.Hidden>", "Lib.Loader`1<Mid.Hidden>", "Lib.Makers.Create", "Lib.Store`1<Mid.Hidden>"]);
        await Assert.That(info.Definitions.Single(static d => d.Id.Member is not null).Id.Arguments!.Single().SortName).IsEqualTo("Mid.Hidden");
        await Assert.That(info.Definitions.Single(static d => d.Id.Type.SortName == "Lib.Loader`1<Mid.Hidden>").Async).IsTrue();
        await Assert.That(info.Imports.Select(static i => i.SortName)).IsEquivalentTo(["Lib.LibModule"]);
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_CreatedWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(), Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Create_", "__CreateAsync_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_RegisteredWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(), Usings + Import + Extension);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).Contains("global::Mid.MidModule.__IocModule.Create_Handler_");
        await Assert.That(source).DoesNotContain("global::Lib.LibModule.__IocModule.Create_Handler_");
    }

    [Test]
    public async Task Module_ClosingWithInaccessibleNodesOfBothModules_EntriesCallTheEntriesOfTheImportedModule()
    {
        // The module cannot write Store<Hidden>, Audit<Hidden>, IDb or IIndex<Hidden>: its closing entries pass each such
        // value on as object, and its type entries and wrapper entries call the generic ones of Lib
        GeneratorTestResult result = Compile(HiddenMiddle, HiddenLibrary).Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Decorate_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_ClosingWithInaccessibleNodesOfBothModules_ModuleInfoHasTheDerivedRegistrations()
    {
        ModuleInfo info = Info(Compile(HiddenMiddle, HiddenLibrary).Mid.Result);

        // Store<Hidden> depends on IIndex<Hidden>, so the closing reaches Index<Hidden> too
        await Assert.That(info.Definitions.All(static d => d.Derived)).IsTrue();
        await Assert.That(info.Definitions.Select(static d => d.Id.Member is { } member ? $"{d.Id.Type.SortName}.{member}" : d.Id.Type.SortName))
            .IsEquivalentTo(["Lib.Feed`1<Mid.Point>", "Lib.Gauges.Create", "Lib.Index`1<Mid.Hidden>", "Lib.Loader`1<Mid.Hidden>", "Lib.Store`1<Mid.Hidden>"]);
        ModuleDefinition store = info.Definitions.Single(static d => d.Id.Type.SortName == "Lib.Store`1<Mid.Hidden>");
        await Assert.That(store.Decorators.Single().Type.SortName).IsEqualTo("Lib.Audit`1<Mid.Hidden>");
        await Assert.That(info.Types.Select(static t => t.Type.SortName)).Contains("Lib.Store`1<Mid.Hidden>").And.Contains("Lib.IDb");
    }

    [Test]
    public async Task Container_DerivedRegistrationsWithInaccessibleNodesOfBothModules_CreatedWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(HiddenMiddle, HiddenLibrary), Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Create_", "__CreateAsync_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_DerivedRegistrationsWithInaccessibleNodesOfBothModules_RegisteredWithTheClosingEntries()
    {
        GeneratorTestResult result = Run(Compile(HiddenMiddle, HiddenLibrary), Usings + Import + Extension);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ExtensionHint)!;
        await Assert.That(source).Contains("global::Mid.MidModule.__IocModule.Create_Store_").And.Contains("global::Mid.MidModule.__IocModule.Decorate_Audit_");
        await Assert.That(source).DoesNotContain("global::Lib.LibModule.__IocModule.Create_Store_");
    }

    [Test]
    public async Task Container_TheImplementationTypeOfTheImportedModuleIsInternal_NoSGIOC405()
    {
        // The composition root cannot write Hidden, and Mid cannot write Store<>: Mid has the derived registration
        GeneratorTestResult result = Run(Compile(Middle.Replace("[assembly: IocImportModule", StoreDemand + "[assembly: IocImportModule")), Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)!).Contains("global::Mid.MidModule.__IocModule.Create_Store_");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Importer_ImportsBothModulesWithInaccessibleNodes_UsesTheDerivedRegistrationsOfTheMiddleModule(bool extension)
    {
        // The composition root has the open registrations of Lib and the derived registrations of Mid: it does not
        // close them again, and it reports no SGIOC205 and no SGIOC405
        (ReferencedAssembly Lib, ReferencedAssembly Mid) modules = Compile(HiddenMiddle, HiddenLibrary);
        string imports = Import + (extension ? Extension : string.Empty);
        string hint = extension ? ExtensionHint : ContainerHint;
        GeneratorTestResult result = Run(modules, "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n" + imports, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();

        // The import of Mid brings Lib too: the second path to Lib changes nothing
        await Assert.That(result.GetGeneratedSource(hint)).IsEqualTo(Run(modules, imports, Container).GetGeneratedSource(hint));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Importer_ModuleThatImportsAModuleThatImportsAModule_ClosesTheOpenRegistrationsOfBoth(bool extension)
    {
        // Four assemblies: Top closes an open registration of Mid with its internal type, and that derived registration
        // depends on an open registration of Lib. Shelf<> is internal to Mid, and Store<> and Index<> to Lib
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]

            namespace Mid;

            public interface IShelf<T>;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IShelf<>)])]
            internal sealed class Shelf<T>(Lib.IStore<T> store) : IShelf<T>;

            [IocModule]
            public partial class MidModule;
            """;
        const string top = Usings + """
            [assembly: IocImportModule(typeof(Mid.MidModule))]
            [assembly: IocDiscover(typeof(Mid.IShelf<Top.Secret>))]

            namespace Top;

            internal sealed class Secret;

            [IocModule]
            public partial class TopModule;
            """;
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(middle, HiddenLibrary);
        ReferencedAssembly upper = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(top, new GeneratorRunOptions { AssemblyName = "Top", References = [lib.Image, mid.Image] });

        await Assert.That(upper.Result.ReportedDiagnostics).IsEmpty();
        await upper.Result.VerifyCompilableAsync();
        await Assert.That(Info(upper.Result, "Top.TopModule__IocModuleInfo").Definitions.Select(static d => d.Id.Type.SortName))
            .IsEquivalentTo(["Lib.Index`1<Top.Secret>", "Lib.Store`1<Top.Secret>", "Mid.Shelf`1<Top.Secret>"]);

        // Each entry of Top calls the generic entry of the module that has the open registration
        string module = upper.Result.GetGeneratedSource("Top.TopModule-IocModule.g.cs")!;
        await Assert.That(module).Contains("global::Mid.MidModule.__IocModule.Create_Shelf_").And.Contains("global::Lib.LibModule.__IocModule.Create_Store_");

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Top.TopModule))]\n" + (extension ? Extension : string.Empty), Container],
            Options with { References = [lib.Image, mid.Image, upper.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(extension ? ExtensionHint : ContainerHint)!;
        await Assert.That(source).Contains("global::Top.TopModule.__IocModule.Create_Shelf_").And.Contains("global::Top.TopModule.__IocModule.Create_Store_");
    }

    [Test]
    public async Task Module_EntriesForInaccessibleNodesOfBothModules_GiveTheClosedTypesAtRunTime()
    {
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(HiddenMiddle, HiddenLibrary);
        AssemblyLoadContext context = new("ForwardedEntries", isCollectible: true);
        try
        {
            MethodInfo[] entries = Load(context, lib, mid).GetType("Mid.MidModule+__IocModule")!.GetMethods();
            MethodInfo Entry(string prefix) => entries.Single(m => m.Name.StartsWith(prefix, StringComparison.Ordinal));

            // A type entry, a construction entry that supplies the key, and a wrapper entry
            Type store = (Type)Entry("Type_Store_").Invoke(null, [])!;
            object feed = Entry("Create_Feed_").Invoke(null, [])!;
            object lazy = Entry("Wrap_Lazy_").Invoke(null, [new Func<object>(static () => null!), LazyThreadSafetyMode.None])!;

            await Assert.That(store.FullName).StartsWith("Lib.Store`1[[Mid.Hidden");
            await Assert.That(feed.GetType().FullName).StartsWith("Lib.Feed`1[[Mid.Point");
            await Assert.That(lazy.GetType().FullName).StartsWith("System.Lazy`1[[Lib.IIndex`1[[Mid.Hidden");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Module_FuncWithArgumentsOfATypeWithInaccessibleNodesOfBothModules_WrapperEntryPassesADelegateOn()
    {
        // Lib erases only IPart<T> in Func<T, IPart<T>> and in Func<IPart<T>, IView<T>>. Mid erases Hidden and
        // IView<Hidden> too, so the wrapper entries of the two modules have different delegate types
        const string library = Usings + """
            namespace Lib;

            public interface IMaker<T>;
            public interface IView<T>;
            internal interface IPart<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPart<>)])]
            internal sealed class Part<T>(T seed) : IPart<T>
            {
                public T Seed => seed;
            }

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IView<>)])]
            internal sealed class View<T>(IPart<T> part) : IView<T>;

            // Lib erases the result of the first delegate type and the argument of the second one
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IMaker<>)])]
            internal sealed class Maker<T>(Func<T, IPart<T>> make, Func<IPart<T>, IView<T>> show) : IMaker<T>;

            [IocModule]
            public partial class LibModule;
            """;
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IMaker<Mid.Hidden>))]

            namespace Mid;

            [IocRegister(ServiceLifetime.Transient)]
            internal sealed class Hidden;

            [IocModule]
            public partial class MidModule;
            """;
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(middle, library);

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await mid.Result.VerifyCompilableAsync();
        GeneratorTestResult root = Run((lib, mid), Import, Container);
        await Assert.That(root.ReportedDiagnostics).IsEmpty();
        await root.VerifyCompilableAsync();

        AssemblyLoadContext context = new("ForwardedFunc", isCollectible: true);
        try
        {
            Assembly middleAssembly = Load(context, lib, mid);
            object hidden = Activator.CreateInstance(middleAssembly.GetType("Mid.Hidden")!)!;
            object? received = null;
            object? result = null;
            Delegate[] made = [.. middleAssembly.GetType("Mid.MidModule+__IocModule")!.GetMethods()
                .Where(static m => m.Name.StartsWith("Wrap_Func_", StringComparison.Ordinal))
                .Select(m => (Delegate)m.Invoke(null, [new Func<object, object>(argument => { received = argument; return result!; })])!)];
            Delegate make = made.Single(static d => d.GetType().FullName!.StartsWith("System.Func`2[[Mid.Hidden", StringComparison.Ordinal));
            Delegate show = made.Single(static d => d.GetType().FullName!.StartsWith("System.Func`2[[Lib.IPart", StringComparison.Ordinal));

            // The argument that only Mid erases goes on to the delegate of the composition root
            make.DynamicInvoke(hidden);
            await Assert.That(ReferenceEquals(received, hidden)).IsTrue();

            // The result that only Mid erases gets a checked cast
            await Assert.That(show.GetType().FullName).Contains("[Lib.IView`1[[Mid.Hidden");
            await Assert.That(show.DynamicInvoke([null])).IsNull();
            result = new object();
            await Assert.That(() => show.DynamicInvoke([null])).Throws<TargetInvocationException>().WithInnerException().And.IsTypeOf<InvalidCastException>();
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Module_OptionalStructDependencyThatIsNotSupplied_ClosingEntryKeepsTheDefaultValue()
    {
        // The composition root passes false and null for a missing optional dependency. The closing entry does not
        // cast null to the struct: the generic entry of Lib then uses the default value
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(library: Library
            .Replace("public interface IClock;", "public interface IClock;\npublic readonly struct Box<T>;")
            .Replace("ISource<T>? source = null, int retries = 3", "Box<T> box = default"));
        using MemoryStream libStream = new();
        using MemoryStream midStream = new();
        await Assert.That(lib.Result.OutputCompilation.Emit(libStream).Success).IsTrue();
        await Assert.That(mid.Result.OutputCompilation.Emit(midStream).Success).IsTrue();
        AssemblyLoadContext context = new("ClosingEntry", isCollectible: true);
        try
        {
            libStream.Position = 0;
            Assembly libAssembly = context.LoadFromStream(libStream);
            context.Resolving += (_, name) => name.Name == "Lib" ? libAssembly : null;
            midStream.Position = 0;
            Assembly midAssembly = context.LoadFromStream(midStream);
            MethodInfo entry = midAssembly.GetType("Mid.MidModule+__IocModule")!.GetMethods().Single(static m => m.Name.StartsWith("Create_Handler_", StringComparison.Ordinal));

            object? instance = entry.Invoke(null, [null, false, null]);

            await Assert.That(instance?.GetType().FullName).StartsWith("Lib.Handler`1[[Mid.Hidden");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Container_OptionalDependencyThatIsSupplied_ClosingEntryGetsTheFlag()
    {
        // Lib registers ISource<>: Mid closes it with Hidden too, and the composition root supplies it to Handler<Hidden>
        GeneratorTestResult result = Run(
            Compile(library: Library.Replace("public static class Makers", "[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISource<>)])]\npublic sealed class Source<T> : ISource<T>;\n\npublic static class Makers")),
            Import,
            Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(result.GetGeneratedSource(ContainerHint)!, @"Mid\.MidModule\.__IocModule\.Create_Handler_\w+\([^;]*\), true, ")).IsTrue();
    }

    [Test]
    public async Task Module_OptionalDependencyOfATypeParameter_ClosingEntriesPassItOnWithoutNullableWarnings()
    {
        // The value parameter of the closing entry is annotated, and the one of the generic entry is a type parameter
        const string library = Usings + """
            namespace Lib;

            public interface IClock;
            public interface IPair<T1, T2>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPair<,>)], Decorators = [typeof(Logging<,>)])]
            public sealed class Pair<T1, T2>(T2? value = null) : IPair<T1, T2> where T2 : class;

            public sealed class Logging<A, B>(IPair<A, B> inner, B? extra = null) : IPair<A, B> where B : class;

            [IocModule]
            public partial class LibModule;
            """;
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IPair<Mid.Hidden, Lib.IClock>))]

            namespace Mid;

            internal sealed class Hidden;

            [IocModule]
            public partial class MidModule;
            """;
        GeneratorTestResult result = Compile(middle, library).Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Container_ImportsBothModules_NoSGIOC205()
    {
        // Lib has the open registration, Mid has the derived registration: two definitions with other identities
        GeneratorTestResult result = Run(Compile(), "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n" + Import, Container);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Module_ClosingAnOpenRegistrationOfAnImportedModule_SameInputGivesTheSameOutput()
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Library, new GeneratorRunOptions { AssemblyName = "Lib" });

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Middle], new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
    }

    [Test]
    public async Task Module_ImportedModuleGivesInternalsVisibleTo_EntriesDoNotUseIt()
    {
        // The module does not write a type of the imported module through InternalsVisibleTo: the output is the same
        const string friend = "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Mid\")]\n\nnamespace Lib;";
        GeneratorTestResult plain = Compile(HiddenMiddle, HiddenLibrary).Mid.Result;
        GeneratorTestResult result = Compile(HiddenMiddle, HiddenLibrary.Replace("namespace Lib;", friend)).Mid.Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(HintName)).IsEqualTo(plain.GetGeneratedSource(HintName));
    }

    [Test]
    public async Task Module_PairAndDictionaryWithAKeyTypeOfThisModule_WrapperEntriesCastTheKey()
    {
        // Lib erases only IIndex<T> in KeyValuePair<T, IIndex<T>>. Mid erases Kind too, and casts the key for the entry of Lib
        const string library = Usings + """
            namespace Lib;

            public interface IRack<T>;
            internal interface IIndex<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRack<>)])]
            internal sealed class Rack<T>(IReadOnlyDictionary<T, IIndex<T>> map, IEnumerable<KeyValuePair<T, IIndex<T>>> pairs) : IRack<T> where T : notnull;

            [IocModule]
            public partial class LibModule;
            """;
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IRack<Mid.Kind>))]

            namespace Mid;

            internal enum Kind { First }

            [IocModule]
            public partial class MidModule;
            """;
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(middle, library);

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await mid.Result.VerifyCompilableAsync();
        string source = mid.Result.GetGeneratedSource(HintName)!;
        await Assert.That(source).Contains("(global::Mid.Kind)key, value)").And.Contains("(global::Mid.Kind)items[i].Key, items[i].Value)");
        GeneratorTestResult root = Run((lib, mid), Import, Container);
        await Assert.That(root.ReportedDiagnostics).IsEmpty();
        await root.VerifyCompilableAsync();

        AssemblyLoadContext context = new("ForwardedPairs", isCollectible: true);
        try
        {
            Assembly middleAssembly = Load(context, lib, mid);
            MethodInfo[] entries = middleAssembly.GetType("Mid.MidModule+__IocModule")!.GetMethods();
            object kind = Enum.ToObject(middleAssembly.GetType("Mid.Kind")!, 0);

            object pair = entries.Single(static m => m.Name.StartsWith("Wrap_KeyValuePair_", StringComparison.Ordinal)).Invoke(null, [kind, null])!;
            WrapPairs wrap = entries.Single(static m => m.Name.StartsWith("Wrap_IReadOnlyDictionary_", StringComparison.Ordinal)).CreateDelegate<WrapPairs>();
            System.Collections.IDictionary dictionary = (System.Collections.IDictionary)wrap([new KeyValuePair<object, object>(kind, null!)]);

            await Assert.That(pair.GetType().FullName).StartsWith("System.Collections.Generic.KeyValuePair`2[[Mid.Kind");
            await Assert.That(dictionary.GetType().FullName).StartsWith("System.Collections.Generic.Dictionary`2[[Mid.Kind");
            await Assert.That(dictionary.Count).IsEqualTo(1);
            await Assert.That(dictionary.Contains(kind)).IsTrue();
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SGIOC405_TypeArgumentHasInaccessibleNodesOfBothModules_ReportedInTheCompositionRoot(bool extension)
    {
        // No assembly can write Box<Hidden>: Mid has the derived registration Outer<Hidden>, but not Store<Box<Hidden>>
        const string library = Usings + """
            namespace Lib;

            public interface IOuter<T>;
            public interface IStore<T>;
            internal sealed class Box<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
            internal sealed class Store<T> : IStore<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOuter<>)])]
            internal sealed class Outer<T>(IStore<Box<T>> store) : IOuter<T>;

            [IocModule]
            public partial class LibModule;
            """;
        const string middle = Usings + """
            [assembly: IocImportModule(typeof(Lib.LibModule))]
            [assembly: IocDiscover(typeof(Lib.IOuter<Mid.Hidden>))]

            namespace Mid;

            internal sealed class Hidden;

            [IocModule]
            public partial class MidModule;
            """;
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(middle, library);

        await Assert.That(mid.Result.ReportedDiagnostics).IsEmpty();
        await mid.Result.VerifyCompilableAsync();
        await Assert.That(Info(mid.Result).Definitions.Select(static d => d.Id.Type.SortName)).IsEquivalentTo(["Lib.Outer`1<Mid.Hidden>"]);

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(extension
            ? [Usings + "[assembly: IocImportModule(typeof(Mid.MidModule))]\n[assembly: {|SGIOC405:IocServiceCollectionExtensions(Name = \"App\")|}]\n"]
            : [Import, Container.Replace("partial class AppContainer", "partial class {|SGIOC405:AppContainer|}")]);
        GeneratorTestResult result = Run((lib, mid), [.. parsed]);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("'Lib.Store<> [module Lib.LibModule]' must be closed with 'Lib.Box<Mid.Hidden>', which is not accessible from this assembly: no module gives an accept entry for 'Lib.Box<Mid.Hidden>'");
    }

    [Test]
    public async Task Module_ClosingWithInaccessibleNodesOfBothModules_SameInputGivesTheSameOutput()
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(HiddenLibrary, new GeneratorRunOptions { AssemblyName = "Lib" });

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([HiddenMiddle], new GeneratorRunOptions { AssemblyName = "Mid", References = [lib.Image] });
    }

    [Test]
    public async Task Container_DerivedRegistrationsWithInaccessibleNodesOfBothModules_SameInputGivesTheSameOutput()
    {
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile(HiddenMiddle, HiddenLibrary);

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container], Options with { References = [lib.Image, mid.Image] });
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModuleForAnImportedOpenRegistration_SameInputGivesTheSameOutput()
    {
        (ReferencedAssembly lib, ReferencedAssembly mid) = Compile();

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Import, Container], Options with { References = [lib.Image, mid.Image] });
    }
}
