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

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static string Method(GeneratorTestResult result)
    {
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        int start = source.IndexOf("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddApp(", StringComparison.Ordinal);
        return source[start..(source.IndexOf("return services;", start, StringComparison.Ordinal) + "return services;".Length)];
    }

    [Test]
    public async Task ServiceCollectionExtension_DefinitionsWithTags_AreRegisteredInsideTheConditionOfTheirTags()
    {
        // The holder, each service type, the chain, the wrappers and the holder of a disposable Transient follow the definition
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IService;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Plain;

            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Decorators = [typeof(Logging)], Tags = ["b", "a"])]
            public sealed class Service : IService;

            public sealed class Logging(IService inner) : IService;

            [IocRegister(ServiceLifetime.Transient, Tags = ["a"])]
            public sealed class Worker : IDisposable
            {
                public void Dispose() { }
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Lazy<IService> service, Func<Worker> worker, Plain plain);
            """, Extension);

        await result.VerifyCompilableAsync();
        await Verify(Method(result));
    }

    [Test]
    public async Task ServiceCollectionExtension_Tags_OutputIsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Tagged, Extension], Options);

    [Test]
    public async Task ServiceCollectionExtension_NoTags_HasNoTagVariable()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Plain;
            """, Extension);

        await Assert.That(Method(result)).DoesNotContain("MemoryExtensions.Contains(tags");
    }

    [Test]
    public async Task ServiceCollectionExtension_WrapperOfAServiceWithOnlyTaggedCandidates_UsesTheRegistrationOrCreatesTheWrapper()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IOnlyTagged;
            public interface IMixed;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOnlyTagged)], Tags = ["a"])]
            public sealed class OnlyTagged : IOnlyTagged;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IMixed)])]
            public sealed class Mixed : IMixed;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IMixed)], Tags = ["a"], Key = "k")]
            public sealed class MixedTagged : IMixed;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Lazy<IOnlyTagged> onlyTagged, Lazy<IMixed> mixed);
            """, Extension);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;

        // No candidate without tags: the registration when the tags select the candidate, or a wrapper that the site creates
        await Assert.That(source).Contains("GetService<global::System.Lazy<global::App.IOnlyTagged>>(sp) ?? new global::System.Lazy<global::App.IOnlyTagged>(");

        // A candidate without tags: the registered wrapper always exists
        await Assert.That(source).Contains("GetRequiredService<global::System.Lazy<global::App.IMixed>>(sp)");
    }

    [Test]
    public async Task ServiceCollectionExtension_DictionaryAndPairs_HaveTheCandidatesThatTheTagsSelect()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "disk")]
            public sealed class DiskStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "memory", Tags = ["test"])]
            public sealed class MemoryStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(
                System.Collections.Generic.IReadOnlyDictionary<string, IStore> byKey,
                System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, IStore>> pairs,
                [FromKeyedServices("memory")] System.Collections.Generic.KeyValuePair<string, IStore> memory);
            """, Extension);

        await result.VerifyCompilableAsync();
        await Verify(Method(result));
    }

    [Test]
    public async Task ServiceCollectionExtension_DictionaryWithoutTaggedCandidates_KeepsTheStaticFactory()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "disk")]
            public sealed class DiskStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, Tags = ["test"])]
            public sealed class Unrelated;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(System.Collections.Generic.IReadOnlyDictionary<string, IStore> byKey);
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(Method(result)).Contains("static sp => new global::System.Collections.Generic.Dictionary<global::System.String, global::App.IStore>(1)");
    }

    [Test]
    [Arguments("", "", "__ThrowDuplicateKey(")]
    [Arguments("", ", Tags = [\"x\"]", "if(tag0)")]
    [Arguments(", Tags = [\"x\"]", ", Tags = [\"y\", \"z\"]", "if((tag0 ? 1 : 0) + (tag1 || tag2 ? 1 : 0) > 1)")]
    public async Task ServiceCollectionExtension_DuplicateDictionaryKey_ThrowsWhenTheTagsSelectTwoCandidates(string firstTags, string secondTags, string expected)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a"{{firstTags}})]
            public sealed class FirstStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a"{{secondTags}})]
            public sealed class SecondStore : IStore;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(System.Collections.Generic.IReadOnlyDictionary<string, IStore> stores);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).Contains(expected);

        // The check comes before the first registration
        await Assert.That(method.IndexOf("__ThrowDuplicateKey(", StringComparison.Ordinal)).IsLessThan(method.IndexOf("IocRegistrationMarker.Enter(", StringComparison.Ordinal));
    }

    private const string TwoStores = """
        public interface IStore;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        public sealed class DiskStore : IStore;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
        public sealed class MemoryStore : IStore;

        """;

    [Test]
    public async Task SGIOC504_TwoRegistrationsWithoutTags_ReportedAtEachDependencySite()
    {
        GeneratorTestResult result = await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC504:IStore store|}, {|SGIOC504:Lazy<IStore> lazy|}, System.Collections.Generic.IEnumerable<IStore> all);
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
        await Assert.That(Message(result, "SGIOC504")).IsEqualTo(
            "'App.Consumer → store' requires a single 'App.IStore' but 2 untagged registrations provide it: App.DiskStore, App.MemoryStore; AddApp resolves 'App.MemoryStore'");
        await Assert.That(result.ReportedDiagnostics.First(static d => d.Id == "SGIOC504").Severity).IsEqualTo(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning);
    }

    [Test]
    public async Task SGIOC504_OneOfTheTwoRegistrationsHasTags_NotReported()
        => await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
            public sealed class DiskStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Tags = ["test"])]
            public sealed class MemoryStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IStore store);
            """, Extension);

    [Test]
    public async Task SGIOC504_NoServiceCollectionExtension_NotReported()
        => await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IStore store);
            """);

    [Test]
    public async Task SGIOC504_ContainerReportsItsOwnAmbiguity_BothAreReported()
        => await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC504:IStore store|});

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC401:AppContainer|};
            """, Extension);

    [Test]
    public async Task SGIOC504_Pragma_Suppressed()
    {
        GeneratorTestResult result = await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Singleton)]
            #pragma warning disable SGIOC504
            public sealed class Consumer(IStore store);
            #pragma warning restore SGIOC504
            """, Extension);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC504_FuncWithArgumentsAndOnlyOneCandidateHasAMapping_NotReported()
    {
        // The method registers the Func only for a candidate with a valid mapping, so one registration exists
        await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore)])]
            public sealed class SizedStore(int size) : IStore;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore)])]
            public sealed class PlainStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Func<int, IStore> create);
            """, Extension);
    }

    [Test]
    public async Task SGIOC504_FuncWithArgumentsAndTwoCandidatesHaveAMapping_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore)])]
            public sealed class SizedStore(int size) : IStore;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore)])]
            public sealed class OtherStore(int size) : IStore;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore)])]
            public sealed class ZPlainStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC504:Func<int, IStore> create|});
            """, Extension);

        await Assert.That(Message(result, "SGIOC504")).IsEqualTo(
            "'App.Consumer → create' requires a single 'App.IStore' but 2 untagged registrations provide it: App.OtherStore, App.SizedStore; AddApp resolves 'App.SizedStore'");
    }

    [Test]
    public async Task SGIOC504_KeyedSite_MessageHasTheKeyAndOtherKeysDoNotCount()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "k")]
            public sealed class FirstStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "k")]
            public sealed class SecondStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "other")]
            public sealed class OtherStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
            public sealed class PlainStore : IStore;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC504:[FromKeyedServices("k")] IStore keyed|}, [FromKeyedServices("other")] IStore other, IStore plain);
            """, Extension);

        await Assert.That(Message(result, "SGIOC504")).IsEqualTo(
            "'App.Consumer → keyed' requires a single 'App.IStore (Key: \"k\")' but 2 untagged registrations provide it: App.FirstStore (Key: \"k\"), App.SecondStore (Key: \"k\"); AddApp resolves 'App.SecondStore (Key: \"k\")'");
    }

    [Test]
    public async Task SGIOC504_OnlyACollectionAsksForTheService_NotReported()
        => await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(System.Collections.Generic.IEnumerable<IStore> all, System.Collections.Generic.IReadOnlyList<Lazy<IStore>> lazies);
            """, Extension);

    [Test]
    [Arguments("", ", Tags = [\"x\"]", ", Tags = [\"y\"]", "if(tag0 || tag1)")]
    [Arguments(", Tags = [\"x\"]", ", Tags = [\"y\"]", ", Tags = [\"z\", \"x\"]", "if((tag0 ? 1 : 0) + (tag1 ? 1 : 0) + (tag0 || tag2 ? 1 : 0) > 1)")]
    [Arguments("", "", ", Tags = [\"x\"]", null)]
    public async Task ServiceCollectionExtension_ThreeCandidatesOfOneDictionaryKey_ThrowsWhenTwoAreSelected(string first, string second, string third, string? expected)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            public interface IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a"{{first}})]
            public sealed class FirstStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a"{{second}})]
            public sealed class SecondStore : IStore;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a"{{third}})]
            public sealed class ThirdStore : IStore;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(System.Collections.Generic.IReadOnlyDictionary<string, IStore> stores);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        if(expected is null)
        {
            // Two candidates without tags always collide: the throw has no condition
            await Assert.That(method[..method.IndexOf("__ThrowDuplicateKey(", StringComparison.Ordinal)]).DoesNotContain("if(");
        }
        else
        {
            await Assert.That(method).Contains(expected);
        }
    }

    [Test]
    public async Task SGIOC504_DefiniteErrorStopsTheMethod_StillReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + TwoStores + """
            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer({|SGIOC504:IStore store|}, {|SGIOC302:Session session|});
            """, Extension);

        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNull();
    }
}
