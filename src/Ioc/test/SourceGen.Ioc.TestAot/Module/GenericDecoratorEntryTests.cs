using SourceGen.Ioc.TestCase;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The generic decorators of an imported module. The composition root calls the generic decorator entries with the type
/// arguments of the mapping, and the entries of the closed decorators for the type arguments that it cannot write
/// (Module.Output.spec, "Decorator entry", "Closing entry"; Analysis.Model.spec, "Mapping for a closed definition",
/// "Decorator chain").
/// </summary>
public class GenericDecoratorEntryTests
{
    private const string Int32Chain = "guard:no key[crate<Int32>,null](int-audit(gauge(trace[mark(trace<Int32>),lazy,func,collection,left=trace<Int32>](pipe<Int32>))))";

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericDecoratorEntry_EachTypeArgument_HasTheLayersWhoseServiceTypeAndConstraintsFit(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePipe<int> ofInt32 = scope.ServiceProvider.GetRequiredService<IModulePipe<int>>();
        IModulePipe<string> ofString = scope.ServiceProvider.GetRequiredService<IModulePipe<string>>();
        IModulePipe<HostMarked> ofMarked = scope.ServiceProvider.GetRequiredService<IModulePipe<HostMarked>>();
        IModulePipe<HostHidden> ofHidden = scope.ServiceProvider.GetRequiredService<IModulePipe<HostHidden>>();
        IModulePipe<HostPoint> ofPoint = scope.ServiceProvider.GetRequiredService<IModulePipe<HostPoint>>();

        // The closed decorator applies only to its own service type. The public decorator needs a value type, and the
        // internal one needs a class with a public constructor without parameters: the other layers stay. The layer
        // next to the instance has inaccessible dependencies with the type argument, also an internal one of this assembly
        await Assert.That(ofInt32.Describe()).IsEqualTo(Int32Chain);
        await Assert.That(ofString.Describe()).IsEqualTo("guard:no key[alpha-crate,null](trace[mark(trace<String>),lazy,func,collection,left=trace<String>](pipe<String>))");
        await Assert.That(ofMarked.Describe())
            .IsEqualTo("guard:no key[crate<HostMarked>,null](fresh(trace[mark(trace<HostMarked>),lazy,func,collection,left=trace<HostMarked>](pipe<HostMarked>)))");
        await Assert.That(ofHidden.Describe())
            .IsEqualTo("guard:no key[crate<HostHidden>,null](trace[mark(trace<HostHidden>),lazy,func,collection,left=trace<HostHidden>](pipe<HostHidden>))");
        await Assert.That(ofPoint.Describe())
            .IsEqualTo("guard:no key[crate<HostPoint>,null](gauge(trace[mark(trace<HostPoint>),lazy,func,collection,left=trace<HostPoint>](pipe<HostPoint>)))");
        await Assert.That(ReferenceEquals(ofInt32, scope.ServiceProvider.GetRequiredService<IModulePipe<int>>())).IsTrue();
    }

