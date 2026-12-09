namespace SourceGen.Ioc.TestAot.Container;

/// <summary>The demands of <c>IocDiscoverAttribute</c> in the container and in the service collection extension.</summary>
public class DiscoverTests
{
    [Test]
    public async Task GetService_DiscoveredTypes_AreResolvable()
    {
        using AppContainer root = new();

        object? crate = root.GetService(typeof(ICrate<decimal>));
        Lazy<ICrate<char>>? lazy = root.GetService(typeof(Lazy<ICrate<char>>)) as Lazy<ICrate<char>>;
        IReadOnlyList<ICrate<byte>>? list = root.GetService(typeof(IReadOnlyList<ICrate<byte>>)) as IReadOnlyList<ICrate<byte>>;

        await Assert.That(crate).IsTypeOf<Crate<decimal>>();
        await Assert.That(lazy!.Value).IsTypeOf<Crate<char>>();
        await Assert.That(list!.Count).IsEqualTo(1);
        await Assert.That(root.GetKeyedService(typeof(ICrate<short>), CrateKeys.Cold)).IsTypeOf<ColdCrate<short>>();
        // The demand with a key closes only the registration with that key. The type comes from a variable: a direct
        // typeof() in the call is a demand itself
        Type withoutKey = typeof(ICrate<short>);
        await Assert.That(root.GetService(withoutKey)).IsNull();
    }

    [Test]
    public async Task GetService_ResolveCallsInSource_AreDemands()
    {
        using AppContainer root = new();
        IServiceProvider provider = root;

        // Each call below is the only demand for its closed type (Analysis.Model.spec, "Resolve calls")
        ICrate<Guid>? byExtension = provider.GetService<ICrate<Guid>>();
        ICrate<DateTime> byContainer = root.GetRequiredService<ICrate<DateTime>>();
        object? byType = provider.GetService(typeof(ICrate<TimeSpan>));
        ICrate<nint>? keyed = provider.GetKeyedService<ICrate<nint>>(CrateKeys.Cold);

        await Assert.That(byExtension).IsTypeOf<Crate<Guid>>();
        await Assert.That(byContainer).IsTypeOf<Crate<DateTime>>();
        await Assert.That(byType).IsTypeOf<Crate<TimeSpan>>();
        await Assert.That(keyed).IsTypeOf<ColdCrate<nint>>();
    }

    [Test]
    public async Task AddTestAot_ResolveCallsInSource_AreDemands()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        using ServiceProvider provider = services.BuildServiceProvider();

        await Assert.That(provider.GetService<ICrate<Half>>()).IsTypeOf<Crate<Half>>();
        await Assert.That(provider.GetRequiredService<Lazy<ICrate<Int128>>>().Value).IsTypeOf<Crate<Int128>>();
    }

    [Test]
    public async Task AddTestAot_DiscoveredTypes_AreRegistered()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        using ServiceProvider provider = services.BuildServiceProvider();

        await Assert.That(provider.GetService<ICrate<decimal>>()).IsTypeOf<Crate<decimal>>();
        await Assert.That(provider.GetRequiredService<Lazy<ICrate<char>>>().Value).IsTypeOf<Crate<char>>();
        await Assert.That(provider.GetRequiredService<IReadOnlyList<ICrate<byte>>>().Count).IsEqualTo(1);
        await Assert.That(provider.GetKeyedService<ICrate<short>>(CrateKeys.Cold)).IsTypeOf<ColdCrate<short>>();
        Type withoutKey = typeof(ICrate<short>);
        await Assert.That(provider.GetService(withoutKey)).IsNull();
    }
}
