using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The synchronous decorator chains of an imported module at run time (Module.Output.spec, "Decorator entry";
/// Container.Output.spec, "Service types", "Disposal"; ServiceCollection.Output.spec, "Decorator chain"). The decorators
/// and the implementation types are internal to the module: the text of a service shows its layers.
/// </summary>
public class DecoratorEntryTests
{
    // The first decorator of the array is the outermost layer. The array is not in the order of the names of the
    // decorators or of their declarations
    private const string Channel = "guard:no key(audit[null,InitialExtra,HostClock](cache(channel)))";
    private const string East = "guard:east(label:east:mark-east(channel:east))";
    private const string West = "guard:west(label:west:mark-west(channel:west))";
    private const string Duct = "cover(filter(lining(duct)))";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Chain_InternalLayers_FirstDecoratorIsTheOutermostLayerAndEachLayerGetsItsDependencies(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleChannel channel = first.ServiceProvider.GetRequiredService<IModuleChannel>();

        // The host supplies no IHostExtra: the parameter has its default value and the property keeps its initializer.
        // The registration has no key, so the optional [ServiceKey] parameter has its default value too
        await Assert.That(channel.Describe()).IsEqualTo(Channel);
        await Assert.That(ReferenceEquals(first.ServiceProvider.GetRequiredService<IModuleChannel>(), channel)).IsTrue();
        await Assert.That(ReferenceEquals(second.ServiceProvider.GetRequiredService<IModuleChannel>(), channel)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Chain_OptionalDependenciesOfALayerSuppliedAtRunTime_EntryUsesTheValues(ModuleOutput output)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton<IHostExtra, HostExtra>());
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleChannel channel = scope.ServiceProvider.GetRequiredService<IModuleChannel>();

        await Assert.That(channel.Describe()).IsEqualTo("guard:no key(audit[HostExtra,HostExtra,HostClock](cache(channel)))");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task KeyedChain_ServiceKeyAndInheritedKeyOfALayer_LayerGetsTheKeyOfTheDecoratedDefinition(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // One decorator entry serves the two keys, and the chain without a key
        IModuleChannel east = root.Provider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.East);
        IModuleChannel west = root.Provider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.West);

        await Assert.That(east.Describe()).IsEqualTo(East);
        await Assert.That(west.Describe()).IsEqualTo(West);
        await Assert.That(ReferenceEquals(scope.ServiceProvider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.East), east)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Chain_TwoServiceTypesOfOneDefinition_EachHasItsLayerAroundTheSameInstance(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleInlet inlet = scope.ServiceProvider.GetRequiredService<IModuleInlet>();
        IModuleOutlet outlet = scope.ServiceProvider.GetRequiredService<IModuleOutlet>();

        await Assert.That(inlet.Describe()).IsEqualTo("inlet-cap(valve)");
        await Assert.That(outlet.Describe()).IsEqualTo("outlet-cap(valve)");
        await Assert.That(ReferenceEquals(inlet.Core, outlet.Core)).IsTrue();
        await Assert.That(scope.ServiceProvider.GetRequiredService<IModuleValveReport>().ImplementationTypeIsTheCore).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Wrappers_OfADecoratedService_GiveTheOutermostLayer(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostChannelPanel panel = scope.ServiceProvider.GetRequiredService<HostChannelPanel>();
        IModuleChannel lazy = panel.Lazy.Value;
        IModuleChannel lazyEast = panel.LazyEast.Value;

        await Assert.That(lazy.Describe()).IsEqualTo(Channel);
        await Assert.That(ReferenceEquals(panel.Func(), lazy)).IsTrue();
        await Assert.That(ReferenceEquals(scope.ServiceProvider.GetRequiredService<IModuleChannel>(), lazy)).IsTrue();
        await Assert.That(lazyEast.Describe()).IsEqualTo(East);
        await Assert.That(ReferenceEquals(panel.FuncEast(), lazyEast)).IsTrue();
        await Assert.That(ReferenceEquals(root.Provider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.East), lazyEast)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Collections_OfADecoratedService_HaveTheOutermostLayers(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostChannelLists lists = scope.ServiceProvider.GetRequiredService<HostChannelLists>();
        IModuleChannel[] all = [.. lists.All];

        await Assert.That(all.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(all[0], scope.ServiceProvider.GetRequiredService<IModuleChannel>())).IsTrue();
        await Assert.That(all[0].Describe()).IsEqualTo(Channel);

        // The composition root has a chain of its own for the service type, with its own layer. The order is the order
        // of the names of the implementation types and then of the keys, and not of the registration attributes
        await Assert.That(string.Join(";", lists.AnyKey.Select(static channel => channel.Describe()))).IsEqualTo($"host-layer:host(host-channel);{East};{West}");
        await Assert.That(lists.Dictionary.Count).IsEqualTo(3);
        await Assert.That(ReferenceEquals(lists.Dictionary[HostChannel.Key], lists.AnyKey[0])).IsTrue();
        await Assert.That(ReferenceEquals(lists.Dictionary[IModuleChannel.East], lists.AnyKey[1])).IsTrue();
        await Assert.That(ReferenceEquals(lists.Dictionary[IModuleChannel.West], root.Provider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.West))).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task FuncWithAnArgument_TransientChain_BuildsANewChainForEachCall(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostChannelPanel panel = scope.ServiceProvider.GetRequiredService<HostChannelPanel>();
        IModuleStamp first = panel.Stamp("first");
        IModuleStamp second = panel.Stamp("second");

        await Assert.That(first.Describe()).IsEqualTo("frame:HostClock(ink(stamp:first))");
        await Assert.That(second.Describe()).IsEqualTo("frame:HostClock(ink(stamp:second))");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task TransientChain_EachRequest_GetsANewInstanceInANewChain(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleNote first = scope.ServiceProvider.GetRequiredService<IModuleNote>();
        IModuleNote second = scope.ServiceProvider.GetRequiredService<IModuleNote>();
        IModuleNote ofFunc = scope.ServiceProvider.GetRequiredService<HostChannelPanel>().Note();

        await Assert.That(first.Describe()).IsEqualTo("margin(note)");
        await Assert.That(second.Describe()).IsEqualTo("margin(note)");
        await Assert.That(ofFunc.Describe()).IsEqualTo("margin(note)");
        await Assert.That(ReferenceEquals(first, second) || ReferenceEquals(first.Core, second.Core)).IsFalse();
        await Assert.That(ReferenceEquals(ofFunc, second) || ReferenceEquals(ofFunc.Core, second.Core)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_Chain_EachRequestGetsTheOutermostLayer(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleDucts ducts = scope.ServiceProvider.GetRequiredService<IModuleDucts>();
        object? byType = root.Provider.GetService(ModuleDecorated.Duct);

        await Assert.That(ducts.Duct).IsEqualTo(Duct);
        await Assert.That(ducts.HaveTheSameDuct).IsEqualTo("lazy,func,collection,keyedLazy,dictionary");
        await Assert.That(ducts.Dictionary).IsEqualTo("scoped=seal(scoped-duct)");
        await Assert.That(ModuleDecorated.DescribeDuct(byType)).IsEqualTo(Duct);
        await Assert.That(ReferenceEquals(byType, ducts.DuctOfFunc())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ScopedChain_DisposesEachLayerFromTheOutermostOneAndThenTheInstance(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleChannel channel = scope.ServiceProvider.GetRequiredService<IModuleChannel>();
        await scope.DisposeAsync();

        // A container disposes each object one time. In MS.DI, the registration of the service type returned the
        // outermost layer, so MS.DI disposes it before the holder of the chain does (a documented difference)
        string guard = output is ModuleOutput.ServiceCollectionExtension ? "ChannelGuard,ChannelGuard" : "ChannelGuard";
        await Assert.That(channel.Describe()).IsEqualTo(Channel);
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo($"{guard},ChannelAudit,ChannelCache.DisposeAsync,ModuleChannel");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ScopedChainThatOnlyAWrapperResolved_DisposesEachObjectOneTime(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // No registration of the service type returned the outermost layer: in MS.DI, only the holder of the chain has it
        IModuleChannel channel = scope.ServiceProvider.GetRequiredService<HostChannelPanel>().Lazy.Value;
        await scope.DisposeAsync();

        await Assert.That(channel.Describe()).IsEqualTo(Channel);
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo("ChannelGuard,ChannelAudit,ChannelCache.DisposeAsync,ModuleChannel");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_SingletonChainsWithOneDisposableLayer_DisposeOnlyThatLayer(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The dictionary of the ducts has the Scoped chain, whose outermost layer is its only disposable object. The
        // Singleton chains: the middle layer of the duct, and the outermost layer of the keyed channel
        string duct = scope.ServiceProvider.GetRequiredService<IModuleDucts>().Duct;
        IModuleChannel east = scope.ServiceProvider.GetRequiredKeyedService<IModuleChannel>(IModuleChannel.East);
        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();

        await Assert.That(duct).IsEqualTo(Duct);
        await Assert.That(east.Describe()).IsEqualTo(East);
        await Assert.That(afterScope).IsEqualTo("DuctSeal");

        // The two Singleton chains do not depend on each other, so their order is not part of the test
        await Assert.That(string.Join(",", root.DisposedAfter(1).Split(',').Order())).IsEqualTo("ChannelGuard,DuctFilter");
    }

    [Test]
    [Arguments(ModuleOutput.Container, IModuleStack.Constructor, "StackThrowingTop", "StackMiddle,StackBottom")]
    [Arguments(ModuleOutput.Container, IModuleStack.Method, "StackFragileTop", "StackFragileTop,StackMiddle,StackBottom")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleStack.Constructor, "StackThrowingTop", "StackMiddle,StackBottom")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleStack.Method, "StackFragileTop", "StackFragileTop,StackMiddle,StackBottom")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleStack.Constructor, "StackThrowingTop", "StackMiddle,StackBottom")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleStack.Method, "StackFragileTop", "StackFragileTop,StackMiddle,StackBottom")]
    public async Task OutermostLayerFails_ScopedChain_DisposesTheCreatedLayersAndNotTheInstanceAndARetrySucceeds(
        ModuleOutput output, string key, string top, string disposedAtTheFailure)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // A layer whose constructor throws does not exist. A layer whose injection method throws exists: its decorator
        // entry disposes it, and then the composition root disposes the layers under it, outer layers first
        Exception? thrown = SynchronousEntryTests.CatchWithFailure(() => scope.ServiceProvider.GetRequiredKeyedService<IModuleStack>(key));
        IReadOnlyList<string> atTheFailure = root.Journal.Disposed;
        IModuleStack stack = scope.ServiceProvider.GetRequiredKeyedService<IModuleStack>(key);
        await scope.DisposeAsync();

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("The injection method failed.");
        await Assert.That(string.Join(",", atTheFailure)).IsEqualTo(disposedAtTheFailure);
        await Assert.That(stack.Describe()).IsEqualTo("top(middle(bottom(base)))");

        // The second chain is around the instance of the first one
        await Assert.That(root.Journal.Created.Count(static name => name == "StackBase")).IsEqualTo(1);
        // MS.DI disposes the outermost layer that the registration of the service type returned, and then the holder of
        // the chain disposes it again (a documented difference)
        string outermost = output is ModuleOutput.ServiceCollectionExtension ? $"{top},{top}" : top;
        await Assert.That(string.Join(",", root.Journal.Disposed.Skip(atTheFailure.Count))).IsEqualTo($"{outermost},StackMiddle,StackBottom,StackBase");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AfterDisposal_FuncOfAChain_TheResultDependsOnTheOutermostLayer(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleDucts ducts = scope.ServiceProvider.GetRequiredService<IModuleDucts>();
        object duct = ducts.DuctOfFunc();
        object scoped = ducts.ScopedOfFunc();

        // The outermost layer of the Scoped chain needs disposal, and its instance does not
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed);
        Exception? scopedFailure = FactoryTests.Catch(ducts.ScopedOfFunc);

        // The outermost layer of the Singleton chain needs no disposal, and its middle layer does
        await root.DisposeAsync();
        object? ductAgain = null;
        Exception? ductFailure = FactoryTests.Catch(() => ductAgain = ducts.DuctOfFunc());

        await Assert.That(ModuleDecorated.DescribeDuct(scoped)).IsEqualTo("seal(scoped-duct)");
        await Assert.That(afterScope).IsEqualTo("DuctSeal");
        await Assert.That(scopedFailure).IsTypeOf<ObjectDisposedException>();

        // A container keeps an outermost layer that needs no disposal (Container.Output.spec, "After disposal, and
        // concurrency"). A provider of MS.DI resolves nothing after its disposal
        if(output is ModuleOutput.ServiceCollectionExtension)
        {
            await Assert.That(ductFailure).IsTypeOf<ObjectDisposedException>();
        }
        else
        {
            await Assert.That(ductFailure is null).IsTrue();
            await Assert.That(ReferenceEquals(ductAgain, duct)).IsTrue();
            await Assert.That(ModuleDecorated.DescribeDuct(ductAgain)).IsEqualTo(Duct);
        }

        // A container creates a layer for the request after the disposal, and then disposes it
        await AsynchronousEntryTests.EachCreatedIsDisposedAsync(root.Journal);
    }
}
