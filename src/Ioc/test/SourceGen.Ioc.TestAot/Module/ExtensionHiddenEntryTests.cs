using SourceGen.Ioc.TestCase;
using SourceGen.Ioc.TestCase.Extension;

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>
/// The entries of a module for the open registrations of a module that it imports, when a type of the derived
/// registration has inaccessible nodes of the two modules (Module.Output.spec, "Closing entry"). The module cannot write
/// such a type: its closing entries and decorator entries pass each value on as an object, and its type entries and
/// wrapper entries call the generic entries of the imported module.
/// </summary>
public class ExtensionHiddenEntryTests
{
    private static string Vat(string type, bool supplied)
        => $"vat<{type}>[glue,seam<{type}>,True,1,True,True,main=seam<{type}>:main,main=seam<{type}>:main,{ExtensionClosingEntryTests.Log(supplied)},True]";

    [Test]
    [Arguments(ModuleOutput.Container, false)]
    [Arguments(ModuleOutput.FallbackContainer, true)]
    [Arguments(ModuleOutput.ServiceCollectionExtension, true)]
    public async Task ClosingEntry_InaccessibleNodesOfBothModules_CreatesTheClosedTypesWithTheEntriesOfTheImportedModule(ModuleOutput output, bool supplied)
    {
        await using ModuleRoot root = new(output, ExtensionClosingEntryTests.AddOptionalDependencies);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionCellar cellar = first.ServiceProvider.GetRequiredService<IExtensionCellar>();
        IExtensionCellar other = second.ServiceProvider.GetRequiredService<IExtensionCellar>();
        IModuleText cask = cellar.Cask();

        // The instances of the imported module received each dependency as an object: the internal services, the
        // wrapper types of the internal service, the optional ones, and the key. The decorator is internal too
        await Assert.That(cellar.Vat.Describe()).IsEqualTo($"lid[glue]({Vat("ExtensionDto", supplied)})");
        await Assert.That(cellar.PointVat.Describe()).IsEqualTo($"lid[glue]({Vat("ExtensionPoint", supplied)})");
        await Assert.That(cellar.MainVat.Describe()).IsEqualTo("keyed-vat<ExtensionDto>:main[seam<ExtensionDto>]");
        await Assert.That(cask.Describe()).IsEqualTo("cask<ExtensionDto>[glue]");

        // Scoped, Singleton and Transient
        await Assert.That(ReferenceEquals(cellar.Vat, first.ServiceProvider.GetRequiredService<IExtensionCellar>().Vat)).IsTrue();
        await Assert.That(ReferenceEquals(cellar.Vat, other.Vat)).IsFalse();
        await Assert.That(ReferenceEquals(cellar.MainVat, other.MainVat)).IsTrue();
        await Assert.That(ReferenceEquals(cellar.Cask(), cask)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task WrapperEntry_FuncWithArgumentsThatTheTwoModulesEraseDifferently_PassesTheArgumentOn(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionCellar cellar = scope.ServiceProvider.GetRequiredService<IExtensionCellar>();

        // The imported module called the delegate with the seed of this module, and the composition root created the stamp
        await Assert.That(cellar.Press()).IsEqualTo("stamp<ExtensionMemo>[memo,glue]");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task AsynchronousClosingEntry_InaccessibleNodesOfBothModules_GivesTheTaskOfTheGenericEntry(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope first = root.Provider.CreateAsyncScope();
        await using AsyncServiceScope second = root.Provider.CreateAsyncScope();

        IExtensionCellar cellar = first.ServiceProvider.GetRequiredService<IExtensionCellar>();
        Task still = cellar.Still();

        await Assert.That(await cellar.StillAsync()).IsEqualTo("still<ExtensionDto>[seam<ExtensionDto>,glue]");
        await Assert.That(ReferenceEquals(cellar.Still(), still)).IsTrue();
        await Assert.That(ReferenceEquals(second.ServiceProvider.GetRequiredService<IExtensionCellar>().Still(), still)).IsFalse();
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task TypeEntry_ImplementationTypeWithInaccessibleNodesOfBothModules_ResolvesTheInstanceWithoutTheDecorator(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        await using AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        // No assembly but the imported module can write the type: the module that closes it gets the Type from the
        // generic type entry of the imported module
        Type implementation = ExtensionHost.VatOfDto;
        IModuleText? instance = scope.ServiceProvider.GetService(implementation) as IModuleText;
        IExtensionCellar cellar = scope.ServiceProvider.GetRequiredService<IExtensionCellar>();

        await Assert.That(instance?.GetType()).IsEqualTo(implementation);
        await Assert.That(instance?.Describe()).IsEqualTo(Vat("ExtensionDto", supplied: false));
        await Assert.That(cellar.Vat.Describe()).IsEqualTo($"lid[glue]({instance?.Describe()})");
    }

    [Test]
    [Arguments(ModuleOutput.Container)]
    [Arguments(ModuleOutput.FallbackContainer)]
    [Arguments(ModuleOutput.ServiceCollectionExtension)]
    public async Task DisposeAsync_InstanceAndLayerOfTheEntries_AreDisposedWithTheScope(ModuleOutput output)
    {
        await using ModuleRoot root = new(output);
        AsyncServiceScope scope = root.Provider.CreateAsyncScope();

        IExtensionCellar cellar = scope.ServiceProvider.GetRequiredService<IExtensionCellar>();
        string vat = cellar.Vat.Describe();
        await scope.DisposeAsync();

        // The composition root has the instance and the layer only as objects
        await Assert.That(vat).StartsWith("lid[glue](vat<ExtensionDto>");
        await Assert.That(string.Join(",", root.Disposed.Split(',').Order(StringComparer.Ordinal)))
            .IsEqualTo("lid<ExtensionDto>,lid<ExtensionPoint>,vat<ExtensionDto>,vat<ExtensionPoint>");
    }
}
