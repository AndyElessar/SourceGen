using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Tags (Semantics.spec, "Tags"; Analysis.Model.spec, "Merging", "Tags" and "Definite edges"; Annotations.spec,
/// "Registration declarations").
/// </summary>
public class TagTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        """;

    private const string Tagged = Usings + """
        [IocRegister(ServiceLifetime.Singleton)]
        public sealed class Plain;

        [IocRegister(ServiceLifetime.Singleton, Tags = ["a", "b"])]
        public sealed class TaggedAb;

        [IocRegister(ServiceLifetime.Singleton, Tags = ["c"])]
        public sealed class TaggedC;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class PlainContainer;

        [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["x", "a"])]
        public partial class TagContainer;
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
    public async Task Tags_ContainerWithoutIncludeTags_HasOnlyTheDefinitionsWithoutTags()
    {
        GeneratorTestResult result = await RunAsync(Tagged);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("App.PlainContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Plain");
        await Assert.That(source).DoesNotContain("global::App.TaggedAb");
        await Assert.That(source).DoesNotContain("global::App.TaggedC");
    }

    [Test]
    public async Task IncludeTags_Container_HasTheDefinitionsWithAtLeastOneOfItsTags()
    {
        GeneratorTestResult result = await RunAsync(Tagged);

        string source = result.GetGeneratedSource("App.TagContainer.g.cs")!;
        await Assert.That(source).Contains("global::App.Plain");
        await Assert.That(source).Contains("global::App.TaggedAb");
        await Assert.That(source).DoesNotContain("global::App.TaggedC");
    }

    [Test]
    public async Task IncludeTags_Output_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Tagged], Options);

    [Test]
    public async Task Tags_FactoryAndInstance_AreFilteredToo()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Made;
            public sealed class Shared;

            public static class Sources
            {
                [IocFactory(ServiceLifetime.Singleton, Tags = ["a"])]
                public static Made Create() => new();

                [IocInstance(Tags = ["a"])]
                public static readonly Shared Instance = new();
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class TagContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PlainContainer.g.cs")).DoesNotContain("global::App.Sources");
        await Assert.That(result.GetGeneratedSource("App.TagContainer.g.cs")).Contains("global::App.Sources.Create(");
        await Assert.That(result.GetGeneratedSource("App.TagContainer.g.cs")).Contains("global::App.Sources.Instance");
    }

    [Test]
    public async Task Tags_DependencyOnADefinitionThatTheTagsExclude_IsMissing()
    {
        // The edge is not definite, so only the full check of the container reports it
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, Tags = ["a"])]
            public sealed class Optional;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Optional optional);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC402:PlainContainer|};

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class TagContainer;
            """);
    }

    [Test]
    public async Task Tags_TagsRemoveAnAmbiguity_OnlyTheContainerWithBothCandidatesReports()
    {
        await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
            public sealed class DiskStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Tags = ["test"])]
            public sealed class MemoryStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IStore store);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["test"])]
            public partial class {|SGIOC401:TestContainer|};
            """);
    }

    [Test]
    public async Task DefiniteCheck_CandidateWithTags_EdgeIsNotDefinite()
    {
        // The definite check is silent: the tags decide whether the edge exists. The container that includes the tag reports
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped, Tags = ["a"])]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder(Session session);

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class {|SGIOC302:TagContainer|};
            """);

        await Assert.That(Message(result, "SGIOC302")).Contains("'App.Holder'");
    }

    [Test]
    public async Task DefiniteCheck_OwnerWithTags_EdgeIsNotDefinite()
    {
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton, Tags = ["a"])]
            public sealed class Holder(Session session);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class {|SGIOC302:TagContainer|};
            """);
    }

    [Test]
    public async Task DefiniteCheck_NoTags_StillReportsAtTheParameter()
    {
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder({|SGIOC302:Session session|});

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class TagContainer;
            """);
    }

    [Test]
    public async Task SGIOC001_DifferentTags_ReportedAtEachAttribute()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IShared;

            [{|SGIOC001:IocRegister(ServiceLifetime.Singleton, Tags = ["a"])|}]
            public sealed class Shared : IShared;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a", "b"])]
            public partial class TagContainer;
            """, """
            using Microsoft.Extensions.DependencyInjection;
            [assembly: {|SGIOC001:SourceGen.Ioc.IocRegisterFor(typeof(App.Shared), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IShared)], Tags = ["a", "b"])|}]
            """);

        await Assert.That(Message(result, "SGIOC001")).IsEqualTo("'App.Shared' is registered with different Tags; all attributes for the same implementation and key must agree");
        await Assert.That(result.GetGeneratedSource("App.TagContainer.g.cs")).DoesNotContain("global::App.Shared");
    }

    [Test]
    public async Task SGIOC001_SameTagsInAnotherOrder_NotReported()
    {
        // Tags are a set: the order and a repeated tag do not count
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IShared;

            [IocRegister(ServiceLifetime.Singleton, Tags = ["a", "b"])]
            public sealed class Shared : IShared;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["b"])]
            public partial class TagContainer;
            """, """
            using Microsoft.Extensions.DependencyInjection;
            [assembly: SourceGen.Ioc.IocRegisterFor(typeof(App.Shared), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IShared)], Tags = ["b", "a", "b"])]
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.TagContainer.g.cs")).Contains("global::App.IShared");
    }

    [Test]
    public async Task SGIOC305_TargetWithTags_ReportedOnlyByTheFullCheck()
    {
        // The lifetime of the target is checked on a definite edge. The candidate has tags, so the edge is not definite
        // and nothing is reported at the parameter. Each container reports what its own view has: no target, or a Singleton
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, Tags = ["a"])]
            public sealed class Target(int x = 0);

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Owner(Func<int, Target> create);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC305:PlainContainer|};

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class {|SGIOC305:TagContainer|};
            """);
    }

    [Test]
    public async Task SGIOC305_TwoArgumentsOfOneTypeAndOwnerWithTags_ReportedOnlyAtTheParameter()
    {
        // This condition needs no candidate, so the definite check reports it for each site
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Target(int x = 0);

            [IocRegister(ServiceLifetime.Singleton, Tags = ["a"])]
            public sealed class Owner({|SGIOC305:Func<int, int, Target> create|});

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class TagContainer;
            """);
    }

    [Test]
    public async Task SGIOC502_SGIOC503_HolderOrTransientWithTags_ReportedOnlyOnTheContainerThatHasThem()
    {
        await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Worker;

            [IocRegister(ServiceLifetime.Transient, Tags = ["a"])]
            public sealed class TaggedWorker;

            [IocRegister(ServiceLifetime.Singleton, Tags = ["a"])]
            public sealed class TaggedHolder(Worker worker);

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class ScopedHolder(TaggedWorker? worker = null);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["a"])]
            public partial class {|SGIOC502,SGIOC503:TagContainer|};
            """);
    }

    [Test]
    public async Task Tags_NullValueOrNullElement_IsNotATag()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton, Tags = null!)]
            public sealed class NullTags;

            [IocRegister(ServiceLifetime.Singleton, Tags = [null!])]
            public sealed class NullElement;

            [IocRegister(ServiceLifetime.Singleton, Tags = [null!, "a"])]
            public sealed class NullAndTag;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = null!)]
            public partial class NullContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = [null!])]
            public partial class NullElementContainer;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false, IncludeTags = [null!])]
            public partial class ExplicitContainer;
            """);

        await result.VerifyCompilableAsync();
        foreach(string hint in new[] { "App.NullContainer.g.cs", "App.NullElementContainer.g.cs" })
        {
            string source = result.GetGeneratedSource(hint)!;
            await Assert.That(source).Contains("global::App.NullTags");
            await Assert.That(source).Contains("global::App.NullElement");
            await Assert.That(source).DoesNotContain("global::App.NullAndTag");
        }

        // IncludeTags without a tag counts as not set (no SGIOC101)
        await Assert.That(result.GetGeneratedSource("App.ExplicitContainer.g.cs")).IsNotNull();
    }

    [Test]
    public async Task Tags_ExplicitOnlyContainer_IncludesEachDefinitionOnIt()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public sealed class Hidden;

            [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
            [IocRegisterFor(typeof(Hidden), ServiceLifetime.Singleton, Tags = ["never"])]
            public partial class PrivateContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.PrivateContainer.g.cs")).Contains("global::App.Hidden");
    }

    [Test]
    public async Task Tags_ServiceCollectionExtension_IsNotGeneratedUntilItHasRunTimeTags()
    {
        // A temporary limit: the run-time tags of the method are not implemented. The containers are not affected
        GeneratorTestResult result = await RunAsync(Tagged, "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]");

        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNull();
        await Assert.That(result.GetGeneratedSource("App.PlainContainer.g.cs")).IsNotNull();
    }
}
