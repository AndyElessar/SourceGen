using SourceGen.Ioc.TestAot.Container;
using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The synchronous construction entries of an imported module at run time (Module.Output.spec, "Construction entry").
/// The implementation types are internal to the module, so the tests see only their interfaces.
/// </summary>
public class SynchronousEntryTests
{
    /// <summary>Runs <paramref name="resolve"/> while <see cref="ModuleFailure.IsOn"/> is set, so the creation of the fragile services throws.</summary>
    internal static Exception? CatchWithFailure(Func<object?> resolve)
    {
        ModuleFailure.IsOn = true;
        try
        {
            return FactoryTests.Catch(resolve);
        }
        finally
        {
            ModuleFailure.IsOn = false;
        }
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GetService_InternalImplementationTypes_CreatedOnceForTheirLifetime(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleResource resource = first.ServiceProvider.GetRequiredService<IModuleResource>();
        IModuleSession session = first.ServiceProvider.GetRequiredService<IModuleSession>();
        IModuleSession other = second.ServiceProvider.GetRequiredService<IModuleSession>();

        await Assert.That(ReferenceEquals(resource.Session, session)).IsTrue();
        await Assert.That(ReferenceEquals(session, other)).IsFalse();
        await Assert.That(ReferenceEquals(session.Repository, other.Repository)).IsTrue();
        await Assert.That(ReferenceEquals(session.Repository, root.Provider.GetRequiredService<IModuleRepository>())).IsTrue();
        await Assert.That(session.Repository.Clock is HostClock).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GetKeyedService_OneImplementationTypeWithTwoKeys_EachEntrySuppliesItsKey(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleStore a = root.Provider.GetRequiredKeyedService<IModuleStore>("a");
        IModuleStore b = root.Provider.GetRequiredKeyedService<IModuleStore>("b");

        await Assert.That(a.Key).IsEqualTo("a");
        await Assert.That(b.Key).IsEqualTo("b");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalDependencies_NotSupplied_EntryUsesTheDefaultValues(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleReport report = root.Provider.GetRequiredService<IModuleReport>();

        await Assert.That(report.Extra is null).IsTrue();
        await Assert.That(report.Label).IsEqualTo("none");
        await Assert.That(report.Retries).IsEqualTo(3);
        await Assert.That(report.Level).IsEqualTo(ModuleLevel.High);
        await Assert.That(report.Limit is null).IsTrue();
        await Assert.That(ReferenceEquals(report.MemberExtra, ModuleObjects.DefaultExtra)).IsTrue();

        // A registered optional dependency and the required dependency of the internal injection method
        await Assert.That(ReferenceEquals(report.Repository, root.Provider.GetRequiredService<IModuleRepository>())).IsTrue();
        await Assert.That(report.Clock is HostClock).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task OptionalDependencies_SuppliedAtRunTime_EntryUsesTheValue(ModuleOutput output)
    {
        HostExtra extra = new();
        await using ModuleRoot root = new(output, services =>
        {
            services.AddSingleton<IHostExtra>(extra);
            services.AddSingleton("supplied");
            services.AddSingleton(typeof(int), 7);
            services.AddSingleton(typeof(ModuleLevel), ModuleLevel.Low);
            services.AddSingleton(typeof(int?), 9);
        });

        IModuleReport report = root.Provider.GetRequiredService<IModuleReport>();

        await Assert.That(ReferenceEquals(report.Extra, extra)).IsTrue();
        await Assert.That(ReferenceEquals(report.MemberExtra, extra)).IsTrue();
        await Assert.That(report.Label).IsEqualTo("supplied");
        await Assert.That(report.Retries).IsEqualTo(7);
        await Assert.That(report.Level).IsEqualTo(ModuleLevel.Low);
        await Assert.That(report.Limit).IsEqualTo(9);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Dispose_ImportedServices_DisposedBeforeTheirDependencies(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();
        IModuleResource resource = scope.ServiceProvider.GetRequiredService<IModuleResource>();

        // The return type of the factory does not show that the object is disposable
        IModuleHandle handle = root.Provider.GetRequiredService<IModuleHandle>();
        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();

        await Assert.That(resource).IsNotNull();
        await Assert.That(handle).IsNotNull();
        await Assert.That(afterScope).IsEqualTo("ModuleResource,ModuleSession");

        // The handle and the repository do not depend on each other, so their order is not part of the test
        string[] afterRoot = [.. root.Disposed.Split(',').Skip(2).Order()];
        await Assert.That(string.Join(",", afterRoot)).IsEqualTo("ModuleHandle,ModuleRepository");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Instance_InternalStaticMember_ReturnedAndNotDisposed(ModuleOutput output)
    {
        ModuleRoot root = new(output);

        ModuleConstant constant = root.Provider.GetRequiredService<ModuleConstant>();
        await root.DisposeAsync();

        await Assert.That(ReferenceEquals(constant, ModuleObjects.Constant)).IsTrue();
        await Assert.That(constant.IsDisposed).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Factory_ReturnsNull_ThrowsWithTheNameOfTheFactory(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        Exception? thrown = FactoryTests.Catch(() => root.Provider.GetRequiredKeyedService<IModuleHandle>(ModuleObjects.NullKey));

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).Contains("SourceGen.Ioc.TestCase.ModuleSources.CreateNull()");
    }

    [Test]
    [Arguments(ModuleOutput.Container, IModuleFragile.Disposable, "FragileDisposable")]
    [Arguments(ModuleOutput.Container, IModuleFragile.AsyncDisposable, "FragileAsyncDisposable")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFragile.Disposable, "FragileDisposable")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFragile.AsyncDisposable, "FragileAsyncDisposable")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFragile.Disposable, "FragileDisposable")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFragile.AsyncDisposable, "FragileAsyncDisposable")]
    public async Task InjectionMethodThrows_EntryDisposesTheInstanceAndTheNextRequestCreatesANewOne(ModuleOutput output, string key, string name)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        Exception? thrown = CatchWithFailure(() => scope.ServiceProvider.GetRequiredKeyedService<IModuleFragile>(key));
        int afterFailure = root.Journal.Disposed.Count(n => n == name);
        IModuleFragile created = scope.ServiceProvider.GetRequiredKeyedService<IModuleFragile>(key);
        int beforeDisposal = root.Journal.Disposed.Count(n => n == name);
        await scope.DisposeAsync();
        int afterDisposal = root.Journal.Disposed.Count(n => n == name);

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("The injection method failed.");
        await Assert.That(afterFailure).IsEqualTo(1);
        await Assert.That(created is null).IsFalse();
        await Assert.That(beforeDisposal).IsEqualTo(1);

        // The scope disposes only the second instance. MS.DI can dispose it more than one time (a documented difference)
        await Assert.That(output is ModuleOutput.ServiceCollectionExtension ? afterDisposal > 1 : afterDisposal == 2).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container, IModuleFragile.ThrowingDisposable, "FragileThrowingDisposable")]
    [Arguments(ModuleOutput.Container, IModuleFragile.PendingDisposable, "FragilePendingDisposable")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFragile.ThrowingDisposable, "FragileThrowingDisposable")]
    [Arguments(ModuleOutput.FallbackContainer, IModuleFragile.PendingDisposable, "FragilePendingDisposable")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFragile.ThrowingDisposable, "FragileThrowingDisposable")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, IModuleFragile.PendingDisposable, "FragilePendingDisposable")]
    public async Task InjectionMethodThrows_DisposalFailsOrDoesNotComplete_TheCallerGetsTheFirstException(ModuleOutput output, string key, string name)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // On another thread with a time limit, because an entry that waits for the disposal would block the test forever
        Exception? thrown;
        try
        {
            thrown = await Task.Run(() => CatchWithFailure(() => scope.ServiceProvider.GetRequiredKeyedService<IModuleFragile>(key)))
                .WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            root.Journal.DisposalGate.TrySetResult();
        }

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown!.Message).IsEqualTo("The injection method failed.");
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo(name);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task InternalServiceType_RequiredAndOptionalDependency_EntryCastsTheObject(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        await Assert.That(root.Provider.GetRequiredService<IModuleVault>().HasTheSameSecret).IsTrue();
    }

    [Test]
    public async Task ModuleTag_NotIncluded_TheImportedServicesAreNotRegistered()
    {
        // The variable hides the type from the generator, so the calls are not demands
        Type repository = typeof(IModuleRepository);
        using AppContainer container = new();
        ServiceCollection services = new();
        services.AddTestAot();
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Assert.That(container.GetService(repository) is null).IsTrue();
        await Assert.That(provider.GetService(repository) is null).IsTrue();
    }
}
