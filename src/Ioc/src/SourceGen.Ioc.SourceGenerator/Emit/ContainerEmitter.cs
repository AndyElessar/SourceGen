using SourceGen.Ioc.Analysis;
using SourceGen.Ioc.Model;
using SourceGen.Ioc.Parse;

namespace SourceGen.Ioc.Emit;

/// <summary>Generates the container (Container.Output.spec).</summary>
internal static class ContainerEmitter
{
    private const string ServiceProvider = "global::System.IServiceProvider";
    private const string DependencyInjection = "global::Microsoft.Extensions.DependencyInjection";

    /// <summary>
    /// The part of <c>IsKeyedService</c> that reads the keyed lookup table. With <c>AnyKey</c>, an entry of the table
    /// does not count: for one service it throws.
    /// </summary>
    private const string KeyedEntryNotAnyKey = $"(!global::System.Object.ReferenceEquals(serviceKey, {DependencyInjection}.KeyedService.AnyKey) && __keyedLookup.ContainsKey((serviceType, serviceKey)))";

    /// <summary>The same part for a container that has a collection of pairs or a dictionary for all keyed registrations.</summary>
    private const string KeyedEntryOrAllKeyed = $"(global::System.Object.ReferenceEquals(serviceKey, {DependencyInjection}.KeyedService.AnyKey) ? __allKeyed.Contains(serviceType) : __keyedLookup.ContainsKey((serviceType, serviceKey)))";
    private const string Lock = "global::System.Threading.Lock";
    private const string Exception = "global::System.Exception";
    private const string ExceptionList = "global::System.Collections.Generic.List<global::System.Exception>";
    private const string InvalidOperation = "global::System.InvalidOperationException";
    private const string Interlocked = "global::System.Threading.Interlocked";
    private const string Volatile = "global::System.Threading.Volatile";
    private const string Report = "global::SourceGen.Ioc.IocContainerGlobalOptions.OnDisposeException?.Invoke";

    /// <summary>The values of <c>ThreadSafeStrategy</c>.</summary>
    private const int StrategyNone = 0;
    private const int StrategyLock = 1;

    /// <summary>The flags of <c>EagerResolveOptions</c>.</summary>
    private const int EagerSingleton = 1;
    private const int EagerScoped = 2;

