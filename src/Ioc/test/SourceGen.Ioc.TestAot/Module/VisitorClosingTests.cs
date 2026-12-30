using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The closing of an open registration with an internal type of a module that does not see the open registration
/// (Module.Output.spec, "Accept entry", "Closing by the composition root"). The open registrations are in the
/// composition root and in a module that imports the module of the type. The composition root cannot write the type: its
/// closing entries call the accept entry of the module with a visitor.
/// </summary>
public class VisitorClosingTests
{
    private const string GuestBerth = "rail(berth<ModuleGuest>[True])";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Closing_OwnOpenRegistrationsWithInternalTypesOfAModule_CreatesTheClosedTypes(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = first.ServiceProvider.GetRequiredService<IModuleHarbor>();
        IModuleHarbor other = second.ServiceProvider.GetRequiredService<IModuleHarbor>();

        // A class, a value type, an array of the class, and the class in a larger type. Each one has the decorator
        await Assert.That(harbor.Guest.Describe()).IsEqualTo(GuestBerth);
        await Assert.That(harbor.Seat.Describe()).IsEqualTo("rail(berth<ModuleSeat>[True])");
        await Assert.That(harbor.Guests().Describe()).IsEqualTo("rail(berth<ModuleGuest[]>[True])");
        await Assert.That(harbor.List().Describe()).IsEqualTo("rail(berth<List<ModuleGuest>>[True])");

        // The entry of the open registration with a key gets the key as an argument
        await Assert.That(harbor.Main.Describe()).IsEqualTo("berth<ModuleGuest>:main");
        await Assert.That(harbor.Count).IsEqualTo(1);

        // Scoped and Singleton
        await Assert.That(ReferenceEquals(harbor.Guest, first.ServiceProvider.GetRequiredService<IModuleHarbor>().Guest)).IsTrue();
        await Assert.That(ReferenceEquals(harbor.Guest, other.Guest)).IsFalse();
        await Assert.That(ReferenceEquals(harbor.Main, other.Main)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Closing_OpenRegistrationOfAnotherModule_CallsTheGenericEntriesOfThatModule(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();

        // The implementation type, the decorator and one dependency are internal to the other module. Its dependency on
        // the berth is a closed form of an open registration of the composition root, with the same type argument
        await Assert.That(harbor.Pier.Describe()).IsEqualTo($"cap[pile](pier<ModuleGuest>[pile,{GuestBerth},1,True])");
        await Assert.That(harbor.SeatPier.Describe()).IsEqualTo("cap[pile](pier<ModuleSeat>[pile,rail(berth<ModuleSeat>[True]),1,True])");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Closing_ConstraintsThatTheVisitorInterfaceGives_CreatesTheClosedTypes(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();

        // An interface and new(): the open registration creates an instance of the internal type
        await Assert.That(harbor.Cove.Describe()).IsEqualTo("cove<ModuleGuest>[True]");

        // Two internal types, and a constraint from the first one to the second one
        await Assert.That(harbor.Tide.Describe()).IsEqualTo($"tide<ModuleGuest,ModuleReply>({GuestBerth})");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousClosing_OwnOpenRegistrationWithAnInternalTypeOfAModule_GivesTheTaskOfTheScope(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = first.ServiceProvider.GetRequiredService<IModuleHarbor>();
        Task dock = harbor.Dock();

        await Assert.That(await harbor.DockAsync()).IsEqualTo("dock<ModuleGuest>[open]");
        await Assert.That(ReferenceEquals(harbor.Dock(), dock)).IsTrue();
        await Assert.That(ReferenceEquals(second.ServiceProvider.GetRequiredService<IModuleHarbor>().Dock(), dock)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task TypeEntry_ServiceTypeWithTheInternalTypeOfAModule_ResolvesByType(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The composition root cannot write the service type. The module gives its Type, and so do the closing entries
        // of the composition root
        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();
        object? berth = scope.ServiceProvider.GetService(ModuleHarbors.BerthOfGuest);
        IEnumerable<IModuleText>? berths = scope.ServiceProvider.GetService(ModuleHarbors.BerthsOfGuest) as IEnumerable<IModuleText>;

        await Assert.That(ReferenceEquals(berth, harbor.Guest)).IsTrue();
        await Assert.That(berths?.Select(static b => b.Describe()).Single()).IsEqualTo(GuestBerth);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_InstancesOfTheClosingEntries_AreDisposedWithTheScope(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();
        string guest = harbor.Guest.Describe();
        await scope.DisposeAsync();

        // The composition root has the instances only as objects
        await Assert.That(guest).IsEqualTo(GuestBerth);
        await Assert.That(string.Join(",", root.Disposed.Split(',').Order(StringComparer.Ordinal))).IsEqualTo("berth<ModuleGuest>,berth<ModuleSeat>");
    }
}
