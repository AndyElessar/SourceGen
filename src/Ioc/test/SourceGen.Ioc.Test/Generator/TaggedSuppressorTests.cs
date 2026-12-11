using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// A concrete registration with tags that suppresses a derived registration (Analysis.Model.spec, "Suppression";
/// ServiceCollection.Output.spec, "Tags"): the assembly view keeps the derived registration, and the service collection
/// extension registers it only when the tags of the call exclude the suppressor.
/// </summary>
public class TaggedSuppressorTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private static readonly GeneratorRunOptions Options = new() { GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" } };

    private static async Task<GeneratorTestResult> RunAsync(params string[] sources)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(sources);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Method(GeneratorTestResult result)
    {
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        int start = source.IndexOf("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddApp(", StringComparison.Ordinal);
        return source[start..(source.IndexOf("return services;", start, StringComparison.Ordinal) + "return services;".Length)];
    }

    private static string Repos(string openTags, string concreteTags) => Usings + $$"""
        [assembly: IocRegisterFor(typeof(App.Repo<int>), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<int>)]{{concreteTags}})]

        namespace App;

        public interface IRepo<T>;

        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)]{{openTags}})]
        public sealed class Repo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton)]
        public sealed class Service(Func<IRepo<int>> repo);

        """;

    [Test]
    public async Task ServiceCollectionExtension_SuppressorWithTags_RegistersTheDerivedRegistrationWhenTheTagsExcludeTheSuppressor()
    {
        // The two closed definitions have the same implementation type and key: each one has its own members
        GeneratorTestResult result = await RunAsync(Repos(string.Empty, ", Tags = [\"fast\"]"), Extension);

        await result.VerifyCompilableAsync();
        await Verify(Method(result));
    }

    [Test]
    public async Task ServiceCollectionExtension_SuppressorWithoutTags_HasNoDerivedRegistration()
    {
        GeneratorTestResult result = await RunAsync(Repos(string.Empty, string.Empty), Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).DoesNotContain("AddTransient<global::App.IRepo<global::System.Int32>>");
        await Assert.That(method).DoesNotContain("tag0");
    }

