using System.Globalization;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// A key in the module output must be accessible from other assemblies (Module.Output.spec, "Checks on the module
/// side"; Diagnostics.spec, SGIOC105).
/// </summary>
public class ModuleKeyTests
{
    private const string Usings = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Types = """
        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface IClock;

            internal enum Color { Red, Green }

            public enum Size { Small }

            public static class Keys
            {
                public static readonly string Public = "public";
                internal static readonly string Internal = "internal";
            }

            internal static class HiddenKeys
            {
                public static readonly string Main = "main";
            }
        }

        """;

    private static async Task<GeneratorTestResult> RunAsync(string source)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(source);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);
        await result.VerifyDiagnosticsAsync(expected);
        return result;
    }

    private static string Message(GeneratorTestResult result) => result.ReportedDiagnostics.First(static d => d.Id == "SGIOC105").GetMessage(CultureInfo.InvariantCulture);

    [Test]
    [Arguments("Key = Color.Red", "(Mod.Color)0")]
    [Arguments("KeyType = KeyType.Csharp, Key = nameof(Keys.Internal)", "Mod.Keys.Internal")]
    [Arguments("KeyType = KeyType.Csharp, Key = nameof(HiddenKeys.Main)", "Mod.HiddenKeys.Main")]
    public async Task SGIOC105_RegistrationKey_ReportedOnTheAttributeAndNotGenerated(string key, string display)
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + $$"""
            namespace Mod
            {
                [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], {{key}})|}]
                public sealed class Clock : IClock;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo($"Key '{display}' of 'Mod.Clock' is not accessible from other assemblies");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC105_KeyOfADependency_ReportedOnTheSite()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Size.Small)]
                public sealed class Clock : IClock;

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Service({|SGIOC105:[FromKeyedServices(Color.Green)] IClock? clock = null|});
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Color)1' of 'Mod.Service.clock' is not accessible from other assemblies");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC105_KeyOfADemand_ReportedOnTheAttributeOrTheKeyArgument()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: {|SGIOC105:IocDiscover(typeof(Mod.IClock), Key = Mod.Color.Red)|}]\n" + Types + """
            namespace Mod
            {
                public static class Code
                {
                    public static object? Get(IServiceProvider sp) => sp.GetKeyedService<IClock>({|SGIOC105:Color.Green|});
                }
            }
            """);

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).OrderBy(static m => m, StringComparer.Ordinal))
            .IsEquivalentTo(["Key '(Mod.Color)0' of 'Mod.IClock' is not accessible from other assemblies", "Key '(Mod.Color)1' of 'Mod.IClock' is not accessible from other assemblies"]);
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC105_KeyOfAnUnnameableResolveCall_ReportedOnTheKeyArgument()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                public class Outer
                {
                    private sealed class Hidden;

                    public static object? Get(IServiceProvider sp) => sp.GetKeyedService<Hidden>({|SGIOC105:Color.Red|});
                }
            }
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC105_KeyOfADecoratorDependency_ReportedOnTheParameterOfTheDecorator()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                public interface ILog;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Decorators = [typeof(LoggingClock)])]
                public sealed class Clock : IClock;

                public sealed class LoggingClock(IClock inner, {|SGIOC105:[FromKeyedServices(Color.Red)] ILog? log = null|}) : IClock;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Color)0' of 'Mod.LoggingClock.log' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_KeyOfAGenericDecoratorDependency_NamedAsInTypeof()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Mod.IHandler<int>))]\n" + Types + """
            namespace Mod
            {
                public interface IHandler<T>;
                public interface ILog;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Decorators = [typeof(LoggingHandler<>)])]
                public sealed class Handler<T> : IHandler<T>;

                public sealed class LoggingHandler<T>(IHandler<T> inner, {|SGIOC105:[FromKeyedServices(Color.Red)] ILog? log = null|}) : IHandler<T>;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Color)0' of 'Mod.LoggingHandler<>.log' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_KeyOfAnInjectedMember_ReportedOnTheMember()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Service
                {
                    {|SGIOC105:[IocInject(Key = Color.Red)] public IClock? Clock { get; set; } = null;|}
                }
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Color)0' of 'Mod.Service.Clock' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_OpenRegistrationClosedTwice_ReportedOnce()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Mod.IHandler<int>))]\n[assembly: IocDiscover(typeof(Mod.IHandler<string>))]\n" + Types + """
            namespace Mod
            {
                public interface IHandler<T>;

                [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Key = Color.Red)|}]
                public sealed class Handler<T> : IHandler<T>;

                // The site with InheritKey has the key of the definition: it is reported only at the registration
                [IocRegister(ServiceLifetime.Singleton, Key = Color.Red)]
                public sealed class User([IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] IHandler<int>? handler = null);
            }
            """.Replace("[IocRegister(ServiceLifetime.Singleton, Key = Color.Red)]", "[{|SGIOC105:IocRegister(ServiceLifetime.Singleton, Key = Color.Red)|}]"));

        await Assert.That(string.Join(" | ", result.ReportedDiagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).OrderBy(static m => m, StringComparer.Ordinal)))
            .IsEqualTo("Key '(Mod.Color)0' of 'Mod.Handler<>' is not accessible from other assemblies | Key '(Mod.Color)0' of 'Mod.User' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_NestedOpenRegistration_NamedAsInTypeof()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Mod.IHandler<int>))]\n" + Types + """
            namespace Mod
            {
                public interface IHandler<T>;

                public class Outer
                {
                    [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Key = Color.Red)|}]
                    public sealed class Inner<T> : IHandler<T>;
                }
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Color)0' of 'Mod.Outer.Inner<>' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_SameKeyOnTwoAttributes_ReportedOnEach()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: {|SGIOC105:IocRegisterFor(typeof(Mod.Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(System.IDisposable)], Key = Mod.Color.Red)|}]\n" + Types + """
            namespace Mod
            {
                [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Color.Red)|}]
                public sealed class Clock : IClock, IDisposable
                {
                    public void Dispose() { }
                }
            }
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    [Arguments("protected static readonly string Key = \"k\";")]
    [Arguments("protected internal static readonly string Key = \"k\";")]
    [Arguments("public static string Key { internal get; set; } = \"k\";")]
    public async Task SGIOC105_MemberThatIsNotPublic_Reported(string member)
    {
        // The registration derives from the holder, so that nameof can name a protected member
        GeneratorTestResult result = await RunAsync(Usings + Types + $$"""
            namespace Mod
            {
                public class KeyHolder
                {
                    {{member}}
                }

                [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], KeyType = KeyType.Csharp, Key = nameof(Key))|}]
                public sealed class Clock : KeyHolder, IClock;
            }
            """);

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC105_PublicEnumNestedInAnInternalType_Reported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                internal static class Holder
                {
                    public enum Kind { A }
                }

                [{|SGIOC105:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Holder.Kind.A)|}]
                public sealed class Clock : IClock;
            }
            """);

        await Assert.That(Message(result)).IsEqualTo("Key '(Mod.Holder.Kind)0' of 'Mod.Clock' is not accessible from other assemblies");
    }

    [Test]
    public async Task SGIOC105_ConstantOfAnInternalType_IsAValueKeyAndNotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                internal static class Constants
                {
                    public const string Main = "main";
                }

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], KeyType = KeyType.Csharp, Key = nameof(Constants.Main))]
                public sealed class Clock : IClock;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC105_AccessibleKeys_NotReportedAndGenerated()
    {
        GeneratorTestResult result = await RunAsync(Usings + "[assembly: IocDiscover(typeof(Mod.IClock), Key = Mod.Size.Small)]\n" + Types + """
            namespace Mod
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], KeyType = KeyType.Csharp, Key = nameof(Keys.Public))]
                public sealed class Clock : IClock;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Size.Small)]
                public sealed class SmallClock : IClock;

                [IocRegister(ServiceLifetime.Singleton)]
                public sealed class Service([FromKeyedServices(Size.Small)] IClock clock);
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNotNull();
    }

    [Test]
    public async Task SGIOC105_NoModule_NotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + """
            namespace Mod
            {
                public interface IClock;

                internal enum Color { Red }

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Color.Red)]
                public sealed class Clock : IClock;
            }
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
    }

    [Test]
    public async Task SGIOC105_KeyOnAnExplicitOnlyContainer_NotInTheModuleOutputAndNotReported()
    {
        GeneratorTestResult result = await RunAsync(Usings + Types + """
            namespace Mod
            {
                [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                [IocRegisterFor(typeof(Clock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)], Key = Color.Red)]
                public partial class AppContainer;

                public sealed class Clock : IClock;
            }
            """);

        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNotNull();
    }
}
