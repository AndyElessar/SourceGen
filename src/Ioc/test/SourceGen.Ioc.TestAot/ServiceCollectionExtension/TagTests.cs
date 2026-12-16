using SourceGen.Ioc.TestAot.Container;

namespace SourceGen.Ioc.TestAot.ServiceCollectionExtension;

/// <summary>
/// The run-time tags of the service collection extension (ServiceCollection.Output.spec, "Tags", "Decorator chain" and
/// "Number of disposals"), and the <c>IncludeTags</c> of a container with the same services (Analysis.Model.spec, "Tags").
/// </summary>
public class TagTests
{
    private static ServiceProvider Build(params ReadOnlySpan<string> tags)
    {
        ServiceCollection services = new();
        services.AddTestAot(tags);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task AddTestAot_NoTag_DoesNotRegisterTheDefinitionsWithTags()
    {
        using ServiceProvider provider = Build();

        await Assert.That(provider.GetService<ITagged>() is null).IsTrue();
        await Assert.That(provider.GetService<TaggedService>() is null).IsTrue();
        await Assert.That(provider.GetService<TaggedConsumer>() is null).IsTrue();
    }

    [Test]
    [Arguments(TagNames.Tagged)]
    [Arguments(TagNames.Other)]
    public async Task AddTestAot_OneOfTheTagsOfADefinition_RegistersIt(string tag)
    {
        using ServiceProvider provider = Build(tag);

        await Assert.That(provider.GetService<ITagged>() is TaggedService).IsTrue();
    }

    [Test]
    public async Task AddTestAot_UnknownTag_RegistersOnlyTheDefinitionsWithoutTags()
    {
        using ServiceProvider provider = Build("unknown");

        await Assert.That(provider.GetService<ITagged>() is null).IsTrue();
        await Assert.That(provider.GetRequiredService<TagStoreHost>().ByKey.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AddTestAot_WrapperAndTheTagsSelectItsCandidate_UsesTheRegisteredWrapper()
    {
        using ServiceProvider provider = Build(TagNames.Consumer, TagNames.Tagged);

        TaggedConsumer consumer = provider.GetRequiredService<TaggedConsumer>();

        await Assert.That(ReferenceEquals(consumer.Lazy, provider.GetRequiredService<Lazy<ITagged>>())).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Lazy.Value, provider.GetRequiredService<ITagged>())).IsTrue();
    }

    [Test]
    public async Task AddTestAot_WrapperAndTheTagsExcludeItsCandidate_TheSiteCreatesTheWrapper()
    {
        using ServiceProvider provider = Build(TagNames.Consumer);

        TaggedConsumer consumer = provider.GetRequiredService<TaggedConsumer>();

        // No registration of the wrapper exists. The wrapper of the site resolves the service when it is called
        await Assert.That(provider.GetService<Lazy<ITagged>>() is null).IsTrue();
        await Assert.That(() => consumer.Lazy.Value).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task AddTestAot_DictionaryAndPairs_HaveTheCandidatesThatTheTagsSelect()
    {
        using ServiceProvider plain = Build();
        using ServiceProvider tagged = Build(TagNames.Tagged);

        TagStoreHost withoutTag = plain.GetRequiredService<TagStoreHost>();
        TagStoreHost withTag = tagged.GetRequiredService<TagStoreHost>();

        await Assert.That(string.Join(",", withoutTag.ByKey.Keys.Order())).IsEqualTo("a");
        await Assert.That(string.Join(",", withoutTag.Pairs.Select(static p => p.Key).Order())).IsEqualTo("a");
        await Assert.That(string.Join(",", withTag.ByKey.Keys.Order())).IsEqualTo("a,b");
        await Assert.That(string.Join(",", withTag.Pairs.Select(static p => p.Key).Order())).IsEqualTo("a,b");
        await Assert.That(withTag.ByKey["b"] is TaggedTagStore).IsTrue();
        await Assert.That(ReferenceEquals(withTag.ByKey["b"], tagged.GetRequiredKeyedService<ITagStore>("b"))).IsTrue();
    }

    [Test]
    public async Task AddTestAot_DictionaryOrOtherCollectionTypeRequestedByTypeWithAnyKey_Throws()
    {
        // The container returns the content for this request. MS.DI resolves only an IEnumerable<T> with AnyKey
        // (a documented difference, ADR IocRewrite/0031)
        using ServiceProvider provider = Build();
        using IServiceScope scope = provider.CreateScope();
        Type dictionary = typeof(IReadOnlyDictionary<string, ITagStore>);
        Type plugins = typeof(IReadOnlyCollection<IPlugin>);

        await Assert.That(provider.GetService(dictionary) is IReadOnlyDictionary<string, ITagStore> { Count: 1 }).IsTrue();
        await Assert.That(() => provider.GetKeyedService(dictionary, KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();

        // The dependency site builds the collection itself
        await Assert.That(scope.ServiceProvider.GetRequiredService<PluginHost>().Keyed.Count).IsEqualTo(1);
        await Assert.That(() => scope.ServiceProvider.GetKeyedService(plugins, KeyedService.AnyKey)).ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task AddTestAot_PairsRequestedByTypeWithAKey_HaveTheCandidatesOfThatKeyThatTheTagsSelect()
    {
        // The registration for AnyKey also answers each key without a registration of its own
        using ServiceProvider plain = Build();
        using ServiceProvider tagged = Build(TagNames.Tagged);

        await Assert.That(Keys(plain, KeyedService.AnyKey)).IsEqualTo("a");
        await Assert.That(Keys(tagged, KeyedService.AnyKey)).IsEqualTo("a,b");
        await Assert.That(Keys(tagged, null)).IsEqualTo("a,b");
        await Assert.That(Keys(tagged, "b")).IsEqualTo("b");
        await Assert.That(Keys(plain, "b")).IsEqualTo("");
        await Assert.That(Keys(tagged, "unknown")).IsEqualTo("");

        static string Keys(ServiceProvider provider, object? key)
        {
            Type pairs = typeof(IEnumerable<KeyValuePair<string, ITagStore>>);
            return string.Join(",", ((IEnumerable<KeyValuePair<string, ITagStore>>)provider.GetRequiredKeyedService(pairs, key)).Select(static p => p.Key).Order());
        }
    }

    [Test]
    public async Task AddTestAot_TagsSelectTwoCandidatesOfOneDictionaryKey_ThrowsBeforeItRegisters()
    {
        ServiceCollection services = new();
        InvalidOperationException? thrown = null;
        try
        {
            services.AddTestAot(TagNames.Duplicate);
        }
        catch(InvalidOperationException exception)
        {
            thrown = exception;
        }

        await Assert.That(thrown is not null).IsTrue();
        await Assert.That(thrown!.Message.Contains("more than one registration for key")).IsTrue();
        await Assert.That(services.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AddTestAot_DisposableTransientChain_ScopeDisposesEachObjectOneTimeOuterLayersFirst()
    {
        using ServiceProvider provider = Build(TagNames.Tagged);
        IServiceScope scope = provider.CreateScope();
        TagLog log = scope.ServiceProvider.GetRequiredService<TagLog>();
        IChained outer = scope.ServiceProvider.GetRequiredService<IChained>();
        IChained middle = outer.Inner!;
        IChained implementation = middle.Inner!;

        scope.Dispose();

        await Assert.That(outer is ChainOuter && middle is ChainMiddle && implementation is ChainedService).IsTrue();
        await Assert.That(string.Join(",", log.Disposed)).IsEqualTo("outer,middle,implementation");
        await Assert.That(outer.Disposals + middle.Disposals + implementation.Disposals).IsEqualTo(3);
    }

    [Test]
    public async Task AddTestAot_DisposableTransientChainThroughWrappers_ScopeDisposesEachObjectOneTime()
    {
        using ServiceProvider provider = Build(TagNames.Tagged);
        IServiceScope scope = provider.CreateScope();
        ChainHost host = scope.ServiceProvider.GetRequiredService<ChainHost>();
        IChained fromLazy = host.Lazy.Value;
        IChained first = host.Create();
        IChained second = host.Create();
        IChained[] all = [fromLazy, fromLazy.Inner!, fromLazy.Inner!.Inner!, first, first.Inner!, first.Inner!.Inner!, second, second.Inner!, second.Inner!.Inner!];

        scope.Dispose();

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(all.Distinct().Count()).IsEqualTo(9);
        await Assert.That(all.All(static c => c.Disposals == 1)).IsTrue();
    }

    [Test]
    public async Task AddTestAot_AsyncOnlyTransientThroughAFunc_DisposeAsyncOfTheScopeDisposesIt()
    {
        await using ServiceProvider provider = Build(TagNames.Tagged);
        AsyncServiceScope scope = provider.CreateAsyncScope();
        AsyncOnlyHandle first = scope.ServiceProvider.GetRequiredService<AsyncOnlyHost>().Create();
        AsyncOnlyHandle second = scope.ServiceProvider.GetRequiredService<AsyncOnlyHost>().Create();

        await scope.DisposeAsync();

        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(first.Disposals).IsEqualTo(1);
        await Assert.That(second.Disposals).IsEqualTo(1);
    }

    [Test]
    public async Task AddTestAot_ChainThatAFuncWithArgumentsBuilds_ScopeDisposesTheInnerObjectsAndTheCallerTheOutermostLayer()
    {
        using ServiceProvider provider = Build(TagNames.Tagged);
        IServiceScope scope = provider.CreateScope();
        LeveledHost host = scope.ServiceProvider.GetRequiredService<LeveledHost>();
        ILeveled first = host.Create(1);
        ILeveled second = host.Create(2);

        scope.Dispose();

        await Assert.That(first is LeveledOuter && first.Inner is LeveledMiddle && first.Inner!.Inner is LeveledService).IsTrue();
        await Assert.That(first.Level).IsEqualTo(1);
        await Assert.That(second.Level).IsEqualTo(2);

        // The holder owns the middle layer and the implementation instance. The caller owns the outermost layer
        await Assert.That(first.Disposals).IsEqualTo(0);
        await Assert.That(second.Disposals).IsEqualTo(0);
        await Assert.That(first.Inner!.Disposals).IsEqualTo(1);
        await Assert.That(first.Inner!.Inner!.Disposals).IsEqualTo(1);
        await Assert.That(second.Inner!.Disposals).IsEqualTo(1);
        await Assert.That(second.Inner!.Inner!.Disposals).IsEqualTo(1);
        await Assert.That(() => host.Create(3)).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task AddTestAot_TagsExcludeTheSuppressor_RegistersTheDerivedRegistration()
    {
        using ServiceProvider provider = Build();

        ISlot<int> first = provider.GetRequiredService<ISlot<int>>();
        ISlot<int> second = provider.GetRequiredService<ISlot<int>>();
        SlotHost host = provider.GetRequiredService<SlotHost>();

        // The derived registration is Transient
        await Assert.That(first is Slot<int>).IsTrue();
        await Assert.That(ReferenceEquals(first, second)).IsFalse();
        await Assert.That(provider.GetServices<ISlot<int>>().Count()).IsEqualTo(1);
        await Assert.That(host.ByKey.Count).IsEqualTo(1);
        await Assert.That(host.ByKey["slot"] is KeyedSlot<int>).IsTrue();
        await Assert.That(host.Pairs.Count()).IsEqualTo(1);
    }

    [Test]
    public async Task AddTestAot_TagsIncludeTheSuppressor_RegistersOnlyTheConcreteRegistration()
    {
        using ServiceProvider provider = Build(TagNames.Suppressor);

        ISlot<int> first = provider.GetRequiredService<ISlot<int>>();
        ISlot<int> second = provider.GetRequiredService<ISlot<int>>();
        SlotHost host = provider.GetRequiredService<SlotHost>();

        // The concrete registration is Singleton. In the dictionary it wins over the derived registration of its key.
        // The collection of pairs has both
        await Assert.That(first is Slot<int>).IsTrue();
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(provider.GetServices<ISlot<int>>().Count()).IsEqualTo(1);
        await Assert.That(host.ByKey.Count).IsEqualTo(1);
        await Assert.That(host.ByKey["slot"] is IntSlot).IsTrue();
        await Assert.That(host.Pairs.Count()).IsEqualTo(2);
    }

    [Test]
    public async Task TaggedContainer_IncludeTags_HasTheDefinitionsWithOneOfItsTags()
    {
        using TaggedContainer root = new();
        using AppContainer plain = new();

        TaggedConsumer consumer = root.GetRequiredService<TaggedConsumer>();

        // TaggedService has the tag "other". Its wrapper is the one of the container
        await Assert.That(root.GetRequiredService<ITagged>() is TaggedService).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Lazy, root.GetRequiredService<Lazy<ITagged>>())).IsTrue();
        await Assert.That(ReferenceEquals(consumer.Lazy.Value, root.GetRequiredService<ITagged>())).IsTrue();

        // A definition with another tag is not in the container, and a container without IncludeTags has none of them
        await Assert.That(string.Join(",", root.GetRequiredService<TagStoreHost>().ByKey.Keys.Order())).IsEqualTo("a");
        await Assert.That(root.GetService<TagLog>() is null).IsTrue();
        await Assert.That(plain.GetService<ITagged>() is null).IsTrue();
        await Assert.That(plain.GetService<TaggedConsumer>() is null).IsTrue();
    }
}
