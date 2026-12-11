namespace SourceGen.Ioc.TestAot.Container;

/// <summary>Keyed registrations in the container (Container.Output.spec, "Lookup by Type").</summary>
public class KeyedTests
{
    public sealed class ExternalStore : IStore;

    [Test]
    public async Task GetKeyedService_KeyEqualAtRunTime_FindsTheRegistration()
    {
        using AppContainer root = new();

        IStore byValue = root.GetRequiredKeyedService<IStore>(new string('a', 1));
        IStore bySymbol = root.GetRequiredKeyedService<IStore>(new StoreKey("backup"));

        await Assert.That(root.GetRequiredKeyedService<IStore>("a")).IsSameReferenceAs(byValue);
        await Assert.That(root.GetRequiredKeyedService<Store>("a")).IsSameReferenceAs(byValue);
        await Assert.That(bySymbol).IsNotSameReferenceAs(byValue);
        await Assert.That(root.GetRequiredKeyedService<IStore>(StoreKeys.Primary)).IsNotSameReferenceAs(byValue);
        await Assert.That(root.GetRequiredKeyedService<IStore>(1L)).IsNotSameReferenceAs(byValue);
    }

    [Test]
    public async Task GetKeyedService_KeyOfAnotherTypeOrUnknown_FindsNothing()
    {
        using AppContainer root = new();

        // 1 (int) and 1L (long) are different keys, as in MS.DI
        await Assert.That(root.GetKeyedService<IStore>(1)).IsNull();
        await Assert.That(root.GetKeyedService<IStore>("missing")).IsNull();
        await Assert.That(root.GetService<IStore>()).IsNull();
        await Assert.That(() => root.GetRequiredKeyedService<IStore>("missing")).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task GetKeyedService_ScopedKey_OneInstanceForEachScope()
    {
        using AppContainer root = new();
        using AppContainer first = root.CreateScope();
        using AppContainer second = root.CreateScope();

        IStore disk = first.GetRequiredKeyedService<IStore>(StoreKind.Disk);

        await Assert.That(first.GetRequiredKeyedService<IStore>(StoreKind.Disk)).IsSameReferenceAs(disk);
        await Assert.That(second.GetRequiredKeyedService<IStore>(StoreKind.Disk)).IsNotSameReferenceAs(disk);
        await Assert.That(() => root.GetKeyedService<IStore>(StoreKind.Disk)).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task GetKeyedServices_ByKeyAndAnyKey_ReturnsTheKeyedRegistrations()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        IStore[] all = [.. scope.GetKeyedServices<IStore>(KeyedService.AnyKey)];
        IStore[] a = [.. scope.GetKeyedServices<IStore>("a")];

        await Assert.That(all.Length).IsEqualTo(5);
        await Assert.That(all.Distinct().Count()).IsEqualTo(5);
        await Assert.That(a.Length).IsEqualTo(1);
        await Assert.That(a[0]).IsSameReferenceAs(scope.GetRequiredKeyedService<IStore>("a"));
        await Assert.That(scope.GetKeyedServices<IStore>("missing").Count()).IsEqualTo(0);
        await Assert.That(scope.GetServices<IStore>().Count()).IsEqualTo(0);
    }

    [Test]
    public async Task GetKeyedService_AnyKeyForOneService_Throws()
    {
        using AppContainer root = new();

        await Assert.That(() => root.GetKeyedService<IStore>(KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => root.GetKeyedService<SystemClock>(KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task GetKeyedService_AnyKeyForAWrapperOrAPairOfOneService_Throws()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        await Assert.That(() => scope.GetKeyedService(typeof(Lazy<IStore>), KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => scope.GetKeyedService(typeof(KeyValuePair<string, IStore>), KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => scope.GetKeyedService(typeof(KeyValuePair<object, Lazy<IStore>>), KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task GetKeyedService_AnyKeyForATypeWithoutARegistration_ThrowsAsForEachSingleService()
    {
        // MS.DI throws for each request of one service with AnyKey, also when the type has no registration
        using AppContainer root = new();
        Type unknown = Unknown();

        Type unknownList = UnknownList();

        await Assert.That(() => root.GetKeyedService(unknown, KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(root.GetKeyedService(unknown, "a") is null).IsTrue();

        // Only IEnumerable<T> is a collection for a type that the container does not know
        await Assert.That(() => root.GetKeyedService(unknownList, KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(root.GetKeyedService(unknownList, "a") is null).IsTrue();

        static Type Unknown() => typeof(IComparable<KeyedTests>);

        static Type UnknownList() => typeof(IReadOnlyList<IComparable<KeyedTests>>);
    }

    [Test]
    public async Task GetKeyedService_AnyKeyForACollectionOfPairsOrADictionary_SameContentAsWithoutAKey()
    {
        // For these types, no key and AnyKey ask for all keyed registrations
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();
        Type dictionary = typeof(IDictionary<object, Lazy<IStore>>);
        Type records = typeof(IReadOnlyDictionary<StoreKey, IStore>);
        Type pairs = typeof(IEnumerable<KeyValuePair<string, IStore>>);

        object? all = scope.GetKeyedService(dictionary, KeyedService.AnyKey);
        object? byRecord = scope.GetKeyedService(records, KeyedService.AnyKey);
        object? strings = scope.GetKeyedService(pairs, KeyedService.AnyKey);

        await Assert.That(all is IDictionary<object, Lazy<IStore>> { Count: 5 }).IsTrue();
        await Assert.That(byRecord is IReadOnlyDictionary<StoreKey, IStore> { Count: 1 }).IsTrue();
        await Assert.That(strings is KeyValuePair<string, IStore>[] { Length: 2 }).IsTrue();
        await Assert.That(scope.IsKeyedService(dictionary, KeyedService.AnyKey)).IsTrue();
        await Assert.That(scope.IsKeyedService(records, KeyedService.AnyKey)).IsTrue();
        await Assert.That(scope.IsKeyedService(pairs, KeyedService.AnyKey)).IsTrue();

        // One pair is one service
        await Assert.That(scope.IsKeyedService(typeof(KeyValuePair<string, IStore>), KeyedService.AnyKey)).IsFalse();
    }

    [Test]
    public async Task IsKeyedService_AnyKey_TrueOnlyForACollectionType()
    {
        // The request of one service with AnyKey throws, so IsKeyedService is false for it, as in MS.DI
        using AppContainer root = new();

        await Assert.That(root.IsKeyedService(typeof(IStore), KeyedService.AnyKey)).IsFalse();
        await Assert.That(root.IsKeyedService(typeof(Lazy<IStore>), KeyedService.AnyKey)).IsFalse();
        await Assert.That(root.IsKeyedService(typeof(SystemClock), KeyedService.AnyKey)).IsFalse();
        await Assert.That(root.IsKeyedService(typeof(IEnumerable<IStore>), KeyedService.AnyKey)).IsTrue();
        await Assert.That(root.IsKeyedService(typeof(IReadOnlyList<IStore>), KeyedService.AnyKey)).IsTrue();
    }

    [Test]
    public async Task IsKeyedService_RegisteredKey_True()
    {
        using AppContainer root = new();

        await Assert.That(root.IsKeyedService(typeof(IStore), "a")).IsTrue();
        await Assert.That(root.IsKeyedService(typeof(IStore), new StoreKey("backup"))).IsTrue();
        await Assert.That(root.IsKeyedService(typeof(IStore), "missing")).IsFalse();
        await Assert.That(root.IsService(typeof(IStore))).IsFalse();
    }

    [Test]
    public async Task FallbackProvider_KeyedCollection_MergesTheFallbackServicesFirst()
    {
        ExternalStore external = new();
        ServiceCollection services = new();
        services.AddKeyedSingleton<IStore>("a", external);
        services.AddKeyedSingleton<IStore>("only-fallback", external);
        using ServiceProvider provider = services.BuildServiceProvider();
        using FallbackContainer root = new(provider);
        using FallbackContainer scope = root.CreateScope();

        IStore[] a = [.. root.GetKeyedServices<IStore>("a")];

        await Assert.That(root.GetRequiredKeyedService<IStore>("a")).IsTypeOf<Store>();
        await Assert.That(a.Length).IsEqualTo(2);
        await Assert.That(a[0]).IsSameReferenceAs(external);
        await Assert.That(a[1]).IsSameReferenceAs(root.GetRequiredKeyedService<IStore>("a"));
        await Assert.That(root.GetRequiredKeyedService<IStore>("only-fallback")).IsSameReferenceAs(external);
        await Assert.That(root.GetKeyedServices<IStore>("only-fallback").Single()).IsSameReferenceAs(external);
        // The Scoped StoreKind.Disk needs a scope
        await Assert.That(scope.GetKeyedServices<IStore>(KeyedService.AnyKey).Count()).IsEqualTo(7);
    }

    [Test]
    public async Task KeyedDependency_EachSite_GetsTheRegistrationOfItsKey()
    {
        using AppContainer root = new();

        StoreConsumer consumer = root.GetRequiredKeyedService<StoreConsumer>("a");

        await Assert.That(consumer.A).IsSameReferenceAs(root.GetRequiredKeyedService<IStore>("a"));
        await Assert.That(consumer.One).IsSameReferenceAs(root.GetRequiredKeyedService<IStore>(1L));
        await Assert.That(consumer.Backup).IsSameReferenceAs(root.GetRequiredKeyedService<IStore>(StoreKeys.Backup));
        await Assert.That(consumer.Inherited).IsSameReferenceAs(consumer.A);
        await Assert.That(consumer.Key).IsEqualTo("a");
    }

    [Test]
    public async Task ServiceKey_EachKey_GetsItsOwnKey()
    {
        using AppContainer root = new();

        await Assert.That(((Store)root.GetRequiredKeyedService<IStore>("a")).Key).IsEqualTo("a");
        await Assert.That(((Store)root.GetRequiredKeyedService<IStore>(1L)).Key).IsEqualTo(1L);
        await Assert.That(((Store)root.GetRequiredKeyedService<IStore>(StoreKeys.Backup)).Key).IsSameReferenceAs(StoreKeys.Backup);
    }

    [Test]
    public async Task PartialAccessor_WithKey_ReturnsTheKeyedRegistration()
    {
        using AppContainer root = new();

        await Assert.That(root.PrimaryStore).IsSameReferenceAs(root.GetRequiredKeyedService<IStore>(StoreKeys.Primary));
    }
}