    [Test]
    [Arguments(", Tags = [\"a\"]", ", Tags = [\"b\"]", "if(tag0 && !tag1)")]
    [Arguments("", ", Tags = [\"a\", \"b\"]", "if(!(tag0 || tag1))")]
    [Arguments(", Tags = [\"a\", \"c\"]", ", Tags = [\"b\", \"d\"]", "if((tag0 || tag2) && !(tag1 || tag3))")]
    public async Task ServiceCollectionExtension_SuppressorWithTags_ConditionHasTheTagsOfTheDerivedRegistrationAndOfTheSuppressor(string openTags, string concreteTags, string expected)
    {
        GeneratorTestResult result = await RunAsync(Repos(openTags, concreteTags), Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(Method(result)).Contains(expected);
    }

    [Test]
    public async Task ServiceCollectionExtension_EachTagOfTheDerivedRegistrationIsATagOfTheSuppressor_HasNoDerivedRegistration()
    {
        // Each set of tags that selects the derived registration selects the suppressor too
        GeneratorTestResult result = await RunAsync(Repos(", Tags = [\"a\"]", ", Tags = [\"a\", \"b\"]"), Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).DoesNotContain("AddTransient<global::App.IRepo<global::System.Int32>>");
        await Assert.That(method).DoesNotContain("!");
    }

    [Test]
    public async Task ServiceCollectionExtension_SuppressorAndDerivedRegistrationWithChainsAndWrappers_EachHasItsOwnMembers()
    {
        // The layers, the chains, the holders and the creation with arguments of the two closed definitions have different names
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.Repo<int>), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<int>)], Key = "k", Tags = ["x"], Decorators = [typeof(App.Log<>)])]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)], Key = "k", Decorators = [typeof(Log<>)])]
            public sealed class Repo<T>(string name) : IRepo<T>, IDisposable
            {
                public void Dispose()
                {
                }
            }

            public sealed class Log<T>(IRepo<T> inner) : IRepo<T>, IDisposable
            {
                public void Dispose()
                {
                }
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(
                [FromKeyedServices("k")] Func<string, IRepo<int>> create,
                [FromKeyedServices("k")] Lazy<IRepo<int>> lazy,
                [FromKeyedServices("k")] KeyValuePair<string, IRepo<int>> pair,
                IReadOnlyDictionary<string, IRepo<int>> byKey,
                IEnumerable<KeyValuePair<string, IRepo<int>>> pairs,
                IReadOnlyDictionary<string, Lazy<IRepo<int>>> lazyByKey);
            """, Extension);

        await result.VerifyCompilableAsync();
        await Assert.That(Method(result)).DoesNotContain("__ThrowDuplicateKey(");
    }

    [Test]
    public async Task ServiceCollectionExtension_SuppressorWithTags_OutputIsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Repos(", Tags = [\"a\"]", ", Tags = [\"b\"]"), Extension], Options);

    [Test]
    public async Task Container_SuppressorWithTags_EachContainerHasOneOfTheTwo()
    {
        // The filter of the tags comes first: a container that includes the tag has only the concrete registration, and
        // a container that does not include it has only the derived registration
        GeneratorTestResult result = await RunAsync(Repos(string.Empty, ", Tags = [\"fast\"]") + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class PlainContainer;

            [IocContainer(IntegrateServiceProvider = false, IncludeTags = ["fast"])]
            public partial class FastContainer;
            """);

        await result.VerifyCompilableAsync();
        foreach(string container in (string[])["App.PlainContainer.g.cs", "App.FastContainer.g.cs"])
        {
            string source = result.GetGeneratedSource(container)!;
            await Assert.That(source.Split("new global::App.Repo<global::System.Int32>()").Length - 1).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ServiceCollectionExtension_DictionaryWithAConcreteCandidateThatHasTags_HasTheDerivedCandidateOnlyWhenTheTagsExcludeIt()
    {
        // In a dictionary a concrete registration wins over a derived registration of the same key. The collection of
        // pairs has no priority rule
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "k", Tags = ["x"])]
            public sealed class IntRepo : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IReadOnlyDictionary<string, IRepo<int>> byKey, IEnumerable<KeyValuePair<string, IRepo<int>>> pairs);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).DoesNotContain("__ThrowDuplicateKey(");
        await Verify(method);
    }

    [Test]
    public async Task ServiceCollectionExtension_DictionaryWithTheSuppressorAndTheDerivedRegistration_NeverHasBoth()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.Repo<int>), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<int>)], Key = "k", Tags = ["x"])]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class Repo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IReadOnlyDictionary<string, IRepo<int>> byKey);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).DoesNotContain("__ThrowDuplicateKey(");
        await Assert.That(method).Contains("if(!tag0)");
        await Assert.That(method).DoesNotContain("tag0 || tag0");
        await Assert.That(method).DoesNotContain("!tag0 && !tag0");
    }

    [Test]
    public async Task ServiceCollectionExtension_DictionaryWithTwoDerivedCandidatesAndAConcreteCandidateThatHasTags_ThrowsWhenTheTagsExcludeTheConcreteCandidate()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class FirstRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class SecondRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "k", Tags = ["x"])]
            public sealed class IntRepo : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IReadOnlyDictionary<string, IRepo<int>> byKey);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).Contains("if((!tag0 ? 1 : 0) + (!tag0 ? 1 : 0) > 1)");
        await Assert.That(method.Split("__ThrowDuplicateKey(").Length - 1).IsEqualTo(1);
        await Assert.That(method).DoesNotContain("(derived registration)");
            }

    [Test]
    public async Task ServiceCollectionExtension_DuplicateKeyOfADerivedRegistrationThatHasASuppressor_MessageMarksIt()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.FirstRepo<int>), ServiceLifetime.Singleton, ServiceTypes = [typeof(App.IRepo<int>)], Key = "k", Tags = ["x"])]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class FirstRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
            public sealed class SecondRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(IReadOnlyDictionary<string, IRepo<int>> byKey);
            """, Extension);

        await result.VerifyCompilableAsync();
        string method = Method(result);
        await Assert.That(method).Contains("if(!tag0)");
        await Assert.That(method).Contains("App.FirstRepo`1<System.Int32> (Key: \\\"k\\\") (derived registration), App.SecondRepo`1<System.Int32> (Key: \\\"k\\\"), App.FirstRepo`1<System.Int32> (Key: \\\"k\\\").");
    }

    [Test]
    public async Task DefiniteCheck_DerivedRegistrationWithASuppressor_EdgeIsNotDefinite()
    {
        // The derived registration exists only when the tags exclude its suppressor, so the edge from it is not definite.
        // The container reports
        await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.Holder<int>), ServiceLifetime.Singleton, Tags = ["x"])]

            namespace App;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Session;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Holder<T>(Session session);

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(Lazy<Holder<int>> holder);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class {|SGIOC302:PlainContainer|};
            """);
    }

    [Test]
    public async Task SGIOC504_OneOfTwoDerivedRegistrationsHasASuppressor_NotReported()
    {
        // With the tag, the suppressor replaces the first derived registration and does not provide IRepo<int>: only
        // one candidate stays
        await RunAsync(Usings + """
            [assembly: IocRegisterFor(typeof(App.FirstRepo<int>), ServiceLifetime.Singleton, Tags = ["x"])]

            namespace App;

            public interface IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class FirstRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public sealed class SecondRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(IRepo<int> repo);
            """, Extension);
    }

    [Test]
    public async Task SGIOC306_SuppressorWithTags_ReportedOneTime()
    {
        // The derived registration Node<List<int>> has a suppressor with tags, so closing produces it and checks it
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Usings + """
            [assembly: IocRegisterFor(typeof(App.Node<>), ServiceLifetime.Transient)]
            [assembly: IocRegisterFor(typeof(App.Node<List<int>>), ServiceLifetime.Transient, Tags = ["x"])]

            namespace App;

            public class Node<T>(Node<List<T>> next);

            [IocRegister(ServiceLifetime.Transient)]
            public class Service(Node<int> node);
            """);

        string[] messages = [.. result.ReportedDiagnostics.Where(static d => d.Id == "SGIOC306").Select(static d => d.GetMessage(CultureInfo.InvariantCulture))];
        await Assert.That(messages.Length).IsEqualTo(1);
    }
}
