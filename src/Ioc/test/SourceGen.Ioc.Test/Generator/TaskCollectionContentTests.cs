using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The content of a collection of <c>Task&lt;S&gt;</c> at run time, when some services do not come from the assembly
/// that asks for it (ServiceCollection.Output.spec, "Wrapper types and collections"; ADR IocRewrite/0031). The tests run
/// the generated service collection extension.
/// </summary>
public class TaskCollectionContentTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Contracts = "namespace Contracts; public interface IService; public sealed class UserService : IService;";

    private const string Extension = "[assembly: IocServiceCollectionExtensions(Name = \"App\")]\n";

    // Calls only the method of the final assembly
    private const string Host = """
        using System.Linq;
        using System.Threading.Tasks;
        using App;
        using Microsoft.Extensions.DependencyInjection;

        public static class Host
        {
            public static async Task<string> RunAsync(bool registersService)
            {
                ServiceCollection services = new();
                if(registersService)
                {
                    services.AddSingleton<Contracts.IService, Contracts.UserService>();
                }

                services.AddApp();
                await using ServiceProvider provider = services.BuildServiceProvider();
                Contracts.IService[] all = await Task.WhenAll(provider.GetRequiredService<Consumer>().All);
                return string.Join(", ", all.Select(static s => s.GetType().Name).Order());
            }
        }
        """;

    private static string Service(string name, string? key, bool isAsync) => $$"""

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Contracts.IService)]{{(key is null ? "" : $", Key = \"{key}\"")}})]
        public sealed class {{name}} : Contracts.IService
        {
            {{(isAsync ? "[IocInject] public Task InitAsync() => Task.CompletedTask;" : "")}}
        }
        """;

    private static string Consumer(string? key) => $$"""

        [IocRegister(ServiceLifetime.Transient)]
        public sealed class Consumer({{(key is null ? "" : $"[IocInject(Key = \"{key}\")] ")}}IEnumerable<Task<Contracts.IService>> all)
        {
            public IEnumerable<Task<Contracts.IService>> All => all;
        }
        """;

    private static ReferencedAssembly Compile(string name, string source, params ReferencedAssembly[] references)
        => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions
        {
            AssemblyName = name,
            References = references.Select(static r => r.Image),
            GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = name },
        });

    /// <summary>Loads the assemblies and the host, and gives the names of the services in the collection of the consumer.</summary>
    private static async Task<string> RunAsync(bool registersService, params ReferencedAssembly[] assemblies)
    {
        AssemblyLoadContext context = new(nameof(TaskCollectionContentTests), isCollectible: true);
        Dictionary<string, Assembly> loaded = [];
        context.Resolving += (_, name) => loaded.GetValueOrDefault(name.Name!);
        try
        {
            foreach(ReferencedAssembly assembly in assemblies.Append(Compile("Host", Host, assemblies)))
            {
                using MemoryStream stream = new();
                await Assert.That(assembly.Result.OutputCompilation.Emit(stream).Success).IsTrue();
                stream.Position = 0;
                loaded[assembly.Result.OutputCompilation.AssemblyName!] = context.LoadFromStream(stream);
            }

            return await (Task<string>)loaded["Host"].GetType("Host")!.GetMethod("RunAsync")!.Invoke(null, [registersService])!;
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    [Arguments(null, true)]
    [Arguments(null, false)]
    [Arguments("k", true)]
    [Arguments("k", false)]
    public async Task ServiceCollectionExtension_ImportedModuleHasTheOtherKindOfCandidate_CollectionOfTasksHasBoth(string? key, bool isModuleAsync)
    {
        ReferencedAssembly contracts = Compile("Contracts", Contracts);
        ReferencedAssembly lib = Compile("Lib", Usings + "namespace Lib;\n" + Service("LibService", key, isModuleAsync) + "\n[IocModule] public partial class LibModule;", contracts);
        ReferencedAssembly app = Compile(
            "App",
            Usings + "[assembly: IocImportModule(typeof(Lib.LibModule))]\n" + Extension + "namespace App;\n" + Service("AppService", key, !isModuleAsync) + Consumer(key),
            contracts,
            lib);

        await Assert.That(await RunAsync(registersService: false, contracts, lib, app)).IsEqualTo("AppService, LibService");
    }

    [Test]
    [Arguments(false, "AppService, UserService")]
    [Arguments(true, "AppService")]
    public async Task ServiceCollectionExtension_ServiceThatTheUserRegisters_InTheCollectionOfTasksOnlyWithoutAnAsynchronousCandidate(bool isAsync, string expected)
    {
        ReferencedAssembly contracts = Compile("Contracts", Contracts);
        ReferencedAssembly app = Compile("App", Usings + Extension + "namespace App;\n" + Service("AppService", null, isAsync) + Consumer(null), contracts);

        await Assert.That(await RunAsync(registersService: true, contracts, app)).IsEqualTo(expected);
    }
}