    /// <summary>Generates the source of the partial container class.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The source.</returns>
    public static string Generate(ContainerPlan plan)
    {
        ContainerModel container = plan.Container;

        // A derived registration that the container closes through an accept entry of a module is handled as an imported
        // instance definition: its entries are in a nested class of the container (Module.Output.spec, "Closing by the
        // composition root")
        VisitorEntries? visitors = VisitorEntries.Create(container.Type, plan.Definitions.Select(static d => d.Definition), plan.TaskCollections);
        if(visitors is not null)
        {
            plan = plan with { Definitions = plan.Definitions.Select((d, i) => d with { Definition = visitors.Definitions[i] }).ToImmutableEquatableArray() };
        }

        // An imported type that this assembly cannot write is erased to object (Container.Output.spec, "Imported instance definitions")
        TypeWriter types = TypeWriter.For(container.Type.Assembly, plan.Definitions.Select(static d => d.Definition), plan.DemandTypeEntries);
        string self = types.CSharp(container.Type);
        using SourceWriter writer = new();
        GeneratedFile.WriteHeader(writer);
        writer.WriteLine();
        if(container.Namespace is not null)
        {
            writer.WriteLine($"namespace {container.Namespace};");
            writer.WriteLine();
        }

        foreach(ContainingType outer in container.ContainingTypes)
        {
            writer.WriteLine($"partial {outer.Keyword} {KeyNames.Identifier(outer.Name)}");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        writer.WriteLine($"partial class {KeyNames.Identifier(container.Name)} : global::SourceGen.Ioc.IIocContainer, global::Microsoft.Extensions.DependencyInjection.IServiceScope");
        writer.WriteLine('{');
        writer.Indentation++;

        WriteState(types, writer, plan, self);
        WriteConstructors(writer, plan, self);
        for(int i = 0; i < plan.Definitions.Length; i++)
        {
            WriteResolver(types, writer, plan, i, self);
            WriteChains(types, writer, plan, i, self);
        }

        foreach(CollectionPlan collection in plan.Collections)
        {
            WriteCollection(types, writer, plan, collection);
        }

        // Func<A..., T> and Func<A..., Task<T>> share one creation method
        HashSet<string> createWith = [];
        foreach(WrapperPlan wrapper in plan.Wrappers)
        {
            if(wrapper.Mapping is not null && createWith.Add(CreateWith(plan, wrapper)))
            {
                WriteCreateWith(types, writer, plan, wrapper, self);
            }

            WriteWrapper(types, writer, plan, wrapper, self);
        }

        foreach(PairPlan pair in plan.Pairs)
        {
            WritePair(types, writer, plan, pair);
        }

        foreach(KeyedCollectionPlan keyed in plan.KeyedCollections)
        {
            WriteKeyed(types, writer, plan, keyed);
        }

        WriteAccessors(types, writer, plan);
        WriteLookup(types, writer, plan, self);
        WriteServiceProvider(
            writer,
            self,
            plan.Container.IntegrateServiceProvider,
            plan.KeyedCollections.Any(static k => k.Key is null),
            plan.Lookup.Any(e => e.Key is null && IsAsyncOnly(plan, e)),
            plan.Lookup.Any(e => e.Key is not null && IsAsyncOnly(plan, e)));
        WriteDisposal(types, writer, plan);
        WriteHelpers(types, writer, plan);
        visitors?.Write(writer);

        writer.Indentation--;
        writer.WriteLine('}');
        foreach(ContainingType _ in container.ContainingTypes)
        {
            writer.Indentation--;
            writer.WriteLine('}');
        }

        return writer.ToString();
    }

    private static string Field(ClosedDefinition definition) => GeneratedNames.For("__f_", definition);

    private static string LockField(ClosedDefinition definition) => GeneratedNames.For("__lock_", definition);

    /// <summary>
    /// The lock of another object that the container keeps for a Singleton closed definition, named after the field of
    /// that object: the outermost layer of a decorator chain, or the <c>Task&lt;S&gt;</c> of a service type. Each such
    /// object has a lock of its own (Container.Output.spec, "Thread safety").
    /// </summary>
    private static string LockOf(string field) => $"__lockOf{field[1..]}";

    private static string Get(ClosedDefinition definition) => GeneratedNames.For("__Get_", definition);

    private static string Create(ClosedDefinition definition) => GeneratedNames.For("__Create_", definition);

    private static string Chain(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__Chain_", definition, serviceType);

    private static string Decorate(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__Decorate_", definition, serviceType);

    private static string Layer(ClosedDefinition definition, TypeRef serviceType, int layer) => GeneratedNames.ForChain($"__Layer{layer}_", definition, serviceType);

    private static string LayerField(ClosedDefinition definition, TypeRef serviceType, int layer) => GeneratedNames.ForChain($"__c{layer}_", definition, serviceType);

    private const string TaskType = "global::System.Threading.Tasks.Task";

    private static string CreateAsync(ClosedDefinition definition) => GeneratedNames.For("__CreateAsync_", definition);

    private static string TaskOf(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__Task_", definition, serviceType);

    private static string TaskField(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__t_", definition, serviceType);

    private static string DecorateAsync(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__DecorateAsync_", definition, serviceType);

    /// <summary>
    /// The projection of the task of an instance to the <c>Task&lt;S&gt;</c> of a service type. An implementation type
    /// converts through the constraint of <c>__Cast</c>. The result of an asynchronous factory converts with the static
    /// cast that a synchronous factory has: a service type from <c>ServiceTypes</c> is not always a base of the result
    /// type, and the cast then runs at run time (Container.Output.spec, "Service types").
    /// </summary>
    internal static string Projection(TypeWriter types, ClosedDefinition definition, TypeRef serviceType, string task)
        => IsIdentity(types, definition, serviceType) ? task
            : CastsWithDelegate(types, definition)
            ? $"__Cast<{types.CSharp(definition.InstanceType)}, {types.CSharp(serviceType)}>({task}, static r => ({types.CSharp(serviceType)})r)"
            : $"__Cast<{types.CSharp(definition.InstanceType)}, {types.CSharp(serviceType)}>({task})";

    /// <summary>
    /// Whether the projection casts with a delegate: the result of an asynchronous factory, and an erased instance type,
    /// whose type is <see cref="object"/> and has no constraint to the service type.
    /// </summary>
    internal static bool CastsWithDelegate(TypeWriter types, ClosedDefinition definition) => definition.IsAsyncFactory || types.IsErased(definition.InstanceType);

    /// <summary>Whether the projection keeps the task: the instance type and the service type are both erased to <see cref="object"/>.</summary>
    internal static bool IsIdentity(TypeWriter types, ClosedDefinition definition, TypeRef serviceType) => types.IsErased(serviceType) && types.IsErased(definition.InstanceType);

    private static string ErasedTask(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__ErasedTask_", definition, serviceType);

    private static string ErasedTaskField(ClosedDefinition definition, TypeRef serviceType) => GeneratedNames.ForChain("__et_", definition, serviceType);

    /// <summary>
    /// The erased service types of an asynchronous closed definition, the instance type included. The container keeps
    /// their tasks as tasks of <see cref="object"/>, and gives each one out as the real <c>Task&lt;S&gt;</c> that the wrapper
    /// entry of the module creates.
    /// </summary>
    private static IEnumerable<TypeRef> ErasedTasks(TypeWriter types, ClosedDefinition definition)
        => definition.IsAsync ? definition.ServiceTypes.Where(types.IsErased) : [];

    /// <summary>Writes the <c>__Cast</c> that converts the result of a task with a delegate (see <see cref="Projection"/>).</summary>
    internal static void WriteCastWith(SourceWriter writer)
        => writer.WriteLine($"private static async {TaskType}<TService> __Cast<TInstance, TService>({TaskType}<TInstance> task, global::System.Func<TInstance, TService> cast) => cast(await task.ConfigureAwait(false));");

    /// <summary>
    /// The service types of an asynchronous closed definition whose <c>Task&lt;S&gt;</c> is a projection of the task of the
    /// instance (Container.Output.spec, "Asynchronous closed definitions"): each one but the instance type itself.
    /// </summary>
    private static IEnumerable<TypeRef> Projections(ClosedDefinition definition)
        => definition.IsAsync ? definition.ServiceTypes.Where(s => !s.Equals(definition.InstanceType)) : [];

    /// <summary>
    /// The projections that keep their task in a field: an erased service type without a decorator chain keeps only its
    /// <c>Task&lt;S&gt;</c> (see <see cref="ErasedTasks"/>).
    /// </summary>
    private static IEnumerable<TypeRef> StoredProjections(TypeWriter types, ClosedDefinition definition)
        => Projections(definition).Where(s => definition.ChainOf(s).Length > 0 || !types.IsErased(s));

    /// <summary>
    /// Whether the disposal removes the cached <c>Task&lt;S&gt;</c> of a service type of an asynchronous closed definition:
    /// it does when it disposes the result of the task. The result is the outermost layer of the decorator chain of the
    /// service type, or the instance (Container.Output.spec, "After disposal, and concurrency").
    /// </summary>
    private static bool IsRemovedAtDisposal(ClosedDefinition definition, TypeRef serviceType)
    {
        int[] chain = definition.ChainOf(serviceType);
        return (chain.Length > 0 ? definition.Decorators[chain[0]].Disposal : definition.Disposal) != Disposal.None;
    }

    /// <summary>The fields of the cached tasks of a closed definition that the disposal removes (see <see cref="IsRemovedAtDisposal"/>).</summary>
    private static IEnumerable<string> RemovedTasks(TypeWriter types, ClosedDefinition definition)
        => StoredProjections(types, definition).Where(s => IsRemovedAtDisposal(definition, s)).Select(s => TaskField(definition, s))
            .Concat(ErasedTasks(types, definition).Where(s => IsRemovedAtDisposal(definition, s)).Select(s => ErasedTaskField(definition, s)));

    /// <summary>
    /// The expression of the <c>Task&lt;S&gt;</c> of a service type of an asynchronous closed definition: the task of the
    /// instance, or its projection.
    /// </summary>
    private static string ServiceTask(TypeWriter types, ContainerPlan plan, int target, TypeRef serviceType, string owner)
    {
        ClosedDefinition definition = plan.Definitions[target].Definition;
        return types.IsErased(serviceType) ? $"{owner}{ErasedTask(definition, serviceType)}()"
            : serviceType.Equals(definition.InstanceType) ? $"{owner}{Get(definition)}()"
            : $"{owner}{TaskOf(definition, serviceType)}()";
    }

    /// <summary>
    /// Writes the real <c>Task&lt;S&gt;</c> of each erased service type of an asynchronous closed definition (see
    /// <see cref="ErasedTasks"/>). For a Singleton or a Scoped it is created one time, so all requests get the same
    /// <c>Task&lt;S&gt;</c> (Container.Output.spec, "Asynchronous closed definitions").
    /// </summary>
    private static void WriteErasedTasks(TypeWriter types, SourceWriter writer, ContainerPlan plan, ClosedDefinition definition)
    {
        bool stored = IsStored(definition, definition.Lifetime);
        string owner = definition.Lifetime == Lifetime.Singleton ? "__singletons." : string.Empty;
        foreach(TypeRef serviceType in ErasedTasks(types, definition))
        {
            // A service type without a chain has no projection of its own: the erased task keeps the projection
            string inner = definition.ChainOf(serviceType).Length > 0 ? $"{TaskOf(definition, serviceType)}()" : Projection(types, definition, serviceType, $"{Get(definition)}()");
            string wrapped = types.WrapTask(serviceType, inner);
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            if(!stored)
            {
                writer.WriteLine($"private object {ErasedTask(definition, serviceType)}() => {wrapped};");
                continue;
            }

            string create = GeneratedNames.ForChain("__CreateErasedTask_", definition, serviceType);
            writer.WriteLine($"private object {ErasedTask(definition, serviceType)}() => {owner}{ErasedTaskField(definition, serviceType)} ?? {create}();");
            WriteCreateTask(writer, plan, definition, serviceType, "object", create, ErasedTaskField(definition, serviceType), wrapped, checkRoot: false);
        }
    }

    /// <summary>The service types of a closed definition that have a decorator chain, each with the indexes of its decorators, the outermost layer first.</summary>
    internal static IEnumerable<(TypeRef ServiceType, int[] Chain)> Chains(ClosedDefinition definition)
        => definition.Decorators.Length == 0
            ? []
            : definition.ServiceTypes.Skip(1).Select(s => (s, definition.ChainOf(s))).Where(static c => c.Item2.Length > 0);

    /// <summary>
    /// The expression of a service type of a closed definition (Container.Output.spec, "Service types"): the outermost
    /// layer of its decorator chain, or the implementation instance with a static cast.
    /// </summary>
    private static string Service(TypeWriter types, ContainerPlan plan, int target, TypeRef serviceType, string owner)
    {
        ClosedDefinition definition = plan.Definitions[target].Definition;
        return definition.ChainOf(serviceType).Length > 0
            ? $"{owner}{Chain(definition, serviceType)}()"
            : $"({types.CSharp(serviceType)}){owner}{Get(definition)}()";
    }

    /// <summary>
    /// The fields of a closed definition that hold an object to dispose, in the order of disposal (Container.Output.spec,
    /// "Order"): each decorator chain from the outermost layer to the innermost layer, then the implementation instance.
    /// </summary>
    /// <remarks>
    /// The field of the instance of an asynchronous closed definition holds its task (<c>IsTask</c>). The layers of its
    /// chains are stored as objects, as for a synchronous closed definition.
    /// </remarks>
    private static IEnumerable<(string Field, Disposal Disposal, TypeRef Type, bool IsTask)> Disposables(ClosedDefinition definition)
    {
        foreach((TypeRef serviceType, int[] chain) in Chains(definition))
        {
            for(int n = 0; n < chain.Length; n++)
            {
                Decorator decorator = definition.Decorators[chain[n]];
                if(decorator.Disposal != Disposal.None)
                {
                    yield return (LayerField(definition, serviceType, n), decorator.Disposal, decorator.Type, false);
                }
            }
        }

        if(definition.Disposal != Disposal.None)
        {
            yield return (Field(definition), definition.Disposal, definition.InstanceType, definition.IsAsync);
        }
    }

    private static string All(CollectionPlan collection) => GeneratedNames.For("__All_", collection);

    private static string Wrap(WrapperPlan wrapper) => GeneratedNames.For("__Wrap_", wrapper);

    private static string WrapField(WrapperPlan wrapper) => GeneratedNames.For("__w_", wrapper);

    private static string Pair(PairPlan pair) => GeneratedNames.For("__Pair_", pair);

    private static string Keyed(KeyedCollectionPlan keyed) => GeneratedNames.For("__Keyed_", keyed);

    /// <summary>
    /// The type that the resolver of a collection of pairs or a dictionary returns: <see cref="object"/> when its type
    /// is erased.
    /// </summary>
    private static string KeyedType(TypeWriter types, KeyedCollectionPlan keyed)
        => types.IsErased(keyed.Types[0]) ? "object"
            : keyed.IsDictionary
            ? $"global::System.Collections.Generic.Dictionary<{types.CSharp(keyed.Request.KeyType!)}, {types.CSharp(keyed.ValueType)}>"
            : $"global::System.Collections.Generic.KeyValuePair<{types.CSharp(keyed.Request.KeyType!)}, {types.CSharp(keyed.ValueType)}>[]";

    /// <summary>
    /// The resolver of a collection of pairs (an array) or a dictionary: each candidate with its own key, in the ordering.
    /// It is cached as a collection of the service is (Container.Output.spec, "Collections and dictionaries").
    /// Concurrent first resolutions keep one.
    /// </summary>
    private static void WriteKeyed(TypeWriter types, SourceWriter writer, ContainerPlan plan, KeyedCollectionPlan keyed)
    {
        string type = KeyedType(types, keyed);
        string pair = $"global::System.Collections.Generic.KeyValuePair<{types.CSharp(keyed.Request.KeyType!)}, {types.CSharp(keyed.ValueType)}>";
        IEnumerable<string> entries = keyed.Candidates.Select((c, i) => $"{KeyNames.Expression(plan.Definitions[c].Definition.Key!)}, {KeyedValue(types, plan, keyed, i)}");
        string create = types.IsErased(keyed.Types[0]) ? ErasedKeyed(types, keyed, pair, [.. entries]) : (keyed.IsDictionary, keyed.Candidates.Length) switch
        {
            (true, 0) => $"new {type}()",
            (true, var count) => $"new {type}({count}) {{ {string.Join(", ", entries.Select(static e => $"{{ {e} }}"))} }}",
            (false, 0) => $"global::System.Array.Empty<{pair}>()",
            _ => $"new {pair}[] {{ {string.Join(", ", entries.Select(e => $"new {pair}({e})"))} }}",
        };
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        if(keyed.Cache == CollectionCache.None)
        {
            writer.WriteLine($"private {type} {Keyed(keyed)}() => {create};");
            return;
        }

        string field = $"{(keyed.Cache == CollectionCache.Root ? "__singletons." : string.Empty)}{GeneratedNames.For("__keyed_", keyed)}";
        writer.WriteLine($"private {type} {Keyed(keyed)}() => {field} ?? {GeneratedNames.For("__CreateKeyed_", keyed)}();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {type} {GeneratedNames.For("__CreateKeyed_", keyed)}()");
        writer.WriteLine('{');
        writer.WriteLine($"    {type} all = {create};");
        writer.WriteLine($"    return {Interlocked}.CompareExchange(ref {field}, all, null) ?? all;");
        writer.WriteLine('}');
    }

    /// <summary>
    /// The creation of a collection of pairs or a dictionary whose type is erased, with the wrapper entries of its module
    /// (Module.Output.spec, "Type entry and wrapper entry"). A dictionary gets its pairs after erasure. A collection of
    /// pairs gets each pair from the wrapper entry of the pair type, and the array from the wrapper entry of
    /// <c>IEnumerable&lt;T&gt;</c> of the pair type.
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="keyed">The collection of pairs or the dictionary.</param>
    /// <param name="pair">The pair type after erasure.</param>
    /// <param name="entries">The key and the value of each candidate.</param>
    private static string ErasedKeyed(TypeWriter types, KeyedCollectionPlan keyed, string pair, string[] entries)
    {
        if(keyed.IsDictionary)
        {
            return types.Wrap(keyed.Types[0], entries.Length == 0
                ? $"global::System.Array.Empty<{pair}>()"
                : $"new {pair}[] {{ {string.Join(", ", entries.Select(e => $"new {pair}({e})"))} }}");
        }

        TypeRef element = WrapperRequest.ElementOf(keyed.Types[0])!;
        return types.WrapEnumerable(element, entries.Length == 0
            ? "global::System.Array.Empty<object>()"
            : $"new object[] {{ {string.Join(", ", entries.Select(e => types.Wrap(element, e)))} }}");
    }

    /// <summary>The value of one candidate of a collection of pairs or a dictionary: the service, or its wrapper.</summary>
    private static string KeyedValue(TypeWriter types, ContainerPlan plan, KeyedCollectionPlan keyed, int index)
    {
        ArgumentPlan value = keyed.Values[index];
        return value.Kind == ArgumentKind.Wrapper
            ? $"{Wrap(plan.Wrappers[value.Target])}()"
            : Service(types, plan, value.Target, keyed.ValueType, string.Empty);
    }

    /// <summary>
    /// The resolver of a <c>KeyValuePair</c>: the key of the dependency site with the value, created each time. The value
    /// is the service or its wrapper, with the cache of that wrapper (Container.Output.spec, "Wrapper types").
    /// </summary>
    private static void WritePair(TypeWriter types, SourceWriter writer, ContainerPlan plan, PairPlan pair)
    {
        string type = types.CSharp(pair.Type);
        string value = pair.Value.Kind == ArgumentKind.Wrapper
            ? $"{Wrap(plan.Wrappers[pair.Value.Target])}()"
            : Service(types, plan, pair.Value.Target, pair.ValueType, string.Empty);
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        if(types.IsErased(pair.Type))
        {
            // The wrapper entry of the module creates the boxed pair
            writer.WriteLine($"private object {Pair(pair)}() => {types.Wrap(pair.Type, $"{KeyNames.Expression(pair.Key)}, {value}")};");
        }
        else
        {
            writer.WriteLine($"private {type} {Pair(pair)}() => new {type}({KeyNames.Expression(pair.Key)}, {value});");
        }
    }

    /// <summary>
    /// The resolver of a wrapper (Container.Output.spec, "Wrapper types"). A cached wrapper is stored on the instance
    /// that caches it, and it captures that instance. Concurrent first resolutions keep one wrapper. A wrapper that is
    /// not cached captures the instance that resolves it.
    /// </summary>
    private static void WriteWrapper(TypeWriter types, SourceWriter writer, ContainerPlan plan, WrapperPlan wrapper, string self)
    {
        string type = types.CSharp(wrapper.Type);
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        if(wrapper.Cache == WrapperCache.None)
        {
            writer.WriteLine($"private {type} {Wrap(wrapper)}() => {WrapperValue(types, plan, wrapper, "this")};");
            return;
        }

        string field = $"{(wrapper.Cache == WrapperCache.Root ? "__singletons." : string.Empty)}{WrapField(wrapper)}";
        string create = GeneratedNames.For("__CreateWrap_", wrapper);
        writer.WriteLine($"private {type} {Wrap(wrapper)}() => {field} ?? {create}();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {type} {create}()");
        writer.WriteLine('{');
        writer.WriteLine($"    {self} o = {(wrapper.Cache == WrapperCache.Root ? "__singletons.Root" : "this")};");
        writer.WriteLine($"    {type} created = {WrapperValue(types, plan, wrapper, "o")};");
        writer.WriteLine($"    return {Interlocked}.CompareExchange(ref {field}, created, null) ?? created;");
        writer.WriteLine('}');
    }

    private static string CreateWith(ContainerPlan plan, WrapperPlan wrapper)
        => GeneratedNames.For("__CreateWith_", plan.Definitions[wrapper.Target].Definition, wrapper.Request.FuncArguments);

    /// <summary>
    /// The creation of <c>T</c> for a <c>Func&lt;A1, ..., An, T&gt;</c>: each mapped constructor parameter takes the
    /// argument of the caller, and the instance that resolves the <c>Func</c> supplies the other dependencies
    /// (Container.Output.spec, "Wrapper types"). <c>T</c> is Transient, so the instance is not stored.
    /// </summary>
    private static void WriteCreateWith(TypeWriter types, SourceWriter writer, ContainerPlan plan, WrapperPlan wrapper, string self)
    {
        // The parameters that another Func maps are unavailable in the resolver of T: this Func resolves them as usual
        DefinitionPlan own = plan.Definitions[wrapper.Target];
        DefinitionPlan definition = own with
        {
            Arguments = own.Arguments
                .Select((a, i) => wrapper.Overrides?.FirstOrDefault(o => o.Index == i)?.Argument ?? a)
                .ToImmutableEquatableArray(),
        };
        ImmutableEquatableArray<TypeRef> arguments = wrapper.Request.FuncArguments;
        int[] mapping = [.. wrapper.Mapping!];
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {(definition.Definition.HasAsyncCreation ? "async " : string.Empty)}{StoredType(types, definition.Definition)} {CreateWith(plan, wrapper)}({string.Join(", ", arguments.Select((a, i) => $"{types.CSharp(a)} a{i}"))})");
        writer.WriteLine('{');
        writer.Indentation++;
        void Create()
        {
            writer.WriteLine($"{self} c = this;");
            CreationWriter.Write(
                types,
                writer,
                definition.Definition,
                declare: true,
                i => Array.IndexOf(mapping, i) is var a and >= 0 ? $"a{a}" : Argument(types, plan, definition, i),
                (i, member) => Assignment(types, plan, definition, i, member),
                disposeOnFailure: false,
                i => Array.IndexOf(mapping, i) is var a and >= 0 ? EntryArgument.Supplied($"a{a}") : EntryOptional(types, plan, definition, i));
        }

        if(definition.Definition.IsAsync && !definition.Definition.HasAsyncCreation)
        {
            WriteCompletedCreation(types, writer, definition.Definition, Create);
        }
        else
        {
            Create();
            writer.WriteLine("return instance;");
        }

        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// The expression that creates a wrapper: <c>T</c> resolved on <paramref name="owner"/>, wrapped from the inside to
    /// the outside. A synchronous service in <c>Task&lt;T&gt;</c> is a completed task. A service of the fallback provider
    /// is <see langword="null"/> when it is missing and the site is optional.
    /// </summary>
    private static string WrapperValue(TypeWriter types, ContainerPlan plan, WrapperPlan wrapper, string owner)
    {
        WrapperRequest request = wrapper.Request;
        string core = types.CSharp(request.Core);
        ImmutableEquatableArray<TypeRef> arguments = request.FuncArguments;
        string names = string.Join(", ", arguments.Select(static (_, i) => $"a{i}"));

        // An asynchronous service gives its task, or the projection of it. The request is always Task<T> (SGIOC303)
        ClosedDefinition? asyncTarget = wrapper.Source == ArgumentKind.Resolved && plan.Definitions[wrapper.Target].Definition is { IsAsync: true } resolved ? resolved : null;
        string value = wrapper.Source switch
        {
            // The instance that a Func with arguments creates gets the decorator chain as usual, after its task completes
            ArgumentKind.Resolved when asyncTarget is not null && wrapper.Mapping is not null && asyncTarget.ChainOf(request.Core).Length > 0
                => $"{owner}.{DecorateAsync(asyncTarget, request.Core)}({owner}.{CreateWith(plan, wrapper)}({names}))",
            ArgumentKind.Resolved when asyncTarget is not null && wrapper.Mapping is not null && !request.Core.Equals(asyncTarget.InstanceType)
                => Projection(types, asyncTarget, request.Core, $"{owner}.{CreateWith(plan, wrapper)}({names})"),
            ArgumentKind.Resolved when asyncTarget is not null && wrapper.Mapping is not null => $"{owner}.{CreateWith(plan, wrapper)}({names})",
            ArgumentKind.Resolved when asyncTarget is not null => ServiceTask(types, plan, wrapper.Target, request.Core, $"{owner}."),
            // The instance that a Func with arguments creates gets the decorator chain as usual
            ArgumentKind.Resolved when wrapper.Mapping is not null && plan.Definitions[wrapper.Target].Definition is var target && target.ChainOf(request.Core).Length > 0
                => $"{owner}.{Decorate(target, request.Core)}({owner}.{CreateWith(plan, wrapper)}({names}))",
            ArgumentKind.Resolved when wrapper.Mapping is not null => $"({core}){owner}.{CreateWith(plan, wrapper)}({names})",
            ArgumentKind.Resolved => Service(types, plan, wrapper.Target, request.Core, $"{owner}."),
            ArgumentKind.Self => $"({core}){owner}",
            ArgumentKind.Root => $"({core}){owner}.__singletons.Root",
            _ when wrapper.Required => FallbackArgument(types, $"{owner}.__Fallback()", new Dependency(request.Core, string.Empty, false), 0, wrapper.Key),
            _ => OptionalValue(types, FallbackGet(types, $"{owner}.__Fallback()", new Dependency(request.Core, string.Empty, false), wrapper.Key), request.Core, "w"),
        };
        string result = core;
        if(request.IsTask)
        {
            value = asyncTarget is null ? $"global::System.Threading.Tasks.Task.FromResult<{core}>({value})" : value;
            result = $"global::System.Threading.Tasks.Task<{core}>";
        }

        if(types.IsErased(wrapper.Type))
        {
            // The task of an asynchronous service that a Func with arguments creates is a task of object
            return ErasedWrapperValue(types, wrapper, value, names, realTask: asyncTarget is not null && wrapper.Mapping is null);
        }

        // A cached Lazy does not keep an exception: the resolver of T already creates one instance, and it creates it
        // again after a failure. A Lazy for each injection runs its factory one time
        return request.Deferred switch
        {
            DeferredKind.Lazy when wrapper.Cache is WrapperCache.Root or WrapperCache.Scope
                => $"new global::System.Lazy<{result}>(() => {value}, global::System.Threading.LazyThreadSafetyMode.PublicationOnly)",
            DeferredKind.Lazy => $"new global::System.Lazy<{result}>(() => {value}, global::System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)",
            DeferredKind.Func when arguments.Length > 0
                => $"new global::System.Func<{string.Join(", ", arguments.Select(types.CSharp))}, {result}>(({names}) => {value})",
            DeferredKind.Func => $"new global::System.Func<{result}>(() => {value})",
            _ => value,
        };
    }

    /// <summary>
    /// The creation of a wrapper whose type is erased, with the wrapper entry of each layer from the inside to the outside
    /// (Module.Output.spec, "Type entry and wrapper entry"; Container.Output.spec, "Imported instance definitions"). The
    /// container passes <c>T</c> in an erased form, such as a <c>Func&lt;object&gt;</c>. A <c>Lazy</c> gets the same mode as
    /// for an accessible type.
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="wrapper">The wrapper.</param>
    /// <param name="value">The value of <c>T</c>, or of <c>Task&lt;T&gt;</c>, after erasure.</param>
    /// <param name="names">The names of the arguments of a <c>Func&lt;A..., T&gt;</c>.</param>
    /// <param name="realTask">Whether <paramref name="value"/> is already the real <c>Task&lt;T&gt;</c> (see <see cref="ErasedTasks"/>).</param>
    private static string ErasedWrapperValue(TypeWriter types, WrapperPlan wrapper, string value, string names, bool realTask)
    {
        WrapperRequest request = wrapper.Request;
        if(request.IsTask && types.IsErased(request.Core) && !realTask)
        {
            value = types.WrapTask(request.Core, value);
        }

        return request.Deferred switch
        {
            DeferredKind.Lazy when wrapper.Cache is WrapperCache.Root or WrapperCache.Scope
                => types.Wrap(wrapper.Type, $"() => {value}, global::System.Threading.LazyThreadSafetyMode.PublicationOnly"),
            DeferredKind.Lazy => types.Wrap(wrapper.Type, $"() => {value}, global::System.Threading.LazyThreadSafetyMode.ExecutionAndPublication"),
            DeferredKind.Func => types.Wrap(wrapper.Type, $"({names}) => {value}"),
            _ => value,
        };
    }

    /// <summary>
    /// The resolver of a collection: an array of the candidates in their ordering, merged with the services of the fallback
    /// provider, which come first. A collection without a merge and without a Transient element is cached
    /// (Container.Output.spec, "Collections and dictionaries"). Concurrent first resolutions keep one array.
    /// </summary>
    private static void WriteCollection(TypeWriter types, SourceWriter writer, ContainerPlan plan, CollectionPlan collection)
    {
        string element = types.CSharp(collection.Element);
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);

        // A collection of the service itself with an asynchronous candidate throws: only the collection of Task<S> can
        // be resolved (Container.Output.spec, "Lookup rules")
        if(collection.Wrapper is null && collection.Candidates.Where(c => plan.Definitions[c].Definition.IsAsync).Select(static c => (int?)c).FirstOrDefault() is { } asyncCandidate)
        {
            string message = $"'{KeyNames.Definition(plan.Definitions[asyncCandidate].Definition)}' is initialized asynchronously; resolve 'IEnumerable<Task<{TypeNames.Display(collection.Element)}>>' in place of 'IEnumerable<{TypeNames.Display(collection.Element)}>'.";
            writer.WriteLine($"private {element}[] {All(collection)}() => throw new {InvalidOperation}({SymbolDisplay.FormatLiteral(message, quote: true)});");
            return;
        }

        string elements = collection.ElementWrappers is { } wrappers
            ? WrapperElements(plan, wrappers, element)
            : Elements(types, plan, collection.Candidates, collection.Element);
        if(types.IsErased(collection.Element))
        {
            WriteErasedCollection(types, writer, plan, collection, elements);
            return;
        }

        if(plan.Container.IntegrateServiceProvider && collection.Wrapper is null)
        {
            if(collection.AnyKey)
            {
                writer.WriteLine($"private {element}[] {All(collection)}() => __MergeKeyed(__Fallback(), {DependencyInjection}.KeyedService.AnyKey, {elements});");
            }
            else if(collection.Key is { } key)
            {
                writer.WriteLine($"private {element}[] {All(collection)}() => __MergeKeyed(__Fallback(), {KeyNames.Expression(key)}, {elements});");
            }
            else
            {
                writer.WriteLine($"private {element}[] {All(collection)}() => __Merge(__Fallback(), {elements});");
            }

            return;
        }

        if(collection.Cache == CollectionCache.None)
        {
            writer.WriteLine($"private {element}[] {All(collection)}() => {elements};");
            return;
        }

        string field = $"{(collection.Cache == CollectionCache.Root ? "__singletons." : string.Empty)}{GeneratedNames.For("__all_", collection)}";
        writer.WriteLine($"private {element}[] {All(collection)}() => {field} ?? {GeneratedNames.For("__CreateAll_", collection)}();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {element}[] {GeneratedNames.For("__CreateAll_", collection)}()");
        writer.WriteLine('{');
        writer.WriteLine($"    {element}[] all = {elements};");
        writer.WriteLine($"    return {Interlocked}.CompareExchange(ref {field}, all, null) ?? all;");
        writer.WriteLine('}');
    }

    /// <summary>
    /// The resolver of a collection whose element type this assembly cannot write: the elements as an array of
    /// <see cref="object"/>, merged with the services of the fallback provider by the <c>Type</c> of the type entry, and
    /// then the array of the element type that the wrapper entry of the module creates (Container.Output.spec, "Imported
    /// instance definitions"). The resolver returns <see cref="object"/>.
    /// </summary>
    private static void WriteErasedCollection(TypeWriter types, SourceWriter writer, ContainerPlan plan, CollectionPlan collection, string elements)
    {
        // A collection of wrappers does not merge (Container.Output.spec, "Behavior for each request")
        bool merges = plan.Container.IntegrateServiceProvider && collection.Wrapper is null;
        string all = !merges ? elements
            : collection.AnyKey ? $"__MergeKeyedErased(__Fallback(), {DependencyInjection}.KeyedService.AnyKey, {types.EnumerableOf(collection.Element)}, {elements})"
            : collection.Key is { } key ? $"__MergeKeyedErased(__Fallback(), {KeyNames.Expression(key)}, {types.EnumerableOf(collection.Element)}, {elements})"
            : $"__MergeErased(__Fallback(), {types.EnumerableOf(collection.Element)}, {elements})";
        string wrapped = types.WrapEnumerable(collection.Element, all);
        if(collection.Cache == CollectionCache.None || merges)
        {
            writer.WriteLine($"private object {All(collection)}() => {wrapped};");
            return;
        }

        string field = $"{(collection.Cache == CollectionCache.Root ? "__singletons." : string.Empty)}{GeneratedNames.For("__all_", collection)}";
        writer.WriteLine($"private object {All(collection)}() => {field} ?? {GeneratedNames.For("__CreateAll_", collection)}();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private object {GeneratedNames.For("__CreateAll_", collection)}()");
        writer.WriteLine('{');
        writer.WriteLine($"    object all = {wrapped};");
        writer.WriteLine($"    return {Interlocked}.CompareExchange(ref {field}, all, null) ?? all;");
        writer.WriteLine('}');
    }

    private static void WriteState(TypeWriter types, SourceWriter writer, ContainerPlan plan, string self)
    {
        bool locks = plan.Container.ThreadSafeStrategy == StrategyLock;
        bool taskLocks = plan.Container.ThreadSafeStrategy != StrategyNone;

        // The state that the root and all scopes share (Container.Output.spec, "Root and scope"). Each Singleton has
        // its own lock, so that a slow constructor does not block the first creation of the other Singletons. Each
        // decorator chain and each cached Task<S> of a Singleton has a lock of its own too (see LockOf): two threads
        // that create these objects in opposite sequences then do not wait for each other.
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private sealed class __Singletons");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine($"public {self} Root = null!;");
        if(plan.Container.IntegrateServiceProvider)
        {
            writer.WriteLine($"public {ServiceProvider} Fallback = null!;");
            writer.WriteLine("public bool OwnsFallback;");
            writer.WriteLine("public bool NoFallbackScope;");
        }

        foreach(DefinitionPlan definition in plan.Definitions.Where(static d => IsStored(d.Definition, Lifetime.Singleton)))
        {
            // An asynchronous closed definition uses its lock for each strategy but None (Container.Output.spec, "Thread safety")
            if(locks || (definition.Definition.IsAsync && taskLocks))
            {
                writer.WriteLine($"public readonly {Lock} {LockField(definition.Definition)} = new {Lock}();");
            }

            writer.WriteLine($"public {StoredType(types, definition.Definition)}? {Field(definition.Definition)};");
            foreach(TypeRef projection in StoredProjections(types, definition.Definition))
            {
                if(taskLocks)
                {
                    writer.WriteLine($"public readonly {Lock} {LockOf(TaskField(definition.Definition, projection))} = new {Lock}();");
                }

                writer.WriteLine($"public {TaskType}<{types.CSharp(projection)}>? {TaskField(definition.Definition, projection)};");
            }

            foreach(TypeRef erased in ErasedTasks(types, definition.Definition))
            {
                if(taskLocks)
                {
                    writer.WriteLine($"public readonly {Lock} {LockOf(ErasedTaskField(definition.Definition, erased))} = new {Lock}();");
                }

                writer.WriteLine($"public object? {ErasedTaskField(definition.Definition, erased)};");
            }

            if(locks && !definition.Definition.IsAsync)
            {
                foreach((TypeRef serviceType, int[] _) in Chains(definition.Definition))
                {
                    writer.WriteLine($"public readonly {Lock} {LockOf(LayerField(definition.Definition, serviceType, 0))} = new {Lock}();");
                }
            }

            foreach((string type, string field) in LayerFields(types, definition.Definition))
            {
                writer.WriteLine($"public {type}? {field};");
            }
        }

        foreach(CollectionPlan collection in plan.Collections.Where(static c => c.Cache == CollectionCache.Root))
        {
            writer.WriteLine($"public {CollectionField(types, collection)}? {GeneratedNames.For("__all_", collection)};");
        }

        foreach(WrapperPlan wrapper in plan.Wrappers.Where(static w => w.Cache == WrapperCache.Root))
        {
            writer.WriteLine($"public {types.CSharp(wrapper.Type)}? {WrapField(wrapper)};");
        }

        foreach(KeyedCollectionPlan keyed in plan.KeyedCollections.Where(static k => k.Cache == CollectionCache.Root))
        {
            writer.WriteLine($"public {KeyedType(types, keyed)}? {GeneratedNames.For("__keyed_", keyed)};");
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private readonly __Singletons __singletons;");
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private readonly bool __isRoot;");
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private int __disposed;");
        if(CachesTasks(plan))
        {
            // The disposal sets it before it reads the cached tasks, and so before it sets __disposed
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private int __disposing;");
        }

        if(plan.Container.IntegrateServiceProvider)
        {
            // The fallback scope of a scope, created at its first use (Container.Output.spec, "Which provider resolves")
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {DependencyInjection}.IServiceScope? __fallbackScope;");
        }
        if(locks || (plan.Container.ThreadSafeStrategy != StrategyNone && plan.Definitions.Any(static d => d.Definition.IsAsync && IsStored(d.Definition, Lifetime.Scoped))))
        {
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private readonly {Lock} __scopedLock = new {Lock}();");
        }

        foreach(DefinitionPlan definition in plan.Definitions.Where(static d => IsStored(d.Definition, Lifetime.Scoped)))
        {
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {StoredType(types, definition.Definition)}? {Field(definition.Definition)};");
            foreach(TypeRef projection in StoredProjections(types, definition.Definition))
            {
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private {TaskType}<{types.CSharp(projection)}>? {TaskField(definition.Definition, projection)};");
            }

            foreach(TypeRef erased in ErasedTasks(types, definition.Definition))
            {
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private object? {ErasedTaskField(definition.Definition, erased)};");
            }

            foreach((string type, string field) in LayerFields(types, definition.Definition))
            {
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private {type}? {field};");
            }
        }

        foreach(CollectionPlan collection in plan.Collections.Where(static c => c.Cache == CollectionCache.Scope))
        {
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {CollectionField(types, collection)}? {GeneratedNames.For("__all_", collection)};");
        }

        foreach(WrapperPlan wrapper in plan.Wrappers.Where(static w => w.Cache is WrapperCache.Scope or WrapperCache.Instance))
        {
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {types.CSharp(wrapper.Type)}? {WrapField(wrapper)};");
        }

        foreach(KeyedCollectionPlan keyed in plan.KeyedCollections.Where(static k => k.Cache == CollectionCache.Scope))
        {
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {KeyedType(types, keyed)}? {GeneratedNames.For("__keyed_", keyed)};");
        }
    }

    /// <summary>The type of the field that caches a collection: the array, or <see cref="object"/> for an element type that this assembly cannot write.</summary>
    private static string CollectionField(TypeWriter types, CollectionPlan collection) => types.IsErased(collection.Element) ? "object" : $"{types.CSharp(collection.Element)}[]";

    /// <summary>The type of the field of a stored closed definition: the instance, or the task of an asynchronous closed definition.</summary>
    private static string StoredType(TypeWriter types, ClosedDefinition definition)
        => definition.IsAsync ? $"{TaskType}<{types.CSharp(definition.InstanceType)}>" : types.CSharp(definition.InstanceType);

    private static void WriteConstructors(SourceWriter writer, ContainerPlan plan, string self)
    {
        string name = KeyNames.Identifier(plan.Container.Name);
        int eager = plan.Container.EagerResolveOptions;
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        if(plan.Container.IntegrateServiceProvider)
        {
            // Only the constructor with the fallback provider: each missing dependency goes to it (Container.Output.spec,
            // "Constructor"). The private one lets ServiceProviderFactory give the root the provider that it creates.
            writer.WriteLine($"public {name}({ServiceProvider} fallbackProvider)");
            writer.WriteLine("    : this(fallbackProvider, false)");
            writer.WriteLine('{');
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {name}({ServiceProvider} fallbackProvider, bool ownsFallback)");
        }
        else
        {
            writer.WriteLine($"public {name}()");
        }

        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("__singletons = new __Singletons();");
        writer.WriteLine("__singletons.Root = this;");
        if(plan.Container.IntegrateServiceProvider)
        {
            writer.WriteLine("__singletons.Fallback = fallbackProvider ?? throw new global::System.ArgumentNullException(nameof(fallbackProvider));");
            writer.WriteLine("__singletons.OwnsFallback = ownsFallback;");
        }

        writer.WriteLine("__isRoot = true;");
        if((eager & EagerSingleton) != 0)
        {
            WriteEager(writer, plan, Lifetime.Singleton);
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {name}({self} root)");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("__singletons = root.__singletons;");
        if((eager & EagerScoped) != 0)
        {
            WriteEager(writer, plan, Lifetime.Scoped);
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"public {self} CreateScope()");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("__ThrowIfDisposed();");
        writer.WriteLine($"return new {self}(__singletons.Root);");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// Creates each closed definition of <paramref name="lifetime"/> in the topological order, through the internal
    /// resolvers. On a failure, it disposes what is already created, in the reverse order, and throws the original exception again
    /// (Container.Output.spec, "Eager resolution").
    /// </summary>
    private static void WriteEager(SourceWriter writer, ContainerPlan plan, Lifetime lifetime)
    {
        ClosedDefinition[] stored = [.. plan.TopologicalOrder
            .Select(i => plan.Definitions[i].Definition)
            .Where(d => IsStored(d, lifetime))];

        // Asynchronous closed definitions do not take part (Container.Output.spec, "Eager resolution")
        ClosedDefinition[] definitions = [.. stored.Where(static d => !d.IsAsync)];
        if(definitions.Length == 0)
        {
            return;
        }

        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.Indentation++;
        foreach(ClosedDefinition definition in definitions)
        {
            writer.WriteLine($"{Get(definition)}();");
            foreach((TypeRef serviceType, _) in Chains(definition))
            {
                writer.WriteLine($"{Chain(definition, serviceType)}();");
            }
        }

        writer.Indentation--;
        writer.WriteLine('}');

        // The caller gets no container, so it cannot call DisposeAsync: an async-only instance starts its disposal
        // without a wait, and each exception goes to the callback (__DisposeLost does both)
        string owner = lifetime == Lifetime.Singleton ? "__singletons." : string.Empty;
        writer.WriteLine("catch");
        writer.WriteLine('{');
        writer.Indentation++;
        if(CachesTasks(plan))
        {
            // The same first step as in Dispose: a task that a dependency on Task<T> created is possibly not complete
            writer.WriteLine("__ObservePendingTasks();");
        }

        writer.WriteLine($"{Interlocked}.Exchange(ref __disposed, 1);");
        // A dependency on Task<T> can create an asynchronous closed definition during eager resolution: the catch
        // does not wait for its task, and a continuation disposes the result
        int variable = 0;
        foreach(ClosedDefinition definition in Enumerable.Reverse(stored))
        {
            foreach((string field, _, _, bool isTask) in Disposables(definition))
            {
                string name = $"i{variable++}";
                writer.WriteLine($"if({Interlocked}.Exchange(ref {owner}{field}, null) is {{ }} {name})");
                writer.WriteLine('{');
                if(isTask)
                {
                    writer.WriteLine($"    _ = __DisposeLaterAsync({name});");
                }
                else
                {
                    writer.WriteLine($"    __DisposeLost({name});");
                }

                writer.WriteLine('}');
            }
        }

        writer.WriteLine();
        writer.WriteLine("throw;");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// Whether the container stores the instance of <paramref name="definition"/> in a field of <paramref name="lifetime"/>:
    /// a Singleton or a Scoped, but not an instance registration, which reads the static member on each request
    /// (Container.Output.spec, "Resolution of a closed definition").
    /// </summary>
    private static bool IsStored(ClosedDefinition definition, Lifetime lifetime)
        => definition.Lifetime == lifetime && lifetime != Lifetime.Transient && definition.Source.Kind != SourceKind.Instance;

    private static void WriteResolver(TypeWriter types, SourceWriter writer, ContainerPlan plan, int index, string self)
    {
        ClosedDefinition definition = plan.Definitions[index].Definition;
        if(definition.IsAsync)
        {
            WriteAsyncResolver(types, writer, plan, index, self);
            return;
        }

        string implementation = types.CSharp(definition.InstanceType);
        writer.WriteLine();
        if(!IsStored(definition, definition.Lifetime))
        {
            // A Transient creates, and an instance reads the static member, on each request
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {implementation} {Get(definition)}()");
            writer.WriteLine('{');
            writer.Indentation++;
            writer.WriteLine($"{self} c = this;");
            WriteCreation(types, writer, plan, index, declare: true);
            writer.WriteLine("return instance;");
            writer.Indentation--;
            writer.WriteLine('}');
            return;
        }

        bool singleton = definition.Lifetime == Lifetime.Singleton;
        string owner = singleton ? "s." : string.Empty;
        string field = $"{owner}{Field(definition)}";
        int strategy = plan.Container.ThreadSafeStrategy;

        // The fast path is one field read and one null check, separate from the creation path
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {implementation} {Get(definition)}() => {(singleton ? "__singletons." : string.Empty)}{Field(definition)} ?? {Create(definition)}();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {implementation} {Create(definition)}()");
        writer.WriteLine('{');
        writer.Indentation++;
        if(singleton)
        {
            writer.WriteLine("__Singletons s = __singletons;");
        }
        else
        {
            writer.WriteLine("if(__isRoot)");
            writer.WriteLine('{');
            writer.WriteLine($"    throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"Cannot resolve scoped service '{KeyNames.Definition(definition)}' from the root container.", quote: true)});");
            writer.WriteLine('}');
            writer.WriteLine();
        }

        if(strategy == StrategyLock)
        {
            writer.WriteLine($"{implementation} instance;");
            if(singleton)
            {
                writer.WriteLine($"lock(s.{LockField(definition)})");
            }
            else
            {
                writer.WriteLine("lock(__scopedLock)");
            }

            writer.WriteLine('{');
            writer.Indentation++;
            WriteExisting(writer, field);
            WriteContext(writer, singleton, self);
            WriteCreation(types, writer, plan, index, declare: false);
            WriteStore(writer, field);
            writer.Indentation--;
            writer.WriteLine('}');
        }
        else if(strategy == StrategyNone)
        {
            // No guarantee: concurrent first resolution can create more than one instance
            WriteExisting(writer, field);
            WriteContext(writer, singleton, self);
            WriteCreation(types, writer, plan, index, declare: true);
            WriteStore(writer, field);
        }
        else
        {
            // CompareExchange keeps the first instance. A losing instance is disposed at once
            WriteContext(writer, singleton, self);
            WriteCreation(types, writer, plan, index, declare: true);
            writer.WriteLine($"if({Interlocked}.CompareExchange(ref {field}, instance, null) is {{ }} winner)");
            writer.WriteLine('{');
            if((definition.Disposal & Disposal.Sync) != 0)
            {
                writer.WriteLine($"    __DisposeLoser({(types.IsErased(definition.InstanceType) ? "(global::System.IDisposable)" : string.Empty)}instance);");
            }
            else if((definition.Disposal & Disposal.Runtime) != 0)
            {
                writer.WriteLine("    if(instance is global::System.IDisposable loser)");
                writer.WriteLine("    {");
                writer.WriteLine("        __DisposeLoser(loser);");
                writer.WriteLine("    }");
                writer.WriteLine();
            }

            writer.WriteLine("    return winner;");
            writer.WriteLine('}');
        }

        // Check one more time after the store: a disposal that started meanwhile and this side compete for the
        // instance, so that it is disposed exactly one time (Container.Output.spec, "After disposal, and concurrency")
        writer.WriteLine();
        writer.WriteLine($"if({Volatile}.Read(ref {(singleton ? "s.Root.__disposed" : "__disposed")}) != 0)");
        writer.WriteLine('{');
        if(definition.Disposal != Disposal.None)
        {
            writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref {field}, null, instance), instance))");
            writer.WriteLine("    {");
            writer.WriteLine("        __DisposeLost(instance);");
            writer.WriteLine("    }");
            writer.WriteLine();
        }
        else
        {
            // An instance that needs no disposal is removed too: if it stayed, the next call would return it, and
            // only the first call after the disposal would throw
            writer.WriteLine($"    {Interlocked}.CompareExchange(ref {field}, null, instance);");
        }

        writer.WriteLine($"    throw new global::System.ObjectDisposedException(\"{plan.Container.Name}\");");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// The resolver of an asynchronous closed definition (Container.Output.spec, "Asynchronous closed definitions"). It
    /// returns the task of the instance. A Singleton or a Scoped caches the task itself, so a failed creation stays
    /// failed. A lock protects the step "create and store the task" for each strategy but None. The
    /// creation runs in an <c>async</c> method, which returns at its first await that is not complete, so the lock is
    /// not held during a wait. The <c>Task&lt;S&gt;</c> of each other service type is a projection of that task.
    /// </summary>
    private static void WriteAsyncResolver(TypeWriter types, SourceWriter writer, ContainerPlan plan, int index, string self)
    {
        ClosedDefinition definition = plan.Definitions[index].Definition;
        string implementation = types.CSharp(definition.InstanceType);
        string task = StoredType(types, definition);
        bool stored = IsStored(definition, definition.Lifetime);
        bool singleton = definition.Lifetime == Lifetime.Singleton;
        writer.WriteLine();
        if(stored)
        {
            string field = $"{(singleton ? "s." : string.Empty)}{Field(definition)}";
            string start = singleton ? $"s.Root.{CreateAsync(definition)}()" : $"{CreateAsync(definition)}()";
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {task} {Get(definition)}() => {(singleton ? "__singletons." : string.Empty)}{Field(definition)} ?? {Create(definition)}();");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {task} {Create(definition)}()");
            writer.WriteLine('{');
            writer.Indentation++;
            if(singleton)
            {
                writer.WriteLine("__Singletons s = __singletons;");
            }
            else
            {
                writer.WriteLine("if(__isRoot)");
                writer.WriteLine('{');
                writer.WriteLine($"    throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"Cannot resolve scoped service '{KeyNames.Definition(definition)}' from the root container.", quote: true)});");
                writer.WriteLine('}');
                writer.WriteLine();
            }

            if(plan.Container.ThreadSafeStrategy == StrategyNone)
            {
                // No guarantee: concurrent first resolution can create more than one instance
                WriteExisting(writer, field);
                writer.WriteLine($"{task} instance = {start};");
                WriteStore(writer, field);
            }
            else
            {
                writer.WriteLine($"{task} instance;");
                if(singleton)
                {
                    writer.WriteLine($"lock(s.{LockField(definition)})");
                }
                else
                {
                    writer.WriteLine("lock(__scopedLock)");
                }

                writer.WriteLine('{');
                writer.Indentation++;
                WriteExisting(writer, field);
                writer.WriteLine($"instance = {start};");
                WriteStore(writer, field);
                writer.Indentation--;
                writer.WriteLine('}');
            }

            WriteObserveLate(writer, singleton, "instance");

            // The same check as for a synchronous instance. The side that gets the task disposes its result after the
            // task completes (Container.Output.spec, "After disposal, and concurrency")
            writer.WriteLine();
            writer.WriteLine($"if({Volatile}.Read(ref {(singleton ? "s.Root.__disposed" : "__disposed")}) != 0)");
            writer.WriteLine('{');
            if(definition.Disposal != Disposal.None)
            {
                writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref {field}, null, instance), instance))");
                writer.WriteLine("    {");
                writer.WriteLine("        _ = __DisposeLaterAsync(instance);");
                writer.WriteLine("    }");
                writer.WriteLine();
            }
            else
            {
                writer.WriteLine($"    {Interlocked}.CompareExchange(ref {field}, null, instance);");
            }

            writer.WriteLine($"    throw new global::System.ObjectDisposedException(\"{plan.Container.Name}\");");
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine("return instance;");
            writer.Indentation--;
            writer.WriteLine('}');
            writer.WriteLine();
        }

        // A Transient creates on each request
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {(definition.HasAsyncCreation ? "async " : string.Empty)}{task} {(stored ? CreateAsync(definition) : Get(definition))}()");
        writer.WriteLine('{');
        writer.Indentation++;
        if(definition.HasAsyncCreation)
        {
            writer.WriteLine($"{self} c = this;");
            WriteCreation(types, writer, plan, index, declare: true);
            writer.WriteLine("return instance;");
        }
        else
        {
            WriteCompletedCreation(types, writer, definition, () =>
            {
                writer.WriteLine($"{self} c = this;");
                WriteCreation(types, writer, plan, index, declare: true);
            });
        }

        writer.Indentation--;
        writer.WriteLine('}');

        // For a Singleton or a Scoped, each projection is created one time, so all requests get the same Task<S>. A
        // service type with a decorator chain builds the chain (see WriteAsyncChains)
        foreach(TypeRef serviceType in Projections(definition).Where(s => definition.ChainOf(s).Length == 0 && !types.IsErased(s)))
        {
            string projected = $"{TaskType}<{types.CSharp(serviceType)}>";
            string cast = Projection(types, definition, serviceType, $"{Get(definition)}()");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            if(!stored)
            {
                writer.WriteLine($"private {projected} {TaskOf(definition, serviceType)}() => {cast};");
                continue;
            }

            string create = GeneratedNames.ForChain("__CreateTask_", definition, serviceType);
            writer.WriteLine($"private {projected} {TaskOf(definition, serviceType)}() => {(singleton ? "__singletons." : string.Empty)}{TaskField(definition, serviceType)} ?? {create}();");
            WriteCreateTask(writer, plan, definition, serviceType, projected, create, TaskField(definition, serviceType), cast, checkRoot: false);
        }
    }

    /// <summary>The fields of the decorator chains of a closed definition: the outermost layer of each chain, and each other layer that is disposed.</summary>
    private static IEnumerable<(string Type, string Field)> LayerFields(TypeWriter types, ClosedDefinition definition)
    {
        foreach((TypeRef serviceType, int[] chain) in Chains(definition))
        {
            // The fast path of an asynchronous chain reads its task: only the layers that are disposed have a field
            if(definition.IsAsync)
            {
                foreach(int n in Enumerable.Range(0, chain.Length).Where(n => definition.Decorators[chain[n]].Disposal != Disposal.None))
                {
                    yield return (types.CSharp(definition.Decorators[chain[n]].Type), LayerField(definition, serviceType, n));
                }

                continue;
            }

            yield return (types.CSharp(serviceType), LayerField(definition, serviceType, 0));
            for(int n = 1; n < chain.Length; n++)
            {
                if(definition.Decorators[chain[n]].Disposal != Disposal.None)
                {
                    yield return (types.CSharp(definition.Decorators[chain[n]].Type), LayerField(definition, serviceType, n));
                }
            }
        }
    }

    /// <summary>
    /// Writes the decorator chains of a closed definition (Container.Output.spec, "Service types"): one method for each
    /// layer, and the resolver of each chain. A Singleton or Scoped chain caches its outermost layer and stores each
    /// layer that is disposed, after the whole chain is built. A failure disposes the layers that are already created,
    /// outer layers first, but not the implementation instance, which the container already stores. A Transient builds
    /// a new chain around a new implementation instance for each request, without failure handling.
    /// </summary>
    private static void WriteChains(TypeWriter types, SourceWriter writer, ContainerPlan plan, int index, string self)
    {
        DefinitionPlan definitionPlan = plan.Definitions[index];
        ClosedDefinition definition = definitionPlan.Definition;
        string implementation = types.CSharp(definition.InstanceType);
        bool stored = IsStored(definition, definition.Lifetime);
        bool singleton = definition.Lifetime == Lifetime.Singleton;
        int strategy = plan.Container.ThreadSafeStrategy;
        if(definition.IsAsync)
        {
            WriteAsyncChains(types, writer, plan, index, self);
            WriteErasedTasks(types, writer, plan, definition);
            return;
        }

        foreach((TypeRef serviceType, int[] chain) in Chains(definition))
        {
            string service = types.CSharp(serviceType);
            int position = Array.IndexOf([.. definition.ServiceTypes], serviceType);
            Decorator[] layers = [.. chain.Select(d => definition.Decorators[d])];
            for(int n = 0; n < layers.Length; n++)
            {
                Decorator decorator = layers[n];
                int offset = definition.DecoratorOffset(chain[n]);
                int inner = decorator.Inner![position];
                writer.WriteLine();
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private static {types.CSharp(decorator.Type)} {Layer(definition, serviceType, n)}({self} c, {service} inner)");
                writer.WriteLine('{');
                writer.Indentation++;
                CreationWriter.Write(
                    types,
                    writer,
                    decorator,
                    i => i == inner ? "inner" : Argument(types, plan, definitionPlan, offset + i),
                    (i, member) => Assignment(types, plan, definitionPlan, offset + i, member),
                    stored && decorator.Disposal != Disposal.None,
                    i => i == inner ? EntryArgument.Supplied("inner") : EntryOptional(types, plan, definitionPlan, offset + i));
                writer.WriteLine("return instance;");
                writer.Indentation--;
                writer.WriteLine('}');
            }

            if(!stored)
            {
                string value = $"({service})instance";
                for(int n = layers.Length - 1; n >= 0; n--)
                {
                    value = $"({service}){Layer(definition, serviceType, n)}(this, {value})";
                }

                writer.WriteLine();
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private {service} {Chain(definition, serviceType)}() => {Decorate(definition, serviceType)}({Get(definition)}());");
                writer.WriteLine();
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private {service} {Decorate(definition, serviceType)}({implementation} instance) => {value};");
                continue;
            }

            string owner = singleton ? "s." : string.Empty;
            string outerField = $"{owner}{LayerField(definition, serviceType, 0)}";
            string create = GeneratedNames.ForChain("__CreateChain_", definition, serviceType);
            int[] disposable = [.. Enumerable.Range(0, layers.Length).Where(n => layers[n].Disposal != Disposal.None)];
            int[] inCatch = [.. disposable.Where(static n => n > 0)];

            // The fast path is one field read and one null check, as for the instance
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {service} {Chain(definition, serviceType)}() => {(singleton ? "__singletons." : string.Empty)}{LayerField(definition, serviceType, 0)} ?? {create}();");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private {service} {create}()");
            writer.WriteLine('{');
            writer.Indentation++;
            if(singleton)
            {
                writer.WriteLine("__Singletons s = __singletons;");
            }

            // The container stores the implementation instance before it builds the chain
            writer.WriteLine($"{implementation} instance = {Get(definition)}();");
            writer.WriteLine($"{service} outer;");
            for(int n = 0; n < layers.Length; n++)
            {
                if(inCatch.Contains(n))
                {
                    writer.WriteLine($"{types.CSharp(layers[n].Type)}? l{n} = null;");
                }
                else
                {
                    writer.WriteLine($"{types.CSharp(layers[n].Type)} l{n};");
                }
            }

            if(strategy == StrategyLock)
            {
                if(singleton)
                {
                    writer.WriteLine($"lock(s.{LockOf(LayerField(definition, serviceType, 0))})");
                }
                else
                {
                    writer.WriteLine("lock(__scopedLock)");
                }

                writer.WriteLine('{');
                writer.Indentation++;
            }

            if(strategy is StrategyLock or StrategyNone)
            {
                writer.WriteLine($"if({outerField} is {{ }} existing)");
                writer.WriteLine('{');
                writer.WriteLine("    return existing;");
                writer.WriteLine('}');
                writer.WriteLine();
            }

            WriteContext(writer, singleton, self);
            if(inCatch.Length > 0)
            {
                writer.WriteLine("try");
                writer.WriteLine('{');
                writer.Indentation++;
            }

            for(int n = layers.Length - 1; n >= 0; n--)
            {
                if(n == layers.Length - 1)
                {
                    writer.WriteLine($"l{n} = {Layer(definition, serviceType, n)}(c, ({service})instance);");
                }
                else
                {
                    writer.WriteLine($"l{n} = {Layer(definition, serviceType, n)}(c, ({service})l{n + 1});");
                }
            }

            if(inCatch.Length > 0)
            {
                writer.Indentation--;
                writer.WriteLine('}');
                writer.WriteLine("catch");
                writer.WriteLine('{');
                foreach(int n in inCatch)
                {
                    writer.WriteLine($"    if(l{n} is not null)");
                    writer.WriteLine("    {");
                    writer.WriteLine($"        __DisposeLost(l{n});");
                    writer.WriteLine("    }");
                    writer.WriteLine();
                }

                writer.WriteLine("    throw;");
                writer.WriteLine('}');
                writer.WriteLine();
            }

            writer.WriteLine($"outer = ({service})l0;");
            if(strategy is not (StrategyLock or StrategyNone))
            {
                // CompareExchange keeps the first chain. The layers of a losing chain are disposed at once
                writer.WriteLine($"if({Interlocked}.CompareExchange(ref {outerField}, outer, null) is {{ }} winner)");
                writer.WriteLine('{');
                foreach(int n in disposable.Where(n => (layers[n].Disposal & Disposal.Sync) != 0))
                {
                    writer.WriteLine($"    __DisposeLoser({(types.IsErased(layers[n].Type) ? "(global::System.IDisposable)" : string.Empty)}l{n});");
                }

                writer.WriteLine("    return winner;");
                writer.WriteLine('}');
                writer.WriteLine();
            }

            // The layers are stored only after the whole chain is built, the outermost layer last: the fast path reads it
            foreach(int n in inCatch)
            {
                writer.WriteLine($"{Interlocked}.Exchange(ref {owner}{LayerField(definition, serviceType, n)}, l{n});");
            }

            if(strategy is StrategyLock or StrategyNone)
            {
                writer.WriteLine($"{Interlocked}.Exchange(ref {outerField}, outer);");
            }

            if(strategy == StrategyLock)
            {
                writer.Indentation--;
                writer.WriteLine('}');
            }

            // Check one more time after the store, as for the instance: this side and a disposal that started meanwhile
            // compete for each layer, so that it is disposed exactly one time
            writer.WriteLine();
            writer.WriteLine($"if({Volatile}.Read(ref {(singleton ? "s.Root.__disposed" : "__disposed")}) != 0)");
            writer.WriteLine('{');
            foreach(int n in disposable)
            {
                if(n == 0)
                {
                    writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref {outerField}, null, outer), outer))");
                }
                else
                {
                    writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref {owner}{LayerField(definition, serviceType, n)}, null, l{n}), l{n}))");
                }

                writer.WriteLine("    {");
                writer.WriteLine($"        __DisposeLost(l{n});");
                writer.WriteLine("    }");
                writer.WriteLine();
            }

