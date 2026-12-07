using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The registration scopes and the <c>ExplicitOnly</c> container (Semantics.spec, "Registration scope";
/// Analysis.Model.spec, "Views" and "Two levels of checks"; Diagnostics.spec, SGIOC021, SGIOC101, SGIOC102, SGIOC104).
/// </summary>
public class RegistrationScopeTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private const string TwoScopes = Usings + """
        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        public sealed class Hidden;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
        [IocRegisterFor(typeof(Hidden), ServiceLifetime.Singleton)]
        public partial class PrivateContainer;
        """;

    private static readonly GeneratorRunOptions Options = new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.First(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    public async Task ExplicitOnly_Container_IncludesOnlyTheRegistrationsOnIt()
    {
        GeneratorTestResult result = await RunAsync(TwoScopes, Extension);

        await result.VerifyCompilableAsync();
        string isolated = result.GetGeneratedSource("App.PrivateContainer.g.cs")!;
        await Assert.That(isolated).Contains("global::App.Hidden");
        await Assert.That(isolated).DoesNotContain("global::App.Clock");

        // The registrations on an ExplicitOnly container do not go to the other outputs
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).Contains("global::App.Clock");
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).DoesNotContain("global::App.Hidden");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).Contains("global::App.Clock");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).DoesNotContain("global::App.Hidden");
    }

    [Test]
    public async Task ExplicitOnly_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([TwoScopes, Extension], Options);

    [Test]
    public async Task ExplicitOnly_DependencyOnARegistrationOfTheAssembly_IsMissing()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IClock;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            public sealed class Hidden(IClock clock);

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Hidden), ServiceLifetime.Singleton)]
            public partial class {|SGIOC402:PrivateContainer|};
            """);

        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task ExplicitOnly_SameTypeInBothScopes_GivesIndependentDefinitions()
    {
        // The settings do not have to agree: the two scopes never merge (no SGIOC001)
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Shared;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Shared), ServiceLifetime.Transient)]
            public partial class PrivateContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).Contains("__f_Shared_");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains("global::App.Shared");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).DoesNotContain("__f_Shared_");
    }

    [Test]
    public async Task ExplicitOnly_RegisterOnANestedType_BelongsToTheAssembly()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            public partial class PrivateContainer
            {
                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Nested;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).Contains("global::App.PrivateContainer.Nested");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).DoesNotContain("PrivateContainer.Nested");
    }

    [Test]
    public async Task ExplicitOnly_ProblemThatTheDefiniteCheckReports_IsReportedOnTheContainerToo()
    {
        // The definitions on the container are not in the assembly view, so its full check reports all their problems
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder({|SGIOC302:Session session|});

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Session), ServiceLifetime.Scoped)]
            [IocRegisterFor(typeof(Holder), ServiceLifetime.Singleton)]
            public partial class {|SGIOC302:PrivateContainer|};
            """);
    }

    [Test]
    public async Task ExplicitOnly_EdgeThatIsNotDefiniteInTheAssembly_IsCheckedByTheFullCheck()
    {
        // In the assembly view ISession has two candidates, so the edge is not definite and the definite check is silent.
        // The container has one candidate, and its full check finds the captive dependency
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface ISession;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(ISession)])]
            public sealed class SessionA : ISession;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(ISession)])]
            public sealed class SessionB : ISession;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder(ISession session);

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(SessionA), ServiceLifetime.Scoped, ServiceTypes = [typeof(ISession)])]
            [IocRegisterFor(typeof(Holder), ServiceLifetime.Singleton)]
            public partial class {|SGIOC302:PrivateContainer|};
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("'App.Holder'");
    }

    [Test]
    public async Task SGIOC101_ExplicitOnlyWithIncludeTags_ReportedAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [{|SGIOC101:IocContainer(ExplicitOnly = true, IncludeTags = ["a"])|}]
            public partial class PrivateContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """, Extension);

        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
        await Assert.That(Message(result, "SGIOC101")).IsEqualTo("ExplicitOnly and IncludeTags cannot both be set on 'App.PrivateContainer'");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC101_ExplicitOnlyWithEmptyIncludeTags_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocContainer(ExplicitOnly = true, IncludeTags = [], IntegrateServiceProvider = false)]
            public partial class PrivateContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC102_ModuleThatIsAnExplicitOnlyContainer_ReportedAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [{|SGIOC102:IocModule|}]
            [IocContainer(ExplicitOnly = true)]
            public partial class PrivateContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """, Extension);

        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
        await Assert.That(Message(result, "SGIOC102")).IsEqualTo("'App.PrivateContainer' cannot be both a module and an ExplicitOnly container");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC102_ModuleThatIsAnOrdinaryContainer_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocModule]
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC104_ExplicitOnlyContainerImportsTheModuleOfItsAssembly_ReportedAndNotGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocModule]
            public partial class AppModule;

            [IocContainer(ExplicitOnly = true)]
            [{|SGIOC104:IocImportModule(typeof(AppModule))|}]
            public partial class PrivateContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """, Extension);

        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
        await Assert.That(Message(result, "SGIOC104")).IsEqualTo("ExplicitOnly container 'App.PrivateContainer' cannot import module 'App.AppModule' of its own assembly");
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC104_ImportedTypeIsNotAModule_NotReported()
    {
        // The diagnostic is about a module. The import rules of a later slice report a type that is not a module
        GeneratorTestResult result = await RunAsync(Usings + """
            public class Plain;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocImportModule(typeof(Plain))]
            public partial class PrivateContainer;
            """);

        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC104_OrdinaryContainerImportsTheModuleOfItsAssembly_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocModule]
            public partial class AppModule;

            [IocContainer(IntegrateServiceProvider = false)]
            [IocImportModule(typeof(AppModule))]
            public partial class AppContainer;
            """);

        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
    }

    private const string External = """
        public interface IClock;
        public sealed class Clock : IClock;
        public class External
        {
            public void Initialize(IClock clock) { }
        }

        """;

    [Test]
    public async Task SGIOC021_RegistrationOfTheAssemblyAndInjectMemberOnAnExplicitOnlyContainer_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + External + """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [{|SGIOC021:IocInjectMember(typeof(External), nameof(External.Initialize))|}]
            public partial class PrivateContainer;
            """, "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.External), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton)]", Extension);

        // The registration of the assembly does not get the member
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).DoesNotContain(".Initialize(");
    }

    [Test]
    public async Task SGIOC021_RegistrationOnAnExplicitOnlyContainerAndInjectMemberOnTheAssembly_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + External + """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(External), ServiceLifetime.Singleton)]
            public partial class PrivateContainer;
            """, "[assembly: {|SGIOC021:SourceGen.Ioc.IocInjectMember(typeof(App.External), nameof(App.External.Initialize))|}]");

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).DoesNotContain(".Initialize(");
    }

    [Test]
    public async Task InjectMember_OnAnExplicitOnlyContainer_AppliesOnlyToItsRegistrations()
    {
        GeneratorTestResult result = await RunAsync(Usings + External + """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            [IocRegisterFor(typeof(External), ServiceLifetime.Singleton)]
            [IocInjectMember(typeof(External), nameof(External.Initialize))]
            public partial class PrivateContainer;
            """, "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.External), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton)]", Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains(".Initialize(");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).DoesNotContain(".Initialize(");
    }

    [Test]
    public async Task DefiniteCheck_SameMemberInBothScopes_ReportsAtTheAttributeOfTheAssemblyScope()
    {
        // The two scopes have the same dependency site. The definite check is about the assembly scope only
        await RunAsync(Usings + """
            public sealed class Session;
            public class External
            {
                public void Initialize(Session session) { }
            }

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Session), ServiceLifetime.Scoped)]
            [IocRegisterFor(typeof(External), ServiceLifetime.Singleton)]
            [IocInjectMember(typeof(External), nameof(External.Initialize))]
            public partial class {|SGIOC302:PrivateContainer|};
            """, """
            using Microsoft.Extensions.DependencyInjection;
            [assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Session), ServiceLifetime.Scoped)]
            [assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.External), ServiceLifetime.Singleton)]
            [assembly: {|SGIOC302:SourceGen.Ioc.IocInjectMember(typeof(App.External), nameof(App.External.Initialize))|}]
            """);
    }

    [Test]
    public async Task ExplicitOnly_EditOfARegistrationOfTheAssembly_DoesNotRunItsAnalysisAgain()
    {
        const string Container = Usings + """
            public sealed class Hidden;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Hidden), ServiceLifetime.Singleton)]
            public partial class PrivateContainer;
            """;
        GeneratorTestResult first = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Container, Usings + "[IocRegister(ServiceLifetime.Singleton)] public sealed class Shared;"],
            new() { TrackSteps = true });

        GeneratorTestResult second = IncrementalTestHelper.RunAgainWithEdit(first, 1, Usings + "[IocRegister(ServiceLifetime.Scoped)] public sealed class Shared;");

        // The only container is the ExplicitOnly one: its view does not change with the assembly scope
        await IncrementalTestHelper.VerifyNotRunAgainAsync(second, TrackingNames.Views);
        await Assert.That(IncrementalTestHelper.FindForbiddenValues(first, TrackingNames.Views, TrackingNames.ScopedDefinitions)).IsEmpty();

        // The declarations on the container did not change, so the generator does not merge them again
        IReadOnlyList<Microsoft.CodeAnalysis.IncrementalStepRunReason> reasons = IncrementalTestHelper.GetReasons(second, TrackingNames.ScopedDefinitions);
        await Assert.That(reasons).IsNotEmpty();
        await Assert.That(reasons.All(static r => r == Microsoft.CodeAnalysis.IncrementalStepRunReason.Cached)).IsTrue();
    }

    [Test]
    public async Task SGIOC024_DifferentSettingsOfOneMemberInTwoScopes_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IClock;
            public sealed class Clock : IClock;
            public class External
            {
                public IClock Clock { get; set; } = null!;
            }

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = "k")]
            [IocRegisterFor(typeof(External), ServiceLifetime.Singleton)]
            [IocInjectMember(typeof(External), nameof(External.Clock), Key = "k")]
            public partial class PrivateContainer;
            """, """
            using Microsoft.Extensions.DependencyInjection;
            [assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IClock)])]
            [assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.External), ServiceLifetime.Singleton)]
            [assembly: SourceGen.Ioc.IocInjectMember(typeof(App.External), nameof(App.External.Clock))]
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC024_DifferentSettingsOfOneMemberOnOneContainer_ReportedAtEachAttribute()
    {
        await RunAsync(Usings + """
            public interface IClock;
            public sealed class Clock : IClock;
            public class External
            {
                public IClock Clock { get; set; } = null!;
            }

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            [IocRegisterFor(typeof(External), ServiceLifetime.Singleton)]
            [{|SGIOC024:IocInjectMember(typeof(External), nameof(External.Clock), Key = "k")|}]
            [{|SGIOC024:IocInjectMember(typeof(External), nameof(External.Clock))|}]
            public partial class PrivateContainer;
            """);
    }

    private const string WithServiceKey = """
        public class Keyed
        {
            public void Initialize([ServiceKey] string key) { }
        }

        """;

    [Test]
    public async Task SGIOC023_RegistrationWithoutKeyInTheOtherScope_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + WithServiceKey + """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Keyed), ServiceLifetime.Singleton, Key = "k")]
            [IocInjectMember(typeof(Keyed), nameof(Keyed.Initialize))]
            public partial class PrivateContainer;
            """, "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Keyed), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton)]");

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains(".Initialize(");
    }

    [Test]
    public async Task SGIOC023_RegistrationWithoutKeyOnTheSameContainer_Reported()
    {
        await RunAsync(Usings + WithServiceKey + """
            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Keyed), ServiceLifetime.Singleton)]
            [{|SGIOC023:IocInjectMember(typeof(Keyed), nameof(Keyed.Initialize))|}]
            public partial class PrivateContainer;
            """, "[assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Keyed), Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton, Key = \"k\")]");
    }

    [Test]
    public async Task SGIOC001_DifferentLifetimesOnOneContainer_ReportedAtEachAttribute()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IShared;
            public sealed class Shared : IShared;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [{|SGIOC001:IocRegisterFor(typeof(Shared), ServiceLifetime.Singleton)|}]
            [{|SGIOC001:IocRegisterFor(typeof(Shared), ServiceLifetime.Transient, ServiceTypes = [typeof(IShared)])|}]
            public partial class PrivateContainer;
            """);

        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).DoesNotContain("global::App.Shared");
    }

    [Test]
    public async Task ExplicitOnly_ContainerWithAnError_KeepsItsRegistrationsPrivate()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Hidden;

            [{|SGIOC101:IocContainer(ExplicitOnly = true, IncludeTags = ["a"])|}]
            [IocRegisterFor(typeof(Hidden), ServiceLifetime.Singleton)]
            public partial class PrivateContainer;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).DoesNotContain("global::App.Hidden");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).DoesNotContain("global::App.Hidden");
    }
}
