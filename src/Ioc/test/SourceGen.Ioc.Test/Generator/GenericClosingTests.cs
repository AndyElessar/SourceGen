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
            "Closing 'App.Node`1<System.Int32>' requires 'App.Node`1<System.Collections.Generic.List`1<System.Collections.Generic.List`1<System.Int32>>>', which nests type arguments without end");
        // The definite check reports it, so the full check does not repeat it. The container is still not generated
        await Assert.That(result.GeneratedSources).IsEmpty();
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
