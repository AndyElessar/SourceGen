using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PolyType.Roslyn;
using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Test.Analysis;

/// <summary>
/// The check of generic constraints when a type argument is a type parameter of a visitor interface
/// (Module.Output.spec, "Closing by the composition root"; ADR IocRewrite/0039). The composition root closes through an
/// accept entry only when this check says that the constraints fit, and then it generates a generic method with the
/// constraints of the visitor interface. The test compares the check with the compiler for each combination of a
/// constrained generic type, a set of constraints of the visitor, and a shape of the type argument.
/// </summary>
public class VisitorConstraintMatrixTests
{
    // The generic types whose constraints the check decides
    private static readonly (string Name, string Constraints)[] Targets =
    [
        ("PNone", ""),
        ("PClass", "where T : class"),
        ("PStruct", "where T : struct"),
        ("PUnmanaged", "where T : unmanaged"),
        ("PNew", "where T : new()"),
        ("PClassNew", "where T : class, new()"),
        ("PNotNull", "where T : notnull"),
        ("PEntity", "where T : IEntity"),
        ("PMarker", "where T : IMarker"),
        ("PBase", "where T : Base"),
        ("PMid", "where T : Mid"),
        ("PMidNew", "where T : Mid, new()"),
        ("PSelf", "where T : IOf<T>"),
        ("PComparable", "where T : System.IComparable<T>"),
        ("PCoObject", "where T : ICo<object>"),
        ("PCoEntity", "where T : ICo<IEntity>"),
        ("PEnum", "where T : System.Enum"),
        ("PStructEnum", "where T : struct, System.Enum"),
        ("PDelegate", "where T : System.Delegate"),
        ("PStructEntity", "where T : struct, IEntity"),
        ("PDisposable", "where T : System.IDisposable"),
    ];

    // The constraints of the type parameter of a visitor interface: what a module gives for a hidden type
    private static readonly string[] Visitors =
    [
        "",
        "class",
        "struct",
        "unmanaged",
        "new()",
        "class, new()",
        "Base",
        "Mid",
        "Mid, new()",
        "class, IEntity",
        "class, IMarker",
        "class, IMarker, new()",
        "class, IOf<V>",
        "Mid, IEntity, IOf<V>, System.IComparable<V>, new()",
        "class, ICo<string>",
        "class, ICo<IMarker>",
        "struct, IEntity",
        "unmanaged, IEntity, System.IComparable<V>",
        "unmanaged, System.Enum",
        "struct, System.Enum",
        "System.MulticastDelegate",
        "class, System.IDisposable",
    ];

    // The type argument: the hidden type itself, or a larger type that has it
    private static readonly string[] Shapes = ["V", "V[]", "Box<V>", "Pair<V>", "Wrap<V>", "Limited<V>", "System.Nullable<V>", "Box<Box<V>>"];

    private const string Types = """
        namespace M;

        public interface IEntity;
        public interface IMarker : IEntity;
        public interface IOf<T>;
        public interface ICo<out T>;
        public abstract class Base;
        public class Mid : Base;

        public class Box<T>;
        public struct Pair<T> { public T Value; }
        public class Wrap<T> : IEntity, System.IDisposable { public void Dispose() { } }
        public class Limited<T> : IMarker where T : IEntity;

        """;

