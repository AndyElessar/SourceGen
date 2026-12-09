namespace SourceGen.Ioc.TestAot.Container;

/// <summary>An infinitely recursive chain that a factory ends (ADR IocRewrite/0028).</summary>
public class RecursiveGenericTests
{
    [Test]
    public async Task GetService_ChainThatAFactoryEnds_ResolvesEachLevelAndTheEndIsTheFactory()
    {
        using AppContainer root = new();

        LinkHost host = root.GetRequiredService<LinkHost>();
        ILink<List<int>> second = host.First.Next;
        ILink<List<List<int>>> last = second.Next;
        ILink<List<List<int>>>[] ends = [.. host.Ends];

        await Assert.That(host.First).IsTypeOf<Link<int>>();
        await Assert.That(second).IsTypeOf<Link<List<int>>>();
        await Assert.That(last).IsTypeOf<LastLink>();
        // The derived registration of the last level does not exist: the collection has only the factory
        await Assert.That(ends.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(ends[0], last)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_ChainThatAFactoryEnds_ResolvesEachLevelAndTheEndIsTheFactory()
    {
        ServiceCollection services = new();
        services.AddTestAot();
        using ServiceProvider provider = services.BuildServiceProvider();

        LinkHost host = provider.GetRequiredService<LinkHost>();

        await Assert.That(host.First.Next.Next).IsTypeOf<LastLink>();
        await Assert.That(host.Ends.Count()).IsEqualTo(1);
    }
}
