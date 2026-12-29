using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The open registrations of an imported module. The composition root closes each one with the generic entries of the
/// module, and the module closes the forms with its own internal type arguments (Module.Output.spec, "Type parameters
/// of a generic entry", "Type entry and wrapper entry", "Closing entry"; Analysis.Model.spec, "Closing", "Check of
/// generic constraints").
/// </summary>
public class OpenGenericEntryTests
{
    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_EachKindOfTypeArgument_CreatesTheClosedType(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        // A public type, an internal type of the composition root, and a public type of the module
        IModuleCrate<int> ofInt32 = root.Provider.GetRequiredService<IModuleCrate<int>>();
        IModuleCrate<HostHidden> ofHidden = root.Provider.GetRequiredService<IModuleCrate<HostHidden>>();
        IModuleCrate<ModuleLevel> ofLevel = root.Provider.GetRequiredService<IModuleCrate<ModuleLevel>>();

        await Assert.That(ofInt32.Describe()).IsEqualTo("crate<Int32>");
        await Assert.That(ofHidden.Describe()).IsEqualTo("crate<HostHidden>");
        await Assert.That(ofLevel.Describe()).IsEqualTo("crate<ModuleLevel>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_TypeParametersInAnotherOrderOrInsideATypeArgument_GetTheTypeArgumentsOfTheMatch(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePair<int, HostHidden> pair = scope.ServiceProvider.GetRequiredService<IModulePair<int, HostHidden>>();
        IModuleStage<List<int>> list = scope.ServiceProvider.GetRequiredService<IModuleStage<List<int>>>();
        IModuleStage<Dictionary<string, HostHidden[]>> map = scope.ServiceProvider.GetRequiredService<IModuleStage<Dictionary<string, HostHidden[]>>>();
        IModuleStage<int>? noPattern = scope.ServiceProvider.GetService<IModuleStage<int>>();

        // Each dependency of the pair and of the stage closes another open registration
        await Assert.That(pair.Describe()).IsEqualTo("pair<Int32,HostHidden>(crate<Int32>,crate<HostHidden>)");
        await Assert.That(list.Describe()).IsEqualTo("frame<List<Int32>>(list-stage<Int32>(crate<Int32>,crate<List<Int32>>))");
        await Assert.That(map.Describe()).IsEqualTo("map-stage<String,HostHidden>");
        await Assert.That(noPattern).IsNull();

        // A Transient: each request creates the instance and its layer
        await Assert.That(ReferenceEquals(list, scope.ServiceProvider.GetRequiredService<IModuleStage<List<int>>>())).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_EachLifetime_SharesAndDisposesTheInstanceOfAClosedType(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope first = root.Provider.CreateAsyncScope();
        AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IModuleCrate<int> singleton = first.ServiceProvider.GetRequiredService<IModuleCrate<int>>();
        IModuleCrate<int> scoped = first.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Scoped);
        IModuleCrate<int> transient = first.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Transient);
        IModuleCrate<long> otherForm = first.ServiceProvider.GetRequiredKeyedService<IModuleCrate<long>>(ModuleGenerics.Scoped);

        await Assert.That(scoped.Describe()).IsEqualTo("scoped-crate<Int32>:scoped");
        await Assert.That(transient.Describe()).IsEqualTo("parcel<Int32>:transient");
        await Assert.That(otherForm.Describe()).IsEqualTo("scoped-crate<Int64>:scoped");
        await Assert.That(ReferenceEquals(singleton, second.ServiceProvider.GetRequiredService<IModuleCrate<int>>())).IsTrue();
        await Assert.That(ReferenceEquals(scoped, first.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Scoped))).IsTrue();
        await Assert.That(ReferenceEquals(scoped, second.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Scoped))).IsFalse();
        await Assert.That(ReferenceEquals(transient, first.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Transient))).IsFalse();

        await second.DisposeAsync();
        string afterSecond = root.Disposed;
        await first.DisposeAsync();
        IReadOnlyList<string> afterFirst = root.Journal.Disposed;
        await root.DisposeAsync();

        // Each scope disposes its own instance. The two closed forms of the first scope do not depend on each other, so
        // their order is not part of the test. MS.DI can dispose an instance more than one time (a documented difference)
        int ofInt32 = afterFirst.Count(static name => name == "scoped-crate<Int32>:scoped");
        await Assert.That(afterSecond).IsEqualTo("scoped-crate<Int32>:scoped");
        await Assert.That(string.Join(",", afterFirst.Distinct().Order())).IsEqualTo("scoped-crate<Int32>:scoped,scoped-crate<Int64>:scoped");
        await Assert.That(output is ModuleOutput.ServiceCollectionExtension ? ofInt32 >= 2 : ofInt32 == 2).IsTrue();
        await Assert.That(root.Journal.Disposed[^1]).IsEqualTo("crate<Int32>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_OpenRegistrationsWithAKey_GetTheirKeyAndHaveTheOrderOfTheSpecification(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostCrateLists lists = scope.ServiceProvider.GetRequiredService<HostCrateLists>();
        IModuleCrate<int> scoped = scope.ServiceProvider.GetRequiredKeyedService<IModuleCrate<int>>(ModuleGenerics.Scoped);

        // The order is the order of the names of the implementation types, and not of the declarations or of the keys
        await Assert.That(lists.AnyKey).IsEqualTo("parcel<Int32>:transient;scoped-crate<Int32>:scoped");
        await Assert.That(lists.Dictionary.Count).IsEqualTo(2);
        await Assert.That(lists.Dictionary[ModuleGenerics.Transient].Describe()).IsEqualTo("parcel<Int32>:transient");
        await Assert.That(ReferenceEquals(lists.Dictionary[ModuleGenerics.Scoped], scoped)).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container, "null")]
    [Arguments(ModuleOutput.FallbackContainer, "HostLog`1")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, "HostLog`1")]
    public async Task GenericEntry_OptionalDependencies_GetTheFlagOfEachOne(ModuleOutput output, string log)
    {
        // The module registers no log: the fallback provider or the user supplies the closed types
        await using ModuleRoot root = new(
            output,
            static services => services.AddSingleton<IHostLog<int>, HostLog<int>>().AddSingleton<IHostLog<string>, HostLog<string>>());
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleRepo<int> ofInt32 = scope.ServiceProvider.GetRequiredService<IModuleRepo<int>>();
        IModuleRepo<string> ofString = scope.ServiceProvider.GetRequiredService<IModuleRepo<string>>();

        // A rule is a candidate only for a type argument that fits its constraint. No output has a service of the type
        // argument itself, so the parameter of that type keeps its default value
        await Assert.That(ofInt32.Describe()).IsEqualTo($"repo<Int32>[crate<Int32>,{log},StructRule`1,null,0,scoped-crate<Int32>:scoped]");
        await Assert.That(ofString.Describe()).IsEqualTo($"repo<String>[alpha-crate,{log},null,HiddenClassRule`1,null,alpha-crate:scoped]");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Constraints_OpenRegistrationsOfPublicAndInternalTypes_OnlyTheOnesThatFitAreCandidates(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        HostRulePanel panel = root.Provider.GetRequiredService<HostRulePanel>();

        // The composition root reads the constraints of a public open registration from its symbol, and the
        // constraints of an internal one from the module info. The two give the same candidates
        await Assert.That(panel.OfInt32).IsEqualTo(Rules(ModuleRules.Equatable, ModuleRules.New, ModuleRules.Struct, ModuleRules.Unmanaged));
        await Assert.That(panel.OfString).IsEqualTo(Rules(ModuleRules.Class, ModuleRules.Equatable));
        await Assert.That(panel.OfNullable).IsEqualTo(Rules(ModuleRules.New));
        await Assert.That(panel.OfMarked).IsEqualTo(Rules(ModuleRules.Class, ModuleRules.Marked, ModuleRules.New));
        await Assert.That(panel.OfHidden).IsEqualTo(Rules(ModuleRules.Class, ModuleRules.Equatable, ModuleRules.Marked));
        await Assert.That(panel.OfLevel).IsEqualTo(Rules(ModuleRules.New, ModuleRules.Struct, ModuleRules.Unmanaged));
        await Assert.That(panel.OfPoint).IsEqualTo(Rules(ModuleRules.Equatable, ModuleRules.Marked, ModuleRules.New, ModuleRules.Struct));

        // The elements of the list convert to the type argument of the constraint through variance
        await Assert.That(panel.OfList).IsEqualTo(Rules(ModuleRules.Class, ModuleRules.New, ModuleRules.Sequence));

        // A collection has only the candidates, in the order of the names of the implementation types
        await Assert.That(panel.AnyKey).IsEqualTo(
            "EquatableRule`1,HiddenEquatableRule`1,HiddenNewRule`1,HiddenStructRule`1,HiddenUnmanagedRule`1,NewRule`1,StructRule`1,UnmanagedRule`1");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Constraints_BaseClassAndRequiredMembers_OnlyTheOnesThatFitAreCandidates(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        HostRulePanel panel = root.Provider.GetRequiredService<HostRulePanel>();

        // A type argument fits a base class constraint through an identity or an implicit reference conversion. An
        // abstract class does not fit new()
        await Assert.That(panel.OfBase).IsEqualTo(Rules(ModuleRules.Based, ModuleRules.Class));
        await Assert.That(panel.OfShape).IsEqualTo(Rules(ModuleRules.Based, ModuleRules.Class, ModuleRules.New));

        // A nullable value type does not fit the interface that its value type implements: the compiler does not use
        // the boxing conversion for it
        await Assert.That(panel.OfNullablePoint).IsEqualTo(Rules(ModuleRules.New));

        // A type with a required member fits new() only when its constructor without parameters sets the required
        // members. An inherited required member counts, and a value type has the same rule
        await Assert.That(panel.OfRequired).IsEqualTo(Rules(ModuleRules.Based, ModuleRules.Class));
        await Assert.That(panel.OfSetsRequired).IsEqualTo(Rules(ModuleRules.Based, ModuleRules.Class, ModuleRules.New));
        await Assert.That(panel.OfInheritsRequired).IsEqualTo(Rules(ModuleRules.Based, ModuleRules.Class));
        await Assert.That(panel.OfRequiredValue).IsEqualTo(Rules(ModuleRules.Struct, ModuleRules.Unmanaged));
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Constraints_RefStructTypeArgument_FitsOnlyATypeParameterThatAllowsIt(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        HostRulePanel panel = root.Provider.GetRequiredService<HostRulePanel>();

        // A ref struct has no boxing conversion to the interface of a constraint: it fits when it implements the interface
        await Assert.That(panel.OfSpan).IsEqualTo(Rules(ModuleRules.MarkedRef, ModuleRules.Ref));
        await Assert.That(panel.OfBareSpan).IsEqualTo(Rules(ModuleRules.Ref));

        // Each other type argument fits a type parameter with allows ref struct
        await Assert.That(panel.RefOfInt32).IsEqualTo(Rules(ModuleRules.Ref, ModuleRules.Strict));
        await Assert.That(panel.RefOfMarked).IsEqualTo(Rules(ModuleRules.MarkedRef, ModuleRules.Ref, ModuleRules.Strict));
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Constraints_TypeArgumentThatDoesNotFit_GivesNoService(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        IModuleRule<string>? publicStruct = root.Provider.GetKeyedService<IModuleRule<string>>(ModuleRules.Struct);
        IModuleRule<string>? internalStruct = root.Provider.GetKeyedService<IModuleRule<string>>(ModuleRules.HiddenStruct);
        IModuleRule<string>? publicClass = root.Provider.GetKeyedService<IModuleRule<string>>(ModuleRules.Class);
        IModuleRule<string>? internalClass = root.Provider.GetKeyedService<IModuleRule<string>>(ModuleRules.HiddenClass);
        IModuleLink<object, string>? reversed = root.Provider.GetService<IModuleLink<object, string>>();

        await Assert.That(publicStruct).IsNull();
        await Assert.That(internalStruct).IsNull();
        await Assert.That(publicClass).IsTypeOf<ClassRule<string>>();
        await Assert.That(internalClass?.GetType().Name).IsEqualTo("HiddenClassRule`1");
        await Assert.That(reversed).IsNull();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Constraints_BetweenTheTypeParameters_UseTheConversionsOfTheTypeArguments(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostLinkLists lists = scope.ServiceProvider.GetRequiredService<HostLinkLists>();

        // A reference conversion, a boxing conversion, and an interface of an internal type of the composition root fit
        const string Both = "HiddenLink`2,ModuleLink`2";
        await Assert.That(lists.Reference).IsEqualTo(Both);
        await Assert.That(lists.Boxed).IsEqualTo(Both);
        await Assert.That(lists.Hidden).IsEqualTo(Both);
        await Assert.That(lists.Reversed).IsEqualTo(string.Empty);
        await Assert.That(lists.Numeric).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ConcreteRegistration_OfTheModuleOrOfTheCompositionRoot_WinsAndIsAfterTheDerivedOneInACollection(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleCrate<string> ofModule = scope.ServiceProvider.GetRequiredService<IModuleCrate<string>>();
        IModuleCrate<Guid> ofHost = scope.ServiceProvider.GetRequiredService<IModuleCrate<Guid>>();
        HostCrateLists lists = scope.ServiceProvider.GetRequiredService<HostCrateLists>();

        // Derived registrations come first: the names of the two concrete implementation types are before the name of
        // the open one
        await Assert.That(ofModule.Describe()).IsEqualTo("alpha-crate");
        await Assert.That(lists.Strings).IsEqualTo("crate<String>;alpha-crate");
        await Assert.That(ofHost).IsTypeOf<HostGuidCrate>();
        await Assert.That(lists.Guids).IsEqualTo("crate<Guid>;host-crate");

        // The same with a key: a dictionary has the concrete registration of the key
        await Assert.That(scope.ServiceProvider.GetRequiredKeyedService<IModuleCrate<string>>(ModuleGenerics.Scoped).Describe()).IsEqualTo("alpha-crate:scoped");
        await Assert.That(lists.StringAnyKey).IsEqualTo("parcel<String>:transient;scoped-crate<String>:scoped;alpha-crate:scoped");
        await Assert.That(lists.StringDictionary).IsEqualTo("scoped=alpha-crate:scoped;transient=parcel<String>:transient");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Suppression_ConcreteRegistrationOfAClosedForm_ReplacesTheDerivedRegistration(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        // The concrete registrations are Scoped, and the open ones are Singletons. The module has the concrete
        // registration of the crate, and the composition root has the one of the link
        IModuleCrate<byte>[] crates = [.. first.ServiceProvider.GetRequiredService<HostCrateLists>().Bytes];
        IModuleCrate<byte>[] otherCrates = [.. second.ServiceProvider.GetRequiredService<HostCrateLists>().Bytes];
        IModuleLink<long, long>[] links = first.ServiceProvider.GetRequiredService<HostLinkLists>().Same;
        IModuleLink<long, long>[] otherLinks = second.ServiceProvider.GetRequiredService<HostLinkLists>().Same;

        await Assert.That(crates.Length).IsEqualTo(1);
        await Assert.That(crates[0].Describe()).IsEqualTo("crate<Byte>");
        await Assert.That(ReferenceEquals(crates[0], first.ServiceProvider.GetRequiredService<IModuleCrate<byte>>())).IsTrue();
        await Assert.That(ReferenceEquals(crates[0], otherCrates[0])).IsFalse();

        // The other open registration of the link stays a derived registration, and it is before the concrete one
        await Assert.That(links.Length).IsEqualTo(2);
        await Assert.That(links[0].GetType().Name).IsEqualTo("HiddenLink`2");
        await Assert.That(links[1]).IsTypeOf<ModuleLink<long, long>>();
        await Assert.That(ReferenceEquals(links[0], otherLinks[0])).IsTrue();
        await Assert.That(ReferenceEquals(links[1], otherLinks[1])).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericFactory_ConstraintsOfTheMethods_DecideTheFactoryOfEachTypeArgument(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleLens<int> ofInt32 = scope.ServiceProvider.GetRequiredService<IModuleLens<int>>();
        IModuleLens<HostPoint> ofPoint = scope.ServiceProvider.GetRequiredService<IModuleLens<HostPoint>>();
        IModuleLens<string> ofString = scope.ServiceProvider.GetRequiredService<IModuleLens<string>>();
        IModuleLens<HostHidden> ofHidden = scope.ServiceProvider.GetRequiredService<IModuleLens<HostHidden>>();
        bool sameInTheScope = ReferenceEquals(ofInt32, scope.ServiceProvider.GetRequiredService<IModuleLens<int>>());
        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();

        await Assert.That(ofInt32.Describe()).IsEqualTo("value-lens<Int32>[crate<Int32>,null]");
        await Assert.That(ofPoint.Describe()).IsEqualTo("value-lens<HostPoint>[crate<HostPoint>,null]");
        await Assert.That(ofString.Describe()).IsEqualTo("reference-lens<String>[]");
        await Assert.That(ofHidden.Describe()).IsEqualTo("reference-lens<HostHidden>[]");
        await Assert.That(sameInTheScope).IsTrue();

        // The return type of a factory does not show that the lens is disposable: the owner finds it at run time. The
        // lenses of a lifetime do not depend on each other, so their order is not part of the test
        await Assert.That(string.Join(",", afterScope.Split(',').Order())).IsEqualTo("value-lens<HostPoint>,value-lens<Int32>");
        await Assert.That(root.Journal.Disposed).Contains("reference-lens<String>");
        await Assert.That(root.Journal.Disposed).Contains("reference-lens<HostHidden>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousGenericEntry_OpenRegistrationAndGenericFactory_GiveTheTaskOfTheClosedType(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostGenericTasks tasks = scope.ServiceProvider.GetRequiredService<HostGenericTasks>();
        Task<IModuleLoader<int>> loader = tasks.Loader();
        Task<IModuleLens<int>> lens = tasks.Lens();
        IModuleLoader<HostHidden> hiddenLoader = await tasks.HiddenLoader();
        IModuleLens<HostHidden> hiddenLens = await tasks.HiddenLens();

        await Assert.That((await loader).Describe()).IsEqualTo("loader<Int32>[crate<Int32>,null]");
        await Assert.That((await lens).Describe()).IsEqualTo("async-lens<Int32>[async,crate<Int32>]");
        await Assert.That(hiddenLoader.Describe()).IsEqualTo("loader<HostHidden>[crate<HostHidden>,null]");
        await Assert.That(hiddenLens.Describe()).IsEqualTo("async-lens<HostHidden>[async,crate<HostHidden>]");
        await Assert.That(ReferenceEquals(loader, tasks.Loader())).IsTrue();
        await Assert.That(ReferenceEquals(lens, tasks.Lens())).IsTrue();

        await scope.DisposeAsync();
        await root.DisposeAsync();

        await Assert.That(string.Join(",", root.Journal.Disposed.Where(static name => name.Contains("Int32", StringComparison.Ordinal)).Distinct().Order()))
            .IsEqualTo("async-lens<Int32>,crate<Int32>,loader<Int32>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericTypeEntry_InternalServiceTypeOfAnOpenRegistration_BuildsEachWrapperOfTheClosedType(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The composition root cannot write the type of a slot. It can write the type arguments, so it closes the open
        // registrations, and the generic entries of the module give the types and the wrappers
        IModuleRack<int> rack = scope.ServiceProvider.GetRequiredService<IModuleRack<int>>();
        IModuleRack<HostHidden> hidden = scope.ServiceProvider.GetRequiredService<IModuleRack<HostHidden>>();
        object? byType = scope.ServiceProvider.GetService(ModuleGenerics.SlotOfInt32);

        await Assert.That(rack.Slot).IsEqualTo("slot<Int32>");
        await Assert.That(rack.HaveTheSameSlot).IsEqualTo("lazy,func,collection,array,task");
        await Assert.That(rack.Dictionary).IsEqualTo("left=slot<Int32>:left,right=slot<Int32>:right");
        await Assert.That(rack.AnyKey).IsEqualTo("slot<Int32>:left,slot<Int32>:right");
        await Assert.That(rack.Pair).IsEqualTo("left=slot<Int32>:left");
        await Assert.That(ModuleGenerics.DescribeSlot(byType)).IsEqualTo("slot<Int32>");
        await Assert.That(ReferenceEquals(byType, rack.SlotOfFunc())).IsTrue();

        await Assert.That(hidden.Slot).IsEqualTo("slot<HostHidden>");
        await Assert.That(hidden.HaveTheSameSlot).IsEqualTo("lazy,func,collection,array,task");
        await Assert.That(hidden.Dictionary).IsEqualTo("left=slot<HostHidden>:left,right=slot<HostHidden>:right");

        // The task of an asynchronous internal service type: each request of the scope gets the same task
        await Assert.That(await rack.DescribeFeedAsync()).IsEqualTo("seal(feed<Int32>:True)");
        await Assert.That(await hidden.DescribeFeedAsync()).IsEqualTo("seal(feed<HostHidden>:True)");
        await Assert.That(ReferenceEquals(rack.Feed, rack.FeedOfFunc())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ClosingEntry_InternalTypeArgumentOfTheModule_GivesTheDerivedRegistrationOfTheModule(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The composition root cannot write the type argument: the module closed its open registrations for its own
        // demands, and each derived registration has an entry that is not generic
        IModuleLedger ledger = scope.ServiceProvider.GetRequiredService<IModuleLedger>();
        object? byType = scope.ServiceProvider.GetService(ModuleGenerics.CrateOfDto);
        object? collectionByType = scope.ServiceProvider.GetService(ModuleGenerics.CratesOfDto);
        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();
        string[] disposed = root.Disposed.Split(',');

        // The concrete registration of the module wins for one service, and it is after the derived one in a collection
        await Assert.That(ledger.Crate).IsEqualTo("alpha-dto-crate");
        await Assert.That(ledger.Crates).IsEqualTo("crate<ModuleDto>;alpha-dto-crate");
        await Assert.That(ledger.Scoped).IsEqualTo("scoped-crate<ModuleDto>:scoped");
        await Assert.That(ModuleGenerics.DescribeCrates(byType)).IsEqualTo("alpha-dto-crate");
        await Assert.That(ModuleGenerics.DescribeCrates(collectionByType)).IsEqualTo("crate<ModuleDto>;alpha-dto-crate");

        // The composition root closes the open registration for the dependency whose type argument it can write
        await Assert.That(ledger.Pair).IsEqualTo("pair<ModuleDto,Int32>(alpha-dto-crate,crate<Int32>)");

        await Assert.That(afterScope).IsEqualTo("scoped-crate<ModuleDto>:scoped");
        // The two Singletons do not depend on each other, so their order is not part of the test
        await Assert.That(string.Join(",", disposed.Skip(1).Order())).IsEqualTo("crate<Int32>,crate<ModuleDto>");
    }

    [Test]
    [Arguments(ModuleOutput.Container, "null")]
    [Arguments(ModuleOutput.FallbackContainer, "ExternalDtoLog")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, "ExternalDtoLog")]
    public async Task ClosingEntry_EachKindOfOpenRegistration_GetsItsDependenciesFromTheCompositionRoot(ModuleOutput output, string log)
    {
        // Only the host has a log, and it cannot write this closed type: the request has the type of a type entry
        await using ModuleRoot root = new(output, ModuleGenerics.AddExternalLog);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleArchive archive = scope.ServiceProvider.GetRequiredService<IModuleArchive>();

        await Assert.That(archive.Repo()).IsEqualTo($"repo<ModuleDto>[alpha-dto-crate,{log},null,HiddenClassRule`1,null,scoped-crate<ModuleDto>:scoped]");
        await Assert.That(archive.Lens()).IsEqualTo("reference-lens<ModuleDto>[]");
        await Assert.That(archive.Rack()).IsEqualTo(string.Join(
            '|',
            "slot<ModuleDto>",
            "lazy,func,collection,array,task",
            "left=slot<ModuleDto>:left,right=slot<ModuleDto>:right",
            "slot<ModuleDto>:left,slot<ModuleDto>:right",
            "left=slot<ModuleDto>:left"));
        await Assert.That(await archive.LoaderAsync()).IsEqualTo($"loader<ModuleDto>[alpha-dto-crate,{log}]");
        await Assert.That(await archive.AsyncLensAsync()).IsEqualTo("async-lens<ModuleDto>[async,alpha-dto-crate]");
        await Assert.That(await archive.FeedAsync()).IsEqualTo("seal(feed<ModuleDto>:True)");
    }

    [Test]
    [Arguments(ModuleOutput.Container, true)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, false)]
    public async Task ClosingEntry_ConcreteRegistrationOfTheModuleWithAnotherTag_SuppressesTheDerivedRegistrationWhereTheOutputHasIt(ModuleOutput output, bool suppressed)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        // An ExplicitOnly container has each registration that it imports. The service collection extension has only
        // the tag of the module here, and not the tag of the concrete registration
        IModuleDrafts drafts = first.ServiceProvider.GetRequiredService<IModuleDrafts>();
        IModuleDrafts otherDrafts = second.ServiceProvider.GetRequiredService<IModuleDrafts>();

        // The concrete registration is Scoped, and the derived one is a Singleton
        await Assert.That(drafts.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(drafts.Crate, otherDrafts.Crate)).IsEqualTo(!suppressed);
    }

    [Test]
    public async Task AddTestAot_WithTheTagOfTheConcreteRegistrationOfTheModule_DoesNotRegisterTheDerivedRegistration()
    {
        ServiceCollection services = new();
        services.AddTestAot(ModuleTags.Module, ModuleTags.Suppressor);
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using AsyncServiceScope first = provider.CreateAsyncScope();
        await using AsyncServiceScope second = provider.CreateAsyncScope();

        IModuleDrafts drafts = first.ServiceProvider.GetRequiredService<IModuleDrafts>();
        IModuleDrafts otherDrafts = second.ServiceProvider.GetRequiredService<IModuleDrafts>();

        await Assert.That(drafts.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(drafts.Crate, otherDrafts.Crate)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Demand_OnlyOfADiscoverAttributeOrOfNothing_OnlyADemandClosesAnOpenRegistration(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The variables hide the types from the generator: only IocDiscover asks for the first one, and nothing asks
        // for the second one
        Type discovered = typeof(IModuleStage<List<HostMarked>>);
        Type unknown = typeof(IModuleStage<List<decimal>>);
        IModuleStage<List<HostMarked>>? stage = scope.ServiceProvider.GetService(discovered) as IModuleStage<List<HostMarked>>;

        await Assert.That(stage?.Describe()).IsEqualTo("frame<List<HostMarked>>(list-stage<HostMarked>(crate<HostMarked>,crate<List<HostMarked>>))");
        await Assert.That(scope.ServiceProvider.GetService(unknown)).IsNull();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Demand_ResolveCallOrDiscoverAttributeOfTheModule_ClosesTheOpenRegistrationInTheModuleOrInTheCompositionRoot(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleGenericLocator locator = scope.ServiceProvider.GetRequiredService<IModuleGenericLocator>();

        // The module closed the forms with its internal type argument. No code of this assembly asks for the form
        // with Guid: the composition root closes it for the demand list of the module
        await Assert.That(locator.StageOfDtoArrays).IsEqualTo("map-stage<String,ModuleDto>");
        await Assert.That(locator.DiscoveredStage).IsEqualTo("frame<List<ModuleDto>>(list-stage<ModuleDto>(alpha-dto-crate,crate<List<ModuleDto>>))");
        await Assert.That(locator.StageOfGuids).IsEqualTo("frame<List<Guid>>(list-stage<Guid>(host-crate,crate<List<Guid>>))");
    }

    private static string Rules(params string[] constraints)
        => string.Join(",", constraints.Concat(constraints.Select(static constraint => ModuleRules.Hidden + constraint)).Order(StringComparer.Ordinal));
}
