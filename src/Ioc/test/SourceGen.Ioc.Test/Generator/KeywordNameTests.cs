namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Names of the user that are C# keywords. The generated code writes each of them with <c>@</c>: a reserved keyword
/// (<c>class</c>), and a contextual keyword, which is not a valid name only in some positions (<c>record</c> as the name
/// of a type, <c>await</c> in an asynchronous method).
/// </summary>
public class KeywordNameTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private static GeneratorTestResult Run(string source, string rootNamespace = "App")
        => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            Usings + source,
            new()
            {
                GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = rootNamespace },
                AllowedInputErrors = new HashSet<string> { "CS9248" },
            });

    [Test]
    [Arguments("class", true)]
    [Arguments("class", false)]
    [Arguments("record", false)]
    [Arguments("required", false)]
    [Arguments("partial", false)]
    public async Task Container_NameIsAKeyword_Escaped(string name, bool integrateServiceProvider)
    {
        GeneratorTestResult result = Run($$"""
            namespace App;

            [IocRegister(ServiceLifetime.Scoped)]
            public sealed class Service;

            [IocContainer(IntegrateServiceProvider = {{(integrateServiceProvider ? "true" : "false")}})]
            public partial class @{{name}};
            """);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource($"App.{name}.g.cs")!;
        await Assert.That(source).Contains($"partial class @{name} : ");

        // The name in a string is the name of the type
        await Assert.That(source).Contains($"ObjectDisposedException(\"{name}\")");
    }

    [Test]
    [Arguments("class", "event")]
    [Arguments("record struct", "file")]
    [Arguments("interface", "scoped")]
    public async Task Container_NameOfAContainingTypeIsAKeyword_Escaped(string keyword, string name)
    {
        GeneratorTestResult result = Run($$"""
            namespace App;

            public partial {{keyword}} @{{name}}
            {
                [IocContainer(IntegrateServiceProvider = false)]
                public partial class AppContainer;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource($"App.{name}.AppContainer.g.cs")).Contains($"partial {keyword} @{name}");
    }

    [Test]
    [Arguments("class")]
    [Arguments("record")]
    public async Task Module_NameIsAKeyword_EscapedAndImported(string name)
    {
        ReferencedAssembly lib = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            Usings + $$"""
                namespace Lib;

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Service;

                [IocModule]
                public partial class @{{name}};
                """,
            new() { AssemblyName = "Lib" });

        await lib.Result.VerifyCompilableAsync();
        string module = lib.Result.GetGeneratedSource($"Lib.{name}-IocModule.g.cs")!;
        await Assert.That(module).Contains($"partial class @{name}");
        await Assert.That(module).Contains($"public static class {name}__IocModuleInfo;");

        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            Usings + $$"""
                [assembly: IocImportModule(typeof(Lib.@{{name}}))]

                namespace App;

                [IocContainer(IntegrateServiceProvider = false)]
                public partial class AppContainer;
                """,
            new() { References = [lib.Image] });

        await result.VerifyCompilableAsync();
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains($"global::Lib.@{name}.__IocModule.");
    }

    [Test]
    [Arguments("My.event", "My.@event")]
    [Arguments("namespace.My.class", "@namespace.My.@class")]
    [Arguments("My.@event", "My.@event")]
    public async Task ServiceCollectionExtension_RootNamespaceHasAKeyword_Escaped(string rootNamespace, string expected)
    {
        GeneratorTestResult result = Run("[assembly: IocServiceCollectionExtensions(Name = \"App\")]", rootNamespace);

        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(source).Contains($"namespace {expected};");

        // The name of the method in the marker is a text for the message of the guard
        await Assert.That(source).Contains($"\"{rootNamespace}.AppServiceCollectionExtensions.AddApp\"");
    }

    [Test]
    public async Task ServiceCollectionExtension_AssemblyNameHasAKeyword_EscapedInTheNamespace()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]",
            new() { AssemblyName = "My.event" });

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).Contains("namespace My.@event;");
    }

    [Test]
    public async Task AsynchronousMethod_TypesAndMembersNamedAwait_Escaped()
    {
        // 'await' is not a valid identifier in an async method, also not after a dot
        GeneratorTestResult result = Run("""
            [assembly: IocServiceCollectionExtensions(Name = "App")]

            namespace App;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Clock;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class @await
            {
                [IocInject] public Clock Property { get; set; } = null!;
                [IocInject] public Task LoadAsync(Clock clock) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Members
            {
                [IocInject] public Clock @await { get; init; } = null!;
                [IocInject] public Task LoadAsync(Clock clock) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Method
            {
                [IocInject] public Task @await(Clock clock) => Task.CompletedTask;
            }

            public sealed class Report;

            public static class Reports
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static Task<Report> @await(Clock clock) => Task.FromResult(new Report());
            }

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Consumer(Task<@await> service, IEnumerable<Task<@await>> services, Lazy<Task<Members>> members);

            [IocModule]
            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GeneratedSources.Count).IsEqualTo(3);
    }

    [Test]
    public async Task PartialAccessor_TypeNamedPartial_Escaped()
    {
        GeneratorTestResult result = Run("""
            namespace App;

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class @partial;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                public partial @partial Service { get; }
            }
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    [Arguments("class")]
    [Arguments("field")]
    [Arguments("record")]
    public async Task SGIOC402_TypeNameIsAKeyword_MessageHasTheDisplayFormatOfCSharp(string name)
    {
        // The C# display format escapes fewer names than the generated code (Diagnostics.spec, "Names in messages")
        GeneratorTestResult result = Run($$"""
            namespace App;

            public interface @{{name}};

            [IocRegister(ServiceLifetime.Singleton)]
            public sealed class Service(@{{name}} value);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        string type = result.InputCompilation.GetTypeByMetadataName($"App.{name}")!.ToDisplayString();
        await Assert.That(result.GetDiagnostic("SGIOC402").GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo($"'App.Service → value' requires '{type}', which is not registered");
    }
}
