using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// A module that imports another module, in one composition root (Module.Output.spec, "Import rules", "Read sequence";
/// Analysis.Model.spec, "Ordering", "Views"). The composition root flattens the registrations of the two modules into
/// one dependency graph, and creates each instance with the entries of the module that declares it.
/// </summary>
public class ExtensionCompositionTests
{
    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task Service_OfTheImporter_GetsTheInstancesOfTheImportedModule(ModuleOutput output, bool supplied)
    {
        ModuleRoot root = new(output, static services => services.AddSingleton<IHostExtra, HostExtra>());
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionReport report = scope.ServiceProvider.GetRequiredService<IExtensionReport>();
        bool sameSession = ReferenceEquals(report.Session, scope.ServiceProvider.GetRequiredService<IModuleSession>());
        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();

        await Assert.That(sameSession).IsTrue();
        await Assert.That(ReferenceEquals(report.Repository, report.Session.Repository)).IsTrue();
        await Assert.That(ReferenceEquals(report.Journal, root.Journal)).IsTrue();
        await Assert.That(report.Store.Key).IsEqualTo("b");
        await Assert.That(report.Extra is HostExtra).IsEqualTo(supplied);

        // The service of the importer depends on the session, and the session depends on the repository
        await Assert.That(afterScope).IsEqualTo("ExtensionReport,ModuleSession");
        await Assert.That(root.Disposed).IsEqualTo("ExtensionReport,ModuleSession,ModuleRepository");
    }

