using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Open generic decorators, and the mapping of decorators for each closed definition (Semantics.spec, "Decorators";
/// Analysis.Model.spec, "Decorators"; Diagnostics.spec, SGIOC012 to SGIOC014).
/// </summary>
public class OpenGenericDecoratorTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IRepo<T>;

        """;

    private const string Services = Usings + """
        public interface ILog;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
        public sealed class Log : ILog;

        // Caching is the outermost layer. Its constraint removes it from the chain of IRepo<string>
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Caching<>), typeof(Logging<>), typeof(IntAudit)])]
        public sealed class Repo<T> : IRepo<T>;

        public sealed class Caching<T>(IRepo<T> inner) : IRepo<T> where T : struct;

        public sealed class Logging<T>(ILog log, IRepo<T> inner) : IRepo<T>, IDisposable
        {
            [IocInject]
            public IEnumerable<IComparer<T>>? Comparers { get; init; }

            public void Dispose() { }
        }

        // A closed decorator on an open registration applies only to the closed type that fits its inner parameter
        public sealed class IntAudit(IRepo<int> inner) : IRepo<int>;

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(IRepo<int> numbers, IRepo<string> texts);

        """;

    private const string Container = """
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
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
    public async Task OpenDecorator_Container_ClosesEachDecoratorWithTheTypeArgumentsOfTheChain()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__Chain_", "__CreateChain_", "__Layer"));
    }

    [Test]
    public async Task OpenDecorator_ServiceCollectionExtension_RegistersTheChainOfEachDerivedRegistration()
    {
        GeneratorTestResult result = await RunAsync(Services, Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).Contains("new global::App.Caching<global::System.Int32>(");
        await Assert.That(source).Contains("new global::App.Logging<global::System.String>(");
        await Assert.That(source).Contains("new global::App.IntAudit(");
        await Assert.That(source).DoesNotContain("global::App.Caching<global::System.String>");
    }

    [Test]
    public async Task OpenDecorator_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Services + Container, Extension], Options);

    [Test]
    public async Task OpenDecorator_ConstraintDoesNotFit_TheDecoratorIsNotOnThatChain()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Caching<global::System.Int32>(");
        await Assert.That(source).DoesNotContain("global::App.Caching<global::System.String>");
        await Assert.That(source).Contains("new global::App.Logging<global::System.String>(");
    }

    [Test]
    public async Task ClosedDecorator_OnAnOpenRegistration_AppliesOnlyToTheClosedTypeOfItsInnerParameter()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class IntAudit(IRepo<int> inner) : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(IntAudit)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<int> Numbers { get; }
                public partial IRepo<string> Texts { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        string chains = SnapshotHelper.MembersByPrefix(source, [], "__Chain_");
        await Assert.That(chains).Contains("IRepo<global::System.Int32>");
        await Assert.That(chains).DoesNotContain("IRepo<global::System.String>");
        await Assert.That(source).Contains("new global::App.IntAudit(");
    }

    [Test]
    public async Task OpenDecorator_OnAConcreteRegistration_TakesItsTypeArgumentsFromTheServiceType()
    {
        // One decorator gives two closed decorators: each chain has its own type arguments
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Logging<T>(IRepo<T> inner) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>), typeof(IRepo<string>)], Decorators = [typeof(Logging<>)])]
            public sealed class Both : IRepo<int>, IRepo<string>;

            """ + Container, Extension);

        await result.VerifyCompilableAsync();
        foreach(string file in (string[])["AppContainer.g.cs", "AppServiceCollectionExtensions.g.cs"])
        {
            string source = result.GetGeneratedSource(file)!;
            await Assert.That(source).Contains("new global::App.Logging<global::System.Int32>(");
            await Assert.That(source).Contains("new global::App.Logging<global::System.String>(");
        }
    }

    [Test]
    public async Task OpenDecorator_ConstraintOnAConcreteRegistration_IsCheckedWithoutAnOpenRegistration()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Caching<T>(IRepo<T> inner) : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<string>)], Decorators = [typeof(Caching<>)])]
            public sealed class TextRepo : IRepo<string>;

            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("global::App.Caching<");
    }

    [Test]
    public async Task OpenDecorator_InnerParameterWithANestedPattern_BindsTheTypeParameterInside()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class ListLogging<T>(IRepo<List<T>> inner) : IRepo<List<T>>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(ListLogging<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<List<int>> Lists { get; }
                public partial IRepo<int> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.ListLogging<global::System.Int32>(");
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__Chain_")).DoesNotContain("IRepo<global::System.Int32>");
    }

    [Test]
    public async Task SGIOC012_NoParameterCanBeAServiceTypeOfTheOpenRegistration_Reported()
    {
        // IRepo<int> can never be IRepo<List<T>>
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class IntAudit(IRepo<int> inner) : IRepo<int>;

            [{|SGIOC012:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(IntAudit)])|}]
            public sealed class Repo<T> : IRepo<List<T>>;
            """);

        await Assert.That(Message(result, "SGIOC012")).IsEqualTo("Decorator 'App.IntAudit' has no constructor parameter of any service type of 'App.Repo`1'");
    }

    [Test]
    public async Task SGIOC012_OpenDecoratorWithoutInnerParameter_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Logging<T>(IList<T> items) : IRepo<T>;

            [{|SGIOC012:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Decorators = [typeof(Logging<>)])|}]
            public sealed class IntRepo : IRepo<int>;
            """);

        await Assert.That(Message(result, "SGIOC012")).IsEqualTo("Decorator 'App.Logging<T>' has no constructor parameter of any service type of 'App.IntRepo'");
    }

    [Test]
    public async Task SGIOC013_TwoParametersCanBeTheSameClosedServiceType_Reported()
    {
        // For Repo<int>, both parameters are IRepo<int>
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Both<Q>(IRepo<Q> first, IRepo<int> second) : IRepo<Q>;

            [{|SGIOC013:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Both<>)])|}]
            public sealed class Repo<T> : IRepo<T>;
            """);

        await Assert.That(Message(result, "SGIOC013")).IsEqualTo("Decorator 'App.Both<Q>' has more than one constructor parameter of type 'App.IRepo<Q>'");
    }

    [Test]
    public async Task SGIOC013_TwoParametersThatAreNeverTheSameClosedServiceType_NotReported()
    {
        // IRepo<int> and IRepo<string> are inner parameters of two different closed types
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Two(IRepo<int> numbers, IRepo<string> texts) : IRepo<int>, IRepo<string>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Two)])]
            public sealed class Repo<T> : IRepo<T>;
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
    }

    [Test]
    public async Task SGIOC014_TypeParameterNotInTheInnerParameter_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Converting<TItem, TOther>(IRepo<TItem> inner) : IRepo<TItem>;

            [{|SGIOC014:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Converting<,>)])|}]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            """ + Container);

        await Assert.That(Message(result, "SGIOC014")).IsEqualTo("Type parameter 'TOther' of decorator 'App.Converting<TItem, TOther>' does not appear in its inner parameter");
        // The definition is skipped: the dependency finds the error node and causes no other diagnostic
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC005_DecoratorNestedInAnOpenGeneric_ReportedOnTheElement()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Outer<T>
            {
                public sealed class Logging<U>(IRepo<U> inner) : IRepo<U>;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [{|SGIOC005:typeof(Outer<>.Logging<>)|}])]
            public sealed class Repo<T> : IRepo<T>;
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC306_DependencyOfAnOpenDecoratorGrowsWithoutEnd_ReportedAtTheParameterOfTheDecorator()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Linking<T>(IRepo<T> inner, {|SGIOC306:Lazy<IRepo<List<T>>> next|}) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Linking<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            """ + Container);

        await Assert.That(Message(result, "SGIOC306")).StartsWith("Closing 'App.Repo`1<System.Int32>' requires");
    }

    [Test]
    public async Task SGIOC302_ScopedDependencyOfAnOpenDecoratorOfASingleton_ReportedAtTheParameterOfTheDecorator()
    {
        // The site of a closed decorator is the site of its declaration
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            public sealed class Logging<T>(IRepo<T> inner, {|SGIOC302:Session session|}) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Logging<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("'App.Repo`1<System.Int32>'");
    }

    [Test]
    public async Task SGIOC306_TwoChainsThroughOneSiteOfADecorator_ReportedOneTime()
    {
        // Repo<List<int>> has one more decorator than Repo<List<string>>, so the site has two different indexes
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface ILog;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            public sealed class ListAudit(IRepo<List<int>> inner, ILog log) : IRepo<List<int>>;

            public sealed class Step<T>(IRepo<T> inner, {|SGIOC306:Lazy<IRepo<List<T>>> next|}) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(ListAudit), typeof(Step<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers, IRepo<string> texts);

            """ + Container);

        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC306")).IsEqualTo(1);
    }

    [Test]
    public async Task OpenDecorator_ParameterOfItsOwnTypeParameter_IsAnOrdinaryDependency()
    {
        // T value could be IRepo<Settings> with another T. A parameter whose type is a type parameter is never the inner parameter
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Settings;

            public sealed class Configured<T>(IRepo<T> inner, T value) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<Settings>)], Decorators = [typeof(Configured<>)])]
            public sealed class SettingsRepo : IRepo<Settings>;

            """ + Container, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Configured<global::App.Settings>(");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("new global::App.Configured<global::App.Settings>(");
    }

    [Test]
    public async Task SGIOC012_OnlyParameterIsATypeParameterOfTheDecorator_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Any<T>(T inner);

            [{|SGIOC012:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Decorators = [typeof(Any<>)])|}]
            public sealed class IntRepo : IRepo<int>;
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }
}
