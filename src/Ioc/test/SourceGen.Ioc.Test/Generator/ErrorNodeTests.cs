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

    private const string PartUsings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string PartConsumer = """

        public interface IPart;

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(IPart part, Lazy<IPart> lazy);

        """;

    private static string PartContainer(bool fallback) => $$"""
        [IocContainer(IntegrateServiceProvider = {{(fallback ? "true" : "false")}})]
        public partial class AppContainer;
        """;

    [Test]
    [Arguments("[{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPart)])|}] public abstract class Part : IPart;")]
    [Arguments("[{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPart)])|}] file sealed class Part : IPart;")]
    public async Task InvalidImplementationType_SkippedAsAnErrorNode_DependencyIsNotReportedAgain(string declaration)
    {
        // The skipped instance definition stays as an error node (Diagnostics.spec, "Consequences"): only the marked
        // diagnostic, the container is generated, and the dependency does not go to the fallback provider
        foreach(bool fallback in (bool[])[false, true])
        {
            GeneratorTestResult result = await RunAsync(PartUsings + "namespace App;\n" + PartConsumer + declaration + "\n" + PartContainer(fallback));

            await result.VerifyCompilableAsync();
            string source = result.GetGeneratedSource("AppContainer.g.cs")!;
            await Assert.That(source).Contains("depends on a registration that has an error");
            await Assert.That(source).DoesNotContain("typeof(global::App.IPart)");
        }
    }

    [Test]
    public async Task InvalidImplementationType_OtherErrorsOfTheDeclaration_AreNotReportedAndAnInvalidKeyMatchesEachKey()
    {
        // The declaration has one diagnostic. Its other errors (a value type as service type, a key that is not valid)
        // are not reported, and the unknown key stands for each key
        GeneratorTestResult result = await RunAsync(PartUsings + """
            namespace App;

            public interface IPart;

            [{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPart), typeof(int)], Key = typeof(int))|}]
            public abstract class Part : IPart;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer([FromKeyedServices("x")] IPart part, IPart plain);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task InvalidImplementationType_WithAKey_OnlyThatKeyIsAnErrorNode()
    {
        await RunAsync(PartUsings + """
            namespace App;

            public interface IPart;

            [{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPart)], Key = "a")|}]
            public abstract class Part : IPart;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer([FromKeyedServices("a")] IPart same, [FromKeyedServices("b")] IPart other);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);
    }

    [Test]
    public async Task InvalidImplementationTypeOfABatch_SkippedAsAnErrorNode_TheOtherElementIsRegistered()
    {
        GeneratorTestResult result = await RunAsync(PartUsings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ImplementationTypes = [{|SGIOC003:typeof(App.A)|}, typeof(App.B)], ServiceTypes = [typeof(App.IPart)])]

            namespace App;

            public interface IPart;
            public abstract class A;
            public sealed class B : IPart;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(A a, IPart part);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        // The valid element provides IPart, so only the dependency on A points to the error node
        await Assert.That(source).Contains("__ThrowUnavailable<global::App.A>(");
        await Assert.That(source).DoesNotContain("__ThrowUnavailable<global::App.IPart>(");
        await Assert.That(source).Contains("new global::App.B()");
    }

    [Test]
    public async Task NestedOpenGenericImplementationType_SkippedAsAnErrorNode_DependencyThatMatchesItIsNotReportedAgain()
    {
        // SGIOC005. The error node of an open registration is a pattern: it stands for each type that matches it
        GeneratorTestResult result = await RunAsync(PartUsings + """
            namespace App;

            public interface IBox<T>;

            public class Outer<T>
            {
                [{|SGIOC005:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBox<>)])|}]
                public sealed class Part : IBox<T>;
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IBox<int> box, Outer<string>.Part part);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("depends on a registration that has an error");
    }

    [Test]
    [Arguments("IPart")]
    [Arguments("Make")]
    public async Task InterfaceOrDelegateAsImplementationType_SkippedAsAnErrorNode_DependencyIsNotReportedAgain(string type)
    {
        // The type is not a class (SGIOC003). It is a named type, so it is the instance type of the error node
        GeneratorTestResult result = await RunAsync(
            PartUsings + $"[assembly: IocRegisterFor({{|SGIOC003:typeof(App.{type})|}}, ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IPart)])]\n\nnamespace App;\n\npublic delegate void Make();\n"
            + PartConsumer + PartContainer(fallback: false));

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task ArrayAsImplementationType_HasNoErrorNode_DependencyIsMissing()
    {
        // An array is not a named type: it cannot be the instance type of an instance definition, so no error node
        // exists. A dependency on the array itself is a collection, which is never missing
        await RunAsync(PartUsings + """
            [assembly: IocRegisterFor({|SGIOC003:typeof(App.IPart[])|}, ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IPart)])]

            namespace App;

            public interface IPart;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IPart part, Lazy<IPart> lazy, IPart[] all);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402,SGIOC402:AppContainer|};
            """);
    }

    [Test]
    public async Task ContainerClassAsImplementationType_SkippedAsAnErrorNode_DependencyIsNotReportedAgain()
    {
        // The declaration on the container class has SGIOC003. Each container resolves itself as a built-in service
        // (Analysis.Model.spec, "Built-in services"). The other container finds the error node, also for the service type
        // of the declaration, and reports no missing dependency
        GeneratorTestResult result = await RunAsync(PartUsings + """
            namespace App;

            public interface IApp;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Holder(FirstContainer container, IApp app);

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Many(IEnumerable<FirstContainer> all);

            [{|SGIOC003:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IApp)])|}]
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class FirstContainer : IApp;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class SecondContainer;
            """);

        await result.VerifyCompilableAsync();
        string first = result.GetGeneratedSource("FirstContainer.g.cs")!;
        string second = result.GetGeneratedSource("SecondContainer.g.cs")!;
        await Assert.That(first).Contains("__ThrowUnavailable<global::App.IApp>(");
        await Assert.That(first).DoesNotContain("__ThrowUnavailable<global::App.FirstContainer>(");
        await Assert.That(second).Contains("__ThrowUnavailable<global::App.IApp>(");
        await Assert.That(second).Contains("__ThrowUnavailable<global::App.FirstContainer>(");

        // A collection of the class is not a built-in service: its element is the error node in each container
        await Assert.That(first).Contains("__ThrowUnavailable<global::System.Collections.Generic.IEnumerable<global::App.FirstContainer>>(");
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
