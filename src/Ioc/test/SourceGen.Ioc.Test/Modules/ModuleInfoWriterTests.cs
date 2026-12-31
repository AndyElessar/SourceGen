using PolyType.Roslyn;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Modules;

/// <summary>The writer of the module info (Module.Json.spec, "Write rules").</summary>
public class ModuleInfoWriterTests
{
    private static NamedTypeRef Named(string name, bool accessible = true, ImmutableEquatableArray<TypeRef>? arguments = null)
        => new("Mod", "Mod." + name, arguments, accessible);

    [Test]
    public async Task Write_EmptyModule_WritesOnlyTheVersion()
    {
        string json = ModuleInfoWriter.Write(new ModuleInfo(1, [], [], [], []));

        await Assert.That(json).IsEqualTo("""{"version":1}""");
    }

    [Test]
    public async Task Write_PropertiesWithTheirDefaultValues_AreOmitted()
    {
        ModuleDefinition definition = new(SourceKind.Implementation, new ModuleId(Named("Repo")), Lifetime.Singleton, "Create_Repo");

        string json = ModuleInfoWriter.Write(new ModuleInfo(1, [], [], [definition], []));

        await Assert.That(json).IsEqualTo("""{"version":1,"definitions":[{"kind":"implementation","id":{"definition":"Mod.Repo","assembly":"Mod"},"lifetime":"Singleton","entry":"Create_Repo"}]}""");
    }

    [Test]
    public async Task Write_RequiredEmptyArrays_AreWritten()
    {
        ModuleDecorator decorator = new(Named("Logging"), "Decorate_Logging", [], []) { TypeParameters = [new ModuleTypeParameter("T", [])] };
        ModuleDefinition definition = new(SourceKind.Implementation, new ModuleId(Named("Repo")), Lifetime.Scoped, "Create_Repo") { Decorators = [decorator] };

        string json = ModuleInfoWriter.Write(new ModuleInfo(1, [], [], [definition], []));

        await Assert.That(json).Contains("""{"type":{"definition":"Mod.Logging","assembly":"Mod"},"typeParameters":[{"name":"T","constraints":[]}],"entry":"Decorate_Logging","dependencies":[],"chains":[]}""");
    }

    [Test]
    public async Task Write_TypeParameterWithDynamicallyAccessedMembers_WritesTheValueAfterTheConstraints()
    {
        ModuleDefinition definition = new(SourceKind.Implementation, new ModuleId(Named("Repo`3")), Lifetime.Singleton, "Create_Repo")
        {
            TypeParameters = [new ModuleTypeParameter("T", [new ModuleConstraint(ConstraintKind.Class)], 513), new ModuleTypeParameter("U", [], -1), new ModuleTypeParameter("V", [])],
        };

        string json = ModuleInfoWriter.Write(new ModuleInfo(1, [], [], [definition], []));

        await Assert.That(json).Contains("""
            "typeParameters":[{"name":"T","constraints":["class"],"dynamicallyAccessedMembers":513},{"name":"U","constraints":[],"dynamicallyAccessedMembers":-1},{"name":"V","constraints":[]}]
            """);
    }

    [Test]
    public async Task Write_FactoryWithRefKinds_WritesTheIdInTheOrderOfTheTable()
    {
        ModuleId id = new(Named("Factories"), "Create") { Arity = 1, Parameters = [Named("IClock"), new TypeParameterRef(0)], RefKinds = [ModuleRefKind.In, ModuleRefKind.None], Arguments = [Named("Order")] };
        ModuleDefinition definition = new(SourceKind.Factory, id, Lifetime.Transient, "Create_Factories") { InstanceType = Named("IService"), ServiceTypes = [Named("IService")], Derived = true };

        string json = ModuleInfoWriter.Write(new ModuleInfo(1, [], [], [definition], []));

        await Assert.That(json).IsEqualTo("""{"version":1,"definitions":[{"kind":"factory","id":{"type":{"definition":"Mod.Factories","assembly":"Mod"},"member":"Create","arity":1,"parameters":[{"definition":"Mod.IClock","assembly":"Mod"},{"parameter":0}],"refKinds":["in","none"],"arguments":[{"definition":"Mod.Order","assembly":"Mod"}]},"derived":true,"lifetime":"Transient","instanceType":{"definition":"Mod.IService","assembly":"Mod"},"serviceTypes":[{"definition":"Mod.IService","assembly":"Mod"}],"entry":"Create_Factories"}]}""");
    }

