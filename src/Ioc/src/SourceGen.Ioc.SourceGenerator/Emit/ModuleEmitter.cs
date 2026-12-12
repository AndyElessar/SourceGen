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
        writer.WriteLine($"partial class {plan.Module.Name}");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine(Hidden);
        writer.WriteLine(Experimental);
        writer.WriteLine("public static class __IocModule");
        writer.WriteLine('{');
        writer.Indentation++;
        for(int i = 0; i < plan.Entries.Length; i++)
        {
            if(i > 0)
            {
                writer.WriteLine();
            }

            WriteEntry(writer, plan.Entries[i]);
        }

        foreach(ModuleDecoratorEntry decorator in plan.Decorators)
        {
            writer.WriteLine();
            WriteDecoratorEntry(writer, decorator);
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
    private static void WriteEntry(SourceWriter writer, ModuleEntry entry)
    {
        ClosedDefinition definition = entry.Definition;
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

            parameters.Add($"{TypeNames.CSharp(dependency.Type)} a{position}");
        }

        string type = TypeNames.CSharp(definition.InstanceType);
        if(definition.HasAsyncCreation)
        {
            writer.WriteLine($"public static async {TaskType}<{type}> {entry.Name}({string.Join(", ", parameters)})");
        }
        else
        {
            writer.WriteLine($"public static {type} {entry.Name}({string.Join(", ", parameters)})");
        }

        writer.WriteLine('{');
        writer.Indentation++;
        CreationWriter.Write(
            writer,
            definition,
            declare: true,
            i => Argument(definition, i, parameter),
            (i, member) => definition.Dependencies[i].Optional == OptionalMode.KeepInitializer
                ? $"if(has{parameter[i]}) instance.{member} = a{parameter[i]};"
                : $"instance.{member} = a{parameter[i]};",
            definition.Disposal != Disposal.None);
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// Writes the decorator entry (Module.Output.spec, "Decorator entry"): one parameter for each dependency of the
    /// decorator, with the same rules as a construction entry. The inner parameter and the <c>[ServiceKey]</c> parameters
    /// are parameters too: the composition root passes the inner instance and the key.
    /// </summary>
    private static void WriteDecoratorEntry(SourceWriter writer, ModuleDecoratorEntry entry)
    {
        Decorator decorator = entry.Decorator;
        List<string> parameters = [];
        for(int i = 0; i < decorator.Dependencies.Length; i++)
        {
            Dependency dependency = decorator.Dependencies[i];
            if(dependency.Optional != OptionalMode.Required)
            {
                parameters.Add($"bool has{i}");
            }

            parameters.Add($"{TypeNames.CSharp(dependency.Type)} a{i}");
        }

        string type = TypeNames.CSharp(decorator.Type);
        if(decorator.IsAsync)
        {
            writer.WriteLine($"public static async {TaskType}<{type}> {entry.Name}({string.Join(", ", parameters)})");
        }
        else
        {
            writer.WriteLine($"public static {type} {entry.Name}({string.Join(", ", parameters)})");
        }

        writer.WriteLine('{');
        writer.Indentation++;
        CreationWriter.Write(
            writer,
            decorator,
            i => decorator.Dependencies[i].Optional == OptionalMode.Default
                ? $"has{i} ? a{i} : ({TypeNames.CSharp(decorator.Dependencies[i].Type)})({ContainerEmitter.DefaultValue(decorator.Dependencies[i])})"
                : $"a{i}",
            (i, member) => decorator.Dependencies[i].Optional == OptionalMode.KeepInitializer
                ? $"if(has{i}) instance.{member} = a{i};"
                : $"instance.{member} = a{i};",
            decorator.Disposal != Disposal.None);
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    private static string Argument(ClosedDefinition definition, int index, Dictionary<int, int> parameter)
    {
        Dependency dependency = definition.Dependencies[index];
        if(dependency.KeyMode == SiteKeyMode.ServiceKey)
        {
            // An optional [ServiceKey] of a definition without a key gets its default value
            return definition.Key is { } key ? ContainerEmitter.ServiceKeyArgument(key) : $"({TypeNames.CSharp(dependency.Type)})({ContainerEmitter.DefaultValue(dependency)})";
        }

        int position = parameter[index];
        return dependency.Optional == OptionalMode.Default
            ? $"has{position} ? a{position} : ({TypeNames.CSharp(dependency.Type)})({ContainerEmitter.DefaultValue(dependency)})"
            : $"a{position}";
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
