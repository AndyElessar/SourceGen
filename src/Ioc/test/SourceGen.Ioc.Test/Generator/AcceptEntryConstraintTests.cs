using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using PolyType.Roslyn;
using SourceGen.Ioc.Modules;
using SourceGen.Ioc.Test.Infrastructure;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The type constraints of a visitor interface, and the accept entries of more than one hidden type (Module.Output.spec,
/// "Accept entry", "Closing by the composition root"; ADR IocRewrite/0039).
/// </summary>
public class AcceptEntryConstraintTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        """;

    // A module with requests, mediator style: the request and its result are internal
    private const string Library = Usings + """
        [assembly: IocDiscover(typeof(Lib.ISorted<Lib.Level>))]
        [assembly: IocDiscover(typeof(Lib.ISorted<Lib.Callback>))]

        namespace Lib;

        public interface IDescribe
        {
            string Describe();
        }

        public interface IEntity;
        public interface IRequest<TResult>;
        public interface IKeyed<TSelf>;
        public abstract class EntityBase;
        internal interface IPrivate;
        internal abstract class PrivateBase : EntityBase;

        public interface IRepo<T> : IDescribe;
        public interface ISorted<T> : IDescribe;
        public interface IBehavior<TRequest, TResult> : IDescribe;
        public interface ITriple<A, B, C> : IDescribe;

        internal sealed class Order : PrivateBase, IEntity, IKeyed<Order>, IPrivate, IRequest<Receipt>, IComparable<Order>
        {
            public int CompareTo(Order? other) => 0;
        }

        internal sealed class Receipt;

        internal readonly struct Line;

        internal enum Level
        {
            Low,
        }

        internal delegate void Callback();

        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IDescribe)])]
        internal sealed class Consumer(IRepo<Order> repo, ISorted<Order> sorted, IBehavior<Order, Receipt> behavior, ITriple<Order, Receipt, Line> triple, IRepo<List<Order>> list) : IDescribe
        {
            public string Describe() => string.Join("|", repo.Describe(), sorted.Describe(), behavior.Describe(), triple.Describe(), list.Describe());
        }

        [IocModule]
        public partial class LibModule;
        """;

    private const string App = Usings + """
        [assembly: IocImportModule(typeof(Lib.LibModule))]
        [assembly: IocServiceCollectionExtensions(Name = "App")]

        namespace App;

        // A base class, an interface and new()
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
        internal sealed class Repo<T> : Lib.IRepo<T> where T : new()
        {
            public string Describe() => $"Repo<{typeof(T).Name}>";
        }

        // A constraint that mentions the type parameter itself
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.ISorted<>)])]
        internal sealed class Sorted<T> : Lib.ISorted<T> where T : Lib.EntityBase, Lib.IEntity, IComparable<T>, Lib.IKeyed<T>
        {
            public string Describe() => $"Sorted<{typeof(T).Name}>";
        }

        // Two hidden types, and a constraint from one to the other
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IBehavior<,>)])]
        internal sealed class Logging<TRequest, TResult>(Lib.ISorted<TRequest> sorted) : Lib.IBehavior<TRequest, TResult>
            where TRequest : Lib.EntityBase, Lib.IEntity, Lib.IRequest<TResult>, IComparable<TRequest>, Lib.IKeyed<TRequest>
            where TResult : class
        {
            public string Describe() => $"Logging<{typeof(TRequest).Name},{typeof(TResult).Name}>({sorted.Describe()})";
        }

        // Three hidden types. The pair has two of them: the accept entry of the three types gives them
        [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.ITriple<,,>)])]
        internal sealed class Triple<A, B, C>(Pair<B, C> pair) : Lib.ITriple<A, B, C> where C : struct
        {
            public string Describe() => $"Triple<{typeof(A).Name},{typeof(B).Name},{typeof(C).Name}>({pair.Describe()})";
        }

        [IocRegister(ServiceLifetime.Singleton)]
        internal sealed class Pair<A, B>
        {
            public string Describe() => $"Pair<{typeof(A).Name},{typeof(B).Name}>";
        }

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;

        public static class Runner
        {
            public static string Container()
            {
                using AppContainer container = new();
                return container.GetRequiredService<Lib.IDescribe>().Describe();
            }

            public static string Extension()
            {
                ServiceCollection services = new();
                services.AddApp();
                using ServiceProvider provider = services.BuildServiceProvider();
                return provider.GetRequiredService<Lib.IDescribe>().Describe();
            }
        }
        """;

    private const string Expected = "Repo<Order>|Sorted<Order>|Logging<Order,Receipt>(Sorted<Order>)|Triple<Order,Receipt,Line>(Pair<Receipt,Line>)|Repo<List`1>";

    private const string ModuleHint = "Lib.LibModule-IocModule.g.cs";

    private static readonly GeneratorRunOptions Options = new()
    {
        GlobalOptions = new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" },

        // The source uses the members that the generator generates
        AllowedInputErrors = new HashSet<string> { "CS9248", "CS1061", "CS1674", "CS1929", "CS8410" },
    };

    private static ReferencedAssembly Compile(string source)
        => SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(source, new GeneratorRunOptions { AssemblyName = "Lib" });

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Lib.LibModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        return ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!).Info!;
    }

    // The hidden types of an accept entry, and the constraints of each type parameter as the where clause has them
    private static string Describe(ModuleVisitor visitor)
    {
        ImmutableEquatableArray<string> names = visitor.TypeParameters.Select(static p => p.Name).ToImmutableEquatableArray();
        return $"{string.Join(", ", visitor.Types.Select(static t => t.SortName))} => {string.Join("; ", visitor.TypeParameters.Select(p => string.Join(", ", p.Constraints.Select(c => c.Type is { } type ? global::SourceGen.Ioc.Emit.TypeNames.Display(type, names) : c.Kind.ToString()))))}";
    }

    private static Assembly Load(AssemblyLoadContext context, params Compilation[] compilations)
    {
        Dictionary<string, Assembly> loaded = [];
        context.Resolving += (_, name) => name.Name is { } simple && loaded.TryGetValue(simple, out Assembly? found) ? found : null;
        Assembly last = null!;
        foreach(Compilation compilation in compilations)
        {
            using MemoryStream stream = new();
            if(!compilation.Emit(stream).Success)
            {
                throw new InvalidOperationException($"The assembly '{compilation.AssemblyName}' does not compile.");
            }

            stream.Position = 0;
            last = context.LoadFromStream(stream);
            loaded[compilation.AssemblyName!] = last;
        }

        return last;
    }

    [Test]
    public async Task Module_HiddenTypes_VisitorInterfacesHaveTheTypeConstraintsThatAnotherAssemblyCanWrite()
    {
        GeneratorTestResult result = Compile(Library).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();

        // The nearest accessible base class comes first, and replaces class. An interface that mentions a hidden type
        // of the accept entry points to its type parameter. IPrivate and PrivateBase are not accessible
        await Assert.That(Info(result).Visitors.Select(Describe)).IsEquivalentTo([
            "Lib.Callback => System.MulticastDelegate, System.ICloneable, System.Runtime.Serialization.ISerializable",
            "Lib.Level => Unmanaged, System.Enum, System.IComparable, System.IConvertible, System.IFormattable, System.ISpanFormattable",
            "Lib.Line => Unmanaged",
            "Lib.Order => New, Lib.EntityBase, Lib.IEntity, Lib.IKeyed<__T0>, System.IComparable<__T0>",
            "Lib.Receipt => Class, New",
            "Lib.Order, Lib.Receipt => New, Lib.EntityBase, Lib.IEntity, Lib.IKeyed<__T0>, Lib.IRequest<__T1>, System.IComparable<__T0>; Class, New",
            "Lib.Line, Lib.Order, Lib.Receipt => Unmanaged; New, Lib.EntityBase, Lib.IEntity, Lib.IKeyed<__T1>, Lib.IRequest<__T2>, System.IComparable<__T1>; Class, New",
        ]);
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(ModuleHint)!, [], "IVisitor_Order_", "Accept_Order_"));
    }

    [Test]
    public async Task CompositionRoot_ConstraintsThatTheVisitorInterfacesGive_NoDiagnosticsAndCompilable()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([App], Options with { References = [Compile(Library).Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource("App.AppContainer.g.cs")!, [], "Create_Logging_", "Create_Pair_"));
    }

    [Test]
    [Arguments("Container")]
    [Arguments("Extension")]
    public async Task CompositionRoot_ConstraintsThatTheVisitorInterfacesGive_CreatesTheClosedTypesAtRunTime(string output)
    {
        ReferencedAssembly lib = Compile(Library);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([App], Options with { References = [lib.Image] });
        AssemblyLoadContext context = new(nameof(CompositionRoot_ConstraintsThatTheVisitorInterfacesGive_CreatesTheClosedTypesAtRunTime) + output, isCollectible: true);
        try
        {
            Assembly app = Load(context, lib.Result.OutputCompilation, result.OutputCompilation);

            await Assert.That((string)app.GetType("App.Runner")!.GetMethod(output)!.Invoke(null, [])!).IsEqualTo(Expected);
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    public async Task Module_RequestedTypeWithAHiddenTypeThatGetsNoAcceptEntry_HasNoAcceptEntryForTheTypesTogether()
    {
        // Wrap<T> mentions a type parameter of the open registration, so it gets no accept entry. Hidden gets its own
        // accept entry, and the two types get none together
        GeneratorTestResult result = Compile(Usings + """
            namespace Lib;

            public interface IPair<A, B>;
            public interface IHandler<T>;
            internal sealed class Hidden;
            internal sealed class Wrap<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<>)])]
            internal sealed class Handler<T>(IPair<Hidden, Wrap<T>> pair) : IHandler<T>;

            [IocModule]
            public partial class LibModule;
            """).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(Info(result).Visitors.Select(Describe)).IsEquivalentTo(["Lib.Hidden => Class, New"]);
    }

    [Test]
    public async Task CompositionRoot_ConstraintsThatTheVisitorInterfacesGive_IsDeterministic()
        => await SourceGeneratorTestHelper.VerifyDeterministicAsync<IocSourceGenerator>([App], Options with { References = [Compile(Library).Image] });

    // The base class of Dog is a hidden type of the same accept entry: the constraint is the type parameter of Animal
    private const string Family = Usings + """
        [assembly: IocDiscover(typeof(Lib.IPair<Lib.Animal, Lib.Dog>))]

        namespace Lib;

        public interface IPair<A, B>;
        public interface ISelf<T> where T : class;
        internal class Animal;
        internal sealed class Dog : Animal, ISelf<Dog>;

        [IocModule]
        public partial class LibModule;
        """;

    [Test]
    public async Task Module_BaseClassIsAHiddenTypeOfTheSameAcceptEntry_KeepsTheClassConstraint()
    {
        // A constraint that is a type parameter does not make the type parameter a reference type for the compiler
        GeneratorTestResult result = Compile(Family).Result;

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(Info(result).Visitors.Select(Describe)).Contains("Lib.Animal, Lib.Dog => Class, New; Class, New, __T0, Lib.ISelf<__T1>");
    }

    [Test]
    public async Task CompositionRoot_ClassConstraintOnATypeWhoseBaseClassIsAHiddenTypeOfTheSameAcceptEntry_Closes()
    {
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n", Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IPair<,>)])]
            internal sealed class Pair<A, B> : Lib.IPair<A, B> where A : class where B : class, A, Lib.ISelf<B>;

            [IocContainer(IntegrateServiceProvider = false)]
            public partial class AppContainer;
            """],
            Options with { References = [Compile(Family).Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).Contains("new global::App.Pair<__T0, __T1>()");
    }

    // A hidden type that implements an interface of an assembly that the composition root does not reference
    private static ReferencedAssembly VendorLibrary()
    {
        ReferencedAssembly vendor = SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>("namespace Vendor; public interface IThing;", new GeneratorRunOptions { AssemblyName = "Vendor" });
        return SourceGeneratorTestHelper.CompileReference<IocSourceGenerator>(
            Usings + """
            [assembly: IocDiscover(typeof(Lib.IRepo<Lib.Order>))]

            namespace Lib;

            public interface IRepo<T>;
            internal sealed class Order : Vendor.IThing;

            [IocModule]
            public partial class LibModule;
            """,
            new GeneratorRunOptions { AssemblyName = "Lib", References = [vendor.Image] });
    }

    private const string VendorContainer = Usings + """
        namespace App;

        [IocContainer(IntegrateServiceProvider = false)]
        public partial class AppContainer;
        """;

    [Test]
    public async Task Import_ConstraintOfAnAcceptEntryFromAnAssemblyThatIsNotReferenced_IsNotAnImportProblem()
    {
        // The composition root does not close through the accept entry, so it does not need the type of the constraint
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n", VendorContainer],
            Options with { References = [VendorLibrary().Image] });

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
    }

    [Test]
    public async Task SGIOC405_ConstraintOfTheAcceptEntryFromAnAssemblyThatIsNotReferenced_Reported()
    {
        // The composition root cannot implement the visitor interface without the type of its constraint
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(
            ["[assembly: SourceGen.Ioc.IocImportModule(typeof(Lib.LibModule))]\n", VendorContainer, Usings + """
            namespace App;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(Lib.IRepo<>)])]
            internal sealed class Repo<T> : Lib.IRepo<T>;
            """],
            Options with { References = [VendorLibrary().Image] });

        await Assert.That(result.ReportedDiagnostics.Select(static d => d.Id)).IsEquivalentTo(["SGIOC405"]);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("'App.Repo<>' must be closed with 'Lib.Order', which is not accessible from this assembly: the accept entry of 'Lib.Order' needs 'Vendor.IThing' from assembly 'Vendor', which is not referenced");
        await Assert.That(result.GetGeneratedSource("App.AppContainer.g.cs")).IsNull();
    }
}
