using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The generated code compiles with C# 13, the lowest language version that it supports (SPEC.spec, "Language version
/// of the generated code"; ADR IocRewrite/0034). The other tests use the preview version.
/// </summary>
public class LanguageVersionTests
{
    private const string Library = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        [assembly: IocDiscover(typeof(Func<Lib.ICache>))]

        namespace Lib;

        public interface IClock;
        public interface ILog;
        public interface IRepo<T>;
        public interface IViewer<T> where T : allows ref struct;
        internal interface ICache;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICache)])]
        internal sealed class Cache : ICache;

        // An internal asynchronous definition with a decorator, an optional dependency, and dependencies of an internal type
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(ILog)], Key = "main", Decorators = [typeof(LogDecorator)])]
        internal sealed class Log(IClock clock, Lazy<ICache> cache, Func<ICache> caches, IRepo<string>? repo = null) : ILog
        {
            [IocInject] public Task InitAsync() => Task.CompletedTask;
        }

        public sealed class LogDecorator(ILog inner, [ServiceKey] string? key = null) : ILog;

        // Generic entries, a generic decorator, and a copied 'allows ref struct'
        [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Logging<>)])]
        public sealed class Repo<T>(IClock clock) : IRepo<T>;

        public sealed class Logging<T>(IRepo<T> inner) : IRepo<T>;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IViewer<>)])]
        public sealed class Viewer<T> : IViewer<T> where T : allows ref struct;

        [IocModule]
        public partial class LibModule;
        """;

    private const string CompositionRoot = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocServiceCollectionExtensions(Name = "App")]

        namespace App;

        public interface IService;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)], Decorators = [typeof(ServiceDecorator)])]
        public sealed class Service(
            Lib.IClock clock,
            IEnumerable<Lib.IRepo<int>> repos,
            Func<Lib.IClock> clocks,
            Lazy<Lib.IViewer<int>> viewer,
            [FromKeyedServices("main")] Task<Lib.ILog> log) : IService;

        public sealed class ServiceDecorator(IService inner) : IService;

        // The default strategy uses locks
        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer
        {
            public partial IService Service { get; }
            [IocInject(Key = "main")] public partial Task<Lib.ILog> Log { get; }
            public partial Lib.IRepo<string> Strings { get; }
        }

        [IocContainer(ThreadSafeStrategy = ThreadSafeStrategy.CompareExchange)]
        public partial class FallbackContainer
        {
            public partial IService Service { get; }
        }
        """;

    private static readonly GeneratorRunOptions Options = new()
    {
        LanguageVersion = LanguageVersion.CSharp13,
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
    };

    [Test]
    public async Task Module_CSharp13_GeneratedCodeCompiles()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(Library, Options with { AssemblyName = "Lib" });

        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNotNull();
        await Assert.That(result.ReportedDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task CompositionRoot_CSharp13_GeneratedCodeCompiles()
    {
        ReferencedAssembly library = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(Library, Options with { AssemblyName = "Lib" });
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            CompositionRoot,
            Options with { References = [library.Image], AllowedInputErrors = new HashSet<string> { "CS9248" } });

        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("App.FallbackContainer.g.cs")).IsNotNull();
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).IsNotNull();
        await Assert.That(result.ReportedDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        // The features of C# 13 that the test guards
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).Contains("lock(__scopedLock)");
        await Assert.That(result.GetGeneratedSource("AppServiceCollectionExtensions.g.cs")).Contains("params global::System.ReadOnlySpan<string> tags");
        await result.VerifyCompilableAsync();
    }
}
