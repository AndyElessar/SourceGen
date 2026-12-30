using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Helpers;

/// <summary>Module assemblies whose module info differs from the one that the generator writes.</summary>
internal static class ModuleInfoTestHelper
{
    /// <summary>
    /// Compiles a module assembly without the generator. Its module info is the one that the generator writes for
    /// <paramref name="source"/>, changed by <paramref name="change"/>. The assembly has the carrier type and no entries,
    /// so a test that uses it must not compile the output of the importer.
    /// </summary>
    /// <param name="source">The source of the module, with a file-scoped namespace that contains the module class.</param>
    /// <param name="assemblyName">The name of the assembly.</param>
    /// <param name="moduleClass">The full name of the module class.</param>
    /// <param name="change">The change of the module info.</param>
    /// <returns>The assembly.</returns>
    public static ReferencedAssembly CompileWithModuleInfo(string source, string assemblyName, string moduleClass, Func<ModuleInfo, ModuleInfo> change)
    {
        GeneratorTestResult generated = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([source], new GeneratorRunOptions { AssemblyName = assemblyName });
        INamedTypeSymbol carrier = generated.OutputCompilation.GetTypeByMetadataName($"{moduleClass}__IocModuleInfo")
            ?? throw new InvalidOperationException($"The generator wrote no module info for '{moduleClass}'.");
        string original = (string)carrier.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute").ConstructorArguments[0].Value!;
        string json = ModuleInfoWriter.Write(change(ModuleInfoReader.Read(original).Info!));
        string name = moduleClass[(moduleClass.LastIndexOf('.') + 1)..];
        return SourceGeneratorTestHelper.CompileReference<FakeGenerator>(
            source + $$"""

                #pragma warning disable SGIOCEXP001
                [global::SourceGen.Ioc.IocModuleInfo({{SymbolDisplay.FormatLiteral(json, quote: true)}})]
                public static class {{name}}__IocModuleInfo;
                """,
            new GeneratorRunOptions { AssemblyName = assemblyName });
    }

    /// <summary>
    /// Compiles a module assembly whose module info has no accept entries, as a module of a generator that does not
    /// write them (Module.Output.spec, "Accept entry").
    /// </summary>
    /// <param name="source">The source of the module, with a file-scoped namespace that contains the module class.</param>
    /// <param name="assemblyName">The name of the assembly.</param>
    /// <param name="moduleClass">The full name of the module class.</param>
    /// <returns>The assembly.</returns>
    public static ReferencedAssembly CompileWithoutAcceptEntries(string source, string assemblyName = "Lib", string moduleClass = "Lib.LibModule")
        => CompileWithModuleInfo(source, assemblyName, moduleClass, static info => info with { Visitors = [] });
}
