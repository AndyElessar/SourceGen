using System.Globalization;
using Microsoft.CodeAnalysis;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC508: no output view generates the type of an <c>IocDiscoverAttribute</c> (Analysis.Model.spec,
/// "IocDiscoverAttribute that no output generates"; ADR IocRewrite/0038).
/// </summary>
public class DiscoverWithoutOutputTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IFoo;
        public interface IMissing;
        public interface IRepo<T>;

        public static class Keys
        {
            public static readonly string A = "a";
        }

        """;

    private const string Foo = """
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])]
        public sealed class Foo : IFoo;

        """;

    private const string KeyedFoo = """
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
        public sealed class Foo : IFoo;

        """;

    private const string Twins = """
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)], Key = "a")]
        public sealed class A : IFoo;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)], Key = "a")]
        public sealed class B : IFoo;

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        """;

    private const string FallbackContainer = """
        [IocContainer]
        public partial class AppContainer;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private const string AllKeyed = ", KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey)";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
    };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources) => await RunAsync(Options, sources);

    private static async Task<GeneratorTestResult> RunAsync(GeneratorRunOptions options, params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    /// <summary>A source with one <c>IocDiscoverAttribute</c> on the assembly for each item: the arguments of the attribute.</summary>
    private static string Discover(params string[] arguments)
        => "using System; using System.Collections.Generic; using System.Threading.Tasks; using App; using Microsoft.Extensions.DependencyInjection; using SourceGen.Ioc;\n"
            + string.Concat(arguments.Select(static a => $"[assembly: IocDiscover({a})]\n"));

    /// <summary>The arguments of an attribute that gets SGIOC508 at its type argument.</summary>
    private static string Marked(string type, string rest = "") => $"{{|SGIOC508:typeof({type})|}}{rest}";

    private static string Message(GeneratorTestResult result) => result.GetDiagnostic("SGIOC508").GetMessage(CultureInfo.InvariantCulture);

    private static string[] Messages(GeneratorTestResult result)
        => [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC508").Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)];

    [Test]
    public async Task SGIOC508_TypeWithoutARegistration_ReportedAtTheTypeArgumentAndGenerationIsNotAffected()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container, Extension, Discover(Marked("IMissing")));

        await Assert.That(Message(result)).IsEqualTo("IocDiscover asks for 'App.IMissing', but no output of this assembly generates it; AddApp does not generate it because no registration provides 'App.IMissing'");
        await Assert.That(result.GetDiagnostic("SGIOC508").Severity).IsEqualTo(DiagnosticSeverity.Warning);
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).IsNotNull();
        await Assert.That(result.GetGeneratedSource(ExtensionHint)).IsNotNull();
    }

    [Test]
    public async Task SGIOC508_OnlyAContainer_NamesTheContainer()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container, Discover(Marked("IMissing")));

        await Assert.That(Message(result)).EndsWith("; App.AppContainer does not generate it because no registration provides 'App.IMissing'");
    }

    [Test]
    [Arguments("IMissing", "")]
    [Arguments("Lazy<IMissing>", "")]
    [Arguments("Func<IMissing>", "")]
    [Arguments("Task<IMissing>", "")]
    [Arguments("Func<int, IMissing>", "")]
    [Arguments("KeyValuePair<string, IMissing>", ", Key = \"a\"")]
    [Arguments("KeyValuePair<string, IMissing>", "")]
    public async Task SGIOC508_OneServiceWithoutACandidate_ReportedForEachOutputWithoutAFallbackProvider(string type, string key)
    {
        await RunAsync(Usings + Foo + Container, Discover(Marked(type, key)));
        await RunAsync(Usings + Foo, Extension, Discover(Marked(type, key)));
        await RunAsync(Usings + Foo + Container, Extension, Discover(Marked(type, key)));
    }

    [Test]
    [Arguments("Lazy<IMissing>", "global::System.Lazy<global::App.IMissing>")]
    [Arguments("Func<IMissing>", "global::System.Func<global::App.IMissing>")]
    [Arguments("Task<IMissing>", "global::System.Threading.Tasks.Task<global::App.IMissing>")]
    public async Task FallbackProvider_WrapperOfAServiceWithoutACandidate_GeneratedAndNotReported(string type, string generated)
    {
        // The wrapper resolves the service from the fallback provider
        GeneratorTestResult result = await RunAsync(Usings + Foo + FallbackContainer, Discover($"typeof({type})"));

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)!).Contains(generated);
    }

    [Test]
    [Arguments("IMissing", "")]
    [Arguments("Func<int, IMissing>", "")]
    [Arguments("KeyValuePair<string, IMissing>", ", Key = \"a\"")]
    public async Task SGIOC508_FallbackProviderAndATypeThatTheContainerDoesNotGenerate_Reported(string type, string key)
    {
        // A fallback provider can have the service, but the attribute changes nothing in the container
        GeneratorTestResult result = await RunAsync(Usings + Foo + FallbackContainer, Discover(Marked(type, key)));

        await Assert.That(result.GetGeneratedSource(ContainerHint)!).DoesNotContain("global::App.IMissing");
    }

    [Test]
    [Arguments("IEnumerable<IMissing>", "")]
    [Arguments("IReadOnlyList<IMissing>", "global::System.Collections.Generic.IReadOnlyList<global::App.IMissing>")]
    [Arguments("IMissing[]", "global::App.IMissing[]")]
    [Arguments("IEnumerable<Lazy<IMissing>>", "")]
    [Arguments("IReadOnlyList<Lazy<IMissing>>", "global::System.Collections.Generic.IReadOnlyList<global::System.Lazy<global::App.IMissing>>")]
    [Arguments("IEnumerable<KeyValuePair<string, IMissing>>", "global::System.Collections.Generic.KeyValuePair<global::System.String, global::App.IMissing>")]
    [Arguments("IReadOnlyDictionary<string, IMissing>", "global::System.Collections.Generic.IReadOnlyDictionary<global::System.String, global::App.IMissing>")]
    public async Task Collection_WithoutACandidate_GeneratedAndNotReported(string type, string registered)
    {
        // An empty collection is a result. MS.DI supplies IEnumerable<X> itself, so the method has no registration for it
        string discover = Discover($"typeof({type})");
        GeneratorTestResult container = await RunAsync(Usings + Foo + Container, discover);
        GeneratorTestResult fallback = await RunAsync(Usings + Foo + FallbackContainer, discover);
        GeneratorTestResult extension = await RunAsync(Usings + Foo, Extension, discover);

        await container.VerifyCompilableAsync();
        await fallback.VerifyCompilableAsync();
        await extension.VerifyCompilableAsync();
        await Assert.That(container.GetGeneratedSource(ContainerHint)!).Contains("global::App.IMissing");
        await Assert.That(fallback.GetGeneratedSource(ContainerHint)!).Contains("global::App.IMissing");
        if(registered.Length > 0)
        {
            await Assert.That(extension.GetGeneratedSource(ExtensionHint)!).Contains(registered);
        }
    }

    [Test]
    [Arguments("IReadOnlyList<IFoo>")]
    [Arguments("IReadOnlyDictionary<string, IFoo>")]
    public async Task SGIOC508_AllKeyedCollectionTypeInTheServiceCollectionExtension_ReportedOnlyWithoutAContainer(string type)
    {
        GeneratorTestResult result = await RunAsync(Usings + KeyedFoo, Extension, Discover(Marked(type, AllKeyed)));

        await Assert.That(Message(result)).EndsWith("; AddApp does not generate it because the service collection extension does not register it for all keyed registrations, which the key of the attribute asks for");

        // A container generates it
        await RunAsync(Usings + KeyedFoo + Container, Extension, Discover($"typeof({type}){AllKeyed}"));

        // Near it: the service collection extension registers IEnumerable<T> for all keyed
        await RunAsync(Usings + KeyedFoo, Extension, Discover($"typeof(IEnumerable<IFoo>){AllKeyed}"));
    }

    [Test]
    public async Task BuiltInService_NotReported_AndItsWrapperOnlyInAServiceCollectionExtension()
    {
        await RunAsync(Usings + Foo + Container, Discover("typeof(IServiceProvider)", "typeof(Lazy<IServiceProvider>)", "typeof(Task<IServiceScopeFactory>)"));
        GeneratorTestResult result = await RunAsync(Usings + Foo, Extension, Discover("typeof(IServiceProvider)", Marked("Lazy<IServiceProvider>")));

        await Assert.That(Message(result)).EndsWith("; AddApp does not generate it because 'System.IServiceProvider' is a built-in service, and the service collection extension registers no wrapper of it");
    }

    [Test]
    public async Task SGIOC508_BuiltInServiceWithAKeyOrAsTheResultOfAFuncWithArguments_Reported()
    {
        // A key makes it an ordinary service, and a Func<A..., T> cannot create a built-in service
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container, Discover(Marked("IServiceProvider", ", Key = \"a\""), Marked("Func<int, IServiceProvider>")));

        await Assert.That(Messages(result)).IsEquivalentTo(
            [
                "IocDiscover asks for 'System.Func<System.Int32, System.IServiceProvider>', but no output of this assembly generates it; App.AppContainer does not generate it because 'System.IServiceProvider' is a built-in service",
                "IocDiscover asks for 'System.IServiceProvider (Key: \"a\")', but no output of this assembly generates it; App.AppContainer does not generate it because no registration provides 'System.IServiceProvider (Key: \"a\")'",
            ]);
    }

    [Test]
    public async Task SGIOC508_PairWithoutAKey_TheReasonNamesTheMissingKey()
    {
        // A registration has a key, but one KeyValuePair is for one key
        GeneratorTestResult container = await RunAsync(Usings + KeyedFoo + Container, Discover(Marked("KeyValuePair<string, IFoo>")));
        GeneratorTestResult extension = await RunAsync(Usings + KeyedFoo, Extension, Discover(Marked("KeyValuePair<string, IFoo>")));

        await Assert.That(Message(container)).EndsWith("; App.AppContainer does not generate it because a KeyValuePair<TKey, T> alone needs the key of one registration, and the attribute has no key");
        await Assert.That(Message(extension)).EndsWith("; AddApp does not generate it because a KeyValuePair<TKey, T> alone needs the key of one registration, and the attribute has no key");

        // Near it: with the key of the registration, each output generates the pair
        await RunAsync(Usings + KeyedFoo + Container, Extension, Discover("typeof(KeyValuePair<string, IFoo>), Key = \"a\""));

        // A skipped declaration without a key cannot supply the pair either: the attribute keeps its warning
        const string Skipped = """
            [{|SGIOC002:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])|}]
            public sealed class Foo : IFoo
            {
                public Foo(int a) { }
                public Foo(string b) { }
            }

            """;
        await RunAsync(Usings + Skipped + Container, Discover(Marked("KeyValuePair<string, IFoo>")));
        await RunAsync(Usings + Skipped, Extension, Discover(Marked("KeyValuePair<string, IFoo>")));
    }

    [Test]
    public async Task SGIOC508_TwoContainers_NamesTheFirstByFullName()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + Foo + """
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class ZContainer;

                [IocContainer(IntegrateServiceProvider = false)]
                public partial class AContainer;

                """,
            Discover(Marked("IMissing")));

        await Assert.That(Message(result)).EndsWith("; App.AContainer does not generate it because no registration provides 'App.IMissing'");
    }

    [Test]
    public async Task SGIOC508_KeyWithoutARegistration_TheMessageHasTheKey()
    {
        // Near it: the same type without a key has a registration
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container, Discover(Marked("IFoo", ", Key = \"typo\""), "typeof(IFoo)"));

        await Assert.That(Message(result)).IsEqualTo(
            "IocDiscover asks for 'App.IFoo (Key: \"typo\")', but no output of this assembly generates it; App.AppContainer does not generate it because no registration provides 'App.IFoo (Key: \"typo\")'");
    }

    [Test]
    public async Task SGIOC508_AllKeyedWithoutAKeyedRegistration_Reported()
    {
        GeneratorTestResult container = await RunAsync(Usings + Foo + Container, Discover(Marked("IFoo", AllKeyed), Marked("Lazy<IFoo>", AllKeyed)));
        GeneratorTestResult extension = await RunAsync(Usings + Foo, Extension, Discover(Marked("IFoo", AllKeyed)));

        await Assert.That(Messages(container)).IsEquivalentTo(
            [
                "IocDiscover asks for 'App.IFoo', but no output of this assembly generates it; App.AppContainer does not generate it because no registration of 'App.IFoo' has a key",
                "IocDiscover asks for 'System.Lazy<App.IFoo>', but no output of this assembly generates it; App.AppContainer does not generate it because no registration of 'App.IFoo' has a key",
            ]);
        await Assert.That(Message(extension)).EndsWith("; AddApp does not generate it because no registration of 'App.IFoo' has a key");

        // Near it: a registration has a key
        await RunAsync(Usings + KeyedFoo + Container, Extension, Discover($"typeof(IFoo){AllKeyed}", $"typeof(Lazy<IFoo>){AllKeyed}"));
    }

    [Test]
    public async Task SGIOC508_KeyThatCanBeEqualOnlyAtRunTime_TheReasonNamesTheRegistrations()
    {
        const string Key = ", KeyType = KeyType.Csharp, Key = nameof(Keys.A)";
        GeneratorTestResult result = await RunAsync(Usings + KeyedFoo + Container, Discover(Marked("IFoo", Key), Marked("Lazy<IFoo>", Key)));

        await Assert.That(Messages(result)).IsEquivalentTo(
            [
                "IocDiscover asks for 'App.IFoo (Key: App.Keys.A)', but no output of this assembly generates it; App.AppContainer does not generate it because no registration of 'App.IFoo (Key: App.Keys.A)' has this key at compile time; at run time it can be equal to the key of these registrations, which the container does not match: App.Foo (Key: \"a\")",
                "IocDiscover asks for 'System.Lazy<App.IFoo> (Key: App.Keys.A)', but no output of this assembly generates it; App.AppContainer does not generate it because no registration of 'App.IFoo (Key: App.Keys.A)' has this key at compile time; at run time it can be equal to the key of these registrations, which the container does not match: App.Foo (Key: \"a\")",
            ]);

        // The service collection extension registers the service, and MS.DI compares the keys at run time
        await RunAsync(Usings + KeyedFoo + Container, Extension, Discover($"typeof(IFoo){Key}", $"typeof(Lazy<IFoo>){Key}"));
    }

    [Test]
    public async Task SGIOC508_TypeThatDoesNotFitTheConstraintOfAnOpenRegistration_ReportedWithSGIOC506()
    {
        await RunAsync(
            Usings + """
                [{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
                public sealed class Repo<T> : IRepo<T> where T : struct;

                """ + Container,
            Discover(Marked("IRepo<string>")));

        // Near it: the type fits, so the attribute closes the open registration
        await RunAsync(
            Usings + """
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
                public sealed class Repo<T> : IRepo<T> where T : struct;

                """ + Container,
            Discover("typeof(IRepo<int>)"));
    }

    [Test]
    public async Task SGIOC508_TaskOfAnOpenRegistrationInTheServiceCollectionExtension_ReportedAlthoughItClosesTheRegistration()
    {
        const string Loader = """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T>
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """;

        // The attribute closes the open registration, but a request for Task<IRepo<int>> gets no result
        GeneratorTestResult task = await RunAsync(Usings + Loader, Extension, Discover(Marked("Task<IRepo<int>>")));
        await Assert.That(Message(task)).EndsWith("; AddApp does not generate it because the service collection extension never registers Task<T>");
        await Assert.That(task.GetGeneratedSource(ExtensionHint)!).Contains("global::App.Repo<global::System.Int32>");

        // Near it: the collection of the tasks is a result
        GeneratorTestResult collection = await RunAsync(Usings + Loader, Extension, Discover("typeof(IEnumerable<Task<IRepo<int>>>)"));
        await collection.VerifyCompilableAsync();
        await Assert.That(collection.GetGeneratedSource(ExtensionHint)!).Contains("global::App.Repo<global::System.Int32>");
    }

    [Test]
    public async Task SGIOC508_FuncWithAnInvalidMapping_Reported()
    {
        GeneratorTestResult result = await RunAsync(
            Usings + Foo + """
                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Bar(IFoo foo);

                """ + Container,
            Extension,
            Discover(Marked("Func<IFoo, Bar>")));

        await Assert.That(Message(result)).IsEqualTo(
            "IocDiscover asks for 'System.Func<App.IFoo, App.Bar>', but no output of this assembly generates it; AddApp does not generate it because 'App.Bar' is Singleton; it must be Transient");
    }

    [Test]
    public async Task SGIOC508_WrapperOfAnAmbiguousService_ReportedOnlyWithoutAServiceCollectionExtension()
    {
        string registrations = Usings + """
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)])]
            public sealed class A : IFoo;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)])]
            public sealed class B : IFoo;

            """ + Container;

        GeneratorTestResult result = await RunAsync(registrations, Discover(Marked("Lazy<IFoo>")));
        await Assert.That(Message(result)).EndsWith("; App.AppContainer does not generate it because 2 registrations provide 'App.IFoo': App.A, App.B");

        // The service collection extension registers the wrapper of each candidate
        await RunAsync(registrations, Extension, Discover("typeof(Lazy<IFoo>)"));
    }

    [Test]
    public async Task SGIOC508_SynchronousRequestOfAnAsynchronousService_Reported()
    {
        string service = Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])]
            public sealed class Foo : IFoo
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """;

        // Near it: Task<IFoo> is the supported request
        GeneratorTestResult result = await RunAsync(service + Container, Extension, Discover(Marked("IFoo"), Marked("Lazy<IFoo>"), "typeof(Lazy<Task<IFoo>>)"));

        foreach(string message in Messages(result))
        {
            await Assert.That(message).Contains("; AddApp does not generate it because 'App.Foo' is initialized asynchronously: ");
        }
    }

    [Test]
    public async Task SGIOC508_TaskAloneInTheServiceCollectionExtension_ReportedOnlyWithoutAContainer()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo, Extension, Discover(Marked("Task<IFoo>")));

        await Assert.That(Message(result)).EndsWith("; AddApp does not generate it because the service collection extension never registers Task<T>");
        await RunAsync(Usings + Foo + Container, Extension, Discover("typeof(Task<IFoo>)"));
    }

    [Test]
    public async Task DictionaryWithADuplicateKey_SGIOC404InAContainer_AndSGIOC508OnlyWithoutAContainer()
    {
        const string Dictionary = "IReadOnlyDictionary<string, IFoo>";

        // The container reports the Error of a dependency site, so the attribute gets no warning
        await RunAsync(
            Usings + Twins + """
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class {|SGIOC404:AppContainer|};

                """,
            Extension,
            Discover($"typeof({Dictionary})"));

        // The method of the service collection extension throws when the user calls it: no Error at compile time
        GeneratorTestResult result = await RunAsync(Usings + Twins, Extension, Discover(Marked(Dictionary)));
        await Assert.That(Message(result)).EndsWith("; AddApp does not generate it because key \"a\" has more than one registration: App.A (Key: \"a\"), App.B (Key: \"a\")");
    }

    [Test]
    public async Task FuncThatCannotResolveAnotherParameter_SGIOC402InAContainer_NoSGIOC508()
    {
        await RunAsync(
            Usings + Foo + """
                [IocRegister(ServiceLifetime.Transient)]
                public sealed class Bar(IFoo foo, int x);

                [IocContainer(IntegrateServiceProvider = false)]
                public partial class {|SGIOC402:AppContainer|};

                """,
            Discover("typeof(Func<IFoo, Bar>)"));
    }

    [Test]
    public async Task TypeOfASkippedDeclaration_NoSGIOC508()
    {
        // SGIOC002: two public constructors
        const string Skipped = """
            [{|SGIOC002:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])|}]
            public sealed class Foo : IFoo
            {
                public Foo(int a) { }
                public Foo(string b) { }
            }

            """;

        // The declaration has its own Error: a demand for its service type causes no other diagnostic
        await RunAsync(Usings + Skipped + Container, Discover("typeof(IFoo)", "typeof(Lazy<IFoo>)"));
        await RunAsync(Usings + Skipped, Extension, Discover("typeof(IFoo)", "typeof(Lazy<IFoo>)"));

        // The same for an invalid implementation type (SGIOC003)
        const string Abstract = """
            [{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])|}]
            public abstract class Foo : IFoo;

            """;
        await RunAsync(Usings + Abstract + Container, Discover("typeof(IFoo)", "typeof(Lazy<IFoo>)"));
        await RunAsync(Usings + Abstract, Extension, Discover("typeof(IFoo)", "typeof(Lazy<IFoo>)"));
    }

    [Test]
    public async Task TypeOfASkippedKeyedDeclarationOrOpenRegistration_NoSGIOC508()
    {
        const string Skipped = """
            [{|SGIOC002:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")|}]
            public sealed class Foo : IFoo
            {
                public Foo(int a) { }
                public Foo(string b) { }
            }

            [{|SGIOC002:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
            public sealed class Repo<T> : IRepo<T>
            {
                public Repo(int a) { }
                public Repo(string b) { }
            }

            """;
        // A dictionary and a collection of pairs without a key ask for each keyed registration
        string discover = Discover(
            $"typeof(IFoo){AllKeyed}",
            $"typeof(Lazy<IFoo>){AllKeyed}",
            "typeof(IReadOnlyDictionary<string, IFoo>)",
            "typeof(IEnumerable<KeyValuePair<string, IFoo>>)",
            "typeof(IRepo<int>)",
            "typeof(Lazy<IRepo<int>>)");

        await RunAsync(Usings + Skipped + Container, discover);
        await RunAsync(Usings + Skipped, Extension, discover);
    }

    [Test]
    public async Task AttributeWithADiagnosticOfItsOwn_NoSGIOC508()
    {
        await RunAsync(Usings + Foo + Container, Discover("{|SGIOC304:typeof(Lazy<Lazy<IMissing>>)|}", "{|SGIOC004:typeof(int)|}"));
    }

    [Test]
    public async Task Module_NotReported()
    {
        // An importer can have a registration for the type
        await RunAsync(
            Usings + Foo + """
                [IocModule]
                public partial class AppModule;

                """ + Container,
            Extension,
            Discover("typeof(IMissing)"));
    }

    [Test]
    public async Task AssemblyWithoutAnOutputView_NotReported()
    {
        await RunAsync(Usings + Foo, Discover("typeof(IMissing)"));
    }

    [Test]
    public async Task OneOutputViewGeneratesTheType_NotReported()
    {
        const string Isolated = """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            public partial class Isolated;

            """;

        // The assembly view has the registration of IFoo, and the ExplicitOnly container does not
        await RunAsync(Usings + Foo + Isolated, Extension, Discover("typeof(Lazy<IFoo>)"));

        // Near it: without the service collection extension, the container is the only output view
        GeneratorTestResult result = await RunAsync(Usings + Foo + Isolated, Discover(Marked("Lazy<IFoo>")));
        await Assert.That(Message(result)).EndsWith("; App.Isolated does not generate it because no registration provides 'App.IFoo'");
    }

    [Test]
    public async Task SGIOC508_TwoAttributesWithTheSameType_EachOneIsReported()
    {
        await RunAsync(Usings + Foo + Container, Discover(Marked("IMissing")), Discover(Marked("IMissing")));
    }

    [Test]
    public async Task DemandOfAnImportedModule_NotReported()
    {
        // The attribute is in the module, so the importer has no location for a warning
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            """
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            [assembly: IocDiscover(typeof(Lib.IAbsent))]

            namespace Lib;

            public interface IAbsent;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Tool;

            [IocModule]
            public partial class LibModule;
            """,
            new GeneratorRunOptions { AssemblyName = "Lib" });

        await RunAsync(Options with { References = [lib.Image] }, Usings + Foo + Container, "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n");
    }

    [Test]
    public async Task SGIOC508_SeverityOptionsAndPragma_SuppressedOrRaised()
    {
        string source = Usings + Foo + Container;
        await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC508"] = ReportDiagnostic.Suppress } }, source, Discover("typeof(IMissing)"));
        GeneratorTestResult raised = await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC508"] = ReportDiagnostic.Error } }, source, Discover(Marked("IMissing")));
        await Assert.That(raised.GetDiagnostic("SGIOC508").Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(raised.GetGeneratedSource(ContainerHint)).IsNotNull();
        await RunAsync(source, """
            #pragma warning disable SGIOC508
            [assembly: SourceGen.Ioc.IocDiscover(typeof(App.IMissing))]
            #pragma warning restore SGIOC508
            """);
    }

    [Test]
    public async Task SGIOC508_Deterministic()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [
                Usings + Foo + Container,
                Discover("typeof(IMissing)", "typeof(Lazy<IFoo>)", "typeof(Func<int, IMissing>)"),
                Extension,
            ],
            Options);
    }
}
