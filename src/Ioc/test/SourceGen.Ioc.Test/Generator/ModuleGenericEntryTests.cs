using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The module output of open registrations: the generic construction entries, the type parameters and their
/// constraints in the module info, the type entries that belong to an instance definition, and SGIOC106
/// (Module.Output.spec, "Construction entry", "Type entry and wrapper entry", "Checks on the module side";
/// Module.Json.spec, "Type parameters", "Type entries").
/// </summary>
public class ModuleGenericEntryTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface IClock;
            public interface IEntity;
            public interface IHandler<T>;
            public interface IStore<TKey, TValue>;
            public interface IPair<TFirst, TSecond>;
            public interface ILoader<T>;
            public interface IViewer<T> where T : allows ref struct;
            internal interface ICache<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
            public sealed class Clock : IClock;

            // A public open registration with a key, the constraints class, new() and a type, and a [ServiceKey] parameter
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "main", Tags = ["web"])]
            public sealed class Handler<T>([ServiceKey] string key, IClock clock) : IHandler<T>
                where T : class, IEntity, new();

            // An internal open registration: its entry returns object, and its type entries are generic methods
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<,>)])]
            internal sealed class Store<TKey, TValue> : IStore<TKey, TValue>, IDisposable
                where TKey : notnull
                where TValue : unmanaged
            {
                public void Dispose() { }
            }

            // A constraint that refers to another type parameter
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPair<,>)])]
            public sealed class Pair<TFirst, TSecond> : IPair<TFirst, TSecond>
                where TFirst : TSecond
                where TSecond : class;

            // An asynchronous open registration
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILoader<>)])]
            public sealed class Loader<T> : ILoader<T>
            {
                [IocInject] public Task LoadAsync(IClock clock) => Task.CompletedTask;
            }

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IViewer<>)])]
            public sealed class Viewer<T> : IViewer<T> where T : allows ref struct;

            // Two open registrations of the same internal service type: each one has its own type entries. An optional
            // dependency of an internal type that mentions the type parameter
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICache<>)], Key = "memory")]
            internal sealed class MemoryCache<T>(IClock clock, ICache<List<T>>? inner = null) : ICache<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICache<>)], Key = "disk")]
            internal sealed class DiskCache<T> : ICache<T> where T : struct;

            public static class Outer
            {
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)], Key = "inner")]
                public sealed class Inner<T> : IHandler<T>;
            }

            public static class Factories
            {
                // Generic factory methods: synchronous with a dependency, and asynchronous
                [IocFactory(ServiceLifetime.Singleton)]
                public static IHandler<List<T>> CreateList<T>(IClock clock) where T : class => null!;

                [IocFactory(ServiceLifetime.Singleton, Key = "async")]
                public static Task<IHandler<T[]>> CreateArrayAsync<T>() where T : struct => Task.FromResult<IHandler<T[]>>(null!);
            }
        }
        """;

    private const string HintName = "Mod.ModModule-IocModule.g.cs";

    private static GeneratorTestResult Run(string source = Source) => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([source]);

    private static string Json(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        return (string)attribute.ConstructorArguments[0].Value!;
    }

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        ModuleInfoReadResult read = ModuleInfoReader.Read(Json(result));
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    private static string Name(ModuleDefinition definition)
        => definition.Id.Member is { } member ? $"{((NamedTypeRef)definition.Id.Type).MetadataName}.{member}" : ((NamedTypeRef)definition.Id.Type).MetadataName;

    private static string Constraints(ModuleTypeParameter parameter)
        => string.Join(",", parameter.Constraints.Select(static c => c.Type is { } type ? type.SortName : c.Kind.ToString()));

    // Type parameters with DynamicallyAccessedMembersAttribute: a public implementation type with a generic decorator, an
    // internal implementation type whose type entries are generic, and a generic factory method
    private const string AnnotatedSource = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace Other
        {
            [AttributeUsage(AttributeTargets.GenericParameter)]
            public sealed class DynamicallyAccessedMembersAttribute(int members) : Attribute
            {
                public int Members => members;
            }
        }

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface IMaker<T>;
            public interface IStore<TKey, TValue>;
            public interface IPlain<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IMaker<>)], Decorators = [typeof(Traced<>)])]
            public sealed class Maker<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties)] T> : IMaker<T>;

            public sealed class Traced<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] T>(IMaker<T> inner) : IMaker<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<,>)])]
            internal sealed class Store<TKey, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TValue> : IStore<TKey, TValue>
                where TValue : class;

            // An attribute with the same name in another namespace is not the annotation
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPlain<>)])]
            public sealed class Plain<[Other.DynamicallyAccessedMembers(1)] T> : IPlain<T>;

            public static class Factories
            {
                [IocFactory(ServiceLifetime.Singleton)]
                public static IMaker<List<T>> CreateList<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() => null!;
            }
        }
        """;

    // Type parameters without an annotation of their own: the dependencies have annotated types with the type parameter
    // as a type argument
    private const string InferredSource = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface IPlain<T>;
            public interface IOther<T>;
            public interface ILazy<T>;
            public interface IPair<A, B>;
            internal interface IValidator<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>;
            public sealed class Holder<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IValidator<>)])]
            internal sealed class Validator<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T> : IValidator<T>;

            // A constructor parameter in a wrapper, and an injected member whose type has the type parameter in Nullable<T>
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPlain<>)], Decorators = [typeof(Checked<>)])]
            internal sealed class Plain<T>(Lazy<IValidator<T>> validator) : IPlain<T>
                where T : struct
            {
                [IocInject]
                public Holder<T?>? Holder { get; set; }
            }

            // A generic decorator
            internal sealed class Checked<T>(IPlain<T> inner, IValidator<T> validator) : IPlain<T>
                where T : struct;

            // Lazy<T> of the type parameter gives no annotation: the generated code gives it a factory. An array and
            // another generic type around the type parameter give none
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ILazy<>)])]
            internal sealed class Deferred<T>(Lazy<T> self, IValidator<T[]> array, IValidator<List<T>> list) : ILazy<T>;

            // Only the second type parameter gets the annotation
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPair<,>)])]
            internal sealed class Pair<A, B>(IEnumerable<IValidator<B>> validators) : IPair<A, B>;

            // A nested type of a generic type: the type parameter of the outer type has the annotation
            public static class Outer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>
            {
                internal interface IInner;
                internal interface IInner2<U>;
            }

            public interface INest<T>;
            public interface INest2<T>;

            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INest<>)])]
            internal sealed class Nest<T>(Outer<T>.IInner inner) : INest<T>;

            // The type parameter is the type argument of the inner type, which has no annotation
            [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INest2<>)])]
            internal sealed class Nest2<T>(Outer<int>.IInner2<T> inner) : INest2<T>;

            internal static class Factories
            {
                // A generic factory method: a parameter
                [IocFactory(ServiceLifetime.Transient)]
                internal static IOther<T> Create<T>(IValidator<T> validator) => null!;

                // A generic factory method: only the return type
                [IocFactory(ServiceLifetime.Transient, Key = "made")]
                internal static IValidator<T> Make<T>() => null!;
            }
        }
        """;

    [Test]
    public async Task Module_DependencyWithAnAnnotatedTypeOfTheTypeParameter_GenericEntriesHaveItsAnnotation()
    {
        GeneratorTestResult result = Run(InferredSource);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Decorate_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_DependencyWithAnAnnotatedTypeOfTheTypeParameter_ModuleInfoHasItsValue()
    {
        Dictionary<string, ModuleDefinition> definitions = Info(Run(InferredSource)).Definitions.ToDictionary(Name);

        // PublicProperties of IValidator<T>, and PublicFields of Holder<T> through Nullable<T>
        await Assert.That(Annotations(definitions["Mod.Plain`1"].TypeParameters)).IsEqualTo("544");
        await Assert.That(Annotations(definitions["Mod.Plain`1"].Decorators.Single().TypeParameters)).IsEqualTo("512");
        await Assert.That(Annotations(definitions["Mod.Deferred`1"].TypeParameters)).IsEqualTo("0");
        await Assert.That(Annotations(definitions["Mod.Pair`2"].TypeParameters)).IsEqualTo("0,512");
        await Assert.That(Annotations(definitions["Mod.Factories.Create"].TypeParameters)).IsEqualTo("512");
        await Assert.That(Annotations(definitions["Mod.Factories.Make"].TypeParameters)).IsEqualTo("512");
        await Assert.That(Annotations(definitions["Mod.Nest`1"].TypeParameters)).IsEqualTo("32");
        await Assert.That(Annotations(definitions["Mod.Nest2`1"].TypeParameters)).IsEqualTo("0");
    }

    private static string Annotations(IEnumerable<ModuleTypeParameter>? parameters) => string.Join(",", parameters!.Select(static p => p.DynamicallyAccessedMembers));

    [Test]
    public async Task Module_TypeParametersWithDynamicallyAccessedMembers_GenericEntriesHaveTheAnnotation()
    {
        GeneratorTestResult result = Run(AnnotatedSource);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Decorate_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_TypeParametersWithDynamicallyAccessedMembers_OutputIsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([AnnotatedSource]);

    [Test]
    public async Task Module_TypeParametersWithDynamicallyAccessedMembers_ModuleInfoHasTheValue()
    {
        GeneratorTestResult result = Run(AnnotatedSource);
        ModuleInfo info = Info(result);
        Dictionary<string, ModuleDefinition> definitions = info.Definitions.ToDictionary(Name);

        await Assert.That(Annotations(definitions["Mod.Maker`1"].TypeParameters)).IsEqualTo("513");
        await Assert.That(Annotations(definitions["Mod.Maker`1"].Decorators.Single().TypeParameters)).IsEqualTo("8");
        await Assert.That(Annotations(definitions["Mod.Store`2"].TypeParameters)).IsEqualTo("0,-1");
        await Assert.That(Annotations(definitions["Mod.Plain`1"].TypeParameters)).IsEqualTo("0");
        await Assert.That(Annotations(definitions["Mod.Factories.CreateList"].TypeParameters)).IsEqualTo("32");

        // The writer omits the default value
        string json = Json(result);
        await Assert.That(json).Contains("\"dynamicallyAccessedMembers\":513");
        await Assert.That(json).DoesNotContain("\"dynamicallyAccessedMembers\":0");
    }

    [Test]
    public async Task Module_OpenRegistrations_GenerateGenericEntries()
    {
        GeneratorTestResult result = Run();

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Create_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_OpenRegistrations_ModuleInfoHasTheTypeParametersAndTheirConstraints()
    {
        ModuleInfo info = Info(Run());

        await Assert.That(string.Join(",", info.Definitions.Select(Name)))
            .IsEqualTo("Mod.Clock,Mod.DiskCache`1,Mod.Factories.CreateArrayAsync,Mod.Factories.CreateList,Mod.Handler`1,Mod.Loader`1,Mod.MemoryCache`1,Mod.Outer+Inner`1,Mod.Pair`2,Mod.Store`2,Mod.Viewer`1");

        // The id of an open implementation type is an unbound generic. Its service types point to the type parameters
        ModuleDefinition handler = info.Definitions[4];
        await Assert.That(handler.Id.Type is NamedTypeRef { Arguments: null }).IsTrue();
        await Assert.That(handler.ServiceTypes.Single().SortName).IsEqualTo("Mod.IHandler`1<!0>");
        await Assert.That(handler.Tags).IsEquivalentTo(["web"]);
        await Assert.That(handler.TypeParameters!.Single().Name).IsEqualTo("T");

        // Special constraints come first in their fixed order, then the type constraints
        await Assert.That(Constraints(handler.TypeParameters![0])).IsEqualTo("Class,New,Mod.IEntity");
        await Assert.That(handler.Dependencies.Select(static d => d.Type.SortName)).IsEquivalentTo(["Mod.IClock"]);
        await Assert.That(info.Definitions[6].Dependencies.Select(static d => (d.Type.SortName, d.Optional))).IsEquivalentTo([("Mod.IClock", false), ("Mod.ICache`1<System.Collections.Generic.List`1<!0>>", true)]);

        // unmanaged is not also struct
        ModuleDefinition store = info.Definitions[9];
        await Assert.That(store.TypeParameters!.Select(static p => $"{p.Name}:{Constraints(p)}")).IsEquivalentTo(["TKey:NotNull", "TValue:Unmanaged"]);
        await Assert.That(store.Disposable).IsEqualTo(ModuleDisposal.Yes);
        await Assert.That(info.Definitions[8].TypeParameters!.Select(Constraints)).IsEquivalentTo(["!1", "Class"]);
        await Assert.That(info.Definitions[10].TypeParameters!.Select(Constraints)).IsEquivalentTo(["AllowsRefStruct"]);
        await Assert.That(info.Definitions[5].Async).IsTrue();
        await Assert.That(info.Definitions[0].TypeParameters).IsNull();

        // A generic factory: the arity, and the instance type and the service types point to its type parameters
        ModuleDefinition createList = info.Definitions[3];
        await Assert.That(createList.Id.Arity).IsEqualTo(1);
        await Assert.That(createList.Id.Arguments).IsNull();
        await Assert.That(createList.InstanceType!.SortName).IsEqualTo("Mod.IHandler`1<System.Collections.Generic.List`1<!0>>");
        await Assert.That(createList.TypeParameters!.Select(Constraints)).IsEquivalentTo(["Class"]);
        ModuleDefinition createArray = info.Definitions[2];
        await Assert.That(createArray.Async).IsTrue();
        await Assert.That(createArray.InstanceType!.SortName).IsEqualTo("Mod.IHandler`1<!0[]>");
    }

    [Test]
    public async Task Module_OpenRegistrations_EntriesAreGenericWithTheConstraints()
    {
        GeneratorTestResult result = Run();
        ModuleInfo info = Info(result);
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;

        foreach(ModuleDefinition definition in info.Definitions)
        {
            IMethodSymbol entry = entries.GetMembers(definition.Entry).OfType<IMethodSymbol>().Single();
            // The type parameters of an entry have positional names (Module.Output.spec, "Type parameters of a generic entry")
            await Assert.That(entry.TypeParameters.Select(static p => p.Name)).IsEquivalentTo(definition.TypeParameters?.Select(static (_, i) => $"__T{i}") ?? []);
        }

        IMethodSymbol handler = entries.GetMembers(info.Definitions[4].Entry).OfType<IMethodSymbol>().Single();
        ITypeParameterSymbol t = handler.TypeParameters.Single();
        await Assert.That(t.HasReferenceTypeConstraint && t.HasConstructorConstraint).IsTrue();
        await Assert.That(t.ConstraintTypes.Single().Name).IsEqualTo("IEntity");

        // The entry of an inaccessible implementation type returns object
        IMethodSymbol store = entries.GetMembers(info.Definitions[9].Entry).OfType<IMethodSymbol>().Single();
        await Assert.That(store.ReturnType.SpecialType).IsEqualTo(SpecialType.System_Object);
        await Assert.That(store.TypeParameters[1].HasUnmanagedTypeConstraint).IsTrue();
        IMethodSymbol viewer = entries.GetMembers(info.Definitions[10].Entry).OfType<IMethodSymbol>().Single();
        await Assert.That(viewer.TypeParameters.Single().AllowsRefLikeType).IsTrue();
    }

    [Test]
    public async Task Module_OpenRegistrations_TypeEntriesWithATypeParameterBelongToTheirDefinition()
    {
        GeneratorTestResult result = Run();
        ModuleInfo info = Info(result);
        string[] types = [.. info.Types.Select(t => $"{t.Type.SortName}@{(t.Definition is { } d ? Name(info.Definitions[d]) : "-")}{(t.Wrap is null ? string.Empty : " +wrap")}")];

        // The service types of an internal open registration, the implementation type included, and IEnumerable<S>
        await Assert.That(types).Contains("Mod.Store`2<!0,!1>@Mod.Store`2");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Mod.Store`2<!0,!1>>@Mod.Store`2 +wrap");

        // The same type with two owners has two entries, and a layer of a dependency belongs to the definition too
        await Assert.That(types).Contains("Mod.ICache`1<!0>@Mod.MemoryCache`1");
        await Assert.That(types).Contains("Mod.ICache`1<!0>@Mod.DiskCache`1");
        await Assert.That(types).Contains("Mod.ICache`1<System.Collections.Generic.List`1<!0>>@Mod.MemoryCache`1");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<Mod.ICache`1<!0>>@Mod.DiskCache`1 +wrap");

        // An accessible type has no entry. The entries are in the order of the type sort key, then of the owner
        await Assert.That(types.Any(static t => t.StartsWith("Mod.IHandler", StringComparison.Ordinal))).IsFalse();
        await Assert.That(types.Distinct().Count()).IsEqualTo(types.Length);
        await Assert.That(info.Types.Select(static t => t.Entry).Distinct().Count()).IsEqualTo(info.Types.Length);
        ModuleTypeEntry[] caches = [.. info.Types.Where(static t => t.Type.SortName == "Mod.ICache`1<!0>")];
        await Assert.That(caches.Select(static t => t.Definition!.Value).SequenceEqual(caches.Select(static t => t.Definition!.Value).Order())).IsTrue();

        // Each type entry of an owner is a generic method with the type parameters of the owner
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;
        foreach(ModuleTypeEntry entry in info.Types)
        {
            int arity = entry.Definition is { } owner ? info.Definitions[owner].TypeParameters!.Length : 0;
            await Assert.That(entries.GetMembers(entry.Entry).OfType<IMethodSymbol>().Single().Arity).IsEqualTo(arity);
            if(entry.Wrap is { } wrap)
            {
                await Assert.That(entries.GetMembers(wrap).OfType<IMethodSymbol>().Single().Arity).IsEqualTo(arity);
            }
        }
    }

    [Test]
    public async Task Module_ClassConstraintAfterAnInterfaceByTheSortKey_WhereClauseKeepsTheOrderOfCSharp()
    {
        // The JSON sorts the type constraints by the type sort key. A where clause needs the class constraint first
        GeneratorTestResult result = Run("""
            using System;
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            namespace Mod
            {
                [IocModule]
                public partial class ModModule;

                public interface IHandler<T>;
                public interface IMarker;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)])]
                internal sealed class Handler<T> : IHandler<T> where T : Exception, IMarker;
            }
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(Constraints(Info(result).Definitions.Single().TypeParameters!.Single())).IsEqualTo("Mod.IMarker,System.Exception");
    }

    [Test]
    public async Task Module_SameOpenRegistrations_GiveTheSameOutput()
    {
        await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([Source]);
    }

    private const string Guarded = """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace Mod
        {
            public interface IGuarded<T>;
            public interface IRule;
            internal interface IInternal;
            internal sealed class Hidden;

        """;

    [Test]
    public async Task Module_TypeParametersNamedLikeTheParametersAndLocalsOfAnEntry_EntriesUsePositionalNames()
    {
        // Each declared name is a name that an entry uses: a parameter, a local, or a local function
        GeneratorTestResult result = Run("""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            namespace Mod
            {
                [IocModule]
                public partial class ModModule;

                public interface IClock;
                public interface IStore<T1, T2>;
                internal interface ICache<T>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
                public sealed class Clock : IClock;

                [IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IStore<,>)], Decorators = [typeof(Logging<,>)])]
                public sealed class Store<instance, a0>(IClock clock, IClock? optional = null) : IStore<instance, a0>;

                public sealed class Logging<has0, a1>(IStore<has0, a1> inner, IClock clock) : IStore<has0, a1>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ICache<>)])]
                internal sealed class Cache<items> : ICache<items>;

                // The wrapper entries belong to Repo
                [IocRegister(ServiceLifetime.Singleton)]
                internal sealed class Repo<resolve, items, task, i>(Lazy<ICache<resolve>> lazy, ICache<items>[] array, Task<ICache<task>> pending, Func<ICache<i>> func);
            }
            """);

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        string source = result.GetGeneratedSource(HintName)!;
        await Assert.That(source).Contains("<__T0, __T1>(");
        await Assert.That(source).DoesNotContain("<instance");

        // The module info keeps the declared names
        ModuleInfo info = Info(result);
        await Assert.That(string.Join(",", info.Definitions.Single(d => Name(d) == "Mod.Store`2").TypeParameters!.Select(static p => p.Name))).IsEqualTo("instance,a0");
    }

    [Test]
    public async Task SGIOC106_ConstraintOfAnOpenRegistrationIsInaccessible_ReportedAndNoModuleOutput()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Guarded + """
                [IocModule]
                public partial class ModModule;

                [{|SGIOC106:IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<>)])|}]
                internal sealed class Guarded<T> : IGuarded<T> where T : IInternal;
            }
            """);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("Constraint 'Mod.IInternal' of 'Mod.Guarded<>' is not accessible from other assemblies");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC106_InaccessibleTypeArgumentInAConstraintOfAGenericFactory_Reported()
    {
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Guarded + """
                [IocModule]
                public partial class ModModule;

                internal static class Factories
                {
                    [{|SGIOC106:IocFactory(ServiceLifetime.Singleton)|}]
                    public static IGuarded<T> Create<T>() where T : IComparable<Hidden> => null!;
                }
            }
            """);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("Constraint 'System.IComparable<Mod.Hidden>' of 'Mod.Factories.Create' is not accessible from other assemblies");
        await Assert.That(result.GetGeneratedSource("IocModule.g.cs")).IsNull();
    }

    [Test]
    public async Task SGIOC106_AccessibleConstraintOrNoModule_NotReported()
    {
        // An accessible constraint in a module, and an inaccessible constraint in an assembly that is not a module
        GeneratorTestResult module = Run(Guarded + """
                [IocModule]
                public partial class ModModule;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<>)])]
                public sealed class Guarded<T> : IGuarded<T> where T : IRule;
            }
            """);
        GeneratorTestResult plain = Run(Guarded + """
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<>)])]
                internal sealed class Guarded<T> : IGuarded<T> where T : IInternal;
            }
            """);

        await Assert.That(module.ReportedDiagnostics).IsEmpty();
        await Assert.That(module.GetGeneratedSource(HintName)).IsNotNull();
        await Assert.That(plain.ReportedDiagnostics).IsEmpty();
    }
}
