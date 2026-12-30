namespace SourceGen.Ioc.TestCase.Extension;

// An open registration of this module for a service type of the imported module. The imported module asks for it with
// its own internal types, and this module cannot write them. The composition root closes it through the accept entry
// of the imported module, and its closing entries call the generic entries of this module (Module.Output.spec,
// "Closing by the composition root"). The implementation type, the decorator and one dependency are internal.

/// <summary>An internal service type without a type parameter.</summary>
internal interface IExtensionPile : IModuleText;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IExtensionPile)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionPile : IExtensionPile
{
    public string Describe() => "pile";
}

/// <summary>
/// The berth is a service of an open registration of the composition root: the closing of this open registration makes
/// the composition root close that one too.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModulePier<>)], Decorators = [typeof(ExtensionPierCap<>)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionPier<T>(IExtensionPile pile, IModuleBerth<T> berth, IEnumerable<IModuleBerth<T>> berths, Lazy<IModuleBerth<T>> lazy) : IModulePier<T>
{
    public string Describe() => $"pier<{ExtensionHost.Name<T>()}>[{pile.Describe()},{berth.Describe()},{berths.Count()},{ReferenceEquals(lazy.Value, berth)}]";
}

internal sealed class ExtensionPierCap<Q>(IModulePier<Q> inner, IExtensionPile pile) : IModulePier<Q>
{
    public string Describe() => $"cap[{pile.Describe()}]({inner.Describe()})";
}
