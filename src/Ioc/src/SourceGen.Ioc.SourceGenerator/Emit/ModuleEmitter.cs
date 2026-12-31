using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Emit;

/// <summary>A parameter of an entry.</summary>
/// <param name="Type">The C# type.</param>
/// <param name="Name">The name.</param>
internal readonly record struct EntryParameter(string Type, string Name);

/// <summary>The return type and the parameters of an entry that the emitter wrote.</summary>
/// <param name="ReturnType">The C# return type.</param>
/// <param name="Parameters">The parameters, in order.</param>
internal sealed record EntrySignature(string ReturnType, IReadOnlyList<EntryParameter> Parameters);

/// <summary>
/// How an entry is written. An entry of a module is a public method with its own name. The generic method of a closing
/// entry of a composition root is private, has a suffix, and has the type parameter that stands for the hidden type
/// (Module.Output.spec, "Closing by the composition root").
/// </summary>
/// <param name="Types">The writer of the types of the entry.</param>
/// <param name="Generic">The list of the type parameters, or the empty string.</param>
/// <param name="Where">The <c>where</c> clauses, each with a space before it, or the empty string.</param>
/// <param name="Modifiers">The modifiers of the method.</param>
/// <param name="Suffix">The text after the name of the entry.</param>
/// <param name="AllParameters">
/// Whether each dependency site of the instance is a parameter, also a <c>[ServiceKey]</c> parameter: the caller then
/// gives the arguments in the order of <see cref="ClosedDefinition.Dependencies"/>.
/// </param>
internal sealed record EntryForm(TypeWriter Types, string Generic, string Where, string Modifiers = "public static", string Suffix = "", bool AllParameters = false);

/// <summary>
/// Writes the module output (Module.Output.spec): the class <c>__IocModule</c> with the entries, in the module class, and
/// the carrier type with the module info.
/// </summary>
internal static class ModuleEmitter
{
    private const string Hidden = "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";

    private const string Experimental = "[global::System.Diagnostics.CodeAnalysis.Experimental(\"SGIOCEXP001\", Message = \"This type is only for the code that SourceGen.Ioc generates. Do not use it directly.\")]";

    private const string TaskType = "global::System.Threading.Tasks.Task";

