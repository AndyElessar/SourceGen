using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Test.Model;

/// <summary>
/// The dependency sites of a closed definition and of a decorator: a copy with other parameters, members, or
/// decorators has its own list.
/// </summary>
public class RegistrationTests
{
    private static readonly NamedTypeRef Clock = new("App", "App.IClock", null, true);
    private static readonly NamedTypeRef Log = new("App", "App.ILog", null, true);
    private static readonly NamedTypeRef Service = new("App", "App.Service", null, true);
    private static readonly NamedTypeRef Logging = new("App", "App.Logging", null, true);

    private static Dependency Site(TypeRef type, string name) => new(type, name, false);

    private static string Names(IEnumerable<Dependency> dependencies) => string.Join(",", dependencies.Select(static d => d.Name));

    private static InjectedMember Member(TypeRef type, string name) => new(MemberKind.Assignment, name, [Site(type, name)], 0, 0);

    private static ClosedDefinition Definition() => new(DefinitionSource.Of(Service), Service, null, Lifetime.Singleton, [Service], new SourceCreation([Site(Clock, "clock")], []), Disposal.None, []);

    [Test]
    public async Task ClosedDefinition_WithOtherParametersMembersOrDecorators_HasTheDependenciesOfTheCopy()
    {
        ClosedDefinition original = Definition();
        Decorator decorator = new(Logging, new SourceCreation([Site(Log, "log")], []), Disposal.None);

        ClosedDefinition parameters = original with { Creation = ((SourceCreation)original.Creation) with { ConstructorParameters = [Site(Log, "log")] } };
        ClosedDefinition members = original with { Creation = ((SourceCreation)original.Creation) with { Members = [Member(Log, "Log")] } };
        ClosedDefinition decorators = original with { Decorators = [decorator] };
        ClosedDefinition all = original with { Creation = new SourceCreation([], [Member(Log, "Log")]), Decorators = [decorator] };

        await Assert.That(Names(original.Dependencies)).IsEqualTo("clock");
        await Assert.That(Names(parameters.Dependencies)).IsEqualTo("log");
        await Assert.That(Names(members.Dependencies)).IsEqualTo("clock,Log");
        await Assert.That(Names(decorators.Dependencies)).IsEqualTo("clock,log");
        await Assert.That(Names(all.Dependencies)).IsEqualTo("Log,log");
        await Assert.That(decorators.DecoratorOffset(0)).IsEqualTo(1);
    }

    [Test]
    public async Task ClosedDefinition_CopyWithTheSameValues_IsEqualToTheOriginal()
    {
        ClosedDefinition original = Definition();

        ClosedDefinition copy = original with { Creation = ((SourceCreation)original.Creation) with { ConstructorParameters = [Site(Clock, "clock")] } };
        ClosedDefinition other = original with { Lifetime = Lifetime.Scoped };

        await Assert.That(copy).IsEqualTo(original);
        await Assert.That(copy.GetHashCode()).IsEqualTo(original.GetHashCode());
        await Assert.That(other).IsNotEqualTo(original);
        await Assert.That(other.Dependencies).IsEqualTo(original.Dependencies);
    }

    [Test]
    public async Task Decorator_WithOtherParametersOrMembers_HasTheDependenciesOfTheCopy()
    {
        Decorator original = new(Logging, new SourceCreation([Site(Log, "log")], []), Disposal.None);

        Decorator parameters = original with { Creation = ((SourceCreation)original.Creation) with { ConstructorParameters = [Site(Clock, "clock")] } };
        Decorator members = original with { Creation = ((SourceCreation)original.Creation) with { Members = [Member(Clock, "Clock")] } };

        await Assert.That(Names(parameters.Dependencies)).IsEqualTo("clock");
        await Assert.That(Names(members.Dependencies)).IsEqualTo("log,Clock");
        Decorator copy = original with { Creation = ((SourceCreation)original.Creation) with { ConstructorParameters = [Site(Log, "log")] } };
        await Assert.That(copy).IsEqualTo(original);
        await Assert.That(copy.GetHashCode()).IsEqualTo(original.GetHashCode());
        await Assert.That(original with { Disposal = Disposal.Sync }).IsNotEqualTo(original);
    }
}
