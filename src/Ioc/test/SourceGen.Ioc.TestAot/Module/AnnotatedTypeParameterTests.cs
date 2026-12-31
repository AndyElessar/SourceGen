using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// Open registrations whose type parameters have <c>DynamicallyAccessedMembersAttribute</c> (Module.Output.spec, "Type
/// parameters of a generic entry", "Closing by the composition root"; ADR IocRewrite/0040). The services read the
/// members of their type argument with reflection. Under NativeAOT, the members exist only when the generated code gives
/// the annotation to the trimmer.
/// </summary>
public class AnnotatedTypeParameterTests
{
    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_AnnotatedTypeParameter_KeepsTheMembersOfTheTypeArgument(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        // The implementation type and its generic decorator are internal to the module: the composition root writes
        // only the generic entries. The decorator has an annotation of its own
        IModuleMold<HostCast> mold = root.Provider.GetRequiredService<IModuleMold<HostCast>>();
        IModuleMold<HostCastMade> made = root.Provider.GetRequiredKeyedService<IModuleMold<HostCastMade>>(ModuleMembers.Made);

        await Assert.That(mold.Describe()).IsEqualTo("trim[1](mold<2:HostCast>)");
        await Assert.That(made.Describe()).IsEqualTo("mold<2:HostCastMade>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task GenericEntry_DependencyOnAnAnnotatedTypeOfTheTypeParameter_KeepsTheMembersOfTheTypeArgument(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);

        // The open registration has no annotation. Its dependencies are an internal annotated type of its type parameter
        // and a Lazy<T> of that type: the generic entries write these types
        IModuleReader<HostCastRead> reader = root.Provider.GetRequiredService<IModuleReader<HostCastRead>>();

        await Assert.That(reader.Describe()).IsEqualTo("reader<2,2>");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Closing_LazyOfAnInternalServiceWithoutAConstructorWithoutParameters_CreatesTheLazy(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();

        // The Lazy<T> has a factory: it does not use the constructor of the internal service
        await Assert.That(harbor.Defer.Describe()).IsEqualTo("defer(cargo)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task ClosingEntry_AnnotatedTypeParameterOfAnImportedModule_KeepsTheMembersOfTheInternalTypeArgument(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // The other module closes the open registration with its internal value type: its closing entry calls the
        // generic entries with that type
        IExtensionLedger ledger = scope.ServiceProvider.GetRequiredService<IExtensionLedger>();

        await Assert.That(ledger.Mold().Describe()).IsEqualTo("trim[0](mold<1:ExtensionPoint>)");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task Closing_AnnotationThatAConstraintOfTheVisitorInterfaceGives_CreatesTheInternalTypeArgument(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IModuleHarbor harbor = scope.ServiceProvider.GetRequiredService<IModuleHarbor>();

        // new() gives the public constructor without parameters of the class, and struct gives the one of the value type
        await Assert.That(harbor.Quay.Describe()).IsEqualTo("quay<ModuleReply>");
        await Assert.That(harbor.SeatQuay.Describe()).IsEqualTo("quay<ModuleSeat>");
    }
}
