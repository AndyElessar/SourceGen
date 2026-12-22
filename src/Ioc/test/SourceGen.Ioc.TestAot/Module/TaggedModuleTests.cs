using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Tagged;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The Transient decorator chains of an imported module whose objects need disposal, in the service collection
/// extension (ServiceCollection.Output.spec, "Decorator chain", "Number of disposals"). A container rejects a
/// disposable Transient, so only the service collection extension has these registrations. The composition root builds
/// each chain with the entries of the module, and the holders give the objects to MS.DI.
/// </summary>
public class TaggedModuleTests
{
    private static ServiceProvider Build()
    {
        ServiceCollection services = new();
        services.AddTestAot(ModuleTags.Module, TaggedTags.Tagged);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task TransientChain_EachResolution_GetsAnIndependentChainAndEachObjectIsDisposedOneTime()
    {
        await using ServiceProvider provider = Build();
        ModuleJournal journal = provider.GetRequiredService<ModuleJournal>();
        AsyncServiceScope scope = provider.CreateAsyncScope();

        ITaggedParcel first = scope.ServiceProvider.GetRequiredService<ITaggedParcel>();
        ITaggedParcel second = scope.ServiceProvider.GetRequiredService<ITaggedParcel>();
        await scope.DisposeAsync();

        await Assert.That(first.Describe()).IsEqualTo("wrap(band(parcel))");
        await Assert.That(second.Describe()).IsEqualTo("wrap(band(parcel))");
        await Assert.That(ReferenceEquals(first, second) || ReferenceEquals(first.Core, second.Core)).IsFalse();

        // Each chain: the outermost layer that the registration returned, then the middle layer and the instance that
        // the holder of the chain owns
        await Assert.That(string.Join(",", journal.Disposed)).IsEqualTo("wrap,band,parcel,wrap,band,parcel");
    }

    [Test]
    public async Task Wrappers_TransientChain_EachOneBuildsAChainAndEachObjectIsDisposedOneTime()
    {
        await using ServiceProvider provider = Build();
        ModuleJournal journal = provider.GetRequiredService<ModuleJournal>();
        AsyncServiceScope scope = provider.CreateAsyncScope();

        HostTaggedPanel panel = scope.ServiceProvider.GetRequiredService<HostTaggedPanel>();
        ITaggedParcel first = panel.Parcel();
        ITaggedParcel second = panel.Parcel();
        ITaggedParcel lazy = panel.Lazy.Value;
        int disposedBeforeTheScope = journal.Disposed.Count;
        await scope.DisposeAsync();

        await Assert.That(first.Describe()).IsEqualTo("wrap(band(parcel))");
        await Assert.That(ReferenceEquals(first.Core, second.Core) || ReferenceEquals(first.Core, lazy.Core) || ReferenceEquals(second.Core, lazy.Core)).IsFalse();
        await Assert.That(ReferenceEquals(panel.Lazy.Value, lazy)).IsTrue();
        await Assert.That(disposedBeforeTheScope).IsEqualTo(0);
        await Assert.That(string.Join(",", journal.Disposed)).IsEqualTo("wrap,band,parcel,wrap,band,parcel,wrap,band,parcel");
    }

    [Test]
    public async Task FuncWithAnArgument_TransientChain_AHolderOwnsTheInnerObjectsAndTheCallerOwnsTheOutermostLayer()
    {
        await using ServiceProvider provider = Build();
        ModuleJournal journal = provider.GetRequiredService<ModuleJournal>();
        AsyncServiceScope scope = provider.CreateAsyncScope();

        HostTaggedPanel panel = scope.ServiceProvider.GetRequiredService<HostTaggedPanel>();
        ITaggedTicket first = panel.Ticket("first");
        ITaggedTicket second = panel.Ticket("second");
        first.Dispose();
        string beforeTheScope = string.Join(",", journal.Disposed);
        await scope.DisposeAsync();

        await Assert.That(first.Describe()).IsEqualTo("frame(ink(ticket:first))");
        await Assert.That(second.Describe()).IsEqualTo("frame(ink(ticket:second))");

        // Only the caller disposes an outermost layer: nothing disposes the one of the second chain. The scope disposes
        // the holder of each call, the last one first: the middle layer, and then the instance
        await Assert.That(beforeTheScope).IsEqualTo("frame(ink(ticket:first))");
        await Assert.That(string.Join(",", journal.Disposed.Skip(1))).IsEqualTo("ink(ticket:second),ticket:second,ink(ticket:first),ticket:first");
    }

    [Test]
    public async Task FuncWithAnArgument_AfterTheDisposalOfItsScope_ThrowsBeforeItCreatesAnObject()
    {
        await using ServiceProvider provider = Build();
        ModuleJournal journal = provider.GetRequiredService<ModuleJournal>();
        AsyncServiceScope scope = provider.CreateAsyncScope();
        Func<string, ITaggedTicket> ticket = scope.ServiceProvider.GetRequiredService<HostTaggedPanel>().Ticket;
        await scope.DisposeAsync();

        Exception? thrown = FactoryTests.Catch(() => ticket("late"));

        // The call resolves its holder first
        await Assert.That(thrown).IsTypeOf<ObjectDisposedException>();
        await Assert.That(journal.Created.Count).IsEqualTo(0);
    }
}