    /// <summary>Generates the file of the module output.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The source code.</returns>
    public static string Generate(ModulePlan plan)
    {
        SourceWriter writer = new();
        GeneratedFile.WriteHeader(writer);
        writer.WriteLine();
        if(plan.Module.Namespace is { } ns)
        {
            writer.WriteLine($"namespace {ns}");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        // The module class is a partial declaration of the user: [GeneratedCode] goes on the nested class only
        writer.WriteLine($"partial class {KeyNames.Identifier(plan.Module.Name)}");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine(Hidden);
        writer.WriteLine(Experimental);
        writer.WriteLine("public static class __IocModule");
        writer.WriteLine('{');
        writer.Indentation++;
        // For a derived registration of an open registration of an imported module, this module is a composition root:
        // it cannot write a type with an inaccessible node of that module, and uses the entries of that module for it
        // (Module.Output.spec, "Closing entry")
        TypeWriter imported = TypeWriter.For(plan.Module.Type.Assembly, plan.Entries.Select(static e => e.Definition), [], internalsVisible: false);
        for(int i = 0; i < plan.Entries.Length; i++)
        {
            if(i > 0)
            {
                writer.WriteLine();
            }

            WriteEntry(writer, plan.Entries[i], FormOf(plan.Entries[i].Definition.TypeParameters, plan.Entries[i].Definition.Creation, imported));
        }

        foreach(ModuleDecoratorEntry decorator in plan.Decorators)
        {
            writer.WriteLine();
            WriteDecoratorEntry(writer, decorator, FormOf(decorator.Decorator.TypeParameters, decorator.Decorator.Creation, imported));
        }

        foreach(ModuleTypeEntry entry in plan.Info.Types)
        {
            writer.WriteLine();
            if(imported.IsErased(entry.Type) && imported.HasEntry(entry.Type))
            {
                WriteForwardedTypeEntry(writer, entry, new EntryForm(imported, string.Empty, string.Empty));
                continue;
            }

            // An entry that belongs to an open registration is generic, with its type parameters and constraints
            WriteTypeEntry(writer, entry, FormOf(
                entry switch
                {
                    { Definition: { } owner, Decorator: { } decorator } => plan.Entries[owner].Decorators[decorator].TypeParameters,
                    { Definition: { } owner } => plan.Entries[owner].Definition.TypeParameters,
                    _ => null,
                },
                null,
                imported));
        }

        foreach(ModuleVisitor visitor in plan.Info.Visitors)
        {
            writer.WriteLine();
            WriteVisitor(writer, visitor);
        }

        WriteDisposeLost(writer, plan.Entries.Select(static e => (e.Definition.Disposal, e.Definition.Creation))
            .Concat(plan.Decorators.Select(static d => (d.Decorator.Disposal, d.Decorator.Creation))));
        writer.Indentation--;
        writer.WriteLine('}');
        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();

        // The carrier type: no generated code refers to it, so NativeAOT can trim the module info (Module.Output.spec, "Carrier type")
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine(Hidden);
        writer.WriteLine(Experimental);
        writer.WriteLine($"[global::SourceGen.Ioc.IocModuleInfo({SymbolDisplay.FormatLiteral(ModuleInfoWriter.Write(plan.Info), quote: true)})]");
        writer.WriteLine($"public static class {plan.Module.Name}__IocModuleInfo;");
        if(plan.Module.Namespace is not null)
        {
            writer.Indentation--;
            writer.WriteLine('}');
        }

        return writer.ToString();
    }

    /// <summary>
    /// Writes the visitor interface and the accept entry of a hidden type (Module.Output.spec, "Accept entry"): the
    /// accept entry calls the generic method of the visitor with the hidden type as the type argument.
    /// </summary>
    private static void WriteVisitor(SourceWriter writer, ModuleVisitor visitor)
    {
        ImmutableEquatableArray<string> names = visitor.TypeParameters.Select(static p => p.Name).ToImmutableEquatableArray();
        writer.WriteLine($"public interface {visitor.Interface}");
        writer.WriteLine('{');
        writer.WriteLine($"    object Visit{TypeParameterList(visitor.TypeParameters, names)}(){WhereClauses(visitor.TypeParameters, names)};");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine($"public static object {visitor.Entry}<TVisitor>(ref TVisitor visitor) where TVisitor : {visitor.Interface}");
        writer.WriteLine($"    => visitor.Visit<{string.Join(", ", visitor.Types.Select(TypeNames.CSharp))}>();");
    }

    /// <summary>
    /// Writes the construction entry (Module.Output.spec, "Construction entry"): one parameter for each required
    /// dependency, and a flag and a value for each optional one. The entry supplies the <c>[ServiceKey]</c> parameters.
    /// </summary>
    internal static EntrySignature WriteEntry(SourceWriter writer, ModuleEntry entry, EntryForm form)
    {
        ClosedDefinition definition = entry.Definition;
        TypeWriter types = form.Types;
        int[] dependencies = form.AllParameters ? [.. Enumerable.Range(0, definition.Creation.Dependencies.Length)] : [.. ModuleBuilder.EntryDependencies(definition)];
        form = Suppress(form, dependencies.Select(i => definition.Dependencies[i].Type).Append(definition.InstanceType));
        Dictionary<int, int> parameter = [];
        List<EntryParameter> parameters = [];
        foreach(int index in dependencies)
        {
            Dependency dependency = definition.Dependencies[index];
            int position = parameter.Count;
            parameter[index] = position;
            if(dependency.Optional != OptionalMode.Required)
            {
                parameters.Add(new EntryParameter("bool", $"has{position}"));
            }

            parameters.Add(new EntryParameter($"{Erased(types, dependency.Type)}{(IsAnnotated(dependency) ? "?" : "")}", $"a{position}"));
        }

        string type = Erased(types, definition.InstanceType);
        string returns = definition.HasAsyncCreation ? $"{TaskType}<{type}>" : type;
        writer.WriteLine($"{form.Modifiers}{(definition.HasAsyncCreation ? " async" : "")} {returns} {entry.Name}{form.Suffix}{form.Generic}({ParameterList(parameters)}){form.Where}");

        writer.WriteLine('{');
        writer.Indentation++;
        CreationWriter.Write(
            types,
            writer,
            definition,
            declare: true,
            i => Argument(types, definition, i, parameter),
            (i, member) => definition.Dependencies[i].Optional == OptionalMode.KeepInitializer
                ? $"if(has{parameter[i]}) instance.{member} = {Restored(types, definition.Dependencies[i].Type, Value(definition.Dependencies[i], parameter[i]))};"
                : $"instance.{member} = {Restored(types, definition.Dependencies[i].Type, Value(definition.Dependencies[i], parameter[i]))};",
            definition.Disposal != Disposal.None,
            // A closing entry for an open registration of an imported module calls its generic entry, and passes the
            // flag and the value of each optional dependency on (Module.Output.spec, "Closing entry"). A value that is
            // not supplied is not cast: null does not unbox to a struct
            definition.Creation is EntryCreation
                ? i => EntryArgument.Forwarded($"has{parameter[i]}", Forwarded(types, definition.Dependencies[i], parameter[i]))
                : null);
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
        return new EntrySignature(returns, parameters);
    }

    /// <summary>
    /// Writes the decorator entry (Module.Output.spec, "Decorator entry"): one parameter for each dependency of the
    /// decorator, with the same rules as a construction entry. The inner parameter and the <c>[ServiceKey]</c> parameters
    /// are parameters too: the composition root passes the inner instance and the key. The entry of a generic decorator
    /// is a generic method with the type parameters and the constraints of the decorator.
    /// </summary>
    internal static EntrySignature WriteDecoratorEntry(SourceWriter writer, ModuleDecoratorEntry entry, EntryForm form)
    {
        // The unbound generic of a generic decorator is written with its type parameters
        Decorator decorator = entry.Decorator.TypeParameters is { } typeParameters
            ? entry.Decorator with { Type = entry.Decorator.Type with { Arguments = Enumerable.Range(0, typeParameters.Length).Select(static i => (TypeRef)new TypeParameterRef(i)).ToImmutableEquatableArray() } }
            : entry.Decorator;
        form = Suppress(form, decorator.Dependencies.Select(static d => d.Type).Append(decorator.Type));
        TypeWriter types = form.Types;
        List<EntryParameter> parameters = [];
        for(int i = 0; i < decorator.Dependencies.Length; i++)
        {
            Dependency dependency = decorator.Dependencies[i];
            if(dependency.Optional != OptionalMode.Required)
            {
                parameters.Add(new EntryParameter("bool", $"has{i}"));
            }

            parameters.Add(new EntryParameter($"{Erased(types, dependency.Type)}{(IsAnnotated(dependency) ? "?" : "")}", $"a{i}"));
        }

        string type = Erased(types, decorator.Type);
        string returns = decorator.IsAsync ? $"{TaskType}<{type}>" : type;
        writer.WriteLine($"{form.Modifiers}{(decorator.IsAsync ? " async" : "")} {returns} {entry.Name}{form.Suffix}{form.Generic}({ParameterList(parameters)}){form.Where}");

        writer.WriteLine('{');
        writer.Indentation++;
        CreationWriter.Write(
            types,
            writer,
            decorator,
            i => decorator.Dependencies[i].Optional == OptionalMode.Default
                ? $"has{i} ? {Restored(types, decorator.Dependencies[i].Type, Value(decorator.Dependencies[i], i))} : ({types.CSharp(decorator.Dependencies[i].Type)})({ContainerEmitter.DefaultValue(decorator.Dependencies[i])})"
                : Restored(types, decorator.Dependencies[i].Type, Value(decorator.Dependencies[i], i)),
            (i, member) => decorator.Dependencies[i].Optional == OptionalMode.KeepInitializer
                ? $"if(has{i}) instance.{member} = {Restored(types, decorator.Dependencies[i].Type, Value(decorator.Dependencies[i], i))};"
                : $"instance.{member} = {Restored(types, decorator.Dependencies[i].Type, Value(decorator.Dependencies[i], i))};",
            decorator.Disposal != Disposal.None,
            // A closed decorator of an open registration of an imported module calls the generic decorator entry of
            // that module, and passes the flag and the value of each optional dependency on (Module.Output.spec, "Closing entry")
            decorator.Creation is EntryCreation
                ? i => EntryArgument.Forwarded($"has{i}", Forwarded(types, decorator.Dependencies[i], i))
                : null);
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
        return new EntrySignature(returns, parameters);
    }

    private static string Argument(TypeWriter types, ClosedDefinition definition, int index, Dictionary<int, int> parameter)
    {
        Dependency dependency = definition.Dependencies[index];
        if(dependency.KeyMode == SiteKeyMode.ServiceKey && !parameter.ContainsKey(index))
        {
            // An optional [ServiceKey] of a definition without a key gets its default value
            return definition.Key is { } key ? ContainerEmitter.ServiceKeyArgument(key) : $"({types.CSharp(dependency.Type)})({ContainerEmitter.DefaultValue(dependency)})";
        }

        int position = parameter[index];
        return dependency.Optional == OptionalMode.Default
            ? $"has{position} ? {Restored(types, dependency.Type, Value(dependency, position))} : ({types.CSharp(dependency.Type)})({ContainerEmitter.DefaultValue(dependency)})"
            : Restored(types, dependency.Type, Value(dependency, position));
    }

    /// <summary>
    /// The value of an optional dependency that a closing entry passes on: cast only when it is supplied. A value of a
    /// type that this assembly cannot write stays an <see cref="object"/>, as the entry of the other module takes it.
    /// </summary>
    private static string Forwarded(TypeWriter types, Dependency dependency, int position)
        => dependency.Type.IsFullyAccessible || types.IsErased(dependency.Type) ? Value(dependency, position) : $"has{position} ? ({types.CSharp(dependency.Type)}){Value(dependency, position)} : default({types.CSharp(dependency.Type)})!";

    /// <summary>
    /// Whether the value of a parameter of an entry can be <see langword="null"/> (Module.Output.spec, "Parameter
    /// types"): the value of an optional dependency, and a <c>[ServiceKey]</c> parameter of a decorator entry.
    /// </summary>
    private static bool CanBeNull(Dependency dependency) => dependency.Optional != OptionalMode.Required || dependency.KeyMode == SiteKeyMode.ServiceKey;

    /// <summary>
    /// Whether a parameter of an entry has the nullable annotation <c>?</c>: its value can be <see langword="null"/>, and
    /// its type after erasure is a reference type. A value type and a type parameter get no annotation.
    /// </summary>
    private static bool IsAnnotated(Dependency dependency)
        => CanBeNull(dependency) && (!dependency.Type.IsFullyAccessible || dependency.Type is ArrayTypeRef or NamedTypeRef { IsValueType: false });

    /// <summary>
    /// The value parameter of a dependency in the body of an entry. An annotated one gets <c>!</c>: the entry reads it
    /// only when the flag says that it is supplied, or passes it on as the caller gave it (a <c>[ServiceKey]</c>).
    /// </summary>
    private static string Value(Dependency dependency, int position) => IsAnnotated(dependency) ? $"a{position}!" : $"a{position}";

    /// <summary>
    /// The form of an entry of a module: an entry of an open registration or of a generic decorator is a generic method
    /// with its type parameters and constraints. An entry that calls an entry of another module uses the writer of a
    /// composition root.
    /// </summary>
    private static EntryForm FormOf(ImmutableEquatableArray<ModuleTypeParameter>? typeParameters, Creation? creation, TypeWriter imported)
    {
        ImmutableEquatableArray<string>? names = Names(typeParameters);
        return new EntryForm(creation is EntryCreation ? imported : Writer(names), TypeParameterList(typeParameters, names), WhereClauses(typeParameters, names));
    }

    private static string ParameterList(IEnumerable<EntryParameter> parameters) => string.Join(", ", parameters.Select(static p => $"{p.Type} {p.Name}"));

    /// <summary>
    /// The parameters of a wrapper entry (Module.Output.spec, "Type entry and wrapper entry"): the outermost wrapper
    /// decides them, and each one takes the inner value after erasure.
    /// </summary>
    /// <param name="types">The writer of the types of the entry.</param>
    /// <param name="type">The wrapper type, or the stand-in <c>IocTask&lt;X&gt;</c>.</param>
    /// <returns>The parameters.</returns>
    private static EntryParameter[] WrapParameters(TypeWriter types, TypeRef type)
    {
        if(WrapperRequest.ElementOf(type) is { } element)
        {
            return [new EntryParameter($"global::System.ReadOnlySpan<{Erased(types, element)}>", "items")];
        }

        ImmutableEquatableArray<TypeRef> arguments = ((NamedTypeRef)type).Arguments!;
        TypeRef value = arguments[^1];
        return ((NamedTypeRef)type).MetadataName switch
        {
            "System.Lazy`1" => [new EntryParameter($"global::System.Func<{Erased(types, value)}>", "resolve"), new EntryParameter("global::System.Threading.LazyThreadSafetyMode", "mode")],
            "System.Threading.Tasks.Task`1" => [new EntryParameter($"global::System.Threading.Tasks.Task<{Erased(types, value)}>", "task")],
            Analysis.TaskCollectionTypes.StandInName => [new EntryParameter("object", "task")],
            "System.Collections.Generic.KeyValuePair`2" => [new EntryParameter(Erased(types, arguments[0]), "key"), new EntryParameter(Erased(types, value), "value")],
            "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.IReadOnlyDictionary`2" or "System.Collections.Generic.Dictionary`2"
                => [new EntryParameter($"global::System.ReadOnlySpan<global::System.Collections.Generic.KeyValuePair<{Erased(types, arguments[0])}, {Erased(types, value)}>>", "items")],
            _ => [new EntryParameter($"global::System.Func<{string.Join(", ", arguments.Select(a => Erased(types, a)))}>", "resolve")],
        };
    }

    /// <summary>
    /// The writer of the types of an entry: an entry of an open registration or of a generic decorator writes its type
    /// parameters with their positional names.
    /// </summary>
    private static TypeWriter Writer(ImmutableEquatableArray<string>? names)
        => names is null ? TypeWriter.Plain : TypeWriter.Generic(names);

    /// <summary>
    /// The list of the type parameters of a generic entry, for example <c>&lt;__T0, __T1&gt;</c>, or the empty string. A type
    /// parameter gets the <c>DynamicallyAccessedMembersAttribute</c> of the declaration (Module.Output.spec, "Type
    /// parameters of a generic entry"). The value is written as a number: a name of the enumeration can be missing in an
    /// older target framework.
    /// </summary>
    private static string TypeParameterList(ImmutableEquatableArray<ModuleTypeParameter>? parameters, ImmutableEquatableArray<string>? names)
        => parameters is null || names is null
            ? string.Empty
            : $"<{string.Join(", ", names.Select((name, i) => parameters[i].DynamicallyAccessedMembers == 0 ? name : $"[{Annotation}(({AnnotationMembers})({parameters[i].DynamicallyAccessedMembers.ToString(System.Globalization.CultureInfo.InvariantCulture)}))] {name}"))}>";

    private const string Annotation = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers";

    private const string LazySuppression = "[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"ReflectionAnalysis\", \"IL2091\", Justification = \"The Lazy<T> gets a factory, so it does not use the constructor of T.\")]";

    /// <summary>
    /// The form of a generic method that writes <c>Lazy&lt;T&gt;</c> with one of its type parameters as <c>T</c>: the
    /// method suppresses the trim warning <c>IL2091</c> (Module.Output.spec, "Annotation of a type parameter"; ADR
    /// IocRewrite/0040). The type parameter of <c>Lazy&lt;T&gt;</c> has an annotation for the public parameterless
    /// constructor. The generated code gives each <c>Lazy&lt;T&gt;</c> a factory, so the constructor is not necessary.
    /// </summary>
    private static EntryForm Suppress(EntryForm form, IEnumerable<TypeRef> written)
        => written.Any(form.Types.HasLazyOfParameter) ? form with { Modifiers = $"{LazySuppression} {form.Modifiers}" } : form;

    private const string AnnotationMembers = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes";

    /// <summary>
    /// The names of the type parameters of a generic entry (Module.Output.spec, "Type parameters of a generic entry"):
    /// <c>__T{n}</c> for position <c>n</c>, or <see langword="null"/> for an entry that is not generic. A declared name
    /// could be the same as a parameter or a local of the entry.
    /// </summary>
    private static ImmutableEquatableArray<string>? Names(ImmutableEquatableArray<ModuleTypeParameter>? parameters)
        => parameters is null ? null : Enumerable.Range(0, parameters.Length).Select(static i => $"__T{i}").ToImmutableEquatableArray();

    /// <summary>
    /// The <c>where</c> clauses of a generic entry, each with a space before it, or the empty string. The constraints of
    /// the model are in the order of C# syntax (Module.Json.spec, "Write rules"): the primary constraint, the type
    /// constraints in the order of the declaration, where a class type constraint comes first, <c>new()</c>, and
    /// <c>allows ref struct</c>. The order of the module info is not valid here.
    /// </summary>
    internal static string WhereClauses(ImmutableEquatableArray<ModuleTypeParameter>? parameters, ImmutableEquatableArray<string>? names)
    {
        if(parameters is null || names is null)
        {
            return string.Empty;
        }

        StringBuilder builder = new();
        for(int i = 0; i < parameters.Length; i++)
        {
            ImmutableEquatableArray<ModuleConstraint> constraints = parameters[i].Constraints;
            if(constraints.Length == 0)
            {
                continue;
            }

            IEnumerable<string> parts = constraints.Where(static c => c.Kind is ConstraintKind.Class or ConstraintKind.Struct or ConstraintKind.Unmanaged or ConstraintKind.NotNull)
                .Select(static c => c.Kind switch
                {
                    ConstraintKind.Class => "class",
                    ConstraintKind.Struct => "struct",
                    ConstraintKind.Unmanaged => "unmanaged",
                    _ => "notnull",
                })
                .Concat(constraints.Where(static c => c.Kind == ConstraintKind.Type).Select(c => TypeNames.CSharp(c.Type!, names)))
                .Concat(constraints.Where(static c => c.Kind == ConstraintKind.New).Select(static _ => "new()"))
                .Concat(constraints.Where(static c => c.Kind == ConstraintKind.AllowsRefStruct).Select(static _ => "allows ref struct"));
            builder.Append(" where ").Append(names[i]).Append(" : ").Append(string.Join(", ", parts));
        }

        return builder.ToString();
    }

    /// <summary>
    /// The type of <paramref name="type"/> in a signature of an entry, after erasure (Module.Output.spec, "Parameter
    /// types"): the type itself when another assembly can write it, <see cref="object"/> when it cannot.
    /// </summary>
    private static string Erased(TypeWriter types, TypeRef type) => type.IsFullyAccessible ? types.CSharp(type) : "object";

    /// <summary>
    /// A parameter of an entry with its type restored: an erased one gets a checked cast. A value of a type that this
    /// assembly cannot write stays an <see cref="object"/>: only an entry of another module takes it.
    /// </summary>
    private static string Restored(TypeWriter types, TypeRef type, string parameter) => $"{Cast(types, type)}{parameter}";

    /// <summary>The cast that restores an erased value of <paramref name="type"/>, or the empty string.</summary>
    private static string Cast(TypeWriter types, TypeRef type) => type.IsFullyAccessible || types.IsErased(type) ? string.Empty : $"({types.CSharp(type)})";

    /// <summary>
    /// Writes the type entry and the wrapper entry of a type that this assembly cannot write: a type of a derived
    /// registration of an open registration of an imported module, with an inaccessible node of that module
    /// (Module.Output.spec, "Closing entry"). Each entry calls the entry of that module, with the type arguments of the
    /// closing. The two modules erase a part of the type by different rules: that module erases a type with an
    /// inaccessible node of its own, and this one each type that the composition root cannot write. Thus a parameter
    /// that only this module erases gets a cast.
    /// </summary>
    internal static (EntrySignature Type, EntrySignature? Wrap) WriteForwardedTypeEntry(SourceWriter writer, ModuleTypeEntry entry, EntryForm form)
    {
        form = Suppress(form, [entry.Type]);
        TypeWriter imported = form.Types;
        EntrySignature typeEntry = new("global::System.Type", []);
        writer.WriteLine($"{form.Modifiers} global::System.Type {entry.Entry}{form.Suffix}{form.Generic}(){form.Where} => {imported.TypeOf(entry.Type)};");
        if(entry.Wrap is not { } wrap)
        {
            return (typeEntry, null);
        }

        EntrySignature wrapEntry = new("object", WrapParameters(imported, entry.Type));
        writer.WriteLine();
        if(WrapperRequest.ElementOf(entry.Type) is not null)
        {
            writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, "items")};");
            return (typeEntry, wrapEntry);
        }

