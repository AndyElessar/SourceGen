using Microsoft.CodeAnalysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Generator;

/// <summary>
/// The module output of generic decorators and of decorators on open registrations: the decorators of the declaration
/// in the module info, the chains of each service type pattern, the generic decorator entries, the type entries that
/// belong to a decorator, and SGIOC106 for a decorator (Module.Output.spec, "Decorator entry", "Type entry and wrapper
/// entry", "Checks on the module side"; Module.Json.spec, "Decorators", "Type entries").
/// </summary>
public class ModuleGenericDecoratorTests
{
    private const string Source = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using SourceGen.Ioc;

        namespace Mod
        {
            [IocModule]
            public partial class ModModule;

            public interface ILog;
            public interface IHandler<T>;
            public interface IRepo<T>;
            internal interface IAudit<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(ILog)])]
            public sealed class Log : ILog;

            // A concrete registration with a generic decorator: one chain for each service type
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IHandler<int>), typeof(IHandler<string>)], Decorators = [typeof(Logging<>)])]
            public sealed class Handler : IHandler<int>, IHandler<string>;

            // An open registration with an open generic decorator, a closed decorator, and a decorator with a constraint
            [IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "open", Decorators = [typeof(Logging<>), typeof(IntOnly), typeof(Structs<>)])]
            public sealed class OpenHandler<T> : IHandler<T>;

            public sealed class Logging<Q>(IHandler<Q> inner, ILog log, [ServiceKey] string? key = null) : IHandler<Q>;

            public sealed class IntOnly(IHandler<int> inner) : IHandler<int>;

            // The type of value is a type parameter of the decorator: an ordinary dependency
            public sealed class Structs<Q>(IHandler<Q> inner, Q value) : IHandler<Q> where Q : struct;

            // Two parameters that can be the same service type pattern, never with the same substitution
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Both)])]
            public sealed class Repo<T> : IRepo<T>;

            public sealed class Both(IRepo<int> first, IRepo<string> second) : IRepo<int>, IRepo<string>;

            // An internal generic decorator on two definitions, with dependencies of an internal type that mentions its
            // type parameter. The same type as a service type of an open registration has its own entry
            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<int>)], Key = "int", Decorators = [typeof(Audited<>)])]
            public sealed class IntRepo : IRepo<int>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Key = "audited", Decorators = [typeof(Audited<>)])]
            public sealed class AuditedRepo<T> : IRepo<T>;

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAudit<>)])]
            internal sealed class Audit<T> : IAudit<T>;

            internal sealed class Audited<Q>(IRepo<Q> inner, IAudit<Q> audit, Lazy<IAudit<Q>> lazy) : IRepo<Q> where Q : notnull
            {
                [IocInject] public Task InitAsync() => Task.CompletedTask;
            }
        }
        """;

    private const string HintName = "Mod.ModModule-IocModule.g.cs";

    private static GeneratorTestResult Run(string source = Source) => SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>([source]);

    private static ModuleInfo Info(GeneratorTestResult result)
    {
        INamedTypeSymbol type = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule__IocModuleInfo")!;
        AttributeData attribute = type.GetAttributes().Single(static a => a.AttributeClass?.Name == "IocModuleInfoAttribute");
        ModuleInfoReadResult read = ModuleInfoReader.Read((string)attribute.ConstructorArguments[0].Value!);
        return read.Info ?? throw new InvalidOperationException(read.Error);
    }

    private static ModuleDefinition Definition(ModuleInfo info, string name)
        => info.Definitions.Single(d => ((NamedTypeRef)d.Id.Type).MetadataName == name);

    private static string Chains(ModuleDecorator decorator) => string.Join(",", decorator.Chains.Select(static c => $"{c.Service}:{c.Inner}"));

    [Test]
    public async Task Module_GenericDecorators_GenerateGenericDecoratorEntries()
    {
        GeneratorTestResult result = Run();

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Verify(SnapshotHelper.MembersByPrefix(result.GetGeneratedSource(HintName)!, [], "Decorate_", "Type_", "Wrap_"));
    }

    [Test]
    public async Task Module_GenericDecorators_ModuleInfoHasTheDecoratorsOfTheDeclaration()
    {
        ModuleInfo info = Info(Run());

        await Assert.That(string.Join(",", info.Definitions.Select(static d => ((NamedTypeRef)d.Id.Type).MetadataName)))
            .IsEqualTo("Mod.Audit`1,Mod.AuditedRepo`1,Mod.Handler,Mod.IntRepo,Mod.Log,Mod.OpenHandler`1,Mod.Repo`1");

        // A generic decorator on a concrete registration: the unbound generic, its type parameters, and its dependencies
        // with its own type parameters. It can be the inner parameter of each service type
        ModuleDecorator logging = Definition(info, "Mod.Handler").Decorators.Single();
        await Assert.That(logging.Type is NamedTypeRef { MetadataName: "Mod.Logging`1", Arguments: null }).IsTrue();
        await Assert.That(logging.TypeParameters!.Single() is { Name: "Q", Constraints.Length: 0 }).IsTrue();
        await Assert.That(string.Join(",", logging.Dependencies.Select(static d => $"{d.Type.SortName}:{d.Optional}:{d.ServiceKey}")))
            .IsEqualTo("Mod.IHandler`1<!0>:False:False,Mod.ILog:False:False,System.String:True:True");
        await Assert.That(Chains(logging)).IsEqualTo("0:0,1:0");

        // On an open registration: the open generic decorator, the closed decorator, and the one with a constraint
        ModuleDefinition open = Definition(info, "Mod.OpenHandler`1");
        await Assert.That(open.Decorators.Select(static d => ((NamedTypeRef)d.Type).MetadataName)).IsEquivalentTo(["Mod.Logging`1", "Mod.IntOnly", "Mod.Structs`1"]);
        await Assert.That(open.Decorators.Select(Chains)).IsEquivalentTo(["0:0", "0:0", "0:0"]);
        await Assert.That(open.Decorators[0].Entry).IsEqualTo(logging.Entry);
        await Assert.That(open.Decorators[1].TypeParameters).IsNull();
        ModuleDecorator structs = open.Decorators[2];
        await Assert.That(structs.TypeParameters!.Single().Constraints.Single().Kind).IsEqualTo(ConstraintKind.Struct);
        await Assert.That(string.Join(",", structs.Dependencies.Select(static d => d.Type.SortName))).IsEqualTo("Mod.IHandler`1<!0>,!0");

        // One service type pattern has two parameters that can be the inner parameter
        await Assert.That(Chains(Definition(info, "Mod.Repo`1").Decorators.Single())).IsEqualTo("0:0,0:1");

        // An asynchronous generic decorator
        ModuleDecorator audited = Definition(info, "Mod.IntRepo").Decorators.Single();
        await Assert.That(audited.Async).IsTrue();
        await Assert.That(audited.TypeParameters!.Single().Constraints.Single().Kind).IsEqualTo(ConstraintKind.NotNull);
        await Assert.That(Definition(info, "Mod.AuditedRepo`1").Decorators.Single().Entry).IsEqualTo(audited.Entry);
    }

    [Test]
    public async Task Module_GenericDecorators_TypeEntriesOfTheirDependenciesBelongToTheDecorator()
    {
        GeneratorTestResult result = Run();
        ModuleInfo info = Info(result);
        string Owner(ModuleTypeEntry t) => t.Definition is { } d
            ? $"{((NamedTypeRef)info.Definitions[d].Id.Type).MetadataName}{(t.Decorator is { } x ? $"/{((NamedTypeRef)info.Definitions[d].Decorators[x].Type).MetadataName}" : string.Empty)}"
            : "-";
        string[] types = [.. info.Types.Select(t => $"{t.Type.SortName}@{Owner(t)}{(t.Wrap is null ? string.Empty : " +wrap")}")];

        // The decorator is on two definitions: its entries point to the first one in the definitions
        await Assert.That(types).Contains("Mod.IAudit`1<!0>@Mod.AuditedRepo`1/Mod.Audited`1");
        await Assert.That(types).Contains("System.Lazy`1<Mod.IAudit`1<!0>>@Mod.AuditedRepo`1/Mod.Audited`1 +wrap");

        // The same type as a service type of an open registration belongs to that registration
        await Assert.That(types).Contains("Mod.IAudit`1<!0>@Mod.Audit`1");
        await Assert.That(types.Count(static t => t.StartsWith("Mod.IAudit`1<!0>@", StringComparison.Ordinal))).IsEqualTo(2);
        await Assert.That(info.Types.Select(static t => t.Entry).Distinct().Count()).IsEqualTo(info.Types.Length);

        // Each type entry of a decorator is a generic method with the type parameters of the decorator
        INamedTypeSymbol entries = result.OutputCompilation.GetTypeByMetadataName("Mod.ModModule+__IocModule")!;
        foreach(ModuleTypeEntry entry in info.Types.Where(static t => t.Decorator is not null))
        {
            IMethodSymbol method = entries.GetMembers(entry.Entry).OfType<IMethodSymbol>().Single();
            await Assert.That(method.Arity).IsEqualTo(1);
            await Assert.That(method.TypeParameters.Single().HasNotNullConstraint).IsTrue();
        }

        // Each decorator type has one decorator entry
        await Assert.That(entries.GetMembers().Count(static m => m.Name.StartsWith("Decorate_", StringComparison.Ordinal))).IsEqualTo(5);
        IMethodSymbol decorate = entries.GetMembers(Definition(info, "Mod.IntRepo").Decorators.Single().Entry).OfType<IMethodSymbol>().Single();
        await Assert.That(decorate.Arity).IsEqualTo(1);
    }

    [Test]
    public async Task Module_AsynchronousDecoratorOnAnInaccessibleOpenRegistration_TaskTypeEntriesBelongToTheDefinition()
    {
        // The decorator makes each closed definition asynchronous, so the composition root needs the Task<S> types. An
        // inner parameter with InheritKey has the key of the definition: on another chain it is an ordinary dependency
        GeneratorTestResult result = Run("""
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using SourceGen.Ioc;

            namespace Mod
            {
                [IocModule]
                public partial class ModModule;

                internal interface IStore<T>;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)], Key = "k", Decorators = [typeof(AsyncStore<>)])]
                internal sealed class Store<T> : IStore<T>;

                internal sealed class AsyncStore<Q>([IocInject(LookupMode = ServiceKeyLookupMode.InheritKey)] IStore<Q> inner) : IStore<Q>
                {
                    [IocInject] public Task InitAsync() => Task.CompletedTask;
                }
            }
            """);
        ModuleInfo info = Info(result);
        string[] types = [.. info.Types.Select(static t => $"{t.Type.SortName}@{t.Definition?.ToString() ?? "-"}/{t.Decorator?.ToString() ?? "-"}")];

        await Assert.That(result.ReportedDiagnostics).IsEmpty();
        await result.VerifyCompilableAsync();
        await Assert.That(types).Contains("System.Threading.Tasks.Task`1<Mod.IStore`1<!0>>@0/-");
        await Assert.That(types).Contains("SourceGen.Ioc.IocTask`1<Mod.IStore`1<!0>>@0/-");
        await Assert.That(types).Contains("System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task`1<Mod.IStore`1<!0>>>@0/-");
        await Assert.That(info.Definitions.Single().Decorators.Single().Dependencies.Single().Key!.Text).IsEqualTo("k");
    }

    [Test]
    public async Task Module_SameGenericDecorators_GiveTheSameOutput()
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

            [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<int>)])]
            public sealed class Plain : IGuarded<int>;

        """;

    [Test]
    [Arguments("[typeof(IGuarded<>)]", "Guarded<T> : IGuarded<T>")]
    [Arguments("[typeof(IGuarded<string>)]", "Guarded : IGuarded<string>")]
    public async Task SGIOC106_ConstraintOfAGenericDecoratorIsInaccessible_ReportedAndNoModuleOutput(string serviceTypes, string declaration)
    {
        // On an open registration, and on a concrete registration
        (IReadOnlyList<string> parsed, IReadOnlyList<ExpectedDiagnostic> expected) = DiagnosticMarkup.Parse(Guarded + $$"""
                [IocModule]
                public partial class ModModule;

                [{|SGIOC106:IocRegister(ServiceLifetime.Singleton, ServiceTypes = {{serviceTypes}}, Decorators = [typeof(Guard<>)])|}]
                public sealed class {{declaration}};

                internal sealed class Guard<Q>(IGuarded<Q> inner) : IGuarded<Q> where Q : IInternal;
            }
            """);
        GeneratorTestResult result = SourceGeneratorTestHelper.RunGenerator<IocSourceGenerator>(parsed);

        await result.VerifyDiagnosticsAsync(expected);
        await Assert.That(result.ReportedDiagnostics.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo("Constraint 'Mod.IInternal' of 'Mod.Guard<>' is not accessible from other assemblies");
        await Assert.That(result.GetGeneratedSource(HintName)).IsNull();
    }

    [Test]
    public async Task SGIOC106_AccessibleConstraintOfADecoratorOrNoModule_NotReported()
    {
        // An accessible constraint in a module, and an inaccessible constraint in an assembly that is not a module
        GeneratorTestResult module = Run(Guarded + """
                [IocModule]
                public partial class ModModule;

                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<>)], Decorators = [typeof(Guard<>)])]
                public sealed class Guarded<T> : IGuarded<T>;

                public sealed class Guard<Q>(IGuarded<Q> inner) : IGuarded<Q> where Q : IRule;
            }
            """);
        GeneratorTestResult plain = Run(Guarded + """
                [IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGuarded<>)], Decorators = [typeof(Guard<>)])]
                public sealed class Guarded<T> : IGuarded<T>;

                internal sealed class Guard<Q>(IGuarded<Q> inner) : IGuarded<Q> where Q : IInternal;
            }
            """);

        await Assert.That(module.ReportedDiagnostics).IsEmpty();
        await module.VerifyCompilableAsync();
        await Assert.That(Info(module).Definitions.Length).IsEqualTo(2);
        await Assert.That(plain.ReportedDiagnostics).IsEmpty();
    }
}
