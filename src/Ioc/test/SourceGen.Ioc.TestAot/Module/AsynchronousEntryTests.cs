using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The asynchronous instance definitions of an imported module at run time (Module.Output.spec, "Construction entry";
/// Container.Output.spec, "Imported instance definitions"; ServiceCollection.Output.spec, "Asynchronous closed
/// definitions"). An output gives only the task of an asynchronous service, so each test gets it from a dependency site.
/// </summary>
public class AsynchronousEntryTests
{
    // The candidates of the composition root are before and after the candidates of the module, and the synchronous
    // candidates are not together
    private const string Signals = "host-slow,module-quick,module-slow,host-quick";

    /// <summary>Gets the exception of <paramref name="resolve"/>, or of the task that it returns.</summary>
    internal static async Task<Exception?> CatchAsync(Func<Task> resolve)
    {
        try
        {
            await resolve();
            return null;
        }
        catch(Exception e)
        {
            return e;
        }
    }

    /// <summary>Waits until the journal has one disposal for each creation that it recorded.</summary>
    internal static async Task EachCreatedIsDisposedAsync(ModuleJournal journal)
    {
        long start = Environment.TickCount64;
        while(!journal.Created.Order().SequenceEqual(journal.Disposed.Order()))
        {
            if(Environment.TickCount64 - start > 30_000)
            {
                throw new TimeoutException($"Created: {string.Join(",", journal.Created)}. Disposed: {string.Join(",", journal.Disposed)}.");
            }

            await Task.Delay(10);
        }
    }

    private static async Task<string> NamesAsync(IEnumerable<Task<IModuleSignal>> signals)
        => string.Join(",", (await Task.WhenAll(signals)).Select(static signal => signal.Name));

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Singleton_InternalImplementationType_EntryAwaitsTheInjectionMethodAndEachRequestGetsTheSameTask(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        HostAsyncPanel panel = first.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        HostAsyncPanel other = second.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        IModuleFeed feed = await panel.Feed;

        await Assert.That(feed.Ready).IsTrue();
        await Assert.That(feed.Steps).IsEqualTo("sync;async;later;");
        await Assert.That(feed.Extra is null).IsTrue();
        await Assert.That(ReferenceEquals(panel.LazyFeed.Value, panel.Feed)).IsTrue();
        await Assert.That(ReferenceEquals(panel.FuncFeed(), panel.Feed)).IsTrue();
        await Assert.That(ReferenceEquals(other.Feed, panel.Feed)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalDependency_SuppliedAtRunTime_AsynchronousEntryUsesTheValue(ModuleOutput output)
    {
        HostExtra extra = new();
        await using ModuleRoot root = new(output, services => services.AddSingleton<IHostExtra>(extra));
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleFeed feed = await scope.ServiceProvider.GetRequiredService<HostAsyncPanel>().Feed;

        await Assert.That(ReferenceEquals(feed.Extra, extra)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ScopedAndTransient_InternalImplementationTypes_OneTaskForEachScopeAndOneForEachCall(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        HostAsyncPanel panel = first.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        HostAsyncPanel other = second.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        IModuleTicket ticket = await panel.Tickets();

        await Assert.That((await panel.Stream).Ready).IsTrue();
        await Assert.That(ReferenceEquals(panel.FuncStream(), panel.Stream)).IsTrue();
        await Assert.That(ReferenceEquals(await other.Stream, await panel.Stream)).IsFalse();
        await Assert.That(ticket.Ready).IsTrue();
        await Assert.That(ReferenceEquals(await panel.Tickets(), ticket)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsyncFactory_InternalMethod_EntryAwaitsTheMethod(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        HostAsyncPanel panel = first.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        HostAsyncPanel other = second.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        IModuleDigest digest = await panel.Digest;

        await Assert.That(digest.Clock is HostClock).IsTrue();
        await Assert.That(ReferenceEquals(other.Digest, panel.Digest)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsyncFactory_NoTaskOrNoResult_TheTaskFailsWithTheNameOfTheFactory(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        HostAsyncPanel panel = scope.ServiceProvider.GetRequiredService<HostAsyncPanel>();

        Exception? noResult = await CatchAsync(() => panel.NoResult());
        Exception? noTask = await CatchAsync(() => panel.NoTask());

        await Assert.That(noResult).IsTypeOf<InvalidOperationException>();
        await Assert.That(noResult!.Message).Contains("SourceGen.Ioc.TestCase.ModuleAsyncSources.CreateNoResultAsync()");
        await Assert.That(noTask).IsTypeOf<InvalidOperationException>();
        await Assert.That(noTask!.Message).Contains("SourceGen.Ioc.TestCase.ModuleAsyncSources.CreateNoTaskAsync()");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ResultsOfTheTasks_EachIsDisposedOneTime(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        HostAsyncPanel panel = scope.ServiceProvider.GetRequiredService<HostAsyncPanel>();
        IModuleAsyncWrappers wrappers = scope.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();

        // The implementation types give the kind of the disposal. For the results of the factories (the digest and the
        // cursor), the output tests the object at run time
        await Task.WhenAll(panel.Feed, panel.Stream, panel.Digest, wrappers.Index, wrappers.Atlas, wrappers.Cursor);
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed.Order());
        await root.DisposeAsync();

        // Only the owner of an asynchronous definition disposes the result, also in MS.DI
        await Assert.That(afterScope).IsEqualTo("ModuleCursor,ModuleStream");
        await Assert.That(string.Join(",", root.Journal.Disposed.Skip(2).Order())).IsEqualTo("ModuleDigest,ModuleFeed,ModuleIndex");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousService_RequestedByType_TheServiceIsNotRegisteredAndTheCollectionOfItsTasksIs(ModuleOutput output)
    {
        // The types go through variables, so the calls are not demands
        Type service = typeof(IModuleFeed);
        Type tasks = typeof(IEnumerable<Task<IModuleFeed>>);
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        HostAsyncPanel panel = scope.ServiceProvider.GetRequiredService<HostAsyncPanel>();

        Task<IModuleFeed>[] all = [.. (IEnumerable<Task<IModuleFeed>>)root.Provider.GetRequiredService(tasks)];

        await Assert.That(root.Provider.GetService(service) is null).IsTrue();
        await Assert.That(all.Length).IsEqualTo(1);
        await Assert.That(ReferenceEquals(all[0], panel.Feed)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task CollectionOfTasks_CandidatesOfTheModuleAndOfTheCompositionRoot_HasEachSynchronousAndAsynchronousOne(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostAsyncPanel panel = scope.ServiceProvider.GetRequiredService<HostAsyncPanel>();

        // The order does not use the assembly of a candidate: it is the order of the names of the types and factories.
        // It also does not put the synchronous candidates first
        await Assert.That(await NamesAsync(panel.Signals)).IsEqualTo(Signals);
        await Assert.That(await NamesAsync(panel.KeyedSignals)).IsEqualTo(Signals);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task CollectionOfTasks_RequestedByTypeWithAKey_HasTheCandidatesOfTheKey(ModuleOutput output)
    {
        Type tasks = typeof(IEnumerable<Task<IModuleSignal>>);
        Type services = typeof(IEnumerable<IModuleSignal>);
        await using ModuleRoot root = new(output);
        IKeyedServiceProvider provider = (IKeyedServiceProvider)root.Provider;

        IEnumerable<Task<IModuleSignal>> ofTheModule = (IEnumerable<Task<IModuleSignal>>)provider.GetRequiredKeyedService(tasks, IModuleSignal.ModuleSlow);
        IEnumerable<Task<IModuleSignal>> ofTheHost = (IEnumerable<Task<IModuleSignal>>)provider.GetRequiredKeyedService(tasks, IModuleSignal.HostQuick);
        IEnumerable<Task<IModuleSignal>> anyKey = (IEnumerable<Task<IModuleSignal>>)provider.GetRequiredKeyedService(tasks, KeyedService.AnyKey);

        await Assert.That(await NamesAsync(ofTheModule)).IsEqualTo(IModuleSignal.ModuleSlow);
        await Assert.That(await NamesAsync(ofTheHost)).IsEqualTo(IModuleSignal.HostQuick);
        await Assert.That(await NamesAsync(anyKey)).IsEqualTo(Signals);

        // The service type has asynchronous candidates. A container cannot give the collection of the services. MS.DI
        // has only the synchronous candidates (a documented difference)
        if(output is ModuleOutput.ServiceCollectionExtension)
        {
            IEnumerable<IModuleSignal> synchronous = (IEnumerable<IModuleSignal>)root.Provider.GetRequiredService(services);
            await Assert.That(string.Join(",", synchronous.Select(static signal => signal.Name))).IsEqualTo("module-quick,host-quick");
        }
        else
        {
            await Assert.That(() => root.Provider.GetService(services)).ThrowsExactly<InvalidOperationException>();
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_EachRequestInTheScope_GetsTheSameTask(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleAsyncWrappers wrappers = first.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();
        IModuleAsyncWrappers same = first.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();
        IModuleAsyncWrappers other = second.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();

        await Assert.That(await wrappers.DescribeAsync()).IsEqualTo("ModuleIndex:True,ModuleAtlas,ModuleCursor");
        await Assert.That(ReferenceEquals(wrappers.IndexOfLazy(), wrappers.Index)).IsTrue();
        await Assert.That(ReferenceEquals(wrappers.IndexOfFunc(), wrappers.Index)).IsTrue();
        await Assert.That(ReferenceEquals(same.Index, wrappers.Index)).IsTrue();
        await Assert.That(ReferenceEquals(other.Index, wrappers.Index)).IsTrue();
        await Assert.That(ReferenceEquals(wrappers.AtlasOfFunc(), wrappers.Atlas)).IsTrue();
        await Assert.That(ReferenceEquals(other.Atlas, wrappers.Atlas)).IsTrue();
        await Assert.That(ReferenceEquals(wrappers.CursorOfLazy(), wrappers.Cursor)).IsTrue();
        await Assert.That(ReferenceEquals(wrappers.CursorOfFunc(), wrappers.Cursor)).IsTrue();
        await Assert.That(ReferenceEquals(same.Cursor, wrappers.Cursor)).IsTrue();
        await Assert.That(ReferenceEquals(other.Cursor, wrappers.Cursor)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_RequestedByTypeWithoutADemand_TheCollectionOfItsTasksIsRegistered(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleAsyncWrappers wrappers = scope.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();

        Task[]? tasks = ModuleAsyncHost.TasksOf(root.Provider.GetService(ModuleAsyncHost.TasksOfIndex));

        await Assert.That(tasks is { Length: 1 }).IsTrue();
        await Assert.That(ReferenceEquals(tasks![0], wrappers.Index)).IsTrue();

        // A container also has the task itself, and cannot give the collection of the services. MS.DI has no
        // registration for the task, and its collection has only the synchronous candidates (documented differences)
        if(output is ModuleOutput.ServiceCollectionExtension)
        {
            await Assert.That(root.Provider.GetService(ModuleAsyncHost.TaskOfIndex) is null).IsTrue();
            await Assert.That(ModuleAsyncHost.CountOf(root.Provider.GetService(ModuleAsyncHost.Indexes))).IsEqualTo(0);
        }
        else
        {
            await Assert.That(ReferenceEquals(root.Provider.GetService(ModuleAsyncHost.TaskOfIndex), wrappers.Index)).IsTrue();
            await Assert.That(() => root.Provider.GetService(ModuleAsyncHost.Indexes)).ThrowsExactly<InvalidOperationException>();
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_FuncWithAnArgument_CreatesATaskForEachCall(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleAsyncWrappers wrappers = scope.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();

        await Assert.That(await wrappers.JobAsync("first")).IsEqualTo("first");
        await Assert.That(await wrappers.JobAsync("second")).IsEqualTo("second");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_CollectionsOfTasks_HaveEachCandidateInOrderAndTheTaskOfTheKey(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleBeacons beacons = root.Provider.GetRequiredService<IModuleBeacons>();

        // The order is the order of the names of the types, and not of the keys
        await Assert.That(await beacons.AllAsync()).IsEqualTo("quick,slow");
        await Assert.That(await beacons.KeyedAsync()).IsEqualTo("zulu,alpha");
        await Assert.That(await beacons.OfTheKeyAsync()).IsEqualTo("alpha");
        await Assert.That(await beacons.DictionaryAsync()).IsEqualTo("alpha=alpha,zulu=zulu");
        await Assert.That(beacons.SynchronousAreCompleted).IsTrue();
        await Assert.That(beacons.HaveTheTaskOfTheKey).IsEqualTo("pair,dictionary,collection,anyKey");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AfterDisposal_TaskOfAnInternalServiceTypeWhoseResultIsDisposed_FuncThrows(ModuleOutput output)
    {
        // The disposal disposes the results, so it also removes the tasks of the service types that it kept. A Func from
        // before the disposal must create the task again (Container.Output.spec, "After disposal, and concurrency").
        // The service types have no decorator chain, so the resolver of the instance throws: the Func gives no task.
        // A provider of MS.DI throws for each resolution after its disposal
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleAsyncWrappers wrappers = scope.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();
        await Task.WhenAll(wrappers.Index, wrappers.Cursor);
        await scope.DisposeAsync();
        string afterScope = string.Join(",", root.Journal.Disposed);

        Exception? cursor = FactoryTests.Catch(wrappers.CursorOfFunc);
        await root.DisposeAsync();
        int indexes = root.Journal.Disposed.Count(static name => name == "ModuleIndex");
        Exception? index = FactoryTests.Catch(wrappers.IndexOfFunc);
        Exception? again = FactoryTests.Catch(wrappers.IndexOfFunc);

        await Assert.That(afterScope).IsEqualTo("ModuleCursor");
        await Assert.That(cursor).IsTypeOf<ObjectDisposedException>();
        await Assert.That(indexes).IsEqualTo(1);
        await Assert.That(index).IsTypeOf<ObjectDisposedException>();
        await Assert.That(again).IsTypeOf<ObjectDisposedException>();

        // A container can create an instance for a request after the disposal. It then disposes that instance, and it
        // does not wait for the disposal
        await EachCreatedIsDisposedAsync(root.Journal);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AfterDisposal_TaskOfAnInternalServiceTypeWhoseResultNeedsNoDisposal_ContainerKeepsTheTask(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleAsyncWrappers wrappers = scope.ServiceProvider.GetRequiredService<IModuleAsyncWrappers>();
        await Task.WhenAll(wrappers.Atlas, wrappers.Memo);

        // The memo is a Scoped service, and the atlas is a Singleton
        await scope.DisposeAsync();
        Task? memo = null;
        Exception? memoFailure = FactoryTests.Catch(() => memo = wrappers.MemoOfFunc());
        await root.DisposeAsync();
        Task? atlas = null;
        Exception? atlasFailure = FactoryTests.Catch(() => atlas = wrappers.AtlasOfFunc());

        // A container keeps an instance that needs no disposal, and the task of its service type. A provider of MS.DI
        // resolves nothing after its disposal
        if(output is ModuleOutput.ServiceCollectionExtension)
        {
            await Assert.That(memoFailure).IsTypeOf<ObjectDisposedException>();
            await Assert.That(atlasFailure).IsTypeOf<ObjectDisposedException>();
        }
        else
        {
            await Assert.That(memoFailure is null).IsTrue();
            await Assert.That(ReferenceEquals(memo, wrappers.Memo)).IsTrue();
            await Assert.That(atlasFailure is null).IsTrue();
            await Assert.That(ReferenceEquals(atlas, wrappers.Atlas)).IsTrue();
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container, IModuleAsyncFragile.Disposable, "AsyncFragileDisposable")]
    [Arguments(ModuleOutput.Container, IModuleAsyncFragile.AsyncDisposable, "AsyncFragileAsyncDisposable.DisposeAsync")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleAsyncFragile.Disposable, "AsyncFragileDisposable")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleAsyncFragile.AsyncDisposable, "AsyncFragileAsyncDisposable.DisposeAsync")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleAsyncFragile.Disposable, "AsyncFragileDisposable")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleAsyncFragile.AsyncDisposable, "AsyncFragileAsyncDisposable.DisposeAsync")]
    public async Task AsynchronousInjectionMethodFails_EntryDisposesTheInstanceAndTheTaskOfTheScopeStaysFailed(ModuleOutput output, string key, string disposal)
    {
        FormatException failure = new("The asynchronous injection method failed.");
        await using ModuleRoot root = new(output);
        AsyncServiceScope first = root.Provider.CreateAsyncScope();
        AsyncServiceScope second = root.Provider.CreateAsyncScope();
        Func<Task<IModuleAsyncFragile>> create = first.ServiceProvider.GetRequiredService<HostFragilePanel>().Fragile(key);

        root.Journal.AsyncFailure = failure;
        Task<IModuleAsyncFragile> failed = create();
        Exception? thrown = await CatchAsync(() => failed);

        // The entry awaited the disposal: the record exists when the task of the entry ends
        string afterFailure = string.Join(",", root.Journal.Disposed);
        root.Journal.AsyncFailure = null;
        Task<IModuleAsyncFragile> again = create();
        IModuleAsyncFragile created = await second.ServiceProvider.GetRequiredService<HostFragilePanel>().Fragile(key)();
        await first.DisposeAsync();
        string afterFirstScope = string.Join(",", root.Journal.Disposed);
        await second.DisposeAsync();

        await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        await Assert.That(afterFailure).IsEqualTo(disposal);
        await Assert.That(ReferenceEquals(again, failed)).IsTrue();
        await Assert.That(created is null).IsFalse();

        // A failed task has no instance. Only the owner disposes the result of the second scope, also in MS.DI
        await Assert.That(afterFirstScope).IsEqualTo(disposal);
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo(disposal + "," + disposal);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousInjectionMethodFails_DisposalFailsToo_TheTaskHasTheFirstException(ModuleOutput output)
    {
        FormatException failure = new("The asynchronous injection method failed.");
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        Func<Task<IModuleAsyncFragile>> create = scope.ServiceProvider.GetRequiredService<HostFragilePanel>().Fragile(IModuleAsyncFragile.ThrowingDisposable);

        root.Journal.AsyncFailure = failure;
        Exception? thrown = await CatchAsync(create);

        await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo("AsyncFragileThrowingDisposable");
    }
}
