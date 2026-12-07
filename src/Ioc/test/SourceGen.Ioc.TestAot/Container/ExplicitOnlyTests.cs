using SourceGen.Ioc.TestAot;

namespace SourceGen.Ioc.TestAot.Container;

/// <summary>The <c>ExplicitOnly</c> container (Semantics.spec, "Registration scope"; Analysis.Model.spec, "Views").</summary>
public class ExplicitOnlyTests
{
    [Test]
    public async Task IsolatedContainer_ResolvesTheRegistrationsOnIt()
    {
        using IsolatedContainer root = new();
        using IsolatedContainer scope = root.CreateScope();

        IIsolated isolated = root.GetRequiredService<IIsolated>();

        await Assert.That(ReferenceEquals(scope.GetRequiredService<IsolatedHost>().Isolated, isolated)).IsTrue();
        await Assert.That(ReferenceEquals(root.GetRequiredService<Isolated>(), isolated)).IsTrue();
    }

    [Test]
    public async Task IsolatedContainer_DoesNotHaveTheRegistrationsOfTheAssembly()
    {
        using IsolatedContainer root = new();

        await Assert.That(root.GetService<Journal>() is null).IsTrue();
        await Assert.That(root.GetServices<IPlugin>().Any()).IsFalse();
    }

    [Test]
    public async Task OtherOutputs_DoNotHaveTheRegistrationsOfAnExplicitOnlyContainer()
    {
        using AppContainer root = new();
        ServiceCollection services = new();
        services.AddTestAot();
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Assert.That(root.GetService<IIsolated>() is null).IsTrue();
        await Assert.That(root.GetService<IsolatedHost>() is null).IsTrue();
        await Assert.That(provider.GetService<IIsolated>() is null).IsTrue();
        await Assert.That(provider.GetService<IsolatedHost>() is null).IsTrue();
    }

    [Test]
    public async Task DuplicateKeyContainer_TwoRegisteredKeysEqualAtRunTime_FailsWhenTheTypeInitializes()
    {
        TypeInitializationException? thrown = null;
        try
        {
            using DuplicateKeyContainer root = new();
            root.GetKeyedService<IAliased>("a");
        }
        catch(TypeInitializationException exception)
        {
            thrown = exception;
        }

        // A nested type holds the tables, so the runtime can wrap the exception more than one time
        Exception? inner = thrown;
        while(inner is TypeInitializationException)
        {
            inner = inner.InnerException;
        }

        await Assert.That(thrown is not null).IsTrue();
        await Assert.That(inner is InvalidOperationException).IsTrue();
    }
}
