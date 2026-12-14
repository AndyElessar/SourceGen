using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>
/// An argument of an optional dependency of an entry (Module.Output.spec, "Construction entry"): the entry takes a flag
/// and the value. A value that a provider gives at run time is supplied only when it is not <see langword="null"/>.
/// </summary>
/// <param name="Value">The expression of the supplied value, or <see langword="null"/>.</param>
/// <param name="Provider">The expression that asks a provider for the value as <see cref="object"/>, or <see langword="null"/>.</param>
/// <param name="Flag">The expression of the flag of a supplied value, or <see langword="null"/> for <c>true</c>.</param>
internal readonly record struct EntryArgument(string? Value, string? Provider, string? Flag = null)
{
    /// <summary>Gets the argument of a dependency that is not supplied: the entry uses the default value or keeps the initializer.</summary>
    public static EntryArgument Missing => default;

    /// <summary>The argument of a dependency that is supplied.</summary>
    /// <param name="value">The expression of the value.</param>
    /// <returns>The argument.</returns>
    public static EntryArgument Supplied(string value) => new(value, null);

    /// <summary>The argument of a dependency that a provider gives at run time.</summary>
    /// <param name="get">The expression that returns the service as <see cref="object"/>.</param>
    /// <returns>The argument.</returns>
    public static EntryArgument FromProvider(string get) => new(null, get);

    /// <summary>
    /// The argument of a dependency whose flag and value come from the caller: a closing entry of a module passes its
    /// own parameters on to the generic entry of another module (Module.Output.spec, "Closing entry").
    /// </summary>
    /// <param name="flag">The expression of the flag.</param>
    /// <param name="value">The expression of the value.</param>
    /// <returns>The argument.</returns>
    public static EntryArgument Forwarded(string flag, string value) => new(value, null, flag);
}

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
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="definition">The closed definition.</param>
    /// <returns>The text.</returns>
    public static string Head(TypeWriter types, ClosedDefinition definition) => definition.Source.Kind switch
    {
        SourceKind.Factory when definition.IsAsyncFactory => $"await ({Member(types, definition.Source)}(",
        SourceKind.Factory => $"{Member(types, definition.Source)}(",
        SourceKind.Instance => Member(types, definition.Source),
        _ => $"new {types.CSharp(definition.InstanceType)}(",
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
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="source">The source.</param>
    /// <returns>The member access.</returns>
    public static string Member(TypeWriter types, DefinitionSource source)
    {
        // The generic entry of an open generic factory method passes its own type parameters (Module.Output.spec, "Construction entry")
        IEnumerable<TypeRef>? arguments = source.Arguments ?? (source.IsOpen ? Enumerable.Range(0, source.Arity).Select(static i => (TypeRef)new TypeParameterRef(i)) : null);
        return arguments is not null
            ? $"{types.CSharp(source.Type)}.{KeyNames.Identifier(source.Member)}<{string.Join(", ", arguments.Select(types.CSharp))}>"
            : $"{types.CSharp(source.Type)}.{KeyNames.Identifier(source.Member)}";
    }

    /// <summary>Writes the creation into the local <c>instance</c>.</summary>
    /// <param name="types">The writer of the types of the output.</param>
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
    /// <param name="optional">
    /// For an imported closed definition, the argument of each optional dependency. Without it, each one is supplied
    /// with <paramref name="argument"/>.
    /// </param>
    public static void Write(TypeWriter types, SourceWriter writer, ClosedDefinition definition, bool declare, Func<int, string> argument, Func<int, string, string?> assignment, bool disposeOnFailure, Func<int, EntryArgument>? optional = null)
    {
        if(definition.Creation is EntryCreation entry)
        {
            WriteEntry(types, writer, types.CSharp(definition.InstanceType), entry, declare, argument, optional ?? (i => EntryArgument.Supplied(argument(i))));
            return;
        }

        Write(types, writer, types.CSharp(definition.InstanceType), Head(types, definition), Close(definition), (SourceCreation)definition.Creation, declare, argument, assignment, disposeOnFailure);
    }

    /// <summary>
    /// Writes the call of the construction entry of an imported closed definition, or of the decorator entry of an
    /// imported decorator, into the local <c>instance</c> (Module.Output.spec, "How the importer uses entries"). A
    /// required dependency is one argument. An optional one is a flag and a value. The entry disposes the instance itself
    /// when a step after <c>new</c> throws, and it checks the result of a factory for <see langword="null"/>.
    /// </summary>
    private static void WriteEntry(TypeWriter types, SourceWriter writer, string instanceType, EntryCreation entry, bool declare, Func<int, string> argument, Func<int, EntryArgument> optional)
    {
        List<string> arguments = [];
        for(int i = 0; i < entry.Dependencies.Length; i++)
        {
            Dependency dependency = entry.Dependencies[i];
            if(dependency.Optional == OptionalMode.Required)
            {
                arguments.Add(argument(i));
                continue;
            }

            string type = types.CSharp(dependency.Type);
            EntryArgument value = optional(i);
            if(value.Provider is { } get)
            {
                // A local that already holds the result (an asynchronous layer) is tested directly
                string result = SyntaxFacts.IsValidIdentifier(get) ? get : $"o{i}";
                if(result != get)
                {
                    writer.WriteLine($"object? o{i} = {get};");
                }

                arguments.Add($"{result} is not null");
                arguments.Add($"{result} is {ContainerEmitter.PatternType(types, dependency)} v{i} ? ({type})v{i} : default({type})!");
            }
            else if(value.Value is { } supplied)
            {
                arguments.Add(value.Flag ?? "true");
                arguments.Add(supplied);
            }
            else
            {
                arguments.Add("false");
                arguments.Add($"default({type})!");
            }
        }

        // The generic entry of an open registration of the module gets the type arguments of the closed definition
        bool generic = entry.TypeArguments is not null;

        // An entry that returns object gives a type that the composition root can write through InternalsVisibleTo
        bool cast = entry.ReturnsObject && instanceType != "object";
        if(declare)
        {
            writer.WriteLine($"{instanceType} instance = {(cast ? "(" : string.Empty)}{(cast ? instanceType : string.Empty)}{(cast ? ")" : string.Empty)}{(entry.IsAsync ? "await " : string.Empty)}{types.CSharp(entry.Module)}.__IocModule.{entry.Entry}{(generic ? "<" : string.Empty)}{(generic ? string.Join(", ", entry.TypeArguments!.Select(types.CSharp)) : string.Empty)}{(generic ? ">" : string.Empty)}({string.Join(", ", arguments)}){(entry.IsAsync ? ".ConfigureAwait(false)" : string.Empty)};");
        }
        else
        {
            writer.WriteLine($"instance = {(cast ? "(" : string.Empty)}{(cast ? instanceType : string.Empty)}{(cast ? ")" : string.Empty)}{(entry.IsAsync ? "await " : string.Empty)}{types.CSharp(entry.Module)}.__IocModule.{entry.Entry}{(generic ? "<" : string.Empty)}{(generic ? string.Join(", ", entry.TypeArguments!.Select(types.CSharp)) : string.Empty)}{(generic ? ">" : string.Empty)}({string.Join(", ", arguments)}){(entry.IsAsync ? ".ConfigureAwait(false)" : string.Empty)};");
        }
    }

    /// <summary>Writes the creation of a decorator layer into the local <c>instance</c>, with the same steps.</summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="writer">The writer.</param>
    /// <param name="decorator">The decorator.</param>
    /// <param name="argument">The expression of the dependency at an index of <see cref="Decorator.Dependencies"/>.</param>
    /// <param name="assignment">The statement that assigns the dependency at an index to a member, or <see langword="null"/>.</param>
    /// <param name="disposeOnFailure">Whether a failure after <c>new</c> disposes the layer and throws again.</param>
    /// <param name="optional">
    /// For an imported decorator, the argument of each optional dependency. The inner parameter is always supplied
    /// (Module.Json.spec, "Decorators").
    /// </param>
    public static void Write(TypeWriter types, SourceWriter writer, Decorator decorator, Func<int, string> argument, Func<int, string, string?> assignment, bool disposeOnFailure, Func<int, EntryArgument>? optional = null)
    {
        if(decorator.Creation is EntryCreation entry)
        {
            WriteEntry(types, writer, types.CSharp(decorator.Type), entry, declare: true, argument, optional ?? (i => EntryArgument.Supplied(argument(i))));
            return;
        }

        Write(types, writer, types.CSharp(decorator.Type), $"new {types.CSharp(decorator.Type)}(", ")", (SourceCreation)decorator.Creation, true, argument, assignment, disposeOnFailure);
    }

    private static void Write(
        TypeWriter types,
        SourceWriter writer,
        string implementation,
        string head,
        string close,
        SourceCreation creation,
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
                writer.WriteLine($"{types.CSharp(parameters[i].Type)} arg{i} = {argument(i)};");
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
            writer.WriteLine($"{types.CSharp(dependency.Type)} m{index} = {argument(index)};");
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
