using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The internal types of an imported module at run time. The composition root gets each <see cref="Type"/> from a type
/// entry and creates each wrapper type with a wrapper entry (Module.Output.spec, "Type entry and wrapper entry";
/// Container.Output.spec, "Imported instance definitions"). The tests cannot write the types, so the services of the
/// module describe what they received.
/// </summary>
public class InaccessibleTypeTests
{
    private const string Parts = "anchor,beam";

    private const string KeyedParts = "left=left,right=right";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Collections_InternalServiceType_HaveThePartsOfTheModuleInOrder(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePartLists lists = scope.ServiceProvider.GetRequiredService<IModulePartLists>();

        await Assert.That(string.Join("|", lists.Each)).IsEqualTo(string.Join("|", Enumerable.Repeat(Parts, 6)));
        await Assert.That(lists.HaveTheSameParts).IsTrue();
        await Assert.That(lists.Keyed).IsEqualTo("left");
        await Assert.That(lists.AnyKey).IsEqualTo("left,right");
        await Assert.That(lists.Lazies).IsEqualTo(Parts);
        await Assert.That(lists.Logs).IsEqualTo(0);
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Collections_HostSuppliesServicesOfTheInternalTypes_TheServicesOfTheHostComeFirst(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, ModuleHost.AddExternalServices);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePartLists lists = scope.ServiceProvider.GetRequiredService<IModulePartLists>();

        await Assert.That(string.Join("|", lists.Each)).IsEqualTo(string.Join("|", Enumerable.Repeat("external," + Parts, 6)));
        await Assert.That(lists.HaveTheSameParts).IsTrue();
        await Assert.That(lists.Keyed).IsEqualTo("outer,left");
        await Assert.That(lists.AnyKey).IsEqualTo("outer,left,right");
        await Assert.That(lists.Logs).IsEqualTo(1);

        // A collection of wrappers has only the registrations of the composition root
        await Assert.That(lists.Lazies).IsEqualTo(Parts);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Lazy_InternalSingleton_CreatedAtTheFirstUseAndSharedWithFunc(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleWrappers wrappers = root.Provider.GetRequiredService<IModuleWrappers>();
        int before = root.Journal.Created.Count;
        object gauge = wrappers.GaugeOfLazy();
        object other = root.Provider.GetRequiredService<IModuleWrappers>().GaugeOfLazy();

        await Assert.That(before).IsEqualTo(0);
        await Assert.That(ReferenceEquals(gauge, wrappers.GaugeOfFunc())).IsTrue();
        await Assert.That(ReferenceEquals(gauge, other)).IsTrue();
        await Assert.That(string.Join(",", root.Journal.Created)).IsEqualTo("ModuleGauge");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Lazy_CreationFails_SingletonIsCreatedAgainAndTransientKeepsTheException(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        IModuleWrappers wrappers = root.Provider.GetRequiredService<IModuleWrappers>();

        // The Lazy of a Singleton does not keep an exception (PublicationOnly). The Lazy of a Transient does
        Exception? gaugeFailure = SynchronousEntryTests.CatchWithFailure(wrappers.GaugeOfLazy);
        object gauge = wrappers.GaugeOfLazy();
        Exception? probeFailure = SynchronousEntryTests.CatchWithFailure(wrappers.ProbeOfLazy);
        Exception? probeAgain = FactoryTests.Catch(wrappers.ProbeOfLazy);

        await Assert.That(gaugeFailure).IsTypeOf<InvalidOperationException>();
        await Assert.That(gauge.GetType().Name).IsEqualTo("ModuleGauge");
        await Assert.That(probeFailure).IsTypeOf<InvalidOperationException>();
        await Assert.That(ReferenceEquals(probeFailure, probeAgain)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task LazyAndFunc_InternalTransient_LazyKeepsOneInstanceAndFuncCreatesOneForEachCall(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleWrappers wrappers = root.Provider.GetRequiredService<IModuleWrappers>();
        object probe = wrappers.ProbeOfLazy();
        object first = wrappers.ProbeOfFunc();
        object second = wrappers.ProbeOfFunc();

        await Assert.That(probe.GetType().Name).IsEqualTo("ModuleProbe");
        await Assert.That(ReferenceEquals(probe, wrappers.ProbeOfLazy())).IsTrue();
        await Assert.That(first.GetType().Name).IsEqualTo("ModuleProbe");
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(ReferenceEquals(first, probe)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Wrappers_InternalServiceTypeWithAKey_HaveThePartOfTheKey(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleWrappers wrappers = root.Provider.GetRequiredService<IModuleWrappers>();

        await Assert.That(wrappers.KeyedLazy).IsEqualTo("left");
        await Assert.That(wrappers.KeyedFunc).IsEqualTo("left");
        await Assert.That(wrappers.TaskIsCompleted).IsTrue();
        await Assert.That(wrappers.Task).IsEqualTo("right");
        await Assert.That(wrappers.LazyTask).IsEqualTo("right");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task FuncWithArguments_InternalArgumentAndResult_TheCallerSuppliesTheArguments(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleWrappers wrappers = root.Provider.GetRequiredService<IModuleWrappers>();

        await Assert.That(wrappers.Job("first", 4)).IsEqualTo("first:4:left");
        await Assert.That(wrappers.Job("second", 5)).IsEqualTo("second:5:left");
    }

    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, false)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task PairsAndDictionaries_InternalServiceType_HaveOnlyThePartsOfTheModule(ModuleOutput output, bool hostSuppliesServices)
    {
        // The pairs and the dictionaries do not include the keyed part that the host supplies
        await using ModuleRoot root = new(output, hostSuppliesServices ? ModuleHost.AddExternalServices : null);

        IModulePartMaps maps = root.Provider.GetRequiredService<IModulePartMaps>();

        await Assert.That(maps.Pair).IsEqualTo("left=left");
        await Assert.That(maps.Pairs).IsEqualTo(KeyedParts);
        await Assert.That(maps.ReadOnlyDictionary).IsEqualTo(KeyedParts);
        await Assert.That(maps.Dictionary).IsEqualTo(KeyedParts);
        await Assert.That(maps.Lazies).IsEqualTo(KeyedParts);
        await Assert.That(maps.Keyed).IsEqualTo("right=right");
        await Assert.That(maps.WithInternalKey).IsEqualTo(0);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task RequestByType_InternalTypesInTheCodeOfTheModule_AnsweredWithTheTypeEntries(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleLocator locator = scope.ServiceProvider.GetRequiredService<IModuleLocator>();

        await Assert.That(locator.Parts).IsEqualTo(Parts);
        await Assert.That(locator.KeyedPart).IsEqualTo("right");
        await Assert.That(locator.List).IsEqualTo(Parts);
        await Assert.That(locator.Dictionary).IsEqualTo(KeyedParts);
        await Assert.That(locator.Gauges).IsEqualTo(1);
        await Assert.That(locator.DiscoveredLazyHasTheSecret).IsTrue();
        await Assert.That(locator.ImplementationTypeIsTheGauge).IsTrue();
        await Assert.That(locator.KnowsTheTypes).IsTrue();
    }

    [Test]
    public async Task ModuleTag_NotIncluded_DemandsOfTheModuleHaveNoServiceOfTheModule()
    {
        // A demand has no tag, so each output that imports the module answers it: without the registrations of the
        // module, the collection has only the services of the fallback provider or of the user
        ServiceCollection external = new();
        ModuleHost.AddExternalServices(external);
        ModuleHost.AddExternalSecret(external);
        await using ServiceProvider fallback = external.BuildServiceProvider();
        using AppContainer container = new();
        using FallbackContainer withFallback = new(fallback);
        ServiceCollection services = new();
        ModuleHost.AddExternalServices(services);
        ModuleHost.AddExternalSecret(services);
        services.AddTestAot();
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Assert.That(ModuleHost.NamesOfParts(container.GetService(ModuleHost.ListOfParts))).IsEqualTo(string.Empty);
        await Assert.That(ModuleHost.NamesOfParts(withFallback.GetService(ModuleHost.ListOfParts))).IsEqualTo("external");
        await Assert.That(ModuleHost.NamesOfParts(provider.GetService(ModuleHost.ListOfParts))).IsEqualTo("external");

        // The wrapper of a service that the output does not have: only a container with a fallback provider creates it,
        // and the wrapper asks the fallback provider for the service
        await Assert.That(container.GetService(ModuleHost.LazySecret) is null).IsTrue();
        await Assert.That(ModuleHost.IsLazyOfTheExternalSecret(withFallback.GetService(ModuleHost.LazySecret))).IsTrue();
        await Assert.That(provider.GetService(ModuleHost.LazySecret) is null).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalDependencies_InternalTypesWithoutARegistration_DefaultValueOrAWrapperThatGetsNothing(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleAudit audit = root.Provider.GetRequiredService<IModuleAudit>();

        // Only a container without a fallback provider knows that the service of the wrappers does not exist. The other
        // outputs create the wrappers, and the wrappers get nothing
        await Assert.That(audit.Log is null).IsTrue();
        await Assert.That(audit.HasLazy).IsEqualTo(output is not ModuleOutput.Container);
        await Assert.That(audit.HasFunc).IsEqualTo(output is not ModuleOutput.Container);
        await Assert.That(audit.LogOfLazy() is null).IsTrue();
        await Assert.That(audit.LogOfFunc() is null).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalWrappers_HostSuppliesTheInternalService_WrappersGetItWithTheTypeEntry(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, ModuleHost.AddExternalServices);

        IModuleAudit audit = root.Provider.GetRequiredService<IModuleAudit>();
        object? ofLazy = audit.LogOfLazy();

        await Assert.That(audit.HasLazy).IsTrue();
        await Assert.That(audit.HasFunc).IsTrue();
        await Assert.That(ofLazy?.GetType().Name).IsEqualTo("ExternalLog");
        await Assert.That(ReferenceEquals(ofLazy, audit.LogOfFunc())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalDependency_HostRegistersTheOpenGeneric_ResolvedWithTheTypeEntry(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton(typeof(IHostLog<>), typeof(HostLog<>)));

        object? log = root.Provider.GetRequiredService<IModuleAudit>().Log;

        await Assert.That(log is not null).IsTrue();
        await Assert.That(log!.GetType().GetGenericTypeDefinition() == typeof(HostLog<>)).IsTrue();
        await Assert.That(log.GetType().GenericTypeArguments[0].Name).IsEqualTo("ModuleAudit");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AccessibleWrappers_InternalImplementationTypes_CastFromTheObjectOfTheEntry(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        HostPanel panel = root.Provider.GetRequiredService<HostPanel>();
        IModuleReport first = panel.Report();
        IModuleReport second = panel.Report();

        await Assert.That(ReferenceEquals(panel.Repository.Value, root.Provider.GetRequiredService<IModuleRepository>())).IsTrue();
        await Assert.That(first.Label).IsEqualTo("none");
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(string.Join(",", panel.Stores.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value.Key}"))).IsEqualTo("a=a,b=b");
        await Assert.That(string.Join(",", panel.Pairs.Select(static pair => $"{pair.Key}={pair.Value.Key}"))).IsEqualTo("a=a,b=b");
        await Assert.That(string.Join(",", panel.AnyKey.Select(static store => store.Key))).IsEqualTo("a,b");
        await Assert.That(ReferenceEquals(panel.Stores["a"], root.Provider.GetRequiredKeyedService<IModuleStore>("a"))).IsTrue();
    }
}
