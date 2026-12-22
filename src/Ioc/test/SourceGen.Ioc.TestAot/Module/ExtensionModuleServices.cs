using SourceGen.Ioc;
using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

// The service collection extension sees only the imports of the assembly scope. ExtensionModule imports TestCaseModule,
// and this assembly and ModuleContainer import that module too: two paths lead to it, and each composition root has its
// registrations one time (Module.Output.spec, "Read sequence"). ModuleFallbackContainer has only the path through
// ExtensionModule
[assembly: IocImportModule(typeof(ExtensionModule))]

namespace SourceGen.Ioc.TestAot.Module;

// The registrations and the dependency sites of the composition root for the two modules together. Each registration
// has ModuleTags.Module for the service collection extension, and the two containers of the module register it themselves

/// <summary>
/// A registration of the composition root for a service type that the two modules register too. The namespace of this
/// type is before the namespaces of the modules.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)], Tags = [ModuleTags.Module])]
public sealed class HostBadge : IModuleBadge
{
    public string Name => "host";
}

/// <summary>The collection of a service type with registrations of the composition root and of the two modules.</summary>
[IocRegister(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
public sealed class HostBadgeList(IEnumerable<IModuleBadge> badges)
{
    /// <summary>Gets the names of the badges, in the order of the collection.</summary>
    public string Names => string.Join(",", badges.Select(static badge => badge.Name));
}

/// <summary>
/// A dependency site that closes an open registration of the module whose required dependency only a host supplies.
/// Only the container with a fallback provider registers it: an ExplicitOnly container gets the demands of dependency
/// sites only from its own registrations (Analysis.Model.spec, "Views"), so the container without a fallback provider
/// has no closed form, and no missing dependency.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [ModuleTags.Module])]
public sealed class HostClaimPanel(IModuleClaim<int> claim)
{
    public IModuleClaim<int> Claim => claim;
}

[IocImportModule(typeof(ExtensionModule))]
[IocRegisterFor(typeof(HostBadge), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)])]
[IocRegisterFor(typeof(TestHost.HostLastBadge), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)])]
[IocRegisterFor(typeof(HostBadgeList), ServiceLifetime.Transient)]
public partial class ModuleContainer;

[IocImportModule(typeof(ExtensionModule))]
[IocRegisterFor(typeof(HostBadge), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)])]
[IocRegisterFor(typeof(TestHost.HostLastBadge), ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)])]
[IocRegisterFor(typeof(HostBadgeList), ServiceLifetime.Transient)]
[IocRegisterFor(typeof(HostClaimPanel), ServiceLifetime.Scoped)]
public partial class ModuleFallbackContainer;
