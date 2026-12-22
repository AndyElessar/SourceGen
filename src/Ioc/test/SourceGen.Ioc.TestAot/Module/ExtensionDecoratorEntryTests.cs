using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The decorator entries of a module for the open registrations of a module that it imports (Module.Output.spec,
/// "Decorator entry", "Closing entry"). The module closes the open registrations with its own internal types. Each
/// closed decorator of such a chain has an entry of the module, which calls the generic decorator entry of the imported
/// module. Each layer puts its name around the text of its inner object.
/// </summary>
public class ExtensionDecoratorEntryTests
{
    private const string Hose = "guard:no key[keyed-tray<ExtensionDto>:single[null],null,HostClock](clamp(hose<ExtensionDto>))";
    private const string MainHose = "guard:main[keyed-tray<ExtensionDto>:single[null],null,HostClock](hose<ExtensionDto>)";
    private const string OwnHose = "guard:own[keyed-tray<ExtensionDto>:single[null],null,null](extension-hose)";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ClosedDecoratorEntry_InternalTypeArgumentOfTheImporter_BuildsTheChainWithTheLayersWhoseServiceTypeAndConstraintsFit(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionChains chains = first.ServiceProvider.GetRequiredService<IExtensionChains>();
        IExtensionChains other = second.ServiceProvider.GetRequiredService<IExtensionChains>();
        IModuleHose<int> ofInt32 = first.ServiceProvider.GetRequiredService<IModuleHose<int>>();

        // The first decorator of the array is the outermost layer. The closed decorator applies only to its own service
        // type, and the decorator with the constraint needs a value type. The decorator entry of the imported module
        // called the internal injection method of the outermost layer, and each layer got the key of its definition
        await Assert.That(chains.Hose().Describe()).IsEqualTo(Hose);
        await Assert.That(chains.PointHose().Describe())
            .IsEqualTo("guard:no key[keyed-tray<ExtensionPoint>:single[null],null,HostClock](gauge(clamp(hose<ExtensionPoint>)))");
        await Assert.That(chains.MainHose().Describe()).IsEqualTo(MainHose);

        // The composition root closes the form with a type argument that it can write, with the generic entries
        await Assert.That(ofInt32.Describe())
            .IsEqualTo("guard:no key[keyed-tray<Int32>:single[null],null,HostClock](int-audit(gauge(clamp(hose<Int32>))))");

        // A Scoped chain, and a Singleton chain for the key
        await Assert.That(ReferenceEquals(chains.Hose(), chains.Hose())).IsTrue();
        await Assert.That(ReferenceEquals(chains.Hose(), other.Hose())).IsFalse();
        await Assert.That(ReferenceEquals(chains.MainHose(), other.MainHose())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task ClosedDecoratorEntry_OptionalDependencyOfALayer_PassesTheFlagAndTheValueOnToTheGenericDecoratorEntry(ModuleOutput output, bool supplied)
    {
        await using ModuleRoot root = new(output, ExtensionClosingEntryTests.AddOptionalDependencies);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionChains chains = scope.ServiceProvider.GetRequiredService<IExtensionChains>();
        string wick = await scope.ServiceProvider.GetRequiredService<IExtensionTasks>().WickAsync();

        // The log has the internal type argument: the composition root has it as an object
        string log = ExtensionClosingEntryTests.Log(supplied);
        await Assert.That(chains.Hose().Describe())
            .IsEqualTo($"guard:no key[keyed-tray<ExtensionDto>:single[{log}],{log},HostClock](clamp(hose<ExtensionDto>))");
        await Assert.That(chains.MainHose().Describe()).IsEqualTo($"guard:main[keyed-tray<ExtensionDto>:single[{log}],{log},HostClock](hose<ExtensionDto>)");
        await Assert.That(wick)
            .IsEqualTo($"seal:no key(warm[{(supplied ? ExtensionClosingEntryTests.SuppliedTray : ExtensionClosingEntryTests.Tray)},{log}](wick<ExtensionDto>))");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ClosedDecoratorEntry_SameClosedDecoratorFromTheTwoModules_EachDefinitionUsesTheEntryOfItsSource(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionChains chains = scope.ServiceProvider.GetRequiredService<IExtensionChains>();
        IExtensionHoseLists lists = scope.ServiceProvider.GetRequiredService<IExtensionHoseLists>();

        // The layer of the derived registration comes from the decorator entry of the imported module, which calls the
        // internal injection method. The importer creates the layer of its own registration itself: it does not see
        // that method, so this layer has no clock
        await Assert.That(chains.MainHose().Describe()).IsEqualTo(MainHose);
        await Assert.That(chains.OwnHose().Describe()).IsEqualTo(OwnHose);

        // The derived registration is before the concrete one. The name of the concrete one is before the other name
        await Assert.That(lists.AnyKey).IsEqualTo($"{MainHose};{OwnHose}");
        await Assert.That(lists.Keys).IsEqualTo("main,own");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousClosedDecoratorEntry_InternalTypeArgumentOfTheImporter_GivesTheTaskOfTheChain(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionTasks tasks = first.ServiceProvider.GetRequiredService<IExtensionTasks>();
        IExtensionTasks other = second.ServiceProvider.GetRequiredService<IExtensionTasks>();
        Task wick = tasks.Wick();
        await Task.WhenAll(wick, other.Wick());
        string text = await tasks.WickAsync();
        bool sameInTheScope = ReferenceEquals(tasks.Wick(), wick);
        bool sameInAnotherScope = ReferenceEquals(other.Wick(), wick);
        await first.DisposeAsync();
        string afterScope = root.Disposed;
        await second.DisposeAsync();
        await root.DisposeAsync();

        await Assert.That(text).IsEqualTo($"seal:no key(warm[{ExtensionClosingEntryTests.Tray},null](wick<ExtensionDto>))");
        await Assert.That(sameInTheScope).IsTrue();
        await Assert.That(sameInAnotherScope).IsFalse();

        // The layers from the outermost one, then the instance, and then the tray that a layer depends on. The owner
        // prefers DisposeAsync for a layer with the two kinds of disposal
        await Assert.That(afterScope).IsEqualTo("seal<ExtensionDto>.DisposeAsync,warm<ExtensionDto>,wick<ExtensionDto>,tray<ExtensionDto>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ChainsOfClosedDecorators_DisposeEachLayerFromTheOutermostOneAndThenTheInstance(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionChains chains = scope.ServiceProvider.GetRequiredService<IExtensionChains>();
        string hose = chains.Hose().Describe();
        string main = chains.MainHose().Describe();
        string own = chains.OwnHose().Describe();
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed);
        await root.DisposeAsync();

        // Only a Func resolved each chain: no registration of a service type returned an outermost layer, so MS.DI
        // disposes each object one time too
        await Assert.That(hose).IsEqualTo(Hose);
        await Assert.That(main).IsEqualTo(MainHose);
        await Assert.That(own).IsEqualTo(OwnHose);
        await Assert.That(afterScope).IsEqualTo("guard<ExtensionDto>:no key,clamp<ExtensionDto>,hose<ExtensionDto>");

        // The two Singleton chains do not depend on each other, so only the order in each chain is part of the test.
        // The instance of the chain of the importer needs no disposal
        string[] afterRoot = [.. root.Journal.Disposed.Skip(3)];
        await Assert.That(string.Join(",", afterRoot.Order(StringComparer.Ordinal))).IsEqualTo("guard<ExtensionDto>:main,guard<ExtensionDto>:own,hose<ExtensionDto>");
        await Assert.That(Array.IndexOf(afterRoot, "guard<ExtensionDto>:main")).IsLessThan(Array.IndexOf(afterRoot, "hose<ExtensionDto>"));
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OutermostLayerFails_ChainOfClosedDecorators_DisposesTheCreatedLayersAndNotTheInstanceAndARetrySucceeds(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IExtensionChains chains = scope.ServiceProvider.GetRequiredService<IExtensionChains>();

        // The internal injection method of the outermost layer throws: the decorator entry of the imported module
        // disposes that layer, and then the composition root disposes the layer under it
        Exception? thrown = SynchronousEntryTests.CatchWithFailure(chains.Hose);
        IReadOnlyList<string> atTheFailure = root.Journal.Disposed;
        IModuleText hose = chains.Hose();
        await scope.DisposeAsync();

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("The injection method failed.");
        await Assert.That(string.Join(",", atTheFailure)).IsEqualTo("guard<ExtensionDto>:no key,clamp<ExtensionDto>");
        await Assert.That(hose.Describe()).IsEqualTo(Hose);

        // The second chain is around the instance of the first one
        await Assert.That(root.Journal.Created.Count(static name => name == "hose<ExtensionDto>")).IsEqualTo(1);
        await Assert.That(string.Join(",", root.Journal.Disposed.Skip(atTheFailure.Count))).IsEqualTo("guard<ExtensionDto>:no key,clamp<ExtensionDto>,hose<ExtensionDto>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousLayerFails_ChainOfClosedDecorators_TheCreatedLayersAreDisposedBeforeTheTaskFailsAndItStaysFailed(ModuleOutput output)
    {
        FormatException failure = new("The asynchronous injection method failed.");
        await using ModuleRoot root = new(output);
        AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();
        IExtensionTasks tasks = first.ServiceProvider.GetRequiredService<IExtensionTasks>();

        root.Journal.AsyncFailure = failure;
        Task failed = tasks.Wick();
        Exception? thrown = await AsynchronousEntryTests.CatchAsync(() => failed);

        // The decorator entry of the imported module awaited the disposal of its layer, and then the chain awaited the
        // disposal of the layer under it: the two records exist when the task ends
        string atTheFailure = string.Join(",", root.Journal.Disposed);
        root.Journal.AsyncFailure = null;
        Task again = tasks.Wick();
        string created = await second.ServiceProvider.GetRequiredService<IExtensionTasks>().WickAsync();
        await first.DisposeAsync();

        await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        await Assert.That(atTheFailure).IsEqualTo("seal<ExtensionDto>.DisposeAsync,warm<ExtensionDto>");
        await Assert.That(ReferenceEquals(again, failed)).IsTrue();
        await Assert.That(created).IsEqualTo($"seal:no key(warm[{ExtensionClosingEntryTests.Tray},null](wick<ExtensionDto>))");

        // The failed chain has no layer. The failure did not dispose its instance: the scope does
        await Assert.That(root.Disposed).IsEqualTo(atTheFailure + ",wick<ExtensionDto>,tray<ExtensionDto>");
    }
}
