using SourceGen.Ioc;
using SourceGen.Ioc.TestAot.Module;
using SourceGen.Ioc.TestCase;

// The service collection extension sees only the imports of the assembly scope. Each registration of the module has
// ModuleTags.Module, so no ordinary container of this assembly includes the module
[assembly: IocImportModule(typeof(TestCaseModule))]
[assembly: IocRegisterFor(typeof(HostClock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IHostClock)], Tags = [ModuleTags.Module])]

namespace SourceGen.Ioc.TestAot.Module;

public sealed class HostClock : IHostClock;

public sealed class HostExtra : IHostExtra;

/// <summary>Imports the module without a fallback provider. It registers the dependency that the module requires.</summary>
[IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.None)]
[IocImportModule(typeof(TestCaseModule))]
[IocRegisterFor(typeof(HostClock), ServiceLifetime.Singleton, ServiceTypes = [typeof(IHostClock)])]
public partial class ModuleContainer;

/// <summary>Imports the module with a fallback provider, which supplies the dependencies that the module does not register.</summary>
[IocContainer(ExplicitOnly = true, EagerResolveOptions = EagerResolveOptions.None)]
[IocImportModule(typeof(TestCaseModule))]
public partial class ModuleFallbackContainer;

/// <summary>The composition roots that import the module.</summary>
public enum ModuleOutput
{
    Container,
    FallbackContainer,
    ServiceCollectionExtension,
}

/// <summary>One root of a <see cref="ModuleOutput"/>, so that a test can verify the same behavior for each output.</summary>
public sealed class ModuleRoot : IAsyncDisposable
{
    private readonly ModuleOutput output;
    private readonly IAsyncDisposable root;
    private readonly ServiceProvider? fallback;

    /// <param name="output">The composition root.</param>
    /// <param name="configure">Adds the services that only the fallback provider or the user supplies.</param>
    public ModuleRoot(ModuleOutput output, Action<IServiceCollection>? configure = null)
    {
        this.output = output;
        ServiceCollection services = new();
        configure?.Invoke(services);
        switch(output)
        {
            case ModuleOutput.Container:
                ModuleContainer container = new();
                (root, Provider) = (container, container);
                break;
            case ModuleOutput.FallbackContainer:
                services.AddSingleton<IHostClock, HostClock>();
                fallback = services.BuildServiceProvider();
                ModuleFallbackContainer withFallback = new(fallback);
                (root, Provider) = (withFallback, withFallback);
                break;
            default:
                services.AddTestAot(ModuleTags.Module);
                ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
                (root, Provider) = (provider, provider);
                break;
        }

        Journal = Provider.GetRequiredService<ModuleJournal>();
    }

    public IServiceProvider Provider { get; }

    public ModuleJournal Journal { get; }

    /// <summary>
    /// Gets the names of the disposed instances, in the order of disposal. A container disposes an instance one time.
    /// MS.DI can dispose the same instance more than one time (a documented difference), so only the first one counts.
    /// </summary>
    public string Disposed => string.Join(",", output is ModuleOutput.ServiceCollectionExtension ? Journal.Disposed.Distinct() : Journal.Disposed);

    public async ValueTask DisposeAsync()
    {
        await root.DisposeAsync();
        if(fallback is not null)
        {
            await fallback.DisposeAsync();
        }
    }
}