    [Test]
    public async Task Write_TypesOfEachForm_WriteOnlyThePropertiesThatAreNotDefault()
    {
        TypeRef type = new ArrayTypeRef(new ArrayTypeRef(Named("Dto", accessible: false, [new TypeParameterRef(0)]), 2), 1);
        ModuleInfo info = new(1, [], [new ModuleDemand(type)], [], []);

        string json = ModuleInfoWriter.Write(info);

        await Assert.That(json).IsEqualTo("""{"version":1,"demands":[{"type":{"array":{"array":{"definition":"Mod.Dto","assembly":"Mod","accessible":false,"arguments":[{"parameter":0}]},"rank":2}}}]}""");
    }

    [Test]
    public async Task Write_Keys_WriteTheValueOrTheMember()
    {
        NamedTypeRef text = new("System.Runtime", "System.String", null, true);
        ModuleKey value = new(KeyKind.Value, text, "main", null);
        ModuleKey symbol = new(KeyKind.Symbol, Named("Keys"), "Utc", text);
        ModuleInfo info = new(1, [], [new ModuleDemand(Named("IClock"), DemandMode.Key, value), new ModuleDemand(Named("IClock"), DemandMode.Key, symbol), new ModuleDemand(Named("IClock"), DemandMode.AllKeyed)], [], []);

        string json = ModuleInfoWriter.Write(info);

        await Assert.That(json).IsEqualTo("""{"version":1,"demands":[{"type":{"definition":"Mod.IClock","assembly":"Mod"},"mode":"key","key":{"kind":"value","type":{"definition":"System.String","assembly":"System.Runtime"},"value":"main"}},{"type":{"definition":"Mod.IClock","assembly":"Mod"},"mode":"key","key":{"kind":"symbol","type":{"definition":"Mod.Keys","assembly":"Mod"},"member":"Utc","valueType":{"definition":"System.String","assembly":"System.Runtime"}}},{"type":{"definition":"Mod.IClock","assembly":"Mod"},"mode":"allKeyed"}]}""");
    }

    // The characters are given as code units, so the escapes in the source do not hide what the writer gets
    [Test]
    [Arguments(new[] { 'a', '"', 'b', (char)92, 'c' }, "a@\"b@@c")]
    [Arguments(new[] { (char)8, (char)12, (char)10, (char)13, (char)9 }, "@b@f@n@r@t")]
    [Arguments(new[] { (char)0, (char)0x1F, (char)0x1E }, "@u0000@u001F@u001E")]
    [Arguments(new[] { '/', (char)0x7F, (char)0xE9, (char)0x4E2D }, null)]
    [Arguments(new[] { (char)0xD83D, (char)0xDE00 }, null)]
    [Arguments(new[] { 'x', (char)0xD83D, 'y' }, "x@uD83Dy")]
    [Arguments(new[] { (char)0xDE00, (char)0xD83D }, "@uDE00@uD83D")]
    public async Task Write_String_EscapesOnlyTheCharactersOfTheTable(char[] value, string? expected)
    {
        string text = new(value);
        ModuleInfo info = new(1, [], [], [new ModuleDefinition(SourceKind.Implementation, new ModuleId(Named("Repo")), Lifetime.Singleton, text)], []);

        string json = ModuleInfoWriter.Write(info);

        // null: the characters are written as they are. "@" stands for a backslash
        string written = expected?.Replace('@', (char)92) ?? text;
        await Assert.That(json).Contains($"\"entry\":\"{written}\"");
    }

    [Test]
    public async Task Write_AllFeaturesExample_IsTheExampleOfTheSpecificationWithoutWhitespace()
    {
        ModuleInfoReadResult read = ModuleInfoReader.Read(ModuleInfoSamples.AllFeatures);

        await Assert.That(read.Status).IsEqualTo(ModuleInfoReadStatus.Success);
        await Assert.That(ModuleInfoWriter.Write(read.Info!)).IsEqualTo(ModuleInfoSamples.Minify(ModuleInfoSamples.AllFeatures));
    }

    [Test]
    public async Task Write_SameModel_GivesTheSameString()
    {
        ModuleInfo info = ModuleInfoReader.Read(ModuleInfoSamples.AllFeatures).Info!;

        await Assert.That(ModuleInfoWriter.Write(info with { })).IsEqualTo(ModuleInfoWriter.Write(info));
    }
}
