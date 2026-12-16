namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// Resolve calls (Analysis.Model.spec, "Resolve calls"): a call that is visible in source is a demand of the complete
/// assembly. It causes generation only, and never a diagnostic.
/// </summary>
public class ResolveCallTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]";

    private const string Services = Usings + """
        namespace App;

        public interface IRepo<T>;
        public interface IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
        public sealed class Repo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "k")]
        public sealed class KeyedRepo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "other")]
        public sealed class OtherRepo<T> : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        // The strongly typed methods of a container do not exist before the generator runs
        AllowedInputErrors = new HashSet<string> { "CS1061", "CS1929", "CS1503" },
        // SGIOC506 has its own tests (OpenRegistrationWithoutDemandTests). A test here closes only some of the open registrations
        DiagnosticOptions = new Dictionary<string, Microsoft.CodeAnalysis.ReportDiagnostic> { ["SGIOC506"] = Microsoft.CodeAnalysis.ReportDiagnostic.Suppress },
    };

    /// <summary>Runs the generator on the services and a class whose method has the statements.</summary>
    private static async Task<GeneratorTestResult> RunAsync(string statements, string members = "")
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + $$"""
                public static class Calls
                {
                    public static void Run(IServiceProvider sp, IKeyedServiceProvider keyed, IIocContainer ioc, object key, Type type)
                    {
                        {{statements}}
                    }
                    {{members}}
                }
                """, Extension],
            Options);
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        return result;
    }

    private static string Container(GeneratorTestResult result) => result.GetGeneratedSource("AppContainer.g.cs")!;

    [Test]
    [Arguments("sp.GetService<IRepo<int>>();")]
    [Arguments("sp.GetRequiredService<IRepo<int>>();")]
    [Arguments("sp.GetService(typeof(IRepo<int>));")]
    [Arguments("sp.GetRequiredService(typeof(IRepo<int>));")]
    [Arguments("sp?.GetService<IRepo<int>>();")]
    [Arguments("ServiceProviderServiceExtensions.GetService<IRepo<int>>(sp);")]
    [Arguments("ServiceProviderServiceExtensions.GetRequiredService(sp, typeof(IRepo<int>));")]
    [Arguments("ServiceProviderServiceExtensions.GetRequiredService(provider: sp, serviceType: typeof(IRepo<int>));")]
    [Arguments("ioc.GetService<IRepo<int>>();")]
    [Arguments("ioc.GetRequiredService<IRepo<int>>();")]
    [Arguments("keyed.GetKeyedService<IRepo<int>>(null);")]
    public async Task ResolveCall_WithoutAKey_ClosesTheRegistrationWithoutAKey(string statement)
    {
        GeneratorTestResult result = await RunAsync(statement);

        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(Container(result)).DoesNotContain("KeyedRepo<global::System.Int32>");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).Contains("AddSingleton<global::App.IRepo<global::System.Int32>>(");
    }

    [Test]
    [Arguments("sp.GetServices<IRepo<int>>();")]
    [Arguments("ioc.GetServices<IRepo<int>>();")]
    [Arguments("sp.GetServices(typeof(IRepo<int>));")]
    [Arguments("ServiceProviderServiceExtensions.GetServices(sp, typeof(IRepo<int>));")]
    public async Task ResolveCall_GetServices_IsADemandForTheCollection(string statement)
    {
        GeneratorTestResult result = await RunAsync(statement);

        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(Container(result)).DoesNotContain("KeyedRepo<global::System.Int32>");
    }

    [Test]
    [Arguments("sp.GetKeyedService<IRepo<int>>(\"k\");")]
    [Arguments("sp.GetRequiredKeyedService<IRepo<int>>(\"k\");")]
    [Arguments("sp.GetKeyedServices<IRepo<int>>(\"k\");")]
    [Arguments("sp.GetRequiredKeyedService(typeof(IRepo<int>), \"k\");")]
    [Arguments("keyed.GetKeyedService(typeof(IRepo<int>), \"k\");")]
    [Arguments("keyed.GetRequiredKeyedService(typeof(IRepo<int>), serviceKey: \"k\");")]
    [Arguments("ioc.GetKeyedService<IRepo<int>>(Constant);")]
    [Arguments("ServiceProviderKeyedServiceExtensions.GetKeyedService<IRepo<int>>(sp, \"k\");")]
    [Arguments("ServiceProviderKeyedServiceExtensions.GetRequiredKeyedService(sp, typeof(IRepo<int>), \"k\");")]
    // Named arguments in another order: the names decide, not the positions
    [Arguments("keyed.GetKeyedService(serviceKey: \"k\", serviceType: typeof(IRepo<int>));")]
    [Arguments("ServiceProviderKeyedServiceExtensions.GetRequiredKeyedService(serviceKey: \"k\", serviceType: typeof(IRepo<int>), provider: sp);")]
    public async Task ResolveCall_WithAConstantKey_ClosesOnlyTheRegistrationWithThatKey(string statement)
    {
        GeneratorTestResult result = await RunAsync(statement, "private const string Constant = \"k\";");

        await Assert.That(Container(result)).Contains("new global::App.KeyedRepo<global::System.Int32>()");
        await Assert.That(Container(result)).DoesNotContain("new global::App.Repo<global::System.Int32>()");
        await Assert.That(Container(result)).DoesNotContain("OtherRepo<global::System.Int32>");
    }

    [Test]
    [Arguments("sp.GetKeyedService<IRepo<int>>(key);")]
    [Arguments("sp.GetRequiredKeyedService(typeof(IRepo<int>), key);")]
    [Arguments("ServiceProviderKeyedServiceExtensions.GetKeyedServices(sp, typeof(IRepo<int>), key);")]
    [Arguments("sp.GetKeyedServices<IRepo<int>>(KeyedService.AnyKey);")]
    [Arguments("ioc.GetKeyedServices<IRepo<int>>(Field);")]
    public async Task ResolveCall_WithAKeyThatIsNotAConstant_ClosesEachKeyedRegistration(string statement)
    {
        GeneratorTestResult result = await RunAsync(statement, "private static readonly string Field = \"k\";");

        await Assert.That(Container(result)).Contains("new global::App.KeyedRepo<global::System.Int32>()");
        await Assert.That(Container(result)).Contains("new global::App.OtherRepo<global::System.Int32>()");
        await Assert.That(Container(result)).DoesNotContain("new global::App.Repo<global::System.Int32>()");
    }

    [Test]
    [Arguments("sp.GetService(type);", "")]
    [Arguments("sp.GetService(typeof(IRepo<>));", "")]
    [Arguments("ServiceProviderServiceExtensions.GetRequiredService(sp, type);", "")]
    // The second argument is the key, and the service type is not a typeof()
    [Arguments("keyed.GetKeyedService(type, typeof(IRepo<int>));", "")]
    [Arguments("keyed.GetKeyedService(serviceKey: typeof(IRepo<int>), serviceType: type);", "")]
    [Arguments("Generic<int>(sp);", "private static void Generic<T>(IServiceProvider sp) { sp.GetService<IRepo<T>>(); sp.GetService<T>(); sp.GetService(typeof(IRepo<T>)); }")]
    [Arguments("new Unrelated().GetService<IRepo<int>>();", "private sealed class Unrelated { public T? GetService<T>() => default; }")]
    [Arguments("sp.GetService<IMissing>(); sp.GetService<Lazy<Lazy<IClock>>>(); sp.GetServices<IMissing>();", "public interface IMissing;")]
    // A dictionary with a duplicate key: SGIOC404 only for a dependency site or IocDiscoverAttribute
    [Arguments("sp.GetService<IReadOnlyDictionary<string, IBoth>>();", "} public interface IBoth; [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = \"same\")] public sealed class BothA : IBoth; [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IBoth)], Key = \"same\")] public sealed class BothB : IBoth; public static class More {")]
    public async Task ResolveCall_OutsideDiscovery_IsIgnoredSilently(string statement, string members)
    {
        GeneratorTestResult result = await RunAsync(statement, members);

        await Assert.That(Container(result)).DoesNotContain("new global::App.Repo<");
    }

    [Test]
    [Arguments("sp.GetServices<Hidden>();")]
    [Arguments("sp.GetService<IReadOnlyList<Hidden>>();")]
    [Arguments("sp.GetService<Lazy<Hidden>>();")]
    [Arguments("sp.GetService<IMissing<Hidden>>();")]
    [Arguments("sp.GetServices<FileOnly[]>();")]
    [Arguments("sp.GetService<IMissing<FileOnly>>();")]
    [Arguments("sp.GetKeyedService<IRepo<FileOnly>>(\"none\");")]
    // Only an open registration without a key matches the type: a dictionary and a KeyValuePair ask for keyed ones
    [Arguments("sp.GetService<IReadOnlyDictionary<string, IPlain<FileOnly>>>();")]
    [Arguments("sp.GetServices<KeyValuePair<string, IPlain<FileOnly>>>();")]
    [Arguments("sp.GetService<KeyValuePair<string, IRepo<FileOnly>>>();")]
    // The type that cannot be named is not a part of the core service type: no registration names it
    [Arguments("sp.GetService<IReadOnlyDictionary<K, IClock>>();")]
    [Arguments("sp.GetServices<KeyValuePair<K, IClock>>();")]
    [Arguments("sp.GetService<IEnumerable<KeyValuePair<K, IClock>>>();")]
    [Arguments("sp.GetService<IReadOnlyDictionary<FileKey, IRepo<int>>>();")]
    [Arguments("sp.GetService<Func<Hidden, IClock>>();")]
    // The type that cannot be named is a type argument of a containing type
    [Arguments("sp.GetServices<Box<Hidden>.Item>();")]
    [Arguments("sp.GetServices<Box<FileOnly>.Item>();")]
    [Arguments("sp.GetService<IReadOnlyDictionary<Box<Hidden>.E, IClock>>();")]
    [Arguments("sp.GetService<Lazy<Box<Hidden>.Item>>();")]
    // The type of the key cannot be named: all keyed
    [Arguments("sp.GetKeyedServices<IClock>(Box<Hidden>.E.A);")]
    [Arguments("sp.GetKeyedServices<IClock>(K.A);")]
    [Arguments("sp.GetKeyedServices<IClock>(FileKey.A);")]
    [Arguments("sp.GetKeyedService<Lazy<IClock>>(K.A);")]
    public async Task ResolveCall_TypeThatGeneratedCodeCannotNameWithoutARegistration_IsIgnored(string statement)
    {
        // RunAsync checks that there is no diagnostic and that the output compiles
        GeneratorTestResult result = await RunAsync(statement, """
            private sealed class Hidden;
            private enum K { A }
            }

            public interface IMissing<T>;
            public interface IPlain<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPlain<>)])]
            public sealed class Plain<T> : IPlain<T>;

            public class Box<T> { public class Item; public enum E { A } }
            file enum FileKey { A }

            file sealed class FileOnly
            {
            """);

        foreach(string name in (string[])["Hidden", "FileOnly", "FileKey", "Calls.K"])
        {
            await Assert.That(Container(result)).DoesNotContain(name);
            await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!).DoesNotContain(name);
        }
    }

    [Test]
    [Arguments("IRepo<Hidden>", "global::App.Repo<global::App.Calls.Hidden>")]
    [Arguments("IRepo<Box<Hidden>.Item>", "global::App.Repo<global::App.Box<global::App.Calls.Hidden>.Item>")]
    public async Task ResolveCall_PrivateTypeInTheCoreThatARegistrationMatches_IsGenerated(string type, string closed)
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + $$"""
                public class Box<T> { public class Item; }

                public static class Calls
                {
                    public static void Run(IServiceProvider sp) => sp.GetService<{{type}}>();

                    private sealed class Hidden;
                }
                """, Extension],
            Options);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(Container(result)).Contains(closed);
        await result.VerifyHasCompilationErrorsAsync();
    }

    [Test]
    public async Task ResolveCall_PrivateTypeThatARegistrationMatches_IsGeneratedAndTheCompilerReportsIt()
    {
        // The same as for a dependency site: an inaccessible type is an error that the compiler reports
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + """
                public static class Calls
                {
                    public static void Run(IServiceProvider sp) => sp.GetService<IRepo<Hidden>>();

                    private sealed class Hidden;
                }
                """, Extension],
            Options);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(Container(result)).Contains("new global::App.Repo<global::App.Calls.Hidden>()");
        await result.VerifyHasCompilationErrorsAsync();
    }

    [Test]
    [Arguments("sp.GetService<{|SGIOC004:IRepo<FileOnly>|}>();", "'App.IRepo<App.FileOnly>' cannot be a service type of 'App.Repo<>': it uses a file type")]
    [Arguments("sp.GetService(typeof({|SGIOC004:IRepo<FileOnly>|}));", "'App.IRepo<App.FileOnly>' cannot be a service type of 'App.Repo<>': it uses a file type")]
    [Arguments("ServiceProviderServiceExtensions.GetRequiredService(sp, typeof({|SGIOC004:IRepo<FileOnly>|}));", "'App.IRepo<App.FileOnly>' cannot be a service type of 'App.Repo<>': it uses a file type")]
    [Arguments("sp.GetKeyedServices<{|SGIOC004:IRepo<FileOnly>|}>(\"k\");", "'App.IRepo<App.FileOnly>' cannot be a service type of 'App.KeyedRepo<> (Key: \"k\")': it uses a file type")]
    [Arguments("sp.GetService<{|SGIOC004:Lazy<IRepo<FileOnly>>|}>();", "'System.Lazy<App.IRepo<App.FileOnly>>' cannot be a service type of 'App.Repo<>': it uses a file type")]
    [Arguments("sp.GetService<{|SGIOC004:IRepo<Box<FileOnly>.Item>|}>();", "'App.IRepo<App.Box<App.FileOnly>.Item>' cannot be a service type of 'App.Repo<>': it uses a file type")]
    // A dictionary or a collection of KeyValuePair without a key asks for all keyed registrations, as in closing
    [Arguments("sp.GetService<{|SGIOC004:IReadOnlyDictionary<string, IRepo<FileOnly>>|}>();", "'System.Collections.Generic.IReadOnlyDictionary<string, App.IRepo<App.FileOnly>>' cannot be a service type of 'App.KeyedRepo<> (Key: \"k\")': it uses a file type")]
    [Arguments("sp.GetServices<{|SGIOC004:KeyValuePair<string, IRepo<FileOnly>>|}>();", "'System.Collections.Generic.KeyValuePair<string, App.IRepo<App.FileOnly>>' cannot be a service type of 'App.KeyedRepo<> (Key: \"k\")': it uses a file type")]
    public async Task SGIOC004_ResolveCallWithAFileTypeThatAnOpenRegistrationMatches_Reported(string statement, string message)
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Services + $$"""
            public static class Calls
            {
                public static void Run(IServiceProvider sp) { {{statement}} }
            }

            public class Box<T> { public class Item; }
            file sealed class FileOnly;
            """, Extension]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture)).IsEqualTo(message);
        await Assert.That(Container(result)).DoesNotContain("FileOnly");
    }

    [Test]
    public async Task SGIOC004_ResolveCallWithAFileTypeThatAGenericFactoryMatches_Reported()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Services + """
            public interface IMade<T>;
            public sealed class Made<T> : IMade<T>;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IMade<T> Create<T>() => new Made<T>();
            }

            public static class Calls
            {
                public static void Run(IServiceProvider sp) { sp.GetService<{|SGIOC004:IMade<FileOnly>|}>(); }
            }

            file sealed class FileOnly;
            """, Extension]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);

        await result.VerifyDiagnosticsAsync(expected);
        string message = result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        await Assert.That(message).StartsWith("'App.IMade<App.FileOnly>' cannot be a service type of 'App.Factories.Create");
        await Assert.That(message).EndsWith(": it uses a file type");
        await Assert.That(Container(result)).DoesNotContain("FileOnly");
    }

    [Test]
    [Arguments("sp.GetService<Func<int, Foo>>();")]
    [Arguments("sp.GetKeyedService<Func<int, KeyedFoo>>(\"k\");")]
    [Arguments("sp.GetKeyedService<Func<int, KeyedFoo>>(key);")]
    public async Task ResolveCall_FuncWithArguments_MapsTheParameterOfItsTarget(string statement)
    {
        // Without the call, 'x' is a missing dependency of its type (SGIOC402): RunAsync checks that there is no diagnostic
        GeneratorTestResult result = await RunAsync(statement, """
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Foo(int x);

            [IocRegister(ServiceLifetime.Transient, Key = "k")]
            public sealed class KeyedFoo(int x, IClock clock);

            public static class Other
            {
                public static void Run(IServiceProvider sp) { sp.GetService<Func<int, Foo>>(); sp.GetKeyedService<Func<int, KeyedFoo>>("k"); }
            """);

        await Assert.That(Container(result)).Contains("typeof(global::System.Func<global::System.Int32, global::App.Foo>)");
    }

    [Test]
    public async Task SGIOC004_ResolveCallWithAFileType_SeesTheOpenRegistrationOfAnExplicitOnlyContainer()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Usings + """
            namespace App;

            public interface ILocal<T>;
            public sealed class Local<T> : ILocal<T>;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Local<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(ILocal<>)])]
            public partial class Isolated;

            public static class Calls
            {
                public static void Run(IServiceProvider sp) => sp.GetService<{|SGIOC004:ILocal<FileOnly>|}>();
            }

            file sealed class FileOnly;
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);

        await result.VerifyDiagnosticsAsync(expected);
    }

    [Test]
    public async Task ResolveCall_FileTypeThatTheConstraintExcludes_IsIgnored()
    {
        // FileOnly is a class: closing does not derive Strict<FileOnly>, so the call is like a call without a registration
        GeneratorTestResult result = await RunAsync("sp.GetService<IStrict<FileOnly>>(); sp.GetService<IStrict<FileValue>>();", """
            }

            public interface IStrict<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStrict<>)])]
            public sealed class Strict<T> : IStrict<T> where T : struct, IDisposable;

            file sealed class FileOnly : IDisposable { public void Dispose() { } }
            file struct FileValue;

            public static class More
            {
            """);

        await Assert.That(Container(result)).DoesNotContain("Strict<");
    }

    [Test]
    public async Task SGIOC004_ResolveCallWithAFileTypeThatFitsTheConstraint_Reported()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse([Services + """
            public interface IStrict<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStrict<>)])]
            public sealed class Strict<T> : IStrict<T> where T : struct, IDisposable;

            public static class Calls
            {
                public static void Run(IServiceProvider sp) => sp.GetService<{|SGIOC004:IStrict<FileValue>|}>();
            }

            file struct FileValue : IDisposable { public void Dispose() { } }
            """]);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed, Options);

        await result.VerifyDiagnosticsAsync(expected);
    }

    [Test]
    public async Task ResolveCall_FuncWithArguments_WhoseTargetIsComplete_IsInTheLookupTable()
    {
        GeneratorTestResult result = await RunAsync("sp.GetService<Func<IClock, Foo>>();", """
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Foo(IClock clock, Clock other);

            public static class More
            {
            """);

        await Assert.That(Container(result)).Contains("typeof(global::System.Func<global::App.IClock, global::App.Foo>)");
    }

    [Test]
    public async Task ResolveCall_FuncWithArguments_WhoseOtherParameterIsMissing_IsNotInTheLookupTable()
    {
        // The site Func<int, Bar> maps 'x', so Bar itself does not report it. The call maps only 'clock': its Func
        // would throw for 'x' each time, so it is not generated. RunAsync checks that there is no diagnostic
        GeneratorTestResult result = await RunAsync("sp.GetService<Func<IClock, Bar>>();", """
            }

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Bar(IClock clock, int x);

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class User(Func<int, Bar> create);

            public static class More
            {
            """);

        await Assert.That(Container(result)).Contains("typeof(global::System.Func<global::System.Int32, global::App.Bar>)");
        await Assert.That(Container(result)).DoesNotContain("typeof(global::System.Func<global::App.IClock, global::App.Bar>)");
    }

    [Test]
    [Arguments("IClock clock", "Func<IClock, KeyedBar>", "global::System.Func<global::App.IClock, global::App.KeyedBar>")]
    [Arguments("int x", "Func<int, KeyedBar>", "global::System.Func<global::System.Int32, global::App.KeyedBar>")]
    public async Task ResolveCall_FuncWhoseTargetHasAServiceKeyParameter_IsGenerated(string parameter, string func, string emitted)
    {
        // The generator supplies a [ServiceKey] parameter: it is not a parameter that the Func cannot resolve
        GeneratorTestResult result = await RunAsync($"sp.GetKeyedService<{func}>(\"k\");", $$"""
            }

            [IocRegister(ServiceLifetime.Transient, Key = "k")]
            public sealed class KeyedBar({{parameter}}, [ServiceKey] string key);

            public static class More
            {
            """);

        await Assert.That(Container(result)).Contains($"typeof({emitted})");
    }

    [Test]
    public async Task ResolveCall_TwoFuncsWithTheSameMissingParameter_AreBothIgnored()
    {
        GeneratorTestResult result = await RunAsync("sp.GetService<Func<IClock, Bar>>(); sp.GetService<Func<IOther, Bar>>();", """
            }

            public interface IOther;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOther)])]
            public sealed class Other : IOther;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Bar(IClock clock, IOther other, int x);

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class User(Func<int, Bar> create);

            public static class More
            {
            """);

        await Assert.That(Container(result)).DoesNotContain("typeof(global::System.Func<global::App.IClock, global::App.Bar>)");
        await Assert.That(Container(result)).DoesNotContain("typeof(global::System.Func<global::App.IOther, global::App.Bar>)");
    }

    [Test]
    public async Task ResolveCall_FuncsThatCannotResolveTheParameterOfEachOther_MapNothing()
    {
        // Each call is ignored, so the target reports its missing dependencies as without the calls
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Services + """
            public interface IMissing;

            [IocRegister(ServiceLifetime.Transient)]
            public sealed class Bar(IMissing missing, int x);

            public static class Calls
            {
                public static void Run(IServiceProvider sp) { sp.GetService<Func<IMissing, Bar>>(); sp.GetService<Func<int, Bar>>(); }
            }
            """], Options);

        await Assert.That(result.ReportedDiagnostics.Count(static d => d.Id == "SGIOC402")).IsEqualTo(2);
        await Assert.That(result.ReportedDiagnostics.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ResolveCall_UnrelatedEdit_DoesNotRunAnalysisAgain()
    {
        GeneratorTestResult first = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + "public static class Calls { public static void Run(IServiceProvider sp, object key) { sp.GetService<IRepo<int>>(); sp.GetKeyedService<Lazy<IClock>>(key); } }", Extension, "namespace Other; public class A { }"],
            new() { GlobalOptions = Options.GlobalOptions, TrackSteps = true });
        await Assert.That(IncrementalTestHelper.FindForbiddenValues(first, TrackingNames.ResolveCalls, TrackingNames.Views, TrackingNames.Analysis)).IsEmpty();

        GeneratorTestResult second = IncrementalTestHelper.RunAgainWithEdit(first, 2, "namespace Other; public class A { public int B; }");

        await IncrementalTestHelper.VerifyNotRunAgainAsync(second, TrackingNames.ResolveCalls, TrackingNames.Views, TrackingNames.Analysis);
    }

    [Test]
    public async Task ResolveCall_OnAContainerClassBeforeItsMethodsExist_IsADemand()
    {
        GeneratorTestResult result = await RunAsync("""
            AppContainer container = new();
            container.GetRequiredService<IRepo<int>>();
            container.GetKeyedService<IRepo<long>>("k");
            container.GetServices<IRepo<string>>();
            """);

        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(Container(result)).Contains("new global::App.KeyedRepo<global::System.Int64>()");
        await Assert.That(Container(result)).DoesNotContain("new global::App.Repo<global::System.Int64>()");
        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.String>()");
    }

    [Test]
    public async Task ResolveCall_StaticFormWithAContainerAsTheProvider_IsADemand()
    {
        // The container implements IServiceProvider in its generated part, so the call does not bind during analysis
        GeneratorTestResult result = await RunAsync("""
            AppContainer container = new();
            ServiceProviderServiceExtensions.GetRequiredService(container, typeof(IRepo<int>));
            ServiceProviderKeyedServiceExtensions.GetKeyedService<IRepo<long>>(container, "k");
            ServiceProviderServiceExtensions.GetServices<IRepo<string>>(provider: container);
            ServiceProviderKeyedServiceExtensions.GetRequiredKeyedService(serviceKey: "other", serviceType: typeof(IRepo<short>), provider: container);
            """);

        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.Int32>()");
        await Assert.That(Container(result)).Contains("new global::App.KeyedRepo<global::System.Int64>()");
        await Assert.That(Container(result)).DoesNotContain("new global::App.Repo<global::System.Int64>()");
        await Assert.That(Container(result)).Contains("new global::App.Repo<global::System.String>()");
        await Assert.That(Container(result)).Contains("new global::App.OtherRepo<global::System.Int16>()");
        await Assert.That(Container(result)).DoesNotContain("new global::App.KeyedRepo<global::System.Int16>()");
    }

    [Test]
    [Arguments("ServiceProviderServiceExtensions.GetRequiredService(new NotAProvider(), typeof(IRepo<int>));")]
    [Arguments("ServiceProviderServiceExtensions.GetService<IRepo<int>>(new NotAProvider());")]
    // The container is the key, not the provider
    [Arguments("ServiceProviderKeyedServiceExtensions.GetKeyedService<IRepo<int>>(new NotAProvider(), new AppContainer());")]
    public async Task ResolveCall_StaticFormThatDoesNotBindWithAProviderThatIsNotAContainer_IsIgnored(string statement)
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + $$"""
                public sealed class NotAProvider;

                public static class Calls
                {
                    public static void Run() { {{statement}} }
                }
                """, Extension],
            Options);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(Container(result)).DoesNotContain("Repo<global::System.Int32>");
    }

    [Test]
    public async Task ResolveCall_UserStaticMethodWithoutParametersThatDoesNotBind_IsIgnored()
    {
        // A static method called on an instance (CS0176) does not bind, and it is a candidate without parameters
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            [Services + """
                public sealed class Locator
                {
                    public static T GetRequiredService<T>() => default!;
                }

                public static class Calls
                {
                    public static void Run() { new Locator().GetRequiredService<IRepo<int>>(); }
                }
                """, Extension],
            new GeneratorRunOptions { GlobalOptions = Options.GlobalOptions, AllowedInputErrors = new HashSet<string> { "CS0176" }, DiagnosticOptions = Options.DiagnosticOptions });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await Assert.That(Container(result)).DoesNotContain("Repo<global::System.Int32>");
    }

    [Test]
    public async Task ResolveCall_WrapperType_IsInTheLookupTableAndRegistered()
    {
        GeneratorTestResult result = await RunAsync("sp.GetService<Lazy<IClock>>(); sp.GetRequiredService<IReadOnlyList<IClock>>();");

        await Assert.That(Container(result)).Contains("typeof(global::System.Lazy<global::App.IClock>)");
        await Assert.That(Container(result)).Contains("typeof(global::System.Collections.Generic.IReadOnlyList<global::App.IClock>)");
        string extension = result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")!;
        await Assert.That(extension).Contains("<global::System.Lazy<global::App.IClock>>(");
        await Assert.That(extension).Contains("<global::System.Collections.Generic.IReadOnlyList<global::App.IClock>>(");
    }

    [Test]
    public async Task ResolveCall_AlsoBelongsToAnExplicitOnlyContainer()
    {
        GeneratorTestResult result = await RunAsync("sp.GetService<IRepo<int>>();", """
            }

            public sealed class Local<T> : IRepo<T>;

            [IocContainer(IntegrateServiceProvider = false, ExplicitOnly = true)]
            [IocRegisterFor(typeof(Local<>), ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)])]
            public partial class Isolated
            {
            """);

        // The container generates only for the registrations that it has (Semantics.spec, "Registration scope")
        string isolated = result.GetGeneratedSource("Isolated.g.cs")!;
        await Assert.That(isolated).Contains("new global::App.Local<global::System.Int32>()");
        await Assert.That(isolated).DoesNotContain("global::App.Repo<");
    }

    [Test]
    public async Task Generator_ResolveCalls_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Services + """
                public static class Calls
                {
                    public static void Run(IServiceProvider sp, object key)
                    {
                        sp.GetService<IRepo<int>>();
                        sp.GetKeyedService<IRepo<long>>(key);
                        sp.GetServices<IRepo<string>>();
                        sp.GetService<Lazy<IClock>>();
                    }
                }
                """, Extension],
            Options);
}
