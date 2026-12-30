using SourceGen.Ioc.Model;

namespace SourceGen.Ioc.Emit;

/// <summary>Generates the service collection extension (ServiceCollection.Output.spec).</summary>
internal static class ServiceCollectionExtensionEmitter
{
    private const string Services = "global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions";
    private const string DescriptorExtensions = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";
    private const string Provider = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions";
    private const string KeyedProvider = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderKeyedServiceExtensions";
    private const string Holder = "global::SourceGen.Ioc.IocHolder";
    private const string AnyKey = "global::Microsoft.Extensions.DependencyInjection.KeyedService.AnyKey";

    /// <summary>Gets the hint name of the generated file.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The hint name.</returns>
    public static string HintName(ServiceCollectionExtensionSettings settings) => $"{settings.Name}ServiceCollectionExtensions.g.cs";

    /// <summary>Generates the source of the class that contains the method.</summary>
    /// <param name="model">The model.</param>
    /// <returns>The source.</returns>
    public static string Generate(ServiceCollectionExtensionModel model)
    {
        ServiceCollectionExtensionSettings settings = model.Settings;

        // A derived registration that the assembly closes through an accept entry of a module is registered as an imported
        // one: its entries are in a nested class of the extension class (Module.Output.spec, "Closing by the composition root")
        VisitorEntries? visitors = VisitorEntries.Create(
            new NamedTypeRef(settings.AssemblyName, $"{settings.Namespace}.{settings.Name}ServiceCollectionExtensions", null, IsAccessible: true),
            model.Definitions,
            model.TaskCollections);
        if(visitors is not null)
        {
            model = model with { Definitions = visitors.Definitions };
        }

        // A type with an inaccessible node of another assembly that an imported definition or demand brings is erased
        TypeWriter types = TypeWriter.For(settings.AssemblyName, model.Definitions, model.Demands.SelectMany(static d => d.TypeEntries ?? []));
        using SourceWriter writer = new();
        GeneratedFile.WriteHeader(writer);
        writer.WriteLine();

        // The namespace comes from a build property or the assembly name, so a part that is a keyword has no "@"
        writer.WriteLine($"namespace {string.Join(".", settings.Namespace.Split('.').Select(KeyNames.Identifier))};");
        writer.WriteLine();
        writer.WriteLine(GeneratedFile.GeneratedCodeAttribute);
        writer.WriteLine($"public static class {settings.Name}ServiceCollectionExtensions");
        writer.WriteLine('{');
        writer.Indentation++;

        foreach(ClosedDefinition definition in model.Definitions)
        {
            if(HasHolder(definition))
            {
                writer.WriteLine($"private static readonly object {GeneratedNames.For("__k_", definition)} = new();");
            }

            foreach((TypeRef serviceType, _) in ContainerEmitter.Chains(definition).Where(c => HasChainHolder(definition, c.Chain)))
            {
                writer.WriteLine($"private static readonly object {GeneratedNames.ForChain("__k_", definition, serviceType)} = new();");
            }

            foreach(TypeRef serviceType in definition.ServiceTypes.Where(s => HasTaskHolder(types, definition, s)))
            {
                writer.WriteLine($"private static readonly object {GeneratedNames.ForChain("__ktask_", definition, serviceType)} = new();");
            }
        }

        if(model.Definitions.Any(static d => HasHolder(d) || ContainerEmitter.Chains(d).Any(c => HasChainHolder(d, c.Chain))))
        {
            writer.WriteLine();
        }

        // Only a candidate without tags and without a suppressor is always registered: a dependency site uses it to decide whether the wrapper
        // that it asks for always exists (ServiceCollection.Output.spec, "Dependency resolution")
        Providers providers = new(
            Analysis.DependencyGraph.Providers(model.Definitions.Where(static d => !d.IsConditional).ToImmutableEquatableArray()),
            AsyncServices(model));
        Dictionary<string, List<WrapperDemand>> wrappers = WrapperDemands(model);
        List<string> tracked = [];

        // Each tag has one boolean local in the method, by its position in ordinal order
        Dictionary<string, int> tags = [];
        foreach(string tag in model.Definitions.SelectMany(static d => d.Tags ?? []).Distinct().OrderBy(static t => t, StringComparer.Ordinal))
        {
            tags[tag] = tags.Count;
        }

        WriteMethod(types, writer, model, wrappers, tracked, tags, providers.Async);

        // The private keys of the Transient services that a wrapper resolves through MS.DI (see TrackedServiceOf)
        if(tracked.Count > 0)
        {
            writer.WriteLine();
        }

        foreach(string key in tracked)
        {
            writer.WriteLine($"private static readonly object {key} = new();");
        }

        foreach(ClosedDefinition definition in model.Definitions)
        {
            writer.WriteLine();
            WriteCreate(types, writer, definition, providers);
            if(HasHolder(definition))
            {
                WriteGet(types, writer, definition);
            }

            (ImmutableEquatableArray<TypeRef> Arguments, ImmutableEquatableArray<int> Mapping)[] funcs = FuncsWithArguments(definition, wrappers);
            foreach((ImmutableEquatableArray<TypeRef> arguments, ImmutableEquatableArray<int> mapping) in funcs)
            {
                writer.WriteLine();
                WriteCreateWith(types, writer, definition, arguments, mapping, providers);
            }

            WriteChains(types, writer, definition, providers, funcs.Length > 0);
        }

        // The creation methods and the chain-building methods that dispose what they created when a later step fails
        if(model.Definitions.Any(NeedsDisposeLost))
        {
            ContainerEmitter.WriteDisposeLost(writer);
        }

        // An asynchronous creation method can wait for the disposal
        if(model.Definitions.Any(static d => d.IsAsync && ((d.HasAsyncCreation && d.HasStepsAfterNew && d.Disposal != Disposal.None) || d.Decorators.Any(static x => x.Disposal != Disposal.None))))
        {
            ContainerEmitter.WriteDisposeLostAsync(writer);
        }

        // The projection of the task of an instance to the Task<S> of a service type. The constraint is the static cast
        if(model.Definitions.Any(d => d.IsAsync && !ContainerEmitter.CastsWithDelegate(types, d) && d.ServiceTypes.Any(s => !s.Equals(d.InstanceType) && d.ChainOf(s).Length == 0 && !ContainerEmitter.IsIdentity(types, d, s))))
        {
            writer.WriteLine();
            writer.WriteLine($"private static async {TaskType}<TService> __Cast<TInstance, TService>({TaskType}<TInstance> task) where TInstance : TService => await task.ConfigureAwait(false);");
        }

        // The outermost layer of an asynchronous chain, from the task of the owner of the chain
        if(model.Definitions.Any(static d => d.IsAsync && ContainerEmitter.Chains(d).Any()))
        {
            writer.WriteLine();
            writer.WriteLine($"private static async {TaskType}<T> __Outer<T>({TaskType}<{Holder}<T>> chain) => (await chain.ConfigureAwait(false)).Value;");
        }

        // The result of an asynchronous factory, and an erased instance, convert with the static cast of the call site
        if(model.Definitions.Any(d => d.IsAsync && ContainerEmitter.CastsWithDelegate(types, d) && d.ServiceTypes.Any(s => !s.Equals(d.InstanceType) && d.ChainOf(s).Length == 0 && !ContainerEmitter.IsIdentity(types, d, s))))
        {
            writer.WriteLine();
            ContainerEmitter.WriteCastWith(writer);
        }

        visitors?.Write(writer);
        writer.Indentation--;
        writer.WriteLine('}');
        return writer.ToString();
    }

    private const string TaskType = "global::System.Threading.Tasks.Task";
    private const string StandIn = "global::SourceGen.Ioc.IocTask";

    private const string TaskInterface = "global::SourceGen.Ioc.IIocTask";

    /// <summary>
    /// What a dependency site knows about the candidates of the assembly view.
    /// </summary>
    /// <param name="Always">The providers of each service type and key that the method always registers: without tags and without a suppressor.</param>
    /// <param name="Async">The service types that have an asynchronous candidate, with its keys: a site gets their <c>Task&lt;S&gt;</c> from <c>IocTask&lt;S&gt;</c>.</param>
    private sealed record Providers(Dictionary<(TypeRef Type, string Key), List<int>> Always, ILookup<TypeRef, KeyRef?> Async);

    /// <summary>The service types that an asynchronous closed definition provides, each with the keys of these definitions.</summary>
    private static ILookup<TypeRef, KeyRef?> AsyncServices(ServiceCollectionExtensionModel model)
        => model.Definitions
            .Where(static d => d.IsAsync)
            .SelectMany(static d => d.ServiceTypes.Select(s => (Service: s, d.Key)))
            .ToLookup(static s => s.Service, static s => s.Key);

    /// <summary>
    /// Whether a request for the <c>Task&lt;S&gt;</c> of <paramref name="service"/> with <paramref name="key"/> reads the
    /// stand-ins. <c>Equal</c> is the condition for it when only the key of an asynchronous candidate with another
    /// identity can be equal at run time: the generated code compares the keys with <c>Equals</c>, as MS.DI does. When
    /// they are not equal, the service can come from a registration of the user, which has no stand-in.
    /// </summary>
    private static (bool IsAsync, string? Equal) AsyncSource(ILookup<TypeRef, KeyRef?> asyncServices, TypeRef service, KeyRef? key)
    {
        KeyRef?[] keys = [.. asyncServices[service].Where(k => Matches(key, k))];
        return keys.Length == 0 ? (false, null)
            : key is null or { IsAnyKey: true } || keys.Contains(key) ? (true, null)
            : (false, string.Join(" || ", keys.Select(k => $"global::System.Object.Equals({KeyNames.Expression(key)}, {KeyNames.Expression(k!)})").Distinct()));
    }

    /// <summary>
    /// A Singleton or Scoped has a holder. An instance registration gives the static object to MS.DI directly. An
    /// asynchronous closed definition of each lifetime has the owner of its task (ServiceCollection.Output.spec,
    /// "Asynchronous closed definitions").
    /// </summary>
    private static bool HasHolder(ClosedDefinition definition) => definition.IsAsync || (definition.Lifetime != Lifetime.Transient && definition.Source.Kind != SourceKind.Instance);

    /// <summary>
    /// The start of the registration of the stand-in <c>IocTask&lt;S&gt;</c>. The stand-in of an erased <c>S</c> is registered
    /// with the <c>Type</c> of its type entry (ServiceCollection.Output.spec, "Asynchronous closed definitions"; ADR IocRewrite/0033).
    /// </summary>
    private static string AddStandIn(TypeWriter types, string method, TypeRef serviceType, string? key)
        => types.IsErased(serviceType)
            ? Add(method, true, string.Empty, types.StandInOf(serviceType), key)
            : Add(method, false, $"{StandIn}<{types.CSharp(serviceType)}>", string.Empty, key);

    /// <summary>The creation of the stand-in of <paramref name="serviceType"/> around its task: the wrapper entry for an erased one.</summary>
    private static string NewStandIn(TypeWriter types, TypeRef serviceType, string task)
        => types.IsErased(serviceType) ? types.WrapStandIn(serviceType, task) : $"new {StandIn}<{types.CSharp(serviceType)}>({task})";

    /// <summary>
    /// The start of a call that registers <paramref name="type"/>, up to the factory delegate or the instance. An erased
    /// type is registered with the method that takes a <c>Type</c>, which comes from the type entry of its module
    /// (ServiceCollection.Output.spec, "Registration for each lifetime").
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="method">The name of the registration method, such as <c>AddKeyedSingleton</c>.</param>
    /// <param name="type">The service type of the registration.</param>
    /// <param name="key">The expression of the key, or <see langword="null"/>.</param>
    private static string Add(TypeWriter types, string method, TypeRef type, string? key = null)
        => Add(method, types.IsErased(type), types.CSharp(type), types.TypeOf(type), key);

    private static string Add(string method, bool erased, string type, string typeOf, string? key)
    {
        string keyArgument = key is null ? string.Empty : $"{key}, ";
        string extensions = method.StartsWith("TryAdd", StringComparison.Ordinal) ? DescriptorExtensions : Services;
        return erased ? $"{extensions}.{method}(services, {typeOf}, {keyArgument}" : $"{extensions}.{method}<{type}>(services, {keyArgument}";
    }

    /// <summary>
    /// The resolution of a required service from <c>sp</c>. An erased type is resolved by the <c>Type</c> of its type
    /// entry, and the result is an <see cref="object"/> (ServiceCollection.Output.spec, "Dependency resolution").
    /// </summary>
    private static string Required(TypeWriter types, TypeRef type, string? key = null) => (types.IsErased(type), key) switch
    {
        (false, null) => $"{Provider}.GetRequiredService<{types.CSharp(type)}>(sp)",
        (false, _) => $"{KeyedProvider}.GetRequiredKeyedService<{types.CSharp(type)}>(sp, {key})",
        (true, null) => $"{Provider}.GetRequiredService(sp, {types.TypeOf(type)})",
        _ => $"{KeyedProvider}.GetRequiredKeyedService(sp, {types.TypeOf(type)}, {key})",
    };

    /// <summary>
    /// The services of <paramref name="element"/> that MS.DI collects. For an erased element, the <c>IEnumerable&lt;T&gt;</c>
    /// of its type entry is resolved, and the result is an <see cref="object"/>.
    /// </summary>
    private static string All(TypeWriter types, TypeRef element, string? key) => (types.IsErased(element), key) switch
    {
        (false, null) => $"{Provider}.GetServices<{types.CSharp(element)}>(sp)",
        (false, _) => $"{KeyedProvider}.GetKeyedServices<{types.CSharp(element)}>(sp, {key})",
        (true, null) => $"{Provider}.GetRequiredService(sp, {types.EnumerableOf(element)})",
        _ => $"{KeyedProvider}.GetRequiredKeyedService(sp, {types.EnumerableOf(element)}, {key})",
    };

    /// <summary>
    /// The array of the services of <paramref name="element"/> that MS.DI collects. For an erased element, the wrapper
    /// entry of <c>IEnumerable&lt;T&gt;</c> creates the array from the collected objects.
    /// </summary>
    private static string ArrayOfAll(TypeWriter types, TypeRef element, string? key)
        => types.IsErased(element)
            ? types.WrapEnumerable(element, $"global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Cast<object>((global::System.Collections.IEnumerable){All(types, element, key)}))")
            : $"global::System.Linq.Enumerable.ToArray({All(types, element, key)})";