    [Test]
    [Arguments(ModuleOutput.Container, "null")]
    [Arguments(ModuleOutput.FallbackContainer, "HostExtra")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, "HostExtra")]
    public async Task Chain_DecoratorOfTheImporter_TheLayerAndTheInstanceGetTheServicesOfTheImportedModule(ModuleOutput output, string extra)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton<IHostExtra, HostExtra>());
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionGate gate = scope.ServiceProvider.GetRequiredService<IExtensionGate>();
        await scope.DisposeAsync();

        // The instance has a decorator chain of the imported module, which is a Singleton
        await Assert.That(gate.Describe()).IsEqualTo($"cover[True,{extra}](gate[guard:east(label:east:mark-east(channel:east))])");
        await Assert.That(root.Disposed).IsEqualTo("GateCover,ExtensionGate");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_OpenRegistrationOfTheImporter_ItsDependenciesCloseTheOpenRegistrationsOfTheImportedModule(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionShelf<int> ofInt32 = scope.ServiceProvider.GetRequiredService<IExtensionShelf<int>>();
        IExtensionShelf<ModuleLevel> ofLevel = scope.ServiceProvider.GetRequiredService<IExtensionShelf<ModuleLevel>>();
        IExtensionShelf<HostHidden> ofHidden = scope.ServiceProvider.GetRequiredService<IExtensionShelf<HostHidden>>();
        IExtensionBin<int> bin = scope.ServiceProvider.GetRequiredService<IExtensionBin<int>>();
        IModuleText binOfDto = scope.ServiceProvider.GetRequiredService<IExtensionLedger>().Bin();

        // The composition root calls the generic entry of each module with the type arguments that it can write: a
        // type of the framework, a public type of the imported module, and an internal type of its own assembly
        await Assert.That(ofInt32.Describe()).IsEqualTo("shelf<Int32>(crate<Int32>,tray<Int32>[null,3,0,InitialExtra,HostClock])");
        await Assert.That(ofLevel.Describe()).IsEqualTo("shelf<ModuleLevel>(crate<ModuleLevel>,tray<ModuleLevel>[null,3,Low,InitialExtra,HostClock])");
        await Assert.That(ofHidden.Describe()).IsEqualTo("shelf<HostHidden>(crate<HostHidden>,tray<HostHidden>[null,3,null,InitialExtra,HostClock])");
        await Assert.That(bin.Describe())
            .IsEqualTo("bin<Int32>(tray<Int32>[null,3,0,InitialExtra,HostClock],reel<Int32>[tray<Int32>[null,3,0,InitialExtra,HostClock],null],null)");

        // The importer closes its open registration with its internal type, and then the open registrations of the
        // imported module that the closed form depends on
        const string Tray = ExtensionClosingEntryTests.Tray;
        await Assert.That(binOfDto.Describe()).IsEqualTo($"bin<ExtensionDto>({Tray},reel<ExtensionDto>[{Tray},null],null)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Collection_ServiceTypeWithRegistrationsOfTheTwoModulesAndOfTheCompositionRoot_HasTheOrderOfTheNames(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        HostBadgeList list = root.Provider.GetRequiredService<HostBadgeList>();

        // The order of the full names of the implementation types. The registration of the importer is between the two
        // registrations of the module that it imports, and the two registrations of the composition root are at the
        // ends: the assembly of a registration and the structure of the imports have no effect
        await Assert.That(list.Names).IsEqualTo("host,alpha,extension,omega,host-last");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Wrappers_TypesThatOnlyTheImporterCanWrite_ComeFromItsWrapperEntries(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionWrappers wrappers = scope.ServiceProvider.GetRequiredService<IExtensionWrappers>();

        // The internal service type of the importer
        await Assert.That(wrappers.Slip).IsEqualTo("slip[HostClock]");
        await Assert.That(wrappers.HaveTheSameSlip).IsEqualTo("lazy,func,collection,array,task");
        await Assert.That(wrappers.Dictionary).IsEqualTo("left=slip:left,right=slip:right");
        await Assert.That(wrappers.AnyKey).IsEqualTo("slip:left,slip:right");
        await Assert.That(wrappers.Pair).IsEqualTo("left=slip:left");

        // A service type of the imported module with an internal type argument of the importer
        await Assert.That(wrappers.Tray).IsEqualTo(ExtensionClosingEntryTests.Tray);
        await Assert.That(wrappers.HaveTheSameTray).IsEqualTo("lazy,func,collection,list,task");
        await Assert.That(wrappers.Trays).IsEqualTo("single=keyed-tray<ExtensionDto>:single[null],transient=keyed-tray<ExtensionDto>:transient[null]");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Import_ModuleThatTwoPathsLeadTo_HasEachRegistrationOneTime(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The composition root imports the module itself, and the importer that it imports does too
        HostPanel panel = scope.ServiceProvider.GetRequiredService<HostPanel>();
        IExtensionReport report = scope.ServiceProvider.GetRequiredService<IExtensionReport>();
        IModuleSession session = scope.ServiceProvider.GetRequiredService<IModuleSession>();
        IModuleRepository repository = panel.Repository.Value;
        string badges = scope.ServiceProvider.GetRequiredService<HostBadgeList>().Names;
        await scope.DisposeAsync();
        await root.DisposeAsync();

        // Each collection has one element for each registration of the module
        await Assert.That(panel.AnyKey.Length).IsEqualTo(2);
        await Assert.That(panel.Stores.Count).IsEqualTo(2);
        await Assert.That(panel.Pairs.Count()).IsEqualTo(2);
        await Assert.That(badges).IsEqualTo("host,alpha,extension,omega,host-last");

        // One Singleton for the services of the two modules and for the composition root
        await Assert.That(ReferenceEquals(report.Repository, session.Repository)).IsTrue();
        await Assert.That(ReferenceEquals(report.Repository, repository)).IsTrue();
        await Assert.That(ReferenceEquals(report.Journal, root.Journal)).IsTrue();

        // MS.DI disposes the same instance more than one time (a documented difference), so only a container shows
        // that there is one registration
        if(output is not ModuleOutput.ServiceCollectionExtension)
        {
            await Assert.That(root.Journal.Disposed.Count(static name => name == "ModuleRepository")).IsEqualTo(1);
        }
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_RequiredDependencyThatOnlyTheHostSupplies_ClosedFormGetsItFromTheHost(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton<IHostLog<int>, HostLog<int>>());
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // Only the dependency site of the panel asks for the closed form: a resolve call would be a demand of each
        // composition root of the assembly
        HostClaimPanel panel = scope.ServiceProvider.GetRequiredService<HostClaimPanel>();

        await Assert.That(panel.Claim.Describe()).IsEqualTo("claim<Int32>[HostLog`1]");
    }

    [Test]
    public async Task Container_WithoutAFallbackProvider_HasNoClosedFormWhoseRequiredDependencyOnlyAHostSupplies()
    {
        await using ModuleRoot root = new(ModuleOutput.Container);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The container does not register the panel, so it has no demand for the closed form and no missing dependency.
        // The type of the request is in a variable: a type that the call shows would be a demand
        Type claim = typeof(IModuleClaim<int>);
        await Assert.That(scope.ServiceProvider.GetService<HostClaimPanel>()).IsNull();
        await Assert.That(scope.ServiceProvider.GetService(claim)).IsNull();
    }
}
