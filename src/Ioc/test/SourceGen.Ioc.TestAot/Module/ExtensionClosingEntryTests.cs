using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The closing entries of a module for the open registrations of a module that it imports (Module.Output.spec, "Closing
/// entry"). The module closes them with its own internal types, and each closing entry calls the generic construction
/// entry of the imported module. Only the module can write these closed types, so the tests read each service through
/// <see cref="IModuleText"/>.
/// </summary>
public class ExtensionClosingEntryTests
{
    internal const string Tray = "tray<ExtensionDto>[null,3,null,InitialExtra,HostClock]";
    internal const string SuppliedTray = "tray<ExtensionDto>[ExternalLog`1,7,external,HostExtra,HostClock]";
    private const string PointTray = "tray<ExtensionPoint>[null,3,point:0,InitialExtra,HostClock]";
    private const string SuppliedPointTray = "tray<ExtensionPoint>[ExternalLog`1,7,point:7,HostExtra,HostClock]";

    /// <summary>
    /// Adds a value for each optional dependency of the closed forms. A container without a fallback provider does not
    /// use them.
    /// </summary>
    internal static void AddOptionalDependencies(IServiceCollection services)
    {
        ExtensionHost.AddExternalServices(services);
        services.AddSingleton<IHostExtra, HostExtra>();
        services.AddSingleton(typeof(int), 7);
    }

    /// <summary>The name of the log of a closed form: only the host supplies one.</summary>
    internal static string Log(bool supplied) => supplied ? "ExternalLog`1" : "null";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ClosingEntry_InternalTypeArgumentOfTheImporter_CreatesTheClosedTypeForEachLifetimeAndKey(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionLedger ledger = first.ServiceProvider.GetRequiredService<IExtensionLedger>();
        IExtensionLedger other = second.ServiceProvider.GetRequiredService<IExtensionLedger>();
        IModuleText transient = ledger.Transient();

        // No host supplies an optional dependency: each parameter has its default value, also the one of the internal
        // value type, and the property keeps its initializer. The generic entry of the imported module called its
        // internal injection method, and supplied the key
        await Assert.That(ledger.Tray.Describe()).IsEqualTo(Tray);
        await Assert.That(ledger.PointTray.Describe()).IsEqualTo(PointTray);
        await Assert.That(ledger.Single.Describe()).IsEqualTo("keyed-tray<ExtensionDto>:single[null]");
        await Assert.That(transient.Describe()).IsEqualTo("keyed-tray<ExtensionDto>:transient[null]");
        await Assert.That(ledger.Reel().Describe()).IsEqualTo($"reel<ExtensionDto>[{Tray},null]");

        // Scoped, Singleton and Transient
        await Assert.That(ReferenceEquals(ledger.Tray, other.Tray)).IsFalse();
        await Assert.That(ReferenceEquals(ledger.Reel(), ledger.Reel())).IsTrue();
        await Assert.That(ReferenceEquals(ledger.Reel(), other.Reel())).IsFalse();
        await Assert.That(ReferenceEquals(ledger.Single, other.Single)).IsTrue();
        await Assert.That(ReferenceEquals(ledger.Transient(), transient)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task ClosingEntry_OptionalDependencies_PassesEachFlagAndValueOnToTheGenericEntry(ModuleOutput output, bool supplied)
    {
        await using ModuleRoot root = new(output, AddOptionalDependencies);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionLedger ledger = scope.ServiceProvider.GetRequiredService<IExtensionLedger>();

        // The instances of the imported module received the values: the log and the seed with the internal type
        // argument, which the composition root has as objects, the value of the internal value type, and the values
        // of the accessible types
        string tray = supplied ? SuppliedTray : Tray;
        string log = Log(supplied);
        await Assert.That(ledger.Tray.Describe()).IsEqualTo(tray);
        await Assert.That(ledger.PointTray.Describe()).IsEqualTo(supplied ? SuppliedPointTray : PointTray);
        await Assert.That(ledger.Single.Describe()).IsEqualTo($"keyed-tray<ExtensionDto>:single[{log}]");
        await Assert.That(ledger.Transient().Describe()).IsEqualTo($"keyed-tray<ExtensionDto>:transient[{log}]");
        await Assert.That(ledger.Reel().Describe()).IsEqualTo($"reel<ExtensionDto>[{tray},{log}]");
        await Assert.That(ledger.Bin().Describe()).IsEqualTo($"bin<ExtensionDto>({tray},reel<ExtensionDto>[{tray},{log}],{log})");
    }

    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task AsynchronousClosingEntry_InternalTypeArgumentOfTheImporter_GivesTheTaskOfTheGenericEntry(ModuleOutput output, bool supplied)
    {
        await using ModuleRoot root = new(output, AddOptionalDependencies);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionTasks tasks = first.ServiceProvider.GetRequiredService<IExtensionTasks>();
        IExtensionTasks other = second.ServiceProvider.GetRequiredService<IExtensionTasks>();
        Task kiln = tasks.Kiln();
        Task reel = tasks.AsyncReel();
        await Task.WhenAll(kiln, reel, other.Kiln());

        // The asynchronous injection method and the asynchronous factory method of the imported module ran, with the
        // optional dependency of each one
        string log = Log(supplied);
        await Assert.That(await tasks.KilnAsync()).IsEqualTo($"kiln<ExtensionDto>[{(supplied ? SuppliedTray : Tray)},{log}]");
        await Assert.That(await tasks.AsyncReelAsync()).IsEqualTo($"async-reel<ExtensionDto>[async,{log}]");

        // The kiln is Scoped, and the reel of the asynchronous factory is a Singleton
        await Assert.That(ReferenceEquals(tasks.Kiln(), kiln)).IsTrue();
        await Assert.That(ReferenceEquals(other.Kiln(), kiln)).IsFalse();
        await Assert.That(ReferenceEquals(other.AsyncReel(), reel)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousClosingEntry_InjectionMethodFails_TheInstanceIsDisposedBeforeTheTaskFailsAndItStaysFailed(ModuleOutput output)
    {
        FormatException failure = new("The asynchronous injection method failed.");
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();
        IExtensionTasks tasks = first.ServiceProvider.GetRequiredService<IExtensionTasks>();

        root.Journal.AsyncFailure = failure;
        Task failed = tasks.Kiln();
        Exception? thrown = await AsynchronousEntryTests.CatchAsync(() => failed);

        // The generic entry of the imported module awaited the disposal of the instance, which records itself only
        // after a delay: the record exists when the task of the closing entry ends
        string atTheFailure = string.Join(",", root.Journal.Disposed);
        root.Journal.AsyncFailure = null;
        Task again = tasks.Kiln();
        string created = await second.ServiceProvider.GetRequiredService<IExtensionTasks>().KilnAsync();

        await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        await Assert.That(atTheFailure).IsEqualTo("kiln<ExtensionDto>");
        await Assert.That(ReferenceEquals(again, failed)).IsTrue();
        await Assert.That(created).IsEqualTo($"kiln<ExtensionDto>[{Tray},null]");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Demand_ResolveCallAndDiscoverOfTheImporter_CloseTheOpenRegistrationOfTheImportedModule(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionLocator locator = scope.ServiceProvider.GetRequiredService<IExtensionLocator>();

        // The variable hides the type from the generator, so only IocDiscover of the module is a demand for it
        Type discovered = ExtensionHost.TrayOfMark;
        IModuleText? ofDiscover = scope.ServiceProvider.GetService(discovered) as IModuleText;

        // The module closed the forms with its internal type arguments. It registers the log and the seed of one form:
        // each composition root supplies these optional dependencies. The composition root closed the form with the
        // public type argument, from the demand list of the module
        await Assert.That(locator.TrayOfMemo.Describe()).IsEqualTo("tray<ExtensionMemo>[MemoLog,3,memo,InitialExtra,HostClock]");
        await Assert.That(ofDiscover?.Describe()).IsEqualTo("tray<ExtensionMark>[null,3,null,InitialExtra,HostClock]");
        await Assert.That(locator.TrayOfGuid.Describe()).IsEqualTo($"tray<Guid>[null,3,{Guid.Empty},InitialExtra,HostClock]");
        await Assert.That(ReferenceEquals(locator.TrayOfMemo, locator.TrayOfMemo)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ConcreteRegistrationOfTheImporter_ClosedFormOfAnOpenRegistrationOfTheImportedModule_SuppressesTheDerivedRegistration(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionDrafts drafts = first.ServiceProvider.GetRequiredService<IExtensionDrafts>();
        IExtensionDrafts other = second.ServiceProvider.GetRequiredService<IExtensionDrafts>();

        // The concrete registration is Scoped, and the open registration with that key is a Singleton. The collection
        // has no derived registration for that key: the derived registration of the other key is before the concrete one
        await Assert.That(drafts.Single.Describe()).IsEqualTo("keyed-tray<ExtensionDraft>:single[null]");
        await Assert.That(ReferenceEquals(drafts.Single, first.ServiceProvider.GetRequiredService<IExtensionDrafts>().Single)).IsTrue();
        await Assert.That(ReferenceEquals(drafts.Single, other.Single)).IsFalse();
        await Assert.That(drafts.AnyKey).IsEqualTo("keyed-tray<ExtensionDraft>:transient[null];keyed-tray<ExtensionDraft>:single[null]");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_InstancesOfTheClosingEntries_AreDisposedByTheOwnerOfTheirLifetime(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionLedger ledger = scope.ServiceProvider.GetRequiredService<IExtensionLedger>();
        IExtensionTasks tasks = scope.ServiceProvider.GetRequiredService<IExtensionTasks>();
        string reel = ledger.Reel().Describe();
        await Task.WhenAll(tasks.Kiln(), tasks.AsyncReel());
        await scope.DisposeAsync();
        string[] afterScope = root.Disposed.Split(',');
        int countAfterScope = root.Journal.Disposed.Count;
        await root.DisposeAsync();

        // The return type of the factory method does not show that the reel is disposable: the owner finds it at run
        // time. The reel and the kiln depend on the tray of their type argument. The two trays do not depend on each
        // other, so their order is not part of the test
        await Assert.That(reel).IsEqualTo($"reel<ExtensionDto>[{Tray},null]");
        await Assert.That(string.Join(",", afterScope.Order(StringComparer.Ordinal)))
            .IsEqualTo("kiln<ExtensionDto>,reel<ExtensionDto>,tray<ExtensionDto>,tray<ExtensionPoint>");
        await Assert.That(Array.IndexOf(afterScope, "reel<ExtensionDto>")).IsLessThan(Array.IndexOf(afterScope, "tray<ExtensionDto>"));
        await Assert.That(Array.IndexOf(afterScope, "kiln<ExtensionDto>")).IsLessThan(Array.IndexOf(afterScope, "tray<ExtensionDto>"));

        // The Singleton of the asynchronous factory method
        await Assert.That(root.DisposedAfter(countAfterScope)).IsEqualTo("async-reel<ExtensionDto>");
    }
}
