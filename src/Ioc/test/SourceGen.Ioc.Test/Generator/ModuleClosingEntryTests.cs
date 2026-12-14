using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The closing entries of a module: the derived registrations whose type arguments contain an inaccessible type, which
/// the module closes itself, and their use in the composition root (Module.Output.spec, "Closing entry";
/// Module.Json.spec, "Instance definitions"; Analysis.Model.spec, "Suppression", "Ordering").
/// </summary>
public class ModuleClosingEntryTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    private const string Library = Usings + """
        [assembly: IocDiscover(typeof(Lib.IMaker<Lib.Dto>))]
        [assembly: IocDiscover(typeof(Lib.IValidator<string>))]
        [assembly: IocRegisterFor(typeof(Lib.Handler<Lib.Tagged>), ServiceLifetime.Scoped, ServiceTypes = [typeof(Lib.IHandler<Lib.Tagged>)], Tags = ["special"])]

        namespace Lib;

        public interface IClock;
        public interface IValidator<T>;
        public interface IMaker<T>;
        public interface IHandler<T>;
        public interface IConsumer;
        public interface IUser;
        internal sealed class Dto;
        internal sealed class Tagged;

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
        public sealed class Clock : IClock;

        // Closed with the internal Dto: the module has a closing entry. Closed with string: the composition root closes it
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
        public sealed class Validator<T>(IClock clock) : IValidator<T>;

        // A generic factory method closed with Dto
        public static class Makers
        {
            [IocFactory(ServiceLifetime.Singleton)]
            public static IMaker<T> Create<T>() => null!;
        }

        // A concrete registration with a tag suppresses Handler<Tagged> only when the tag is selected
        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
        public sealed class Handler<T> : IHandler<T>;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IConsumer)])]
        internal sealed class DtoConsumer(IValidator<Dto> validator) : IConsumer;

        [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IUser)])]
        internal sealed class HandlerUser(IHandler<Tagged> handler) : IUser;

        [IocModule]
        public partial class LibModule;
        """;

    private const string HintName = "Lib.LibModule-IocModule.g.cs";

    private const string Import = "[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n";

    private const string Extension = "[assembly: SourceGen.Ioc.IocServiceCollectionExtensions(Name = \"App\")]\n";

    private const string ContainerHint = "App.AppContainer.g.cs";

    private const string ExtensionHint = "AppServiceCollectionExtensions.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },
        AllowedInputErrors = new HashSet<string> { "CS9248" },
    };

    private static ReferencedAssembly Compile(string source = Library)
        => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions { AssemblyName = "Lib" });

    private static GeneratorTestResult Run(ReferencedAssembly lib, params string[] sources)
        => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(sources, Options with { References = [lib.Image] });

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Lib.LibModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    private static string Name(ModuleDefinition definition)
        => definition.Id.Member is { } member ? $"{definition.Id.Type.SortName}.{member}" : definition.Id.Type.SortName;

    private static string Container(string members, string settings = "IntegrateServiceProvider = false") => Usings + $$"""
        namespace App
        {
            [IocContainer({{settings}})]
            public partial class AppContainer
            {
        {{members}}
            }
        }
        """;

    [Test]
    public async Task Module_ClosingWithAnInaccessibleTypeArgument_GeneratesClosingEntries()
    {
        GeneratorTestResult result = Compile().Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_ClosingWithAnInaccessibleTypeArgument_ModuleInfoHasTheDerivedRegistrationsFirst()
    {
        ModuleInfo info = Info(Compile().Result);

        // The derived registrations come first. A closing with accessible type arguments (Validator<string>) is not in
        // the output. The suppressor with a tag is in the output too: the composition root decides the suppression
        await Assert.That(string.Join(",", info.Definitions.Select(static d => $"{(d.Derived ? "+" : string.Empty)}{Name(d)}"))).IsEqualTo(
            "+Lib.Handler`1<Lib.Tagged>,+Lib.Makers.Create,+Lib.Validator`1<Lib.Dto>,"
            + "Lib.Clock,Lib.DtoConsumer,Lib.HandlerUser,Lib.Handler`1,Lib.Handler`1<Lib.Tagged>,Lib.Makers.Create,Lib.Validator`1");

        // A derived registration has no type parameters. A derived generic factory has its type arguments in the id
        ModuleDefinition maker = info.Definitions[1];
        await Assert.That(maker.TypeParameters).IsNull();
        await Assert.That(maker.Id.Arity).IsEqualTo(1);
        await Assert.That(maker.Id.Arguments!.Select(static a => a.SortName)).IsEquivalentTo(["Lib.Dto"]);
        await Assert.That(maker.InstanceType!.SortName).IsEqualTo("Lib.IMaker`1<Lib.Dto>");
        ModuleDefinition validator = info.Definitions[2];
        await Assert.That(validator.ServiceTypes.Select(static t => t.SortName)).IsEquivalentTo(["Lib.IValidator`1<Lib.Dto>"]);
        await Assert.That(validator.Dependencies.Select(static d => d.Type.SortName)).IsEquivalentTo(["Lib.IClock"]);

        // The closed service types are inaccessible: they have type entries without an owner
        string[] types = [.. info.Types.Select(static t => $"{t.Type.SortName}@{t.Definition?.ToString() ?? "-"}")];
        await Assert.That(types).Contains("Lib.IValidator`1<Lib.Dto>@-");
        await Assert.That(types).Contains("Lib.Validator`1<Lib.Dto>@-");
        await Assert.That(types).Contains("Lib.IMaker`1<Lib.Dto>@-");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Lib.IValidator`1<Lib.Dto>>@-");
    }

    [Test]
    public async Task Module_ClosingEntries_AreNotGenericAndReturnObject()
    {
        GeneratorTestResult result = Compile().Result;
        ModuleInfo info = Info(result);
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Lib.LibModule+__IocModule")!;

        foreach(ModuleDefinition definition in info.Definitions.Where(static d => d.Derived))
        {
            IMethodSymbol entry = entries.GetMembers(definition.Entry).OfType<IMethodSymbol>().Single();
            await Assert.That(entry.Arity).IsEqualTo(0);
            await Assert.That(entry.ReturnType.SpecialType).IsEqualTo(SpecialType.System_Object);
        }

        // The derived registration and its suppressor have the same identity, but each one has its own entry
        await Assert.That(info.Definitions.Select(static d => d.Entry).Distinct().Count()).IsEqualTo(info.Definitions.Length);
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModule_CreatedWithTheClosingEntries()
    {
        // The module asks for IValidator<Dto> and IMaker<Dto>: the composition root cannot write Dto, so it uses the
        // derived registrations of the module and reports no SGIOC405
        ReferencedAssembly lib = Compile();

        GeneratorTestResult result = Run(lib, Import, Container("""
                    public partial Lib.IConsumer Consumer { get; }
                    public partial Lib.IValidator<string> Validator { get; }
            """));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ContainerHint)!, [], "__Create_"));
    }

    [Test]
    public async Task ServiceCollectionExtension_DerivedRegistrationsOfAModule_RegisteredWithTheClosingEntries()
    {
        ReferencedAssembly lib = Compile();

        GeneratorTestResult result = Run(lib, Usings + Import + Extension);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(result.GetGeneratedSource(ExtensionHint)!);
    }

    [Test]
    [Arguments("IntegrateServiceProvider = false", true)]
    [Arguments("IntegrateServiceProvider = false, IncludeTags = [\"special\"]", false)]
    public async Task Container_SuppressorOfTheModuleWithATag_SuppressesTheDerivedRegistrationWhenIncluded(string settings, bool derived)
    {
        ReferencedAssembly lib = Compile();
        ModuleDefinition[] handlers = [.. Info(lib.Result).Definitions.Where(static d => d.Id.Type.SortName == "Lib.Handler`1<Lib.Tagged>")];

        GeneratorTestResult result = Run(lib, Import, Container("        public partial Lib.IUser User { get; }", settings));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(ContainerHint)!;
        await Assert.That(source.Contains($"__IocModule.{handlers.Single(static d => d.Derived).Entry}(", StringComparison.Ordinal)).IsEqualTo(derived);
        await Assert.That(source.Contains($"__IocModule.{handlers.Single(static d => !d.Derived).Entry}(", StringComparison.Ordinal)).IsEqualTo(!derived);
    }

    [Test]
    public async Task Container_SuppressorOfTheModuleWithoutATag_ModuleOutputsNoDerivedRegistration()
    {
        // A suppressor without tags always wins: the module does not close the type, and the composition root uses the suppressor
        ReferencedAssembly lib = Compile(Library.Replace(", Tags = [\"special\"]", string.Empty));
        ModuleInfo info = Info(lib.Result);

        GeneratorTestResult result = Run(lib, Import, Container("        public partial Lib.IUser User { get; }"));

        await Assert.That(info.Definitions.Any(static d => d.Derived && d.Id.Type.SortName == "Lib.Handler`1<Lib.Tagged>")).IsFalse();
        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_KeyedAsynchronousDerivedRegistration_CreatedWithTheClosingEntry(bool explicitOnly)
    {
        // A keyed open registration with an asynchronous injection method, closed with Dto. An ExplicitOnly container
        // imports the module itself
        ReferencedAssembly lib = Compile(Library.Replace("using System;", "using System;\nusing System.Threading.Tasks;") + """

            public interface ILoader<T>;
            public interface ILoaderUser;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)], Key = "k")]
            public sealed class Loader<T> : ILoader<T>
            {
                [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoaderUser)])]
            internal sealed class LoaderUser([IocInject(Key = "k")] Task<ILoader<Dto>> loader) : ILoaderUser;
            """);
        ModuleDefinition loader = Info(lib.Result).Definitions.Single(static d => d.Derived && d.Id.Type.SortName == "Lib.Loader`1<Lib.Dto>");

        GeneratorTestResult result = explicitOnly
            ? Run(lib, Usings + """
                namespace App
                {
                    [IocContainer(ExplicitOnly = true, IntegrateServiceProvider = false)]
                    [IocImportModule(typeof(Lib.LibModule))]
                    public partial class AppContainer
                    {
                        public partial Lib.ILoaderUser User { get; }
                    }
                }
                """)
            : Run(lib, Import, Container("        public partial Lib.ILoaderUser User { get; }"));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(loader is { Async: true, Key: not null }).IsTrue();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains($"__IocModule.{loader.Entry}(");
    }

    [Test]
    public async Task Container_DerivedGenericFactoryWithAParameterOfItsTypeParameter_CreatedWithTheClosingEntry()
    {
        // The parameter types in the id keep the type parameter of the method: the importer reads them by the arity
        ReferencedAssembly lib = Compile(Usings + """
            [assembly: IocDiscover(typeof(Lib.IMaker<Lib.Dto>))]

            namespace Lib;

            public interface IMaker<T>;
            public interface ISource<T>;
            internal sealed class Dto;

            public static class Makers
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IMaker<T> Create<T>(ISource<T> source) => null!;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ISource<>)])]
            public sealed class Source<T> : ISource<T>;

            [IocModule]
            public partial class LibModule;
            """);
        ModuleDefinition maker = Info(lib.Result).Definitions.Single(static d => d is { Derived: true, Kind: SourceKind.Factory });

        GeneratorTestResult result = Run(lib, Import, Container("        public partial Lib.IMaker<string> Maker { get; }"));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains($"__IocModule.{maker.Entry}(");
    }

    [Test]
    public async Task SGIOC205_LocalRegistrationThroughInternalsVisibleToWithTheIdentityOfADerivedRegistration_NotReported()
    {
        // The importer registers Validator<Dto> itself: the derived registration of the module has the same identity,
        // but it is not a registration. Suppression decides it. The container and the service collection extension
        // write Dto, so they create the local registration
        ReferencedAssembly lib = Compile(Library.Replace("namespace Lib;", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"TestAssembly\")]\n\nnamespace Lib;"));

        GeneratorTestResult result = Run(
            lib,
            Import + Extension,
            Usings + "[assembly: IocRegisterFor(typeof(Lib.Validator<Lib.Dto>), ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IValidator<Lib.Dto>)])]\n",
            Container("        public partial Lib.IConsumer Consumer { get; }"));

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource(ContainerHint)).Contains("new global::Lib.Validator<global::Lib.Dto>(");
    }

    [Test]
    public async Task Container_DerivedRegistrationsOfAModule_SameInputGivesTheSameOutput()
    {
        ReferencedAssembly lib = Compile();

        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>(
            [Import, Container("        public partial Lib.IConsumer Consumer { get; }")],
            Options with { References = [lib.Image] });
    }
}
