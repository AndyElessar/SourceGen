namespace SourceGen.Ioc.TestCase;

// The open registrations with inaccessible nodes that a module that imports this one closes with its own internal types
// (Module.Output.spec, "Closing entry"). The implementation types, the decorator, the class of the factory method and
// two service types of the dependencies are internal. That module cannot write the closed types: its entries call the
// entries of this module, and pass each value of such a type on as an object.

/// <summary>The types of this file that another assembly cannot write.</summary>
public static class ModuleHidden
{
    /// <summary>Gets the closed implementation type of <see cref="IModuleVat{T}"/>.</summary>
    public static Type VatOf<T>() => typeof(ModuleVat<T>);
}

/// <summary>An internal service type without a type parameter.</summary>
internal interface IModuleGlue : IModuleText;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleGlue)], Tags = [ModuleTags.Module])]
internal sealed class ModuleGlue : IModuleGlue
{
    public string Describe() => "glue";
}

/// <summary>An internal service type with a type parameter.</summary>
internal interface IModuleSeam<T> : IModuleText;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSeam<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleSeam<T> : IModuleSeam<T>
{
    public string Describe() => $"seam<{ModuleGenerics.Name<T>()}>";
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleSeam<>)], Key = ModuleKit.Main, Tags = [ModuleTags.Module])]
internal sealed class KeyedSeam<T>([ServiceKey] string key) : IModuleSeam<T>
{
    public string Describe() => $"seam<{ModuleGenerics.Name<T>()}>:{key}";
}

/// <summary>A service of open registrations whose implementation types and decorator are internal.</summary>
public interface IModuleVat<T> : IModuleText;

/// <summary>
/// Each dependency but the journal and the log has an inaccessible node of this module: the service itself, its wrapper
/// types, the collection types and the dictionary of it, and a service without a type parameter.
/// </summary>
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleVat<>)], Decorators = [typeof(VatLid<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleVat<T>(
    ModuleJournal journal,
    IModuleGlue glue,
    IModuleSeam<T> seam,
    Lazy<IModuleSeam<T>> lazy,
    IEnumerable<IModuleSeam<T>> all,
    Func<IModuleSeam<T>> make,
    IModuleSeam<T>[] array,
    IReadOnlyDictionary<string, IModuleSeam<T>> map,
    IEnumerable<KeyValuePair<string, IModuleSeam<T>>> pairs,
    IHostLog<T>? log = null,
    IModuleSeam<T>? spare = null) : IModuleVat<T>, IDisposable
{
    public string Describe()
        => $"vat<{ModuleGenerics.Name<T>()}>[{glue.Describe()},{seam.Describe()},{ReferenceEquals(lazy.Value, seam)},{all.Count()},{ReferenceEquals(make(), seam)},{ReferenceEquals(array.Single(), seam)},{Describe(map)},{Describe(pairs)},{ModuleDecorated.NameOf(log)},{ReferenceEquals(spare, seam)}]";

    private static string Describe(IEnumerable<KeyValuePair<string, IModuleSeam<T>>> pairs)
        => string.Join("+", pairs.Select(static pair => $"{pair.Key}={pair.Value.Describe()}"));


    public void Dispose() => journal.OnDisposed($"vat<{ModuleGenerics.Name<T>()}>");
}

internal sealed class VatLid<Q>(IModuleVat<Q> inner, IModuleGlue glue, ModuleJournal journal) : IModuleVat<Q>, IDisposable
{
    public string Describe() => $"lid[{glue.Describe()}]({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"lid<{ModuleGenerics.Name<Q>()}>");
}

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModuleVat<>)], Key = ModuleKit.Main, Tags = [ModuleTags.Module])]
internal sealed class KeyedVat<T>([ServiceKey] string key, IModuleSeam<T> seam) : IModuleVat<T>
{
    public string Describe() => $"keyed-vat<{ModuleGenerics.Name<T>()}>:{key}[{seam.Describe()}]";
}

/// <summary>A service of a generic factory method in an internal class.</summary>
public interface IModuleCask<T> : IModuleText;

internal sealed class ModuleCask<T>(string received) : IModuleCask<T>
{
    public string Describe() => $"cask<{ModuleGenerics.Name<T>()}>[{received}]";
}

internal static class ModuleCasks
{
    [IocFactory(ServiceLifetime.Transient, Tags = [ModuleTags.Module])]
    public static IModuleCask<T> Create<T>(IModuleGlue glue) => new ModuleCask<T>(glue.Describe());
}

/// <summary>A service of an asynchronous open registration whose implementation type is internal.</summary>
public interface IModuleStill<T> : IModuleText;

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IModuleStill<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleStill<T>(IModuleSeam<T> seam) : IModuleStill<T>
{
    private string state = "not ready";

    [IocInject]
    public async Task InitAsync(IModuleGlue glue)
    {
        await Task.Yield();
        state = glue.Describe();
    }

    public string Describe() => $"still<{ModuleGenerics.Name<T>()}>[{seam.Describe()},{state}]";
}

/// <summary>A service that creates an internal service with an argument of the type parameter.</summary>
public interface IModulePress<T>
{
    /// <summary>Gets the text of a new stamp with the seed.</summary>
    string Press(T seed);
}

internal interface IModuleStamp<T> : IModuleText;

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IModuleStamp<>)], Tags = [ModuleTags.Module])]
internal sealed class ModuleStamp<T>(T seed, IModuleGlue glue) : IModuleStamp<T>
{
    public string Describe() => $"stamp<{ModuleGenerics.Name<T>()}>[{seed},{glue.Describe()}]";
}

/// <summary>
/// The two modules erase <c>Func&lt;T, IModuleStamp&lt;T&gt;&gt;</c> by different rules: this module erases only the
/// stamp, and the module that closes it erases its internal type argument too.
/// </summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IModulePress<>)], Tags = [ModuleTags.Module])]
internal sealed class ModulePress<T>(Func<T, IModuleStamp<T>> stamp) : IModulePress<T>
{
    public string Press(T seed) => stamp(seed).Describe();
}
