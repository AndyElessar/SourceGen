namespace SourceGen.Ioc.TestAot.Container;

// The registrations below are on ExplicitOnly containers. They are private to their container: no other container of
// the assembly and not the service collection extension has them (Semantics.spec, "Registration scope").

public interface IIsolated;

public sealed class Isolated : IIsolated;

public sealed class IsolatedHost(IIsolated isolated)
{
    public IIsolated Isolated => isolated;
}

[IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
[IocRegisterFor(typeof(Isolated), ServiceLifetime.Singleton, ServiceTypes = [typeof(IIsolated)])]
[IocRegisterFor(typeof(IsolatedHost), ServiceLifetime.Scoped)]
public partial class IsolatedContainer;

public interface IAliased;

public sealed class AliasedByValue : IAliased;

public sealed class AliasedBySymbol : IAliased;

public static class AliasKeys
{
    /// <summary>A symbol key that is equal at run time to the value key <c>"a"</c>.</summary>
    public static readonly string A = "a";
}

/// <summary>
/// Two registered keys of one service type with different compile-time identities that are equal at run time
/// (Container.Output.spec, "Lookup rules"). No other container can have these registrations.
/// </summary>
[IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false, EagerResolveOptions = EagerResolveOptions.None)]
[IocRegisterFor(typeof(AliasedByValue), ServiceLifetime.Singleton, ServiceTypes = [typeof(IAliased)], Key = "a")]
[IocRegisterFor(typeof(AliasedBySymbol), ServiceLifetime.Singleton, ServiceTypes = [typeof(IAliased)], KeyType = KeyType.Csharp, Key = nameof(AliasKeys.A))]
public partial class DuplicateKeyContainer;
