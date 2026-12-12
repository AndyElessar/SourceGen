using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// Writes the steps that create an instance of a closed definition (Annotations.spec, "Order"): <c>new</c> with the
/// constructor arguments and the object initializer, the assignments, and the injection methods. The container and the
/// service collection extension give the expression of each argument.
/// </summary>
internal static class CreationWriter
{
    /// <summary>
    /// The start of the creation expression, up to the opening parenthesis of the arguments: <c>new Impl(</c>, or the
    /// call of the factory method. For an instance, the read of the static member: it has no arguments. The call of an
    /// asynchronous factory is awaited: the caller writes it in an <c>async</c> method. Each argument is evaluated
    /// before that await (Container.Output.spec, "Asynchronous closed definitions").
    /// </summary>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The text.</returns>
    public static string Head(ClosedDefinition definition) => definition.Source.Kind switch
    {
        SourceKind.Factory when definition.IsAsyncFactory => $"await ({Member(definition.Source)}(",
        SourceKind.Factory => $"{Member(definition.Source)}(",
        SourceKind.Instance => Member(definition.Source),
        _ => $"new {TypeNames.CSharp(definition.InstanceType)}(",
    };

    /// <summary>
    /// The end of the creation expression after the arguments: the closing parenthesis, and for a factory or an instance
    /// the check for <see langword="null"/> (Container.Output.spec, "Resolution of a closed definition";
    /// ServiceCollection.Output.spec, "Creation method"; ADR IocRewrite/0021).
    /// </summary>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The text.</returns>
    public static string Close(ClosedDefinition definition) => definition.Source.Kind switch
    {
        // An asynchronous factory can return no task, or a task whose result is null
        SourceKind.Factory when definition.IsAsyncFactory => $") ?? throw {ReturnedNull(definition)}).ConfigureAwait(false) ?? throw {ReturnedNull(definition)}",
        SourceKind.Factory => $") ?? throw {ReturnedNull(definition)}",
        SourceKind.Instance => $" ?? throw new global::System.InvalidOperationException({SymbolDisplay.FormatLiteral($"Instance '{KeyNames.Definition(definition)}' is null.", quote: true)})",
        _ => ")",
    };

    private static string ReturnedNull(ClosedDefinition definition)
        => $"new global::System.InvalidOperationException({SymbolDisplay.FormatLiteral($"Factory '{KeyNames.Definition(definition)}' returned null.", quote: true)})";

    /// <summary>
    /// The static member of a factory or an instance: the containing type and the name, with the type arguments of a
    /// derived registration of a generic factory method.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <returns>The member access.</returns>
    public static string Member(DefinitionSource source)
        => source.Arguments is { } arguments
            ? $"{TypeNames.CSharp(source.Type)}.{KeyNames.Identifier(source.Member)}<{string.Join(", ", arguments.Select(TypeNames.CSharp))}>"
            : $"{TypeNames.CSharp(source.Type)}.{KeyNames.Identifier(source.Member)}";

    /// <summary>Writes the creation into the local <c>instance</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="definition">The closed definition.</param>
    /// <param name="declare">Whether to declare the local <c>instance</c>.</param>
    /// <param name="argument">The expression of the dependency at an index of <see cref="ClosedDefinition.Dependencies"/>.</param>
    /// <param name="assignment">
    /// The statement that assigns the dependency at an index to a member, or <see langword="null"/> to keep the initializer.
    /// </param>
    /// <param name="disposeOnFailure">
    /// Whether a failure after <c>new</c> disposes the instance and throws again (Container.Output.spec and
    /// ServiceCollection.Output.spec, "Failure during creation"). The caller has the helper <c>__DisposeLost</c>, or
    /// <c>__DisposeLostAsync</c> for an asynchronous closed definition, whose creation is written in an <c>async</c> method.
    /// </param>
    public static void Write(SourceWriter writer, ClosedDefinition definition, bool declare, Func<int, string> argument, Func<int, string, string?> assignment, bool disposeOnFailure)
        => Write(writer, TypeNames.CSharp(definition.InstanceType), Head(definition), Close(definition), definition.Creation, declare, argument, assignment, disposeOnFailure);

    /// <summary>Writes the creation of a decorator layer into the local <c>instance</c>, with the same steps.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="decorator">The decorator.</param>
    /// <param name="argument">The expression of the dependency at an index of <see cref="Decorator.Dependencies"/>.</param>
    /// <param name="assignment">The statement that assigns the dependency at an index to a member, or <see langword="null"/>.</param>
    /// <param name="disposeOnFailure">Whether a failure after <c>new</c> disposes the layer and throws again.</param>
    public static void Write(SourceWriter writer, Decorator decorator, Func<int, string> argument, Func<int, string, string?> assignment, bool disposeOnFailure)
        => Write(writer, TypeNames.CSharp(decorator.Type), $"new {TypeNames.CSharp(decorator.Type)}(", ")", decorator.Creation, true, argument, assignment, disposeOnFailure);

