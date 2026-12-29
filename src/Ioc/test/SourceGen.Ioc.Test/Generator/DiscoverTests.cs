using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// <c>IocDiscoverAttribute</c> (Analysis.Model.spec, "Sources of demands"): a demand that is not a dependency site. It
/// closes open registrations and generates wrapper types, and it causes no diagnostic of the dependency graph.
/// </summary>
public class DiscoverTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private const string Services = """

        namespace App;

        public interface IRepo<T>;
        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
        public sealed class Repo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
        public sealed class KeyedRepo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "other")]
        public sealed class OtherRepo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        // SGIOC506 has its own tests (OpenRegistrationWithoutDemandTests). A test here closes only some of the open registrations
        DiagnosticOptions = new Dictionary<string, Microsoft.CodeAnalysis.ReportDiagnostic> { ["SGIOC506"] = Microsoft.CodeAnalysis.ReportDiagnostic.Suppress },
    };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    public async Task Discover_ClosedGeneric_ClosesTheOpenRegistrationWithoutAKey()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(App.IRepo<int>))]" + Services, Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(container).DoesNotContain("KeyedRepo<global::System.Int32>");
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).Contains("AddSingleton<global::App.IRepo<global::System.Int32>>(");
        await Assert.That(extension).DoesNotContain("KeyedRepo<global::System.Int32>");
    }

    [Test]
    public async Task Discover_WithAKey_ClosesOnlyTheRegistrationWithThatKey()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(App.IRepo<int>), Key = \"k\")]" + Services, Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("new global::App.KeyedRepo<global::System.Int32>()");
        await Assert.That(container).DoesNotContain("new global::App.Repo<global::System.Int32>()");
        await Assert.That(container).DoesNotContain("OtherRepo<global::System.Int32>");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("global::App.KeyedRepo<global::System.Int32>");
    }

    [Test]
    public async Task Discover_WithAnyKey_ClosesEachKeyedRegistration()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(App.IRepo<int>), KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))]" + Services);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("new global::App.KeyedRepo<global::System.Int32>()");
        await Assert.That(container).Contains("new global::App.OtherRepo<global::System.Int32>()");
        await Assert.That(container).DoesNotContain("new global::App.Repo<global::System.Int32>()");
    }

    [Test]
    public async Task Discover_WrapperTypes_AreInTheLookupTableAndRegistered()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocDiscover(typeof(Lazy<App.IClock>))]
            [assembly: IocDiscover(typeof(Func<App.IRepo<string>>))]
            [assembly: IocDiscover(typeof(IReadOnlyList<App.IClock>))]
            [assembly: IocDiscover(typeof(IReadOnlyDictionary<string, App.IRepo<long>>))]
            """ + Services, Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("typeof(global::System.Lazy<global::App.IClock>)");
        await Assert.That(container).Contains("typeof(global::System.Func<global::App.IRepo<global::System.String>>)");
        await Assert.That(container).Contains("typeof(global::System.Collections.Generic.IReadOnlyList<global::App.IClock>)");
        await Assert.That(container).Contains("typeof(global::System.Collections.Generic.IReadOnlyDictionary<global::System.String, global::App.IRepo<global::System.Int64>>)");
        await Assert.That(container).Contains("new global::App.KeyedRepo<global::System.Int64>()");
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).Contains("<global::System.Lazy<global::App.IClock>>(");
        await Assert.That(extension).Contains("<global::System.Func<global::App.IRepo<global::System.String>>>(");
        await Assert.That(extension).Contains("<global::System.Collections.Generic.IReadOnlyList<global::App.IClock>>(");
        await Assert.That(extension).Contains("<global::System.Collections.Generic.IReadOnlyDictionary<global::System.String, global::App.IRepo<global::System.Int64>>>(");
    }

    [Test]
    public async Task Discover_KeyedWrapperWithAnyKey_HasTheWrapperOfEachKeyedRegistration()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Lazy<App.IRepo<int>>), KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))]" + Services, Extension);

        await result.VerifyCompilableAsync();
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("global::System.Lazy<global::App.IRepo<global::System.Int32>>");
        await Assert.That(container).Contains("new global::App.KeyedRepo<global::System.Int32>()");
        await Assert.That(container).Contains("new global::App.OtherRepo<global::System.Int32>()");
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension.Split("AddKeyedSingleton<global::System.Lazy<global::App.IRepo<global::System.Int32>>>(").Length - 1).IsEqualTo(2);
    }

    [Test]
    [Arguments("typeof(App.IMissing)")]
    [Arguments("typeof(Lazy<App.IMissing>)")]
    [Arguments("typeof(Func<int, App.IClock>)")]
    [Arguments("typeof(App.IBoth)")]
    [Arguments("typeof(Lazy<int>)")]
    public async Task Discover_NothingToGenerateInAnyView_GetsSGIOC508AndTheOutputsAreGenerated(string type)
    {
        // No output view generates the type, so the attribute gets a Warning (DiscoverWithoutOutputTests). The outputs
        // are the same as without the attribute
        GeneratorTestResult result = await RunAsync(Usings + $"[assembly: IocDiscover({{|SGIOC508:{type}|}})]" + Services + """

            public interface IMissing;
            public interface IBoth;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = "same")]
            public sealed class BothA : IBoth;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = "same")]
            public sealed class BothB : IBoth;
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNotNull();
    }

    [Test]
    [Arguments("{|SGIOC004:typeof(App.IRepo<>)|}", "'App.IRepo<>' cannot be a service type of 'IocDiscover': it is an unbound generic type")]
    [Arguments("{|SGIOC004:typeof(int)|}", "'int' cannot be a service type of 'IocDiscover': it is a value type")]
    [Arguments("{|SGIOC004:typeof(void)|}", "'void' cannot be a service type of 'IocDiscover': it is a pointer or void")]
    [Arguments("{|SGIOC004:typeof(App.IRepo<int*[]>)|}", "'App.IRepo<int*[]>' cannot be a service type of 'IocDiscover': it is a pointer or void")]
    [Arguments("{|SGIOC004:typeof(System.Threading.Tasks.ValueTask<App.IClock>)|}", "'System.Threading.Tasks.ValueTask<App.IClock>' cannot be a service type of 'IocDiscover': ValueTask is not supported")]
    [Arguments("{|SGIOC304:typeof(Lazy<Lazy<App.IClock>>)|}", "'System.Lazy<System.Lazy<App.IClock>>' is not a supported combination of wrapper types")]
    public async Task Discover_TypeThatCanBeADemandInNoView_ReportedAndIgnored(string type, string message)
    {
        GeneratorTestResult result = await RunAsync(Usings + $"[assembly: IocDiscover({type})]" + Services, Extension);

        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).IsEqualTo(message);
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC004_DiscoverWithAFileType_ReportedAndIgnored()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover({|SGIOC004:typeof(App.IRepo<App.FileOnly>)|})]" + Services + """

            file sealed class FileOnly;
            """, Extension);

        await Assert.That(Message(result, "SGIOC004")).IsEqualTo("'App.IRepo<App.FileOnly>' cannot be a service type of 'IocDiscover': it uses a file type");
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("FileOnly");
    }

    [Test]
    public async Task Discover_PrivateNestedType_IsGeneratedAndTheCompilerReportsIt()
    {
        // An inaccessible type is an error that the compiler reports (Constitution, "Diagnostic policy")
        GeneratorTestResult result = await RunAsync(Usings + Services + """

            public partial class Outer
            {
                private sealed class Hidden;

                [IocContainer(IntegrateServiceProvider = false)]
                [IocDiscover(typeof(IRepo<Hidden>))]
                public partial class Inner;
            }
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("global::App.Repo<global::App.Outer.Hidden>");
        await result.VerifyHasCompilationErrorsAsync();
    }

    [Test]
    [Arguments("IReadOnlyDictionary<string, App.IBoth>")]
    [Arguments("IReadOnlyDictionary<string, Lazy<App.IBoth>>")]
    public async Task SGIOC404_DiscoverOfADictionaryWithADuplicateKey_ReportedOnTheContainerAndTheExtensionThrows(string type)
    {
        // The attribute is an explicit setting: the container reports as for a dependency site. A resolve call for the
        // same dictionary does not take the report: it gets SGIOC507
        GeneratorTestResult result = await RunAsync(Usings + $"[assembly: IocDiscover(typeof({type}))]" + Services.Replace("public partial class AppContainer;", "public partial class {|SGIOC404:AppContainer|};", StringComparison.Ordinal) + """

            public interface IBoth;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = "same")]
            public sealed class BothA : IBoth;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = "same")]
            public sealed class BothB : IBoth;

            public static class Calls
            {
                public static void Run(IServiceProvider sp) => sp.GetService<{|SGIOC507:IDictionary<string, IBoth>|}>();
            }
            """, Extension);

        await Assert.That(Message(result, "SGIOC404")).IsEqualTo("Dictionary of 'App.IBoth' has more than one registration for key '\"same\"': App.BothA (Key: \"same\"), App.BothB (Key: \"same\")");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
        // The extension throws when the method is called, as for a dependency site
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("__ThrowDuplicateKey(");
    }

    [Test]
    public async Task Discover_OnAnyTarget_IsADemandOfEachView()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            [IocDiscover(typeof(IRepo<int>))]
            public partial class Isolated;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public partial class Other;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class Plain;
            """, "[assembly: SourceGen.Ioc.IocDiscover(typeof(App.IRepo<string>))]");

        // A demand has no registration scope (ADR IocRewrite/0026): each view has it and generates for the
        // registrations that the view has
        await result.VerifyCompilableAsync();
        foreach(string container in (string[])["Isolated.g.cs", "Other.g.cs"])
        {
            string source = result.GetGeneratedSource(container)!;
            await Assert.That(source).Contains("new global::App.Repo<global::System.Int32>()");
            await Assert.That(source).Contains("new global::App.Repo<global::System.String>()");
        }

        await Assert.That(result.GetGeneratedSource("Plain.g.cs")!).DoesNotContain("global::App.Repo<");
    }

    [Test]
    public async Task SGIOC402_DiscoverOfAFuncWhoseOtherParameterIsMissing_ReportedOnTheContainer()
    {
        // The attribute is an explicit setting: the Func that it asks for has the rules of a dependency site
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Func<App.IClock, App.Bar>))]" + Services.Replace("public partial class AppContainer;", "public partial class {|SGIOC402:AppContainer|};", StringComparison.Ordinal) + """

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Bar(IClock clock, int x);

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class User(Func<int, Bar> create);
            """);

        await Assert.That(Message(result, "SGIOC402")).IsEqualTo("'App.Bar → x' requires 'System.Int32', which is not registered");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task Discover_FuncWithArguments_MapsTheParameterOfItsTarget()
    {
        // Without the demand, 'x' is a missing dependency of Foo (SGIOC402)
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Func<int, App.Foo>))]" + Services + """

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Foo(int x);
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("typeof(global::System.Func<global::System.Int32, global::App.Foo>)");
    }

    [Test]
    public async Task Discover_OnAnOrdinaryContainerClass_BelongsToTheWholeAssembly()
    {
        GeneratorTestResult result = await RunAsync(Usings + Services.Replace("public partial class AppContainer;", """
            [IocDiscover(typeof(IRepo<int>))]
            public partial class AppContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class SecondContainer;
            """, StringComparison.Ordinal), Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("SecondContainer.g.cs")!).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("global::App.Repo<global::System.Int32>");
    }

    [Test]
    public async Task SGIOC025_DiscoverOnPlainClass_ReportedAndIgnored()
    {
        GeneratorTestResult result = await RunAsync(Usings + Services + """

            [{|SGIOC025:IocDiscover(typeof(IRepo<int>))|}]
            public sealed class Plain;
            """);

        await Assert.That(Message(result, "SGIOC025")).IsEqualTo("[IocDiscover] on a class has effect only when the class has [IocModule] or [IocContainer]");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("Repo<global::System.Int32>");
    }

    [Test]
    [Arguments("{|SGIOC027:KeyType = (KeyType)2|}, Key = \"k\"")]
    [Arguments("{|SGIOC022:Key = typeof(int)|}")]
    [Arguments("KeyType = KeyType.Csharp, {|SGIOC011:Key = \"k\"|}")]
    [Arguments("KeyType = KeyType.Csharp, {|SGIOC011:Key = nameof(App.WriteOnlyKeys.Key)|}")]
    public async Task Discover_InvalidKey_ReportedAndIgnored(string arguments)
    {
        GeneratorTestResult result = await RunAsync(Usings + $"[assembly: IocDiscover(typeof(App.IRepo<int>), {arguments})]" + Services + "\npublic static class WriteOnlyKeys { public static string Key { set { } } }");

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("Repo<global::System.Int32>");
    }

    [Test]
    public async Task Generator_Discover_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Usings + """
                [assembly: IocDiscover(typeof(App.IRepo<int>))]
                [assembly: IocDiscover(typeof(Lazy<App.IClock>))]
                [assembly: IocDiscover(typeof(IReadOnlyDictionary<string, App.IRepo<long>>))]
                """ + Services, Extension],
            Options);
}