    /// <summary>The type that the creation method and the holder of a closed definition give: the instance, or its task.</summary>
    private static string CreatedType(TypeWriter types, ClosedDefinition definition)
        => definition.IsAsync ? $"{TaskType}<{types.CSharp(definition.InstanceType)}>" : types.CSharp(definition.InstanceType);

    /// <summary>
    /// Whether a decorator chain has a holder (ServiceCollection.Output.spec, "Decorator chain"): always for a Singleton
    /// or Scoped, and for a Transient when a middle layer or the implementation instance is disposable.
    /// </summary>
    /// <remarks>An asynchronous chain always has an owner of its task (ServiceCollection.Output.spec, "Asynchronous decorator chain").</remarks>
    private static bool HasChainHolder(ClosedDefinition definition, int[] chain)
        => definition.IsAsync || definition.Lifetime != Lifetime.Transient || HasFuncChainHolder(definition, chain);

    /// <summary>
    /// Whether the chain that a <c>Func</c> with arguments builds has an empty holder: a middle layer or the
    /// implementation instance is disposable. Such a <c>Func</c> resolves a Transient closed definition only.
    /// </summary>
    private static bool HasFuncChainHolder(ClosedDefinition definition, int[] chain)
        => definition.Disposal != Disposal.None || chain.Skip(1).Any(d => definition.Decorators[d].Disposal != Disposal.None);

    /// <summary>
    /// The objects that the method that builds a chain disposes when a later layer fails (ServiceCollection.Output.spec,
    /// "Failure during creation"): the layers under the outermost one that are disposable, by their position in the
    /// chain, and whether also the implementation instance, which has no other owner when it is Transient.
    /// </summary>
    private static (int[] Layers, bool Instance) LostOnFailure(ClosedDefinition definition, int[] chain)
        => ([.. Enumerable.Range(1, chain.Length - 1).Where(n => definition.Decorators[chain[n]].Disposal != Disposal.None)],
            definition.Lifetime == Lifetime.Transient && definition.Disposal != Disposal.None);

    private static bool NeedsDisposeLost(ClosedDefinition definition)
        => (definition.HasStepsAfterNew && definition.Disposal != Disposal.None && !definition.HasAsyncCreation)
            || definition.Decorators.Any(static d => d.HasStepsAfterNew && d.Disposal != Disposal.None)
            || ContainerEmitter.Chains(definition).Any(c => LostOnFailure(definition, c.Chain) is not { Layers.Length: 0, Instance: false });

    /// <summary>
    /// The <c>Task&lt;S&gt;</c> of a service type of an asynchronous closed definition: the task of its owner, the
    /// projection of it, or the outermost layer of the chain that the owner of the chain builds. Only the task of the
    /// owner is one object for each scope. Each call of the other expressions creates a new task.
    /// </summary>
    private static string TaskOf(TypeWriter types, ClosedDefinition definition, TypeRef serviceType)
    {
        string task = serviceType.Equals(definition.InstanceType) ? $"{Source(definition)}(sp)"
            : definition.ChainOf(serviceType).Length > 0 ? $"__Outer({KeyedProvider}.GetRequiredKeyedService<{Holder}<{TaskType}<{Holder}<{types.CSharp(serviceType)}>>>>(sp, {GeneratedNames.ForChain("__k_", definition, serviceType)}).Value)"
            : ContainerEmitter.Projection(types, definition, serviceType, $"{Source(definition)}(sp)");

        // The task of an erased S is a task of object: the wrapper entry of its module creates the real Task<S>
        return types.IsErased(serviceType) ? types.WrapTask(serviceType, task) : task;
    }

    /// <summary>
    /// Whether a service type of a closed definition has a holder of its task (ServiceCollection.Output.spec,
    /// "Asynchronous closed definitions"; ADR IocRewrite/0037): a Singleton or Scoped asynchronous closed definition
    /// whose <c>Task&lt;S&gt;</c> is not the task of the owner. The holder keeps one <c>Task&lt;S&gt;</c> for each scope, so
    /// that the stand-in and each wrapper of <c>Task&lt;S&gt;</c> get the same task.
    /// </summary>
    private static bool HasTaskHolder(TypeWriter types, ClosedDefinition definition, TypeRef serviceType)
        => definition.IsAsync && definition.Lifetime != Lifetime.Transient && (types.IsErased(serviceType) || !serviceType.Equals(definition.InstanceType));

    /// <summary>The type of the value of the holder of the task of a service type: the task of an erased S is an object.</summary>
    private static string TaskHolderType(TypeWriter types, TypeRef serviceType)
        => types.IsErased(serviceType) ? "object" : $"{TaskType}<{types.CSharp(serviceType)}>";

    /// <summary>
    /// The expression of a service type of a closed definition: the outermost layer of its decorator chain, from the
    /// holder of the chain or built directly, or the instance with a static cast. For an asynchronous closed definition,
    /// the <c>Task&lt;S&gt;</c>.
    /// </summary>
    private static string ServiceOf(TypeWriter types, ClosedDefinition definition, TypeRef serviceType)
    {
        int[] chain = definition.ChainOf(serviceType);
        string service = types.CSharp(serviceType);

        // An asynchronous closed definition gives the Task<S>: from the holder of the task of S, which keeps one for each
        // scope, or the task that TaskOf creates
        if(definition.IsAsync)
        {
            return HasTaskHolder(types, definition, serviceType)
                ? $"{KeyedProvider}.GetRequiredKeyedService<{Holder}<{TaskHolderType(types, serviceType)}>>(sp, {GeneratedNames.ForChain("__ktask_", definition, serviceType)}).Value"
                : TaskOf(types, definition, serviceType);
        }

        if(chain.Length == 0)
        {
            return $"({service}){Source(definition)}(sp)";
        }

        return HasChainHolder(definition, chain)
            ? $"{KeyedProvider}.GetRequiredKeyedService<{Holder}<{service}>>(sp, {GeneratedNames.ForChain("__k_", definition, serviceType)}).Value"
            : $"{GeneratedNames.ForChain("__Chain_", definition, serviceType)}(sp)";
    }

    /// <summary>
    /// The expression of a service type of a closed definition inside a wrapper, a pair or a dictionary that the
    /// generated code creates. MS.DI tracks only an object that a factory delegate returns. A Transient object that can
    /// be disposable is thus resolved through a Transient holder with a private key, which this method writes before its
    /// first use. MS.DI tracks the holder, and the holder disposes the object. The service type of the registration is
    /// the holder, so that it is not in the results of <c>GetKeyedServices&lt;S&gt;(AnyKey)</c> (ServiceCollection.Output.spec, "Number of disposals"). A <c>Func&lt;A..., S&gt;</c> does not
    /// use it: its caller disposes the instance.
    /// </summary>
    /// <param name="writer">The writer, in the body of the method.</param>
    /// <param name="tracked">The names of the private keys that are written, in their order.</param>
    /// <param name="definition">The closed definition.</param>
    /// <param name="serviceType">The service type.</param>
    /// <param name="tags">
    /// The locals of the tags, for a call outside the condition of the definition: the registration of the holder then
    /// has the condition itself. <see langword="null"/> for a call inside the condition.
    /// </param>
    private static string TrackedServiceOf(TypeWriter types, SourceWriter writer, List<string> tracked, ClosedDefinition definition, TypeRef serviceType, Dictionary<string, int>? tags = null)
    {
        if(!NeedsTracking(definition, serviceType))
        {
            return ServiceOf(types, definition, serviceType);
        }

        string key = GeneratedNames.ForChain("__kt_", definition, serviceType);
        string service = types.CSharp(serviceType);
        if(!tracked.Contains(key))
        {
            tracked.Add(key);
            bool conditional = OpenCondition(writer, definition, tags);
            writer.WriteLine($"{Services}.AddKeyedTransient<{Holder}<{service}>>(services, {key}, static (sp, _) => {Holder}.Own<{service}>({ServiceOf(types, definition, serviceType)}));");
            CloseCondition(writer, conditional);
        }

        return $"{KeyedProvider}.GetRequiredKeyedService<{Holder}<{service}>>(sp, {key}).Value";
    }

    /// <summary>
    /// The condition of a closed definition (ServiceCollection.Output.spec, "Tags"): at least one of its tags is in the
    /// <c>tags</c> of the call, and none of the tags of its suppressor is. <see langword="null"/> for a definition
    /// without tags and without a suppressor.
    /// </summary>
    /// <param name="definition">The closed definition.</param>
    /// <param name="tags">The locals of the tags, or <see langword="null"/> for a call inside the condition.</param>
    /// <param name="winners">
    /// More tags that remove the definition: in a dictionary, the tags of the concrete registrations that win over a
    /// derived registration.
    /// </param>
    private static string? Condition(ClosedDefinition definition, Dictionary<string, int>? tags, IEnumerable<string>? winners = null)
    {
        if(tags is null)
        {
            return null;
        }

        int[] own = [.. (definition.Tags ?? []).Select(t => tags[t])];
        int[] excluded = [.. (definition.SuppressorTags ?? []).Concat(winners ?? []).Select(t => tags[t]).Distinct().OrderBy(static t => t)];
        string selected = string.Join(" || ", own.Select(static t => $"tag{t}"));
        if(excluded.Length == 0)
        {
            return own.Length == 0 ? null : selected;
        }

        string removed = excluded.Length == 1 ? $"!tag{excluded[0]}" : $"!({string.Join(" || ", excluded.Select(static t => $"tag{t}"))})";
        return own.Length switch
        {
            0 => removed,
            1 => $"{selected} && {removed}",
            _ => $"({selected}) && {removed}",
        };
    }

    /// <summary>
    /// The condition of a candidate of a collection of pairs or a dictionary. In a dictionary, a concrete registration
    /// wins over the derived registrations of the same key (Analysis.Model.spec, "Multiple services"): a derived
    /// candidate is there only when the tags of the call select no concrete candidate of its key.
    /// </summary>
    private static string? KeyedCondition(ClosedDefinition candidate, ClosedDefinition[] candidates, WrapperRequest request, Dictionary<string, int> tags)
        => Condition(
            candidate,
            tags,
            request.Shape == RequestShape.Dictionary && candidate.IsDerived
                ? candidates.Where(c => !c.IsDerived && c.Key!.Canonical == candidate.Key!.Canonical).SelectMany(static c => c.Tags ?? [])
                : null);

    /// <summary>
    /// The candidates of one dictionary key that can be in the dictionary together, when there are two or more. A
    /// derived candidate and a concrete candidate are never together: the concrete one wins.
    /// </summary>
    private static IEnumerable<IGrouping<bool, ClosedDefinition>> Rivals(IEnumerable<ClosedDefinition> sameKey)
        => sameKey.GroupBy(static d => d.IsDerived).Where(static g => g.Count() > 1);

    /// <summary>
    /// The reason that a dictionary is invalid: one key has more than one candidate that can be in it together
    /// (SGIOC507), or <see langword="null"/>.
    /// </summary>
    private static string? DuplicateKeyReason(ImmutableEquatableArray<ClosedDefinition> definitions, WrapperRequest request, KeyRef? key)
        => KeyedCandidates(definitions, request, key, sameIdentity: true).GroupBy(static d => d.Key!.Canonical).SelectMany(Rivals).FirstOrDefault() is { } rivals
            ? Analysis.DemandOutcomes.DuplicateKey(rivals.First().Key!, rivals)
            : null;

    /// <summary>
    /// The reason that the wrapper of a closed definition is not registered, or <see langword="null"/>. A
    /// <c>Func&lt;A..., S&gt;</c> needs a valid mapping: the full check of a container reports the others (SGIOC305). An
    /// asynchronous service has only wrappers of its <c>Task&lt;S&gt;</c> (SGIOC303 on a definite edge and in a container).
    /// </summary>
    private static string? WrapperSkipReason(ClosedDefinition definition, WrapperRequest request)
        => request.FuncArguments.Length > 0 && request.Map(definition, out _) is { } invalid ? invalid
            : definition.IsAsync && !request.IsTask ? Analysis.DemandOutcomes.Asynchronous(KeyNames.Definition(definition), Analysis.DependencyGraph.AsyncCause(definition))
            : null;

