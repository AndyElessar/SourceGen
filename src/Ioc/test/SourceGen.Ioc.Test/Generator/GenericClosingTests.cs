using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The check of generic constraints and the detection of infinitely recursive generics during closing
/// (Analysis.Model.spec, "Check of generic constraints" and "Infinitely recursive generics").
/// </summary>
public class GenericClosingTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private static readonly GeneratorRunOptions Options = new() { AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" } };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    [Arguments("class", "string", true)]
    [Arguments("class", "int", false)]
    [Arguments("class?", "string", true)]
    [Arguments("struct", "int", true)]
    [Arguments("struct", "int?", false)]
    [Arguments("struct", "string", false)]
    [Arguments("unmanaged", "int", true)]
    [Arguments("unmanaged", "int?", false)]
    [Arguments("unmanaged", "Managed", false)]
    [Arguments("notnull", "string", true)]
    [Arguments("new()", "Plain", true)]
    [Arguments("new()", "int", true)]
    [Arguments("new()", "NoConstructor", false)]
    [Arguments("new()", "Abstract", false)]
    [Arguments("new()", "Required", false)]
    [Arguments("new()", "DerivedRequired", false)]
    [Arguments("new()", "RequiredSet", true)]
    [Arguments("IEntity", "Order", true)]
    [Arguments("IEntity", "string", false)]
    [Arguments("IEntity", "Item", true)]
    [Arguments("IEntity", "Item?", false)]
    [Arguments("Plain", "DerivedPlain", true)]
    [Arguments("Plain", "Order", false)]
    [Arguments("IEnumerable<object>", "List<string>", true)]
    [Arguments("IEnumerable<object>", "List<int>", false)]
    [Arguments("class, IEntity, new()", "Order", true)]
    [Arguments("class, IEntity, new()", "Item", false)]
    [Arguments("Outer<T>.Inner", "Leaf", true)]
    [Arguments("Outer<T>.Inner", "OtherLeaf", false)]
    [Arguments("Outer<T>.Gen<T>", "GenLeaf", true)]
    [Arguments("Outer<T>.Gen<T[]>", "GenLeaf", false)]
    [Arguments("Outer<int>.Gen<T>", "IntGenLeaf", true)]
    [Arguments("Outer<int>.Gen<T>", "GenLeaf", false)]
    [Arguments("Holder.Gen<T>", "HolderLeaf", true)]
    public async Task Constraint_OnTheTypeParameter_DecidesWhetherTheOpenRegistrationIsACandidate(string constraint, string argument, bool fits)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface IRepo<T>;
            public interface IEntity;
            public class Plain;
            public class DerivedPlain : Plain;
            public sealed class Order : IEntity;
            public struct Item : IEntity;
            public struct Managed { public string Name; }
            public sealed class NoConstructor { private NoConstructor() { } }
            public abstract class Abstract;
            public class Required { public required string Name { get; set; } }
            public sealed class DerivedRequired : Required;
            public class Outer<T> { public class Inner; public class Gen<U>; }
            public sealed class Leaf : Outer<Leaf>.Inner;
            public sealed class OtherLeaf : Outer<int>.Inner;
            public sealed class GenLeaf : Outer<GenLeaf>.Gen<GenLeaf>;
            public sealed class IntGenLeaf : Outer<int>.Gen<IntGenLeaf>;
            public class Holder { public class Gen<U>; }
            public sealed class HolderLeaf : Holder.Gen<HolderLeaf>;
            public sealed class RequiredSet { [SetsRequiredMembers] public RequiredSet() { Name = ""; } public required string Name { get; set; } }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T> where T : {{constraint}};

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                // Optional: without a candidate the accessor returns null, and no diagnostic is reported
                public partial IRepo<{{argument}}>? Value { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!.Contains("new global::App.Repo<", StringComparison.Ordinal)).IsEqualTo(fits);
    }

    [Test]
    public async Task Constraint_OnAnotherTypeParameter_UsesTheSubstitutedType()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IPair<TLeft, TRight>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPair<,>)])]
            public sealed class Pair<TLeft, TRight> : IPair<TLeft, TRight> where TLeft : TRight;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPair<,>)])]
            public sealed class Lists<TLeft, TRight> : IPair<TLeft, TRight> where TLeft : IEnumerable<TRight>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IPair<string, object> Fits { get; }
                public partial IPair<object, string>? DoesNotFit { get; }
                public partial IPair<List<string>, string> Elements { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Pair<global::System.String, global::System.Object>()");
        await Assert.That(source).DoesNotContain("new global::App.Pair<global::System.Object, global::System.String>()");
        await Assert.That(source).Contains("new global::App.Lists<global::System.Collections.Generic.List<global::System.String>, global::System.String>()");
    }

    [Test]
    public async Task Constraint_NullableValueTypeAgainstObject_Fits()
    {
        // The compiler accepts Pair<int?, object> for "where TLeft : TRight", with a nullable warning in the code of the user
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IPair<TLeft, TRight>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPair<,>)])]
            public sealed class Pair<TLeft, TRight> : IPair<TLeft, TRight> where TLeft : TRight;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IPair<int?, object>? NullableToObject { get; }
                public partial IPair<int?, IComparable>? NullableToInterface { get; }
            }
            """);

        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Pair<global::System.Nullable<global::System.Int32>, global::System.Object>()");
        await Assert.That(source).DoesNotContain("global::System.IComparable>()");
    }

    [Test]
    public async Task Constraint_TwoOpenRegistrationsWithDisjointConstraints_NoAmbiguityInBothOutputs()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + """
            [assembly: IocServiceCollectionExtensions(Name = "App")]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class ValueRepo<T> : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class ReferenceRepo<T> : IRepo<T> where T : class;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<int> numbers, IRepo<string> strings);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            parsed,
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        await result.VerifyDiagnosticsAsync(expected);
        await result.VerifyCompilableAsync();
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).Contains("new global::App.ValueRepo<global::System.Int32>()");
        await Assert.That(extension).Contains("new global::App.ReferenceRepo<global::System.String>()");
        await Assert.That(extension).DoesNotContain("ValueRepo<global::System.String>");
        await Assert.That(extension).DoesNotContain("ReferenceRepo<global::System.Int32>");
    }

    [Test]
    public async Task Constraint_NoCandidateFits_IsAMissingDependencyAndNotAnErrorOfItsOwn()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<string> strings);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:AppContainer|};
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task Constraint_UnrelatedEdit_DoesNotRunTheAnalysisAgain()
    {
        // Closing runs again, because it reads the compilation. Its result is the same, so the analysis stays cached
        string source = Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class Repo<T> : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<int> numbers);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """;
        GeneratorTestResult first = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([source, "namespace Other; public class Unrelated;"], new() { TrackSteps = true });

        GeneratorTestResult second = IncrementalTestHelper.RunAgainWithEdit(first, 1, "namespace Other; public class Unrelated { public int Value; }");

        await Assert.That(first.GetGeneratedSource("AppContainer.g.cs")).IsNotNull();
        await IncrementalTestHelper.VerifyNotRunAgainAsync(second, TrackingNames.Analysis);
        await Assert.That(IncrementalTestHelper.FindForbiddenValues(first, TrackingNames.Views, TrackingNames.Analysis)).IsEmpty();
    }

    [Test]
    public async Task SGIOC306_TypeArgumentsGrowWithoutEnd_ReportedAtTheDependencySite()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class Node<T>({|SGIOC306:Node<List<T>> next|});

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC306")).IsEqualTo(
            "Closing 'App.Node`1<System.Int32>' requires 'App.Node`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Int32>>>', which nests type arguments without end; "
            + "to end it, register a factory or an instance for 'App.Node<System.Collections.Generic.List<System.Collections.Generic.List<System.Int32>>>'");
        // The definite check reports it, so the full check does not repeat it. The container is still not generated
        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    private const string Chain = Usings + """
        namespace App;

        public interface INode<T>;

        // Finite at run time: the next node is created only when the Lazy is read. The closed types have no end
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
        public class Node<T>(Lazy<INode<List<T>>> next) : INode<T>;

        [IocRegister(ServiceLifetime.Transient)]
        public class Service(INode<int> node);

        public sealed class End : INode<List<List<int>>>;

        """;

    private const string ChainContainer = """

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer
        {
            public partial IEnumerable<INode<List<List<int>>>> Ends { get; }
        }
        """;

    [Test]
    [Arguments("public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }")]
    [Arguments("public static class Ends { [IocInstance] public static readonly INode<List<List<int>>> Value = new End(); }")]
    [Arguments("[IocContainer(IntegrateServiceProvider = false)] [IocRegisterFor(typeof(End), ServiceLifetime.Singleton, ServiceTypes = [typeof(INode<List<List<int>>>)])] public partial class Other;")]
    public async Task Recursion_ConcreteRegistrationProvidesTheTypeThatWouldBeReported_EndsTheChain(string provider)
    {
        GeneratorTestResult result = await RunAsync(Chain + provider + ChainContainer, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Node<global::System.Int32>(");
        await Assert.That(source).Contains("new global::App.Node<global::System.Collections.Generic.List<global::System.Int32>>(");
        // The derived registration that would be reported is not produced: the collection has only the concrete registration
        await Assert.That(source).DoesNotContain("global::App.Node<global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::System.Int32>>>");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!)
            .DoesNotContain("global::App.Node<global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::System.Int32>>>");
    }

    [Test]
    public async Task Recursion_ConcreteRegistrationAtAnEarlierLevelOfTheChain_EndsTheChainThere()
    {
        // The demand for INode<List<int>> has a concrete registration, so the infinitely recursive open registration
        // derives nothing for it: the chain ends at the first level that has a provider
        GeneratorTestResult result = await RunAsync(Chain + """
            public sealed class Early : INode<List<int>>;
            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<int>> Create() => new Early(); }
            """ + ChainContainer.Replace("public partial IEnumerable<INode<List<List<int>>>> Ends { get; }", "public partial IEnumerable<INode<List<int>>> Ends { get; }", StringComparison.Ordinal));

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Node<global::System.Int32>(");
        await Assert.That(source).DoesNotContain("global::App.Node<global::System.Collections.Generic.List<");
    }

    [Test]
    [Arguments("public class Other(INode<List<List<int>>> end);")]
    [Arguments("public class Other(IEnumerable<INode<List<List<int>>>> ends, Lazy<INode<List<List<int>>>> lazy);")]
    public async Task Recursion_AnotherDependencySiteAsksForTheEndOfTheChain_TakesTheConcreteRegistration(string other)
    {
        // The rule looks at each demand alone: another dependency site that asks for the same service type also takes
        // the concrete registration
        GeneratorTestResult result = await RunAsync(Chain + $$"""
            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }

            [IocRegister(ServiceLifetime.Transient)]
            {{other}}
            """ + ChainContainer);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!)
            .DoesNotContain("global::App.Node<global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::System.Int32>>>");
    }

    [Test]
    [Arguments("[assembly: IocDiscover(typeof(App.Node<List<List<int>>>))]")]
    [Arguments("")]
    public async Task SGIOC306_DemandForAServiceTypeWithoutAProvider_ClosesAsUsualAndTheChainFromItIsReported(string discover)
    {
        // The factory provides INode<List<List<int>>>. The class Node<List<List<int>>> has no provider, so a demand for
        // it closes the open registration as usual, and the chain from it has no end
        bool direct = discover.Length == 0;
        GeneratorTestResult result = await RunAsync(Usings + discover + Chain[Usings.Length..].Replace("Lazy<INode<List<T>>> next", "{|SGIOC306:Lazy<INode<List<T>>> next|}", StringComparison.Ordinal) + $$"""
            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }

            {{(direct ? "[IocRegister(ServiceLifetime.Transient)] public class Direct(Node<List<List<int>>> node);" : string.Empty)}}
            """);

        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(1);
    }

    [Test]
    public async Task SGIOC306_ProviderWithATagThatAContainerDoesNotInclude_ReportedOnThatContainerOnly()
    {
        // The assembly view does not filter by tags, so the provider counts there. The view of the container has only
        // the registrations that its IncludeTags keep
        GeneratorTestResult result = await RunAsync(Chain + """
            public static class Ends { [IocFactory(ServiceLifetime.Singleton, Tags = ["end"])] public static INode<List<List<int>>> Create() => new End(); }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC306:AppContainer|};
            """, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
    }

    [Test]
    public async Task Recursion_KeyedChainAndAProviderWithTheSameKey_EndsTheChain()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)], Key = "k")]
            public class Node<T>([FromKeyedServices("k")] Lazy<INode<List<T>>> next) : INode<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service([FromKeyedServices("k")] INode<int> node);

            public sealed class End : INode<List<List<int>>>;
            public static class Ends { [IocFactory(ServiceLifetime.Singleton, Key = "k")] public static INode<List<List<int>>> Create() => new End(); }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Node<global::System.Collections.Generic.List<global::System.Int32>>(");
    }

    [Test]
    public async Task Recursion_TwoChainsOfOneOpenRegistration_EachEndsAtItsOwnProvider()
    {
        GeneratorTestResult result = await RunAsync(Chain + """
            public sealed class TextEnd : INode<List<string>>;

            public static class Ends
            {
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Numbers() => new End();
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<string>> Texts() => new TextEnd();
            }

            [IocRegister(ServiceLifetime.Transient)]
            public class TextService(INode<string> node);
            """ + ChainContainer);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Node<global::System.String>(");
        await Assert.That(source).DoesNotContain("global::App.Node<global::System.Collections.Generic.List<global::System.String>>");
    }

    [Test]
    public async Task Recursion_ProviderOfAnotherClosedFormOfTheSameOpenRegistration_WinsThereToo()
    {
        // The rule belongs to the open registration: each closed form of it starts a chain without end, so a concrete
        // registration wins for each of them
        GeneratorTestResult result = await RunAsync(Chain + """
            public sealed class Whole : INode<int>;

            [IocContainer(IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Whole), ServiceLifetime.Singleton, ServiceTypes = [typeof(INode<int>)])]
            public partial class AppContainer
            {
                public partial IEnumerable<INode<int>> All { get; }
            }

            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<long>>> Create() => null!; }

            [IocRegister(ServiceLifetime.Transient)]
            public class LongService(INode<long> node);
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain("new global::App.Node<global::System.Int32>(");
        await Assert.That(source).Contains("new global::App.Node<global::System.Int64>(");
    }

    [Test]
    [Arguments("RootA", "RootB")]
    [Arguments("RootB", "RootA")]
    public async Task Recursion_ProvidersAtTwoLevelsAndASecondWayIntoTheChain_TheResultDoesNotDependOnTheNames(string first, string second)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            public class Node<T>(Lazy<INode<List<T>>> next) : INode<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Mid<T>(INode<List<T>> node);

            [IocRegister(ServiceLifetime.Transient)]
            public class {{first}}(INode<int> node);

            [IocRegister(ServiceLifetime.Transient)]
            public class {{second}}(Mid<int> mid);

            public static class Ends
            {
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<int>> One() => null!;
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<List<int>>>> Three() => null!;
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.Node<global::System.Int32>(");
        await Assert.That(source).DoesNotContain("new global::App.Node<global::System.Collections.Generic.List<");
    }

    [Test]
    public async Task Recursion_ExplicitOnlyContainer_UsesTheRegistrationsThatAreOnIt()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface INode<T>;
            public class Node<T>(Lazy<INode<List<T>>> next) : INode<T>;
            public sealed class End : INode<List<List<int>>>;
            public static class Ends { public static INode<List<List<int>>> Create() => new End(); }

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Node<>), ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            [IocFactoryFor(nameof(Ends.Create), ServiceLifetime.Singleton)]
            public partial class Isolated
            {
                public partial INode<int> First { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("Isolated.g.cs")!).Contains("new global::App.Node<global::System.Collections.Generic.List<global::System.Int32>>(");
    }

    [Test]
    public async Task Generator_ChainWithAnEnd_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Chain + "public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }" + ChainContainer, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]"],
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" }, AllowedInputErrors = Options.AllowedInputErrors });

    [Test]
    public async Task Recursion_ChainThroughTwoOpenRegistrationsAndAProviderForTheSecond_EndsTheChain()
    {
        // A<int> → B<int[]> → A<List<int[]>> → B<List<int[]>[]>: both open registrations are on the recursive part
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IB<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class A<T>(Lazy<IB<T[]>> b);

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IB<>)])]
            public class B<T>(Lazy<A<List<T>>> a) : IB<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(A<int> a);

            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static IB<List<int[]>[]> Create() => null!; }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.B<global::System.Int32[]>(");
        await Assert.That(source).DoesNotContain("new global::App.B<global::System.Collections.Generic.List<global::System.Int32[]>[]>(");
    }

    [Test]
    public async Task SGIOC306_PartialAccessorForAServiceTypeWithoutAProvider_Reported()
    {
        // The accessor asks for a deeper level than the factory provides: that demand closes as usual
        // Only the container has the accessor, so its full check reports, on the container class
        GeneratorTestResult result = await RunAsync(Chain + """
            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC306:AppContainer|}
            {
                public partial INode<List<List<List<int>>>> Deeper { get; }
            }
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task Recursion_DemandForTheClassOfALevelThatHasAnEnd_ProducesTheDerivedRegistrationAsASecondCandidate()
    {
        // Node<List<List<int>>>, the class, has no concrete registration, so the demand for it closes as usual. Its
        // chain ends at the factory of the next level. The collection of INode<List<List<int>>> then has both
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(App.Node<List<List<int>>>))]" + Chain[Usings.Length..] + """
            public static class Ends
            {
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Two() => new End();
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<List<int>>>> Three() => null!;
            }
            """ + ChainContainer);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!)
            .Contains("new global::App.Node<global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::System.Int32>>>(");
    }

    [Test]
    [Arguments("IReadOnlyDictionary<string, INode<List<T>>>", "IReadOnlyDictionary<string, INode<int>>", "k", true)]
    [Arguments("IEnumerable<KeyValuePair<string, INode<List<T>>>>", "IEnumerable<KeyValuePair<string, INode<int>>>", "k", true)]
    [Arguments("IReadOnlyDictionary<string, INode<List<T>>>", "IReadOnlyDictionary<string, INode<int>>", "j", false)]
    [Arguments("IEnumerable<KeyValuePair<string, INode<List<T>>>>", "IEnumerable<KeyValuePair<string, INode<int>>>", "j", false)]
    public async Task Recursion_AllKeyedDemands_AProviderWithTheKeyOfTheOpenRegistrationEndsTheChain(string next, string first, string providerKey, bool ends)
    {
        // A dictionary or a collection of KeyValuePair asks for all keyed registrations. The provider must have the
        // key of the open registration
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)], Key = "k")]
            public class Node<T>({{(ends ? next + " next" : "{|SGIOC306:" + next + " next|}")}}) : INode<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service({{first}} nodes);

            public static class Ends { [IocFactory(ServiceLifetime.Singleton, Key = "{{providerKey}}")] public static INode<List<List<int>>> Create() => null!; }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        if(ends)
        {
            await result.VerifyCompilableAsync();
            await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("new global::App.Node<global::System.Collections.Generic.List<global::System.Collections.Generic.List<");
        }
        else
        {
            await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Recursion_TypeArgumentDeeperThanTheLimit_AConcreteRegistrationEndsItToo(bool provider)
    {
        // The limit on the depth is a second barrier (32 levels): a dependency on a deeper closed form is SGIOC306
        // without a growth on the chain. A concrete registration for the requested service type ends it the same way
        string deep = "int";
        for(int i = 0; i < 33; i++)
        {
            deep = $"List<{deep}>";
        }

        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            public class Node<T> : INode<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service({{(provider ? $"INode<{deep}> node" : $"{{|SGIOC306:INode<{deep}> node|}}")}});

            {{(provider ? $"public static class Ends {{ [IocFactory(ServiceLifetime.Singleton)] public static INode<{deep}> Create() => null!; }}" : string.Empty)}}

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        if(provider)
        {
            await result.VerifyCompilableAsync();
            await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("new global::App.Node<");
        }
        else
        {
            await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
        }
    }

    [Test]
    [Arguments("IMidA<T> a, IMidB<T> b", "MidA", "MidB")]
    [Arguments("IMidB<T> b, IMidA<T> a", "MidB", "MidA")]
    public async Task Recursion_CycleWithTwoParallelPaths_OnlyTheOpenRegistrationsOnTheChainThatWasFoundAreRecursive(string parameters, string onTheChain, string other)
    {
        // A known limit (ADR IocRewrite/0028): Node goes back to itself through MidA and through MidB. The chain that
        // closing finds goes through the first parameter, so only that open registration is infinitely recursive. For
        // the other one, the concrete registration and the derived registration are both candidates, as usual
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            namespace App;

            public interface INode<T>;
            public interface IMidA<T>;
            public interface IMidB<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            public class Node<T>({{parameters}}) : INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IMidA<>)])]
            public class MidA<T>(Lazy<INode<List<T>>> next) : IMidA<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IMidB<>)])]
            public class MidB<T>(Lazy<INode<List<T>>> next) : IMidB<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(INode<int> node);

            public static class Ends
            {
                [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Node() => null!;
                [IocFactory(ServiceLifetime.Singleton)] public static IMidA<List<int>> A() => null!;
                [IocFactory(ServiceLifetime.Singleton)] public static IMidB<List<int>> B() => null!;
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IEnumerable<IMidA<List<int>>> As { get; }
                public partial IEnumerable<IMidB<List<int>>> Bs { get; }
            }
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain($"new global::App.{onTheChain}<global::System.Collections.Generic.List<global::System.Int32>>(");
        await Assert.That(source).Contains($"new global::App.{other}<global::System.Collections.Generic.List<global::System.Int32>>(");
    }

    [Test]
    public async Task SGIOC306_NoConcreteRegistrationOnTheChain_ReportedWithTheHint()
    {
        GeneratorTestResult result = await RunAsync(Chain.Replace("Lazy<INode<List<T>>> next", "{|SGIOC306:Lazy<INode<List<T>>> next|}", StringComparison.Ordinal));

        await Assert.That(Message(result, "SGIOC306")).EndsWith("to end it, register a factory or an instance for 'App.INode<System.Collections.Generic.List<System.Collections.Generic.List<System.Int32>>>'");
    }

    [Test]
    public async Task SGIOC306_ProviderWithAnotherKey_StillReported()
    {
        GeneratorTestResult result = await RunAsync(Chain.Replace("Lazy<INode<List<T>>> next", "{|SGIOC306:Lazy<INode<List<T>>> next|}", StringComparison.Ordinal) + """
            public static class Ends { [IocFactory(ServiceLifetime.Singleton, Key = "k")] public static INode<List<List<int>>> Create() => new End(); }
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC306_AnotherServiceTypeOfTheEndOfTheChainWithoutAProvider_ReportedAtItsSite()
    {
        // INode<List<List<int>>> has a provider, so the chain ends at Node<List<List<int>>>. The second parameter asks
        // for the class itself, which no concrete registration provides: each demand is checked for its own service type
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface INode<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
            public class Node<T>(Lazy<INode<List<T>>> next, {|SGIOC306:Lazy<Node<List<T>>> direct|}) : INode<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(INode<int> node);

            public sealed class End : INode<List<List<int>>>;
            public static class Ends { [IocFactory(ServiceLifetime.Singleton)] public static INode<List<List<int>>> Create() => new End(); }
            """);

        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(1);
        await Assert.That(Message(result, "SGIOC306")).EndsWith("register a factory or an instance for 'App.Node<System.Collections.Generic.List<System.Collections.Generic.List<System.Int32>>>'");
    }

    [Test]
    public async Task Recursion_ProviderWithTags_EndsTheChainInTheAssemblyViewAndInAContainerThatIncludesTheTag()
    {
        GeneratorTestResult result = await RunAsync(Chain + """
            public static class Ends { [IocFactory(ServiceLifetime.Singleton, Tags = ["end"])] public static INode<List<List<int>>> Create() => new End(); }

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["end"])]
            public partial class AppContainer;
            """, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC306_ServiceCollectionExtension_ReportedOnceAndNotGenerated()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + """
            [assembly: IocServiceCollectionExtensions(Name = "App")]

            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class Node<T>({|SGIOC306:Node<List<T>> next|});

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            parsed,
            new GeneratorRunOptions { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } });

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC306_TwoOpenRegistrationsThatGrowInTurn_Reported()
    {
        // A<int> → B<int[]> → A<List<int[]>> → B<List<int[]>[]> → A<List<List<int[]>[]>>: the argument of A grew two times
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class A<T>(B<T[]> b);

            [IocRegister(ServiceLifetime.Transient)]
            public class B<T>({|SGIOC306:A<List<T>> a|});

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(A<int> a);
            """);

        await Assert.That(Message(result, "SGIOC306")).StartsWith("Closing 'App.A`1<System.Int32>' requires 'App.A`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Int32[]>[]>>'");
    }

    [Test]
    public async Task SGIOC306_ConcreteRegistrationAtTheTypeThatWouldBeReported_SuppressesItAndTheChainFromItIsReported()
    {
        // Node<int> → Node<List<int>> → Node<List<List<int>>>: the third one is suppressed, so it is not reported. The
        // concrete registration has the same dependency, and the chain from it grows two times again
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            [assembly: IocRegisterFor(typeof(App.Node<>), ServiceLifetime.Transient)]
            [assembly: IocRegisterFor(typeof(App.Node<List<List<int>>>), ServiceLifetime.Transient)]

            namespace App;

            public class Node<T>(Node<List<T>> next);

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);
            """);

        string[] messages = [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC306").Select(static d => d.GetMessage(CultureInfo.InvariantCulture))];
        await Assert.That(messages.Length).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("Closing 'App.Node`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Int32>>>>' requires ");
    }

    [Test]
    public async Task SGIOC306_ConcreteRegistrationOfTheDeeperType_StillReported()
    {
        // The concrete registration Node<List<int>> suppresses the derived registration of the same type. It has the
        // same dependency, and the chain from it grows two times
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            [assembly: IocRegisterFor(typeof(App.Node<>), ServiceLifetime.Transient)]
            [assembly: IocRegisterFor(typeof(App.Node<List<int>>), ServiceLifetime.Transient)]

            namespace App;

            public class Node<T>(Node<List<T>> next);

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);
            """);

        string[] messages = [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC306").Select(static d => d.GetMessage(CultureInfo.InvariantCulture))];
        await Assert.That(messages.Length).IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("Closing 'App.Node`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Int32>>>' requires ");
    }

    [Test]
    public async Task SGIOC306_ExplicitOnlyContainer_ReportedOnTheContainer()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public class Node<T>(Lazy<Node<T[]>> next);

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Node<>), ServiceLifetime.Transient)]
            public partial class {|SGIOC306:AppContainer|}
            {
                public partial Node<string> Root { get; }
            }
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task SGIOC306_TwoGrowingDependencies_ReportedOnceForEachDependencySite()
    {
        // Four chains of two steps reach the two dependency sites. Each site has one report, and closing does not go deeper
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class Node<T>(Node<List<T>> first, Node<T[]> second);

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);
            """);

        await Assert.That(result.ReportedDiagnostics.All(static d => d.Id == "SGIOC306")).IsTrue();
        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC306")).IsEqualTo(2);
    }

    [Test]
    public async Task SGIOC306_NearerRegistrationWithASmallerUnrelatedArgument_DoesNotHideTheGrowth()
    {
        // X<int,int> → X<List<int>,int> → X<int,List<int>> → X<List<List<int>>,int>: the nearest X has int at the first
        // position, but the two growths are in the registrations before it. The token stops a closing that does not end
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation = SourceGeneratorTestHelper.CreateCompilation([Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class X<A, B>(X<B, A> x, X<List<B>, A> y);

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(X<int, int> root);
            """]);
        Microsoft.CodeAnalysis.GeneratorDriver driver = SourceGeneratorTestHelper.CreateDriver(new IocSourceGenerator(), new GeneratorRunOptions());
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic> diagnostics, timeout.Token);

        SourceGeneratorTestHelper.ThrowIfGeneratorFailed(driver);
        await Assert.That(diagnostics.Select(static d => d.Id)).Contains("SGIOC306");
    }

    [Test]
    public async Task Decorator_DependencyOfAClosedDecorator_ClosesAnOpenRegistrationWithItsConstraints()
    {
        // The dependencies of a decorator are demands too. The constraints decide the candidate as for any other demand
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IService;
            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class ValueRepo<T> : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class ReferenceRepo<T> : IRepo<T> where T : class;

            public sealed class Logging(IService inner, IRepo<int> numbers, IRepo<string> strings) : IService;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)])]
            public sealed class Service : IService;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::App.ValueRepo<global::System.Int32>()");
        await Assert.That(source).Contains("new global::App.ReferenceRepo<global::System.String>()");
    }

    [Test]
    public async Task Decorator_ClosedDecoratorOnAnOpenRegistration_AppliesToNoServiceTypePattern()
    {
        // The inner parameter IRepo<int> is not equal to the pattern IRepo<T>: SGIOC012, and the definition is skipped
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            public sealed class IntLogging(IRepo<int> inner) : IRepo<int>;

            [{|SGIOC012:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(IntLogging)])|}]
            public sealed class Repo<T> : IRepo<T>;
            """);

        await Assert.That(result.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task Decorator_OpenGenericDecorator_DeclarationIsStillSkippedWithoutADiagnostic()
    {
        // A temporary limit until open generic decorators exist: the declaration gives no definition and no diagnostic
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            public sealed class Logging<T>(IRepo<T> inner) : IRepo<T> where T : struct;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Logging<>)])]
            public sealed class Repo<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial IRepo<int>? Numbers { get; }
            }
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).DoesNotContain("new global::App.Repo<");
    }

    [Test]
    public async Task SGIOC306_SeveralChainsThroughOneSite_TheReportDoesNotDependOnTheOrderOfTheFiles()
    {
        // Three chains go through each dependency site. The report comes from the first chain of the worklist: the
        // dependencies of the concrete registrations in their ordering (Alpha before Zeta), then the other demands
        string[] sources =
        [
            Usings + "namespace App; [IocRegister(ServiceLifetime.Transient)] public class Node<T>(Node<List<T>> first, Node<T[]> second);",
            Usings + "namespace App; [IocRegister(ServiceLifetime.Transient)] public class Zeta(Node<int> node);",
            Usings + "namespace App; [IocRegister(ServiceLifetime.Transient)] public class Alpha(Node<string> node);",
            Usings + "namespace App; [IocContainer(IntegrateServiceProvider = false)] public partial class AppContainer { public partial Node<long> Long { get; } }",
        ];

        string[] first = Reports(sources);
        string[] reversed = Reports([.. sources.Reverse()]);
        string[] mixed = Reports([sources[1], sources[3], sources[0], sources[2]]);

        await Assert.That(first.Length).IsEqualTo(2);
        await Assert.That(first.All(static m => m.StartsWith("Closing 'App.Node`1<System.String>' requires ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(string.Join("|", reversed)).IsEqualTo(string.Join("|", first));
        await Assert.That(string.Join("|", mixed)).IsEqualTo(string.Join("|", first));

        static string[] Reports(string[] files)
            => [.. SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(files, Options).ReportedDiagnostics
                .Where(static d => d.Id == "SGIOC306")
                .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal)];
    }

    [Test]
    public async Task SGIOC306_TypeArgumentsDeeperThanTheLimit_Reported()
    {
        // The second barrier: closing does not produce a derived registration whose type argument is deeper than 32
        string deep = "int";
        for(int i = 0; i < 32; i++)
        {
            deep = $"List<{deep}>";
        }

        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + $$"""
            namespace App;

            [IocRegister(ServiceLifetime.Transient)]
            public class Box<T>;

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Box<{{deep[5..^1]}}> allowed, {|SGIOC306:Box<{{deep}}> tooDeep|});
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(Message(result, "SGIOC306")).StartsWith("Closing 'App.Service' requires 'App.Box`1<");
    }

    [Test]
    public async Task Closing_OneGrowthThatEndsAtAFixedPoint_IsNotInfinite()
    {
        // Mapper<Order, List<Order>> → Mapper<List<Order>, List<Order>> → itself: the argument grows one time only
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public sealed class Order;

            [IocRegister(ServiceLifetime.Singleton)]
            public class Mapper<TSource, TDest>(Lazy<Mapper<TDest, TDest>> cloner);

            [IocRegister(ServiceLifetime.Singleton)]
            public class Service(Mapper<Order, List<Order>> mapper);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")!).Contains("new global::App.Mapper<global::System.Collections.Generic.List<global::App.Order>, global::System.Collections.Generic.List<global::App.Order>>(");
    }

    [Test]
    public async Task Constraint_OpenRegistrationOfAReferencedAssembly_ReadsTheConstraintsFromMetadata()
    {
        // The open implementation type, its constraint and one type argument come from another assembly
        ReferencedAssembly library = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            """
            namespace Lib;

            public interface IRepo<T>;
            public interface IEntity;
            public struct Money : IEntity;
            public sealed class Repo<T> : IRepo<T> where T : struct, IEntity;
            """,
            new GeneratorRunOptions { AssemblyName = "Lib" });
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            Usings + """
            [assembly: IocRegisterFor(typeof(Lib.Repo<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]

            namespace App;

            public struct Local : Lib.IEntity;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial Lib.IRepo<Lib.Money> Money { get; }
                public partial Lib.IRepo<Local> Local { get; }
                public partial Lib.IRepo<int>? Numbers { get; }
            }
            """,
            Options with { References = [library.Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).Contains("new global::Lib.Repo<global::Lib.Money>()");
        await Assert.That(source).Contains("new global::Lib.Repo<global::App.Local>()");
        await Assert.That(source).DoesNotContain("Repo<global::System.Int32>");
    }

    [Test]
    public async Task Closing_SameClosedTypeAgainThroughADeferredEdge_IsNotInfinite()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            // The same closed identity again: no growth. A deferred edge is not a cycle
            [IocRegister(ServiceLifetime.Singleton)]
            public class Tree<T>(Lazy<Tree<T>> self, Branch<List<T>> branch);

            // Deeper, but another open registration and it ends
            [IocRegister(ServiceLifetime.Singleton)]
            public class Branch<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public class Service(Tree<int> tree);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }
}
