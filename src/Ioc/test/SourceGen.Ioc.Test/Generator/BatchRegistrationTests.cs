using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// <c>IocRegisterBatchAttribute</c> (Annotations.spec, "Batch registration" and "Expansion of service types"): one
/// declaration for each implementation type, with the full <c>ServiceTypes</c>, and SGIOC008.
/// </summary>
public class BatchRegistrationTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private const string Handlers = Usings + """
        [assembly: IocRegisterBatch(
            Lifetime = ServiceLifetime.Singleton,
            ServiceTypes = [typeof(App.IHandler<>), typeof(App.IMarker)],
            ImplementationTypes = [typeof(App.OrderHandler), typeof(App.UserHandler)])]

        namespace App;

        public interface IHandler<T>;
        public interface IMarker;
        public sealed class Order;
        public sealed class User;

        public sealed class OrderHandler : IHandler<Order>, IMarker;
        public sealed class UserHandler : IHandler<User>, IHandler<int>, IMarker;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer
        {
            public partial IHandler<Order> Orders { get; }
            public partial IHandler<User> Users { get; }
            public partial IHandler<int> Numbers { get; }
            public partial IEnumerable<IMarker> Markers { get; }
        }
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        // A partial accessor has no implementation part before the generator runs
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

    [Test]
    public async Task Batch_ServiceTypesAndImplementationTypes_AreCrossJoined()
    {
        GeneratorTestResult result = await RunAsync(Handlers, Extension);

        await result.VerifyCompilableAsync();
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).Contains("AddSingleton<global::App.OrderHandler>(");
        await Assert.That(extension).Contains("AddSingleton<global::App.UserHandler>(");
        await Assert.That(extension).Contains("AddSingleton<global::App.IHandler<global::App.Order>>(");
        await Assert.That(extension).Contains("AddSingleton<global::App.IHandler<global::App.User>>(");
        await Assert.That(extension).Contains("AddSingleton<global::App.IHandler<global::System.Int32>>(");
        await Assert.That(extension.Split("AddSingleton<global::App.IMarker>(").Length - 1).IsEqualTo(2);
        string container = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(container).Contains("new global::App.OrderHandler()");
        await Assert.That(container).Contains("new global::App.UserHandler()");
    }

    [Test]
    public async Task Batch_OpenImplementationType_IsClosedFromADemand()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(
                Lifetime = ServiceLifetime.Scoped,
                ServiceTypes = [typeof(App.IHandler<>)],
                ImplementationTypes = [typeof(App.Handler<>), typeof(App.OrderHandler)])]

            namespace App;

            public interface IHandler<T>;
            public sealed class Order;
            public sealed class Handler<T> : IHandler<T>;
            public sealed class OrderHandler : IHandler<Order>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IHandler<int> Numbers { get; }
                public partial IEnumerable<IHandler<Order>> Orders { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Handler<global::System.Int32>()");
        await Assert.That(source).Contains("new global::App.Handler<global::App.Order>()");
        await Assert.That(source).Contains("new global::App.OrderHandler()");
    }

    [Test]
    public async Task Batch_ServiceTypeIsABaseClass_IsRegistered()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Transient, ServiceTypes = [typeof(App.Base), typeof(App.Derived)], ImplementationTypes = [typeof(App.Derived)])]

            namespace App;

            public class Base;
            public sealed class Derived : Base;
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("AddTransient<global::App.Base>(");
    }

    [Test]
    public async Task Batch_DecoratorsAndTags_ApplyToEachImplementationType()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(
                Lifetime = ServiceLifetime.Singleton,
                ServiceTypes = [typeof(App.IJob)],
                ImplementationTypes = [typeof(App.First), typeof(App.Second)],
                Decorators = [typeof(App.Logging)],
                Tags = ["jobs"])]

            namespace App;

            public interface IJob;
            public sealed class First : IJob;
            public sealed class Second : IJob;
            public sealed class Logging(IJob inner) : IJob;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["jobs"])]
            public partial class JobContainer
            {
                public partial IEnumerable<IJob> Jobs { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("PlainContainer.g.cs")!).DoesNotContain("global::App.First");
        string source = result.GetGeneratedSource("JobContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.First()");
        await Assert.That(source).Contains("new global::App.Second()");
        await Assert.That(source.Split("new global::App.Logging(").Length - 1).IsEqualTo(2);
    }

    [Test]
    [Arguments("IocContainer(IntegrateServiceProvider = false)")]
    [Arguments("IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)")]
    [Arguments("IocModule")]
    public async Task Batch_OnContainerOrModuleClass_IsRegistered(string attribute)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface IJob;
            public sealed class First : IJob;

            [{{attribute}}]
            [IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(IJob)], ImplementationTypes = [typeof(First)])]
            public sealed partial class Host;
            """, Extension);

        // The registrations on an ExplicitOnly container are private to it (Semantics.spec, "Registration scope")
        bool explicitOnly = attribute.Contains("ExplicitOnly", StringComparison.Ordinal);
        string? extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs");
        await Assert.That(extension?.Contains("global::App.First", StringComparison.Ordinal) ?? false).IsEqualTo(!explicitOnly);
        if(attribute != "IocModule")
        {
            await Assert.That(result.GetGeneratedSource("Host.g.cs")!).Contains("new global::App.First()");
        }
    }

    [Test]
    public async Task SGIOC008_ConcreteServiceTypeNotImplemented_ReportedAndOnlyThatImplementationSkipped()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: {|SGIOC008:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [typeof(App.Good), typeof(App.Bad)])|}]

            namespace App;

            public interface IJob;
            public sealed class Good : IJob;
            public sealed class Bad;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(Bad bad, IJob job);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC008")).IsEqualTo("'App.Bad' does not implement 'App.IJob'");
        // The skipped declaration is an error node: the dependent reports no SGIOC402
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("depends on a registration that has an error");
        await Assert.That(source).Contains("new global::App.Good()");
        await Assert.That(source).DoesNotContain("new global::App.Bad()");
    }

    [Test]
    public async Task SGIOC008_UnboundServiceTypeWithoutAResult_ReportedInsteadOfSGIOC004()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: {|SGIOC008:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IHandler<>)], ImplementationTypes = [typeof(App.Good), typeof(App.Bad<>)])|}]

            namespace App;

            public interface IHandler<T>;
            public sealed class Good : IHandler<int>;
            public sealed class Bad<T>;
            """, Extension);

        await Assert.That(Message(result, "SGIOC008")).IsEqualTo("'App.Bad<T>' does not implement 'App.IHandler<>'");
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).Contains("global::App.Good");
    }

    [Test]
    public async Task SGIOC008_EachPairThatDoesNotFit_IsReported()
    {
        // All three are at the attribute: the markup cannot put more than one diagnostic on one span
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob), typeof(App.IOther)], ImplementationTypes = [typeof(App.First), typeof(App.Second)])]

            namespace App;

            public interface IJob;
            public interface IOther;
            public sealed class First : IJob;
            public sealed class Second;
            """);

        string[] messages = [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC008").Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)];
        await Assert.That(string.Join("|", messages)).IsEqualTo("'App.First' does not implement 'App.IOther'|'App.Second' does not implement 'App.IJob'|'App.Second' does not implement 'App.IOther'");
        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(3);
    }

    [Test]
    public async Task SGIOC008_UserDefinedConversionToTheServiceType_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: {|SGIOC008:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.Target)], ImplementationTypes = [typeof(App.First)])|}]

            namespace App;

            public sealed class First;

            public class Target
            {
                public static implicit operator Target(First first) => new();
            }
            """);

        await Assert.That(Message(result, "SGIOC008")).IsEqualTo("'App.First' does not implement 'App.Target'");
    }

    [Test]
    public async Task Batch_ServiceTypeByVarianceOrObject_IsRegistered()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IProducer<object>), typeof(object), typeof(App.First)], ImplementationTypes = [typeof(App.First)])]

            namespace App;

            public interface IProducer<out T>;
            public sealed class First : IProducer<string>;
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("AddSingleton<global::App.IProducer<global::System.Object>>(");
    }

    [Test]
    public async Task SGIOC004_ConcreteServiceTypeWithAnOpenImplementationType_ReportedInsteadOfSGIOC008()
    {
        // The implementation type does implement IMarker, but a demand for IMarker cannot give its type arguments
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IHandler<>), {|SGIOC004:typeof(App.IMarker)|}], ImplementationTypes = [typeof(App.Handler<>), typeof(App.Plain)])]

            namespace App;

            public interface IHandler<T>;
            public interface IMarker;
            public sealed class Handler<T> : IHandler<T>, IMarker;
            public sealed class Plain : IHandler<int>, IMarker;
            """, Extension);

        await Assert.That(Message(result, "SGIOC004")).IsEqualTo("'App.IMarker' cannot be a service type of 'App.Handler<T>': the type arguments cannot come from a closed service type");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("global::App.Plain");
    }

    [Test]
    public async Task SGIOC008_SameImplementationTypeInAValidBatch_SkipsTheWholeInstanceDefinition()
    {
        // An invalid declaration skips the complete instance definition (Diagnostics.spec, "Consequences")
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [typeof(App.First)])]
            [assembly: {|SGIOC008:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(System.IDisposable)], ImplementationTypes = [typeof(App.First)])|}]

            namespace App;

            public interface IJob;
            public sealed class First : IJob;
            """, Extension);

        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).DoesNotContain("global::App.First");
    }

    [Test]
    public async Task SGIOC004_InvalidElementOfServiceTypes_ReportedOnceForAllImplementationTypes()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob), {|SGIOC004:typeof(int)|}], ImplementationTypes = [typeof(App.First), typeof(App.Second)])]

            namespace App;

            public interface IJob;
            public sealed class First : IJob;
            public sealed class Second : IJob;
            """, Extension);

        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(1);
        await Assert.That(Message(result, "SGIOC004")).IsEqualTo("'int' cannot be a service type of 'App.First': it is a value type");
        // Each implementation type has the invalid service type: both declarations are skipped
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).DoesNotContain("global::App.First");
        await Assert.That(source).DoesNotContain("global::App.Second");
    }

    [Test]
    public async Task SGIOC003_InvalidImplementationType_ReportedOnTheElementAndTheOthersAreRegistered()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [{|SGIOC003:typeof(App.IJob)|}, typeof(App.Good)])]

            namespace App;

            public interface IJob;
            public sealed class Good : IJob;
            """, Extension);

        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("global::App.Good");
    }

    [Test]
    public async Task SGIOC025_BatchOnPlainClass_ReportedAndNotRegistered()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IJob;
            public sealed class First : IJob;

            [{|SGIOC025:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(IJob)], ImplementationTypes = [typeof(First)])|}]
            public sealed class Plain;
            """, Extension);

        await Assert.That(Message(result, "SGIOC025")).IsEqualTo("[IocRegisterBatch] on a class has effect only when the class has [IocModule] or [IocContainer]");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).DoesNotContain("App.First");
    }

    [Test]
    public async Task SGIOC027_UndefinedLifetime_ReportedOnTheArgumentAndSkippedAsAnErrorNode()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch({|SGIOC027:Lifetime = (ServiceLifetime)3|}, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [typeof(App.First)])]

            namespace App;

            public interface IJob;
            public sealed class First : IJob;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IJob job);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'3' is not a defined value of ServiceLifetime");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC001_BatchAndRegisterWithDifferentLifetimes_ReportedOnEachAttribute()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: {|SGIOC001:IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [typeof(App.First), typeof(App.Second)])|}]

            namespace App;

            public interface IJob;

            [{|SGIOC001:IocRegister(ServiceLifetime.Scoped)|}]
            public sealed class First : IJob;

            public sealed class Second : IJob;
            """, Extension);

        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).DoesNotContain("global::App.First");
        await Assert.That(source).Contains("global::App.Second");
    }

    [Test]
    public async Task Batch_AndRegisterWithTheSameSettings_MergeIntoOneDefinition()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterBatch(Lifetime = ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IJob)], ImplementationTypes = [typeof(App.First), typeof(App.First)])]

            namespace App;

            public interface IJob;
            public interface IOther;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOther)])]
            public sealed class First : IJob, IOther;
            """, Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source.Split("AddSingleton<global::App.First>(").Length - 1).IsEqualTo(1);
        await Assert.That(source).Contains("AddSingleton<global::App.IJob>(");
        await Assert.That(source).Contains("AddSingleton<global::App.IOther>(");
    }

    [Test]
    public async Task Generator_Batch_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Handlers, Extension], Options);
}
