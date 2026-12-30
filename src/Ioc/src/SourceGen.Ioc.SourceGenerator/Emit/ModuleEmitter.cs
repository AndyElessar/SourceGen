using SourceGen.Ioc.Model;
using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Emit;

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

            WriteEntry(writer, plan.Entries[i], imported);
        }

        foreach(ModuleDecoratorEntry decorator in plan.Decorators)
        {
            writer.WriteLine();
            WriteDecoratorEntry(writer, decorator, imported);
        }

        foreach(ModuleTypeEntry entry in plan.Info.Types)
        {
            writer.WriteLine();
            if(imported.IsErased(entry.Type) && imported.HasEntry(entry.Type))
            {
                WriteForwardedTypeEntry(writer, entry, imported);
                continue;
            }

            WriteTypeEntry(writer, entry, entry switch
            {
                { Definition: { } owner, Decorator: { } decorator } => plan.Entries[owner].Decorators[decorator].TypeParameters,
                { Definition: { } owner } => plan.Entries[owner].Definition.TypeParameters,
                _ => null,
            });
        }

        WriteDisposeLost(writer, plan);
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
    /// Writes the construction entry (Module.Output.spec, "Construction entry"): one parameter for each required
    /// dependency, and a flag and a value for each optional one. The entry supplies the <c>[ServiceKey]</c> parameters.
    /// </summary>
    private static void WriteEntry(SourceWriter writer, ModuleEntry entry, TypeWriter imported)
    {
        ClosedDefinition definition = entry.Definition;
        ImmutableEquatableArray<string>? names = Names(definition.TypeParameters);
        TypeWriter types = definition.Creation is EntryCreation ? imported : Writer(names);
        string generic = TypeParameterList(names);
        string where = WhereClauses(definition.TypeParameters, names);
        int[] dependencies = [.. ModuleBuilder.EntryDependencies(definition)];
        Dictionary<int, int> parameter = [];
        List<string> parameters = [];
        foreach(int index in dependencies)
        {
            Dependency dependency = definition.Dependencies[index];
            int position = parameter.Count;
            parameter[index] = position;
            if(dependency.Optional != OptionalMode.Required)
            {
                parameters.Add($"bool has{position}");
            }

            parameters.Add($"{Erased(types, dependency.Type)}{(IsAnnotated(dependency) ? "?" : "")} a{position}");
        }

        string type = Erased(types, definition.InstanceType);
        if(definition.HasAsyncCreation)
        {
            writer.WriteLine($"public static async {TaskType}<{type}> {entry.Name}{generic}({string.Join(", ", parameters)}){where}");
        }
        else
        {
            writer.WriteLine($"public static {type} {entry.Name}{generic}({string.Join(", ", parameters)}){where}");
        }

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
    }

    /// <summary>
    /// Writes the decorator entry (Module.Output.spec, "Decorator entry"): one parameter for each dependency of the
    /// decorator, with the same rules as a construction entry. The inner parameter and the <c>[ServiceKey]</c> parameters
    /// are parameters too: the composition root passes the inner instance and the key. The entry of a generic decorator
    /// is a generic method with the type parameters and the constraints of the decorator.
    /// </summary>
    private static void WriteDecoratorEntry(SourceWriter writer, ModuleDecoratorEntry entry, TypeWriter imported)
    {
        // The unbound generic of a generic decorator is written with its type parameters
        Decorator decorator = entry.Decorator.TypeParameters is { } typeParameters
            ? entry.Decorator with { Type = entry.Decorator.Type with { Arguments = Enumerable.Range(0, typeParameters.Length).Select(static i => (TypeRef)new TypeParameterRef(i)).ToImmutableEquatableArray() } }
            : entry.Decorator;
        ImmutableEquatableArray<string>? names = Names(decorator.TypeParameters);
        TypeWriter types = decorator.Creation is EntryCreation ? imported : Writer(names);
        string generic = TypeParameterList(names);
        string where = WhereClauses(decorator.TypeParameters, names);
        List<string> parameters = [];
        for(int i = 0; i < decorator.Dependencies.Length; i++)
        {
            Dependency dependency = decorator.Dependencies[i];
            if(dependency.Optional != OptionalMode.Required)
            {
                parameters.Add($"bool has{i}");
            }

            parameters.Add($"{Erased(types, dependency.Type)}{(IsAnnotated(dependency) ? "?" : "")} a{i}");
        }

        string type = Erased(types, decorator.Type);
        if(decorator.IsAsync)
        {
            writer.WriteLine($"public static async {TaskType}<{type}> {entry.Name}{generic}({string.Join(", ", parameters)}){where}");
        }
        else
        {
            writer.WriteLine($"public static {type} {entry.Name}{generic}({string.Join(", ", parameters)}){where}");
        }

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
    }

    private static string Argument(TypeWriter types, ClosedDefinition definition, int index, Dictionary<int, int> parameter)
    {
        Dependency dependency = definition.Dependencies[index];
        if(dependency.KeyMode == SiteKeyMode.ServiceKey)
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
    /// The writer of the types of an entry: an entry of an open registration or of a generic decorator writes its type
    /// parameters with their positional names.
    /// </summary>
    private static TypeWriter Writer(ImmutableEquatableArray<string>? names)
        => names is null ? TypeWriter.Plain : TypeWriter.Generic(names);

    /// <summary>The list of the type parameters of a generic entry, for example <c>&lt;__T0, __T1&gt;</c>, or the empty string.</summary>
    private static string TypeParameterList(ImmutableEquatableArray<string>? names)
        => names is null ? string.Empty : $"<{string.Join(", ", names)}>";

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
    private static string WhereClauses(ImmutableEquatableArray<ModuleTypeParameter>? parameters, ImmutableEquatableArray<string>? names)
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
    private static void WriteForwardedTypeEntry(SourceWriter writer, ModuleTypeEntry entry, TypeWriter imported)
    {
        writer.WriteLine($"public static global::System.Type {entry.Entry}() => {imported.TypeOf(entry.Type)};");
        if(entry.Wrap is not { } wrap)
        {
            return;
        }

        writer.WriteLine();
        if(WrapperRequest.ElementOf(entry.Type) is { } element)
        {
            writer.WriteLine($"public static object {wrap}(global::System.ReadOnlySpan<{Erased(imported, element)}> items) => {imported.Wrap(entry.Type, "items")};");
            return;
        }

        NamedTypeRef named = (NamedTypeRef)entry.Type;
        ImmutableEquatableArray<TypeRef> arguments = named.Arguments!;
        TypeRef value = arguments[^1];
        switch(named.MetadataName)
        {
            case "System.Lazy`1":
                writer.WriteLine($"public static object {wrap}(global::System.Func<{Erased(imported, value)}> resolve, global::System.Threading.LazyThreadSafetyMode mode) => {imported.Wrap(entry.Type, "resolve, mode")};");
                break;
            case "System.Threading.Tasks.Task`1":
                writer.WriteLine($"public static object {wrap}(global::System.Threading.Tasks.Task<{Erased(imported, value)}> task) => {imported.Wrap(entry.Type, "task")};");
                break;
            case Analysis.TaskCollectionTypes.StandInName:
                writer.WriteLine($"public static object {wrap}(object task) => {imported.Wrap(entry.Type, "task")};");
                break;
            case "System.Collections.Generic.KeyValuePair`2":
                writer.WriteLine($"public static object {wrap}({Erased(imported, arguments[0])} key, {Erased(imported, value)} value) => {imported.Wrap(entry.Type, $"{Restored(imported, arguments[0], "key")}, {Restored(imported, value, "value")}")};");
                break;
            case "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.IReadOnlyDictionary`2" or "System.Collections.Generic.Dictionary`2":
                string pair = $"global::System.Collections.Generic.KeyValuePair<{Erased(imported, arguments[0])}, {Erased(imported, value)}>";
                string taken = $"global::System.Collections.Generic.KeyValuePair<{imported.CSharp(arguments[0])}, {imported.CSharp(value)}>";
                if(pair == taken)
                {
                    writer.WriteLine($"public static object {wrap}(global::System.ReadOnlySpan<{pair}> items) => {imported.Wrap(entry.Type, "items")};");
                    break;
                }

                // The entry of the other module takes the pairs with the part that only this module erases
                writer.WriteLine($"public static object {wrap}(global::System.ReadOnlySpan<{pair}> items)");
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
                writer.WriteLine($"public static object {wrap}(global::System.Func<{given}> resolve) => {imported.Wrap(entry.Type, passed)};");
                break;
        }
    }

    /// <summary>
    /// Writes the type entry of an inaccessible type, and its wrapper entry for a wrapper type and for the stand-in
    /// <c>IocTask&lt;X&gt;</c> (Module.Output.spec, "Type entry and wrapper entry"). A wrapper entry takes the inner value after erasure and returns <see cref="object"/>.
    /// </summary>
    private static void WriteTypeEntry(SourceWriter writer, ModuleTypeEntry entry, ImmutableEquatableArray<ModuleTypeParameter>? owner)
    {
        // An entry that belongs to an open registration is generic, with its type parameters and constraints
        ImmutableEquatableArray<string>? typeParameters = Names(owner);
        TypeWriter types = Writer(typeParameters);
        string generic = TypeParameterList(typeParameters);
        string where = WhereClauses(owner, typeParameters);
        string type = types.CSharp(entry.Type);
        writer.WriteLine($"public static global::System.Type {entry.Entry}{generic}(){where} => typeof({type});");
        if(entry.Wrap is not { } wrap)
        {
            return;
        }

        writer.WriteLine();
        if(WrapperRequest.ElementOf(entry.Type) is { } element)
        {
            // Each collection type and an array: the container supplies all of them as an array
            writer.WriteLine($"public static object {wrap}{generic}(global::System.ReadOnlySpan<{Erased(types, element)}> items){where}");
            writer.WriteLine('{');
            writer.WriteLine($"    {types.CSharp(element)}[] array = new {types.CSharp(element)}[items.Length];");
            writer.WriteLine("    for(int i = 0; i < items.Length; i++)");
            writer.WriteLine("    {");
            writer.WriteLine($"        array[i] = {Restored(types, element, "items[i]")};");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    return array;");
            writer.WriteLine('}');
            return;
        }

        NamedTypeRef named = (NamedTypeRef)entry.Type;
        ImmutableEquatableArray<TypeRef> arguments = named.Arguments!;
        TypeRef value = arguments[^1];
        switch(named.MetadataName)
        {
            case "System.Lazy`1":
                // The composition root gives the mode, as for an accessible type (Container.Output.spec, "Wrapper types")
                writer.WriteLine($"public static object {wrap}{generic}(global::System.Func<{Erased(types, value)}> resolve, global::System.Threading.LazyThreadSafetyMode mode){where} => new {type}(() => {Restored(types, value, "resolve()")}, mode);");
                break;
            case "System.Threading.Tasks.Task`1":
                // A completed task needs no state machine
                writer.WriteLine($"public static object {wrap}{generic}(global::System.Threading.Tasks.Task<{Erased(types, value)}> task){where}");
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
                writer.WriteLine($"public static object {wrap}{generic}(object task){where} => new {type}((global::System.Threading.Tasks.Task<{types.CSharp(value)}>)task);");
                break;
            case "System.Collections.Generic.KeyValuePair`2":
                writer.WriteLine($"public static object {wrap}{generic}({Erased(types, arguments[0])} key, {Erased(types, value)} value){where} => new {type}({Restored(types, arguments[0], "key")}, {Restored(types, value, "value")});");
                break;
            case "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.IReadOnlyDictionary`2" or "System.Collections.Generic.Dictionary`2":
                // Each dictionary type: the container supplies all of them as Dictionary<TKey, T>
                string pair = $"global::System.Collections.Generic.KeyValuePair<{Erased(types, arguments[0])}, {Erased(types, value)}>";
                writer.WriteLine($"public static object {wrap}{generic}(global::System.ReadOnlySpan<{pair}> items){where}");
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
                writer.WriteLine($"public static object {wrap}{generic}(global::System.Func<{string.Join(", ", arguments.Select(a => Erased(types, a)))}> resolve){where} => new {type}(({names}) => {Cast(types, value)}resolve({names}));");
                break;
        }
    }

    /// <summary>
    /// Writes the helpers that dispose an instance when a step after <c>new</c> throws. The entry has no callback, so an
    /// exception of the disposal is lost (Module.Output.spec, "Construction entry").
    /// </summary>
    private static void WriteDisposeLost(SourceWriter writer, ModulePlan plan)
    {
        // The creation of each entry: an instance or a layer
        IEnumerable<(Disposal Disposal, Creation Creation)> creations = plan.Entries.Select(static e => (e.Definition.Disposal, e.Definition.Creation))
            .Concat(plan.Decorators.Select(static d => (d.Decorator.Disposal, d.Decorator.Creation)));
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