    [Test]
    public async Task Unfit_TypeParameterOfAVisitorAsATypeArgument_AgreesWithTheCompiler()
    {
        System.Text.StringBuilder source = new(Types);
        foreach((string name, string constraints) in Targets)
        {
            source.AppendLine($"public class {name}<T> {constraints};");
        }

        for(int v = 0; v < Visitors.Length; v++)
        {
            string where = Visitors[v].Length == 0 ? string.Empty : $" where V : {Visitors[v]}";
            source.AppendLine($"public class Mod{v} {{ public static class __IocModule {{ public interface IVisitor {{ object Visit<V>(){where}; }} }} }}");
        }

        // One line for each cell: an error on the line says that the compiler does not accept the type
        Dictionary<int, (int Target, int Visitor, int Shape)> cells = [];
        int line = source.ToString().Count(static c => c == '\n');
        for(int v = 0; v < Visitors.Length; v++)
        {
            string where = Visitors[v].Length == 0 ? string.Empty : $" where V : {Visitors[v]}";
            source.AppendLine($"public static class Cells{v} {{ public static void Run<V>(){where} {{");
            line++;
            for(int t = 0; t < Targets.Length; t++)
            {
                for(int s = 0; s < Shapes.Length; s++)
                {
                    source.AppendLine($"_ = typeof({Targets[t].Name}<{Shapes[s]}>);");
                    cells[line++] = (t, v, s);
                }
            }

            source.AppendLine("} }");
            line++;
        }

        CSharpCompilation compilation = SourceGeneratorTestHelper.CreateCompilation([source.ToString()]);
        HashSet<int> rejected = [.. compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).Select(static d => d.Location.GetLineSpan().StartLinePosition.Line)];
        await Assert.That(rejected.All(cells.ContainsKey)).IsTrue().Because("each error of the source is in a cell");

        string assembly = compilation.AssemblyName!;
        NamedTypeRef hidden = new("Other", "Other.Hidden", null, IsAccessible: false);
        string nullable = compilation.GetSpecialType(SpecialType.System_Nullable_T).ContainingAssembly.Name;
        TypeRef Named(string name, TypeRef argument, bool valueType = false) => new NamedTypeRef(assembly, $"M.{name}`1", [argument], IsAccessible: true) { IsValueType = valueType };
        TypeRef[] shapes =
        [
            hidden,
            new ArrayTypeRef(hidden, 1),
            Named("Box", hidden),
            Named("Pair", hidden, valueType: true),
            Named("Wrap", hidden),
            Named("Limited", hidden),
            new NamedTypeRef(nullable, "System.Nullable`1", [hidden], IsAccessible: true) { IsValueType = true },
            Named("Box", Named("Box", hidden)),
        ];

        ConstraintCheck check = new(compilation);
        List<string> differences = [];
        foreach(KeyValuePair<int, (int Target, int Visitor, int Shape)> cell in cells)
        {
            (int t, int v, int s) = cell.Value;
            ImportedVisitor visitor = new([hidden], new NamedTypeRef(assembly, $"M.Mod{v}", null, IsAccessible: true), "IVisitor", "Accept", [new ModuleTypeParameter("__T0", [])]);
            ConstraintCheck prover = check.ForVisitor(visitor) ?? throw new InvalidOperationException($"The compilation does not have the visitor interface {v}.");
            bool fits = Fits(prover, new NamedTypeRef(assembly, $"M.{Targets[t].Name}`1", null, IsAccessible: true), shapes[s]) && Inside(prover, shapes[s], hidden);
            if(fits == rejected.Contains(cell.Key))
            {
                differences.Add($"{Targets[t].Name}<{Shapes[s]}> where V : {Visitors[v]}: check {fits}, compiler {!rejected.Contains(cell.Key)}");
            }
        }

        await Assert.That(cells.Count).IsEqualTo(Targets.Length * Visitors.Length * Shapes.Length);
        await Assert.That(rejected.Count).IsGreaterThan(cells.Count / 10);
        await Assert.That(differences).IsEmpty();
    }

    private static bool Fits(ConstraintCheck prover, NamedTypeRef definition, TypeRef argument)
        => prover.Unfit(prover.TypeParametersOf(definition), [argument]) is null;

    // The constraints of each generic type that has the hidden type in a type argument, as closing checks them
    private static bool Inside(ConstraintCheck prover, TypeRef type, NamedTypeRef hidden) => type switch
    {
        ArrayTypeRef array => Inside(prover, array.Element, hidden),
        NamedTypeRef { Arguments: [TypeRef argument] } named when !named.Equals(hidden) => Fits(prover, named.Definition, argument) && Inside(prover, argument, hidden),
        _ => true,
    };
}
