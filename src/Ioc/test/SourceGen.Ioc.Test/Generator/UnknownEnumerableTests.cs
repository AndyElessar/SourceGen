namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// A request by <c>Type</c> for an <c>IEnumerable&lt;T&gt;</c> that the container does not know (Container.Output.spec,
/// "Unknown <c>IEnumerable&lt;T&gt;</c>"; ADR IocRewrite/0030): a container without a fallback provider returns an empty
/// array, as MS.DI does.
/// </summary>
public class UnknownEnumerableTests
{
    private const string Services = """
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        """;

    [Test]
    public async Task Container_WithoutFallbackProvider_AnswersForAnUnknownEnumerable()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Services + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Verify(SnapshotHelper.Members(source, "GetService", "__Find", "GetKeyedService", "__FindKeyed", "GetServices", "GetKeyedServices", "IsService", "IsKeyedService", "__IsEnumerable", "__EmptyEnumerable"));
    }

    [Test]
    public async Task Container_WithoutFallbackProvider_UsesCreateInstanceOnlyInTheMethodWithTheSuppression()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Services + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source.Split("global::System.Array.CreateInstance(").Length - 1).IsEqualTo(1);
        await Assert.That(source.Split("UnconditionalSuppressMessage(\"AotAnalysis\", \"IL3050:RequiresDynamicCode\"").Length - 1).IsEqualTo(1);

        // A value type has an array only with dynamic code: the check comes before the creation
        string method = SnapshotHelper.Members(source, "__EmptyEnumerable");
        await Assert.That(method.IndexOf("IsDynamicCodeSupported", StringComparison.Ordinal)).IsGreaterThan(0);
        await Assert.That(method.IndexOf("IsDynamicCodeSupported", StringComparison.Ordinal)).IsLessThan(method.IndexOf("CreateInstance(", StringComparison.Ordinal));
    }

    [Test]
    public async Task Container_WithFallbackProvider_PassesAnUnknownEnumerableToIt()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Services + """
            [IocContainer]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppContainer.g.cs")!;
        await Assert.That(source).DoesNotContain("__EmptyEnumerable");
        await Assert.That(source).DoesNotContain("__IsEnumerable");
        await Assert.That(source).DoesNotContain("CreateInstance");
    }

    [Test]
    public async Task Container_WithoutFallbackProvider_OutputIsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Services + """
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """]);
}
