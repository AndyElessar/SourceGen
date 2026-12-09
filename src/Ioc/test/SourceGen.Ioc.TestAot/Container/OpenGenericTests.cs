namespace SourceGen.Ioc.TestAot.Container;

/// <summary>Open registrations in the container (Analysis.Model.spec, "Closing" and "Single service").</summary>
public class OpenGenericTests
{
    [Test]
    public async Task GetService_ClosedFormsOfAnOpenRegistration_ResolveAsRegistered()
    {
        using AppContainer root = new();

        BinConsumer consumer = root.GetRequiredService<BinConsumer>();

        await Assert.That(consumer.Numbers).IsTypeOf<Bin<int>>();
        await Assert.That(root.GetRequiredService<IBin<int>>()).IsSameReferenceAs(consumer.Numbers);
        await Assert.That(root.GetRequiredService<Bin<int>>()).IsSameReferenceAs(consumer.Numbers);
        await Assert.That(consumer.Numbers.Journal).IsSameReferenceAs(root.GetRequiredService<Journal>());
    }

    [Test]
    public async Task GetService_ConcreteAndDerivedRegistrations_ConcreteWinsAndTheCollectionHasBoth()
    {
        using AppContainer root = new();

        BinConsumer consumer = root.GetRequiredService<BinConsumer>();
        IBin<string>[] all = [.. consumer.AllStrings];

        await Assert.That(consumer.Strings).IsTypeOf<StringBin>();
        await Assert.That(root.GetRequiredService<IBin<string>>()).IsSameReferenceAs(consumer.Strings);
        await Assert.That(all.Length).IsEqualTo(2);
        await Assert.That(all[0]).IsTypeOf<Bin<string>>();
        await Assert.That(all[1]).IsSameReferenceAs(consumer.Strings);
    }

    [Test]
    public async Task GetService_ScopedOpenRegistrationWithAValueTypeArgument_ClosesItsDependencyAndInjectsItsMember()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        IConveyor<Guid> conveyor = scope.GetRequiredService<BinConsumer>().Conveyor();

        await Assert.That(conveyor).IsTypeOf<Conveyor<Guid>>();
        await Assert.That(scope.GetRequiredService<IConveyor<Guid>>()).IsSameReferenceAs(conveyor);
        await Assert.That(conveyor.Bin).IsSameReferenceAs(root.GetRequiredService<IBin<Guid>>());
        await Assert.That(conveyor.Clock).IsSameReferenceAs(root.Clock);
    }

    [Test]
    public async Task GetService_DictionaryWithConcreteAndDerivedRegistrationsOfOneKey_ConcreteWins()
    {
        using AppContainer root = new();

        BinDictionaryHost host = root.GetRequiredService<BinDictionaryHost>();

        await Assert.That(host.Strings.Count).IsEqualTo(1);
        await Assert.That(host.Strings[BinKeys.Shared]).IsTypeOf<KeyedStringBin>();
        await Assert.That(host.Numbers[BinKeys.Shared]).IsTypeOf<KeyedBin<int>>();
    }

    [Test]
    public async Task GetService_OpenRegistrationsWithConstraints_OnlyTheOneThatFitsIsACandidate()
    {
        using AppContainer root = new();

        ShelfConsumer consumer = root.GetRequiredService<ShelfConsumer>();

        await Assert.That(consumer.Numbers).IsTypeOf<ValueShelf<int>>();
        await Assert.That(consumer.Clocks).IsTypeOf<EntityShelf<SystemClock>>();
        await Assert.That(consumer.Strings.Any()).IsFalse();
    }

    [Test]
    public async Task GetService_ClosedFormWithoutADemand_IsNotRegistered()
    {
        using AppContainer root = new();

        // The type comes from a variable, so no resolve call in source asks for it (Constitution, "Limits")
        Type undiscovered = typeof(IBin<>).MakeGenericType(typeof(long));

        await Assert.That(root.GetService(undiscovered)).IsNull();
    }
}