        NamedTypeRef named = (NamedTypeRef)entry.Type;
        ImmutableEquatableArray<TypeRef> arguments = named.Arguments!;
        TypeRef value = arguments[^1];
        switch(named.MetadataName)
        {
            case "System.Lazy`1":
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, "resolve, mode")};");
                break;
            case "System.Threading.Tasks.Task`1":
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, "task")};");
                break;
            case Analysis.TaskCollectionTypes.StandInName:
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, "task")};");
                break;
            case "System.Collections.Generic.KeyValuePair`2":
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, $"{Restored(imported, arguments[0], "key")}, {Restored(imported, value, "value")}")};");
                break;
            case "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.IReadOnlyDictionary`2" or "System.Collections.Generic.Dictionary`2":
                string pair = $"global::System.Collections.Generic.KeyValuePair<{Erased(imported, arguments[0])}, {Erased(imported, value)}>";
                string taken = $"global::System.Collections.Generic.KeyValuePair<{imported.CSharp(arguments[0])}, {imported.CSharp(value)}>";
                if(pair == taken)
                {
                    writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, "items")};");
                    break;
                }

                // The entry of the other module takes the pairs with the part that only this module erases
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where}");
                writer.WriteLine('{');
                writer.WriteLine($"    {taken}[] pairs = new {taken}[items.Length];");
                writer.WriteLine("    for(int i = 0; i < items.Length; i++)");
                writer.WriteLine("    {");
                writer.WriteLine($"        pairs[i] = new {taken}({Restored(imported, arguments[0], "items[i].Key")}, {Restored(imported, value, "items[i].Value")});");
                writer.WriteLine("    }");
                writer.WriteLine();
                writer.WriteLine($"    return {imported.Wrap(entry.Type, "pairs")};");
                writer.WriteLine('}');
                break;
            default:
                // Func<T> and Func<A1, ..., An, T>: when the other entry takes another delegate type, a delegate of
                // that type passes its arguments on
                string given = string.Join(", ", arguments.Select(a => Erased(imported, a)));
                string names = string.Join(", ", arguments.Take(arguments.Length - 1).Select(static (_, i) => $"a{i}"));
                string passed = given == string.Join(", ", arguments.Select(imported.CSharp)) ? "resolve" : $"({names}) => {Cast(imported, value)}resolve({names})";
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => {imported.Wrap(entry.Type, passed)};");
                break;
        }

        return (typeEntry, wrapEntry);
    }

    /// <summary>
    /// Writes the type entry of an inaccessible type, and its wrapper entry for a wrapper type and for the stand-in
    /// <c>IocTask&lt;X&gt;</c> (Module.Output.spec, "Type entry and wrapper entry"). A wrapper entry takes the inner value after erasure and returns <see cref="object"/>.
    /// </summary>
    internal static (EntrySignature Type, EntrySignature? Wrap) WriteTypeEntry(SourceWriter writer, ModuleTypeEntry entry, EntryForm form)
    {
        form = Suppress(form, [entry.Type]);
        TypeWriter types = form.Types;
        EntrySignature typeEntry = new("global::System.Type", []);
        string type = types.CSharp(entry.Type);
        writer.WriteLine($"{form.Modifiers} global::System.Type {entry.Entry}{form.Suffix}{form.Generic}(){form.Where} => typeof({type});");
        if(entry.Wrap is not { } wrap)
        {
            return (typeEntry, null);
        }

        EntrySignature wrapEntry = new("object", WrapParameters(types, entry.Type));
        writer.WriteLine();
        if(WrapperRequest.ElementOf(entry.Type) is { } element)
        {
            // Each collection type and an array: the container supplies all of them as an array
            writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where}");
            writer.WriteLine('{');
            writer.WriteLine($"    {types.CSharp(element)}[] array = new {types.CSharp(element)}[items.Length];");
            writer.WriteLine("    for(int i = 0; i < items.Length; i++)");
            writer.WriteLine("    {");
            writer.WriteLine($"        array[i] = {Restored(types, element, "items[i]")};");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    return array;");
            writer.WriteLine('}');
            return (typeEntry, wrapEntry);
        }

        NamedTypeRef named = (NamedTypeRef)entry.Type;
        ImmutableEquatableArray<TypeRef> arguments = named.Arguments!;
        TypeRef value = arguments[^1];
        switch(named.MetadataName)
        {
            case "System.Lazy`1":
                // The composition root gives the mode, as for an accessible type (Container.Output.spec, "Wrapper types")
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => new {type}(() => {Restored(types, value, "resolve()")}, mode);");
                break;
            case "System.Threading.Tasks.Task`1":
                // A completed task needs no state machine
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where}");
                writer.WriteLine('{');
                writer.WriteLine("    if(task.Status == global::System.Threading.Tasks.TaskStatus.RanToCompletion)");
                writer.WriteLine("    {");
                writer.WriteLine($"        return global::System.Threading.Tasks.Task.FromResult<{types.CSharp(value)}>({Restored(types, value, "task.Result")});");
                writer.WriteLine("    }");
                writer.WriteLine();
                writer.WriteLine("    return Await(task);");
                writer.WriteLine();
                writer.WriteLine($"    static async {type} Await(global::System.Threading.Tasks.Task<{Erased(types, value)}> task) => {Restored(types, value, "await task.ConfigureAwait(false)")};");
                writer.WriteLine('}');
                break;
            case Analysis.TaskCollectionTypes.StandInName:
                // The stand-in of the service collection extension takes the Task<X> after erasure (ADR IocRewrite/0033)
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => new {type}((global::System.Threading.Tasks.Task<{types.CSharp(value)}>)task);");
                break;
            case "System.Collections.Generic.KeyValuePair`2":
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => new {type}({Restored(types, arguments[0], "key")}, {Restored(types, value, "value")});");
                break;
            case "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.IReadOnlyDictionary`2" or "System.Collections.Generic.Dictionary`2":
                // Each dictionary type: the container supplies all of them as Dictionary<TKey, T>
                string pair = $"global::System.Collections.Generic.KeyValuePair<{Erased(types, arguments[0])}, {Erased(types, value)}>";
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where}");
                writer.WriteLine('{');
                writer.WriteLine($"    global::System.Collections.Generic.Dictionary<{types.CSharp(arguments[0])}, {types.CSharp(value)}> dictionary = new(items.Length);");
                writer.WriteLine($"    foreach({pair} item in items)");
                writer.WriteLine("    {");
                writer.WriteLine($"        dictionary.Add({Restored(types, arguments[0], "item.Key")}, {Restored(types, value, "item.Value")});");
                writer.WriteLine("    }");
                writer.WriteLine();
                writer.WriteLine("    return dictionary;");
                writer.WriteLine('}');
                break;
            default:
                // Func<T> and Func<A1, ..., An, T>: the delegate passes its arguments to the erased delegate
                string names = string.Join(", ", arguments.Take(arguments.Length - 1).Select(static (_, i) => $"a{i}"));
                writer.WriteLine($"{form.Modifiers} object {wrap}{form.Suffix}{form.Generic}({ParameterList(wrapEntry.Parameters)}){form.Where} => new {type}(({names}) => {Cast(types, value)}resolve({names}));");
                break;
        }

        return (typeEntry, wrapEntry);
    }

    /// <summary>
    /// Writes the helpers that dispose an instance when a step after <c>new</c> throws. The entry has no callback, so an
    /// exception of the disposal is lost (Module.Output.spec, "Construction entry").
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="creations">The creation of each entry: an instance or a layer.</param>
    internal static void WriteDisposeLost(SourceWriter writer, IEnumerable<(Disposal Disposal, Creation Creation)> creations)
    {
        (Disposal Disposal, Creation Creation)[] disposed = [.. creations.Where(static c => c.Disposal != Disposal.None && c.Creation.HasStepsAfterNew)];
        bool sync = disposed.Any(static c => !c.Creation.HasAsyncMethod);
        bool async = disposed.Any(static c => c.Creation.HasAsyncMethod);
        if(sync)
        {
            writer.WriteLine();
            writer.WriteLine("private static void __DisposeLost(object instance)");
            writer.WriteLine('{');
            writer.WriteLine("    try");
            writer.WriteLine("    {");
            writer.WriteLine("        if(instance is global::System.IDisposable disposable)");
            writer.WriteLine("        {");
            writer.WriteLine("            disposable.Dispose();");
            writer.WriteLine("        }");
            writer.WriteLine("        else if(instance is global::System.IAsyncDisposable asyncDisposable)");
            writer.WriteLine("        {");
            writer.WriteLine("            // Not awaited: the exception of the task is observed and lost");
            writer.WriteLine($"            _ = asyncDisposable.DisposeAsync().AsTask().ContinueWith(static t => _ = t.Exception, global::System.Threading.CancellationToken.None, {TaskType}ContinuationOptions.OnlyOnFaulted | {TaskType}ContinuationOptions.ExecuteSynchronously, {TaskType}Scheduler.Default);");
            writer.WriteLine("        }");
            writer.WriteLine("    }");
            writer.WriteLine("    catch");
            writer.WriteLine("    {");
            writer.WriteLine("    }");
            writer.WriteLine('}');
        }

        if(async)
        {
            writer.WriteLine();
            writer.WriteLine($"private static async {TaskType} __DisposeLostAsync(object instance)");
            writer.WriteLine('{');
            writer.WriteLine("    try");
            writer.WriteLine("    {");
            writer.WriteLine("        if(instance is global::System.IAsyncDisposable asyncDisposable)");
            writer.WriteLine("        {");
            writer.WriteLine("            await asyncDisposable.DisposeAsync().ConfigureAwait(false);");
            writer.WriteLine("        }");
            writer.WriteLine("        else if(instance is global::System.IDisposable disposable)");
            writer.WriteLine("        {");
            writer.WriteLine("            disposable.Dispose();");
            writer.WriteLine("        }");
            writer.WriteLine("    }");
            writer.WriteLine("    catch");
            writer.WriteLine("    {");
            writer.WriteLine("    }");
            writer.WriteLine('}');
        }
    }
}