    [Test]
    [Arguments(ModuleOutput.Container, "null")]
    [Arguments(ModuleOutput.FallbackContainer, "HostLog`1")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, "HostLog`1")]
    public async Task GenericDecoratorEntry_ChainWithAKey_GetsTheKeyAndTheOptionalDependencyOfTheClosedType(ModuleOutput output, string log)
    {
        await using ModuleRoot root = new(output, static services => services.AddSingleton<IHostLog<int>, HostLog<int>>());

        IModulePipe<int> ofInt32 = root.Provider.GetRequiredKeyedService<IModulePipe<int>>(ModuleGenerics.Main);
        IModulePipe<HostHidden> ofHidden = root.Provider.GetRequiredKeyedService<IModulePipe<HostHidden>>(ModuleGenerics.Main);

        // Only the log of one closed type exists
        await Assert.That(ofInt32.Describe()).IsEqualTo($"guard:main[crate<Int32>,{log}](pipe<Int32>)");
        await Assert.That(ofHidden.Describe()).IsEqualTo("guard:main[crate<HostHidden>,null](pipe<HostHidden>)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericDecoratorEntry_ConcreteRegistration_GetsTheTypeArgumentsOfTheMapping(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePipe<long> pipe = scope.ServiceProvider.GetRequiredService<IModulePipe<long>>();
        HostPipeLists lists = scope.ServiceProvider.GetRequiredService<HostPipeLists>();

        // The decorator with the constraint that does not fit is not a layer. The chain of the derived registration is
        // before the chain of the concrete one
        const string Concrete = "guard:no key[crate<Int64>,null](gauge(long-pipe))";
        await Assert.That(pipe.Describe()).IsEqualTo(Concrete);
        await Assert.That(lists.OfInt64)
            .IsEqualTo($"guard:no key[crate<Int64>,null](gauge(trace[mark(trace<Int64>),lazy,func,collection,left=trace<Int64>](pipe<Int64>)));{Concrete}");
    }

    [Test]
    [Arguments(ModuleOutput.Container, "null")]
    [Arguments(ModuleOutput.FallbackContainer, "ExternalDtoLog")]
    [Arguments(ModuleOutput.ServiceCollectionExtension, "ExternalDtoLog")]
    public async Task ClosedDecoratorEntry_InternalTypeArgumentOfTheModule_BuildsTheChainsOfTheDerivedAndTheConcreteRegistration(ModuleOutput output, string log)
    {
        await using ModuleRoot root = new(output, ModuleGenerics.AddExternalLog);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePipeReport report = scope.ServiceProvider.GetRequiredService<IModulePipeReport>();

        // The module closed the open registration, and each closed decorator of the chain has an entry that is not generic
        await Assert.That(report.Pipe)
            .IsEqualTo($"guard:no key[alpha-dto-crate,{log}](fresh(trace[mark(trace<ModuleDto>),lazy,func,collection,left=trace<ModuleDto>](pipe<ModuleDto>)))");
        await Assert.That(report.Keyed).IsEqualTo($"guard:main[alpha-dto-crate,{log}](pipe<ModuleDto>)");
        await Assert.That(await report.DrainAsync()).IsEqualTo($"tap(warm[alpha-dto-crate,{log}](drain<ModuleDto>))");

        // The mapping of the concrete registration gives the generic decorators the internal type argument
        const string Concrete = "guard:no key[crate<ModuleDraft>,null](fresh(draft-pipe))";
        await Assert.That(report.Draft).IsEqualTo(Concrete);
        await Assert.That(report.Drafts)
            .IsEqualTo($"guard:no key[crate<ModuleDraft>,null](fresh(trace[mark(trace<ModuleDraft>),lazy,func,collection,left=trace<ModuleDraft>](pipe<ModuleDraft>)));{Concrete}");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousGenericDecoratorEntry_EachTypeArgument_GivesTheTaskOfTheChain(ModuleOutput output)
    {
        ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        HostGenericTasks tasks = scope.ServiceProvider.GetRequiredService<HostGenericTasks>();
        Task<IModuleDrain<int>> drain = tasks.Drain();
        IModuleDrain<HostHidden> hidden = await tasks.HiddenDrain();

        await Assert.That((await drain).Describe()).IsEqualTo("tap(warm[crate<Int32>,null](drain<Int32>))");
        await Assert.That(hidden.Describe()).IsEqualTo("tap(warm[crate<HostHidden>,null](drain<HostHidden>))");
        await Assert.That(ReferenceEquals(drain, tasks.Drain())).IsTrue();

        await scope.DisposeAsync();
        string afterScope = root.Disposed;
        await root.DisposeAsync();

        // Each chain: the layers from the outermost one, and then the instance. The two chains do not depend on each other
        string[] disposed = afterScope.Split(',');
        await Assert.That(Of(disposed, "Int32")).IsEqualTo("tap<Int32>,warm<Int32>,drain<Int32>");
        await Assert.That(Of(disposed, "HostHidden")).IsEqualTo("tap<HostHidden>,warm<HostHidden>,drain<HostHidden>");
        await Assert.That(disposed.Length).IsEqualTo(6);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ScopedChainWithGenericLayers_DisposesEachLayerFromTheOutermostOneAndThenTheInstance(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePipe<int> pipe = scope.ServiceProvider.GetRequiredService<IModulePipe<int>>();
        await scope.DisposeAsync();

        // A container disposes each object one time. In MS.DI, the registration of the service type returned the
        // outermost layer, so MS.DI disposes it before the holder of the chain does (a documented difference)
        string guard = output is ModuleOutput.ServiceCollectionExtension ? "guard<Int32>,guard<Int32>" : "guard<Int32>";
        await Assert.That(pipe.Describe()).IsEqualTo(Int32Chain);
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo($"{guard},trace<Int32>,pipe<Int32>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ScopedChainWithGenericLayersThatOnlyAWrapperResolved_DisposesEachObjectOneTime(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // No registration of the service type returned the outermost layer: in MS.DI, only the holder of the chain has it
        IModulePipe<int> pipe = scope.ServiceProvider.GetRequiredService<HostPipePanel>().Lazy.Value;
        await scope.DisposeAsync();

        await Assert.That(pipe.Describe()).IsEqualTo(Int32Chain);
        await Assert.That(string.Join(",", root.Journal.Disposed)).IsEqualTo("guard<Int32>,trace<Int32>,pipe<Int32>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_ScopedChainOfClosedDecorators_DisposesEachLayerFromTheOutermostOneAndThenTheInstance(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModulePipeReport report = scope.ServiceProvider.GetRequiredService<IModulePipeReport>();
        string pipe = report.Pipe;
        await scope.DisposeAsync();

        // The report has other chains too, and MS.DI disposes an outermost layer two times (a documented difference).
        // The chain with a key is a Singleton: the scope does not dispose it
        await Assert.That(pipe).StartsWith("guard:no key[alpha-dto-crate,null](fresh(trace[");
        await Assert.That(Of(root.Journal.Disposed.Distinct(), "ModuleDto")).IsEqualTo("guard<ModuleDto>,trace<ModuleDto>,pipe<ModuleDto>");
        await Assert.That(root.Journal.Disposed.Count(static name => name == "guard<ModuleDto>")).IsEqualTo(output is ModuleOutput.ServiceCollectionExtension ? 2 : 1);
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericDecorator_TwoChainsOfOneClosedDefinition_GetDifferentTypeArguments(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleNozzle<int> ofInt32 = scope.ServiceProvider.GetRequiredService<IModuleNozzle<int>>();
        IModuleNozzle<long> ofInt64 = scope.ServiceProvider.GetRequiredService<IModuleNozzle<long>>();
        IModuleNozzleReport report = scope.ServiceProvider.GetRequiredService<IModuleNozzleReport>();
        (string dto, string draft, bool hiddenHaveTheSameCore) = (report.Dto, report.Draft, report.HaveTheSameCore);
        await scope.DisposeAsync();

        // The composition root calls the generic decorator entry with each type argument that it can write
        await Assert.That(ofInt32.Describe()).IsEqualTo("cap<Int32>(twin:int)");
        await Assert.That(ofInt64.Describe()).IsEqualTo("cap<Int64>(twin:long)");
        await Assert.That(ReferenceEquals(ofInt32.Core, ofInt64.Core)).IsTrue();

        // The module gives an entry for each closed decorator with its internal type arguments
        await Assert.That(dto).IsEqualTo("cap<ModuleDto>(hidden-twin:dto)");
        await Assert.That(draft).IsEqualTo("cap<ModuleDraft>(hidden-twin:draft)");
        await Assert.That(hiddenHaveTheSameCore).IsTrue();

        // The chains do not depend on each other, so their order is not part of the test
        await Assert.That(string.Join(",", root.Disposed.Split(',').Order(StringComparer.Ordinal)))
            .IsEqualTo("cap<Int32>,cap<Int64>,cap<ModuleDraft>,cap<ModuleDto>,hidden-twin,twin");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_OpenRegistrationWithTwoServiceTypes_SharesOneInstanceForEachClosedType(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleIntake<int> intakeOfInt32 = scope.ServiceProvider.GetRequiredService<IModuleIntake<int>>();
        IModuleExhaust<int> exhaustOfInt32 = scope.ServiceProvider.GetRequiredService<IModuleExhaust<int>>();
        IModuleIntake<HostHidden> intakeOfHidden = scope.ServiceProvider.GetRequiredService<IModuleIntake<HostHidden>>();
        IModuleExhaust<HostHidden> exhaustOfHidden = scope.ServiceProvider.GetRequiredService<IModuleExhaust<HostHidden>>();
        IModuleDualReport report = scope.ServiceProvider.GetRequiredService<IModuleDualReport>();
        (string intakeOfDto, bool dtoHaveTheSameCore) = (report.Intake, report.HaveTheSameCore);
        await scope.DisposeAsync();

        // Only the first service type has the layer. The service type without a layer is the instance
        await Assert.That(intakeOfInt32.Describe()).IsEqualTo("in(dual<Int32>)");
        await Assert.That(intakeOfHidden.Describe()).IsEqualTo("in(dual<HostHidden>)");
        await Assert.That(ReferenceEquals(intakeOfInt32.Core, exhaustOfInt32)).IsTrue();
        await Assert.That(ReferenceEquals(intakeOfHidden.Core, exhaustOfHidden)).IsTrue();
        await Assert.That(ReferenceEquals(exhaustOfInt32, exhaustOfHidden)).IsFalse();
        await Assert.That(intakeOfDto).IsEqualTo("in(dual<ModuleDto>)");
        await Assert.That(dtoHaveTheSameCore).IsTrue();

        // The closed types do not depend on each other, so their order is not part of the test
        await Assert.That(string.Join(",", root.Disposed.Split(',').Order(StringComparer.Ordinal)))
            .IsEqualTo("dual<HostHidden>,dual<Int32>,dual<ModuleDto>");
    }

    /// <summary>The names of the disposed objects of one type argument, in the order of disposal.</summary>
    private static string Of(IEnumerable<string> disposed, string argument)
        => string.Join(",", disposed.Where(name => name.Contains(argument, StringComparison.Ordinal)));
}
