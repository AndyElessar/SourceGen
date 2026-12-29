namespace SourceGen.Ioc.TestAot;

/// <summary>
/// The tags of the test services. A service without tags is in every ordinary container and in every call of
/// <c>AddTestAot</c>. A service with tags is only in a container that includes one of them, and in a call that gives one.
/// </summary>
public static class TagNames
{
    /// <summary>No container includes this tag: the services can have a shape that a container rejects, such as a disposable Transient.</summary>
    public const string Tagged = "tagged";

    /// <summary>A dependency site that asks for a wrapper of a service with tags. <c>TaggedContainer</c> includes it.</summary>
    public const string Consumer = "consumer";

    /// <summary>A second tag of a service that has <see cref="Tagged"/>. <c>TaggedContainer</c> includes it.</summary>
    public const string Other = "other";

    /// <summary>A second registration of a dictionary key.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>Dependency sites whose key is equal to a registered key only at run time (SGIOC505).</summary>
    public const string Alias = "alias";

    /// <summary>Concrete registrations that suppress a derived registration, or win over one in a dictionary. No container includes this tag.</summary>
    public const string Suppressor = "suppressor";

    /// <summary>Services with a required dependency that only the fallback provider supplies.</summary>
    public const string Fallback = "fallback";

    /// <summary>Asynchronous services. Only the containers of the tests of asynchronous services include it.</summary>
    public const string Async = "async";

    /// <summary>Synchronous candidates of a service type that also has asynchronous candidates. No container includes this tag.</summary>
    public const string AsyncFast = "async-fast";

    /// <summary>The asynchronous candidates of that service type. No container includes this tag.</summary>
    public const string AsyncSlow = "async-slow";

    /// <summary>An asynchronous service whose key is equal to the key of its dependency sites only at run time. No container includes this tag.</summary>
    public const string AsyncAlias = "async-alias";

    /// <summary>
    /// Synchronous decorator chains with disposable layers. <c>DisposableChainContainer</c> registers them itself.
    /// <c>LazyLockContainer</c>, <c>CompareExchangeContainer</c> and <c>NoLockContainer</c> include this tag. They create
    /// nothing eagerly.
    /// </summary>
    public const string DisposableChain = "disposable-chain";

    /// <summary>
    /// Singletons that two threads create in opposite sequences. Only <c>LockOrderContainer</c> and
    /// <c>LockOrderCompareExchangeContainer</c> include this tag. They create nothing eagerly.
    /// </summary>
    public const string LockOrder = "lock-order";
}