    /// <summary>
    /// The outcome of each resolve call that has a candidate in the assembly view (SGIOC507, Analysis.Model.spec,
    /// "Resolve call that no output generates"), and of each demand of an <c>IocDiscoverAttribute</c> (SGIOC508,
    /// Analysis.Model.spec, "IocDiscoverAttribute that no output generates"). The rules are those of the
    /// registrations: a dictionary with a duplicate
    /// key is not registered, and a <c>Lazy</c> or a <c>Func</c> is registered for each candidate that
    /// <see cref="WrapperSkipReason"/> keeps. <c>Task&lt;S&gt;</c> alone is not registered. <c>S</c> and a single pair have
    /// only the synchronous candidates. An invalid combination of wrapper types has no outcome here.
    /// </summary>
    /// <param name="definitions">The closed definitions of the assembly view.</param>
    /// <param name="demands">The demands of the assembly view that are not dependency sites.</param>
    /// <param name="errorNodes">The skipped instance definitions of the assembly view: each one has its own Error.</param>
    /// <returns>The outcomes.</returns>
    internal static ImmutableEquatableArray<Analysis.DemandOutcome> Outcomes(ImmutableEquatableArray<ClosedDefinition> definitions, ImmutableEquatableArray<Analysis.Demand> demands, ImmutableEquatableArray<Analysis.ErrorNode> errorNodes)
    {
        List<Analysis.DemandOutcome> outcomes = [];
        foreach(Analysis.Demand demand in demands)
        {
            if(WrapperRequest.Parse(demand.Type) is not { } request)
            {
                continue;
            }

            // A pair without a key has no candidate, as in a container
            if(request.IsSinglePair && demand.Key is null)
            {
                if(demand.Explicit)
                {
                    outcomes.Add(new Analysis.DemandOutcome(demand, Analysis.DemandOutcomes.PairWithoutKey));
                }

                continue;
            }

            KeyRef? key = demand.Key;
            bool allKeyed = key is { IsAnyKey: true } || (key is null && (request.KeyValuePair || request.Shape == RequestShape.Dictionary));
            ClosedDefinition[] candidates = [.. definitions.Where(d => d.ServiceTypes.Contains(request.Core)
                && (allKeyed ? d.Key is not null : Matches(key, d.Key))
                && (request.KeyType is null || (d.Key is not null && WrapperRequest.MatchesKeyType(d.Key, request.KeyType))))];
            if(candidates.Length == 0)
            {
                // A resolve call without a candidate can target another provider. An attribute always has an outcome.
                // An attribute that asks for a skipped instance definition gets no warning: that definition has its Error
                if(demand.Explicit)
                {
                    bool skipped = errorNodes.Any(n => (n.Type.Equals(request.Core) || (Analysis.Closing.IsPattern(n.Type) && Analysis.Closing.Matches(n.Type, request.Core)))
                        && (key is { IsAnyKey: true } ? n.Key.Length > 0 : n.Key == Analysis.ErrorNode.AnyKey || n.Key == KeyRef.CanonicalOf(key)));
                    outcomes.Add(skipped ? new Analysis.DemandOutcome(demand, null, HasError: true) : new Analysis.DemandOutcome(demand, WithoutCandidate(demand, request)));
                }

                continue;
            }

            string? reason = null;
            if(key is { IsAnyKey: true } && request.Shape != RequestShape.Single && demand.Type is not NamedTypeRef { MetadataName: WrapperRequest.Enumerable })
            {
                // Registered without a key, or not at all: MS.DI resolves only an IEnumerable<T> with KeyedService.AnyKey
                reason = demand.Explicit ? Analysis.DemandOutcomes.AllKeyedNotRegisteredForAttribute : Analysis.DemandOutcomes.AllKeyedNotRegistered;
            }
            else if(request.Shape == RequestShape.Dictionary)
            {
                reason = DuplicateKeyReason(definitions, request, key is { IsAnyKey: false } specified ? specified : null);
            }
            else if(request.Deferred != DeferredKind.None && (request.IsSingleWrapper || request.IsSingleFuncWithArguments))
            {
                string?[] skipped = [.. candidates.Select(c => WrapperSkipReason(c, request))];
                reason = skipped.All(static r => r is not null) ? skipped[0] : null;
            }
            else if(request is { IsSingleWrapper: true, IsTask: true })
            {
                // Task<S> alone is not registered (a documented difference of the constitution)
                reason = Analysis.DemandOutcomes.TaskNotRegistered;
            }
            else if((request.IsPlain || request.IsSinglePair) && !request.IsTask && candidates.All(static c => c.IsAsync))
            {
                // S of an asynchronous service has no registration itself, and a pair has only the synchronous candidates
                reason = Analysis.DemandOutcomes.Asynchronous(KeyNames.Definition(candidates[0]), Analysis.DependencyGraph.AsyncCause(candidates[0]));
            }

            outcomes.Add(new Analysis.DemandOutcome(demand, reason));
        }

        return outcomes.ToImmutableEquatableArray();
    }

    /// <summary>
    /// The reason that the assembly view does not generate the type of an <c>IocDiscoverAttribute</c> without a
    /// candidate, or <see langword="null"/> when it generates it: a collection or a dictionary, which is empty or has
    /// the services that the user registers, and a built-in service, which MS.DI supplies.
    /// </summary>
    private static string? WithoutCandidate(Analysis.Demand demand, WrapperRequest request)
    {
        KeyRef? key = demand.Key;
        if(request.Shape != RequestShape.Single)
        {
            // MS.DI resolves only an IEnumerable<T> with KeyedService.AnyKey
            return key is { IsAnyKey: true } && demand.Type is not NamedTypeRef { MetadataName: WrapperRequest.Enumerable }
                ? Analysis.DemandOutcomes.AllKeyedNotRegisteredForAttribute
                : null;
        }

        string core = TypeNames.Display(request.Core);
        if(key is null && BuiltInServices.IsBuiltIn(request.Core))
        {
            return request.IsPlain ? null : Analysis.DemandOutcomes.BuiltInWrapper(core);
        }

        return key is { IsAnyKey: true } ? Analysis.DemandOutcomes.NoKeyedRegistration(core)
            : Analysis.DemandOutcomes.NoRegistration(key is null ? core : $"{core} (Key: {KeyNames.Display(key)})");
    }

    /// <summary>Opens the block of the condition of a closed definition that has tags.</summary>
    /// <returns>Whether a block is open. <see cref="CloseCondition"/> closes it.</returns>
    private static bool OpenCondition(SourceWriter writer, ClosedDefinition definition, Dictionary<string, int>? tags)
    {
        if(Condition(definition, tags) is not { } condition)
        {
            return false;
        }

        writer.WriteLine($"if({condition})");
        writer.WriteLine('{');
        writer.Indentation++;
        return true;
    }

    private static void CloseCondition(SourceWriter writer, bool open, bool blankAfter = true)
    {
        if(open)
        {
            writer.Indentation--;
            writer.WriteLine('}');
            if(blankAfter)
            {
                writer.WriteLine();
            }
        }
    }

    /// <summary>
    /// The argument, with its comma, that gives the holder of a chain that a <c>Func</c> with arguments builds, or an
    /// empty string when the chain has no holder. The holder is Transient, has a private key and is empty: the
    /// expression resolves it from <c>sp</c> before the creation of the instance, so that MS.DI tracks it and a disposed
    /// provider throws before an object exists. This method writes the registration before its first use.
    /// </summary>
    private static string FuncChainHolder(TypeWriter types, SourceWriter writer, List<string> tracked, ClosedDefinition definition, TypeRef serviceType, int[] chain)
    {
        if(!HasFuncChainHolder(definition, chain))
        {
            return string.Empty;
        }

        string key = GeneratedNames.ForChain("__kf_", definition, serviceType);
        string service = types.CSharp(serviceType);
        if(!tracked.Contains(key))
        {
            tracked.Add(key);
            writer.WriteLine($"{Services}.AddKeyedTransient<{Holder}<{service}>>(services, {key}, static (_, _) => {Holder}.Deferred<{service}>());");
        }

        return $"{KeyedProvider}.GetRequiredKeyedService<{Holder}<{service}>>(sp, {key}), ";
    }

    /// <summary>
    /// Whether the object that <see cref="ServiceOf"/> gives is a Transient that MS.DI must dispose: the outermost layer
    /// of the chain, or the instance. The disposal can be known, or known only at run time (a factory).
    /// </summary>
    private static bool NeedsTracking(ClosedDefinition definition, TypeRef serviceType)
    {
        // The owner of the task of an asynchronous closed definition disposes the result
        if(definition.Lifetime != Lifetime.Transient || definition.IsAsync)
        {
            return false;
        }

        int[] chain = definition.ChainOf(serviceType);
        return (chain.Length == 0 ? definition.Disposal : definition.Decorators[chain[0]].Disposal) != Disposal.None;
    }

    /// <summary>
    /// Writes the decorator chains of a closed definition (ServiceCollection.Output.spec, "Decorator chain"): one method
    /// for each layer, the method that builds the chain, and for a <c>Func</c> with arguments the method that decorates
    /// the instance that the <c>Func</c> creates.
    /// </summary>
    private static void WriteChains(TypeWriter types, SourceWriter writer, ClosedDefinition definition, Providers providers, bool hasFuncs)
    {
        if(definition.IsAsync)
        {
            WriteAsyncChains(types, writer, definition, providers, hasFuncs);
            return;
        }

        string implementation = types.CSharp(definition.InstanceType);
        foreach((TypeRef serviceType, int[] chain) in ContainerEmitter.Chains(definition))
        {
            string service = types.CSharp(serviceType);
            int position = Array.IndexOf([.. definition.ServiceTypes], serviceType);
            for(int n = 0; n < chain.Length; n++)
            {
                Decorator decorator = definition.Decorators[chain[n]];
                int offset = definition.DecoratorOffset(chain[n]);
                int inner = decorator.Inner![position];
                writer.WriteLine();
                writer.WriteLine($"private static {types.CSharp(decorator.Type)} {GeneratedNames.ForChain($"__Layer{n}_", definition, serviceType)}(global::System.IServiceProvider sp, {service} inner)");
                writer.WriteLine('{');
                writer.Indentation++;
                CreationWriter.Write(
                    types,
                    writer,
                    decorator,
                    i => i == inner ? "inner" : Argument(types, definition, definition.Dependencies[offset + i], offset + i, providers),
                    (i, member) => Assignment(types, definition, offset + i, member, providers),
                    decorator.Disposal != Disposal.None,
                    i => i == inner ? EntryArgument.Supplied("inner") : EntryOptional(types, definition, offset + i, providers));
                writer.WriteLine("return instance;");
                writer.Indentation--;
                writer.WriteLine('}');
            }

            bool holder = HasChainHolder(definition, chain);
            string name = GeneratedNames.ForChain("__Chain_", definition, serviceType);
            string decorate = GeneratedNames.ForChain("__Decorate_", definition, serviceType);
            writer.WriteLine();
            if(holder)
            {
                (int[] lost, bool lostInstance) = LostOnFailure(definition, chain);
                writer.WriteLine($"private static {Holder}<{service}> {name}(global::System.IServiceProvider sp)");
                writer.WriteLine('{');
                writer.Indentation++;
                writer.WriteLine($"{implementation} instance = {Source(definition)}(sp);");
                WriteBuild(types, writer, definition, serviceType, chain);

                // The holder of a Singleton or Scoped chain owns each layer, outer layers first: a wrapper type takes the
                // outermost layer from the holder, so no registration of the service type has to return it. MS.DI
                // disposes it one more time for the registration of the service type, as it does for the instance
                // (ServiceCollection.Output.spec, "Number of disposals"). The holder of a Transient chain owns the
                // middle layers and the implementation instance, so that each object is disposed one time
                IEnumerable<string> owned = definition.Lifetime == Lifetime.Transient
                    ? TransientOwned(lost, lostInstance)
                    : Enumerable.Range(0, chain.Length).Where(n => definition.Decorators[chain[n]].Disposal != Disposal.None).Select(static n => $"l{n}");
                writer.WriteLine($"return {Holder}.Chain<{service}>({string.Join(", ", owned.Prepend($"({service})l0"))});");
                writer.Indentation--;
                writer.WriteLine('}');
            }
            else
            {
                writer.WriteLine($"private static {service} {name}(global::System.IServiceProvider sp) => {decorate}(sp, {Source(definition)}(sp));");
            }

            if(holder && !(hasFuncs && definition.Lifetime == Lifetime.Transient))
            {
                continue;
            }

            writer.WriteLine();
            if(holder)
            {
                // A Func with arguments builds the chain outside a factory delegate. MS.DI tracks an empty holder, and
                // the holder takes the middle layers and the implementation instance (ServiceCollection.Output.spec,
                // "Decorator chain"). The caller of the Func disposes the outermost layer
                (int[] lost, bool lostInstance) = LostOnFailure(definition, chain);
                writer.WriteLine($"private static {service} {decorate}(global::System.IServiceProvider sp, {Holder}<{service}> holder, {implementation} instance)");
                writer.WriteLine('{');
                writer.Indentation++;
                WriteBuild(types, writer, definition, serviceType, chain);
                writer.WriteLine($"return holder.Fill({string.Join(", ", TransientOwned(lost, lostInstance).Prepend($"({service})l0"))});");
            }
            else
            {
                writer.WriteLine($"private static {service} {decorate}(global::System.IServiceProvider sp, {implementation} instance)");
                writer.WriteLine('{');
                writer.Indentation++;
                WriteBuild(types, writer, definition, serviceType, chain);
                writer.WriteLine($"return ({service})l0;");
            }

            writer.Indentation--;
            writer.WriteLine('}');
        }
    }

    /// <summary>
    /// Writes the decorator chains of an asynchronous closed definition (ServiceCollection.Output.spec, "Asynchronous
    /// decorator chain"): one method for each layer, and the asynchronous method that builds the chain for its owner.
    /// The method resolves the dependencies of the layers first and the owner of the instance last, waits for the task
    /// of the instance, and returns the holder of the chain, which owns each layer that is disposed, the outermost layer
    /// too. The owner of the instance disposes the implementation instance. For a <c>Func</c> with arguments, a method
    /// decorates the task that the <c>Func</c> creates.
    /// </summary>
    private static void WriteAsyncChains(TypeWriter types, SourceWriter writer, ClosedDefinition definition, Providers providers, bool hasFuncs)
    {
        string implementation = types.CSharp(definition.InstanceType);
        ContainerEmitter.AsyncLayerArguments arguments = new(
            i => definition.Dependencies[i] switch
            {
                { KeyMode: SiteKeyMode.ServiceKey } => null,
                var dependency when Keeps(types, definition, i, providers) => ("object?", ContainerEmitter.FallbackGet(types, "sp", dependency, dependency.KeyIn(definition))),
                var dependency => (types.CSharp(dependency.Type), Argument(types, definition, dependency, i, providers)),
            },
            i => Argument(types, definition, definition.Dependencies[i], i, providers),
            i => Keeps(types, definition, i, providers),
            i => EntryOptional(types, definition, i, providers));
        foreach((TypeRef serviceType, int[] chain) in ContainerEmitter.Chains(definition))
        {
            string service = types.CSharp(serviceType);
            for(int n = 0; n < chain.Length; n++)
            {
                writer.WriteLine();
                ContainerEmitter.WriteAsyncLayer(types, writer, definition, serviceType, chain, n, GeneratedNames.ForChain($"__Layer{n}_", definition, serviceType), arguments, definition.Decorators[chain[n]].Disposal != Disposal.None);
            }

            writer.WriteLine();
            writer.WriteLine($"private static async {TaskType}<{Holder}<{service}>> {GeneratedNames.ForChain("__Chain_", definition, serviceType)}(global::System.IServiceProvider sp)");
            writer.WriteLine('{');
            writer.Indentation++;
            ContainerEmitter.WriteAsyncLayerLocals(writer, definition, serviceType, chain, arguments);
            writer.WriteLine($"{implementation} instance = await {Source(definition)}(sp).ConfigureAwait(false);");
            int[] lost = LostOnFailure(definition, chain).Layers;
            WriteAsyncBuild(types, writer, definition, serviceType, chain, arguments, lost, lostInstance: false);
            IEnumerable<string> owned = Enumerable.Range(0, chain.Length).Where(n => definition.Decorators[chain[n]].Disposal != Disposal.None).Select(static n => $"l{n}");
            writer.WriteLine($"return {Holder}.Chain<{service}>({string.Join(", ", owned.Prepend($"({service})l0"))});");
            writer.Indentation--;
            writer.WriteLine('}');
            if(!hasFuncs || definition.Lifetime != Lifetime.Transient)
            {
                continue;
            }

            // A Func with arguments builds the chain outside a factory delegate. MS.DI tracks an empty holder, and the
            // holder takes the middle layers and the implementation instance after the task completes. The caller of the
            // Func disposes the outermost layer
            (int[] funcLost, bool lostInstance) = LostOnFailure(definition, chain);
            bool holder = HasFuncChainHolder(definition, chain);
            string decorate = GeneratedNames.ForChain("__DecorateAsync_", definition, serviceType);
            writer.WriteLine();
            if(holder)
            {
                writer.WriteLine($"private static async {TaskType}<{service}> {decorate}(global::System.IServiceProvider sp, {Holder}<{service}> holder, {TaskType}<{implementation}> task)");
            }
            else
            {
                writer.WriteLine($"private static async {TaskType}<{service}> {decorate}(global::System.IServiceProvider sp, {TaskType}<{implementation}> task)");
            }

            writer.WriteLine('{');
            writer.Indentation++;
            ContainerEmitter.WriteAsyncLayerLocals(writer, definition, serviceType, chain, arguments, guarded: true, disposeInstance: lostInstance);
            writer.WriteLine($"{implementation} instance = await task.ConfigureAwait(false);");
            WriteAsyncBuild(types, writer, definition, serviceType, chain, arguments, funcLost, lostInstance);
            if(holder)
            {
                writer.WriteLine($"return holder.Fill({string.Join(", ", TransientOwned(funcLost, lostInstance).Prepend($"({service})l0"))});");
            }
            else
            {
                writer.WriteLine($"return ({service})l0;");
            }

            writer.Indentation--;
            writer.WriteLine('}');
        }
    }

