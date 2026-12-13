using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The module output of definitions with types that another assembly cannot write: the erasure in the signatures of the
/// entries, the type entries and the wrapper entries (Module.Output.spec, "Parameter types", "Type entry and wrapper
/// entry", "Which types have a type entry"; Module.Json.spec, "Type entries").
/// </summary>
public class ModuleTypeEntryTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        // Demands: each kind of wrapper of an internal service type
        [assembly: IocDiscover(typeof(Lazy<Mod.IStore>))]
        [assembly: IocDiscover(typeof(Func<Mod.IStore>))]
        [assembly: IocDiscover(typeof(Task<Mod.IStore>))]
        [assembly: IocDiscover(typeof(IReadOnlyList<Lazy<Mod.IStore>>))]
        [assembly: IocDiscover(typeof(Mod.IStore[]))]
        [assembly: IocDiscover(typeof(IEnumerable<KeyValuePair<string, Mod.IStore>>))]
        [assembly: IocDiscover(typeof(IDictionary<string, Mod.IStore>))]
        [assembly: IocDiscover(typeof(Func<string, Mod.Named>))]

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface IClock;
            public interface IRepo;
            internal interface IStore;
            public interface IOptions<T>;
            internal sealed class Settings;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            // An internal implementation of a public service type, with an internal decorator. IOptions<Settings> has no
            // registration: its core service type still gets a type entry
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo)], Decorators = [typeof(LoggingRepo)])]
            internal sealed class Repo(IStore store, IOptions<Settings>? options = null) : IRepo;

            internal sealed class LoggingRepo(IRepo inner, IStore store) : IRepo;

            // A public implementation of an internal service type, with a decorator on the internal service type
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Decorators = [typeof(CachedStore)])]
            public sealed class Store : IStore;

            internal sealed class CachedStore(IStore inner, IClock clock) : IStore;

            // An optional internal dependency, a member that keeps its initializer, and an asynchronous method
            [IocRegister(ServiceLifetime.Transient)]
            internal sealed class Consumer(IStore? store = null)
            {
                [IocInject] internal IStore Kept { get; set; } = new Store();
                [IocInject] internal Task LoadAsync(IStore store) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Transient)]
            internal sealed class Named(string name);

            internal static class Stores
            {
                [IocFactory(ServiceLifetime.Singleton, Key = "made")]
                public static IStore Make(IClock clock) => new Store();

                [IocFactory(ServiceLifetime.Singleton, Key = "async")]
                public static Task<IStore> MakeAsync() => Task.FromResult<IStore>(new Store());

                [IocInstance(Key = "fixed")]
                public static readonly IStore Fixed = new Store();
            }
        }
        """;

    private const string HintName = "Mod.ModModule-IocModule.g.cs";

    private static GeneratorTestResult Run() => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([Source]);

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    [Test]
    public async Task Module_InaccessibleTypes_EntriesUseObjectAndCast()
    {
        GeneratorTestResult result = Run();

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Decorate_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_InaccessibleTypes_DefinitionsAreInTheModuleInfo()
    {
        ModuleInfo info = Info(Run());

        await Assert.That(string.Join(",", info.Definitions.Select(static d => $"{((NamedTypeRef)d.Id.Type).MetadataName}{(d.Id.Member is { } m ? "." + m : string.Empty)}")))
            .IsEqualTo("Mod.Clock,Mod.Consumer,Mod.Named,Mod.Repo,Mod.Store,Mod.Stores.Fixed,Mod.Stores.Make,Mod.Stores.MakeAsync");
        ModuleDefinition repo = info.Definitions[3];
        await Assert.That(((NamedTypeRef)repo.Id.Type).IsAccessible).IsFalse();
        await Assert.That(repo.Dependencies[0].Type is NamedTypeRef { MetadataName: "Mod.IStore", IsAccessible: false }).IsTrue();
        await Assert.That(repo.Decorators.Single().Type is NamedTypeRef { MetadataName: "Mod.LoggingRepo", IsAccessible: false }).IsTrue();
    }

    [Test]
    public async Task Module_InaccessibleTypes_TypeEntriesFollowTheRules()
    {
        ModuleInfo info = Info(Run());
        string[] types = [.. info.Types.Select(static t => $"{t.Type.SortName}{(t.Wrap is null ? string.Empty : " +wrap")}")];

        // The service types, the implementation type itself included, and IEnumerable<S> for each. For an asynchronous
        // definition, also Task<S> and IEnumerable<Task<S>>
        await Assert.That(types).Contains("Mod.Repo");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Mod.Repo> +wrap");
        await Assert.That(types).Contains("Mod.IStore");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Mod.IStore> +wrap");
        await Assert.That(types).Contains("System.Threading.Tasks.Task`1<Mod.IStore> +wrap");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task`1<Mod.IStore>> +wrap");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Mod.Consumer> +wrap");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task`1<Mod.Consumer>> +wrap");

        // The stand-in of the service collection extension for each one, and the collection of the stand-ins
        await Assert.That(types).Contains("SourceGen.Ioc.IocTask`1<Mod.Consumer> +wrap");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<SourceGen.Ioc.IocTask`1<Mod.Consumer>> +wrap");
        await Assert.That(types).Contains("SourceGen.Ioc.IocTask`1<Mod.IStore> +wrap");

        // Each layer of a requested type: of a dependency and of a demand. The core service type without a registration too
        await Assert.That(types).Contains("Mod.IOptions`1<Mod.Settings>");
        await Assert.That(types).Contains("System.Collections.Generic.IReadOnlyList`1<System.Lazy`1<Mod.IStore>> +wrap");

        // IEnumerable<X> of the element of each collection layer
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<System.Lazy`1<Mod.IStore>> +wrap");
        await Assert.That(types).Contains("System.Lazy`1<Mod.IStore> +wrap");
        await Assert.That(types).Contains("System.Collections.Generic.KeyValuePair`2<System.String,Mod.IStore> +wrap");
        await Assert.That(types).Contains("System.Func`2<System.String,Mod.Named> +wrap");

        // An accessible type has no entry. Each type has one entry, in the order of the sort name
        await Assert.That(types.Any(static t => t.StartsWith("Mod.IClock", StringComparison.Ordinal) || t.StartsWith("Mod.IRepo", StringComparison.Ordinal))).IsFalse();
        await Assert.That(types.Distinct().Count()).IsEqualTo(types.Length);
        await Assert.That(info.Types.Select(static t => t.Type.SortName).SequenceEqual(info.Types.Select(static t => t.Type.SortName).Order(StringComparer.Ordinal))).IsTrue();
    }

    private const string MoreShapes = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        [assembly: IocDiscover(typeof(IDictionary<Mod.Mode, Mod.IStore>))]
        [assembly: IocDiscover(typeof(Func<Mod.Arg, Mod.Made>))]
        [assembly: IocDiscover(typeof(Lazy<Task<Mod.IStore>>))]

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            internal enum Mode { A, B }
            internal struct Cfg;
            internal sealed class Arg;
            internal interface IStore;
            public interface IPub;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)], Key = "a")]
            internal sealed class Store : IStore;

            // An internal argument of a Func, an internal enum default value, and a nullable internal struct
            [IocRegister(ServiceLifetime.Transient)]
            internal sealed class Made(Arg arg, Mode mode = Mode.B, Cfg? cfg = null);

            // A required internal member, and an internal asynchronous decorator. Only the decorator uses Cfg
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPub)], Decorators = [typeof(AsyncDeco)])]
            internal sealed class Pub : IPub
            {
                [IocInject] public required IStore Req { get; init; }
            }

            internal sealed class AsyncDeco(IPub inner) : IPub
            {
                [IocInject] internal Task InitAsync(Cfg cfg) => Task.CompletedTask;
            }
        }
        """;

    [Test]
    public async Task Module_MoreShapesOfInaccessibleTypes_EntriesUseObjectAndCast()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([MoreShapes]);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string[] types = [.. Info(result).Types.Select(static t => t.Type.SortName)];

        // A type that only a decorator uses, and the argument of a Func, have their entries too
        await Assert.That(types).Contains("Mod.Cfg");
        await Assert.That(types).Contains("Mod.Arg");
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_Made", "Create_Pub", "Decorate_", "Wrap_IDictionary", "Wrap_Func", "Wrap_Lazy"));
    }

    [Test]
    public async Task Module_InaccessibleTypes_Deterministic()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Source]);
    }
}
