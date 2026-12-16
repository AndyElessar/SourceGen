using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Open generic implementation types (Semantics.spec, "Open generics"): the expansion of service types
/// (Annotations.spec), and closing with matching and suppression (Analysis.Model.spec, "Closing").
/// </summary>
public class OpenGenericTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Container = """

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    private const string Repos = Usings + """
        namespace App;

        public interface IRepo<T>;
        public interface IValidator<T>;
        public sealed class Order;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
        public sealed class Validator<T> : IValidator<T>;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo<>)])]
        public sealed class Repo<T>(IValidator<T> validator) : IRepo<T>;

        [IocRegister(ServiceLifetime.Scoped)]
        public sealed class Service(IRepo<Order> orders, IRepo<int> numbers);
        """;

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        // A partial accessor has no implementation part before the generator runs
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, new GeneratorRunOptions { AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" } });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    public async Task Container_DependenciesOnClosedTypes_ClosesTheOpenRegistrationsAndTheirDependencies()
    {
        GeneratorTestResult result = await RunAsync(Repos + Container);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Repo<global::App.Order>(");
        await Assert.That(source).Contains("new global::App.Repo<global::System.Int32>(");
        await Assert.That(source).Contains("new global::App.Validator<global::App.Order>(");
        await Assert.That(source).Contains("new global::App.Validator<global::System.Int32>(");
        await Verify(SnapshotHelper.MembersByPrefix(source, [], "__Create_Repo_", "__Create_Service_"));
    }

    [Test]
    public async Task Container_NoDemand_ClosesNothing()
    {
        // SGIOC506 reports the open registration
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [{|SGIOC506:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])|}]
            public sealed class Repo<T> : IRepo<T>;
            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("Repo");
    }

    [Test]
    public async Task Container_PartialAccessor_IsADemand()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<string> Strings { get; }
                public partial IEnumerable<IRepo<int>> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Repo<global::System.String>()");
        await Assert.That(source).Contains("new global::App.Repo<global::System.Int32>()");
    }

    [Test]
    public async Task Container_RegisterForWithTypeofUnbound_Closes()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.Pair<,>), ServiceLifetime.Transient, ServiceTypes = [typeof(App.IPair<,>)])]

            namespace App;

            public interface IPair<TLeft, TRight>;
            public sealed class Pair<TLeft, TRight> : IPair<TRight, TLeft>;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Service(IPair<int, string> pair);
            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Pair<global::System.String, global::System.Int32>()");
    }

    [Test]
    public async Task Container_ConcreteRegistrationOfTheSameClosedType_SuppressesTheDerivedRegistration()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.Repo<int>), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<int>)])]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IEnumerable<IRepo<int>> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source.Split("new global::App.Repo<global::System.Int32>()").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task Container_ConcreteAndDerivedCandidates_ConcreteWinsForASingleServiceAndTheCollectionHasBoth()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)])]
            public sealed class IntRepo : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<int> single, IEnumerable<IRepo<int>> all);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<int> Single { get; }
                public partial IReadOnlyDictionary<string, IRepo<int>> Keyed { get; }
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class KeyedRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "k")]
            public sealed class KeyedIntRepo : IRepo<int>;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        // The collection has the derived registration first, then the concrete registration
        await Assert.That(source).Contains("new global::App.Repo<global::System.Int32>()");
        await Verify(SnapshotHelper.MembersByPrefix(source, ["Single"], "__Create_Service_", "__CreateAll_IRepo_", "__CreateKeyed_"));
    }

    [Test]
    public async Task Container_TwoOpenRegistrationsOfOneService_ReportsAmbiguity()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class First<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Second<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<int> repo);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC401:AppContainer|};
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task Container_NoMatchingPattern_IsAMissingDependency()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            // Only IRepo<List<T>>: IRepo<int> does not match, and variance is not supported
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class ListRepo<T> : IRepo<List<T>>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<List<string>> lists, IRepo<int> numbers);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);

        await Assert.That(Message(result, "SGIOC402")).IsEqualTo("'App.Service → numbers' requires 'App.IRepo<System.Int32>', which is not registered");
    }

    [Test]
    public async Task Container_KeyedOpenRegistration_ClosesOnlyForItsKey()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "a")]
            public sealed class Repo<T>([ServiceKey] string key) : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service([FromKeyedServices("a")] IRepo<int> keyed);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Repo<global::System.Int32>(");
    }

    [Test]
    public async Task Container_TypeParameterAsDependency_UsesTheTypeArgument()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public sealed class Order;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Dep;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder<T>(T item, Lazy<T> lazy, int count = 3);

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Holder<Dep> holder);
            """ + Container);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Holder<global::App.Dep>(");
    }

    [Test]
    public async Task Container_ValueTypeAsTypeArgument_ResolvesTheDependencyAsAValueType()
    {
        // No registration provides int: the fallback provider resolves it (SGIOC501), without the generic GetService<T>()
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Box<T>(T value, T? other = default);

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Box<int> numbers);

            [IocContainer]
            public partial class {|SGIOC501:AppContainer|};
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task Container_ValueTypeAsTypeArgumentOfInjectedMembers_ResolvesEachMemberAsAValueType()
    {
        // The type of each member is the bare type parameter. No registration provides int: the fallback provider
        // resolves it (SGIOC501), without the generic GetService<T>()
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Box<T>
            {
                [IocInject] public required T Value { get; init; }
                [IocInject] public T Assigned { get; set; } = default!;
                [IocInject] public T Kept { get; set; } = Make();
                [IocInject] public void Init(T value, T? other = default) { }
                private static T Make() => default!;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Box<int> numbers);

            [IocContainer]
            public partial class AppContainer;
            """);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id).Distinct()).IsEquivalentTo((string[])["SGIOC501"]);
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Box<global::System.Int32>");
        await Assert.That(source).DoesNotContain("GetService<global::System.Int32>");
    }

    [Test]
    public async Task Container_ExplicitOnly_ClosesOnlyItsOwnOpenRegistrations()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Other<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public partial class AppContainer
            {
                public partial IRepo<int> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(source).DoesNotContain("Other");
    }

    [Test]
    public async Task Container_OpenRegistrationWithTags_FollowsIncludeTags()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Tags = ["a"])]
            public sealed class First<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Tags = ["b"])]
            public sealed class Second<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["b"])]
            public partial class AppContainer
            {
                public partial IRepo<int> Numbers { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Second<global::System.Int32>()");
        await Assert.That(source).DoesNotContain("First");
    }

    [Test]
    public async Task Container_OpenServiceTypeOnAClosedImplementation_RegistersEachClosedForm()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IHandler<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)])]
            public sealed class Both : IHandler<int>, IHandler<string>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IHandler<int> numbers, IHandler<string> strings);
            """ + Container);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task ServiceCollectionExtension_OpenRegistration_RegistersOnlyTheDerivedRegistrations()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Repos, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]"],
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        await result.VerifyCompilableAsync();
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).DoesNotContain("typeof(global::App.IRepo<>)");
        await Verify(source);
    }

    [Test]
    public async Task Dictionary_ConcreteAndDerivedRegistrationsOfOneKey_ConcreteWinsInBothOutputs()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + """
            [assembly: IocServiceCollectionExtensions(Name = "App")]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "a")]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "a")]
            public sealed class IntRepo : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IDictionary<string, IRepo<int>> all, IEnumerable<KeyValuePair<string, IRepo<int>>> pairs);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            parsed,
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        // No SGIOC404: the key has one candidate after the concrete registration wins
        await result.VerifyDiagnosticsAsync(expected);
        await result.VerifyCompilableAsync();
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).DoesNotContain("__ThrowDuplicateKey(\"");
        string dictionary = SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("AppContainer.g.cs")!, [], "__CreateKeyed_");
        // The dictionary has only the concrete registration. The collection of pairs has both
        await Assert.That(dictionary.Split("Dictionary<global::System.String, global::App.IRepo<global::System.Int32>>(1)").Length - 1).IsEqualTo(1);
        await Assert.That(dictionary).Contains("__Get_Repo_");
    }

    [Test]
    public async Task DefiniteCheck_ProblemOfADerivedRegistration_ReportedAtTheParameterOfTheOpenType()
    {
        // Singleton Cache<int> depends on Scoped Context: the site is the parameter of the open type
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Context;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Cache<T>({|SGIOC302:Context context|});

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Service(Cache<int> cache);
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("App.Cache`1<System.Int32>");
    }

    [Test]
    public async Task DefiniteCheck_EdgeToADerivedRegistration_IsNotDefinite()
    {
        // The only candidate of Cache<int> is a derived registration: an importer can add a concrete registration, so the
        // definite check does not report the captive dependency. The full check of a container reports it
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Cache<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Cache<int> cache);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC302:AppContainer|};
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC504_TwoDerivedRegistrationsAndNoConcreteRegistration_Reported()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + """
            [assembly: IocServiceCollectionExtensions(Name = "App")]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class First<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Second<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<string>)])]
            public sealed class StringRepo : IRepo<string>;

            // IRepo<string> has a concrete registration, which wins: no diagnostic
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service({|SGIOC504:IRepo<int> numbers|}, IRepo<string> strings);
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            parsed,
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        await result.VerifyDiagnosticsAsync(expected);
        await result.VerifyCompilableAsync();
        await Assert.That(Message(result, "SGIOC504")).EndsWith("AddApp resolves 'App.Second`1<System.Int32>'");
    }

    [Test]
    [Arguments("typeof(IRepo<int>)", "App.IRepo<int>", "the type arguments cannot come from a closed service type")]
    [Arguments("typeof(IMarker<>)", "App.IMarker<TFirst>", "it does not use type parameter 'TSecond'")]
    [Arguments("typeof(IOther<>)", "App.IOther<>", "the implementation type has no base type or interface of this generic type")]
    public async Task SGIOC004_OpenImplementation_ReportedOnTypeArgument(string serviceType, string name, string reason)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface IRepo<T>;
            public interface IMarker<T>;
            public interface IOther<T>;
            public interface IPair<TFirst, TSecond>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPair<,>), {|SGIOC004:{{serviceType}}|}])]
            public sealed class Bad<TFirst, TSecond> : IPair<TFirst, TSecond>, IMarker<TFirst>, IRepo<int>;

            // The error node: a dependency on a valid service type of the skipped definition is not a missing dependency
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IPair<int, string> pair);
            """ + Container);

        await Assert.That(Message(result, "SGIOC004")).IsEqualTo($"'{name}' cannot be a service type of 'App.Bad<TFirst, TSecond>': {reason}");
    }

    [Test]
    public async Task SGIOC005_TypeNestedInAnOpenGeneric_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor({|SGIOC005:typeof(App.Outer<>.Inner<>)|}, ServiceLifetime.Singleton)]

            namespace App;

            public class Outer<T>
            {
                public sealed class Inner<U>;

                [{|SGIOC005:IocRegister(ServiceLifetime.Singleton)|}]
                public sealed class Plain;
            }

            public class Holder
            {
                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Nested<T>;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Holder.Nested<int> nested);
            """ + Container);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))).Contains("'App.Outer<>.Inner<>' is nested in an open generic type").And.Contains("'App.Outer<T>.Plain' is nested in an open generic type");
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC027_OpenImplementationWithUndefinedLifetime_Reported()
    {
        await RunAsync(Usings + """
            namespace App;

            [IocRegister({|SGIOC027:(ServiceLifetime)7|})]
            public sealed class Repo<T>;
            """);
    }

    [Test]
    public async Task Generator_OpenGenerics_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Repos, Usings + "namespace App;" + Container, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]"],
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });
}