    /// <summary>Whether a dependency of a layer is a member that keeps its initializer when the provider returns no service (see <see cref="Assignment"/>).</summary>
    private static bool Keeps(TypeWriter types, ClosedDefinition owner, int index, Providers providers)
    {
        Dependency dependency = owner.Dependencies[index];
        return dependency.Optional == OptionalMode.KeepInitializer
            && Collection(dependency.Type) is null
            && WrapperRequest.Parse(dependency.Type) is not { IsKeyedCollection: true }
            && WrapperArgument(types, owner, dependency, index, providers) is null;
    }

    /// <summary>
    /// Writes the layers of an asynchronous chain around the local <c>instance</c> into the locals <c>l0</c> to <c>ln</c>.
    /// When a layer fails, it disposes the objects in <paramref name="lost"/> and, when <paramref name="lostInstance"/>,
    /// the instance, outer layers first, with the rules of <c>DisposeAsync</c>, and throws again.
    /// </summary>
    private static void WriteAsyncBuild(TypeWriter types, SourceWriter writer, ClosedDefinition definition, TypeRef serviceType, int[] chain, ContainerEmitter.AsyncLayerArguments arguments, int[] lost, bool lostInstance)
    {
        string service = types.CSharp(serviceType);
        bool handles = lost.Length > 0 || lostInstance;
        for(int n = 0; n < chain.Length; n++)
        {
            if(lost.Contains(n))
            {
                writer.WriteLine($"{types.CSharp(definition.Decorators[chain[n]].Type)}? l{n} = null;");
            }
            else
            {
                writer.WriteLine($"{types.CSharp(definition.Decorators[chain[n]].Type)} l{n};");
            }
        }

        if(handles)
        {
            writer.WriteLine("try");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        for(int n = chain.Length - 1; n >= 0; n--)
        {
            writer.WriteLine($"l{n} = {ContainerEmitter.AsyncLayerCall(types, definition, serviceType, chain, n, GeneratedNames.ForChain($"__Layer{n}_", definition, serviceType), arguments)};");
        }

        if(!handles)
        {
            return;
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine("catch");
        writer.WriteLine('{');
        foreach(int n in lost)
        {
            writer.WriteLine($"    if(l{n} is not null)");
            writer.WriteLine("    {");
            writer.WriteLine($"        await __DisposeLostAsync(l{n}).ConfigureAwait(false);");
            writer.WriteLine("    }");
            writer.WriteLine();
        }

        if(lostInstance)
        {
            writer.WriteLine("    await __DisposeLostAsync(instance).ConfigureAwait(false);");
        }

        writer.WriteLine("    throw;");
        writer.WriteLine('}');
        writer.WriteLine();
    }

    /// <summary>The locals that the holder of a Transient chain owns: the disposable middle layers, outer layers first, and then the implementation instance.</summary>
    private static IEnumerable<string> TransientOwned(int[] lost, bool lostInstance)
        => lost.Select(static n => $"l{n}").Concat(lostInstance ? ["instance"] : []);

    /// <summary>
    /// Writes the layers of a chain around the local <c>instance</c> into the locals <c>l0</c> (the outermost layer) to
    /// <c>ln</c>. When a layer fails, it disposes the objects of <see cref="LostOnFailure"/>, outer layers first, and
    /// throws again.
    /// </summary>
    private static void WriteBuild(TypeWriter types, SourceWriter writer, ClosedDefinition definition, TypeRef serviceType, int[] chain)
    {
        string service = types.CSharp(serviceType);
        (int[] lost, bool lostInstance) = LostOnFailure(definition, chain);
        bool handles = chain.Length > 1 && (lost.Length > 0 || lostInstance);
        if(handles)
        {
            for(int n = 0; n < chain.Length; n++)
            {
                if(lost.Contains(n))
                {
                    writer.WriteLine($"{types.CSharp(definition.Decorators[chain[n]].Type)}? l{n} = null;");
                }
                else
                {
                    writer.WriteLine($"{types.CSharp(definition.Decorators[chain[n]].Type)} l{n};");
                }
            }

            writer.WriteLine("try");
            writer.WriteLine('{');
            writer.Indentation++;
        }
        else if(lostInstance)
        {
            // One layer: its own method disposes it when it fails, and this method disposes the instance
            writer.WriteLine($"{types.CSharp(definition.Decorators[chain[0]].Type)} l0;");
            writer.WriteLine("try");
            writer.WriteLine('{');
            writer.Indentation++;
        }

        bool declared = handles || lostInstance;
        for(int n = chain.Length - 1; n >= 0; n--)
        {
            string layer = GeneratedNames.ForChain($"__Layer{n}_", definition, serviceType);
            string type = declared ? string.Empty : $"{types.CSharp(definition.Decorators[chain[n]].Type)} ";
            if(n == chain.Length - 1)
            {
                writer.WriteLine($"{type}l{n} = {layer}(sp, ({service})instance);");
            }
            else
            {
                writer.WriteLine($"{type}l{n} = {layer}(sp, ({service})l{n + 1});");
            }
        }

        if(!declared)
        {
            return;
        }

        writer.Indentation--;
        writer.WriteLine('}');
        writer.WriteLine("catch");
        writer.WriteLine('{');
        foreach(int n in lost)
        {
            writer.WriteLine($"    if(l{n} is not null)");
            writer.WriteLine("    {");
            writer.WriteLine($"        __DisposeLost(l{n});");
            writer.WriteLine("    }");
            writer.WriteLine();
        }

        if(lostInstance)
        {
            writer.WriteLine("    __DisposeLost(instance);");
        }

        writer.WriteLine("    throw;");
        writer.WriteLine('}');
        writer.WriteLine();
    }

    private static void WriteMethod(TypeWriter types, SourceWriter writer, ServiceCollectionExtensionModel model, Dictionary<string, List<WrapperDemand>> wrappers, List<string> tracked, Dictionary<string, int> tags, ILookup<TypeRef, KeyRef?> asyncServices)
    {
        ServiceCollectionExtensionSettings settings = model.Settings;
        writer.WriteLine($"public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection Add{settings.Name}(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, params global::System.ReadOnlySpan<string> tags)");
        writer.WriteLine('{');
        writer.Indentation++;

        foreach(KeyValuePair<string, int> tag in tags.OrderBy(static t => t.Value))
        {
            writer.WriteLine($"bool tag{tag.Value} = global::System.MemoryExtensions.Contains(tags, {SymbolDisplay.FormatLiteral(tag.Key, quote: true)});");
        }

        // A duplicate dictionary key throws before anything is registered. A call instead of a throw statement, so that
        // the rest of the method is not unreachable code. With tags, it throws only when the call selects two candidates
        List<(string? Condition, string Message)> duplicates = DuplicateKeys(types, model, tags);
        foreach((string? condition, string message) in duplicates)
        {
            if(condition is not null)
            {
                writer.WriteLine($"if({condition})");
                writer.WriteLine('{');
                writer.Indentation++;
            }

            writer.WriteLine($"__ThrowDuplicateKey({SymbolDisplay.FormatLiteral(message, quote: true)});");
            if(condition is not null)
            {
                writer.Indentation--;
                writer.WriteLine('}');
            }
        }

        writer.WriteLine($"global::SourceGen.Ioc.IocRegistrationMarker.Enter(services, \"{settings.Namespace}.{settings.Name}ServiceCollectionExtensions.Add{settings.Name}\", \"{settings.AssemblyName}\");");

        bool afterBlock = false;
        foreach(ClosedDefinition definition in model.Definitions)
        {
            // The registrations of the chains and the wrappers follow the closed definition that they belong to
            writer.WriteLine();
            afterBlock = OpenCondition(writer, definition, tags);
            WriteRegistrations(types, writer, definition);
            WriteStandIns(types, writer, definition, asyncServices, tracked);
            WriteWrapperRegistrations(types, writer, definition, wrappers, tracked);
            CloseCondition(writer, afterBlock, blankAfter: false);
        }

        // A blank line after the block of the last definition, unless the collections start with one
        if(!WriteCollectionRegistrations(types, writer, model, asyncServices) && afterBlock)
        {
            writer.WriteLine();
        }

        WritePairRegistrations(types, writer, model, tracked, tags);
        WriteKeyedRegistrations(types, writer, model, tracked, tags);
        writer.WriteLine("return services;");
        writer.Indentation--;
        writer.WriteLine('}');

        if(duplicates.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("private static void __ThrowDuplicateKey(string message) => throw new global::System.InvalidOperationException(message);");
        }
    }

    /// <summary>
    /// The stand-in of a synchronous closed definition for each service type that also has an asynchronous candidate: a
    /// site of <c>Task&lt;S&gt;</c> and a collection of tasks read <c>IocTask&lt;S&gt;</c>, so each candidate needs one
    /// (ServiceCollection.Output.spec, "Asynchronous closed definitions"). The keys do not count: the collections of the
    /// tasks without a key and of all keys read the stand-ins.
    /// </summary>
    private static void WriteStandIns(TypeWriter types, SourceWriter writer, ClosedDefinition definition, ILookup<TypeRef, KeyRef?> asyncServices, List<string> tracked)
    {
        if(definition.IsAsync)
        {
            return;
        }

        string lifetime = definition.Lifetime.ToString();
        foreach(TypeRef serviceType in definition.ServiceTypes)
        {
            if(!asyncServices.Contains(serviceType))
            {
                continue;
            }

            string service = types.CSharp(serviceType);
            string instance = TrackedServiceOf(types, writer, tracked, definition, serviceType);
            string task = types.IsErased(serviceType)
                ? types.WrapTask(serviceType, $"{TaskType}.FromResult<object>({instance})")
                : $"{TaskType}.FromResult<{service}>({instance})";
            if(definition.Key is { } key)
            {
                writer.WriteLine($"{AddStandIn(types, $"AddKeyed{lifetime}", serviceType, KeyNames.Expression(key))}static (sp, _) => {NewStandIn(types, serviceType, task)});");
            }
            else
            {
                writer.WriteLine($"{AddStandIn(types, $"Add{lifetime}", serviceType, null)}static sp => {NewStandIn(types, serviceType, task)});");
            }
        }
    }

    private static void WriteRegistrations(TypeWriter types, SourceWriter writer, ClosedDefinition definition)
    {
        string implementation = types.CSharp(definition.InstanceType);
        string lifetime = definition.Lifetime.ToString();
        if(definition.IsAsync)
        {
            // The owner caches the task and disposes its result. Each service type has a stand-in for its Task<S>, and
            // no registration of its own (ServiceCollection.Output.spec, "Asynchronous closed definitions")
            writer.WriteLine($"{Services}.AddKeyed{lifetime}<{Holder}<{CreatedType(types, definition)}>>(services, {GeneratedNames.For("__k_", definition)}, static (sp, _) => {Holder}.OwnTask({GeneratedNames.For("__Create_", definition)}(sp), sp));");
            foreach(TypeRef serviceType in definition.ServiceTypes)
            {
                if(definition.ChainOf(serviceType).Length > 0)
                {
                    writer.WriteLine($"{Services}.AddKeyed{lifetime}<{Holder}<{TaskType}<{Holder}<{types.CSharp(serviceType)}>>>>(services, {GeneratedNames.ForChain("__k_", definition, serviceType)}, static (sp, _) => {Holder}.OwnTask({GeneratedNames.ForChain("__Chain_", definition, serviceType)}(sp), sp));");
                }

                // The holder of the task disposes nothing: the owner disposes the result. Each holder gets the provider,
                // and observes a task that fails after the disposal of the provider started
                // (ServiceCollection.Output.spec, "Disposal of OwnTask")
                if(HasTaskHolder(types, definition, serviceType))
                {
                    writer.WriteLine($"{Services}.AddKeyed{lifetime}<{Holder}<{TaskHolderType(types, serviceType)}>>(services, {GeneratedNames.ForChain("__ktask_", definition, serviceType)}, static (sp, _) => {Holder}.KeepTask({TaskOf(types, definition, serviceType)}, sp));");
                }

                if(definition.Key is { } asyncKey)
                {
                    writer.WriteLine($"{AddStandIn(types, $"AddKeyed{lifetime}", serviceType, KeyNames.Expression(asyncKey))}static (sp, _) => {NewStandIn(types, serviceType, ServiceOf(types, definition, serviceType))});");
                }
                else
                {
                    writer.WriteLine($"{AddStandIn(types, $"Add{lifetime}", serviceType, null)}static sp => {NewStandIn(types, serviceType, ServiceOf(types, definition, serviceType))});");
                }
            }

            return;
        }

        if(HasHolder(definition))
        {
            writer.WriteLine($"{Services}.AddKeyed{lifetime}<{Holder}<{implementation}>>(services, {GeneratedNames.For("__k_", definition)}, static (sp, _) => {Holder}.Own({GeneratedNames.For("__Create_", definition)}(sp)));");
        }

        // A service type with a key uses the keyed registration methods (ServiceCollection.Output.spec, "Registration for each lifetime")
        string source = HasHolder(definition) ? GeneratedNames.For("__Get_", definition) : GeneratedNames.For("__Create_", definition);
        foreach(TypeRef serviceType in definition.ServiceTypes)
        {
            string service = types.CSharp(serviceType);
            string cast = serviceType.Equals(definition.InstanceType) ? string.Empty : $"({service})";
            int[] chain = definition.ChainOf(serviceType);
            if(chain.Length > 0)
            {
                // The holder of the chain is registered before the service type, so that MS.DI disposes the outermost layer first
                if(HasChainHolder(definition, chain))
                {
                    writer.WriteLine($"{Services}.AddKeyed{lifetime}<{Holder}<{service}>>(services, {GeneratedNames.ForChain("__k_", definition, serviceType)}, static (sp, _) => {GeneratedNames.ForChain("__Chain_", definition, serviceType)}(sp));");
                }

                if(definition.Key is { } chainKey)
                {
                    writer.WriteLine($"{Add(types, $"AddKeyed{lifetime}", serviceType, KeyNames.Expression(chainKey))}static (sp, _) => {ServiceOf(types, definition, serviceType)});");
                }
                else
                {
                    writer.WriteLine($"{Add(types, $"Add{lifetime}", serviceType)}static sp => {ServiceOf(types, definition, serviceType)});");
                }
            }
            else if(definition.Source.Kind == SourceKind.Instance)
            {
                // The overload that takes the instance: with a factory delegate, MS.DI would dispose the static object
                // An imported instance comes from the construction entry of its module
                // An entry that returns object gives a type that the service collection extension can write through
                // InternalsVisibleTo: the service type of the instance type needs a cast too
                string instance = definition.Creation is EntryCreation entry ? $"{types.CSharp(entry.Module)}.__IocModule.{entry.Entry}()" : CreationWriter.Member(types, definition.Source);
                if(cast.Length == 0 && service != "object" && definition.Creation is EntryCreation { ReturnsObject: true })
                {
                    cast = $"({service})";
                }

                if(definition.Key is { } instanceKey)
                {
                    writer.WriteLine($"{Add(types, "AddKeyedSingleton", serviceType, KeyNames.Expression(instanceKey))}{cast}{instance});");
                }
                else
                {
                    writer.WriteLine($"{Add(types, "AddSingleton", serviceType)}{cast}{instance});");
                }
            }
            else if(definition.Key is { } key)
            {
                writer.WriteLine($"{Add(types, $"AddKeyed{lifetime}", serviceType, KeyNames.Expression(key))}static (sp, _) => {cast}{source}(sp));");
            }
            else
            {
                writer.WriteLine($"{Add(types, $"Add{lifetime}", serviceType)}static sp => {cast}{source}(sp));");
            }
        }
    }

    /// <summary>A demand for a wrapper type: its key, all keyed registrations, and the key type of a pair or a dictionary.</summary>
    /// <param name="Wrapper">The wrapper type.</param>
    /// <param name="Key">The key of the demand.</param>
    /// <param name="AllKeyed">Whether it asks for all keyed registrations (<c>AnyKey</c>, or a collection of pairs or a dictionary without a key).</param>
    /// <param name="KeyType">The <c>TKey</c> of a pair or a dictionary, or <see langword="null"/>.</param>
    private readonly record struct WrapperDemand(TypeRef Wrapper, KeyRef? Key, bool AllKeyed = false, TypeRef? KeyType = null)
    {
        /// <summary>Whether the demand can ask for a registration with the key <paramref name="registered"/>.</summary>
        public bool Matches(KeyRef? registered)
            => (AllKeyed ? registered is not null : ServiceCollectionExtensionEmitter.Matches(Key, registered))
                && (KeyType is null || (registered is not null && WrapperRequest.MatchesKeyType(registered, KeyType)));
    }

    /// <summary>
    /// The <c>Lazy</c> and <c>Func</c> wrapper types that the dependency sites ask for, alone, as the element of a
    /// collection, or as the value of a pair or a dictionary, by the canonical string of the service. A
    /// <c>Task&lt;S&gt;</c> alone is not registered (ServiceCollection.Output.spec, "Wrapper types and collections";
    /// Container.Output.spec, "Contents of the table").
    /// </summary>
    private static Dictionary<string, List<WrapperDemand>> WrapperDemands(ServiceCollectionExtensionModel model)
    {
        Dictionary<string, List<WrapperDemand>> demands = new(StringComparer.Ordinal);
        foreach((TypeRef type, KeyRef? key, _) in Requests(model))
        {
            if(WrapperRequest.Parse(type) is not { Deferred: not DeferredKind.None } request)
            {
                continue;
            }

            WrapperDemand? demand = request switch
            {
                { IsSingleWrapper: true } or { IsSingleFuncWithArguments: true } => new WrapperDemand(type, key),
                { IsSimpleCollection: true } => new WrapperDemand(WrapperRequest.ElementOf(type)!, key),

                // A pair without a key has no candidate
                { IsSinglePair: true } when key is not null => new WrapperDemand(PairValueType(type), key, KeyType: request.KeyType),
                { IsKeyedCollection: true } => new WrapperDemand(PairValueType(type), key, key is null or { IsAnyKey: true }, request.KeyType),
                _ => null,
            };
            if(demand is { } found)
            {
                if(!demands.TryGetValue(request.Core.CanonicalString, out List<WrapperDemand>? list))
                {
                    demands[request.Core.CanonicalString] = list = [];
                }

                list.Add(found);
            }
        }

        return demands;
    }

    /// <summary>
    /// The requests of the assembly view (Analysis.Model.spec, "Sources of demands"): the dependency sites of the closed
    /// definitions, then the demands that are not dependency sites. <c>Site</c> is false only for a resolve call.
    /// </summary>
    private static IEnumerable<(TypeRef Type, KeyRef? Key, bool Site)> Requests(ServiceCollectionExtensionModel model)
        => model.Definitions
            .SelectMany(static d => d.Dependencies.Where(static p => p.IsSite).Select(p => (p.Type, p.KeyIn(d), true)))
            // A demand with a type that the generated code cannot name needs a registration of its core service type
            .Concat(model.Demands
                .Where(d => !d.Unnameable || (WrapperRequest.Parse(d.Type) is { } request && model.Definitions.Any(definition => definition.ServiceTypes.Contains(request.Core))))
                // A demand of IocDiscoverAttribute is an explicit setting: a dictionary of it with a duplicate key makes
                // the method throw, the same as for a dependency site
                .Select(static d => (d.Type, d.Key, d.Explicit)));

    /// <summary>The type of the value of a pair, of a collection of pairs, or of a dictionary.</summary>
    private static TypeRef PairValueType(TypeRef type) => ((NamedTypeRef)(WrapperRequest.ElementOf(type) ?? type)).Arguments![1];

    /// <summary>
    /// One registration of each wrapper type that a dependency site asks for, for each service type of the closed
    /// definition, with the key of the definition. It points to that closed definition, so the last registration wins
    /// and MS.DI collects them in the order of the definitions. <c>Lazy</c> has the lifetime of the definition. <c>Func</c>
    /// is Singleton for a Singleton, and Transient otherwise (ServiceCollection.Output.spec, "Wrapper types and collections").
    /// A demand matches the definition when the keys have the same identity, when it asks for all keyed registrations,
    /// or when the keys can be equal at run time: MS.DI then compares them with <c>Equals</c>, as for the service itself.
    /// </summary>
    private static void WriteWrapperRegistrations(TypeWriter types, SourceWriter writer, ClosedDefinition definition, Dictionary<string, List<WrapperDemand>> demands, List<string> tracked)
    {
        foreach(TypeRef serviceType in definition.ServiceTypes)
        {
            if(!demands.TryGetValue(serviceType.CanonicalString, out List<WrapperDemand>? list))
            {
                continue;
            }

            SortedDictionary<string, TypeRef> wrapperTypes = new(StringComparer.Ordinal);
            foreach(WrapperDemand demand in list.Where(d => d.Matches(definition.Key)))
            {
                wrapperTypes[demand.Wrapper.CanonicalString] = demand.Wrapper;
            }

            foreach(TypeRef type in wrapperTypes.Values)
            {
                WrapperRequest request = WrapperRequest.Parse(type)!;
                if(WrapperSkipReason(definition, request) is not null)
                {
                    continue;
                }

                Lifetime lifetime = request.Deferred == DeferredKind.Func && definition.Lifetime != Lifetime.Singleton ? Lifetime.Transient : definition.Lifetime;
                string created = $"{GeneratedNames.For("__CreateWith_", definition, request.FuncArguments)}(sp, {string.Join(", ", request.FuncArguments.Select(static (_, i) => $"a{i}"))})";
                string service = request.FuncArguments.Length == 0 ? TrackedServiceOf(types, writer, tracked, definition, serviceType)
                    : definition.ChainOf(serviceType) is { Length: > 0 } chain ? $"{GeneratedNames.ForChain(definition.IsAsync ? "__DecorateAsync_" : "__Decorate_", definition, serviceType)}(sp, {FuncChainHolder(types, writer, tracked, definition, serviceType, chain)}{created})"
                    : !definition.IsAsync ? $"({types.CSharp(serviceType)}){created}"
                    : serviceType.Equals(definition.InstanceType) ? created
                    : ContainerEmitter.Projection(types, definition, serviceType, created);

                // The task of an erased S is a task of object: the wrapper entry of its module creates the real Task<S>
                if(request.FuncArguments.Length > 0 && definition.IsAsync && types.IsErased(serviceType))
                {
                    service = types.WrapTask(serviceType, service);
                }
                string value = WrapperExpression(types, type, request, service, cached: lifetime != Lifetime.Transient, definition.IsAsync);
                if(definition.Key is { } registered)
                {
                    writer.WriteLine($"{Add(types, $"AddKeyed{lifetime}", type, KeyNames.Expression(registered))}static (sp, _) => {value});");
                }
                else
                {
                    writer.WriteLine($"{Add(types, $"Add{lifetime}", type)}static sp => {value});");
                }
            }
        }
    }

    /// <summary>Whether a demand with the key <paramref name="demand"/> can ask for a registration with the key <paramref name="registered"/>.</summary>
    private static bool Matches(KeyRef? demand, KeyRef? registered) => (demand, registered) switch
    {
        (null, null) => true,
        ({ IsAnyKey: true }, not null) => true,
        (not null, not null) => demand.Equals(registered) || Analysis.ContainerAnalysis.MayBeEqual(demand, registered),
        _ => false,
    };

    /// <summary>
    /// The expression that creates a wrapper around <paramref name="service"/>, from the inside to the outside. A
    /// synchronous service in <c>Task&lt;T&gt;</c> is a completed task. A cached <c>Lazy</c> does not keep an exception, as
    /// in the container (Container.Output.spec, "Wrapper types").
    /// </summary>
    /// <param name="types">The writer of the types of the output.</param>
    /// <param name="type">The type of the wrapper, or the service type itself.</param>
    /// <param name="request">The type, taken apart by the grammar.</param>
    /// <param name="service">The expression of the service, or of its task.</param>
    /// <param name="cached">Whether the wrapper is Singleton or Scoped.</param>
    /// <param name="isAsync">Whether <paramref name="service"/> is already the task of an asynchronous service.</param>
    private static string WrapperExpression(TypeWriter types, TypeRef type, WrapperRequest request, string service, bool cached, bool isAsync = false)
    {
        // The expression of an asynchronous service is already its Task<S>
        string core = types.CSharp(request.Core);
        string value = request.IsTask && !isAsync ? $"global::System.Threading.Tasks.Task.FromResult<{core}>({service})" : service;
        if(types.IsErased(type))
        {
            return ErasedWrapperExpression(types, type, request, value, cached, isAsync);
        }

        string result = request.IsTask ? $"global::System.Threading.Tasks.Task<{core}>" : core;
        ImmutableEquatableArray<TypeRef> arguments = request.FuncArguments;
        return request.Deferred switch
        {
            DeferredKind.Func when arguments.Length > 0
                => $"new global::System.Func<{string.Join(", ", arguments.Select(types.CSharp))}, {result}>(({string.Join(", ", arguments.Select(static (_, i) => $"a{i}"))}) => {value})",
            DeferredKind.Lazy when cached => $"new global::System.Lazy<{result}>(() => {value}, global::System.Threading.LazyThreadSafetyMode.PublicationOnly)",
            DeferredKind.Lazy => $"new global::System.Lazy<{result}>(() => {value}, global::System.Threading.LazyThreadSafetyMode.ExecutionAndPublication)",
            DeferredKind.Func => $"new global::System.Func<{result}>(() => {value})",
            _ => value,
        };
    }

    /// <summary>
    /// The creation of a wrapper whose type is erased, with the wrapper entry of each layer from the inside to the outside
    /// (ServiceCollection.Output.spec, "Wrapper types and collections"). A <c>Lazy</c> gets the same mode as for an
    /// accessible type.
    /// </summary>
    /// <remarks>The task of an asynchronous service is already the real <c>Task&lt;S&gt;</c>.</remarks>
    private static string ErasedWrapperExpression(TypeWriter types, TypeRef type, WrapperRequest request, string value, bool cached, bool isAsync)
    {
        if(request.IsTask && types.IsErased(request.Core) && !isAsync)
        {
            value = types.WrapTask(request.Core, value);
        }

        return request.Deferred switch
        {
            DeferredKind.Func => types.Wrap(type, $"({string.Join(", ", request.FuncArguments.Select(static (_, i) => $"a{i}"))}) => {value}"),
            DeferredKind.Lazy when cached => types.Wrap(type, $"() => {value}, global::System.Threading.LazyThreadSafetyMode.PublicationOnly"),
            DeferredKind.Lazy => types.Wrap(type, $"() => {value}, global::System.Threading.LazyThreadSafetyMode.ExecutionAndPublication"),
            _ => value,
        };
    }

    /// <summary>
    /// The collection types other than <c>IEnumerable&lt;T&gt;</c> that a dependency site asks for: each one is registered
    /// as one Transient service, an array of the services that MS.DI collects (ServiceCollection.Output.spec, "Wrapper
    /// types and collections"). A collection of <c>Task&lt;S&gt;</c> is registered also as <c>IEnumerable</c>, because
    /// <c>Task&lt;S&gt;</c> has no registration. With <c>AnyKey</c>, only the <c>IEnumerable</c> is registered: MS.DI cannot
    /// resolve another type with <c>AnyKey</c> (ADR IocRewrite/0031). A dependency site with <c>AnyKey</c> builds its array itself.
    /// A service type with an asynchronous candidate has the <c>IEnumerable</c> of its tasks without a demand, as in the
    /// container. <c>TryAdd</c> keeps the registration of another assembly that has a demand.
    /// </summary>
    /// <returns>Whether the method wrote a registration.</returns>
    private static bool WriteCollectionRegistrations(TypeWriter types, SourceWriter writer, ServiceCollectionExtensionModel model, ILookup<TypeRef, KeyRef?> asyncServices)
    {
        SortedDictionary<string, (string Start, string Content)> registrations = new(StringComparer.Ordinal);
        foreach((TypeRef type, KeyRef? key, _) in Requests(model))
        {
            if(Collection(type) is { } request
                && (type is NamedTypeRef { MetadataName: WrapperRequest.Enumerable } ? IsTaskElement(request) : key is not { IsAnyKey: true }))
            {
                // The registration for AnyKey also answers each key that has no registration of its own
                string identity = key is { IsAnyKey: true } ? Analysis.ErrorNode.AnyKey : KeyRef.CanonicalOf(key);
                (bool isAsync, string? equal) = IsTaskElement(request) ? AsyncSource(asyncServices, request.Core, key) : (false, null);
                string? name = key is null ? null : "key";
                registrations[$"{type.CanonicalString}|{identity}"] = (
                    key is null ? $"{Add(types, "AddTransient", type)}static sp => " : $"{Add(types, "AddKeyedTransient", type, KeyNames.Expression(key))}static (sp, key) => ",
                    equal is null
                        ? Elements(types, type, request, name, isAsync)
                        : $"{equal} ? {Elements(types, type, request, name, isAsync: true)} : {Elements(types, type, request, name, isAsync: false)}");
            }
        }

        if(model.TaskCollections is { } taskCollections && asyncServices.Count > 0)
        {
            HashSet<(TypeRef Type, bool Keyed)> provided = [.. model.Definitions.SelectMany(static d => d.ServiceTypes.Select(s => (s, d.Key is not null)))];
            foreach(IGrouping<TypeRef, KeyRef?> service in asyncServices)
            {
                TypeRef type = taskCollections.Of(service.Key);
                WrapperRequest request = WrapperRequest.Parse(type)!;
                string withoutKey = $"{type.CanonicalString}|";
                if(provided.Contains((service.Key, false)) && !registrations.ContainsKey(withoutKey))
                {
                    registrations[withoutKey] = ($"{Add(types, "TryAddTransient", type)}static sp => ", Elements(types, type, request, null, isAsync: true));
                }

                string allKeys = $"{type.CanonicalString}|{Analysis.ErrorNode.AnyKey}";
                if(provided.Contains((service.Key, true)) && !registrations.ContainsKey(allKeys))
                {
                    registrations[allKeys] = ($"{Add(types, "TryAddKeyedTransient", type, AnyKey)}static (sp, key) => ", Elements(types, type, request, "key", isAsync: true));
                }
            }
        }

        if(registrations.Count > 0)
        {
            writer.WriteLine();
        }

        foreach((string start, string content) in registrations.Values)
        {
            writer.WriteLine($"{start}{content});");
        }

        return registrations.Count > 0;
    }

    /// <summary>The source of the service of a closed definition: its holder, or its creation method.</summary>
    private static string Source(ClosedDefinition definition) => HasHolder(definition) ? GeneratedNames.For("__Get_", definition) : GeneratedNames.For("__Create_", definition);

    /// <summary>Whether a keyed closed definition is a candidate of a pair, a collection of pairs or a dictionary.</summary>
    private static bool IsPairCandidate(ClosedDefinition definition, WrapperRequest request)
        => definition.Key is { } key && definition.ServiceTypes.Contains(request.Core) && WrapperRequest.MatchesKeyType(key, request.KeyType!)
            // An asynchronous service is a candidate only for a value of Task<S>, as GetServices<S>() has only the synchronous candidates
            && (!definition.IsAsync || request.IsTask);

    /// <summary>
    /// One registration of each <c>KeyValuePair&lt;TKey, X&gt;</c> that a dependency site asks for, for each candidate,
    /// with the key of the candidate. The registration uses a non-generic <c>ServiceDescriptor</c>: the generic methods
    /// need a reference type (ServiceCollection.Output.spec, "Wrapper types and collections"). A value that is a
    /// <c>Lazy</c> or a <c>Func</c> is the registered wrapper of the candidate.
    /// </summary>
    private static void WritePairRegistrations(TypeWriter types, SourceWriter writer, ServiceCollectionExtensionModel model, List<string> tracked, Dictionary<string, int> tags)
    {
        SortedDictionary<string, (TypeRef Type, WrapperRequest Request, List<KeyRef> Keys)> demands = new(StringComparer.Ordinal);
        foreach((TypeRef requested, KeyRef? requestedKey, _) in Requests(model))
        {
            if(WrapperRequest.Parse(requested) is { IsSinglePair: true } request && requestedKey is { } key)
            {
                if(!demands.TryGetValue(requested.CanonicalString, out (TypeRef, WrapperRequest, List<KeyRef> Keys) demand))
                {
                    demands[requested.CanonicalString] = demand = (requested, request, []);
                }

                demand.Keys.Add(key);
            }
        }

        foreach((TypeRef type, WrapperRequest request, List<KeyRef> keys) in demands.Values)
        {
            string pair = types.CSharp(type);
            string pairType = types.TypeOf(type);
            WrapperRequest value = request.PairValue;
            foreach(ClosedDefinition candidate in model.Definitions.Where(d => IsPairCandidate(d, request) && keys.Any(k => Matches(k, d.Key))))
            {
                string key = KeyNames.Expression(candidate.Key!);
                bool conditional = OpenCondition(writer, candidate, tags);

                // A value that is a Lazy or a Func comes from its own registration, which resolves the service
                string service = value.Deferred != DeferredKind.None ? string.Empty : TrackedServiceOf(types, writer, tracked, candidate, request.Core);
                string content = value.Deferred != DeferredKind.None
                    ? Required(types, PairValueType(type), key)
                    : WrapperExpression(types, PairValueType(type), value, service, cached: false, candidate.IsAsync);

                // The wrapper entry of the module creates an erased pair, boxed
                string created = types.IsErased(type) ? types.Wrap(type, $"{key}, {content}") : $"new {pair}({key}, {content})";
                writer.WriteLine($"{DescriptorExtensions}.Add(services, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.KeyedTransient({pairType}, {key}, static (sp, _) => {created}));");

                CloseCondition(writer, conditional);
            }
        }
    }

    /// <summary>
    /// The collections of pairs and the dictionaries that the dependency sites ask for: each type is registered as one
    /// Transient service, with the candidates of the assembly view, each with its own key (ServiceCollection.Output.spec,
    /// "Wrapper types and collections"). A collection of pairs is also registered as <c>IEnumerable</c>: MS.DI cannot
    /// collect a value type with NativeAOT. No key and <c>AnyKey</c> are registered without a key, and the
    /// <c>IEnumerable</c> also with <c>AnyKey</c> (ADR IocRewrite/0031). A dictionary key with more than one candidate
    /// throws when the method is called (see <see cref="DuplicateKeys"/>).
    /// </summary>
    private static void WriteKeyedRegistrations(TypeWriter types, SourceWriter writer, ServiceCollectionExtensionModel model, List<string> tracked, Dictionary<string, int> tags)
    {
        foreach((Func<string, string?, string> collection, WrapperRequest request, TypeRef valueType, KeyRef? key, TypeRef requested, bool anyKey) in KeyedDemands(types, model).Values)
        {
            ClosedDefinition[] candidates = KeyedCandidates(model.Definitions, request, key);
            bool conditional = candidates.Any(static d => d.IsConditional);
            string? registeredKey = anyKey ? AnyKey : key is null ? null : KeyNames.Expression(key);

            // The registration for AnyKey also answers each key that has no registration of its own, and a key with
            // another identity can be equal at run time: the generated code then compares the keys, as MS.DI does
            bool comparesKeys = candidates.Any(d => ComparesKey(d));
            if(!conditional && !comparesKeys)
            {
                string create = KeyedContent(types, writer, tracked, request, valueType, candidates, requested);
                if(registeredKey is null)
                {
                    writer.WriteLine($"{collection("AddTransient", null)}static sp => {create});");
                }
                else
                {
                    writer.WriteLine($"{collection("AddKeyedTransient", registeredKey)}static (sp, _) => {create});");
                }

                continue;
            }

            // The tags of the call decide the content (ServiceCollection.Output.spec, "Tags"): the factory delegate
            // captures the locals of the tags and adds a candidate that has tags only when one of them is selected
            WrapperRequest valueRequest = request.PairValue;
            (string? Condition, string Key, string Value)[] entries = [.. candidates.Select(d => (
                EntryCondition(d),
                KeyNames.Expression(d.Key!),
                WrapperExpression(types, valueType, valueRequest, TrackedServiceOf(types, writer, tracked, d, request.Core, tags), cached: d.Lifetime != Lifetime.Transient, d.IsAsync)))];
            string keyType = types.CSharp(request.KeyType!);
            string value = types.CSharp(valueType);
            bool dictionary = request.Shape == RequestShape.Dictionary;
            bool erased = types.IsErased(requested);
            if(registeredKey is null)
            {
                writer.WriteLine($"{collection("AddTransient", null)}sp =>");
            }
            else
            {
                writer.WriteLine($"{collection("AddKeyedTransient", registeredKey)}{(conditional ? string.Empty : "static ")}(sp, {(comparesKeys ? "key" : "_")}) =>");
            }

            writer.WriteLine('{');
            writer.Indentation++;
            if(anyKey)
            {
                writer.WriteLine($"bool all = global::System.Object.ReferenceEquals(key, {AnyKey});");
            }

            // An erased dictionary gets its pairs after erasure, and an erased collection of pairs gets each boxed pair
            // from the wrapper entry of the pair type: the wrapper entries of the module create them at the end
            if(dictionary && !erased)
            {
                writer.WriteLine($"global::System.Collections.Generic.Dictionary<{keyType}, {value}> result = new({entries.Length});");
            }
            else if(erased && !dictionary)
            {
                writer.WriteLine($"global::System.Collections.Generic.List<object> result = new({entries.Length});");
            }
            else
            {
                writer.WriteLine($"global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<{keyType}, {value}>> result = new({entries.Length});");
            }

            foreach((string? condition, string entryKey, string entryValue) in entries)
            {
                if(condition is not null)
                {
                    writer.WriteLine($"if({condition})");
                    writer.WriteLine('{');
                    writer.Indentation++;
                }

                if(dictionary && !erased)
                {
                    writer.WriteLine($"result.Add({entryKey}, {entryValue});");
                }
                else if(erased && !dictionary)
                {
                    writer.WriteLine($"result.Add({types.Wrap(WrapperRequest.ElementOf(requested)!, $"{entryKey}, {entryValue}")});");
                }
                else
                {
                    writer.WriteLine($"result.Add(new global::System.Collections.Generic.KeyValuePair<{keyType}, {value}>({entryKey}, {entryValue}));");
                }

                if(condition is not null)
                {
                    writer.Indentation--;
                    writer.WriteLine('}');
                    writer.WriteLine();
                }
            }

            if(erased)
            {
                writer.WriteLine($"return {(dictionary ? types.Wrap(requested, "result.ToArray()") : types.WrapEnumerable(WrapperRequest.ElementOf(requested)!, "result.ToArray()"))};");
            }
            else
            {
                writer.WriteLine(dictionary ? "return result;" : "return result.ToArray();");
            }
            writer.Indentation--;
            writer.WriteLine("});");

            bool ComparesKey(ClosedDefinition candidate) => anyKey || (key is not null && !candidate.Key!.Equals(key));

            string? EntryCondition(ClosedDefinition candidate)
            {
                string? selected = KeyedCondition(candidate, candidates, request, tags);
                if(!ComparesKey(candidate))
                {
                    return selected;
                }

                string equal = $"{(anyKey ? "all || " : string.Empty)}global::System.Object.Equals(key, {KeyNames.Expression(candidate.Key!)})";
                return selected is null ? equal : $"({equal}) && ({selected})";
            }
        }
    }

    /// <summary>
    /// The messages of the dictionary keys that have more than one candidate, one for each service type and key. The
    /// method throws them before it registers anything (ServiceCollection.Output.spec, "Checks").
    /// </summary>
    private static List<(string? Condition, string Message)> DuplicateKeys(TypeWriter types, ServiceCollectionExtensionModel model, Dictionary<string, int> tags)
    {
        List<(string? Condition, string Message)> messages = [];
        HashSet<(TypeRef, string)> reported = [];
        foreach((_, WrapperRequest request, _, KeyRef? key, _, _) in KeyedDemands(types, model).Values.Where(static d => d.Request.Shape == RequestShape.Dictionary))
        {
            ClosedDefinition[] candidates = KeyedCandidates(model.Definitions, request, key, sameIdentity: true);
            foreach(IGrouping<string, ClosedDefinition> duplicate in candidates
                .GroupBy(static d => d.Key!.Canonical)
                .Where(g => g.Count() > 1 && reported.Add((request.Core, g.Key))))
            {
                // A derived registration that has a suppressor has the name of the suppressor, so the message marks it
                string message = $"Dictionary of '{TypeNames.Display(request.Core)}' has more than one registration for key '{KeyNames.Display(duplicate.First().Key!)}': {string.Join(", ", duplicate.Select(static d => d.SuppressorTags is null ? KeyNames.Definition(d) : $"{KeyNames.Definition(d)} (derived registration)"))}.";
                foreach(IGrouping<bool, ClosedDefinition> rivals in Rivals(duplicate))
                {
                    // Two candidates without a condition always collide. One of them collides with each selected candidate
                    // that has a condition. With none, two candidates that have a condition must both be selected
                    string[] conditions = [.. rivals.Select(d => KeyedCondition(d, candidates, request, tags)).OfType<string>()];
                    string? condition = (rivals.Count() - conditions.Length) switch
                    {
                        >= 2 => null,
                        1 => string.Join(" || ", conditions),
                        _ => $"{string.Join(" + ", conditions.Select(static c => $"({c} ? 1 : 0)"))} > 1",
                    };
                    messages.Add((condition, message));
                }
            }
        }

        return messages;
    }

    /// <summary>
    /// The candidates of a collection of pairs or a dictionary: all of them for no key. For a key, those with the same
    /// key, and those whose key can be equal at run time when <paramref name="sameIdentity"/> is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// In a dictionary, a concrete registration wins over the derived registrations of the same key (Analysis.Model.spec,
    /// "Multiple services"). Only a concrete registration without tags is always there, so only it drops them. A
    /// concrete registration with tags gives them a condition (see <see cref="KeyedCondition"/>).
    /// </remarks>
    private static ClosedDefinition[] KeyedCandidates(ImmutableEquatableArray<ClosedDefinition> definitions, WrapperRequest request, KeyRef? key, bool sameIdentity = false)
    {
        ClosedDefinition[] candidates = [.. definitions.Where(d => IsPairCandidate(d, request) && (key is null || (sameIdentity ? d.Key!.Equals(key) : Matches(key, d.Key))))];
        if(request.Shape != RequestShape.Dictionary || !candidates.Any(static d => d.IsDerived))
        {
            return candidates;
        }

        HashSet<string> concrete = [.. candidates.Where(static d => d is { IsDerived: false, HasTags: false }).Select(static d => d.Key!.Canonical)];
        return [.. candidates.Where(d => !d.IsDerived || !concrete.Contains(d.Key!.Canonical))];
    }

    /// <summary>
    /// The registered types of the collections of pairs and the dictionaries that the dependency sites ask for, with the
    /// key of the registration (<see langword="null"/> for no key and <c>AnyKey</c>), ordered by type and key.
    /// </summary>
    /// <remarks>
    /// <c>Collection</c> is the start of the registration (see <see cref="Add(TypeWriter, string, TypeRef, string?)"/>).
    /// <c>Requested</c> is the type that the dependency site asks for: an erased one is created with its wrapper entry.
    /// <c>AnyKey</c> is the second registration of an <c>IEnumerable</c> without a key, for a request with <c>AnyKey</c>.
    /// </remarks>
    private static SortedDictionary<string, (Func<string, string?, string> Collection, WrapperRequest Request, TypeRef ValueType, KeyRef? Key, TypeRef Requested, bool AnyKey)> KeyedDemands(TypeWriter types, ServiceCollectionExtensionModel model)
    {
        SortedDictionary<string, (Func<string, string?, string> Collection, WrapperRequest Request, TypeRef ValueType, KeyRef? Key, TypeRef Requested, bool AnyKey)> demands = new(StringComparer.Ordinal);
        foreach((TypeRef requested, KeyRef? requestedKey, bool site) in Requests(model))
        {
            if(WrapperRequest.Parse(requested) is { IsKeyedCollection: true } request)
            {
                KeyRef? key = requestedKey is { IsAnyKey: false } specified ? specified : null;

                // A dictionary with a duplicate key is invalid. A resolve call for it is ignored (Analysis.Model.spec,
                // "Sources of demands"), so it does not make the method throw
                if(!site && request.Shape == RequestShape.Dictionary && DuplicateKeyReason(model.Definitions, request, key) is not null)
                {
                    continue;
                }

                TypeRef valueType = PairValueType(requested);
                bool erased = types.IsErased(requested);

                // The sort name of an erased type is the call of its type entry, which is unique
                (string Name, Func<string, string?, string> Add, bool Enumerable)[] registered = [(erased ? types.TypeOf(requested) : types.CSharp(requested), (method, k) => Add(types, method, requested, k), false)];
                if(request.Shape != RequestShape.Dictionary)
                {
                    TypeRef element = WrapperRequest.ElementOf(requested)!;
                    string enumerable = $"global::System.Collections.Generic.IEnumerable<{types.CSharp(element)}>";
                    registered = [.. registered, (erased ? types.EnumerableOf(element) : enumerable, (method, k) => Add(method, erased, enumerable, types.EnumerableOf(element), k), true)];
                }

                foreach((string name, Func<string, string?, string> add, bool isEnumerable) in registered)
                {
                    demands[$"{name}|{KeyRef.CanonicalOf(key)}"] = (add, request, valueType, key, requested, false);
                    if(isEnumerable && key is null)
                    {
                        demands[$"{name}|{Analysis.ErrorNode.AnyKey}"] = (add, request, valueType, null, requested, true);
                    }
                }
            }
        }

        return demands;
    }

    /// <summary>
    /// The expression of a collection of pairs (an array) or a dictionary: each candidate with its own key. A value that is
    /// a wrapper is created around the service, as for the element of a collection of wrappers.
    /// </summary>
    /// <param name="requested">The type that the dependency site asks for: an erased one is created with its wrapper entry.</param>
    private static string KeyedContent(TypeWriter types, SourceWriter writer, List<string> tracked, WrapperRequest request, TypeRef valueType, ClosedDefinition[] candidates, TypeRef requested)
    {
        string keyType = types.CSharp(request.KeyType!);
        string value = types.CSharp(valueType);
        WrapperRequest valueRequest = request.PairValue;
        string[] entries = [.. candidates.Select(d =>
            $"{KeyNames.Expression(d.Key!)}, {WrapperExpression(types, valueType, valueRequest, TrackedServiceOf(types, writer, tracked, d, request.Core), cached: d.Lifetime != Lifetime.Transient, d.IsAsync)}")];
        string pair = $"global::System.Collections.Generic.KeyValuePair<{keyType}, {value}>";
        string dictionary = $"global::System.Collections.Generic.Dictionary<{keyType}, {value}>";
        if(types.IsErased(requested))
        {
            // The wrapper entries of the module create the erased dictionary or the array of the erased pairs
            TypeRef element = WrapperRequest.ElementOf(requested) ?? requested;
            return request.Shape == RequestShape.Dictionary
                ? types.Wrap(requested, entries.Length == 0 ? $"global::System.Array.Empty<{pair}>()" : $"new {pair}[] {{ {string.Join(", ", entries.Select(e => $"new {pair}({e})"))} }}")
                : types.WrapEnumerable(element, entries.Length == 0 ? "global::System.Array.Empty<object>()" : $"new object[] {{ {string.Join(", ", entries.Select(e => types.Wrap(element, e)))} }}");
        }

        return (request.Shape == RequestShape.Dictionary, candidates.Length) switch
        {
            (true, 0) => $"new {dictionary}()",
            (true, var count) => $"new {dictionary}({count}) {{ {string.Join(", ", entries.Select(static e => $"{{ {e} }}"))} }}",
            (false, 0) => $"global::System.Array.Empty<{pair}>()",
            _ => $"new {pair}[] {{ {string.Join(", ", entries.Select(e => $"new {pair}({e})"))} }}",
        };
    }

    /// <summary>
    /// The expression of a collection of pairs or a dictionary at a dependency site: the registered type, without a key
    /// for no key and <c>AnyKey</c>. It is never missing, so an optional one is resolved the same way.
    /// </summary>
    private static string KeyedArgument(TypeWriter types, TypeRef type, KeyRef? key)
        => Required(types, type, key is null or { IsAnyKey: true } ? null : KeyNames.Expression(key));

    /// <summary>
    /// The array of the elements that MS.DI collects. A <c>Task&lt;S&gt;</c> wraps each service <c>S</c>.
    /// </summary>
    /// <param name="type">The collection type.</param>
    /// <param name="request">The collection type, taken apart by the grammar.</param>
    /// <param name="key">The expression of the key, or <see langword="null"/>.</param>
    private static string Elements(TypeWriter types, TypeRef type, WrapperRequest request, string? key, bool isAsync)
    {
        // With an asynchronous candidate, the tasks come from the stand-ins (ServiceCollection.Output.spec, "Asynchronous closed definitions")
        if(IsTaskElement(request) && isAsync && types.IsErased(request.Core))
        {
            // The stand-ins of an erased S are collected by the Type of their collection, and read through IIocTask
            string erasedStandIns = key is null
                ? $"{Provider}.GetRequiredService(sp, {types.StandInsOf(request.Core)})"
                : $"{KeyedProvider}.GetRequiredKeyedService(sp, {types.StandInsOf(request.Core)}, {key})";
            return types.WrapEnumerable(WrapperRequest.ElementOf(type)!, $"global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select((global::System.Collections.Generic.IEnumerable<{TaskInterface}>){erasedStandIns}, static s => (object)s.Task))");
        }

        if(IsTaskElement(request) && isAsync)
        {
            string standIn = $"{StandIn}<{types.CSharp(request.Core)}>";
            string standIns = key is null ? $"{Provider}.GetServices<{standIn}>(sp)" : $"{KeyedProvider}.GetKeyedServices<{standIn}>(sp, {key})";
            return $"global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select({standIns}, static s => s.Task))";
        }

        if(!IsTaskElement(request))
        {
            return ArrayOfAll(types, WrapperRequest.ElementOf(type)!, key);
        }

        string all = All(types, request.Core, key);
        if(types.IsErased(request.Core))
        {
            // Each synchronous service of an erased S is a completed task that the wrapper entry of Task<S> creates
            string tasks = $"global::System.Linq.Enumerable.Select(global::System.Linq.Enumerable.Cast<object>((global::System.Collections.IEnumerable){all}), static s => (object){types.WrapTask(request.Core, $"{TaskType}.FromResult<object>(s)")})";
            return types.WrapEnumerable(WrapperRequest.ElementOf(type)!, $"global::System.Linq.Enumerable.ToArray({tasks})");
        }

        return $"global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select({all}, static s => global::System.Threading.Tasks.Task.FromResult(s)))";
    }

    /// <summary>A requested collection whose element is the service itself or a wrapper of it, or <see langword="null"/>.</summary>
    private static WrapperRequest? Collection(TypeRef type) => WrapperRequest.Parse(type) is { IsSimpleCollection: true } request ? request : null;

    /// <summary>Whether the element of a collection is <c>Task&lt;S&gt;</c>, which has no registration.</summary>
    private static bool IsTaskElement(WrapperRequest request) => request is { IsTask: true, Deferred: DeferredKind.None };

    /// <summary>
    /// The expression of a collection. It is never missing, so an optional one is resolved the same way (Analysis.Model.spec,
    /// "Multiple services").
    /// </summary>
    private static string CollectionArgument(TypeWriter types, TypeRef type, WrapperRequest request, KeyRef? key, Providers providers)
    {
        if(type is NamedTypeRef { MetadataName: WrapperRequest.Enumerable } && !IsTaskElement(request))
        {
            return All(types, WrapperRequest.ElementOf(type)!, key is null ? null : KeyNames.Expression(key));
        }

        if(key is { IsAnyKey: true })
        {
            return Elements(types, type, request, KeyNames.Expression(key), AsyncSource(providers.Async, request.Core, key).IsAsync);
        }

        return Required(types, type, key is null ? null : KeyNames.Expression(key));
    }

    /// <summary>
    /// The expression of a <c>Lazy</c>, <c>Func</c> or <c>Task</c> that the dependency site creates itself, or
    /// <see langword="null"/> when it resolves a registered wrapper. A <c>Task&lt;S&gt;</c> is never registered. A
    /// <c>Lazy&lt;S&gt;</c> or <c>Func&lt;S&gt;</c> whose <c>S</c> has no candidate in the assembly view is created when no
    /// registration of it exists (ServiceCollection.Output.spec, "Dependency resolution"; ADR IocRewrite/0012). Inside the
    /// wrapper, an optional site resolves <c>S</c> with <c>GetService</c>, so the value can be <see langword="null"/> (the
    /// default value for a value type).
    /// </summary>
    private static string? WrapperArgument(TypeWriter types, ClosedDefinition owner, Dependency parameter, int index, Providers providers)
    {
        if(WrapperRequest.Parse(parameter.Type) is not { IsSingleWrapper: true } request)
        {
            return null;
        }

        KeyRef? key = parameter.KeyIn(owner);
        if(request.Deferred != DeferredKind.None && providers.Always.ContainsKey((request.Core, KeyRef.CanonicalOf(key))))
        {
            return null;
        }

        // With an asynchronous candidate, the Task<S> comes from the stand-in. An optional site gets null when it is missing
        string core = types.CSharp(request.Core);
        (bool isAsync, string? equal) = request.IsTask ? AsyncSource(providers.Async, request.Core, key) : (false, null);
        string standIn = !isAsync && equal is null ? string.Empty : types.IsErased(request.Core) ? (key, parameter.Optional) switch
        {
            // The stand-in of an erased S is resolved by the Type of its type entry and read through IIocTask
            (null, OptionalMode.Required) => $"(({TaskInterface}){Provider}.GetRequiredService(sp, {types.StandInOf(request.Core)})).Task",
            (null, _) => $"(sp.GetService({types.StandInOf(request.Core)}) as {TaskInterface})?.Task!",
            (_, OptionalMode.Required) => $"(({TaskInterface}){KeyedProvider}.GetRequiredKeyedService(sp, {types.StandInOf(request.Core)}, {KeyNames.Expression(key)})).Task",
            _ => $"({KeyedProvider}.GetKeyedService(sp, {types.StandInOf(request.Core)}, {KeyNames.Expression(key)}) as {TaskInterface})?.Task!",
        }
        : (key, parameter.Optional) switch
        {
            (null, OptionalMode.Required) => $"{Provider}.GetRequiredService<{StandIn}<{core}>>(sp).Task",
            (null, _) => $"{Provider}.GetService<{StandIn}<{core}>>(sp)?.Task!",
            (_, OptionalMode.Required) => $"{KeyedProvider}.GetRequiredKeyedService<{StandIn}<{core}>>(sp, {KeyNames.Expression(key)}).Task",
            _ => $"{KeyedProvider}.GetKeyedService<{StandIn}<{core}>>(sp, {KeyNames.Expression(key)})?.Task!",
        };
        string service = isAsync ? standIn : (key, parameter.Optional) switch
        {
            (null, OptionalMode.Required) => Required(types, request.Core),
            // The generic GetService<T>() throws for a value type without a registration
            (null, _) => ContainerEmitter.OptionalValue(types, $"sp.GetService({types.TypeOf(request.Core)})", request.Core, $"w{index}"),
            (_, OptionalMode.Required) => Required(types, request.Core, KeyNames.Expression(key)),
            _ => ContainerEmitter.OptionalValue(types, $"{KeyedProvider}.GetKeyedService(sp, {types.TypeOf(request.Core)}, {KeyNames.Expression(key)})", request.Core, $"w{index}"),
        };
        if(equal is not null)
        {
            string completed = $"{TaskType}.FromResult<{core}>({service})";
            service = $"({equal} ? {standIn} : {(types.IsErased(request.Core) ? types.WrapTask(request.Core, completed) : completed)})";
            isAsync = true;
        }

        string created = WrapperExpression(types, parameter.Type, request, service, cached: false, isAsync);
        if(request.Deferred == DeferredKind.None)
        {
            return created;
        }

        if(types.IsErased(parameter.Type))
        {
            return key is null
                ? $"sp.GetService({types.TypeOf(parameter.Type)}) ?? {created}"
                : $"{KeyedProvider}.GetKeyedService(sp, {types.TypeOf(parameter.Type)}, {KeyNames.Expression(key)}) ?? {created}";
        }

        string type = types.CSharp(parameter.Type);
        return key is null
            ? $"{Provider}.GetService<{type}>(sp) ?? {created}"
            : $"{KeyedProvider}.GetKeyedService<{type}>(sp, {KeyNames.Expression(key)}) ?? {created}";
    }

    /// <summary>
    /// The argument types of the <c>Func&lt;A1, ..., An, S&gt;</c> that the method registers for a closed definition, with
    /// their mapping. <c>Func&lt;A..., S&gt;</c> and <c>Func&lt;A..., Task&lt;S&gt;&gt;</c> share one creation method.
    /// </summary>
    private static (ImmutableEquatableArray<TypeRef> Arguments, ImmutableEquatableArray<int> Mapping)[] FuncsWithArguments(ClosedDefinition definition, Dictionary<string, List<WrapperDemand>> demands)
    {
        SortedDictionary<string, (ImmutableEquatableArray<TypeRef>, ImmutableEquatableArray<int>)> funcs = new(StringComparer.Ordinal);
        foreach(TypeRef serviceType in definition.ServiceTypes)
        {
            if(!demands.TryGetValue(serviceType.CanonicalString, out List<WrapperDemand>? list))
            {
                continue;
            }

            foreach(WrapperDemand demand in list.Where(d => d.Matches(definition.Key)))
            {
                if(WrapperRequest.Parse(demand.Wrapper) is { IsSingleFuncWithArguments: true } request && request.Map(definition, out ImmutableEquatableArray<int> mapping) is null)
                {
                    funcs[string.Join(",", request.FuncArguments.Select(static a => a.CanonicalString))] = (request.FuncArguments, mapping);
                }
            }
        }

        return [.. funcs.Values];
    }

    /// <summary>
    /// The creation of a closed definition for a <c>Func&lt;A1, ..., An, S&gt;</c>: each mapped constructor parameter takes
    /// the argument of the caller, and <c>sp</c> supplies the other dependencies (ServiceCollection.Output.spec, "Wrapper
    /// types and collections").
    /// </summary>
    private static void WriteCreateWith(TypeWriter types, SourceWriter writer, ClosedDefinition definition, ImmutableEquatableArray<TypeRef> arguments, ImmutableEquatableArray<int> mapping, Providers providers)
    {
        int[] map = [.. mapping];
        writer.WriteLine($"private static {(definition.HasAsyncCreation ? "async " : string.Empty)}{CreatedType(types, definition)} {GeneratedNames.For("__CreateWith_", definition, arguments)}(global::System.IServiceProvider sp, {string.Join(", ", arguments.Select((a, i) => $"{types.CSharp(a)} a{i}"))})");
        writer.WriteLine('{');
        writer.Indentation++;
        void Create()
            => CreationWriter.Write(
                types,
                writer,
                definition,
                declare: true,
                i => Array.IndexOf(map, i) is var a and >= 0 ? $"a{a}" : Argument(types, definition, definition.Dependencies[i], i, providers),
                (i, member) => Assignment(types, definition, i, member, providers),
                definition.Disposal != Disposal.None,
                i => Array.IndexOf(map, i) is var a and >= 0 ? EntryArgument.Supplied($"a{a}") : EntryOptional(types, definition, i, providers));
        if(definition.IsAsync && !definition.HasAsyncCreation)
        {
            ContainerEmitter.WriteCompletedCreation(types, writer, definition, Create);
        }
        else
        {
            Create();
            writer.WriteLine("return instance;");
        }

        writer.Indentation--;
        writer.WriteLine('}');
    }

    private static void WriteCreate(TypeWriter types, SourceWriter writer, ClosedDefinition definition, Providers providers)
    {
        writer.WriteLine($"private static {(definition.HasAsyncCreation ? "async " : string.Empty)}{CreatedType(types, definition)} {GeneratedNames.For("__Create_", definition)}(global::System.IServiceProvider sp)");

        // Only a decorator is asynchronous: the instance is created synchronously and gives a completed task
        if(definition.IsAsync && !definition.HasAsyncCreation)
        {
            writer.WriteLine('{');
            writer.Indentation++;
            ContainerEmitter.WriteCompletedCreation(types, writer, definition, () => CreationWriter.Write(
                types,
                writer,
                definition,
                declare: true,
                i => Argument(types, definition, definition.Dependencies[i], i, providers),
                (i, member) => Assignment(types, definition, i, member, providers),
                definition.Disposal != Disposal.None,
                i => EntryOptional(types, definition, i, providers)));
            writer.Indentation--;
            writer.WriteLine('}');
            return;
        }

        // An imported closed definition calls the construction entry of its module (ServiceCollection.Output.spec,
        // "Creation method"; Module.Output.spec, "How the importer uses entries"). Its optional dependencies are a flag and a value
        if(definition.Creation is not SourceCreation { Members.Length: 0 } creation)
        {
            writer.WriteLine('{');
            writer.Indentation++;
            CreationWriter.Write(
                types,
                writer,
                definition,
                declare: true,
                i => Argument(types, definition, definition.Dependencies[i], i, providers),
                (i, member) => Assignment(types, definition, i, member, providers),
                definition.Disposal != Disposal.None,
                i => EntryOptional(types, definition, i, providers));
            writer.WriteLine("return instance;");
            writer.Indentation--;
            writer.WriteLine('}');
            return;
        }

        ImmutableEquatableArray<Dependency> parameters = creation.ConstructorParameters;
        string head = CreationWriter.Head(types, definition);
        string close = CreationWriter.Close(definition);
        if(parameters.Length == 0)
        {
            writer.Indentation++;
            writer.WriteLine($"=> {head}{close};");
            writer.Indentation--;
            return;
        }

        // A parameter by reference gets a local variable, passed with "in". This needs a block body
        bool hasLocals = parameters.Any(static p => p.ByReference);
        if(hasLocals)
        {
            writer.WriteLine('{');
            writer.Indentation++;
            for(int i = 0; i < parameters.Length; i++)
            {
                if(parameters[i].ByReference)
                {
                    writer.WriteLine($"{types.CSharp(parameters[i].Type)} arg{i} = {Argument(types, definition, parameters[i], i, providers)};");
                }
            }

            writer.WriteLine($"return {head}");
        }
        else
        {
            writer.Indentation++;
            writer.WriteLine($"=> {head}");
        }

        writer.Indentation++;
        for(int i = 0; i < parameters.Length; i++)
        {
            bool last = i == parameters.Length - 1;
            if(parameters[i].ByReference)
            {
                writer.WriteLine($"in arg{i}{(last ? close : ",")}{(last ? ";" : string.Empty)}");
            }
            else
            {
                writer.WriteLine($"{Argument(types, definition, parameters[i], i, providers)}{(last ? close : ",")}{(last ? ";" : string.Empty)}");
            }
        }

        writer.Indentation -= 2;
        if(hasLocals)
        {
            writer.WriteLine('}');
        }
    }

    /// <summary>
    /// The assignment of an injected field or property. A member that keeps its initializer is assigned only when the
    /// provider returns a service (ServiceCollection.Output.spec, "Dependency resolution"). A collection and a wrapper that
    /// the site creates itself are always assigned.
    /// </summary>
    private static string Assignment(TypeWriter types, ClosedDefinition owner, int index, string member, Providers providers)
    {
        Dependency dependency = owner.Dependencies[index];
        if(dependency.Optional != OptionalMode.KeepInitializer || Collection(dependency.Type) is not null || WrapperRequest.Parse(dependency.Type) is { IsKeyedCollection: true })
        {
            return $"instance.{member} = {Argument(types, owner, dependency, index, providers)};";
        }

        if(WrapperArgument(types, owner, dependency, index, providers) is { } wrapper)
        {
            return $"instance.{member} = {wrapper};";
        }

        KeyRef? key = dependency.KeyIn(owner);
        return key is null && !dependency.IsValueType && !types.IsErased(dependency.Type)
            ? $"if({Provider}.GetService<{types.CSharp(dependency.Type)}>(sp) is {{ }} v{index}) instance.{member} = v{index};"
            : ContainerEmitter.KeepInitializer(types, ContainerEmitter.FallbackGet(types, "sp", dependency, key), dependency, index, member);
    }

    /// <summary>The expression that resolves the argument of <paramref name="parameter"/> (ServiceCollection.Output.spec, "Dependency resolution").</summary>
    /// <param name="owner">The closed definition that owns the parameter, for <c>InheritKey</c> and <c>[ServiceKey]</c>.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="index">The index of the parameter, for the name of a pattern variable.</param>
    /// <param name="providers">The providers of each service type in the assembly view.</param>
    private static string Argument(TypeWriter types, ClosedDefinition owner, Dependency parameter, int index, Providers providers)
    {
        string type = types.CSharp(parameter.Type);
        if(parameter.KeyMode == SiteKeyMode.ServiceKey)
        {
            return owner.Key is null ? $"({type})({ContainerEmitter.DefaultValue(parameter)})" : ContainerEmitter.ServiceKeyArgument(owner.Key);
        }

        if(Collection(parameter.Type) is { } collection)
        {
            return CollectionArgument(types, parameter.Type, collection, parameter.KeyIn(owner), providers);
        }

        if(WrapperRequest.Parse(parameter.Type) is { IsKeyedCollection: true })
        {
            return KeyedArgument(types, parameter.Type, parameter.KeyIn(owner));
        }

        if(WrapperArgument(types, owner, parameter, index, providers) is { } wrapper)
        {
            return wrapper;
        }

        // A keyed dependency uses the keyed methods of the provider, as the fallback provider of a container does
        if(parameter.KeyIn(owner) is { } key)
        {
            return ContainerEmitter.FallbackArgument(types, "sp", parameter, index, key);
        }

        if(BuiltInServices.IsServiceProvider(parameter.Type))
        {
            return "sp";
        }

        switch(parameter.Optional)
        {
            case not OptionalMode.Required when types.IsErased(parameter.Type):
                // Only an entry of an imported definition takes an erased type, and it gets an optional dependency with
                // a flag (EntryOptional)
                return ContainerEmitter.FallbackArgument(types, "sp", parameter, index, null);
            case OptionalMode.Default when parameter.IsValueType:
                // The generic GetService<X>() throws for a value type without a registration. A pattern cannot use
                // Nullable<U>, so the test is on U and the conversion to U? is implicit
                string test = parameter.Type is NamedTypeRef { MetadataName: "System.Nullable`1", Arguments: [TypeRef underlying] } ? types.CSharp(underlying) : type;
                return $"sp.GetService(typeof({type})) is {test} v{index} ? ({type})v{index} : ({type})({ContainerEmitter.DefaultValue(parameter)})";
            case OptionalMode.Default when ContainerEmitter.IsNullDefault(parameter):
                // The parameter type can be non-nullable (IRepo repo = null!), so the result has "!"
                return $"{Provider}.GetService<{type}>(sp)!";
            case OptionalMode.Default:
                return $"{Provider}.GetService<{type}>(sp) ?? ({type})({ContainerEmitter.DefaultValue(parameter)})";
            default:
                return Required(types, parameter.Type);
        }
    }

    /// <summary>
    /// The argument of an optional dependency of an imported closed definition (ServiceCollection.Output.spec,
    /// "Dependency resolution"): the service that <c>sp</c> returns, supplied only when it is not <see langword="null"/>.
    /// A collection, a wrapper that the site creates, and an <c>IServiceProvider</c> without a key are always supplied.
    /// The caller supplies a parameter that a <c>Func&lt;A..., T&gt;</c> maps.
    /// </summary>
    private static EntryArgument EntryOptional(TypeWriter types, ClosedDefinition owner, int index, Providers providers)
    {
        Dependency dependency = owner.Dependencies[index];

        // An optional [ServiceKey] parameter of a decorator gets the key of the definition, if it has one
        if(dependency.KeyMode == SiteKeyMode.ServiceKey)
        {
            return owner.Key is null ? EntryArgument.Missing : EntryArgument.Supplied(Argument(types, owner, dependency, index, providers));
        }

        KeyRef? key = dependency.KeyIn(owner);
        if(Collection(dependency.Type) is not null
            || WrapperRequest.Parse(dependency.Type) is { IsKeyedCollection: true }
            || WrapperArgument(types, owner, dependency, index, providers) is not null
            || (key is null && BuiltInServices.IsServiceProvider(dependency.Type)))
        {
            return EntryArgument.Supplied(Argument(types, owner, dependency, index, providers));
        }

        return EntryArgument.FromProvider(ContainerEmitter.FallbackGet(types, "sp", dependency, key));
    }

    private static void WriteGet(TypeWriter types, SourceWriter writer, ClosedDefinition definition)
    {
        string implementation = CreatedType(types, definition);
        writer.WriteLine();
        writer.WriteLine($"private static {implementation} {GeneratedNames.For("__Get_", definition)}(global::System.IServiceProvider sp)");
        writer.Indentation++;
        writer.WriteLine($"=> {KeyedProvider}.GetRequiredKeyedService<{Holder}<{implementation}>>(sp, {GeneratedNames.For("__k_", definition)}).Value;");
        writer.Indentation--;
    }
}