    private static void Write(
        SourceWriter writer,
        string implementation,
        string head,
        string close,
        Creation creation,
        bool declare,
        Func<int, string> argument,
        Func<int, string, string?> assignment,
        bool disposeOnFailure)
    {
        ImmutableEquatableArray<Dependency> parameters = creation.ConstructorParameters;
        ImmutableEquatableArray<InjectedMember> members = creation.Members;

        // A parameter by reference gets a local variable, passed with "in"
        for(int i = 0; i < parameters.Length; i++)
        {
            if(parameters[i].ByReference)
            {
                writer.WriteLine($"{TypeNames.CSharp(parameters[i].Type)} arg{i} = {argument(i)};");
            }
        }

        InjectedMember[] initializers = [.. members.Where(static m => m.Kind == MemberKind.Initializer)];
        string end = initializers.Length == 0 ? ";" : string.Empty;
        string open = parameters.Length == 0 ? close : string.Empty;
        if(declare)
        {
            writer.WriteLine($"{implementation} instance = {head}{open}{(parameters.Length == 0 ? end : string.Empty)}");
        }
        else
        {
            writer.WriteLine($"instance = {head}{open}{(parameters.Length == 0 ? end : string.Empty)}");
        }

        if(parameters.Length > 0)
        {
            writer.Indentation++;
            for(int i = 0; i < parameters.Length; i++)
            {
                bool last = i == parameters.Length - 1;
                if(parameters[i].ByReference)
                {
                    writer.WriteLine($"in arg{i}{(last ? close : ",")}{(last ? end : string.Empty)}");
                }
                else
                {
                    writer.WriteLine($"{argument(i)}{(last ? close : ",")}{(last ? end : string.Empty)}");
                }
            }

            writer.Indentation--;
        }

        int index = parameters.Length;
        if(initializers.Length > 0)
        {
            writer.WriteLine('{');
            writer.Indentation++;
            foreach(InjectedMember member in initializers)
            {
                writer.WriteLine($"{member.Name} = {argument(index++)},");
            }

            writer.Indentation--;
            writer.WriteLine("};");
        }

        if(members.All(static m => m.Kind == MemberKind.Initializer))
        {
            return;
        }

        if(disposeOnFailure)
        {
            writer.WriteLine();
            writer.WriteLine("try");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        foreach(InjectedMember member in members.Where(static m => m.Kind == MemberKind.Assignment))
        {
            if(assignment(index++, member.Name) is { } statement)
            {
                writer.WriteLine(statement);
            }
        }

        foreach(InjectedMember member in members.Where(static m => m.Kind == MemberKind.Method))
        {
            int count = member.Dependencies.Length;
            if(count == 0)
            {
                writer.WriteLine($"instance.{member.Name}();");
                continue;
            }

            writer.WriteLine($"instance.{member.Name}(");
            writer.Indentation++;
            for(int i = 0; i < count; i++)
            {
                writer.WriteLine($"{argument(index++)}{(i < count - 1 ? "," : ");")}");
            }

            writer.Indentation--;
        }

        // An asynchronous method resolves all its dependencies before the first await: after an await, the scope can
        // already be disposed (ADR IocRewrite/0008). The methods are awaited one at a time (Annotations.spec, "Order")
        InjectedMember[] asyncMethods = [.. members.Where(static m => m.Kind == MemberKind.AsyncMethod)];
        int first = index;
        foreach(Dependency dependency in asyncMethods.SelectMany(static m => m.Dependencies))
        {
            writer.WriteLine($"{TypeNames.CSharp(dependency.Type)} m{index} = {argument(index)};");
            index++;
        }

        foreach(InjectedMember member in asyncMethods)
        {
            writer.WriteLine($"await instance.{member.Name}({string.Join(", ", Enumerable.Range(first, member.Dependencies.Length).Select(static i => $"m{i}"))}).ConfigureAwait(false);");
            first += member.Dependencies.Length;
        }

        if(disposeOnFailure)
        {
            // The instance is not stored, so nothing else disposes it. The helper decides where an exception of the disposal goes
            writer.Indentation--;
            writer.WriteLine('}');
            writer.WriteLine("catch");
            writer.WriteLine('{');
            if(asyncMethods.Length > 0)
            {
                // An asynchronous method can wait, so the disposal follows the rules of DisposeAsync
                writer.WriteLine("    await __DisposeLostAsync(instance).ConfigureAwait(false);");
            }
            else
            {
                writer.WriteLine("    __DisposeLost(instance);");
            }

            writer.WriteLine("    throw;");
            writer.WriteLine('}');
            writer.WriteLine();
        }
    }
}
