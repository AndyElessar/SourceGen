using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Generic factory methods (Annotations.spec, "Service types of a factory"; Analysis.Model.spec, "Identity", "Ordering",
/// "Closing" and "Check of generic constraints"; Semantics.spec, "Open generics").
/// </summary>
public class GenericFactoryTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IRepo<T>;
        public sealed class Repo<T> : IRepo<T>;

        """;

    private const string Services = Usings + """
        public interface IClock;
        public interface IHandler<TRequest, TResponse>;
        public sealed class Handler<TRequest, TResponse> : IHandler<TRequest, TResponse>;
        public interface IValidator<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class SystemClock : IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
        public sealed class Validator<T> : IValidator<T>;

        public static class Factories
        {
            // The service type is IHandler<T2, T1>: a dependency on IHandler<int, string> calls Create<string, int>
            [IocFactory(ServiceLifetime.Singleton)]
            public static IHandler<T2, T1> Create<T1, T2>(IClock clock, IValidator<T2> validator) => new Handler<T2, T1>();

            [IocFactory(ServiceLifetime.Transient, Key = "k")]
            public static IRepo<T> CreateRepo<T>([ServiceKey] string key) => new Repo<T>();
        }

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer(
            IHandler<int, string> first,
            IHandler<long, string> second,
            [FromKeyedServices("k")] IRepo<int> repo);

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
    public async Task GenericFactory_Container_CallsTheMethodWithTheTypeArgumentsOfEachClosedType()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__Create_Factories_", "__Get_Factories_", "__Get_Consumer_"));
    }

    [Test]
    public async Task GenericFactory_ServiceCollectionExtension_RegistersEachClosedType()
    {
        GeneratorTestResult result = await RunAsync(Services, Extension);

        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs"));
    }

    [Test]
    public async Task GenericFactory_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Services + Container, Extension], Options);

    [Test]
    public async Task GenericFactory_TwoClosedTypes_AreTwoInstanceDefinitions()
    {
        GeneratorTestResult result = await RunAsync(Services + Container);

        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Factories.Create<global::System.String, global::System.Int32>(");
        await Assert.That(source).Contains("global::App.Factories.Create<global::System.String, global::System.Int64>(");
        await Assert.That(source).Contains("new global::App.Validator<global::System.Int64>()");
    }

    [Test]
    public async Task GenericFactory_NamedWithIocFactoryFor_IsRead()
    {
        GeneratorTestResult result = await RunAsync(Usings.Replace("namespace App;", "[assembly: IocFactoryFor(nameof(App.Factories.Create), ServiceLifetime.Singleton)]\n\nnamespace App;", StringComparison.Ordinal) + """
            public static class Factories
            {
                public static IRepo<T> Create<T>() => new Repo<T>();
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<int> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("global::App.Factories.Create<global::System.Int32>(");
    }

    [Test]
    public async Task GenericFactory_NamedWithIocFactoryForOnAnExplicitOnlyContainer_BelongsOnlyToThatContainer()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                public static IRepo<T> Create<T>() => new Repo<T>();
            }

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocFactoryFor(nameof(Factories.Create), ServiceLifetime.Singleton)]
            public partial class OnlyContainer
            {
                public partial IRepo<int> Numbers { get; }
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("OnlyContainer.g.cs")!).Contains("global::App.Factories.Create<global::System.Int32>(");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("Factories");
    }

    [Test]
    [Arguments("T[]", "", "SGIOC006")]
    [Arguments("Lazy<T>", "", "SGIOC006")]
    [Arguments("T?", " where T : struct", "SGIOC004")]
    public async Task GenericFactory_ReturnTypeThatCannotBeAServiceType_ReportedAndSkipped(string returnType, string constraint, string id)
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Usings + $$"""
            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static {{returnType}} Create<T>(){{constraint}} => default!;
            }
            """], Options);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id).Single()).IsEqualTo(id);
        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task GenericFactory_Constraints_DecideTheCandidate()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> CreateValue<T>() where T : struct => new Repo<T>();

                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> CreateReference<T>() where T : class => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers, IRepo<string> texts);

            """ + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Factories.CreateValue<global::System.Int32>(");
        await Assert.That(source).Contains("global::App.Factories.CreateReference<global::System.String>(");
        await Assert.That(source).DoesNotContain("CreateValue<global::System.String>");
        await Assert.That(source).DoesNotContain("CreateReference<global::System.Int32>");
    }

    [Test]
    public async Task GenericFactory_ConcreteFactoryOfTheSameServiceType_DoesNotSuppressTheDerivedRegistration()
    {
        // The concrete registration wins for one service. The collection has both
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>() => new Repo<T>();

                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<int> CreateNumbers() => new Repo<int>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> one, IEnumerable<IRepo<int>> all);

            """ + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Factories.Create<global::System.Int32>(");
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__Create_Consumer_")).Contains("c.__Get_Factories_CreateNumbers_");
        await Assert.That(SnapshotHelper.MembersByPrefix(source, [], "__CreateAll_IRepo_")).Contains("__Get_Factories_Create_");
    }

    [Test]
    public async Task SGIOC009_GenericFactoryWithServiceTypes_TheReturnTypeIsAnErrorNode()
    {
        // The dependency on IRepo<int> finds the error node: no other diagnostic
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton, {|SGIOC009:ServiceTypes = [typeof(IRepo<int>)]|})]
                public static IRepo<T> Create<T>() => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            """ + Container);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC004_ReturnTypeDoesNotUseATypeParameter_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [{|SGIOC004:IocFactory(ServiceLifetime.Singleton)|}]
                public static IRepo<T> Create<T, TOther>() => new Repo<T>();

                [{|SGIOC004:IocFactory(ServiceLifetime.Singleton)|}]
                public static T CreateAny<T>() where T : class, new() => new T();
            }
            """);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))).Contains(static m => m.EndsWith("it does not use type parameter 'TOther'", StringComparison.Ordinal));
        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC026_GenericFactoryInAnOpenGenericType_ReportedAndSkipped()
    {
        // The type parameters of the type and of the method would have the same index
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IPair<TFirst, TSecond>;

            public static class Factories<T>
            {
                [{|SGIOC026:IocFactory(ServiceLifetime.Singleton)|}]
                public static IPair<T, U> Create<U>() => null!;
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IPair<int, string>? Pair { get; }
            }
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC027_UndefinedLifetimeOfAGenericFactory_Reported()
    {
        await RunAsync(Usings + """
            public static class Factories
            {
                [IocFactory({|SGIOC027:(ServiceLifetime)9|})]
                public static IRepo<T> Create<T>() => new Repo<T>();
            }
            """);
    }

    [Test]
    public async Task SGIOC023_ServiceKeyParameterOfAGenericFactoryWithoutKey_Reported()
    {
        await RunAsync(Usings + """
            public static class Factories
            {
                [{|SGIOC023:IocFactory(ServiceLifetime.Singleton)|}]
                public static IRepo<T> Create<T>([ServiceKey] string key) => new Repo<T>();
            }
            """);
    }

    [Test]
    public async Task SGIOC306_ParameterOfAGenericFactoryGrowsWithoutEnd_ReportedAtTheParameter()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>({|SGIOC306:Lazy<IRepo<List<T>>> next|}) => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            """ + Container);

        await Assert.That(Message(result, "SGIOC306")).StartsWith("Closing 'App.Factories.Create`1<System.Int32>(");
    }

    [Test]
    public async Task SGIOC302_ScopedParameterOfASingletonGenericFactory_ReportedAtTheParameter()
    {
        // The sites of a derived registration are the sites of its open registration
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>({|SGIOC302:Session session|}) => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("'App.Factories.Create`1<System.Int32>(App.Session)'");
    }

    [Test]
    public async Task GenericFactory_OverloadsThatDifferOnlyInTheRefKind_EachHasItsOwnConstraints()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Options;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>(in Options options) where T : struct => new Repo<T>();

                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>(Options options) where T : class => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers, IRepo<string> texts);

            """ + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Factories.Create<global::System.String>(");
        await Assert.That(source).Contains("global::App.Factories.Create<global::System.Int32>(");
    }

    [Test]
    public async Task GenericFactory_ConstraintOnAnotherTypeParameterOrOnTheContainingType_DecidesTheCandidate()
    {
        GeneratorTestResult result = await RunAsync(Usings.Replace("namespace App;", "[assembly: IocFactoryFor(nameof(App.Closed<int>.Create), ServiceLifetime.Singleton)]\n\nnamespace App;", StringComparison.Ordinal) + """
            public interface IPair<TFirst, TSecond>;
            public sealed class Pair<TFirst, TSecond> : IPair<TFirst, TSecond>;
            public interface ITriple<TFirst, TSecond>;
            public sealed class Triple<TFirst, TSecond> : ITriple<TFirst, TSecond>;

            public static class Closed<T>
            {
                // The constraint names the type argument of the containing type
                public static ITriple<T, U> Create<U>() where U : IEquatable<T> => new Triple<T, U>();
            }

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IPair<T, U> CreatePair<T, U>() where T : IEnumerable<U> => new Pair<T, U>();
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial ITriple<int, int> Same { get; }
                public partial ITriple<int, string>? Other { get; }
                public partial IPair<List<int>, int> Numbers { get; }
                public partial IPair<List<int>, string>? Texts { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Closed<global::System.Int32>.Create<global::System.Int32>(");
        await Assert.That(source).DoesNotContain("Create<global::System.String>(");
        await Assert.That(source).Contains("CreatePair<global::System.Collections.Generic.List<global::System.Int32>, global::System.Int32>(");
        await Assert.That(source).DoesNotContain("CreatePair<global::System.Collections.Generic.List<global::System.Int32>, global::System.String>(");
    }

    [Test]
    public async Task SGIOC401_GenericFactoryAndOpenImplementationOfTheSameServiceType_Ambiguous()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class OtherRepo<T> : IRepo<T>;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IRepo<T> Create<T>() => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC401:AppContainer|};
            """);

        await Assert.That(Message(result, "SGIOC401")).Contains("App.Factories.Create`1<System.Int32>(), App.OtherRepo`1<System.Int32>");
    }

    [Test]
    public async Task SGIOC026_GenericFactoryInAnOpenGenericType_ARequiredDependencyFindsTheErrorNode()
    {
        // The dependency on the return type causes no other diagnostic
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IPair<TFirst, TSecond>;

            public static class Factories<T>
            {
                [{|SGIOC026:IocFactory(ServiceLifetime.Singleton)|}]
                public static IPair<T, U> Create<U>() => null!;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IPair<int, string> pair);

            """ + Container);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC026_FactoryInAnOpenGenericType_ARequiredDependencyFindsTheErrorNode()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public static class Factories<T>
            {
                [{|SGIOC026:IocFactory(ServiceLifetime.Singleton)|}]
                public static IRepo<T> Create() => new Repo<T>();
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IRepo<int> numbers);

            """ + Container);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }
}
