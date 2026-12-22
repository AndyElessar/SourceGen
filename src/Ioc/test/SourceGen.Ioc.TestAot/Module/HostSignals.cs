using SourceGen.Ioc.TestCase;

// The name of this namespace comes after the namespace of the module (SourceGen.Ioc.TestCase), and the namespace of the
// asynchronous candidates of the composition root (SourceGen.Ioc.TestAot.Module) comes before it. Thus the order of a
// collection shows that the assembly of a candidate has no effect, and that the synchronous candidates are not together
// (Analysis.Model.spec, "Ordering")
namespace SourceGen.Ioc.TestHost;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Tags = [ModuleTags.Module])]
public sealed class HostQuickSignal : IModuleSignal
{
    public string Name => IModuleSignal.HostQuick;
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSignal)], Key = IModuleSignal.HostQuick, Tags = [ModuleTags.Module])]
public sealed class HostKeyedSignal([ServiceKey] string key) : IModuleSignal
{
    public string Name => key;
}

/// <summary>
/// A registration of the composition root for a service type that the two modules register too. This namespace is after
/// the namespaces of the modules.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleBadge)], Tags = [ModuleTags.Module])]
public sealed class HostLastBadge : IModuleBadge
{
    public string Name => "host-last";
}
