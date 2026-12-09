namespace SourceGen.Ioc.TestAot.Container;

/// <summary>Registrations of <c>IocRegisterBatchAttribute</c> in the container and in the service collection extension.</summary>
public class BatchTests
{
    [Test]
    public async Task GetService_BatchRegistrations_EachImplementationHasEachServiceType()
    {
        using AppContainer root = new();

        SorterConsumer consumer = root.GetRequiredService<SorterConsumer>();
        ISorterMarker[] markers = [.. consumer.Markers];
        ISorter<Parcel>[] allParcels = [.. consumer.AllParcels];

        await Assert.That(consumer.Parcels).IsTypeOf<ParcelSorter>();
        await Assert.That(consumer.Letters).IsTypeOf<LetterSorter>();
        await Assert.That(consumer.Numbers).IsTypeOf<AnySorter<int>>();
        await Assert.That(root.GetRequiredService<ParcelSorter>()).IsSameReferenceAs(consumer.Parcels);
        await Assert.That(markers.Length).IsEqualTo(2);
        await Assert.That(markers.Any(m => ReferenceEquals(m, consumer.Parcels))).IsTrue();
        await Assert.That(markers.Any(m => ReferenceEquals(m, consumer.Letters))).IsTrue();
        await Assert.That(allParcels.Length).IsEqualTo(2);
        await Assert.That(allParcels.Any(static s => s is AnySorter<Parcel>)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_BatchRegistrations_EachImplementationHasEachServiceType()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        using ServiceProvider provider = services.BuildServiceProvider();

        SorterConsumer consumer = provider.GetRequiredService<SorterConsumer>();

        await Assert.That(consumer.Parcels).IsTypeOf<ParcelSorter>();
        await Assert.That(consumer.Numbers).IsTypeOf<AnySorter<int>>();
        await Assert.That(provider.GetRequiredService<LetterSorter>()).IsSameReferenceAs(consumer.Letters);
        await Assert.That(consumer.Markers.Count()).IsEqualTo(2);
    }
}
