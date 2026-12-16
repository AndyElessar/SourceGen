using System.Globalization;
using Microsoft.CodeAnalysis;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC507: an output view has a candidate for a resolve call, but no output generates the requested type
/// (Analysis.Model.spec, "Resolve call that no output generates"; ADR IocRewrite/0038).
/// </summary>
public class ResolveCallWithoutOutputTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IFoo;
        public interface IBar;
        public interface IMissing;
        public interface IRepo<T>;

        """;

    private const string Foo = """
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])]
        public sealed class Foo : IFoo;

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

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

    /// <summary>A class with one method that has the statement.</summary>
    private static string Calls(string statement) => $$"""
        public static class Calls
        {
            public static void Run(IServiceProvider sp)
            {
                {{statement}}
            }
        }

        """;

    private static string Message(GeneratorTestResult result) => result.GetDiagnostic("SGIOC507").GetMessage(CultureInfo.InvariantCulture);

    [Test]
    public async Task SGIOC507_InvalidCombinationOfWrapperTypes_ReportedWithTheServiceCollectionExtensionFirst()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>();"), Extension);

        await Assert.That(Message(result)).IsEqualTo("'System.Lazy<System.Lazy<App.IFoo>>' is resolved in code, but no output of this assembly generates it; AddApp does not generate it because it is not a supported combination of wrapper types");
        await Assert.That(result.GetDiagnostic("SGIOC507").Severity).IsEqualTo(DiagnosticSeverity.Warning);
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC507_InvalidCombinationWithoutARegistration_NotReported()
    {
        await RunAsync(Usings + Container + Calls("sp.GetService<Lazy<Lazy<IMissing>>>();"), Extension);
    }

    [Test]
    public async Task SGIOC507_InvalidCombinationThatAnOpenRegistrationMatches_Reported()
    {
        // The open registration is a candidate when its constraints fit
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T> where T : struct;

            """ + Container + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IRepo<int>>>|}>(); sp.GetService<Lazy<Lazy<IRepo<string>>>>(); sp.GetService<IRepo<long>>();"));
    }

    [Test]
    public async Task SGIOC507_KeyedCall_NamesTheKey()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class Foo : IFoo;

            """ + Container + Calls("sp.GetKeyedService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>(\"a\"); sp.GetKeyedService<Lazy<Lazy<IFoo>>>(\"b\");"));

        await Assert.That(Message(result)).StartsWith("'System.Lazy<System.Lazy<App.IFoo>> (Key: \"a\")' is resolved in code, but no output of this assembly generates it; App.AppContainer does not generate it");
    }

    [Test]
    public async Task SGIOC507_DictionaryWithADuplicateKey_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class A : IFoo;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class B : IFoo;

            """ + Container + Calls("sp.GetService<{|SGIOC507:IReadOnlyDictionary<string, IFoo>|}>();"), Extension);

        await Assert.That(Message(result)).EndsWith("AddApp does not generate it because key \"a\" has more than one registration: App.A (Key: \"a\"), App.B (Key: \"a\")");
    }

    [Test]
    public async Task SGIOC507_FuncThatCannotResolveAnotherParameter_Reported()
    {
        // The container reports the missing dependencies of Bar itself
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Bar(int x, IMissing missing);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402,SGIOC402:AppContainer|};

            """ + Calls("sp.GetService<{|SGIOC507:Func<int, Bar>|}>();"));

        await Assert.That(Message(result)).EndsWith("App.AppContainer does not generate it because 'App.Bar → missing' requires 'App.IMissing', which is not registered");
    }

    [Test]
    public async Task SGIOC507_FuncThatCannotResolveAnotherParameterAndAServiceCollectionExtension_NotReported()
    {
        // The service collection extension generates it: MS.DI resolves the other parameter at run time
        await RunAsync(
            Usings + """
                [IocRegister(ServiceLifetime.Transient)]
                public sealed class Bar(int x, IMissing missing);

                [IocContainer(IntegrateServiceProvider = false)]
                public partial class {|SGIOC402,SGIOC402:AppContainer|};

                """ + Calls("sp.GetService<Func<int, Bar>>();"),
            Extension);
    }

    [Test]
    public async Task SGIOC507_FuncWithAnInvalidMapping_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Bar(IFoo foo);

            """ + Container + Calls("sp.GetService<{|SGIOC507:Func<IFoo, Bar>|}>(); sp.GetService<{|SGIOC507:Func<string, Foo>|}>();"), Extension);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray()).IsEquivalentTo(
            [
                "'System.Func<App.IFoo, App.Bar>' is resolved in code, but no output of this assembly generates it; AddApp does not generate it because 'App.Bar' is Singleton; it must be Transient",
                "'System.Func<System.String, App.Foo>' is resolved in code, but no output of this assembly generates it; AddApp does not generate it because 'App.Foo' is Singleton; it must be Transient",
            ]);
    }

    [Test]
    [Arguments("Func<int, IFoo>", "'App.IFoo' is ambiguous: App.A, App.B")]
    [Arguments("Lazy<IFoo>", "2 registrations provide 'App.IFoo': App.A, App.B")]
    public async Task SGIOC507_WrapperOfAnAmbiguousService_ReportedOnlyWithoutAServiceCollectionExtension(string requested, string reason)
    {
        string registrations = Usings + """
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)])]
            public sealed class A(int x) : IFoo;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IFoo)])]
            public sealed class B(int x) : IFoo;

            [IocContainer]
            public partial class {|SGIOC501,SGIOC501:AppContainer|};

            """;

        GeneratorTestResult result = await RunAsync(registrations + Calls($"sp.GetService<{{|SGIOC507:{requested}|}}>();"));
        await Assert.That(Message(result)).EndsWith($"App.AppContainer does not generate it because {reason}");

        // The service collection extension registers the wrapper of each candidate
        await RunAsync(registrations + Calls($"sp.GetService<{requested}>();"), Extension);
    }

    [Test]
    public async Task SGIOC507_SynchronousWrapperOfAnAsynchronousService_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])]
            public sealed class Foo : IFoo
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """ + Container + Calls("sp.GetService<{|SGIOC507:Lazy<IFoo>|}>(); sp.GetService<Lazy<Task<IFoo>>>();"), Extension);

        await Assert.That(Message(result)).EndsWith("; AddApp does not generate it because 'App.Foo' is initialized asynchronously: it has an asynchronous injection method");
    }

    [Test]
    public async Task SGIOC507_ServiceOrPairOfAnAsynchronousService_ReportedWithAServiceCollectionExtension()
    {
        // The service collection extension does not register S of an asynchronous service, and a pair has only the synchronous candidates
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class Foo : IFoo
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """ + Container + Calls("sp.GetKeyedService<{|SGIOC507:IFoo|}>(\"a\"); sp.GetKeyedService<{|SGIOC507:KeyValuePair<string, IFoo>|}>(\"a\"); sp.GetKeyedService<Task<IFoo>>(\"a\");"), Extension);

        await Assert.That(result.ReportedDiagnostics.All(static d => d.GetMessage(CultureInfo.InvariantCulture).EndsWith("AddApp does not generate it because 'App.Foo (Key: \"a\")' is initialized asynchronously: it has an asynchronous injection method", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task SGIOC507_TaskOfAServiceWithOnlyAServiceCollectionExtension_Reported()
    {
        // A documented difference: the service collection extension never registers Task<T>. A container generates it
        GeneratorTestResult result = await RunAsync(Usings + Foo + Calls("sp.GetService<{|SGIOC507:Task<IFoo>|}>();"), Extension);
        await Assert.That(Message(result)).EndsWith("AddApp does not generate it because the service collection extension never registers Task<T>");

        await RunAsync(Usings + Foo + Container + Calls("sp.GetService<Task<IFoo>>();"), Extension);
    }

    [Test]
    public async Task SGIOC507_CollectionOfAnAsynchronousService_ReportedOnlyWithoutAServiceCollectionExtension()
    {
        string registrations = Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class Foo : IFoo
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """ + Container;

        GeneratorTestResult result = await RunAsync(registrations + Calls("sp.GetKeyedServices<{|SGIOC507:IFoo|}>(\"a\"); sp.GetService<{|SGIOC507:IReadOnlyDictionary<string, IFoo>|}>();"));
        await Assert.That(result.ReportedDiagnostics.All(static d => d.GetMessage(CultureInfo.InvariantCulture).EndsWith("App.AppContainer does not generate it because 'App.Foo (Key: \"a\")' is initialized asynchronously: it has an asynchronous injection method", StringComparison.Ordinal))).IsTrue();

        // The service collection extension generates them with the synchronous candidates
        await RunAsync(registrations + Calls("sp.GetKeyedServices<IFoo>(\"a\"); sp.GetService<IReadOnlyDictionary<string, IFoo>>();"), Extension);
    }

    [Test]
    public async Task SGIOC507_AllKeyedCollectionWithOnlyAServiceCollectionExtension_Reported()
    {
        // The service collection extension registers a dictionary of all keys without a key, and another collection type not
        // at all. It registers an IEnumerable<T> that MS.DI does not collect with AnyKey
        string registrations = Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class Foo : IFoo;

            """;

        GeneratorTestResult result = await RunAsync(
            registrations + Calls("sp.GetKeyedService<{|SGIOC507:IReadOnlyDictionary<string, IFoo>|}>(KeyedService.AnyKey); sp.GetKeyedService<{|SGIOC507:IReadOnlyList<IFoo>|}>(KeyedService.AnyKey); sp.GetKeyedService<{|SGIOC507:IReadOnlyList<KeyValuePair<string, IFoo>>|}>(KeyedService.AnyKey); sp.GetKeyedServices<IFoo>(KeyedService.AnyKey); sp.GetKeyedServices<KeyValuePair<string, IFoo>>(KeyedService.AnyKey); sp.GetKeyedServices<Task<IFoo>>(KeyedService.AnyKey);"),
            Extension);
        await Assert.That(result.ReportedDiagnostics.All(static d => d.GetMessage(CultureInfo.InvariantCulture).EndsWith("AddApp does not generate it because the service collection extension does not register it for all keyed registrations, which the key of the call asks for", StringComparison.Ordinal))).IsTrue();

        // A container generates them
        await RunAsync(registrations + Container + Calls("sp.GetKeyedService<IReadOnlyDictionary<string, IFoo>>(KeyedService.AnyKey); sp.GetKeyedService<IReadOnlyList<IFoo>>(KeyedService.AnyKey);"), Extension);
    }

    [Test]
    public async Task SGIOC507_AllKeyedCallThatOneKeyGenerates_NotReported()
    {
        // The container generates Lazy<IFoo> for the key "a" and not for the key "b"
        string source = Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "a")]
            public sealed class Foo : IFoo;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)], Key = "b")]
            public sealed class AsyncFoo : IFoo
            {
                [IocInject]
                public Task InitAsync() => Task.CompletedTask;
            }

            """ + Container + Calls("sp.GetKeyedService<Lazy<IFoo>>(KeyedService.AnyKey);");

        await RunAsync(source);
        await RunAsync(source, Extension);
    }

    [Test]
    public async Task SGIOC507_PartThatCannotBeNamedAndAnOpenRegistration_Reported()
    {
        // The call is not a demand, so no demand closes Repo<> either (SGIOC506)
        GeneratorTestResult result = await RunAsync(Usings + """
            [{|SGIOC506:IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)])|}]
            public sealed class Repo<T> : IRepo<T>;

            """ + Container + """
            public static class Calls
            {
                private sealed class Hidden;

                public static void Run(IServiceProvider sp) => sp.GetService<{|SGIOC507:Func<Hidden, IRepo<int>>|}>();
            }
            """);

        await Assert.That(Message(result)).EndsWith("App.AppContainer does not generate it because the generated code cannot name 'App.Calls.Hidden'");
    }

    [Test]
    public async Task SGIOC507_PartOutsideTheCoreThatTheGeneratedCodeCannotName_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container + """
            public static class Calls
            {
                private sealed class Hidden;

                public static void Run(IServiceProvider sp) => sp.GetService<{|SGIOC507:Func<Hidden, IFoo>|}>();
            }
            """);

        await Assert.That(Message(result)).EndsWith("App.AppContainer does not generate it because the generated code cannot name 'App.Calls.Hidden'");
    }

    [Test]
    public async Task SGIOC507_OrdinaryCasesWithoutARegistration_NotReported()
    {
        await RunAsync(Usings + Container + Calls("""
            sp.GetService<Lazy<IMissing>>();
            sp.GetService<Func<int, IMissing>>();
            sp.GetService<IReadOnlyDictionary<string, IMissing>>();
            """), Extension);
    }

    [Test]
    public async Task SGIOC507_GeneratedCalls_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + Container + Calls("""
            sp.GetService<IFoo>();
            sp.GetService<Lazy<IFoo>>();
            sp.GetServices<IFoo>();
            sp.GetService<Func<IFoo>>();
            """), Extension);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC507_ContainersInTheOrderOfTheirFullNames()
    {
        GeneratorTestResult result = await RunAsync(Usings + Foo + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class ZContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AContainer;

            """ + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>();"));

        await Assert.That(Message(result)).Contains("; App.AContainer does not generate it because ");
    }

    [Test]
    public async Task SGIOC507_ExplicitOnlyContainer_ReportedWithItsOwnRegistrations()
    {
        // The assembly scope has no registration of IFoo. The ExplicitOnly container has one, and the calls of the assembly are its demands
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Foo : IFoo;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Foo), ServiceLifetime.Singleton, ServiceTypes = [typeof(IFoo)])]
            public partial class PrivateContainer;

            """ + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>();"), Extension);

        await Assert.That(Message(result)).Contains("; App.PrivateContainer does not generate it because ");
    }

    [Test]
    public async Task SGIOC507_TwoCallsWithTheSameType_ReportedForEach()
    {
        await RunAsync(Usings + Foo + Container + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>(); sp.GetService(typeof({|SGIOC507:Lazy<Lazy<IFoo>>|}));"));
    }

    [Test]
    public async Task SGIOC507_Module_NotReported()
    {
        await RunAsync(Usings + Foo + Container + Calls("sp.GetService<Lazy<Lazy<IFoo>>>();") + """
            [IocModule]
            public partial class AppModule;
            """);
    }

    [Test]
    public async Task SGIOC507_NoOutputView_NotReported()
    {
        await RunAsync(Usings + Foo + Calls("sp.GetService<Lazy<Lazy<IFoo>>>();"), "[assembly: {|SGIOC108:SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"123\")|}]\n");
    }

    [Test]
    public async Task SGIOC507_IocDiscover_KeepsItsOwnError()
    {
        // IocDiscoverAttribute is an explicit setting: SGIOC304, and no SGIOC507
        await RunAsync(Usings + Foo + Container, "[assembly: SourceGen.Ioc.IocDiscover({|SGIOC304:typeof(System.Lazy<System.Lazy<App.IFoo>>)|})]\n");
    }

    [Test]
    public async Task SGIOC507_SeverityOptionsAndPragma_SuppressedOrRaised()
    {
        string source = Usings + Foo + Container;
        await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC507"] = ReportDiagnostic.Suppress } }, source + Calls("sp.GetService<Lazy<Lazy<IFoo>>>();"));
        GeneratorTestResult raised = await RunAsync(Options with { DiagnosticOptions = new Dictionary<string, ReportDiagnostic> { ["SGIOC507"] = ReportDiagnostic.Error } }, source + Calls("sp.GetService<{|SGIOC507:Lazy<Lazy<IFoo>>|}>();"));
        await Assert.That(raised.GetDiagnostic("SGIOC507").Severity).IsEqualTo(DiagnosticSeverity.Error);
        await RunAsync(source + Calls("""
            #pragma warning disable SGIOC507
                    sp.GetService<Lazy<Lazy<IFoo>>>();
            #pragma warning restore SGIOC507
            """));
    }

    [Test]
    public async Task SGIOC507_Deterministic()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [
                Usings + Foo + Container + Calls("sp.GetService<Lazy<Lazy<IFoo>>>(); sp.GetService<Func<string, Foo>>();"),
                "namespace App; public static class More { public static void Run(System.IServiceProvider sp) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<System.Lazy<System.Lazy<IFoo>>>(sp); }",
                Extension,
            ],
            Options);
    }
}
