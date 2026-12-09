using SourceGen.Ioc;
using SourceGen.Ioc.TestAot.Container;

// No dependency site asks for these types: only the attributes make them resolvable (Analysis.Model.spec, "Sources of demands")
[assembly: IocDiscover(typeof(ICrate<decimal>))]
[assembly: IocDiscover(typeof(Lazy<ICrate<char>>))]
[assembly: IocDiscover(typeof(IReadOnlyList<ICrate<byte>>))]
[assembly: IocDiscover(typeof(ICrate<short>), Key = CrateKeys.Cold)]

namespace SourceGen.Ioc.TestAot.Container;

public interface ICrate<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICrate<>)])]
public sealed class Crate<T> : ICrate<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICrate<>)], Key = CrateKeys.Cold)]
public sealed class ColdCrate<T> : ICrate<T>;

public static class CrateKeys
{
    public const string Cold = "cold";
}
