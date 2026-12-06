using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// SGIOC027 and SGIOC109: an attribute argument that is not a defined value of its enum (Annotations.spec, "Enum
/// values"; Diagnostics.spec).
/// </summary>
public class UndefinedEnumValueTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Clock = """
        namespace App;

        public interface IClock;
        public sealed class SystemClock : IClock;

        """;

    private static async Task<GeneratorTestResult> RunAsync(string source)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(source);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result, string id) => result.ReportedDiagnostics.Single(d => d.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Test]
    [Arguments("ThreadSafeStrategy = (ThreadSafeStrategy)3", "'3' is not a defined value of ThreadSafeStrategy")]
    [Arguments("ThreadSafeStrategy = (ThreadSafeStrategy)(-1)", "'-1' is not a defined value of ThreadSafeStrategy")]
    [Arguments("EagerResolveOptions = (EagerResolveOptions)4", "'4' is not a defined value of EagerResolveOptions")]
    [Arguments("EagerResolveOptions = EagerResolveOptions.Singleton | (EagerResolveOptions)8", "'9' is not a defined value of EagerResolveOptions")]
    public async Task SGIOC109_UndefinedContainerOption_ReportedOnTheArgumentAndNotGenerated(string argument, string message)
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + $$"""
            [IocContainer(IntegrateServiceProvider = false, {|SGIOC109:{{argument}}|})]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC109")).IsEqualTo(message);
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    [Arguments("ThreadSafeStrategy = ThreadSafeStrategy.None")]
    [Arguments("ThreadSafeStrategy = (ThreadSafeStrategy)2")]
    [Arguments("EagerResolveOptions = EagerResolveOptions.None")]
    [Arguments("EagerResolveOptions = (EagerResolveOptions)3")]
    [Arguments("EagerResolveOptions = EagerResolveOptions.Singleton | EagerResolveOptions.Scoped")]
    public async Task SGIOC109_DefinedValue_NotReported(string argument)
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + $$"""
            [IocContainer(IntegrateServiceProvider = false, {{argument}})]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }

    [Test]
    [Arguments("[IocRegister({|SGIOC027:(ServiceLifetime)3|}, ServiceTypes = [typeof(IClock)])] public sealed class Bad : IClock;")]
    [Arguments("[IocRegister({|SGIOC027:lifetime: (ServiceLifetime)(-1)|}, ServiceTypes = [typeof(IClock)])] public sealed class Bad : IClock;")]
    [Arguments("[IocRegisterFor(typeof(SystemClock), {|SGIOC027:(ServiceLifetime)3|}, ServiceTypes = [typeof(IClock)])] public sealed class Mark;")]
    [Arguments("public static class Factories { [IocFactory({|SGIOC027:(ServiceLifetime)3|})] public static IClock Create() => new SystemClock(); }")]
    [Arguments("[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], {|SGIOC027:KeyType = (KeyType)2|}, Key = \"a\")] public sealed class Bad : IClock;")]
    public async Task SGIOC027_UndefinedValueOfARegistration_DeclarationSkippedAsAnErrorNode(string declaration)
    {
        // The skipped declaration is an error node: the dependent reports no SGIOC402
        bool keyed = declaration.Contains("Key =", StringComparison.Ordinal);
        GeneratorTestResult result = await RunAsync(Usings + Clock + $$"""
            {{declaration}}

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer({{(keyed ? "[FromKeyedServices(\"a\")] " : string.Empty)}}IClock clock);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """.Replace("public sealed class Mark;", "[IocContainer(IntegrateServiceProvider = false)] public partial class Mark;", StringComparison.Ordinal));

        await Assert.That(Message(result, "SGIOC027")).EndsWith(keyed ? "is not a defined value of KeyType" : "is not a defined value of ServiceLifetime");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC027_FactoryForWithUndefinedLifetime_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocFactoryFor(nameof(App.Factories.Create), {|SGIOC027:(ServiceLifetime)7|})]
            """ + Clock + """
            public static class Factories { public static IClock Create() => new SystemClock(); }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer(IClock clock);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'7' is not a defined value of ServiceLifetime");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC027_UndefinedLookupMode_ReportedOnTheAttributeAndTheDeclarationSkipped()
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Registered : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer([{|SGIOC027:IocInject(LookupMode = (ServiceKeyLookupMode)3)|}] IClock clock);

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class User(Consumer consumer);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'3' is not a defined value of ServiceKeyLookupMode");
        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("'App.User → consumer' depends on a registration that has an error");
    }

    [Test]
    [Arguments("public sealed class Consumer([IocInject(LookupMode = ServiceKeyLookupMode.InheritKey, {|SGIOC027:KeyType = (KeyType)5|})] IClock clock);")]
    [Arguments("public sealed class Consumer { [{|SGIOC027:IocInject(KeyType = (KeyType)5)|}] public void Init(IClock clock) { } }")]
    [Arguments("public sealed class Consumer { [{|SGIOC027:IocInject(KeyType = (KeyType)5)|}] public Consumer(IClock clock) { } }")]
    public async Task SGIOC027_UndefinedKeyTypeWhereNoKeyIsRead_StillReported(string consumer)
    {
        // With InheritKey, or on a method or a constructor, the generator does not read Key. KeyType is checked anyway
        GeneratorTestResult result = await RunAsync(Usings + Clock + $$"""
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Registered : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            {{consumer}}
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'5' is not a defined value of KeyType");
    }

    [Test]
    public async Task SGIOC027_UndefinedKeyTypeOfInjectMemberOnAMethod_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            [assembly: IocInjectMember(typeof(App.Consumer), nameof(App.Consumer.Init), {|SGIOC027:KeyType = (KeyType)5|})]
            """ + Clock + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Registered : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer { public void Init(IClock clock) { } }
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'5' is not a defined value of KeyType");
    }

    [Test]
    public async Task SGIOC027_InstanceWithUndefinedKeyType_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + """
            public static class Clocks
            {
                [IocInstance({|SGIOC027:KeyType = (KeyType)2|}, Key = "a")]
                public static readonly IClock Utc = new SystemClock();
            }
            """);

        await Assert.That(Message(result, "SGIOC027")).IsEqualTo("'2' is not a defined value of KeyType");
    }

    [Test]
    public async Task SGIOC027_PartialAccessorWithUndefinedLookupMode_ReportedAndNotImplemented()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Usings + Clock + """
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Registered : IClock;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer
            {
                [{|SGIOC027:IocInject(LookupMode = (ServiceKeyLookupMode)9)|}]
                public partial IClock Clock { get; }
            }
            """);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, new() { AllowedInputErrors = new HashSet<string> { "CS9248" } });
        await result.VerifyDiagnosticsAsync(expected);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).DoesNotContain("partial global::App.IClock Clock");
    }

    [Test]
    public async Task SGIOC027_UndefinedLifetimeAndKeyType_BothReportedAndOneErrorNode()
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + """
            [IocRegister({|SGIOC027:(ServiceLifetime)9|}, ServiceTypes = [typeof(IClock)], {|SGIOC027:KeyType = (KeyType)9|}, Key = "a")]
            public sealed class Bad : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer([FromKeyedServices("a")] IClock clock);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).Contains("depends on a registration that has an error");
    }

    [Test]
    public async Task SGIOC109_TwoUndefinedOptions_BothReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + """
            [IocContainer(IntegrateServiceProvider = false, {|SGIOC109:ThreadSafeStrategy = (ThreadSafeStrategy)9|}, {|SGIOC109:EagerResolveOptions = (EagerResolveOptions)8|})]
            public partial class AppContainer;
            """);

        await Assert.That(result.GetGeneratedSource("AppContainer.g.cs")).IsNull();
    }

    [Test]
    [Arguments("ServiceLifetime.Singleton", "KeyType = KeyType.Value, Key = \"a\"", "LookupMode = ServiceKeyLookupMode.ExplicitKey, Key = \"a\"")]
    [Arguments("(ServiceLifetime)2", "KeyType = (KeyType)0, Key = \"a\"", "Key = \"a\"")]
    public async Task SGIOC027_DefinedValues_NotReported(string lifetime, string key, string inject)
    {
        GeneratorTestResult result = await RunAsync(Usings + Clock + $$"""
            [IocRegister({{lifetime}}, ServiceTypes = [typeof(IClock)], {{key}})]
            public sealed class Registered : IClock;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Consumer([IocInject({{inject}})] IClock clock);

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """);

        await result.VerifyCompilableAsync();
    }
}
