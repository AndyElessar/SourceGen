using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Modules;

/// <summary>The reader of the module info (Module.Json.spec, "Read rules").</summary>
public class ModuleInfoReaderTests
{
    private const string Repo = """{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"Create_Repo"}""";

    private static string Definition(string definition) => ModuleInfoSamples.WithDefinition(definition);

    // A definition with one service type and a decorator with one dependency: the base of the index checks
    private static string Decorated(string chains = """[{"service":0,"inner":0}]""", string types = "[]")
        => """{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","serviceTypes":[{"definition":"Mod.IRepo","assembly":"Mod"}],"entry":"Create_Repo","decorators":[{"type":{"definition":"Mod.Logging","assembly":"Mod"},"entry":"Decorate_Logging","dependencies":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"name":"inner"}],"chains":""" + chains + """}]}],"types":""" + types + "}";

    private static string Generic(string rest) => Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo`1","assembly":"Mod"},"lifetime":"Singleton","entry":"E",""" + rest + "}");

    public static IEnumerable<Func<(string Json, string Reason)>> FormatErrors()
    {
        // The JSON cannot be parsed
        yield return () => ("", "not valid");
        yield return () => ("""{"version":1""", "not valid");
        yield return () => ("""{"version":1}x""", "not valid");
        yield return () => ("""{"version":1,}""", "not valid");
        yield return () => ("""{"version":01}""", "not valid");
        yield return () => ("""{"version":1,"x":"a\qb"}""", "not valid");
        yield return () => ("{\"version\":1,\"x\":\"a" + (char)10 + "b\"}", "not valid");
        yield return () => ("""{"version":1,"x":tru}""", "not valid");
        yield return () => ("""[{"version":1}]""", "the root is not an object");

        // The accept entries
        yield return () => ("""{"version":1,"visitors":[{"types":[],"interface":"I","entry":"A","typeParameters":[]}]}""", "'visitors[0].types' is an empty array");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"I","entry":"A"}]}""", "'visitors[0].typeParameters' is missing");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"I","entry":"A","typeParameters":[{"name":"__T0","constraints":[]},{"name":"__T1","constraints":[]}]}]}""", "'visitors[0].typeParameters' does not have one item for each item of 'types'");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"parameter":0}],"interface":"I","entry":"A","typeParameters":[{"name":"__T0","constraints":[]}]}]}""", "'visitors[0].types[0].parameter' is out of range");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"entry":"A","typeParameters":[{"name":"__T0","constraints":[]}]}]}""", "'visitors[0].interface' is missing");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"I","typeParameters":[{"name":"__T0","constraints":[]}]}]}""", "'visitors[0].entry' is missing");
        yield return () => ("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"I","entry":"A","typeParameters":[{"name":"__T0","constraints":["sealed"]}]}]}""", "has the unknown value 'sealed'");

        // The version
        yield return () => ("""{}""", "'version' is missing");
        yield return () => ("""{"a":[1,],"version":1}""", "not valid");
        yield return () => ("""{"version":"1"}""", "'version' is not an integer");
        yield return () => ("""{"version":1.0}""", "'version' is not an integer");
        yield return () => ("""{"version":1e0}""", "'version' is not an integer");
        yield return () => ("""{"version":2147483648}""", "'version' is not an integer");
        yield return () => ("""{"version":1,"version":1}""", "'version' appears more than once");

        // A property appears two times, also inside a property that the reader does not know
        yield return () => (Definition("""{"kind":"implementation","kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"Create_Repo"}"""), "'definitions[0].kind' appears more than once");
        yield return () => ("""{"version":1,"x":{"a":1,"a":2}}""", "'x.a' appears more than once");

        // A required property is missing, or a value has the wrong JSON type
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"entry":"Create_Repo"}"""), "'definitions[0].lifetime' is missing");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton"}"""), "'definitions[0].entry' is missing");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":1}"""), "'definitions[0].entry' is not a string");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E","async":"true"}"""), "'definitions[0].async' is not a boolean");
        yield return () => ("""{"version":1,"definitions":{}}""", "'definitions' is not an array");
        yield return () => ("""{"version":1,"definitions":[1]}""", "'definitions[0]' is not an object");
        yield return () => ("""{"version":1,"imports":[{"array":{"definition":"Mod.M","assembly":"Mod"},"rank":1.5}]}""", "'imports[0].rank' is not an integer");
        yield return () => ("""{"version":1,"imports":[{"definition":"Mod.Module"}]}""", "'imports[0].assembly' is missing");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E","dependencies":[{"type":{"definition":"Mod.IClock","assembly":"Mod"}}]}"""), "'definitions[0].dependencies[0].name' is missing");
        yield return () => (Decorated("""[{"service":0}]"""), "'definitions[0].decorators[0].chains[0].inner' is missing");

        // An unknown enumeration string, case-sensitive
        yield return () => (Definition("""{"kind":"Implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E"}"""), "'definitions[0].kind' has the unknown value 'Implementation'");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"singleton","entry":"E"}"""), "'definitions[0].lifetime' has the unknown value 'singleton'");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E","disposable":"maybe"}"""), "'definitions[0].disposable' has the unknown value 'maybe'");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"mode":"all"}]}""", "'demands[0].mode' has the unknown value 'all'");
        yield return () => (Generic(""" "typeParameters":[{"name":"T","constraints":["Class"]}]"""), "'definitions[0].typeParameters[0].constraints[0]' has the unknown value 'Class'");
        yield return () => (Generic(""" "typeParameters":[{"name":"T","constraints":[],"dynamicallyAccessedMembers":"All"}]"""), "'definitions[0].typeParameters[0].dynamicallyAccessedMembers' is not an integer");
        yield return () => (Generic(""" "typeParameters":[{"name":"T","constraints":[],"dynamicallyAccessedMembers":1.5}]"""), "'definitions[0].typeParameters[0].dynamicallyAccessedMembers' is not an integer");
        yield return () => (Definition("""{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","parameters":[{"definition":"Mod.IClock","assembly":"Mod"}],"refKinds":["ref readonly"]},"lifetime":"Singleton","instanceType":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].id.refKinds[0]' has the unknown value 'ref readonly'");

        // An explicit null, other than for a key
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E","tags":null}"""), "'definitions[0].tags' is null");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"E","tags":[null]}"""), "'definitions[0].tags[0]' is null");

        // An index is out of range
        yield return () => (Decorated("""[{"service":1,"inner":0}]"""), "'definitions[0].decorators[0].chains[0].service' is out of range");
        yield return () => (Decorated("""[{"service":0,"inner":1}]"""), "'definitions[0].decorators[0].chains[0].inner' is out of range");
        yield return () => (Decorated("""[{"service":-1,"inner":0}]"""), "'definitions[0].decorators[0].chains[0].service' is out of range");
        yield return () => (Decorated(types: """[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"T","definition":1}]"""), "'types[0].definition' is out of range");
        yield return () => (Decorated(types: """[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"T","definition":0,"decorator":1}]"""), "'types[0].decorator' is out of range");
        yield return () => (Generic(""" "serviceTypes":[{"definition":"Mod.IRepo`1","assembly":"Mod","arguments":[{"parameter":1}]}],"typeParameters":[{"name":"T","constraints":[]}]"""), "'definitions[0].serviceTypes[0].arguments[0].parameter' is out of range");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","serviceTypes":[{"parameter":0}],"entry":"E"}"""), "'definitions[0].serviceTypes[0].parameter' is out of range");
        yield return () => ("""{"version":1,"imports":[{"parameter":0}]}""", "'imports[0].parameter' is out of range");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo`1","assembly":"Mod","arguments":[{"parameter":0}]}}]}""", "'demands[0].type.arguments[0].parameter' is out of range");
        yield return () => (Generic(""" "key":{"kind":"value","type":{"parameter":0},"value":"a"},"typeParameters":[{"name":"T","constraints":[]}]"""), "'definitions[0].key.type.parameter' is out of range");
        yield return () => (Generic(""" "typeParameters":[{"name":"T","constraints":[{"parameter":1}]}]"""), "'definitions[0].typeParameters[0].constraints[0].parameter' is out of range");
        yield return () => (Definition("""{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","arity":1,"parameters":[{"parameter":1}]},"lifetime":"Singleton","instanceType":{"parameter":0},"typeParameters":[{"name":"T","constraints":[]},{"name":"U","constraints":[]}],"entry":"E"}"""), "'definitions[0].id.parameters[0].parameter' is out of range");

        // A combination of properties that is not valid
        yield return () => ("""{"version":1,"imports":[{"definition":"Mod.M","assembly":"Mod","parameter":0}]}""", "'imports[0]' is not exactly one form of a type reference");
        yield return () => ("""{"version":1,"imports":[{"assembly":"Mod"}]}""", "'imports[0]' is not exactly one form of a type reference");
        yield return () => ("""{"version":1,"imports":[{"definition":"Mod.M`1","assembly":"Mod","arguments":[]}]}""", "'imports[0].arguments' is an empty array");
        yield return () => ("""{"version":1,"imports":[{"array":{"definition":"Mod.M","assembly":"Mod"},"rank":0}]}""", "'imports[0].rank' is out of range");
        yield return () => (Generic(""" "serviceTypes":[{"parameter":-1}],"typeParameters":[{"name":"T","constraints":[]}]"""), "'definitions[0].serviceTypes[0].parameter' is out of range");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"mode":"key"}]}""", "'demands[0].key' is missing");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"key":{"kind":"value","type":{"definition":"System.String","assembly":"System.Runtime"},"value":"a"}}]}""", "'demands[0].key' cannot appear when 'mode' is not \"key\"");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"mode":"key","key":{"kind":"value","type":{"definition":"System.String","assembly":"System.Runtime"},"value":"a","member":"M"}}]}""", "'demands[0].key.member' cannot appear in a value key");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"mode":"key","key":{"kind":"symbol","type":{"definition":"Mod.Keys","assembly":"Mod"},"member":"M","valueType":{"definition":"System.String","assembly":"System.Runtime"},"value":"a"}}]}""", "'demands[0].key.value' cannot appear in a symbol key");
        yield return () => ("""{"version":1,"demands":[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"mode":"key","key":{"kind":"value","type":{"definition":"System.Int32","assembly":"System.Runtime"},"value":1}}]}""", "'demands[0].key.value' is not a string");
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","instanceType":{"definition":"Mod.Repo","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].instanceType' cannot appear for an implementation");
        yield return () => (Definition("""{"kind":"instance","id":{"type":{"definition":"Mod.Clocks","assembly":"Mod"},"member":"Utc"},"lifetime":"Singleton","entry":"E"}"""), "'definitions[0].instanceType' is missing");
        yield return () => (Definition("""{"kind":"implementation","id":{"array":{"definition":"Mod.Repo","assembly":"Mod"}},"lifetime":"Singleton","entry":"E"}"""), "'definitions[0].id' is not a named type");
        yield return () => (Definition("""{"kind":"instance","id":{"type":{"definition":"Mod.Clocks","assembly":"Mod"},"member":"Utc","parameters":[]},"lifetime":"Singleton","instanceType":{"definition":"Mod.IClock","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].id.parameters' cannot appear for an instance");
        yield return () => (Definition("""{"kind":"instance","id":{"type":{"definition":"Mod.Clocks","assembly":"Mod"},"member":"Utc","arguments":[{"definition":"Mod.A","assembly":"Mod"}]},"lifetime":"Singleton","instanceType":{"definition":"Mod.IClock","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].id.arguments' cannot appear for an instance");
        yield return () => (Definition("""{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","parameters":[{"definition":"Mod.IClock","assembly":"Mod"}],"refKinds":["in","none"]},"lifetime":"Singleton","instanceType":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].id.refKinds' does not have one value for each parameter");
        yield return () => (Decorated(types: """[{"type":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"T","decorator":0}]"""), "'types[0].decorator' cannot appear without 'definition'");
        yield return () => (Definition("""{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","arity":-1},"lifetime":"Singleton","instanceType":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"E"}"""), "'definitions[0].id.arity' is out of range");

        // The type parameters of a decorator, and of the owner of a type entry
        yield return () => (Definition("""{"kind":"implementation","id":{"definition":"Mod.Repo`2","assembly":"Mod"},"lifetime":"Singleton","serviceTypes":[{"definition":"Mod.IRepo`1","assembly":"Mod","arguments":[{"parameter":0}]}],"typeParameters":[{"name":"T","constraints":[]},{"name":"U","constraints":[]}],"entry":"E","decorators":[{"type":{"definition":"Mod.Logging`1","assembly":"Mod"},"typeParameters":[{"name":"Q","constraints":[]}],"entry":"D","dependencies":[{"type":{"parameter":1},"name":"value"}],"chains":[]}]}"""), "'definitions[0].decorators[0].dependencies[0].type.parameter' is out of range");
        yield return () => ("""{"version":1,"definitions":[""" + """{"kind":"implementation","id":{"definition":"Mod.Repo`2","assembly":"Mod"},"lifetime":"Singleton","serviceTypes":[{"definition":"Mod.IRepo`1","assembly":"Mod","arguments":[{"parameter":0}]}],"typeParameters":[{"name":"T","constraints":[]},{"name":"U","constraints":[]}],"entry":"E","decorators":[{"type":{"definition":"Mod.Logging`1","assembly":"Mod"},"typeParameters":[{"name":"Q","constraints":[]}],"entry":"D","dependencies":[],"chains":[]}]}""" + """],"types":[{"type":{"parameter":1},"entry":"T","definition":0,"decorator":0}]}""", "'types[0].type.parameter' is out of range");
        yield return () => ("""{"version":1,"definitions":[""" + """{"kind":"implementation","id":{"definition":"Mod.Repo`2","assembly":"Mod"},"lifetime":"Singleton","serviceTypes":[{"definition":"Mod.IRepo`1","assembly":"Mod","arguments":[{"parameter":0}]}],"typeParameters":[{"name":"T","constraints":[]},{"name":"U","constraints":[]}],"entry":"E","decorators":[]}""" + """],"types":[{"type":{"parameter":2},"entry":"T","definition":0}]}""", "'types[0].type.parameter' is out of range");
        yield return () => ("""{"version":1,"types":[{"type":{"parameter":0},"entry":"T"}]}""", "'types[0].type.parameter' is out of range");
    }

    [Test]
    [MethodDataSource(nameof(FormatErrors))]
    public async Task Read_FormatError_ReportsTheReason(string json, string reason)
    {
        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.FormatError);
        await Assert.That(result.Info).IsNull();
        await Assert.That(result.Error).Contains(reason);
    }

    [Test]
    [Arguments("""{"version":2}""", 2)]
    [Arguments("""{"version":-1}""", -1)]
    [Arguments("""{"version":0,"definitions":[1,"x"}""", 0)]
    [Arguments("""{"version":2,"version":1}""", 2)]
    [Arguments("""{"imports":[],"version":7,"imports":[]}""", 7)]
    public async Task Read_UnknownVersion_StopsAtTheVersion(string json, int version)
    {
        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.UnknownVersion);
        await Assert.That(result.Version).IsEqualTo(version);
        await Assert.That(result.Info).IsNull();
    }

    [Test]
    public async Task Read_AllFeaturesExample_Succeeds()
    {
        ModuleInfoReadResult result = ModuleInfoReader.Read(ModuleInfoSamples.AllFeatures);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(result.Version).IsEqualTo(1);
        ModuleInfo info = result.Info!;
        await Assert.That(info.Imports.Length).IsEqualTo(1);
        await Assert.That(info.Definitions.Length).IsEqualTo(4);
        await Assert.That(info.Definitions[1].Decorators[1].Chains[0]).IsEqualTo(new ModuleChain(0, 1));
        await Assert.That(info.Definitions[2].Async).IsTrue();
        await Assert.That(info.Definitions[2].Disposable).IsEqualTo(ModuleDisposal.Runtime);
        await Assert.That(info.Types[1].Wrap).IsEqualTo("Wrap_IEnumerable_Handler");
    }

    [Test]
    public async Task Read_WrittenModel_GivesAnEqualModel()
    {
        ModuleInfo info = ModuleInfoReader.Read(ModuleInfoSamples.AllFeatures).Info!;

        ModuleInfoReadResult again = ModuleInfoReader.Read(ModuleInfoWriter.Write(info));

        await Assert.That(again.Info).IsEqualTo(info);
    }

    [Test]
    public async Task Read_AcceptEntries_GivesTheHiddenTypeAndTheConstraints()
    {
        const string Json = """{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"IVisitor_Order","entry":"Accept_Order","typeParameters":[{"name":"__T0","constraints":["class","new"]}]}]}""";

        ModuleInfoReadResult result = ModuleInfoReader.Read(Json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        ModuleVisitor visitor = result.Info!.Visitors.Single();
        await Assert.That(visitor.Types.Single()).IsEqualTo(new NamedTypeRef("Mod", "Mod.Order", null, IsAccessible: false));
        await Assert.That(visitor.Interface).IsEqualTo("IVisitor_Order");
        await Assert.That(visitor.Entry).IsEqualTo("Accept_Order");
        await Assert.That(visitor.TypeParameters.Single().Constraints.Select(static c => c.Kind)).IsEquivalentTo([ConstraintKind.Class, ConstraintKind.New]);

        // The writer gives the same text: the order of the tables, and no default values
        await Assert.That(ModuleInfoWriter.Write(result.Info)).IsEqualTo(Json);
    }

    [Test]
    public async Task Read_TypeParametersWithDynamicallyAccessedMembers_GivesTheValue()
    {
        string json = Generic(""" "typeParameters":[{"name":"T","constraints":["class"],"dynamicallyAccessedMembers":513},{"name":"U","constraints":[],"dynamicallyAccessedMembers":-1},{"name":"V","constraints":[],"dynamicallyAccessedMembers":0},{"name":"W","constraints":[]}]""");

        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(result.Info!.Definitions.Single().TypeParameters!.Select(static p => p.DynamicallyAccessedMembers)).IsEquivalentTo([513, -1, 0, 0]);

        // The writer omits the default value
        await Assert.That(ModuleInfoWriter.Write(result.Info)).Contains("""
            "typeParameters":[{"name":"T","constraints":["class"],"dynamicallyAccessedMembers":513},{"name":"U","constraints":[],"dynamicallyAccessedMembers":-1},{"name":"V","constraints":[]},{"name":"W","constraints":[]}]
            """);
    }

    [Test]
    public async Task Read_AcceptEntryOfTwoHiddenTypes_GivesTheConstraintThatPointsToTheOtherTypeParameter()
    {
        const string Json = """{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false},{"definition":"Mod.Receipt","assembly":"Mod","accessible":false}],"interface":"IVisitor_Order_Receipt","entry":"Accept_Order_Receipt","typeParameters":[{"name":"__T0","constraints":["new",{"definition":"Mod.Message","assembly":"Mod"},{"definition":"Mod.IRequest`1","assembly":"Mod","arguments":[{"parameter":1}]}]},{"name":"__T1","constraints":["class"]}]}]}""";

        ModuleInfoReadResult result = ModuleInfoReader.Read(Json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        ModuleVisitor visitor = result.Info!.Visitors.Single();
        await Assert.That(visitor.Types.Select(static t => t.SortName)).IsEquivalentTo(["Mod.Order", "Mod.Receipt"]);
        await Assert.That(visitor.TypeParameters[0].Constraints[2].Type).IsEqualTo(new NamedTypeRef("Mod", "Mod.IRequest`1", [new TypeParameterRef(1)], IsAccessible: true));

        // The writer keeps the order of the constraints: the class type constraint is before the interface
        await Assert.That(ModuleInfoWriter.Write(result.Info)).IsEqualTo(Json);
    }

    [Test]
    public async Task Read_ConstraintOfAnAcceptEntryThatPointsOutsideItsTypeParameters_IsAFormatError()
    {
        ModuleInfoReadResult result = ModuleInfoReader.Read("""{"version":1,"visitors":[{"types":[{"definition":"Mod.Order","assembly":"Mod","accessible":false}],"interface":"I","entry":"A","typeParameters":[{"name":"__T0","constraints":[{"definition":"Mod.IRequest`1","assembly":"Mod","arguments":[{"parameter":1}]}]}]}]}""");

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.FormatError);
        await Assert.That(result.Error).Contains("is out of range");
    }

    [Test]
    public async Task Read_OrderOfPropertiesAndUnknownProperties_DoNotChangeTheResult()
    {
        string ordered = Definition(Repo);
        string other = """{ "definitions" : [ { "entry":"Create_Repo", "x":{"y":[1,2.5e3,-0.5E-2,true,null,"\u0041"]}, "lifetime":"Singleton", "id":{"assembly":"Mod","definition":"Mod.Repo"}, "kind":"implementation" } ], "future":{}, "version" : 1 }""";

        ModuleInfoReadResult a = ModuleInfoReader.Read(ordered);
        ModuleInfoReadResult b = ModuleInfoReader.Read(other);

        await Assert.That(b.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(b.Info).IsEqualTo(a.Info);
    }

    [Test]
    [Arguments("""{"version":1,"x":null}""")]
    [Arguments("""{"version":1,"imports":[{"definition":"Mod.M","assembly":"Mod","rank":null}]}""")]
    public async Task Read_NullInAPropertyThatTheReaderDoesNotKnow_IsAccepted(string json)
    {
        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.Success);
    }

    [Test]
    public async Task Read_DerivedFactoryWithAParameterOfItsTypeParameter_Succeeds()
    {
        // A derived registration has no typeParameters: its parameter types point to the type parameters of the method
        string json = Definition("""{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","arity":1,"parameters":[{"definition":"Mod.ISource§1","assembly":"Mod","arguments":[{"parameter":0}]}],"arguments":[{"definition":"Mod.Dto","assembly":"Mod","accessible":false}]},"derived":true,"lifetime":"Singleton","instanceType":{"definition":"Mod.IMaker§1","assembly":"Mod","arguments":[{"definition":"Mod.Dto","assembly":"Mod","accessible":false}]},"entry":"E"}""").Replace('§', (char)96);

        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Error).IsNull();
        ModuleDefinition definition = result.Info!.Definitions.Single();
        await Assert.That(definition.Derived).IsTrue();
        await Assert.That(definition.Id.Parameters.Single().SortName).IsEqualTo("Mod.ISource§1<!0>".Replace('§', (char)96));
    }

    [Test]
    public async Task Read_ExplicitDefaultValues_AreAccepted()
    {
        string explicitDefaults = """{"version":1,"imports":[],"demands":[{"type":{"array":{"definition":"Mod.IRepo","assembly":"Mod","accessible":true,"rank":3},"rank":1,"accessible":false},"mode":"none","key":null}],"definitions":[{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"derived":false,"key":null,"lifetime":"Singleton","serviceTypes":[],"tags":[],"async":false,"disposable":"no","asyncDisposable":"no","typeParameters":[],"entry":"Create_Repo","dependencies":[],"decorators":[]}],"types":[]}""";
        string omitted = """{"version":1,"demands":[{"type":{"array":{"definition":"Mod.IRepo","assembly":"Mod"}}}],"definitions":[{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"Create_Repo"}]}""";

        ModuleInfoReadResult a = ModuleInfoReader.Read(explicitDefaults);

        await Assert.That(a.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(a.Info).IsEqualTo(ModuleInfoReader.Read(omitted).Info);
    }

    [Test]
    public async Task Read_ExplicitDefaultValuesOfFactoriesDependenciesAndDecorators_AreAccepted()
    {
        string explicitDefaults = """{"version":1,"definitions":[{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create","arity":0,"parameters":[],"refKinds":[],"arguments":[]},"lifetime":"Singleton","instanceType":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"E","dependencies":[{"type":{"definition":"Mod.IClock","assembly":"Mod"},"name":"clock","key":null,"optional":false,"constructor":false,"serviceKey":false}],"decorators":[{"type":{"definition":"Mod.Logging","assembly":"Mod"},"typeParameters":[],"entry":"D","async":false,"disposable":"no","asyncDisposable":"no","dependencies":[],"chains":[]}]}]}""";
        string omitted = """{"version":1,"definitions":[{"kind":"factory","id":{"type":{"definition":"Mod.F","assembly":"Mod"},"member":"Create"},"lifetime":"Singleton","instanceType":{"definition":"Mod.IRepo","assembly":"Mod"},"entry":"E","dependencies":[{"type":{"definition":"Mod.IClock","assembly":"Mod"},"name":"clock"}],"decorators":[{"type":{"definition":"Mod.Logging","assembly":"Mod"},"entry":"D","dependencies":[],"chains":[]}]}]}""";

        ModuleInfoReadResult a = ModuleInfoReader.Read(explicitDefaults);

        await Assert.That(a.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(a.Info).IsEqualTo(ModuleInfoReader.Read(omitted).Info);
    }

    [Test]
    public async Task Read_EscapedCharacters_GiveTheSameString()
    {
        char[] characters = [(char)0xD83D, 'a', (char)0xDE00, (char)0xD83D, (char)0xDE00, '"', (char)92, '/', (char)8, (char)12, (char)10, (char)13, (char)9, (char)0];
        string text = new(characters);
        ModuleInfo info = new(1, [], [], [new ModuleDefinition(SourceKind.Implementation, new ModuleId(new NamedTypeRef("Mod", "Mod.Repo", null, true)), Lifetime.Singleton, text)], []);

        ModuleInfoReadResult result = ModuleInfoReader.Read(ModuleInfoWriter.Write(info));

        await Assert.That(result.Info!.Definitions[0].Entry).IsEqualTo(text);
    }

    [Test]
    [Arguments(63, true)]
    [Arguments(64, false)]
    [Arguments(100000, false)]
    public async Task Read_NestingDepth_IsLimitedTo64Levels(int arrays, bool succeeds)
    {
        // The root object is level 1, and each array adds a level
        string json = """{"version":1,"x":""" + new string('[', arrays) + new string(']', arrays) + "}";

        ModuleInfoReadResult result = ModuleInfoReader.Read(json);

        await Assert.That(result.Status).IsEqualTo(succeeds ? ModuleInfoReadStatus.Success : ModuleInfoReadStatus.FormatError);
        if(!succeeds)
        {
            await Assert.That(result.Error).Contains("more than 64");
        }
    }

    [Test]
    public async Task Read_GenericTypeNestedOverTheLimit_IsAFormatError()
    {
        // Each level of type arguments uses two levels: root, definitions, the definition, id, then 31 levels of arguments: 66 levels
        string type = """{"definition":"Mod.Leaf","assembly":"Mod"}""";
        for(int i = 0; i < 31; i++)
        {
            type = $$"""{"definition":"Mod.Box`1","assembly":"Mod","arguments":[{{type}}]}""";
        }

        ModuleInfoReadResult result = ModuleInfoReader.Read(Definition($$"""{"kind":"implementation","id":{{type}},"lifetime":"Singleton","entry":"E"}"""));

        await Assert.That(result.Status).IsEqualTo(ModuleInfoReadStatus.FormatError);
        await Assert.That(result.Error).Contains("more than 64");
    }
}
