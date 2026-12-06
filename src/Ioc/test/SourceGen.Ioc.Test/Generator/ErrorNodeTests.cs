using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// A dependency on a skipped instance definition (Analysis.Model.spec, "Single service"; Diagnostics.spec,
/// "Consequences"): no other diagnostic, no fallback provider, and the container is generated with an expression that
/// throws in the place of the dependency.
/// </summary>
public class ErrorNodeTests
{
    private const string Services = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IHandler;
        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class SystemClock : IClock;

        // SGIOC002: two public constructors
        [{|SGIOC002:IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IHandler)])|}]
        public sealed class Handler : IHandler
        {
            public Handler(int a) { }
            public Handler(string b) { }
        }

        [{|SGIOC002:IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IHandler)], Key = "a")|}]
        public sealed class KeyedHandler : IHandler
        {
            public KeyedHandler(int a) { }
            public KeyedHandler(string b) { }
        }

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Single(IClock clock, IHandler handler);

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Optional(IHandler? handler = null)
        {
            [IocInject]
            public IHandler Member { get; set; } = null!;
        }

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Many(IEnumerable<IHandler> all, IReadOnlyDictionary<string, IHandler> byKey, [FromKeyedServices("a")] KeyValuePair<string, IHandler> pair);

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Deferred(Lazy<IHandler> lazy, Func<IHandler> func, Func<int, IHandler> create);

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Wrapped(IEnumerable<Lazy<IHandler>> lazies, [FromKeyedServices("a")] IHandler keyed)
        {
            [IocInject]
            public void Init(IHandler handler, IHandler? optional = null) { }
        }

        // A decorator that depends on the error node
        public interface IService;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
        public sealed class Service : IService;

        public sealed class Logging(IService inner, IHandler handler) : IService;

        // Each Func maps one parameter of Target. The other Func and the resolver of Target resolve the error node as usual
        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Target(IHandler handler, IClock clock);

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Funcs(Func<IHandler, Target> byHandler, Func<IClock, Target> byClock);

        """;

    private static async Task<GeneratorTestResult> RunAsync(string source)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(source);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, new() { AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" } });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ErrorNode_EachKindOfDependency_ContainerIsGeneratedAndTheDependencyThrows(bool fallback)
    {
        // With a fallback provider the dependency does not go to it, so there is no SGIOC501
        GeneratorTestResult result = await RunAsync(Services + $$"""
            [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
            public partial class AppContainer
            {
                public partial IHandler Handler { get; }
                public partial IClock Clock { get; }
                public partial IHandler? TryGetHandler();
                public partial IEnumerable<IHandler> Handlers { get; }
                public partial Lazy<IHandler> LazyHandler { get; }
                public partial Target Target { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain("__Fallback().GetService(typeof(global::App.IHandler))");
        await Assert.That(source).DoesNotContain("__Fallback(), typeof(global::App.IHandler)");
        await Assert.That(source).DoesNotContain("only the caller of a Func");
        await Verify(SnapshotHelper.MembersByPrefix(source, ["Handler", "Clock", "TryGetHandler", "Handlers", "LazyHandler", "Target", "__ThrowUnavailable"], "__Create_Single_", "__Create_Optional_", "__Create_Many_", "__Create_Deferred_", "__Create_Wrapped_", "__Create_Funcs_", "__CreateWith_Target_", "__Layer"))
            .UseParameters(fallback);
    }

    [Test]
    public async Task ErrorNode_OtherErrorOfTheContainer_ContainerIsNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(Services + """
            public interface IMissing;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class NeedsMissing(IMissing missing);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
        await Assert.That(result.ReportedDiagnostics.Single(static d => d.Id == "SGIOC402").GetMessage(CultureInfo.InvariantCulture)).Contains("App.NeedsMissing → missing");
    }

    [Test]
    public async Task ErrorNode_Deterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([.. DiagnosticMarkup.Parse(Services + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """).Item1]);
}
