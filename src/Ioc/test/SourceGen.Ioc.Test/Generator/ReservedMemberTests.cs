using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC107 for a container class that declares a constructor or a member with the name of a generated member
/// (Container.Output.spec, "Container class").
/// </summary>
public class ReservedMemberTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace App;

        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class SystemClock : IClock;

        """;

    private static async Task<GeneratorTestResult> RunAsync(string source)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(source);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, new() { AllowedInputErrors = new HashSet<string> { "CS8795", "CS9248" } });
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    [Test]
    [Arguments("public void Dispose() { }", "Dispose")]
    [Arguments("public int GetService => 0;", "GetService")]
    [Arguments("public partial IClock GetService();", "GetService")]
    [Arguments("public partial IClock CreateScope { get; }", "CreateScope")]
    [Arguments("private int IsService;", "IsService")]
    [Arguments("public event Action? GetServices;", "GetServices")]
    [Arguments("public sealed class ServiceProviderFactory;", "ServiceProviderFactory")]
    [Arguments("private int __count;", "__count")]
    [Arguments("public static void GetRequiredKeyedService() { }", "GetRequiredKeyedService")]
    public async Task SGIOC107_MemberWithTheNameOfAGeneratedMember_ReportedAndNotGenerated(string member, string name)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            [{|SGIOC107:IocContainer(IntegrateServiceProvider = false)|}]
            public partial class AppContainer
            {
                {{member}}
            }
            """);

        await Assert.That(result.ReportedDiagnostics.Single(static d => d.Id == "SGIOC107").GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo($"'App.AppContainer' cannot be a container: it declares a member named '{name}'");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    [Arguments("public partial class AppContainer { public AppContainer(int value) { } }")]
    [Arguments("public partial class AppContainer { private AppContainer() { } }")]
    [Arguments("public partial class AppContainer(int value);")]
    public async Task SGIOC107_Constructor_ReportedAndNotGenerated(string declaration)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            [{|SGIOC107:IocContainer(IntegrateServiceProvider = false)|}]
            {{declaration}}
            """);

        await Assert.That(result.ReportedDiagnostics.Single(static d => d.Id == "SGIOC107").GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("'App.AppContainer' cannot be a container: it declares a constructor");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    [Arguments("public partial IClock GetClock();")]
    [Arguments("static AppContainer() { }")]
    [Arguments("public int Count => 0;")]
    [Arguments("private int _field;")]
    [Arguments("public void Reset() { }")]
    public async Task SGIOC107_OtherMembers_NotReported(string member)
    {
        GeneratorTestResult result = await RunAsync(Usings + $$"""
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                {{member}}
            }
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC107_MemberOfABaseClass_NotChecked()
    {
        // Only the declarations of the container class itself are checked
        GeneratorTestResult result = await RunAsync(Usings + """
            public abstract class Base
            {
                public int Count => 0;
            }

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer : Base;
            """);

        await result.VerifyCompilableAsync();
    }
}