            // The fast path reads the outermost layer: one that needs no disposal is removed too, as for the instance
            if(!disposable.Contains(0))
            {
                writer.WriteLine($"    {Interlocked}.CompareExchange(ref {outerField}, null, outer);");
            }

            writer.WriteLine($"    throw new global::System.ObjectDisposedException(\"{plan.Container.Name}\");");
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine("return outer;");
            writer.Indentation--;
            writer.WriteLine('}');
        }
    }

    /// <summary>
    /// Writes the body of the creation method of an asynchronous closed definition whose instance is created
    /// synchronously: only a decorator is asynchronous (Analysis.Model.spec, "Asynchronous classification"). The method is
    /// not <c>async</c>. It returns a completed task, and a failure gives a failed task, as an <c>async</c> method does, so
    /// the cached task stays failed.
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="writer">The writer.</param>
    /// <param name="definition">The closed definition.</param>
    /// <param name="writeCreation">Writes the creation into the local <c>instance</c>.</param>
    internal static void WriteCompletedCreation(TypeWriter types, SourceWriter writer, ClosedDefinition definition, Action writeCreation)
    {
        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.Indentation++;
        writeCreation();
        writer.WriteLine($"return {TaskType}.FromResult(instance);");
        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine($"catch({Exception} e)");
        writer.WriteLine('{');
        writer.WriteLine($"    return {TaskType}.FromException<{types.CSharp(definition.InstanceType)}>(e);");
        writer.WriteLine('}');
    }

    /// <summary>
    /// The arguments of the layers of an asynchronous decorator chain. The chain resolves each dependency of its layers
    /// before its first await (Container.Output.spec, "Asynchronous closed definitions"; ServiceCollection.Output.spec,
    /// "Asynchronous decorator chain"), so a layer gets them as parameters.
    /// </summary>
    /// <param name="Local">
    /// The type and the expression of the local that resolves the dependency at an index of
    /// <see cref="ClosedDefinition.Dependencies"/>, or <see langword="null"/> for an expression that resolves nothing
    /// (a key, a default value) and stays in the layer. A member that keeps its initializer gets the service as
    /// <see cref="object"/>.
    /// </param>
    /// <param name="Inline">The expression of a dependency without a local.</param>
    /// <param name="Keeps">Whether the dependency is a member that keeps its initializer when no service is found.</param>
    /// <param name="Entry">
    /// The argument of an optional dependency of an imported decorator: a flag and a value. A value that a provider gives
    /// has a local of type <see cref="object"/>, and a dependency that is not supplied has no local.
    /// </param>
    internal sealed record AsyncLayerArguments(Func<int, (string Type, string Value)?> Local, Func<int, string> Inline, Func<int, bool> Keeps, Func<int, EntryArgument> Entry);

    /// <summary>The dependencies of a layer of an asynchronous chain that have a local, as indexes of <see cref="ClosedDefinition.Dependencies"/>.</summary>
    private static (int Index, string Type, string Value)[] AsyncLayerLocals(ClosedDefinition definition, TypeRef serviceType, int decorator, AsyncLayerArguments arguments)
    {
        int position = Array.IndexOf([.. definition.ServiceTypes], serviceType);
        int offset = definition.DecoratorOffset(decorator);
        Decorator layer = definition.Decorators[decorator];
        int inner = layer.Inner![position];
        List<(int, string, string)> locals = [];
        for(int i = 0; i < layer.Dependencies.Length; i++)
        {
            if(i == inner)
            {
                continue;
            }

            if(layer.Creation is EntryCreation && layer.Dependencies[i].Optional != OptionalMode.Required)
            {
                EntryArgument entry = arguments.Entry(offset + i);
                if(entry.Provider is { } get)
                {
                    locals.Add((offset + i, "object?", get));
                    continue;
                }

                if(entry.Value is null)
                {
                    continue;
                }
            }

            if(arguments.Local(offset + i) is { } local)
            {
                locals.Add((offset + i, local.Type, local.Value));
            }
        }

        return [.. locals];
    }

    /// <summary>
    /// Writes the locals of all layers of an asynchronous chain, the innermost layer first: the order of creation. When
    /// the local <c>task</c> of the instance already runs (<paramref name="guarded"/>), a failure of a dependency does
    /// not leave that task alone: the method waits for it and ignores its exception, disposes its result when
    /// <paramref name="disposeInstance"/>, and throws again (Container.Output.spec and ServiceCollection.Output.spec,
    /// "Failure during creation").
    /// </summary>
    internal static void WriteAsyncLayerLocals(SourceWriter writer, ClosedDefinition definition, TypeRef serviceType, int[] chain, AsyncLayerArguments arguments, bool guarded = false, bool disposeInstance = false)
    {
        (int Index, string Type, string Value)[] locals = [.. Enumerable.Reverse(chain).SelectMany(d => AsyncLayerLocals(definition, serviceType, d, arguments))];
        if(!guarded || locals.Length == 0)
        {
            foreach((int index, string type, string value) in locals)
            {
                writer.WriteLine($"{type} d{index} = {value};");
            }

            return;
        }

        foreach((int index, string type, _) in locals)
        {
            writer.WriteLine($"{type} d{index};");
        }

        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.Indentation++;
        foreach((int index, _, string value) in locals)
        {
            writer.WriteLine($"d{index} = {value};");
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine("catch");
        writer.WriteLine('{');
        writer.WriteLine("    try");
        writer.WriteLine("    {");
        if(disposeInstance)
        {
            writer.WriteLine("        await __DisposeLostAsync(await task.ConfigureAwait(false)).ConfigureAwait(false);");
        }
        else
        {
            writer.WriteLine("        await task.ConfigureAwait(false);");
        }

        writer.WriteLine("    }");
        writer.WriteLine("    catch");
        writer.WriteLine("    {");
        writer.WriteLine("        // The creation of the instance failed and disposed what it created");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine("    throw;");
        writer.WriteLine('}');
        writer.WriteLine();
    }

    /// <summary>
    /// The call of the method of layer <paramref name="n"/> of an asynchronous chain, with its locals. Its inner object
    /// is the local <c>instance</c> for the innermost layer, and the local of the next layer for the others. The layer of
    /// a decorator with an asynchronous injection method is awaited.
    /// </summary>
    internal static string AsyncLayerCall(TypeWriter types, ClosedDefinition definition, TypeRef serviceType, int[] chain, int n, string name, AsyncLayerArguments arguments)
    {
        string inner = n == chain.Length - 1 ? "instance" : $"l{n + 1}";
        string call = $"{name}(({types.CSharp(serviceType)}){inner}{string.Concat(AsyncLayerLocals(definition, serviceType, chain[n], arguments).Select(static l => $", d{l.Index}"))})";
        return definition.Decorators[chain[n]].IsAsync ? $"await {call}.ConfigureAwait(false)" : call;
    }

    /// <summary>Writes the method of a layer of an asynchronous chain: it creates the decorator with the locals that the chain resolved.</summary>
    internal static void WriteAsyncLayer(TypeWriter types, SourceWriter writer, ClosedDefinition definition, TypeRef serviceType, int[] chain, int n, string name, AsyncLayerArguments arguments, bool disposeOnFailure)
    {
        Decorator decorator = definition.Decorators[chain[n]];
        int offset = definition.DecoratorOffset(chain[n]);
        int inner = decorator.Inner![Array.IndexOf([.. definition.ServiceTypes], serviceType)];
        (int Index, string Type, string Value)[] all = AsyncLayerLocals(definition, serviceType, chain[n], arguments);
        HashSet<int> locals = [.. all.Select(static l => l.Index)];
        // A decorator with an asynchronous injection method is created in an async method
        if(decorator.IsAsync)
        {
            writer.WriteLine($"private static async {TaskType}<{types.CSharp(decorator.Type)}> {name}({types.CSharp(serviceType)} inner{string.Concat(all.Select(static l => $", {l.Type} d{l.Index}"))})");
        }
        else
        {
            writer.WriteLine($"private static {types.CSharp(decorator.Type)} {name}({types.CSharp(serviceType)} inner{string.Concat(all.Select(static l => $", {l.Type} d{l.Index}"))})");
        }

        writer.WriteLine('{');
        writer.Indentation++;
        CreationWriter.Write(
            types,
            writer,
            decorator,
            i => i == inner ? "inner" : locals.Contains(offset + i) ? $"d{offset + i}" : arguments.Inline(offset + i),
            (i, member) => !arguments.Keeps(offset + i) ? $"instance.{member} = {(locals.Contains(offset + i) ? $"d{offset + i}" : arguments.Inline(offset + i))};"
                : locals.Contains(offset + i) ? KeepInitializer(types, $"d{offset + i}", definition.Dependencies[offset + i], offset + i, member)
                : null,
            disposeOnFailure,
            i => i == inner ? EntryArgument.Supplied("inner") : arguments.Entry(offset + i) switch
            {
                { Provider: not null } => EntryArgument.FromProvider($"d{offset + i}"),
                { Value: { } value } => EntryArgument.Supplied(locals.Contains(offset + i) ? $"d{offset + i}" : value),
                _ => EntryArgument.Missing,
            });
        writer.WriteLine("return instance;");
        writer.Indentation--;
        writer.WriteLine('}');
    }


    /// <summary>The arguments of the layers of an asynchronous chain in the container: each one is resolved on <c>c</c>.</summary>
    private static AsyncLayerArguments LayerArguments(TypeWriter types, ContainerPlan plan, DefinitionPlan definition)
        => new(
            i => (definition.Definition.Dependencies[i], definition.Arguments[i]) switch
            {
                (_, { Kind: ArgumentKind.Inner or ArgumentKind.ServiceKey }) => null,
                ({ Optional: OptionalMode.KeepInitializer }, { Kind: ArgumentKind.Default }) => null,
                ({ Optional: OptionalMode.KeepInitializer } dependency, { Kind: ArgumentKind.Fallback } argument) => ("object?", FallbackGet(types, "c.__Fallback()", dependency, argument.Key)),
                (var dependency, _) => (types.CSharp(dependency.Type), Argument(types, plan, definition, i)),
            },
            i => Argument(types, plan, definition, i),
            i => definition.Definition.Dependencies[i].Optional == OptionalMode.KeepInitializer && definition.Arguments[i].Kind is ArgumentKind.Default or ArgumentKind.Fallback,
            i => EntryOptional(types, plan, definition, i));

    /// <summary>
    /// Writes the decorator chains of an asynchronous closed definition (Container.Output.spec, "Asynchronous closed
    /// definitions"). The Task&lt;S&gt; of a service type with a chain waits for the task of the instance and then builds the
    /// chain. A Singleton or Scoped builds it one time: a lock protects the step "create and store the
    /// task" for each strategy but None, and the task is cached. The chain stores each layer that is disposed after the
    /// whole chain is built, and then checks the disposal of the container, as a synchronous chain does. A Transient,
    /// and a Func with arguments, build a new chain around a new instance.
    /// </summary>
    private static void WriteAsyncChains(TypeWriter types, SourceWriter writer, ContainerPlan plan, int index, string self)
    {
        DefinitionPlan definitionPlan = plan.Definitions[index];
        ClosedDefinition definition = definitionPlan.Definition;
        string implementation = types.CSharp(definition.InstanceType);
        bool stored = IsStored(definition, definition.Lifetime);
        bool singleton = definition.Lifetime == Lifetime.Singleton;
        AsyncLayerArguments arguments = LayerArguments(types, plan, definitionPlan);
        foreach((TypeRef serviceType, int[] chain) in Chains(definition))
        {
            string service = types.CSharp(serviceType);
            string projected = $"{TaskType}<{service}>";
            Decorator[] layers = [.. chain.Select(d => definition.Decorators[d])];
            for(int n = 0; n < layers.Length; n++)
            {
                writer.WriteLine();
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                WriteAsyncLayer(types, writer, definition, serviceType, chain, n, Layer(definition, serviceType, n), arguments, stored && layers[n].Disposal != Disposal.None);
            }

            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            if(!stored)
            {
                writer.WriteLine($"private {projected} {TaskOf(definition, serviceType)}() => {DecorateAsync(definition, serviceType)}({Get(definition)}());");
                writer.WriteLine();
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
                writer.WriteLine($"private async {projected} {DecorateAsync(definition, serviceType)}({TaskType}<{implementation}> task)");
                writer.WriteLine('{');
                writer.Indentation++;
                writer.WriteLine($"{self} c = this;");
                WriteAsyncLayerLocals(writer, definition, serviceType, chain, arguments, guarded: true);
                writer.WriteLine($"{implementation} instance = await task.ConfigureAwait(false);");
                for(int n = layers.Length - 1; n >= 0; n--)
                {
                    writer.WriteLine($"{types.CSharp(layers[n].Type)} l{n} = {AsyncLayerCall(types, definition, serviceType, chain, n, Layer(definition, serviceType, n), arguments)};");
                }

                writer.WriteLine($"return ({service})l0;");
                writer.Indentation--;
                writer.WriteLine('}');
                continue;
            }

            string create = GeneratedNames.ForChain("__CreateTask_", definition, serviceType);
            string build = GeneratedNames.ForChain("__CreateChainAsync_", definition, serviceType);
            writer.WriteLine($"private {projected} {TaskOf(definition, serviceType)}() => {(singleton ? "__singletons." : string.Empty)}{TaskField(definition, serviceType)} ?? {create}();");

            // The chain of a Singleton runs on the root
            WriteCreateTask(writer, plan, definition, serviceType, projected, create, TaskField(definition, serviceType), singleton ? $"s.Root.{build}()" : $"{build}()", checkRoot: true);
            int[] disposable = [.. Enumerable.Range(0, layers.Length).Where(n => layers[n].Disposal != Disposal.None)];
            int[] inCatch = [.. disposable.Where(static n => n > 0)];
            string layerOwner = singleton ? "__singletons." : string.Empty;
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private async {projected} {build}()");
            writer.WriteLine('{');
            writer.Indentation++;
            writer.WriteLine($"{self} c = this;");
            WriteAsyncLayerLocals(writer, definition, serviceType, chain, arguments);
            writer.WriteLine($"{implementation} instance = await {Get(definition)}().ConfigureAwait(false);");
            for(int n = 0; n < layers.Length; n++)
            {
                if(inCatch.Contains(n))
                {
                    writer.WriteLine($"{types.CSharp(layers[n].Type)}? l{n} = null;");
                }
                else
                {
                    writer.WriteLine($"{types.CSharp(layers[n].Type)} l{n};");
                }
            }

            if(inCatch.Length > 0)
            {
                writer.WriteLine("try");
                writer.WriteLine('{');
                writer.Indentation++;
            }

            for(int n = layers.Length - 1; n >= 0; n--)
            {
                writer.WriteLine($"l{n} = {AsyncLayerCall(types, definition, serviceType, chain, n, Layer(definition, serviceType, n), arguments)};");
            }

            if(inCatch.Length > 0)
            {
                // The layers that are created are disposed, outer layers first. The instance belongs to its own field
                writer.Indentation--;
                writer.WriteLine('}');
                writer.WriteLine("catch");
                writer.WriteLine('{');
                foreach(int n in inCatch)
                {
                    writer.WriteLine($"    if(l{n} is not null)");
                    writer.WriteLine("    {");
                    writer.WriteLine($"        await __DisposeLostAsync(l{n}).ConfigureAwait(false);");
                    writer.WriteLine("    }");
                    writer.WriteLine();
                }

                writer.WriteLine("    throw;");
                writer.WriteLine('}');
                writer.WriteLine();
            }

            // The layers are stored after the whole chain is built. Then the same check as for a synchronous chain: this
            // side and a disposal that started meanwhile compete for each layer, so that it is disposed exactly one time
            foreach(int n in disposable)
            {
                writer.WriteLine($"{Interlocked}.Exchange(ref {layerOwner}{LayerField(definition, serviceType, n)}, l{n});");
            }

            writer.WriteLine($"if({Volatile}.Read(ref __disposed) != 0)");
            writer.WriteLine('{');
            foreach(int n in disposable)
            {
                writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref {layerOwner}{LayerField(definition, serviceType, n)}, null, l{n}), l{n}))");
                writer.WriteLine("    {");
                writer.WriteLine($"        await __DisposeLostAsync(l{n}).ConfigureAwait(false);");
                writer.WriteLine("    }");
                writer.WriteLine();
            }

            writer.WriteLine($"    throw new global::System.ObjectDisposedException(\"{plan.Container.Name}\");");
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine($"return ({service})l0;");
            writer.Indentation--;
            writer.WriteLine('}');
        }
    }

    /// <summary>
    /// Stores the instance with a full fence. The check of the disposed flag follows, and a plain store could be
    /// reordered after that read, so a concurrent disposal could miss the instance.
    /// </summary>
    private static void WriteStore(SourceWriter writer, string field)
        => writer.WriteLine($"{Interlocked}.Exchange(ref {field}, instance);");

    /// <summary>
    /// Whether the container caches a task: it has a Singleton or a Scoped asynchronous closed definition. Such a
    /// container has the field <c>__disposing</c>, which its disposal sets before it reads the cached tasks.
    /// </summary>
    private static bool CachesTasks(ContainerPlan plan)
        => plan.Definitions.Any(static d => d.Definition.IsAsync && IsStored(d.Definition, d.Definition.Lifetime));

    /// <summary>
    /// Writes the check that a resolver makes after it stores a task in <paramref name="variable"/>: when the disposal
    /// of the owner started, the disposal possibly read the cached tasks before the store, so the resolver observes
    /// the failure of the task itself (Container.Output.spec, "Asynchronous closed definitions" under "Disposal").
    /// The resolver writes the task and then reads the mark. The disposal writes the mark and then reads the tasks.
    /// Each write is a full barrier, so at least one side sees the other.
    /// </summary>
    private static void WriteObserveLate(SourceWriter writer, bool singleton, string variable)
    {
        writer.WriteLine();
        writer.WriteLine($"if({Volatile}.Read(ref {(singleton ? "s.Root.__disposing" : "__disposing")}) != 0)");
        writer.WriteLine('{');
        writer.WriteLine($"    __ObserveLate({variable});");
        writer.WriteLine('}');
    }

    private static void WriteExisting(SourceWriter writer, string field)
    {
        writer.WriteLine($"if({field} is {{ }} existing)");
        writer.WriteLine('{');
        writer.WriteLine("    return existing;");
        writer.WriteLine('}');
        writer.WriteLine();
    }

    /// <summary>
    /// Writes the method that creates and stores the <c>Task&lt;S&gt;</c> of a service type of a Singleton or a Scoped
    /// asynchronous closed definition: its projection, the task of its decorator chain, or its erased task. A lock
    /// protects the step "create and store the task" for each strategy but <c>None</c>, as for the task of the instance
    /// (Container.Output.spec, "Asynchronous closed definitions"): the lock of the task for a Singleton (see
    /// <see cref="LockOf"/>), and the lock of the container for a Scoped. When the disposal removes the task (see
    /// <see cref="IsRemovedAtDisposal"/>), the method checks the disposal after it stores the task, and removes a task
    /// that it stored too late. It does not throw: the task can still run, and the caller awaits it.
    /// </summary>
    /// <param name="start">The expression that creates the task. For a Singleton it can use the local <c>s</c>.</param>
    /// <param name="checkRoot">Whether a Scoped throws on the root before it creates the task, so that the root does not keep a failed task.</param>
    private static void WriteCreateTask(SourceWriter writer, ContainerPlan plan, ClosedDefinition definition, TypeRef serviceType, string type, string name, string field, string start, bool checkRoot)
    {
        bool singleton = definition.Lifetime == Lifetime.Singleton;
        string stored = singleton ? $"s.{field}" : field;
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {type} {name}()");
        writer.WriteLine('{');
        writer.Indentation++;
        if(singleton)
        {
            writer.WriteLine("__Singletons s = __singletons;");
        }
        else if(checkRoot)
        {
            // The root throws at once, as for the instance, and does not cache a failed task
            writer.WriteLine("if(__isRoot)");
            writer.WriteLine('{');
            writer.WriteLine($"    throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"Cannot resolve scoped service '{KeyNames.Definition(definition)}' from the root container.", quote: true)});");
            writer.WriteLine('}');
            writer.WriteLine();
        }

        if(plan.Container.ThreadSafeStrategy == StrategyNone)
        {
            // No guarantee: concurrent first resolution can create more than one task
            WriteExisting(writer, stored);
            writer.WriteLine($"{type} created = {start};");
            writer.WriteLine($"{Interlocked}.Exchange(ref {stored}, created);");
        }
        else
        {
            writer.WriteLine($"{type} created;");
            if(singleton)
            {
                writer.WriteLine($"lock(s.{LockOf(field)})");
            }
            else
            {
                writer.WriteLine("lock(__scopedLock)");
            }

            writer.WriteLine('{');
            writer.Indentation++;
            WriteExisting(writer, stored);
            writer.WriteLine($"created = {start};");
            writer.WriteLine($"{Interlocked}.Exchange(ref {stored}, created);");
            writer.Indentation--;
            writer.WriteLine('}');
        }

        WriteObserveLate(writer, singleton, "created");
        if(IsRemovedAtDisposal(definition, serviceType))
        {
            writer.WriteLine();
            writer.WriteLine($"if({Volatile}.Read(ref {(singleton ? "s.Root.__disposed" : "__disposed")}) != 0)");
            writer.WriteLine('{');
            writer.WriteLine($"    {Interlocked}.CompareExchange(ref {stored}, null, created);");
            writer.WriteLine('}');
        }

        writer.WriteLine();
        writer.WriteLine("return created;");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>Writes the local <c>c</c>: the container that resolves the dependencies. A Singleton uses the root.</summary>
    private static void WriteContext(SourceWriter writer, bool singleton, string self)
        => writer.WriteLine($"{self} c = {(singleton ? "s.Root" : "this")};");

    /// <summary>
    /// Writes <c>instance = new ...</c> and the injection steps with each argument resolved on <c>c</c>. A Transient has
    /// no failure handling: a disposable Transient is an error of the container (Container.Output.spec, "Failure during
    /// creation").
    /// </summary>
    private static void WriteCreation(TypeWriter types, SourceWriter writer, ContainerPlan plan, int index, bool declare)
    {
        DefinitionPlan definition = plan.Definitions[index];
        ClosedDefinition closed = definition.Definition;
        CreationWriter.Write(
            types,
            writer,
            closed,
            declare,
            i => Argument(types, plan, definition, i),
            (i, member) => Assignment(types, plan, definition, i, member),
            closed.Lifetime != Lifetime.Transient && closed.Disposal != Disposal.None,
            i => EntryOptional(types, plan, definition, i));
    }

    /// <summary>
    /// The argument of an optional dependency of an imported closed definition: not supplied when the container has no
    /// candidate, supplied when the fallback provider returns a service, and supplied in the other cases.
    /// </summary>
    private static EntryArgument EntryOptional(TypeWriter types, ContainerPlan plan, DefinitionPlan definition, int index) => definition.Arguments[index] switch
    {
        { Kind: ArgumentKind.Default } => EntryArgument.Missing,
        { Kind: ArgumentKind.Fallback } fallback => EntryArgument.FromProvider(FallbackGet(types, "c.__Fallback()", definition.Definition.Dependencies[index], fallback.Key)),
        _ => EntryArgument.Supplied(Argument(types, plan, definition, index)),
    };

    /// <summary>
    /// The assignment of an injected field or property. A member that keeps its initializer is assigned only when a
    /// service is found (Semantics.spec, "Dependency resolution").
    /// </summary>
    private static string? Assignment(TypeWriter types, ContainerPlan plan, DefinitionPlan definition, int index, string member)
    {
        Dependency dependency = definition.Definition.Dependencies[index];
        ArgumentPlan argument = definition.Arguments[index];
        if(dependency.Optional != OptionalMode.KeepInitializer || argument.Kind is not (ArgumentKind.Default or ArgumentKind.Fallback))
        {
            return $"instance.{member} = {Argument(types, plan, definition, index)};";
        }

        return argument.Kind == ArgumentKind.Fallback
            ? KeepInitializer(types, FallbackGet(types, "c.__Fallback()", dependency, argument.Key), dependency, index, member)
            : null;
    }

    /// <summary>Assigns a service that a provider returns, and keeps the initializer when it returns <see langword="null"/>.</summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="get">The expression that returns the service as <see cref="object"/>.</param>
    /// <param name="dependency">The member.</param>
    /// <param name="index">The index of the dependency, for the name of a pattern variable.</param>
    /// <param name="member">The name of the member.</param>
    internal static string KeepInitializer(TypeWriter types, string get, Dependency dependency, int index, string member)
        => $"if({get} is {PatternType(types, dependency)} v{index}) instance.{member} = ({types.CSharp(dependency.Type)})v{index};";

    /// <summary>The expression of one argument, with a static cast to the parameter type.</summary>
    private static string Argument(TypeWriter types, ContainerPlan plan, DefinitionPlan definition, int index)
    {
        Dependency parameter = definition.Definition.Dependencies[index];
        string type = types.CSharp(parameter.Type);
        ArgumentPlan argument = definition.Arguments[index];
        return argument.Kind switch
        {
            ArgumentKind.Self => $"({type})c",
            ArgumentKind.Root => $"({type})c.__singletons.Root",
            ArgumentKind.Default => $"({type})({DefaultValue(parameter)})",
            ArgumentKind.Fallback => FallbackArgument(types, "c.__Fallback()", parameter, index, argument.Key),
            ArgumentKind.ServiceKey => ServiceKeyArgument(definition.Definition.Key!),
            ArgumentKind.Inner => "inner",
            ArgumentKind.Collection => $"({type})c.{All(plan.Collections[argument.Target])}()",
            ArgumentKind.Wrapper => $"c.{Wrap(plan.Wrappers[argument.Target])}()",
            ArgumentKind.Pair => $"c.{Pair(plan.Pairs[argument.Target])}()",
            ArgumentKind.Keyed => $"({type})c.{Keyed(plan.KeyedCollections[argument.Target])}()",
            ArgumentKind.Unavailable => $"__ThrowUnavailable<{type}>({SymbolDisplay.FormatLiteral($"'{KeyNames.Definition(definition.Definition)} → {parameter.Name}' has no registration; only the caller of a Func that creates '{KeyNames.Definition(definition.Definition)}' supplies it.", quote: true)})",
            ArgumentKind.ErrorNode => $"__ThrowUnavailable<{type}>({SymbolDisplay.FormatLiteral($"'{KeyNames.Definition(definition.Definition)} → {parameter.Name}' depends on a registration that has an error.", quote: true)})",
            _ => Service(types, plan, argument.Target, parameter.Type, "c."),
        };
    }

    /// <summary>
    /// The expression that resolves a missing dependency from the fallback provider (Container.Output.spec, "Behavior for
    /// each request"). A required one throws when the result is <see langword="null"/>. An optional one uses its default
    /// value. A value type is unboxed: a pattern cannot use <c>Nullable&lt;U&gt;</c>, so the test is on <c>U</c>.
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="provider">The expression of the fallback provider.</param>
    /// <param name="parameter">The dependency.</param>
    /// <param name="index">The index of the dependency, for the name of a pattern variable.</param>
    /// <param name="key">The key that the dependency asks for, or <see langword="null"/>.</param>
    internal static string FallbackArgument(TypeWriter types, string provider, Dependency parameter, int index, KeyRef? key)
    {
        string type = types.CSharp(parameter.Type);
        string keyed = $"{DependencyInjection}.ServiceProviderKeyedServiceExtensions";
        if(parameter.Optional == OptionalMode.Required)
        {
            return key is null
                ? $"({type}){DependencyInjection}.ServiceProviderServiceExtensions.GetRequiredService({provider}, {types.TypeOf(parameter.Type)})"
                : $"({type}){keyed}.GetRequiredKeyedService({provider}, {types.TypeOf(parameter.Type)}, {KeyNames.Expression(key)})";
        }

        string get = FallbackGet(types, provider, parameter, key);
        if(!parameter.IsValueType)
        {
            if(parameter.Optional == OptionalMode.Nullable)
            {
                return $"({type}?){get}";
            }

            // The parameter type can be non-nullable (IRepo repo = null!), so a null default has "!"
            return IsNullDefault(parameter)
                ? $"({type}){get}!"
                : $"({type}?){get} ?? ({type})({DefaultValue(parameter)})";
        }

        return $"{get} is {PatternType(types, parameter)} v{index} ? ({type})v{index} : ({type})({DefaultValue(parameter)})";
    }

    /// <summary>The expression that asks a provider for an optional dependency, as <see cref="object"/>.</summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="provider">The expression of the provider.</param>
    /// <param name="dependency">The dependency.</param>
    /// <param name="key">The key that the dependency asks for, or <see langword="null"/>.</param>
    internal static string FallbackGet(TypeWriter types, string provider, Dependency dependency, KeyRef? key)
        => key is null
            ? $"{provider}.GetService({types.TypeOf(dependency.Type)})"
            : $"{DependencyInjection}.ServiceProviderKeyedServiceExtensions.GetKeyedService({provider}, {types.TypeOf(dependency.Type)}, {KeyNames.Expression(key)})";

    /// <summary>
    /// The value of an optional wrapper whose <c>T</c> a provider resolves: the service, or the default value of <c>T</c>
    /// when the provider returns <see langword="null"/>. The generator does not know whether <c>T</c> is a value type, and
    /// a cast of <see langword="null"/> to a value type throws, so the expression tests for <see langword="null"/> first. An
    /// object of another type still throws <see cref="InvalidCastException"/>.
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="get">The expression that returns the service as <see cref="object"/>.</param>
    /// <param name="core">The type <c>T</c>.</param>
    /// <param name="variable">The name of the pattern variable.</param>
    internal static string OptionalValue(TypeWriter types, string get, TypeRef core, string variable)
    {
        string type = types.CSharp(core);
        return $"{get} is {{ }} {variable} ? ({type}){variable} : default({type})!";
    }

    /// <summary>Whether an optional reference type has <see langword="null"/> as its default value: it needs no <c>??</c>.</summary>
    internal static bool IsNullDefault(Dependency dependency)
        => !dependency.IsValueType && dependency.Optional == OptionalMode.Default && dependency.DefaultValue is null or "default";

    /// <summary>The type that a pattern tests: a pattern cannot use <c>Nullable&lt;U&gt;</c>, so the test is on <c>U</c>.</summary>
    internal static string PatternType(TypeWriter types, Dependency dependency)
        => types.CSharp(dependency.Type is NamedTypeRef { MetadataName: "System.Nullable`1", Arguments: [TypeRef underlying] } ? underlying : dependency.Type);

    /// <summary>
    /// The argument of a <c>[ServiceKey]</c> parameter: the key expression of the closed definition, without a cast. When
    /// the parameter type is not compatible with the key, the compiler reports it (Annotations.spec, "Key specification").
    /// </summary>
    internal static string ServiceKeyArgument(KeyRef key) => KeyNames.Expression(key);

    /// <summary>
    /// The default value of a missing optional dependency, before the cast to the parameter type. A <c>null</c> of a
    /// reference type gets <c>!</c>: the parameter type has no nullable annotation in the generated code.
    /// </summary>
    internal static string DefaultValue(Dependency parameter)
        => parameter.DefaultValue is { } value and not "default" ? value
            : parameter.IsValueType ? "default" : "default!";

    /// <summary>
    /// The implementation parts of the partial accessors. Each one calls the internal resolver directly, without the
    /// lookup table (Container.Output.spec, "Partial accessors").
    /// </summary>
    private static void WriteAccessors(TypeWriter types, SourceWriter writer, ContainerPlan plan)
    {
        foreach(AccessorPlan accessor in plan.Accessors)
        {
            PartialAccessor member = accessor.Accessor;
            writer.WriteLine();
            if(!member.HasGeneratedCode)
            {
                writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            }

            writer.WriteLine($"{member.Modifiers} {member.ReturnType} {KeyNames.Identifier(member.Name)}{(member.IsProperty ? string.Empty : "()")}");
            writer.WriteLine('{');
            writer.Indentation++;
            if(member.IsProperty)
            {
                writer.WriteLine("get");
                writer.WriteLine('{');
                writer.Indentation++;
            }

            writer.WriteLine("__ThrowIfDisposed();");
            switch(accessor.Argument.Kind)
            {
                case ArgumentKind.Self:
                    writer.WriteLine($"return ({member.ReturnType})this;");
                    break;
                case ArgumentKind.Root:
                    writer.WriteLine($"return ({member.ReturnType})__singletons.Root;");
                    break;
                case ArgumentKind.Default:
                    writer.WriteLine("return null;");
                    break;
                case ArgumentKind.Collection:
                    writer.WriteLine($"return ({member.ReturnType}){All(plan.Collections[accessor.Argument.Target])}();");
                    break;
                case ArgumentKind.Wrapper:
                    writer.WriteLine($"return {Wrap(plan.Wrappers[accessor.Argument.Target])}();");
                    break;
                case ArgumentKind.Pair:
                    writer.WriteLine($"return {Pair(plan.Pairs[accessor.Argument.Target])}();");
                    break;
                case ArgumentKind.Keyed:
                    writer.WriteLine($"return ({member.ReturnType}){Keyed(plan.KeyedCollections[accessor.Argument.Target])}();");
                    break;
                case ArgumentKind.ErrorNode:
                    writer.WriteLine($"throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"'{plan.Container.Type.SortName} → {member.Name}' depends on a registration that has an error.", quote: true)});");
                    break;
                case ArgumentKind.Fallback:
                    Dependency dependency = new(member.Type, member.Name, false, member.IsOptional ? OptionalMode.Nullable : OptionalMode.Required);
                    writer.WriteLine($"return {FallbackArgument(types, "__Fallback()", dependency, 0, accessor.Argument.Key)};");
                    break;
                default:
                    ClosedDefinition target = plan.Definitions[accessor.Argument.Target].Definition;
                    if(target.ChainOf(member.Type).Length > 0)
                    {
                        writer.WriteLine($"return {Chain(target, member.Type)}();");
                    }
                    else
                    {
                        writer.WriteLine($"return ({member.ReturnType}){Get(target)}();");
                    }

                    break;
            }

            if(member.IsProperty)
            {
                writer.Indentation--;
                writer.WriteLine('}');
            }

            writer.Indentation--;
            writer.WriteLine('}');
        }
    }

    /// <summary>
    /// The lookup tables (Container.Output.spec, "Lookup by Type"): <c>__lookup</c> without a key, <c>__keyedLookup</c>
    /// by type and key, and <c>__collections</c>, which gives the collection of a known service type for a key that has no
    /// registration. The keyed table is built when the container type is initialized: it reads each symbol key one time,
    /// and two keys that are equal at run time on the same type throw. Each collection type of a collection resolves
    /// through the resolver of that collection.
    /// </summary>
    private static void WriteLookup(TypeWriter types, SourceWriter writer, ContainerPlan plan, string self)
    {
        bool fallback = plan.Container.IntegrateServiceProvider;
        string function = $"global::System.Func<{self}, object>";
        string keyedFunction = $"global::System.Func<{self}, object, object>";
        string typeAndKey = "(global::System.Type, object)";
        LookupEntry[] keyed = [.. plan.Lookup.Where(static e => e.Key is not null)];
        CollectionPlan[] keyedCollections = [.. plan.Collections.Where(static c => c.Key is not null)];
        CollectionPlan[] demandOnly = [.. keyedCollections.Where(c => !keyed.Any(e => e.ServiceType.Equals(c.Element) && e.Key!.Equals(c.Key)))];
        (WrapperPlan Wrapper, string Expression)[] keyedWrappers = [.. LookupWrappers(plan).Where(static w => w.Wrapper.Key is not null)];

        // An asynchronous service S itself counts as not registered, and it does not go to the fallback provider
        // (Container.Output.spec, "Lookup rules"): its entry returns null, and IsService knows the entry by its delegate.
        // The fields come before the tables, whose initializers read them
        if(plan.Lookup.Any(e => e.Key is null && IsAsyncOnly(plan, e)))
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static readonly {function} __async = static _ => null!;");
        }

        if(keyed.Any(e => IsAsyncOnly(plan, e)))
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static readonly {keyedFunction} __asyncKeyed = static (_, _) => null!;");
        }

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static readonly global::System.Collections.Frozen.FrozenDictionary<global::System.Type, {function}> __lookup =");
        writer.Indentation++;
        writer.WriteLine($"global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(new global::System.Collections.Generic.Dictionary<global::System.Type, {function}>");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("{ typeof(global::System.IServiceProvider), static c => c },");
        writer.WriteLine("{ typeof(global::Microsoft.Extensions.DependencyInjection.IServiceScopeFactory), static c => c.__singletons.Root },");
        writer.WriteLine("{ typeof(global::Microsoft.Extensions.DependencyInjection.IServiceProviderIsService), static c => c.__singletons.Root },");
        writer.WriteLine("{ typeof(global::Microsoft.Extensions.DependencyInjection.IServiceProviderIsKeyedService), static c => c.__singletons.Root },");
        if(!plan.Lookup.Any(entry => entry.Key is null && entry.ServiceType.Equals(plan.Container.Type)))
        {
            writer.WriteLine($"{{ typeof({self}), static c => c }},");
        }

        // By service type: the service, then its collection types. Only the registrations without a key
        foreach(CollectionPlan collection in plan.Collections.Where(static c => c.Key is null && !c.AnyKey))
        {
            string service = types.CSharp(collection.Element);
            if(plan.Lookup.FirstOrDefault(e => e.Key is null && e.ServiceType.Equals(collection.Element)) is { } entry)
            {
                if(IsAsyncOnly(plan, entry))
                {
                    writer.WriteLine($"{{ {types.TypeOf(entry.ServiceType)}, __async }},");
                }
                else
                {
                    writer.WriteLine($"{{ {types.TypeOf(entry.ServiceType)}, static c => {Single(types, plan, entry, service)} }},");
                }

                // Task<S> of each service type that an asynchronous closed definition provides
                if(HasAsync(plan, entry))
                {
                    writer.WriteLine($"{{ {types.TaskOf(entry.ServiceType)}, static c => {SingleTask(types, plan, entry)} }},");
                }
            }

            foreach(string type in CollectionTypes(types, collection))
            {
                writer.WriteLine($"{{ {type}, static c => c.{All(collection)}() }},");
            }
        }

        // The wrappers that a dependency site asks for (Container.Output.spec, "Contents of the table")
        foreach((WrapperPlan wrapper, string expression) in LookupWrappers(plan).Where(static w => w.Wrapper.Key is null))
        {
            writer.WriteLine($"{{ {types.TypeOf(wrapper.Type)}, static c => {expression} }},");
        }

        // The collections of pairs and the dictionaries for all keyed registrations (no key or AnyKey at the site)
        foreach(KeyedCollectionPlan all in plan.KeyedCollections.Where(static k => k.Key is null))
        {
            foreach(string type in KeyedTypes(types, all))
            {
                writer.WriteLine($"{{ {type}, static c => c.{Keyed(all)}() }},");
            }
        }

        writer.Indentation--;
        writer.WriteLine("});");
        writer.Indentation--;

        // A known collection type with a key that has no registration: an empty collection, merged with the fallback
        // provider. A collection of wrappers does not merge
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static readonly global::System.Collections.Frozen.FrozenDictionary<global::System.Type, {keyedFunction}> __collections =");
        writer.Indentation++;
        writer.WriteLine($"global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(new global::System.Collections.Generic.Dictionary<global::System.Type, {keyedFunction}>");
        writer.WriteLine('{');
        writer.Indentation++;
        foreach(IGrouping<TypeRef, CollectionPlan> group in plan.Collections.GroupBy(static c => c.Element))
        {
            string service = types.CSharp(group.Key);
            foreach(string type in group.SelectMany(c => CollectionTypes(types, c)).Distinct())
            {
                if(types.IsErased(group.Key))
                {
                    // The wrapper entry of the module creates the array of the element type
                    // A collection of wrappers does not merge (Container.Output.spec, "Behavior for each request")
                    string empty = fallback && group.First().Wrapper is null
                        ? types.WrapEnumerable(group.Key, $"__MergeKeyedErased(c.__Fallback(), key, {types.EnumerableOf(group.Key)}, global::System.Array.Empty<object>())")
                        : types.WrapEnumerable(group.Key, "global::System.Array.Empty<object>()");
                    writer.WriteLine($"{{ {type}, static (c, key) => {empty} }},");
                }
                else if(fallback && group.First().Wrapper is null)
                {
                    writer.WriteLine($"{{ {type}, static (c, key) => __MergeKeyed(c.__Fallback(), key, global::System.Array.Empty<{service}>()) }},");
                }
                else
                {
                    writer.WriteLine($"{{ {type}, static (c, _) => global::System.Array.Empty<{service}>() }},");
                }
            }
        }

        writer.Indentation--;
        writer.WriteLine("});");
        writer.Indentation--;

        // The types of the collections of pairs and the dictionaries for all keyed registrations: a request with AnyKey
        // gets the same content as a request without a key, so IsKeyedService is true for them
        KeyedCollectionPlan[] allKeyed = [.. plan.KeyedCollections.Where(static k => k.Key is null)];
        if(allKeyed.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private static readonly global::System.Collections.Frozen.FrozenSet<global::System.Type> __allKeyed =");
            writer.Indentation++;
            writer.WriteLine("global::System.Collections.Frozen.FrozenSet.ToFrozenSet(new global::System.Type[]");
            writer.WriteLine('{');
            writer.Indentation++;
            foreach(string type in allKeyed.SelectMany(k => KeyedTypes(types, k)).Distinct())
            {
                writer.WriteLine($"{type},");
            }

            writer.Indentation--;
            writer.WriteLine("});");
            writer.Indentation--;
        }

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static readonly global::System.Collections.Frozen.FrozenDictionary<{typeAndKey}, {keyedFunction}> __keyedLookup = __BuildKeyedLookup();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static global::System.Collections.Frozen.FrozenDictionary<{typeAndKey}, {keyedFunction}> __BuildKeyedLookup()");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine($"global::System.Collections.Generic.Dictionary<{typeAndKey}, {keyedFunction}> table = new global::System.Collections.Generic.Dictionary<{typeAndKey}, {keyedFunction}>();");
        KeyedCollectionPlan[] keyedPairs = [.. plan.KeyedCollections.Where(static k => k.Key is not null)];
        bool hasKeys = keyed.Length > 0 || keyedCollections.Length > 0 || keyedWrappers.Length > 0 || plan.Pairs.Length > 0 || keyedPairs.Length > 0;
        if(hasKeys)
        {
            writer.WriteLine($"global::System.Collections.Generic.HashSet<{typeAndKey}> keys = new global::System.Collections.Generic.HashSet<{typeAndKey}>();");

            // Each key is read one time
            Dictionary<string, string> variables = [];
            foreach(KeyRef key in keyed.Select(static e => e.Key!)
                .Concat(keyedCollections.Select(static c => c.Key!))
                .Concat(keyedWrappers.Select(static w => w.Wrapper.Key!))
                .Concat(plan.Pairs.Select(static p => p.Key))
                .Concat(keyedPairs.Select(static k => k.Key!)))
            {
                if(!variables.ContainsKey(key.Canonical))
                {
                    string variable = $"k{variables.Count}";
                    variables[key.Canonical] = variable;
                    writer.WriteLine($"object {variable} = {KeyNames.Expression(key)};");
                }
            }

            foreach(LookupEntry entry in keyed)
            {
                string service = types.CSharp(entry.ServiceType);
                if(IsAsyncOnly(plan, entry))
                {
                    writer.WriteLine($"__AddKeyed(table, keys, {types.TypeOf(entry.ServiceType)}, {variables[entry.Key!.Canonical]}, __asyncKeyed);");
                }
                else
                {
                    writer.WriteLine($"__AddKeyed(table, keys, {types.TypeOf(entry.ServiceType)}, {variables[entry.Key!.Canonical]}, static (c, _) => {Single(types, plan, entry, service)});");
                }

                if(HasAsync(plan, entry))
                {
                    writer.WriteLine($"__AddKeyed(table, keys, {types.TaskOf(entry.ServiceType)}, {variables[entry.Key!.Canonical]}, static (c, _) => {SingleTask(types, plan, entry)});");
                }

                if(keyedCollections.FirstOrDefault(c => c.Element.Equals(entry.ServiceType) && c.Key!.Equals(entry.Key)) is { } collection)
                {
                    WriteKeyedCollection(collection, variables[entry.Key!.Canonical]);
                }
            }

            // The keyed collections that only a dependency site asks for, after all registered keys. Only registered keys
            // throw (Semantics.spec, "Keyed services"). A key that is equal at run time to a key of the table uses the
            // collection of that key, as a lookup with Equals does (Container.Output.spec, "Lookup rules")
            foreach(CollectionPlan collection in demandOnly)
            {
                foreach(string type in CollectionTypes(types, collection))
                {
                    writer.WriteLine($"__TryAddKeyed(table, keys, {type}, {types.EnumerableOf(collection.Element)}, {variables[collection.Key!.Canonical]}, static (c, _) => c.{All(collection)}());");
                }
            }

            // A keyed wrapper of a registration has its key, and registered keys are not equal at run time. A key of a
            // wrapper of the fallback provider that is equal to a key of the table uses that entry
            foreach((WrapperPlan wrapper, string expression) in keyedWrappers)
            {
                writer.WriteLine($"table.TryAdd(({types.TypeOf(wrapper.Type)}, {variables[wrapper.Key!.Canonical]}), static (c, _) => {expression});");
            }

            // A pair has the key of its registration, the same as a keyed wrapper
            foreach(PairPlan pair in plan.Pairs)
            {
                writer.WriteLine($"table.TryAdd(({types.TypeOf(pair.Type)}, {variables[pair.Key.Canonical]}), static (c, _) => c.{Pair(pair)}());");
            }

            // A collection of pairs or a dictionary for one key
            foreach(KeyedCollectionPlan keyedPair in keyedPairs)
            {
                foreach(string type in KeyedTypes(types, keyedPair))
                {
                    writer.WriteLine($"table.TryAdd(({type}, {variables[keyedPair.Key!.Canonical]}), static (c, _) => c.{Keyed(keyedPair)}());");
                }
            }

            // AnyKey: all registrations of the type that have a key, in the ordering. One service with AnyKey throws, as in MS.DI
            foreach(IGrouping<TypeRef, LookupEntry> group in keyed.GroupBy(static e => e.ServiceType))
            {
                writer.WriteLine($"table.Add(({types.TypeOf(group.Key)}, {DependencyInjection}.KeyedService.AnyKey), static (_, _) => throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"KeyedService.AnyKey cannot be used to resolve a single service of type '{TypeNames.Display(group.Key)}'.", quote: true)}));");
            }

            // The Task<S> of an asynchronous service is one service too
            HashSet<TypeRef> asyncTasks = [];
            foreach(IGrouping<TypeRef, LookupEntry> group in keyed.Where(e => HasAsync(plan, e)).GroupBy(static e => e.ServiceType))
            {
                asyncTasks.Add(group.Key);
                writer.WriteLine($"table.TryAdd(({types.TaskOf(group.Key)}, {DependencyInjection}.KeyedService.AnyKey), static (_, _) => throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"KeyedService.AnyKey cannot be used to resolve a single service of type 'System.Threading.Tasks.Task<{TypeNames.Display(group.Key)}>'.", quote: true)}));");
            }

            // A keyed wrapper or a pair is one service too, so AnyKey throws for its type in the same way
            foreach(TypeRef single in keyedWrappers
                // The Task<S> of a service type with an asynchronous candidate is written already
                .Where(w => !(WrapperRequest.Parse(w.Wrapper.Type) is { IsTask: true, Deferred: DeferredKind.None, Shape: RequestShape.Single, KeyValuePair: false } task && asyncTasks.Contains(task.Core)))
                .Select(static w => w.Wrapper.Type)
                .Concat(plan.Pairs.Select(static p => p.Type))
                .GroupBy(static t => t.CanonicalString, StringComparer.Ordinal)
                .Select(static g => g.First()))
            {
                writer.WriteLine($"table.TryAdd(({types.TypeOf(single)}, {DependencyInjection}.KeyedService.AnyKey), static (_, _) => throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"KeyedService.AnyKey cannot be used to resolve a single service of type '{TypeNames.Display(single)}'.", quote: true)}));");
            }
        }

        foreach(CollectionPlan collection in plan.Collections.Where(static c => c.AnyKey))
        {
            foreach(string type in CollectionTypes(types, collection))
            {
                writer.WriteLine($"table.Add(({type}, {DependencyInjection}.KeyedService.AnyKey), static (c, _) => c.{All(collection)}());");
            }
        }

        // A collection of pairs or a dictionary for all keyed registrations: AnyKey asks for the same content as no key
        // (Analysis.Model.spec, "Grammar of wrapper types")
        foreach(KeyedCollectionPlan all in allKeyed)
        {
            foreach(string type in KeyedTypes(types, all))
            {
                writer.WriteLine($"table.TryAdd(({type}, {DependencyInjection}.KeyedService.AnyKey), static (c, _) => c.{Keyed(all)}());");
            }
        }

        writer.WriteLine("return global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(table);");
        writer.Indentation--;
        writer.WriteLine('}');

        // Only a registered key is added with the check for keys that are equal at run time
        if(keyed.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static void __AddKeyed(global::System.Collections.Generic.Dictionary<{typeAndKey}, {keyedFunction}> table, global::System.Collections.Generic.HashSet<{typeAndKey}> keys, global::System.Type type, object key, {keyedFunction} factory)");
            writer.WriteLine('{');
            writer.WriteLine($"    if(keys.TryGetValue((type, key), out {typeAndKey} existing))");
            writer.WriteLine("    {");
            writer.WriteLine($"        throw new {InvalidOperation}(\"Two keys of '\" + type + \"' are equal at run time: '\" + existing.Item2 + \"' and '\" + key + \"'.\");");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    keys.Add((type, key));");
            writer.WriteLine("    table.Add((type, key), factory);");
            writer.WriteLine('}');
        }

        if(demandOnly.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static void __TryAddKeyed(global::System.Collections.Generic.Dictionary<{typeAndKey}, {keyedFunction}> table, global::System.Collections.Generic.HashSet<{typeAndKey}> keys, global::System.Type type, global::System.Type enumerable, object key, {keyedFunction} factory)");
            writer.WriteLine('{');
            writer.WriteLine("    if(!keys.Add((type, key)))");
            writer.WriteLine("    {");
            writer.WriteLine("        return;");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    // Each collection resolver returns an array of the element, which implements each collection type");
            writer.WriteLine($"    table.Add((type, key), table.TryGetValue((enumerable, key), out {keyedFunction}? existing) ? existing : factory);");
            writer.WriteLine('}');
        }

        void WriteKeyedCollection(CollectionPlan collection, string variable)
        {
            foreach(string type in CollectionTypes(types, collection))
            {
                writer.WriteLine($"__AddKeyed(table, keys, {type}, {variable}, static (c, _) => c.{All(collection)}());");
            }
        }
    }

    /// <summary>
    /// The wrappers in the lookup table, one for each wrapper type and key, with the expression of the entry
    /// (Container.Output.spec, "Contents of the table"). When a wrapper of a service of the fallback provider has a
    /// required and an optional dependency site, the table uses the required one, which throws when the fallback
    /// provider does not have the service. A wrapper that only the element of a collection asks for follows the rule of
    /// a single service: with more than one candidate, the entry throws.
    /// </summary>
    private static IEnumerable<(WrapperPlan Wrapper, string Expression)> LookupWrappers(ContainerPlan plan)
    {
        foreach(IGrouping<(string, string), WrapperPlan> group in plan.Wrappers.GroupBy(static w => (w.Type.CanonicalString, KeyRef.CanonicalOf(w.Key))))
        {
            WrapperPlan[] sites = [.. group.Where(static w => w.Site)];
            WrapperPlan first = sites.FirstOrDefault(static w => w.Required) ?? sites.FirstOrDefault() ?? group.First();

            // The table always has Task<S> of a service type with an asynchronous candidate, without a demand
            if(first.Request is { IsTask: true, Deferred: DeferredKind.None }
                && plan.Lookup.Any(e => e.ServiceType.Equals(first.Request.Core) && KeyRef.CanonicalOf(e.Key) == group.Key.Item2 && HasAsync(plan, e)))
            {
                continue;
            }

            if(sites.Length > 0 || group.Count() == 1)
            {
                yield return (first, $"c.{Wrap(first)}()");
                continue;
            }

            yield return (first, Ambiguous(plan, first.Type, first.Key, group.Select(static w => w.Target)));
        }
    }

    /// <summary>The expression that throws for a type and key that more than one candidate provides.</summary>
    private static string Ambiguous(ContainerPlan plan, TypeRef type, KeyRef? key, IEnumerable<int> candidates)
    {
        string names = string.Join(", ", candidates.Select(i => KeyNames.Definition(plan.Definitions[i].Definition)));
        string display = key is null ? TypeNames.Display(type) : $"{TypeNames.Display(type)} (Key: {KeyNames.Display(key)})";
        return $"throw new {InvalidOperation}({SymbolDisplay.FormatLiteral($"More than one registration provides '{display}': {names}.", quote: true)})";
    }

    /// <summary>
    /// The expressions of the <c>Type</c> of the collection types that the lookup table gives for a collection:
    /// <c>IEnumerable&lt;T&gt;</c> first.
    /// </summary>
    private static IEnumerable<string> CollectionTypes(TypeWriter types, CollectionPlan collection)
        => collection.Types.Select(types.TypeOf).Prepend(types.EnumerableOf(collection.Element));

    /// <summary>
    /// The types that the lookup table gives for a collection of pairs or a dictionary: the types that the dependency
    /// sites ask for, and <c>IEnumerable&lt;KeyValuePair&lt;TKey, T&gt;&gt;</c> for a collection of pairs.
    /// </summary>
    private static IEnumerable<string> KeyedTypes(TypeWriter types, KeyedCollectionPlan keyed)
    {
        IEnumerable<string> names = keyed.Types.Select(types.TypeOf);
        return keyed.IsDictionary
            ? names
            : names.Prepend(types.EnumerableOf(WrapperRequest.ElementOf(keyed.Types[0])!)).Distinct();
    }

    /// <summary>Whether a candidate of the entry is an asynchronous closed definition.</summary>
    private static bool HasAsync(ContainerPlan plan, LookupEntry entry) => entry.Candidates.Any(c => plan.Definitions[c].Definition.IsAsync);

    /// <summary>Whether the entry is an asynchronous service itself: its one candidate is an asynchronous closed definition.</summary>
    private static bool IsAsyncOnly(ContainerPlan plan, LookupEntry entry) => entry.Candidates.Length == 1 && HasAsync(plan, entry);

    /// <summary>
    /// The expression of <c>Task&lt;S&gt;</c> of one service: the task of the candidate, or an exception when more than
    /// one candidate stays.
    /// </summary>
    private static string SingleTask(TypeWriter types, ContainerPlan plan, LookupEntry entry)
        => entry.Candidates.Length == 1
            ? ServiceTask(types, plan, entry.Candidates[0], entry.ServiceType, "c.")
            : Ambiguous(plan, entry.ServiceType, entry.Key, entry.Candidates);

    /// <summary>The expression of one service: the candidate, or an exception when more than one candidate stays.</summary>
    private static string Single(TypeWriter types, ContainerPlan plan, LookupEntry entry, string service)
    {
        return entry.Candidates.Length == 1
            ? Service(types, plan, entry.Candidates[0], entry.ServiceType, "c.")
            : Ambiguous(plan, entry.ServiceType, entry.Key, entry.Candidates);
    }

    /// <summary>The array of the wrappers of the candidates, in their ordering.</summary>
    private static string WrapperElements(ContainerPlan plan, ImmutableEquatableArray<int> wrappers, string element)
        => wrappers.Length > 0
            ? $"new {element}[] {{ {string.Join(", ", wrappers.Select(i => $"{Wrap(plan.Wrappers[i])}()"))} }}"
            : $"global::System.Array.Empty<{element}>()";

    /// <summary>The array of the candidates, in their ordering, each resolved on <paramref name="owner"/>.</summary>
    private static string Elements(TypeWriter types, ContainerPlan plan, IEnumerable<int> candidates, TypeRef service)
        => candidates.Any()
            ? $"new {types.CSharp(service)}[] {{ {string.Join(", ", candidates.Select(i => Service(types, plan, i, service, string.Empty)))} }}"
            : $"global::System.Array.Empty<{types.CSharp(service)}>()";

    /// <summary>
    /// The answer of a container without a fallback provider for an <c>IEnumerable&lt;T&gt;</c> that its tables do not
    /// have (Container.Output.spec, "Unknown <c>IEnumerable&lt;T&gt;</c>"; ADR IocRewrite/0030): an empty array, as in
    /// MS.DI. It is the only use of reflection in the generated code. Without dynamic code the method creates an array
    /// only of a reference type, whose native code is shared, so the warning of NativeAOT does not apply.
    /// </summary>
    private static void WriteEmptyEnumerable(SourceWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private static bool __IsEnumerable(global::System.Type type)");
        writer.WriteLine("    => type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(global::System.Collections.Generic.IEnumerable<>);");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"AotAnalysis\", \"IL3050:RequiresDynamicCode\", Justification = \"Without dynamic code, the element type is a reference type. The native code of an array of a reference type is shared.\")]");
        writer.WriteLine("private static object? __EmptyEnumerable(global::System.Type serviceType)");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("if(!__IsEnumerable(serviceType))");
        writer.WriteLine('{');
        writer.WriteLine("    return null;");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine("// An array of a value type needs its own native code, which NativeAOT does not always have. MS.DI throws too");
        writer.WriteLine("global::System.Type element = serviceType.GenericTypeArguments[0];");
        writer.WriteLine("if(element.IsValueType && !global::System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)");
        writer.WriteLine('{');
        writer.WriteLine($"    throw new {InvalidOperation}(\"Unable to create an Enumerable service of type '\" + element + \"' because it is a ValueType. Native code to support creating Enumerable services might not be available with native AOT.\");");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine("return global::System.Array.CreateInstance(element, 0);");
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>
    /// The lookup by <c>Type</c>. A type that the table does not have goes to the fallback provider when the container
    /// has one (Container.Output.spec, "Lookup rules" and "Behavior for each request").
    /// </summary>
    private static void WriteServiceProvider(SourceWriter writer, string self, bool fallback, bool hasAllKeyed, bool asyncOnly, bool asyncOnlyKeyed)
    {
        // An asynchronous service itself is in the tables, and it is not a service (Container.Output.spec, "IsService and IsKeyedService")
        string known = asyncOnly ? "!__IsAsyncOnly(serviceType) && (" : string.Empty;
        string knownKeyed = asyncOnlyKeyed ? "!__IsAsyncOnly(serviceType, serviceKey) && (" : string.Empty;
        string end = asyncOnly ? ")" : string.Empty;
        string endKeyed = asyncOnlyKeyed ? ")" : string.Empty;
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public object? GetService(global::System.Type serviceType)");
        writer.WriteLine('{');
        writer.WriteLine("    __ThrowIfDisposed();");
        if(fallback)
        {
            writer.WriteLine($"    return __lookup.TryGetValue(serviceType, out global::System.Func<{self}, object>? factory) ? factory(this) : __Fallback().GetService(serviceType);");
        }
        else
        {
            // The strongly typed methods use the same lookup without the answer for an unknown IEnumerable<T>
            writer.WriteLine("    return __Find(serviceType) ?? __EmptyEnumerable(serviceType);");
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private object? __Find(global::System.Type serviceType)");
            writer.WriteLine($"    => __lookup.TryGetValue(serviceType, out global::System.Func<{self}, object>? factory) ? factory(this) : null;");
        }

        if(fallback)
        {
            writer.WriteLine('}');
        }

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public object GetRequiredService(global::System.Type serviceType)");
        writer.WriteLine($"    => GetService(serviceType) ?? throw new {InvalidOperation}(\"No service for type '\" + serviceType + \"' has been registered.\");");
        writer.WriteLine();
        // Keys compare with Equals at run time, as in MS.DI (Container.Output.spec, "Lookup rules")
        string keyedFunction = $"global::System.Func<{self}, object, object>";
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public object? GetKeyedService(global::System.Type serviceType, object? serviceKey)");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("__ThrowIfDisposed();");
        if(fallback)
        {
            writer.WriteLine("if(serviceKey is null)");
            writer.WriteLine('{');
            writer.WriteLine("    return GetService(serviceType);");
            writer.WriteLine('}');
            writer.WriteLine();
        }
        else
        {
            writer.WriteLine("return serviceKey is null ? GetService(serviceType) : __FindKeyed(serviceType, serviceKey) ?? __EmptyEnumerable(serviceType);");
            writer.Indentation--;
            writer.WriteLine('}');
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private object? __FindKeyed(global::System.Type serviceType, object serviceKey)");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        writer.WriteLine($"if(__keyedLookup.TryGetValue((serviceType, serviceKey), out {keyedFunction}? factory))");
        writer.WriteLine('{');
        writer.WriteLine("    return factory(this, serviceKey);");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine($"if(__collections.TryGetValue(serviceType, out {keyedFunction}? collection))");
        writer.WriteLine('{');
        writer.WriteLine("    return collection(this, serviceKey);");
        writer.WriteLine('}');
        writer.WriteLine();
        // Without a fallback provider, a type that the tables do not have throws too, as in MS.DI. An unknown
        // IEnumerable<T> is a collection: it gets its empty array. With a fallback provider, that provider decides
        writer.WriteLine("// One service with AnyKey: MS.DI throws too");
        writer.WriteLine($"if(global::System.Object.ReferenceEquals(serviceKey, {DependencyInjection}.KeyedService.AnyKey) && {(fallback ? "__lookup.ContainsKey(serviceType)" : "(__lookup.ContainsKey(serviceType) || !__IsEnumerable(serviceType))")})");
        writer.WriteLine('{');
        writer.WriteLine($"    throw new {InvalidOperation}(\"KeyedService.AnyKey cannot be used to resolve a single service of type '\" + serviceType + \"'.\");");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine(fallback
            ? $"return __Fallback() is {DependencyInjection}.IKeyedServiceProvider keyed ? keyed.GetKeyedService(serviceType, serviceKey) : null;"
            : "return null;");
        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public object GetRequiredKeyedService(global::System.Type serviceType, object? serviceKey)");
        writer.WriteLine($"    => GetKeyedService(serviceType, serviceKey) ?? throw new {InvalidOperation}(\"No service for type '\" + serviceType + \"' has been registered.\");");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        if(fallback)
        {
            // MS.DI supplies these interfaces as services: its provider does not implement them
            writer.WriteLine("public bool IsService(global::System.Type serviceType)");
            writer.WriteLine($"    => {known}__lookup.ContainsKey(serviceType) || (__singletons.Fallback.GetService(typeof({DependencyInjection}.IServiceProviderIsService)) is {DependencyInjection}.IServiceProviderIsService fallback && fallback.IsService(serviceType)){end};");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("public bool IsKeyedService(global::System.Type serviceType, object? serviceKey)");
            writer.WriteLine("    => serviceKey is null");
            writer.WriteLine("        ? IsService(serviceType)");
            // AnyKey asks for a collection only: for one service the request throws, so the entry of the table does not count
            writer.WriteLine($"        : {knownKeyed}__collections.ContainsKey(serviceType) || {(hasAllKeyed ? KeyedEntryOrAllKeyed : KeyedEntryNotAnyKey)} || (__singletons.Fallback.GetService(typeof({DependencyInjection}.IServiceProviderIsKeyedService)) is {DependencyInjection}.IServiceProviderIsKeyedService fallback && fallback.IsKeyedService(serviceType, serviceKey)){endKeyed};");
        }
        else
        {
            writer.WriteLine($"public bool IsService(global::System.Type serviceType) => {known}__lookup.ContainsKey(serviceType) || __IsEnumerable(serviceType){end};");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("public bool IsKeyedService(global::System.Type serviceType, object? serviceKey)");
            writer.WriteLine("    => serviceKey is null");
            writer.WriteLine("        ? IsService(serviceType)");
            writer.WriteLine($"        : {knownKeyed}__collections.ContainsKey(serviceType) || __IsEnumerable(serviceType) || {(hasAllKeyed ? KeyedEntryOrAllKeyed : KeyedEntryNotAnyKey)}{endKeyed};");
            WriteEmptyEnumerable(writer);
        }

        if(asyncOnly)
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private static bool __IsAsyncOnly(global::System.Type serviceType)");
            writer.WriteLine($"    => __lookup.TryGetValue(serviceType, out global::System.Func<{self}, object>? factory) && global::System.Object.ReferenceEquals(factory, __async);");
        }

        if(asyncOnlyKeyed)
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private static bool __IsAsyncOnly(global::System.Type serviceType, object serviceKey)");
            writer.WriteLine($"    => __keyedLookup.TryGetValue((serviceType, serviceKey), out {keyedFunction}? factory) && global::System.Object.ReferenceEquals(factory, __asyncKeyed);");
        }

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public T? GetService<T>() where T : class => (T?)GetService(typeof(T));");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public T GetRequiredService<T>() where T : notnull => (T)GetRequiredService(typeof(T));");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public global::System.Collections.Generic.IEnumerable<T> GetServices<T>()");
        if(fallback)
        {
            writer.WriteLine("    => (global::System.Collections.Generic.IEnumerable<T>?)GetService(typeof(global::System.Collections.Generic.IEnumerable<T>)) ?? global::System.Array.Empty<T>();");
        }
        else
        {
            // T is known here, so an empty collection needs no reflection, also for a value type
            writer.WriteLine('{');
            writer.WriteLine("    __ThrowIfDisposed();");
            writer.WriteLine("    return (global::System.Collections.Generic.IEnumerable<T>?)__Find(typeof(global::System.Collections.Generic.IEnumerable<T>)) ?? global::System.Array.Empty<T>();");
            writer.WriteLine('}');
        }
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public T? GetKeyedService<T>(object? serviceKey) where T : class => (T?)GetKeyedService(typeof(T), serviceKey);");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public T GetRequiredKeyedService<T>(object? serviceKey) where T : notnull => (T)GetRequiredKeyedService(typeof(T), serviceKey);");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public global::System.Collections.Generic.IEnumerable<T> GetKeyedServices<T>(object? serviceKey)");
        if(fallback)
        {
            writer.WriteLine("    => (global::System.Collections.Generic.IEnumerable<T>?)GetKeyedService(typeof(global::System.Collections.Generic.IEnumerable<T>), serviceKey) ?? global::System.Array.Empty<T>();");
        }
        else
        {
            writer.WriteLine('{');
            writer.WriteLine("    __ThrowIfDisposed();");
            writer.WriteLine("    global::System.Type type = typeof(global::System.Collections.Generic.IEnumerable<T>);");
            writer.WriteLine("    return (global::System.Collections.Generic.IEnumerable<T>?)(serviceKey is null ? __Find(type) : __FindKeyed(type, serviceKey)) ?? global::System.Array.Empty<T>();");
            writer.WriteLine('}');
        }
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("global::Microsoft.Extensions.DependencyInjection.IServiceScope global::Microsoft.Extensions.DependencyInjection.IServiceScopeFactory.CreateScope() => CreateScope();");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("global::System.IServiceProvider global::Microsoft.Extensions.DependencyInjection.IServiceScope.ServiceProvider => this;");
    }

    /// <summary>
    /// Writes <c>Dispose</c>, <c>DisposeAsync</c>, and <c>__DisposeInstances</c>: the instances of one lifetime in the
    /// reverse topological order, each one time, with the exceptions collected (Container.Output.spec, "Disposal").
    /// </summary>
    private static void WriteDisposal(TypeWriter types, SourceWriter writer, ContainerPlan plan)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public void Dispose()");
        writer.WriteLine('{');
        string[] singletonTasks = [.. PendingTasks(types, plan, Lifetime.Singleton)];
        string[] scopedTasks = [.. PendingTasks(types, plan, Lifetime.Scoped)];
        bool observes = CachesTasks(plan);
        if(observes)
        {
            writer.WriteLine("    __ObservePendingTasks();");
        }

        writer.WriteLine($"    if({Interlocked}.Exchange(ref __disposed, 1) == 0)");
        writer.WriteLine("    {");
        writer.WriteLine("        __ThrowIfAny(__DisposeInstances());");
        writer.WriteLine("    }");
        writer.WriteLine('}');

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {ExceptionList}? __DisposeInstances()");
        writer.WriteLine('{');
        writer.Indentation++;
        WriteDisposalBody(types, writer, plan, isAsync: false);
        writer.WriteLine("return errors;");
        writer.Indentation--;
        writer.WriteLine('}');

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("public async global::System.Threading.Tasks.ValueTask DisposeAsync()");
        writer.WriteLine('{');
        writer.Indentation++;
        if(observes)
        {
            writer.WriteLine("__ObservePendingTasks();");
        }

        writer.WriteLine($"if({Interlocked}.Exchange(ref __disposed, 1) != 0)");
        writer.WriteLine('{');
        writer.WriteLine("    return;");
        writer.WriteLine('}');
        writer.WriteLine();
        WriteDisposalBody(types, writer, plan, isAsync: true);
        writer.WriteLine("__ThrowIfAny(errors);");
        writer.Indentation--;
        writer.WriteLine('}');
        if(observes)
        {
            WriteObservePendingTasks(writer, singletonTasks, scopedTasks);
        }
    }

    /// <summary>
    /// The fields of the cached tasks of the asynchronous closed definitions of one lifetime: the task of the instance,
    /// the task of each projection and of each decorator chain, and the task of each erased service type.
    /// </summary>
    private static IEnumerable<string> PendingTasks(TypeWriter types, ContainerPlan plan, Lifetime lifetime)
        => plan.Definitions.Select(static d => d.Definition).Where(d => d.IsAsync && IsStored(d, lifetime)).SelectMany(d => StoredProjections(types, d)
            .Select(s => TaskField(d, s))
            .Concat(ErasedTasks(types, d).Select(s => ErasedTaskField(d, s)))
            .Prepend(Field(d)));

    /// <summary>
    /// Writes <c>__ObservePendingTasks</c>, <c>__Observe</c> and <c>__ObserveLate</c>. The disposal observes the failure
    /// of each cached task that is not complete when the disposal starts, so that such a failure does not go to
    /// <c>TaskScheduler.UnobservedTaskException</c> (Container.Output.spec, "Asynchronous closed definitions" under
    /// "Disposal"). The disposal calls the method before it sets <c>__disposed</c>: a decorator chain that sees the
    /// disposal, and fails with <c>ObjectDisposedException</c>, was then not complete when the method read its task.
    /// The method sets <c>__disposing</c> first: a resolver that stores a task later observes it with
    /// <c>__ObserveLate</c> (see <see cref="WriteObserveLate"/>).
    /// </summary>
    /// <param name="singletons">The fields of the cached tasks of the Singleton closed definitions (see <see cref="PendingTasks"/>).</param>
    /// <param name="scoped">The fields of the cached tasks of the Scoped closed definitions.</param>
    private static void WriteObservePendingTasks(SourceWriter writer, string[] singletons, string[] scoped)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private void __ObservePendingTasks()");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("// A resolver that stores a task after this mark observes it itself");
        writer.WriteLine($"{Interlocked}.Exchange(ref __disposing, 1);");
        writer.WriteLine();

        // The mark is not the guard: a second disposal that runs at the same time would then set __disposed, and remove
        // the cached tasks, before the first one read them
        writer.WriteLine("// A second call of the disposal has no effect");
        writer.WriteLine($"if({Volatile}.Read(ref __disposed) != 0)");
        writer.WriteLine('{');
        writer.WriteLine("    return;");
        writer.WriteLine('}');
        writer.WriteLine();
        if(singletons.Length > 0)
        {
            writer.WriteLine("if(__isRoot)");
            writer.WriteLine('{');
            writer.WriteLine("    __Singletons s = __singletons;");
            foreach(string field in singletons)
            {
                writer.WriteLine($"    __Observe({Volatile}.Read(ref s.{field}));");
            }

            writer.WriteLine('}');
        }

        if(scoped.Length > 0)
        {
            writer.WriteLine(singletons.Length > 0 ? "else" : "if(!__isRoot)");
            writer.WriteLine('{');
            foreach(string field in scoped)
            {
                writer.WriteLine($"    __Observe({Volatile}.Read(ref {field}));");
            }

            writer.WriteLine('}');
        }

        writer.Indentation--;
        writer.WriteLine('}');

        // The parameter is an object, because the task of an erased service type is stored as an object
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private static void __Observe(object? task)");
        writer.WriteLine('{');
        writer.WriteLine($"    if(task is {TaskType} {{ IsCompleted: false }} pending)");
        writer.WriteLine("    {");
        writer.WriteLine("        pending.ContinueWith(static completed => _ = completed.Exception, global::System.Threading.CancellationToken.None, global::System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted | global::System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, global::System.Threading.Tasks.TaskScheduler.Default);");
        writer.WriteLine("    }");
        writer.WriteLine('}');

        // A task that a resolver stored after the disposal started: its failure has no signal, also when it is already
        // complete, because the resolver possibly keeps the task and throws
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private static void __ObserveLate(object task)");
        writer.WriteLine('{');
        writer.WriteLine($"    if(task is {TaskType} {{ IsCompletedSuccessfully: false }} late)");
        writer.WriteLine("    {");
        writer.WriteLine("        late.ContinueWith(static completed => _ = completed.Exception, global::System.Threading.CancellationToken.None, global::System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted | global::System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, global::System.Threading.Tasks.TaskScheduler.Default);");
        writer.WriteLine("    }");
        writer.WriteLine('}');
    }

    private static void WriteDisposalBody(TypeWriter types, SourceWriter writer, ContainerPlan plan, bool isAsync)
    {
        writer.WriteLine($"{ExceptionList}? errors = null;");
        writer.WriteLine("if(__isRoot)");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine("__Singletons s = __singletons;");
        WriteDisposals(types, writer, plan, Lifetime.Singleton, "s.", isAsync);
        if(plan.Container.IntegrateServiceProvider)
        {
            // The last step: the provider that ServiceProviderFactory created. The root never disposes a provider that
            // the user passes (Container.Output.spec, "Disposal of the fallback scope and the fallback provider").
            writer.WriteLine("if(s.OwnsFallback)");
            writer.WriteLine('{');
            writer.Indentation++;
            WriteFallbackDisposal(writer, "s.Fallback", isAsync);
            writer.Indentation--;
            writer.WriteLine('}');
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine("else");
        writer.WriteLine('{');
        writer.Indentation++;
        WriteDisposals(types, writer, plan, Lifetime.Scoped, string.Empty, isAsync);
        if(plan.Container.IntegrateServiceProvider)
        {
            // The last step: the fallback scope. The exchange is the right to dispose it
            writer.WriteLine($"if({Interlocked}.Exchange(ref __fallbackScope, null) is {{ }} fallbackScope)");
            writer.WriteLine('{');
            writer.Indentation++;
            WriteFallbackDisposal(writer, "fallbackScope", isAsync);
            writer.Indentation--;
            writer.WriteLine('}');
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine();
    }

    /// <summary>
    /// Disposes the fallback scope or the fallback provider that the container owns. <c>DisposeAsync</c> prefers
    /// <c>IAsyncDisposable</c>. An exception counts in the aggregation.
    /// </summary>
    private static void WriteFallbackDisposal(SourceWriter writer, string target, bool isAsync)
    {
        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.Indentation++;
        if(isAsync)
        {
            writer.WriteLine($"if({target} is global::System.IAsyncDisposable asyncDisposable)");
            writer.WriteLine('{');
            writer.WriteLine("    await asyncDisposable.DisposeAsync().ConfigureAwait(false);");
            writer.WriteLine('}');
            writer.WriteLine($"else if({target} is global::System.IDisposable disposable)");
        }
        else
        {
            writer.WriteLine($"if({target} is global::System.IDisposable disposable)");
        }

        writer.WriteLine('{');
        writer.WriteLine("    disposable.Dispose();");
        writer.WriteLine('}');
        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine($"catch({Exception} e)");
        writer.WriteLine('{');
        writer.WriteLine($"    (errors ??= new {ExceptionList}()).Add(e);");
        writer.WriteLine('}');
    }

    private static void WriteDisposals(TypeWriter types, SourceWriter writer, ContainerPlan plan, Lifetime lifetime, string owner, bool isAsync)
    {
        int variable = 0;
        foreach(int index in plan.TopologicalOrder.Reverse())
        {
            ClosedDefinition definition = plan.Definitions[index].Definition;
            if(!IsStored(definition, lifetime))
            {
                continue;
            }

            // DisposeAsync waits for each asynchronous chain that is being built, so that its layers are stored and are
            // disposed before the implementation instance. Dispose does not wait: the chain disposes its layers itself
            // when it sees the disposal (Container.Output.spec, "Asynchronous closed definitions" under "Disposal")
            if(isAsync && definition.IsAsync)
            {
                foreach((TypeRef serviceType, int[] chain) in Chains(definition).Where(c => c.Chain.Any(d => definition.Decorators[d].Disposal != Disposal.None)))
                {
                    string building = $"c{variable++}";
                    writer.WriteLine($"if({Volatile}.Read(ref {owner}{TaskField(definition, serviceType)}) is {{ IsCompleted: false }} {building})");
                    writer.WriteLine('{');
                    writer.WriteLine("    try");
                    writer.WriteLine("    {");
                    writer.WriteLine($"        await {building}.ConfigureAwait(false);");
                    writer.WriteLine("    }");
                    writer.WriteLine("    catch");
                    writer.WriteLine("    {");
                    writer.WriteLine("        // The chain failed and disposed what it created: there is nothing to dispose");
                    writer.WriteLine("    }");
                    writer.WriteLine('}');
                    writer.WriteLine();
                }
            }

            // The disposal removes each cached Task<S> whose result it disposes, so that a wrapper that the caller got
            // before the disposal must create the task again (Container.Output.spec, "After disposal, and concurrency")
            foreach(string task in RemovedTasks(types, definition))
            {
                writer.WriteLine($"{Volatile}.Write(ref {owner}{task}, null);");
            }

            foreach((string field, Disposal disposal, TypeRef type, bool isTask) in Disposables(definition))
            {
                // The exchange is the right to dispose: a creation that runs at the same time competes for it
                string name = $"i{variable++}";
                if(isTask)
                {
                    // The field holds the task (Container.Output.spec, "Asynchronous closed definitions" under "Disposal").
                    // The disposal does not read the exception of a task that already failed (ADR IocRewrite/0020)
                    string task = $"t{variable}";
                    writer.WriteLine($"if({Interlocked}.Exchange(ref {owner}{field}, null) is {{ }} {task})");
                    writer.WriteLine('{');
                    writer.Indentation++;
                    if(isAsync)
                    {
                        writer.WriteLine($"if(!{task}.IsCompleted)");
                        writer.WriteLine('{');
                        writer.WriteLine("    try");
                        writer.WriteLine("    {");
                        writer.WriteLine($"        await {task}.ConfigureAwait(false);");
                        writer.WriteLine("    }");
                        writer.WriteLine("    catch");
                        writer.WriteLine("    {");
                        writer.WriteLine("        // The creation failed and disposed what it created: there is nothing to dispose");
                        writer.WriteLine("    }");
                        writer.WriteLine('}');
                        writer.WriteLine();
                        writer.WriteLine($"if({task}.IsCompletedSuccessfully)");
                    }
                    else
                    {
                        writer.WriteLine($"if(!{task}.IsCompleted)");
                        writer.WriteLine('{');
                        writer.WriteLine($"    _ = __DisposeLaterAsync({task});");
                        writer.WriteLine('}');
                        writer.WriteLine($"else if({task}.IsCompletedSuccessfully)");
                    }

                    writer.WriteLine('{');
                    writer.Indentation++;
                    writer.WriteLine($"{types.CSharp(type)} {name} = {task}.Result;");
                }
                else
                {
                    writer.WriteLine($"if({Interlocked}.Exchange(ref {owner}{field}, null) is {{ }} {name})");
                    writer.WriteLine('{');
                    writer.Indentation++;
                }

                if((disposal & Disposal.Runtime) != 0)
                {
                    WriteRuntimeDisposal(writer, name, isAsync);
                }
                else if(!isAsync && disposal == Disposal.Async)
                {
                    // MS.DI does the same for an object that implements only IAsyncDisposable
                    writer.WriteLine($"(errors ??= new {ExceptionList}()).Add(new {InvalidOperation}(\"'{TypeNames.Display(type)}' type only implements IAsyncDisposable. Use DisposeAsync to dispose the container.\"));");
                }
                else
                {
                    writer.WriteLine("try");
                    writer.WriteLine('{');
                    if(isAsync && (disposal & Disposal.Async) != 0)
                    {
                        writer.WriteLine($"    await ((global::System.IAsyncDisposable){name}).DisposeAsync().ConfigureAwait(false);");
                    }
                    else
                    {
                        writer.WriteLine($"    ((global::System.IDisposable){name}).Dispose();");
                    }

                    writer.WriteLine('}');
                    writer.WriteLine($"catch({Exception} e)");
                    writer.WriteLine('{');
                    writer.WriteLine($"    (errors ??= new {ExceptionList}()).Add(e);");
                    writer.WriteLine('}');
                }

                if(isTask)
                {
                    writer.Indentation--;
                    writer.WriteLine('}');
                }

                writer.Indentation--;
                writer.WriteLine('}');
            }
        }
    }

    /// <summary>
    /// The disposal of an object whose type does not show at compile time whether it is disposable: the object of a
    /// factory whose return type is an interface or a class that is not sealed (Container.Output.spec, "Order").
    /// </summary>
    private static void WriteRuntimeDisposal(SourceWriter writer, string name, bool isAsync)
    {
        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.Indentation++;
        if(isAsync)
        {
            writer.WriteLine($"if({name} is global::System.IAsyncDisposable asyncDisposable)");
            writer.WriteLine('{');
            writer.WriteLine("    await asyncDisposable.DisposeAsync().ConfigureAwait(false);");
            writer.WriteLine('}');
            writer.WriteLine($"else if({name} is global::System.IDisposable disposable)");
            writer.WriteLine('{');
            writer.WriteLine("    disposable.Dispose();");
            writer.WriteLine('}');
        }
        else
        {
            writer.WriteLine($"if({name} is global::System.IDisposable disposable)");
            writer.WriteLine('{');
            writer.WriteLine("    disposable.Dispose();");
            writer.WriteLine('}');
            writer.WriteLine($"else if({name} is global::System.IAsyncDisposable)");
            writer.WriteLine('{');
            writer.WriteLine($"    throw new {InvalidOperation}($\"'{{{name}.GetType()}}' type only implements IAsyncDisposable. Use DisposeAsync to dispose the container.\");");
            writer.WriteLine('}');
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine($"catch({Exception} e)");
        writer.WriteLine('{');
        writer.WriteLine($"    (errors ??= new {ExceptionList}()).Add(e);");
        writer.WriteLine('}');
    }

    private static void WriteHelpers(TypeWriter types, SourceWriter writer, ContainerPlan plan)
    {
        ContainerModel container = plan.Container;
        DefinitionPlan[] stored = [.. plan.Definitions.Where(static d => IsStored(d.Definition, d.Definition.Lifetime))];

        // A scope also stops after the disposal of the root starts: the root disposes the Singletons, and a scope
        // would otherwise create one again that nothing disposes
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private void __ThrowIfDisposed()");
        writer.WriteLine('{');
        writer.WriteLine($"    if({Volatile}.Read(ref __disposed) != 0 || {Volatile}.Read(ref __singletons.Root.__disposed) != 0)");
        writer.WriteLine("    {");
        writer.WriteLine($"        throw new global::System.ObjectDisposedException(\"{container.Name}\");");
        writer.WriteLine("    }");
        writer.WriteLine('}');

        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static void __ThrowIfAny({ExceptionList}? errors)");
        writer.WriteLine('{');
        writer.WriteLine("    if(errors is null)");
        writer.WriteLine("    {");
        writer.WriteLine("        return;");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine("    if(errors.Count == 1)");
        writer.WriteLine("    {");
        writer.WriteLine("        global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(errors[0]);");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine("    throw new global::System.AggregateException(errors);");
        writer.WriteLine('}');

        // A generic method, because an argument cannot be a throw expression
        if(plan.Definitions.SelectMany(static d => d.Arguments)
            .Concat(plan.Wrappers.SelectMany(static w => w.Overrides?.Select(static o => o.Argument) ?? []))
            .Any(static a => a.Kind is ArgumentKind.Unavailable or ArgumentKind.ErrorNode))
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static T __ThrowUnavailable<T>(string message) => throw new {InvalidOperation}(message);");
        }

        // An asynchronous closed definition disposes a lost layer of its chains synchronously too: in the catch of the
        // eager resolution, and when a layer fails after new
        if(container.IntegrateServiceProvider || stored.Any(static d => d.Definition.AllDisposal != Disposal.None))
        {
            WriteDisposeLost(writer);
        }

        if(stored.Any(static d => d.Definition.IsAsync && d.Definition.AllDisposal != Disposal.None))
        {
            WriteDisposeLostAsync(writer);
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static async {TaskType} __DisposeLaterAsync<T>({TaskType}<T> task) where T : notnull");
            writer.WriteLine('{');
            writer.WriteLine("    try");
            writer.WriteLine("    {");
            writer.WriteLine("        await task.ConfigureAwait(false);");
            writer.WriteLine("    }");
            writer.WriteLine("    catch");
            writer.WriteLine("    {");
            writer.WriteLine("        return;");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    await __DisposeLostAsync(task.Result).ConfigureAwait(false);");
            writer.WriteLine('}');
        }

        if(plan.Definitions.Any(d => !CastsWithDelegate(types, d.Definition) && Projections(d.Definition).Any(s => d.Definition.ChainOf(s).Length == 0 && !IsIdentity(types, d.Definition, s))))
        {
            // The constraint is the static cast from the instance type to the service type
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static async {TaskType}<TService> __Cast<TInstance, TService>({TaskType}<TInstance> task) where TInstance : TService => await task.ConfigureAwait(false);");
        }

        if(plan.Definitions.Any(d => CastsWithDelegate(types, d.Definition) && Projections(d.Definition).Any(s => d.Definition.ChainOf(s).Length == 0 && !IsIdentity(types, d.Definition, s))))
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            WriteCastWith(writer);
        }

        if(container.IntegrateServiceProvider)
        {
            WriteFallbackHelpers(types, writer, plan);
        }

        if(container.ThreadSafeStrategy is not (StrategyNone or StrategyLock) && stored.Any(static d => !d.Definition.IsAsync && (d.Definition.AllDisposal & (Disposal.Sync | Disposal.Runtime)) != 0))
        {
            WriteDisposeLoser(writer);
        }
    }

    /// <summary>
    /// Disposes an instance that nobody else disposes, without a wait: an instance that is created while the container
    /// is disposed, or an instance whose creation fails after <c>new</c>. An exception of this disposal goes to the
    /// callback, because another exception (<c>ObjectDisposedException</c>, the original one) is thrown.
    /// </summary>
    internal static void WriteDisposeLost(SourceWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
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
        writer.WriteLine("            global::System.Threading.Tasks.ValueTask disposal = asyncDisposable.DisposeAsync();");
        writer.WriteLine("            if(disposal.IsCompletedSuccessfully)");
        writer.WriteLine("            {");
        writer.WriteLine("                disposal.GetAwaiter().GetResult();");
        writer.WriteLine("            }");
        writer.WriteLine("            else");
        writer.WriteLine("            {");
        writer.WriteLine("                _ = disposal.AsTask().ContinueWith(");
        writer.WriteLine("                    static task =>");
        writer.WriteLine("                    {");
        writer.WriteLine("                        foreach(global::System.Exception error in task.Exception!.InnerExceptions)");
        writer.WriteLine("                        {");
        writer.WriteLine($"                            {Report}(error);");
        writer.WriteLine("                        }");
        writer.WriteLine("                    },");
        writer.WriteLine("                    global::System.Threading.CancellationToken.None,");
        writer.WriteLine("                    global::System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted | global::System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,");
        writer.WriteLine("                    global::System.Threading.Tasks.TaskScheduler.Default);");
        writer.WriteLine("            }");
        writer.WriteLine("        }");
        writer.WriteLine("    }");
        writer.WriteLine($"    catch({Exception} e)");
        writer.WriteLine("    {");
        writer.WriteLine($"        {Report}(e);");
        writer.WriteLine("    }");
        writer.WriteLine('}');
    }

    /// <summary>
    /// Disposes an object that nobody else disposes, from an asynchronous method: the result of a task whose container
    /// is already disposed, or an instance whose asynchronous creation fails after <c>new</c>. It follows the rules of
    /// <c>DisposeAsync</c>. An exception of this disposal goes to the callback.
    /// </summary>
    internal static void WriteDisposeLostAsync(SourceWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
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
        writer.WriteLine($"    catch({Exception} e)");
        writer.WriteLine("    {");
        writer.WriteLine($"        {Report}(e);");
        writer.WriteLine("    }");
        writer.WriteLine('}');
    }

    /// <summary>
    /// <c>__Fallback</c> (the provider for a resolution), the lazy fallback scope, the merge of collections, and
    /// <c>ServiceProviderFactory</c> (Container.Output.spec, "Fallback provider" and "Integration with IServiceCollection").
    /// </summary>
    private static void WriteFallbackHelpers(TypeWriter types, SourceWriter writer, ContainerPlan plan)
    {
        ContainerModel container = plan.Container;
        // The root uses the fallback provider itself, and a scope uses its fallback scope. A fallback provider without
        // IServiceScopeFactory is asked for it only until the first answer: later scopes use the provider itself
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {ServiceProvider} __Fallback() => __isRoot || __singletons.NoFallbackScope ? __singletons.Fallback : __fallbackScope?.ServiceProvider ?? __CreateFallbackScope();");

        // Concurrent first uses leave one fallback scope, and each extra one is disposed at once. A disposal of the scope
        // that started meanwhile and this side compete for the new fallback scope, so that it is disposed exactly one time.
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private {ServiceProvider} __CreateFallbackScope()");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine($"{ServiceProvider} fallback = __singletons.Fallback;");
        writer.WriteLine($"if(fallback.GetService(typeof({DependencyInjection}.IServiceScopeFactory)) is not {DependencyInjection}.IServiceScopeFactory factory)");
        writer.WriteLine('{');
        writer.WriteLine("    __singletons.NoFallbackScope = true;");
        writer.WriteLine("    return fallback;");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine($"{DependencyInjection}.IServiceScope scope = factory.CreateScope();");
        writer.WriteLine($"if({Interlocked}.CompareExchange(ref __fallbackScope, scope, null) is {{ }} winner)");
        writer.WriteLine('{');
        writer.WriteLine("    __DisposeLost(scope);");
        writer.WriteLine("    return winner.ServiceProvider;");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine($"if({Volatile}.Read(ref __disposed) != 0)");
        writer.WriteLine('{');
        writer.WriteLine($"    if(global::System.Object.ReferenceEquals({Interlocked}.CompareExchange(ref __fallbackScope, null, scope), scope))");
        writer.WriteLine("    {");
        writer.WriteLine("        __DisposeLost(scope);");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine($"    throw new global::System.ObjectDisposedException(\"{container.Name}\");");
        writer.WriteLine('}');
        writer.WriteLine();
        writer.WriteLine("return scope.ServiceProvider;");
        writer.Indentation--;
        writer.WriteLine('}');

        // The services of the fallback provider first, then those of the container
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static T[] __Merge<T>({ServiceProvider} fallback, T[] own)");
        writer.WriteLine('{');
        writer.WriteLine("    if(fallback.GetService(typeof(global::System.Collections.Generic.IEnumerable<T>)) is not global::System.Collections.Generic.IEnumerable<T> external)");
        writer.WriteLine("    {");
        writer.WriteLine("        return own;");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine("    global::System.Collections.Generic.List<T> all = new global::System.Collections.Generic.List<T>(external);");
        writer.WriteLine("    all.AddRange(own);");
        writer.WriteLine("    return all.ToArray();");
        writer.WriteLine('}');

        // The keyed services of the fallback provider for the same key first, then those of the container
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"private static T[] __MergeKeyed<T>({ServiceProvider} fallback, object key, T[] own)");
        writer.WriteLine('{');
        writer.WriteLine($"    if(fallback is not {DependencyInjection}.IKeyedServiceProvider keyed || keyed.GetKeyedService(typeof(global::System.Collections.Generic.IEnumerable<T>), key) is not global::System.Collections.Generic.IEnumerable<T> external)");
        writer.WriteLine("    {");
        writer.WriteLine("        return own;");
        writer.WriteLine("    }");
        writer.WriteLine();
        writer.WriteLine("    global::System.Collections.Generic.List<T> all = new global::System.Collections.Generic.List<T>(external);");
        writer.WriteLine("    all.AddRange(own);");
        writer.WriteLine("    return all.ToArray();");
        writer.WriteLine('}');

        // An element type that this assembly cannot write: the Type comes from the type entry of the module, and the
        // services stay objects until the wrapper entry creates the array
        if(plan.Collections.Any(c => types.IsErased(c.Element)))
        {
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static object[] __MergeErased({ServiceProvider} fallback, global::System.Type enumerable, object[] own)");
            writer.WriteLine("    => __MergeObjects(fallback.GetService(enumerable), own);");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine($"private static object[] __MergeKeyedErased({ServiceProvider} fallback, object key, global::System.Type enumerable, object[] own)");
            writer.WriteLine($"    => __MergeObjects(fallback is {DependencyInjection}.IKeyedServiceProvider keyed ? keyed.GetKeyedService(enumerable, key) : null, own);");
            writer.WriteLine();
            writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
            writer.WriteLine("private static object[] __MergeObjects(object? external, object[] own)");
            writer.WriteLine('{');
            writer.WriteLine("    if(external is not global::System.Collections.IEnumerable services)");
            writer.WriteLine("    {");
            writer.WriteLine("        return own;");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    global::System.Collections.Generic.List<object> all = new global::System.Collections.Generic.List<object>();");
            writer.WriteLine("    foreach(object service in services)");
            writer.WriteLine("    {");
            writer.WriteLine("        all.Add(service);");
            writer.WriteLine("    }");
            writer.WriteLine();
            writer.WriteLine("    all.AddRange(own);");
            writer.WriteLine("    return all.ToArray();");
            writer.WriteLine('}');
        }

        if(!container.HasServiceProviderBuilder)
        {
            return;
        }

        // An independent nested class: nobody creates a container only to get the factory. The root disposes the
        // provider that the factory builds. When the constructor of the root throws, the factory disposes it.
        string collection = $"{DependencyInjection}.IServiceCollection";
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"public sealed class ServiceProviderFactory : {DependencyInjection}.IServiceProviderFactory<{collection}>");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine($"public {collection} CreateBuilder({collection} services) => services;");
        writer.WriteLine();
        writer.WriteLine($"public {ServiceProvider} CreateServiceProvider({collection} containerBuilder)");
        writer.WriteLine('{');
        writer.Indentation++;
        writer.WriteLine($"{DependencyInjection}.ServiceProvider provider = {DependencyInjection}.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(containerBuilder);");
        writer.WriteLine("try");
        writer.WriteLine('{');
        writer.WriteLine($"    return new {types.CSharp(container.Type)}(provider, true);");
        writer.WriteLine('}');
        writer.WriteLine("catch");
        writer.WriteLine('{');
        writer.WriteLine("    __DisposeLost(provider);");
        writer.WriteLine("    throw;");
        writer.WriteLine('}');
        writer.Indentation--;
        writer.WriteLine('}');
        writer.Indentation--;
        writer.WriteLine('}');
    }

    /// <summary>A losing instance of <c>CompareExchange</c>: only a synchronous disposal, and it does not throw.</summary>
    private static void WriteDisposeLoser(SourceWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine("private static void __DisposeLoser(global::System.IDisposable instance)");
        writer.WriteLine('{');
        writer.WriteLine("    try");
        writer.WriteLine("    {");
        writer.WriteLine("        instance.Dispose();");
        writer.WriteLine("    }");
        writer.WriteLine($"    catch({Exception} e)");
        writer.WriteLine("    {");
        writer.WriteLine($"        {Report}(e);");
        writer.WriteLine("    }");
        writer.WriteLine('}');
    }
}
