# Analysis model of the dependency graph

> Parent document: [Constitution](../Constitution.md). If this document and the constitution disagree, the constitution wins.

The key words MUST, MUST NOT, SHOULD, SHOULD NOT, and MAY in this document are to be interpreted as described in BCP 14 (RFC 2119, RFC 8174) when, and only when, they appear in all capitals.

## Overview

The three outputs (container, module output, service collection extension) and all IoC semantic diagnostics share one analysis result. This document defines that analysis:

- How the model represents types.
- How declarations merge into instance definitions.
- How the generator closes open generics.
- How the generator resolves dependencies.
- Which checks run at which level.
- The **construction plan** that each output receives.

```mermaid
flowchart TD
    A[Attributes and types<br/>Annotations.spec] --> B[Declarations]
    M[Imported module info<br/>Module.Output.spec, Module.Json.spec] --> C
    B --> C[Instance definitions]
    C --> V1[Assembly view]
    C --> V2[Container view × N]
    V1 --> K1[Close → resolve → definite check]
    V2 --> K2[Close → resolve → full check]
    K1 --> P1[Module output]
    K1 --> P2["Service collection extension"]
    K2 --> P3[Container]
    K1 & K2 --> D[Diagnostics]
```

## Type model

The analysis model does not store Roslyn symbols. A **type reference** represents a type. A type reference is a value that can be compared.

| Kind | Content |
| --- | --- |
| Named type | The simple name of the assembly that defines the type, the full metadata name (nested types are separated by `+`, and the name includes `` `n ``), the list of type arguments, and whether the type is accessible |
| Array | The type reference of the element, and the rank |
| Type parameter | An index |

- The list of type arguments is flat. The type arguments of the outer types of a nested generic come first, as in the CLR. The full metadata name of `Outer<int>.Inner<string>` is ``Outer`1+Inner`1``, and its type arguments are `[int, string]`.
- An unbound generic (`Handler<>`) is a named type without a list of type arguments.
- The index of a type parameter points into the flat list of type parameters of the declaration that owns it. An instance definition has only one owner of type parameters: the open generic implementation type, or the generic factory method. The type parameters of a decorator are a separate, independent range. They occur only in the dependencies of that decorator.
- The model cannot represent other kinds, such as pointers and function pointers. When such a type occurs at a dependency site, that dependency has no candidate, and the generator handles it as a missing dependency.

### Normalization

When the generator builds a type reference from a symbol, it normalizes the type by the rule that the run-time type decides (see [Dependency resolution](Semantics.spec.md#dependency-resolution)):

| Type in source code | Normalized to |
| --- | --- |
| Tuple (with element names) | The constructed type of `System.ValueTuple`. The names are dropped |
| Nullable annotation of a reference type | Dropped |
| `dynamic` | `System.Object` |
| `nint` / `nuint` | `System.IntPtr` / `System.UIntPtr` |
| `T?` (value type) | `System.Nullable<T>`, not changed |

### Accessibility

A named type is **accessible** if and only if its declared accessibility and the declared accessibility of each of its outer types are all `public`. A type parameter is always accessible. A complete type reference is accessible if and only if each node in it is accessible.

An internal type is always inaccessible, also when another assembly gets its internals through `InternalsVisibleTo`. A `protected` nested type is inaccessible too. Thus the signatures of the module output use no type through `InternalsVisibleTo`.

Accessibility has a meaning only across assemblies: for the signatures of the module output, and for whether the composition root can write a type.

A composition root (a container or a service collection extension) **can write** a type if and only if it can write each node of the type. It can write a named type when one of these conditions is true:

- The named type is accessible.
- The named type is a type of the assembly of the composition root.
- The named type is a type of another assembly that gives `InternalsVisibleTo` to the assembly of the composition root. The type and each of its outer types are `public`, `internal` or `protected internal`.

The composition root writes such a type directly. It erases only a type that it cannot write (see [Imported instance definitions](Container.Output.spec.md#imported-instance-definitions) in Container output). See [ADR IocRewrite/0035](../adr/0001_IocRewrite/0035_InternalsVisibleTo.md).

### Canonical string of a type

The canonical string is used for equality, for ordering, and for the hash in generated names.

| Kind | String |
| --- | --- |
| Named type | `[{Assembly}]{full metadata name}`. When the type has type arguments, `<{argument},{argument}>` follows |
| Array | `{element}[]`. A multidimensional array uses `[,]`, `[,,]` |
| Type parameter | `!{index}` |

Examples: ``[Mod]Mod.Handler`1<[App]App.Order>``, ``[System.Runtime]System.Collections.Generic.List`1<!0>[]``.

A canonical string is valid only inside one compilation. Types that go from one compilation to another (module info) use structured JSON. The importer resolves each accessible type again into a symbol of its own compilation, and then it builds the type reference. Thus a different assembly name that type forwarding causes does not change the comparison. See [How the importer resolves types](Module.Output.spec.md#how-the-importer-resolves-types).

## Instance definitions

### Identity

| Kind | Identity |
| --- | --- |
| Implementation type | The type reference of the implementation type + the key |
| Factory | The method (containing type, name, number of type parameters, list of parameter types with their ref kinds) + the key. A derived registration of a generic factory method also has its type arguments: `Create<int>` and `Create<string>` are two instance definitions |
| Instance | The member (containing type, name) + the key |

### Merging

Registration declarations in the same view that have the same identity merge into one instance definition:

- The service types are the union of the service types of the declarations.
- Lifetime, Decorators (an ordered list), and Tags (a set, the order does not count) MUST be fully equal. If they are not, the generator reports `SGIOC001` on each attribute that takes part in the merge, and it skips the complete instance definition.
- Merging occurs only inside one assembly. When the generator finds after import that two assemblies have an instance definition with the same identity, it reports `SGIOC205`. A derived registration that a module closes itself does not count. [Suppression](#suppression) decides it.

### Shape

| Shape | Condition | Example |
| --- | --- | --- |
| **Concrete registration** | The implementation type is non-generic or a closed generic. The factory is a non-generic method. An instance | `IntRepo`, `Handler<Foo>` |
| **Open registration** | The implementation type is an unbound generic. The factory is a generic method | `Repo<>`, `Create<T1, T2>` |
| **Derived registration** | The result of an open registration with type arguments substituted | `Repo<int>` from `Repo<>` |

An open registration is not a node of the dependency graph. It is only a template that produces derived registrations. The nodes of the dependency graph are the concrete registrations and the derived registrations. Together they are the **closed definitions**.

### Ordering

Every place that needs an order uses the same total order. These places are the element order of a collection, the registration order of the service collection extension, the order of generated members, and the order in which the generator goes through the worklist.

1. Derived registrations come first, and concrete registrations come after them.
2. Then by **sort name** (ordinal comparison):
   - For an implementation type, the sort name is its canonical string without all `[{Assembly}]` parts.
   - For a factory, the sort name is `{containing type}.{method name}({parameter type,...})`. The method name of a generic method ends with `` `n ``, where `n` is the number of its type parameters. A parameter that is passed by reference starts with `in `, `ref readonly `, `ref `, or `out `. Thus two overloads always have different sort names. For a derived registration of a generic method, `<{type argument},...>` follows the `` `n ``. Each parameter type then has the type arguments in place of the type parameters. An example is ``App.Factories.Create`1<System.Int32>(App.IValidator`1<System.Int32>)``.
   - For an instance, the sort name is `{containing type}.{member name}`.
   - The containing type and each parameter type are canonical strings without all `[{Assembly}]` parts, as for an implementation type.
3. Then by the canonical form of the key (ordinal comparison). No key is the empty string, which comes first.
4. If they are still equal, by the full canonical string (with the assembly). For a factory or an instance, this is the sort name written with the full canonical strings of the containing type and the parameter types.

The ordering does not use whether an instance definition comes from this assembly or from an imported module. Thus the order does not change with the structure of the imports. One result is that "this assembly overrides an imported module" does not exist. When more than one concrete registration provides the same service type, the container reports an ambiguity (`SGIOC401`). In the service collection extension, the registration that is last in the ordering wins. See [Registration order](ServiceCollection.Output.spec.md#registration-order).

## Views

A **view** is a set of instance definitions and a set of demands. It is the range in which the generator closes, resolves, and checks.

| View | Instance definitions | Demands | Tags |
| --- | --- | --- | --- |
| Assembly view | The definitions with the registration scope of this assembly, plus the definitions of the modules imported at the assembly scope (recursively) | The demands of this assembly, plus the demand lists of the imported modules | Not filtered |
| View of a normal container | The same as the assembly view | The same as above, plus the partial accessors of that container | Filtered by `IncludeTags` |
| View of an `ExplicitOnly` container | The definitions marked on that container, plus the definitions of the modules that it imports (recursively) | The demands of this assembly (`IocDiscoverAttribute` and resolve calls), its partial accessors, and the demand lists of the imported modules | Not filtered. All are included |

| Output | View used |
| --- | --- |
| Module output | Assembly view. It outputs only the definitions of this assembly. It closes only to find the types for which the module must generate entries itself |
| Service collection extension | Assembly view |
| Definite check | Assembly view |
| Container and full check | The view of that container |

### Tags

- Container view: the generator filters before it closes. A definition without tags stays. A definition with tags stays only when at least one of its tags is in `IncludeTags`.
- Assembly view: the generator does not filter. Tags are decided when the service collection extension runs. Thus each definition with tags is **conditional**: the analysis treats it as a definition that can exist or not exist. This has an effect on two things: suppression (see [Suppression](#suppression)) and definite edges (see [Definite edges](#definite-edges)). A derived registration that records a suppressor is conditional too: it exists only when the tags exclude the suppressor.

## Sources of demands

A **demand** is the statement that a type (with a key) needs to be resolvable. Demands are the only basis for closing open generics and for generating wrapper types.

| Source | Is it a dependency site? | Demand |
| --- | --- | --- |
| A dependency of a closed definition (constructor parameter, injected member, factory parameter, dependency of a decorator) | Yes | The requested type + the key |
| Partial accessor | Yes | The return type + the key |
| `IocDiscoverAttribute` | No | `Type` + the key |
| Resolve call | No | See below |

A demand that is not a dependency site causes no diagnostic of the dependency graph. A view generates only for the registrations that it has. When a demand has no matching registration in a view, the generator ignores it there. The generator also ignores a resolve call whose combination of wrapper types is invalid. When an output view has a candidate for a resolve call, but no output generates it, the generator reports a Warning (see [Resolve call that no output generates](#resolve-call-that-no-output-generates)). When no output generates the type of an `IocDiscoverAttribute`, the generator reports a Warning too (see [`IocDiscoverAttribute` that no output generates](#iocdiscoverattribute-that-no-output-generates)).

A dictionary in which one key has more than one candidate is invalid. `IocDiscoverAttribute` is an explicit setting: it has the rules of a dependency site for such a demand. A container reports `SGIOC404`, and the method of the service collection extension throws when the user calls it (see [Checks](ServiceCollection.Output.spec.md#checks)). The generator ignores a resolve call for such a dictionary, because it cannot know which provider the call targets. The call then gets no dictionary at run time. To get the error at compile time, the user adds an `IocDiscoverAttribute` for the same type.

The generated code cannot name a type of which a part is a `file` type, or a `private` or `protected` nested type. A resolve call can have such a part only in its core service type. When the part is in another place (the `TKey` of a dictionary or of a `KeyValuePair`, an argument of a `Func`), no registration names it, and the generator ignores the call. The rules for a demand with such a type are:

| Source | `private` or `protected` nested type | `file` type |
| --- | --- | --- |
| `IocDiscoverAttribute` | The generator generates as usual. The C# compiler reports the error in the generated code. | `SGIOC004` (`it uses a file type`). The generator ignores the attribute. |
| Resolve call | A view generates for the call only when it has a registration of the core service type. The generated code then names the type, and the C# compiler reports the error, the same as for a dependency site. Without such a registration, the generator ignores the call. | When closing derives a registration for the call from an open registration, the generator reports `SGIOC004` at the type of the call. This applies to the open registrations of the assembly view and of each `ExplicitOnly` container, and the generic constraints must fit. `{1}` of the message is the open registration. In all other cases the generator ignores the call. |

A demand for `Func<A..., T>` maps the constructor parameters of `T` the same as a dependency site does (see [Mapping of `Func<..., T>`](#mapping-of-func-t)). Thus a parameter that it maps is not a missing dependency in the resolver of `T`. The `Func` resolves the other parameters itself. When one of them has an error, a demand of `IocDiscoverAttribute` has the rules of a dependency site. The container reports the error. The generator ignores a resolve call for such a `Func` as a whole: the call also maps no parameter.

A key has three modes: **no key**, **specified key**, and **all keyed** (all registrations of that type that have a key). An all keyed demand can ask for one service or for one wrapper of it. It is then one demand for each key that a registration of that type has.

`IocDiscoverAttribute` is a demand and not a registration, so it has no registration scope. On each target that it can have, also an `ExplicitOnly` container class, it is a demand of the complete assembly, the same as a resolve call (see [ADR IocRewrite/0026](../adr/0001_IocRewrite/0026_DiscoverHasNoRegistrationScope.md)).

`IocDiscoverAttribute` is an explicit setting. The generator reports an error on the type argument, and ignores the attribute, when the `Type` can be a demand in no view:

| `Type` | Diagnostic |
| --- | --- |
| An unbound generic, or a type that contains one | `SGIOC004` (`it is an unbound generic type`) |
| A pointer or `void` | `SGIOC004` (`it is a pointer or void`) |
| A value type that is not a wrapper type | `SGIOC004` (`it is a value type`) |
| An invalid combination of wrapper types | `SGIOC304` |

In these messages of `SGIOC004`, `{1}` is `IocDiscover`. The key follows the rules in [Keys](Annotations.spec.md#keys). `KeyedService.AnyKey` gives all keyed. When the key is invalid, the generator reports the diagnostic of the key and ignores the attribute.

### Resolve calls

The syntax filter does not use the semantic model. It accepts an `InvocationExpressionSyntax` whose method name is one of `GetService`, `GetRequiredService`, `GetServices`, `GetKeyedService`, `GetRequiredKeyedService`, `GetKeyedServices`, and that has one of these shapes:

- A generic name with exactly one type argument.
- A non-generic name whose first or second argument is a `typeof(...)` expression. The second position is for the static form of an extension method, for example `ServiceProviderServiceExtensions.GetRequiredService(sp, typeof(T))`.

After the syntax filter, the generator uses the semantic model to confirm that the method is one of these:

- A member of `System.IServiceProvider`, `ISupportRequiredService`, or `IKeyedServiceProvider`.
- An extension method of `ServiceProviderServiceExtensions` or `ServiceProviderKeyedServiceExtensions`.
- A member of `IIocContainer`, or a member of a class marked with `IocContainerAttribute`.
- The method binding fails, but the type of the receiver is a class marked with `IocContainerAttribute`. The generator generates the strongly typed methods of the container, and they do not exist yet during analysis. In this case the generator decides from the name and the shape of the arguments only.
- The method binding fails for the static form of an extension method of `ServiceProviderServiceExtensions` or `ServiceProviderKeyedServiceExtensions`, and its provider argument has such a type. The container implements `IServiceProvider` in its generated part, so this call does not bind either. The generator then uses the parameters of the extension method that has the same number of parameters as the call has arguments.

| Call | Type of the demand | Key mode |
| --- | --- | --- |
| `GetService` / `GetRequiredService` | `T` | No key |
| `GetServices` | `IEnumerable<T>` | No key |
| `GetKeyedService` / `GetRequiredKeyedService` | `T` | From the key argument |
| `GetKeyedServices` | `IEnumerable<T>` | From the key argument |

The key argument gives the key mode:

- A compile-time constant that is `null` gives no key.
- Any other compile-time constant whose type can be a value key (see [Keys](Annotations.spec.md#keys)) gives a specified key.
- Any other argument gives all keyed. This includes `KeyedService.AnyKey`, a static field, and a constant whose type cannot be a value key. A symbol key can be equal to such a constant at run time. It also includes a constant whose type the generated code cannot name, for example a `private` nested enum.

`T` MUST be a concrete closed type. The generator ignores the call when `T` is a type parameter, contains a type parameter, or is an unbound generic. It also ignores the call when the service type argument of the non-generic form is not a direct `typeof()`. The service type argument is the argument of the parameter `serviceType`. The method can have no parameter `serviceType`, or the method binding can fail. The service type argument is then the argument with the name `serviceType`, or else the first argument.

The demands from resolve calls belong to the complete assembly. The generator writes them into the demand list of the module info.

### Resolve call that no output generates

A view ignores a resolve call in two kinds of cases:

- The view has no candidate for the core service type of the call. The call can target a provider that the generator does not see, for example a service of the framework. The generator reports nothing.
- The view has a candidate, but it does not generate the requested type. The call then gets no service from this output at run time. The generator does not know which provider the call targets, so it does not report the error of a dependency site.

A candidate is a registration of the view that provides the core service type of the call with a key that fits the key mode of the call. For a `KeyValuePair`, a collection of them, and a dictionary, the key type of the registration also matches `TKey`. An open registration is a candidate when one of its service type patterns matches the core service type and the type arguments fit the generic constraints. For an invalid combination of wrapper types, the core service type is the type inside all wrapper types.

The generator reports `SGIOC507` (Warning) for a resolve call when all of these conditions are true:

- The assembly has no class with `IocModuleAttribute`. The call can target the provider of an importer.
- At least one [output view](#open-registration-without-a-demand) has a candidate for the call.
- No output view with a candidate generates the requested type.

A view with a candidate does not generate the requested type in the cases of this table. The last column gives the reason in the message.

| Case | Container | Service collection extension | Reason |
| --- | --- | --- | --- |
| The combination of wrapper types is invalid | Does not generate | Does not generate | `it is not a supported combination of wrapper types` |
| A part that is not in the core service type is a type that the generated code cannot name (see [Sources of demands](#sources-of-demands)) | Does not generate | Does not generate | `the generated code cannot name '{type}'` |
| A dictionary has more than one candidate for one key | Does not generate | Does not generate | `key {key} has more than one registration: {candidates}` |
| `Func<A..., T>` breaks a rule of [Mapping of `Func<..., T>`](#mapping-of-func-t), for example `T` is not Transient | Does not generate | Does not generate when no candidate has a valid mapping | The reason of `SGIOC305` |
| `Func<A..., T>`, and `T` has more than one candidate | Does not generate | Generates | The reason of `SGIOC305` |
| `Func<A..., T>` cannot resolve another parameter of `T` | Does not generate without a fallback provider | Generates | `'{dependency site}' requires '{type}', which is not registered` |
| A wrapper of one service, and the service has more than one candidate | Does not generate | Generates | `{count} registrations provide '{type}': {candidates}` |
| `T` itself, a `KeyValuePair<TKey, T>`, or a wrapper of one service, which is not `Task<T>`, and a candidate is asynchronous | Does not generate | Does not generate when no candidate is synchronous | `'{candidate}' is initialized asynchronously: {cause}` |
| A collection, a collection of `KeyValuePair`, or a dictionary, whose element is not `Task<T>`, and a candidate is asynchronous | Does not generate | Generates with the synchronous candidates | `'{candidate}' is initialized asynchronously: {cause}` |
| `Task<T>` alone (a [documented difference](../Constitution.md#8-documented-differences-from-msdi)) | Generates | Does not generate | `the service collection extension never registers Task<T>` |
| A dictionary, or a collection type other than `IEnumerable<T>`, with all keyed (see [Output of a service collection extension](ServiceCollection.Output.spec.md#wrapper-types-and-collections)) | Generates | Does not generate | `the service collection extension does not register it for all keyed registrations, which the key of the call asks for` |

The generator reports the warning one time for each resolve call, at the requested type of the call: the type argument, or the type in `typeof()`. The message names the first output view that has a candidate, with its reason. The service collection extension comes first. The containers follow in the ordinal order of their full names. The warning does not change the generated code. See [ADR IocRewrite/0038](../adr/0001_IocRewrite/0038_DiscoveryThatGivesNothing.md).

### `IocDiscoverAttribute` that no output generates

`IocDiscoverAttribute` asks the outputs of this assembly to generate its type. When no output generates the type, a request for that type gets no result from these outputs. The usual causes are a wrong type, a wrong key, and a registration that the user removed.

An output view generates the type of a demand when a request for that type and key gets a result that the output supplies. An empty collection and an empty dictionary are results.

A view that has a candidate generates the type, with the exceptions of the table in [Resolve call that no output generates](#resolve-call-that-no-output-generates). The definition of a candidate is the same. A view that has no candidate generates the type only in the cases of this table:

| Requested type | Container | Service collection extension |
| --- | --- | --- |
| A built-in service without a key | Generates | Generates. MS.DI supplies it |
| `Lazy<T>`, `Func<T>`, or `Task<T>` of a built-in service without a key | Generates | Does not generate |
| `Lazy<T>`, `Func<T>`, or `Task<T>` of another `T` | Generates only with a fallback provider. The wrapper resolves `T` from it | Does not generate |
| A collection, a collection of `KeyValuePair`, or a dictionary | Generates. It is empty, or a collection has the services of the fallback provider | Generates. MS.DI supplies `IEnumerable<X>`, and the method registers each other type. The exception is a dictionary, or a collection type other than `IEnumerable<X>`, with all keyed (see the table of the resolve calls) |

In each other case, a view without a candidate does not generate the type. Examples are `T` itself, `Func<A..., T>`, and `KeyValuePair<TKey, T>`. A fallback provider or a registration of the user can supply `T` at run time. The attribute changes nothing there, so the view does not generate the type.

The generator reports `SGIOC508` (Warning) for an `IocDiscoverAttribute` of this assembly when all of these conditions are true:

- The assembly has no class with `IocModuleAttribute`. An importer can have a registration for the type.
- The assembly has at least one [output view](#open-registration-without-a-demand).
- No output view generates the type of the attribute.
- No container reports an Error for the demand of the attribute. A container reports `SGIOC404` for a dictionary with a duplicate key, and the error of the parameter for a `Func<A..., T>` that cannot resolve another parameter of `T` (see [Sources of demands](#sources-of-demands)).

An attribute can close an open registration and still get `SGIOC508`, because its own type is not a result. An example is `Task<T>` alone in an assembly that has only the service collection extension. The user then writes a type that is a result, for example `IEnumerable<Task<T>>`.

An attribute that the generator ignores because of a diagnostic of its own is not a demand, so it gets no `SGIOC508`. An attribute also gets no `SGIOC508` when a skipped instance definition provides its core service type with a key that fits. A skipped open registration counts when one of its service type patterns matches the core service type. That definition has its own Error (see [Diagnostics: Consequences](Diagnostics.spec.md#consequences)). A demand in the demand list of an imported module is not an attribute of this assembly, so the importer does not report it.

The message gives the reason of one output view. A view that has a candidate has the reason of the table in [Resolve call that no output generates](#resolve-call-that-no-output-generates). A view that has no candidate has one of these reasons:

| Case | Reason |
| --- | --- |
| `KeyValuePair<TKey, T>` alone, and the attribute has no key | `a KeyValuePair<TKey, T> alone needs the key of one registration, and the attribute has no key` |
| A container, and the key of the attribute can be equal to the key of a registration only at run time (see [Semantics: Keyed services](Semantics.spec.md#keyed-services)) | `no registration of '{type}' has this key at compile time; at run time it can be equal to the key of these registrations, which the container does not match: {registrations}` |
| A container, and a `Func<A..., T>` that gets `SGIOC305` at a dependency site | The reason of `SGIOC305` |
| The service collection extension, and a wrapper of a built-in service without a key | `'{type}' is a built-in service, and the service collection extension registers no wrapper of it` |
| The attribute asks for all keyed, and no registration of the core service type has a key | `no registration of '{type}' has a key` |
| Each other case | `no registration provides '{type}'` |

`{type}` is the core service type, with `(Key: {Key})` for a specified key. In the reason for all keyed in the table of the resolve calls, the word `call` is `attribute`.

The method of a service collection extension throws for a dictionary with a duplicate key when the user calls it (see [Checks](ServiceCollection.Output.spec.md#checks)). It has no Error at compile time. The attribute then gets `SGIOC508` with the reason of the duplicate key. The exception is an assembly with a container that reports `SGIOC404` for the attribute, or that generates the dictionary.

The generator reports the warning one time for each attribute, at the type argument of the attribute. The message names the first output view, with its reason. The service collection extension comes first. The containers follow in the ordinal order of their full names. The warning does not change the generated code.

An open registration that the attribute does not close can get `SGIOC506` at the same time, at its own attribute. See [ADR IocRewrite/0038](../adr/0001_IocRewrite/0038_DiscoveryThatGivesNothing.md).

```csharp
#region Invalid:
[assembly: IocServiceCollectionExtensions]
// SGIOC508 on IReport: no registration provides it
[assembly: IocDiscover(typeof(IReport))]
// SGIOC508 on Lazy<IClock>: the registration of IClock has no key
[assembly: IocDiscover(typeof(Lazy<IClock>), Key = "utc")]

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IClock)])]
public sealed class Clock : IClock;
#endregion

#region Define:
// No warning: the method registers the list. The list is empty when no registration provides IPlugin
[assembly: IocDiscover(typeof(IReadOnlyList<IPlugin>))]
#endregion
```

## Grammar of wrapper types

The generator takes a requested type apart with the grammar below. `T` is the **core service type**. It MUST NOT be a wrapper type again.

```text
Request    := Collection<Element>
            | Dictionary<TKey, Deferred>
            | Element
Element    := KeyValuePair<TKey, Deferred>
            | Deferred
Deferred   := Func<Async>          -- Func<T>, Func<Task<T>>
            | Func<A1, ..., An, Async>   -- n ≥ 1
            | Lazy<Async>
            | Async
Async      := Task<T>
            | T

Collection := IEnumerable<> | IReadOnlyCollection<> | ICollection<> | IReadOnlyList<> | IList<> | one-dimensional array
Dictionary := IDictionary<,> | IReadOnlyDictionary<,> | Dictionary<,>
```

- The generator identifies a wrapper type from the original definition of the type only: `System.Func` (1 to 17 type arguments), `System.Lazy<>`, `System.Threading.Tasks.Task<>`, `System.Collections.Generic.KeyValuePair<,>`, and the Collection and Dictionary types above.
- When `T` is still a wrapper type after the generator takes the type apart, the combination is invalid. Examples are `Lazy<Lazy<X>>`, `Task<Func<X>>`, `IEnumerable<IEnumerable<X>>`, and `Lazy<IEnumerable<X>>`. For an invalid combination at a dependency site, the generator reports `SGIOC304`.
- Types such as `ValueTask<T>`, `Lazy<T, TMetadata>`, `List<T>`, and `ImmutableArray<T>` are not in the grammar. They are ordinary service types. The usual result is a missing dependency.
- `Func<A1, ..., An, Async>` is valid only as the whole request. Inside a Collection, a `KeyValuePair`, or a Dictionary it is an invalid combination (`SGIOC304`), because each candidate would need a mapping of its own. Examples are `IEnumerable<Func<int, X>>` and `KeyValuePair<string, Func<int, X>>`.
- For the additional rules of `Func<A1, ..., An, Async>`, see [Mapping of `Func<..., T>`](#mapping-of-func-t).

The result is a wrapper structure plus `(T, key mode)`. The wrapper decides the key mode:

| Outermost shape | What it asks of `T` |
| --- | --- |
| `Deferred` | A single service. The key is the key that the dependency site specifies |
| `KeyValuePair<TKey, ...>` | A single service. The generator selects it, by the key that the dependency site specifies, from the keyed registrations whose key type is equal to `TKey`. A dependency site without a key has no candidate: it is a missing dependency |
| `Collection<Deferred>` | Multiple services. The key is the key that the dependency site specifies (no key or a specified key) |
| `Collection<KeyValuePair<TKey, ...>>` | The keyed registrations whose key type is equal to `TKey`. Without a key or with `KeyedService.AnyKey`: all of them. With a specified key: only the registrations with that key |
| `Dictionary<TKey, ...>` | The keyed registrations whose key type is equal to `TKey`, one for each key. The key of the dependency site selects them as for `Collection<KeyValuePair<TKey, ...>>` |

"The key type is equal to `TKey`" means: the canonical string of the type of a value key, or of the declared type of a symbol key, is the same as that of `TKey`. When `TKey` is `System.Object`, all keyed registrations match.

A `KeyValuePair` contains only keyed services, so "no key" at a dependency site never selects a registration without a key. For a single `KeyValuePair`, the service collection extension registers each pair with the key of its candidate, so a request without a key finds nothing there either. For a collection of pairs and a dictionary, "no key" and `KeyedService.AnyKey` ask for the same content.

## Closing

Closing starts from the demands. It produces derived registrations again and again until there is no new demand. The generator does it one time for each view.

### Procedure

1. The initial content of the worklist is the dependencies of each concrete registration in the view (in the [ordering](#ordering)). The other demands of the view follow, sorted by the canonical string of the type and by the key.
2. Take one demand and use the grammar to get `(T, key mode)`. Skip a `(T, key mode)` that is already processed.
3. For each open registration in the view (in the [ordering](#ordering)) whose key fits the mode, try to [match](#matching) `T` against each of its service type patterns.
4. When a match succeeds and gives the substitution `σ`, decide in this sequence:
   1. The [generic constraints](#check-of-generic-constraints) do not fit: it is not a candidate. Record "(open registration, `σ`, constraint that does not fit)" so that the dependency graph can show it. Do not report an error.
   2. The open registration is [infinitely recursive](#end-of-an-infinitely-recursive-chain), and a concrete registration provides `T` with the same key: do not produce it. The concrete registration ends the chain.
   3. The closed identity (open registration + `σ` + key) exists already: skip it. A derived registration that an imported module closes itself (see [Closing entry](Module.Output.spec.md#closing-entry)) counts too.
   4. It is [suppressed](#suppression), and the suppressor is not conditional: do not produce it. When the suppressor is conditional, the derived registration records the suppressor, and the decision continues. When each tag of the derived registration is also a tag of the suppressor, do not produce it (see [Suppression](#suppression)).
   5. [Infinite recursion](#infinitely-recursive-generics) applies: do not produce this derived registration. Mark the open registrations of the chain as infinitely recursive. When one of them is new, close the view again from the start. When none is new, report `SGIOC306`.
   6. Otherwise produce the derived registration. Substitute `σ` into all service type patterns and dependencies. Decide the [mapping of its decorators](#mapping-for-a-closed-definition). Add its dependencies and the dependencies of its decorators to the end of the worklist.
5. Repeat until the worklist is empty.

The worklist is a first-in, first-out queue. The ordering alone decides the sequence in which items are added. Thus the result does not depend on the order of declarations in source code or on the order of imports.

### Matching

Matching puts a pattern (with type parameters) against a concrete type. It goes in one direction and follows the structure:

- Named type against named type: the definitions are the same (assembly and full metadata name), and the type arguments match one by one.
- Array against array: the ranks are the same, and the elements match.
- Type parameter against any type: if the type parameter is not bound, bind it. If it is bound, the match succeeds only when the type is the same as the earlier binding.
- All other combinations fail.

A pattern always mentions all type parameters (see [Expansion of service types](Annotations.spec.md#expansion-of-service-types)). Thus `σ` is complete when the match succeeds.

Variance is not supported. `IHandler<object>` does not match the pattern of `IHandler<string>`.

### Suppression

The derived registration `(Handler<>, σ, key)` is suppressed if and only if the view contains a concrete registration whose implementation type is equal to `Handler<σ>` and whose key is the same. Suppression applies only to registrations of an implementation type. A derived registration of a generic factory is never suppressed.

- Container view: the tags are already filtered. A concrete registration that the filter removes is not in the view, and it suppresses nothing.
- Assembly view: when the suppressor has tags, the generator produces the derived registration as usual and records its **suppressor**. At run time, the service collection extension registers this derived registration only when the suppressor is excluded. When the suppressor has no tags, the generator does not produce the derived registration.
  - The assembly view then has two closed definitions with the same implementation type and key. Each one keeps its own settings: lifetime, service types, decorators, and tags.
  - The check for infinite recursion applies to this derived registration as to each other derived registration.
  - When the derived registration has tags and each of them is also a tag of the suppressor, the generator does not produce it. Each set of tags that includes it also includes the suppressor.

The same rules apply to a derived registration that an imported module closes itself (see [Closing entry](Module.Output.spec.md#closing-entry)). The composition root applies them before closing, to the definitions of its view. It removes each suppressed derived registration of a module from the view.

### Infinitely recursive generics

Each derived registration records its **origin**: the closed definition that owns the demand that produced it. A derived registration from a demand list or from an accessor has no origin. The **derivation chain** is the path back along the origins.

When the generator is about to produce the derived registration `(o, σ)`, it looks on the derivation chain for two derived registrations `(o, σ₁)` and `(o, σ₀)` of the same open registration `o`. `(o, σ₁)` is nearer to `(o, σ)` than `(o, σ₀)`. It decides that the recursion is infinite when both conditions are true for one position `i` of the type arguments. The [procedure](#procedure) then decides between `SGIOC306` and a new closing of the view (see [End of an infinitely recursive chain](#end-of-an-infinitely-recursive-chain)):

- The type argument `i` of `σ` contains the type argument `i` of `σ₁` as a proper subtree.
- The type argument `i` of `σ₁` contains the type argument `i` of `σ₀` as a proper subtree.

Thus the type argument at one position grows two times. One growth is not sufficient, because it can be the last step before the same closed identity occurs again:

```csharp
// Mapper<Order, List<Order>> → Mapper<List<Order>, List<Order>> → the same closed identity. This is not an error
[IocRegister(ServiceLifetime.Singleton)]
public class Mapper<TSource, TDest>(Lazy<Mapper<TDest, TDest>> cloner);
```

```csharp
// Node<int> → Node<List<int>> → Node<List<List<int>>> → ...: SGIOC306 at the third one
[IocRegister(ServiceLifetime.Transient)]
public class Node<T>(Node<List<T>> next);
```

- This decision is conservative. A chain that grows two times and then stops also gets the error, although it is finite in practice. Such code is rare, and the false positive is accepted.
- Recursion through `Lazy<T>` or `Func<T>` gets the same error. The object graph at run time is finite, but the generator MUST list all closed types at compile time. A concrete registration can [end the chain](#end-of-an-infinitely-recursive-chain).
- Repetition without growth (the same closed identity) is removed by step 4.3. [Circular dependencies](#circular-dependencies) handles it.
- The dependency site of `SGIOC306` is the dependency whose demand asks for the derived registration `(o, σ)`. In the message, `{0}` is the derived registration `(o, σ₀)`, `{1}` is the derived registration `(o, σ)`, and `{2}` is the service type that the demand asks for. See [ADR IocRewrite/0025](../adr/0001_IocRewrite/0025_InfiniteRecursionNeedsTwoGrowths.md).
- The derived registration that the generator does not produce is an error node. A dependency on it is not a missing dependency.
- The generator reports `SGIOC306` one time for each dependency site. More than one derivation chain can go through one dependency site. The message is from the first chain in the sequence of the worklist.
- A limit on the depth is a second barrier. When a type argument of `σ` is deeper than 32 levels and the demand comes from a dependency, infinite recursion applies too. The generator does not produce the derived registration. With this limit, the closed types are a finite set, so closing always ends.
- A type without type arguments has depth 1. In the message for the limit on the depth, `{0}` is the closed definition that owns the dependency.

#### End of an infinitely recursive chain

A concrete registration can end an infinitely recursive chain. It gives one level of the chain a construction that does not use the open registration: a factory, an instance, or the implementation type of another class. A concrete registration of the same closed implementation type does not end the chain. It [suppresses](#suppression) the derived registration, but it has the same dependencies, and the chain from it grows again.

An open registration is **infinitely recursive** in a view when infinite recursion applies to a chain and one of these is true:

- The derived registration that the generator is about to produce comes from the open registration.
- A derived registration on the derivation chain comes from it. The chain counts back to `(o, σ₀)`. For the limit on the depth, the full chain counts.

When the generator finds an infinitely recursive open registration, it closes the view again from the start. For an infinitely recursive open registration, a concrete registration wins:

- A demand asks for a service type that a concrete registration of the view provides with the same key. The generator produces no derived registration from the open registration for this demand. The concrete registration is a candidate. Another demand can produce the same closed type, when it asks for a service type that no concrete registration provides. The derived registration is then a candidate too. If not, a collection of that service type has only the concrete registrations.
- All other demands close the open registration as usual. When infinite recursion applies again and the generator finds no new infinitely recursive open registration, it reports `SGIOC306`.

Thus a chain ends at the first level whose requested service type has a concrete registration. For an infinitely recursive open registration, the rule looks at each demand alone.

In the assembly view, a concrete registration with tags ends the chain too. The other choice is `SGIOC306` for each set of tags, also for a call that includes the tag. When the tags of a call exclude the concrete registration, the service collection extension does not register that service type, and the dependency on it fails at run time. This is the same as for each dependency on a service that only definitions with tags provide.

The set of infinitely recursive open registrations comes from the chains that the generator finds. A cycle can have two parallel paths through different open registrations. Only the open registrations on the chain that the generator found are infinitely recursive. The sequence of the dependencies of the closed definitions decides which chain that is.

A container view has only the registrations that its `IncludeTags` keep, so a concrete registration with a tag that the container does not include ends no chain there. The assembly view does not filter by tags. In the service collection extension, the dependency has no registration when the tag is not selected.

```csharp
// Node<int> → Node<List<int>> → the factory. The generator does not produce Node<List<List<int>>>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
public class Node<T>(Lazy<INode<List<T>>> next) : INode<T>;

public static class Ends
{
    [IocFactory(ServiceLifetime.Singleton)]
    public static INode<List<List<int>>> Create() => new End();
}
```

The rule changes nothing in a view that has no infinite recursion. See [ADR IocRewrite/0028](../adr/0001_IocRewrite/0028_ConcreteRegistrationAndInfiniteRecursion.md).

### Open registration without a demand

An open registration gives code only for the closed types that closing finds. When no demand matches it, it gives nothing. This often happens when code resolves the service with a type parameter, for example a library that calls `GetServices<IPipelineBehavior<TRequest, TResponse>>()`. Such a call is not a demand (see [Resolve calls](#resolve-calls)). At run time, the container then has no closed type of the open registration, and the service collection extension does not register one.

An **output view** is the view of a container, or the assembly view of the service collection extension. A container or a service collection extension that a configuration error or an import problem stops has no output view. An output that an Error of the dependency graph stops still has its output view. Thus the warning does not depend on the other errors.

The generator reports `SGIOC506` (Warning) for an open registration of this assembly when all of these conditions are true:

- The assembly has no class with `IocModuleAttribute`. An importer can close the open registrations of a module with its own demands.
- At least one output view contains the open registration.
- In each output view that contains it, no demand matches it. A demand matches when its key fits, its type matches a service type pattern, and the type arguments fit the generic constraints. The match counts also when closing does not produce the derived registration after it, for example because a concrete registration suppresses it.

An open registration is an open implementation type or a generic factory. A generic decorator is not an open registration, so the warning does not apply to it.

The generator checks all output views together. It reports the warning at each registration attribute that declares the open registration. Each attribute gets the warning one time, also when more than one output view contains the open registration. The message tells the user to add `IocDiscoverAttribute` with each closed type that the code resolves at run time. See [ADR IocRewrite/0038](../adr/0001_IocRewrite/0038_DiscoveryThatGivesNothing.md).

```csharp
#region Invalid:
// SGIOC506 on the attribute: the call in Mediator has type parameters, so it is not a demand
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IPipelineBehavior<,>)])]
public sealed class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>;

public sealed class Mediator(IServiceProvider services)
{
    public IEnumerable<IPipelineBehavior<TRequest, TResponse>> Behaviors<TRequest, TResponse>()
        => services.GetServices<IPipelineBehavior<TRequest, TResponse>>();
}

[IocContainer]
public partial class AppContainer;
#endregion

#region Usage:
// A demand for each closed type closes the open registration
[assembly: IocDiscover(typeof(IPipelineBehavior<Ping, Pong>))]
#endregion
```

## Check of generic constraints

Roslyn has no public API to check constraints. For each type parameter, the generator checks each constraint against the substituted type argument `A`:

| Constraint | Condition to fit |
| --- | --- |
| `class`, `class?` | `A` is a reference type |
| `struct` | `A` is a non-nullable value type (`Nullable<T>` does not fit) |
| `unmanaged` | `A` fits the `struct` row and is an unmanaged type (`ITypeSymbol.IsUnmanagedType`). Both conditions are necessary: `IsUnmanagedType` is `true` for `int?`, but the compiler rejects it |
| `notnull` | Always fits (it is only an annotation) |
| `new()` | `A` is a value type, or `A` is a non-abstract class with a public parameterless constructor. In both cases there is one more condition: `A` has no `required` member (inherited members included), or its parameterless constructor has `[SetsRequiredMembers]` |
| `allows ref struct` | Always fits. In the other direction, when `A` is a ref struct and this anti-constraint is absent, `A` does not fit |
| Type constraint `C` (base class, interface, another type parameter) | After `σ` is substituted into `C`, an identity, implicit reference, or boxing conversion exists from `A` to `C`. The generator decides this with `Compilation.ClassifyConversion`, so variance conversions are included. The two exceptions are below |

The type constraint has two exceptions. In these cases the result of `ClassifyConversion` differs from the constraint check of the compiler:

- `A` is `Nullable<T>`: the generator accepts only identity, and a substituted `C` that is `System.Object` or `System.ValueType` (this occurs only through `where T : U`).
- `A` is a ref struct (the type parameter then always has `allows ref struct`): a ref struct has no boxing conversion, and `ClassifyConversion` reports no conversion, but the compiler accepts it. The generator checks instead whether one of the interfaces that `A` implements is the same as `C` or converts to `C` through a variance conversion.

This table agrees with the compiler in every cell (tested, see the ADRs). The same comparison with generic methods (the factory case) gives the same result (tested, see the ADRs).

- A type argument can be a type parameter. This occurs when the composition root closes through an accept entry: a type parameter of the visitor interface stands for a hidden type (see [Closing by the composition root](Module.Output.spec.md#closing-by-the-composition-root) in Module output). The constraints of that type parameter then decide each row of the table. `new()` fits when the type parameter has `new()`, `struct` or `unmanaged`. The result agrees with the compiler (tested, see the ADRs).
- The generator also checks the constraints on the type parameters of the outer types (the outer types of a nested generic are already closed).
- Nullable annotations have no effect on the check.
- When the open registration or decorator comes from an imported module: if the type is accessible, the generator reads the constraints from the symbol. If the type is inaccessible, the generator uses the constraints recorded in the module info. When the importer has no symbol for a generic factory method, the generator also uses the constraints recorded in the module info. An example is an internal method of a public type in a metadata reference. A constraint in the module output MUST NOT refer to an inaccessible type (`SGIOC106`). Thus the importer can always resolve the constraint types to symbols.
- The importer can be unable to write the type argument `A` (see [Accessibility](#accessibility)). Then a module that can write `A` closes it (see [Closing entry](Module.Output.spec.md#closing-entry)). When no module does, the importer closes it through an accept entry of the module that owns the inaccessible type in `A` (see [Closing by the composition root](Module.Output.spec.md#closing-by-the-composition-root)). When the importer cannot do that, the composition root reports `SGIOC405`.
- The importer still checks the constraints with the symbol of `A` in the metadata, so a closing that does not fit causes no `SGIOC405`. When the importer has no symbol for `A`, it treats the constraints as satisfied. A type that the importer can write can be a type argument, and the generator checks the constraints as usual. Examples are an inaccessible type of the importer itself, and an internal type of an assembly that gives `InternalsVisibleTo` to the importer.

## Dependency resolution

For a `(T, key mode)`, the generator finds the **candidates** in the view after closing is complete. A candidate is a closed definition whose list of service types contains `T` (equal canonical strings) and whose key fits the mode.

### Built-in services

For the types below with no key, the result is **built-in**. The generator does not look at the candidates.

| Type | Value in the container | Value in the service collection extension |
| --- | --- | --- |
| `IServiceProvider` | The container instance that resolves it (root or scope) | The `sp` of the factory delegate |
| `IServiceScopeFactory` | The root | `sp.GetRequiredService<IServiceScopeFactory>()` |
| `IServiceProviderIsService`, `IServiceProviderIsKeyedService` | The root | Resolved from `sp` |
| The container class itself | The container instance that resolves it | Not applicable |

A built-in service has no lifetime. It does not take part in the lifetime checks or in the check for circular dependencies.

The built-in result applies to a request for one service. A collection of a built-in type at a dependency site, for example `IEnumerable<IServiceProvider>`, follows the rules of [multiple services](#multiple-services). No closed definition provides the type, so the collection has no element of the container. MS.DI gives an empty collection too. For a request by `Type` at run time, see [Unknown `IEnumerable<T>`](Container.Output.spec.md#unknown-ienumerablet).

A container class cannot be registered (`SGIOC003`, `SGIOC004`). Thus no closed definition provides a container class. A dependency on the container class of another container is usually a missing dependency.

The exception is a view with a declaration that names a container class as the implementation type. That declaration is a skipped instance definition. The container still resolves itself as a built-in service. Each other dependency in the view on that class, or on a service type of the declaration, points to an error node (see [Diagnostics: Consequences](Diagnostics.spec.md#consequences)).

### Single service

1. When the candidates include a concrete registration, drop all derived registrations (a concrete registration wins).
2. Exactly one candidate stays: the result is **resolved**, and the target is that closed definition.
3. More than one candidate stays: the result is an **ambiguity**.
4. No candidate: the result is **missing**.

| Result | The view has a fallback provider | The view has no fallback provider |
| --- | --- | --- |
| Ambiguity | `SGIOC401` | `SGIOC401` |
| Missing, required dependency | Resolve from the fallback provider. Report `SGIOC501` (Info) | `SGIOC402` |
| Missing, optional dependency | Try the fallback provider, then the default value | Use the default value |

When the candidate is a skipped instance definition (an **error node**), the result "points to an error node". The generator does not report a missing dependency and does not go to the fallback provider. The output is generated as usual. In the generated code, an expression that throws `InvalidOperationException` replaces that dependency, also when the dependency is optional. The compilation has already failed at this point because of the original error.

The same rule applies to the other dependencies that can reach an error node:

- A wrapper of a single service (`Lazy<T>`, `Func<T>`, `Task<T>`, `KeyValuePair<TKey, T>`, `Func<A..., T>`) whose `T` points to an error node. The expression replaces the whole wrapper.
- A dependency on multiple services (a collection, a collection of pairs, or a dictionary) when a skipped instance definition can be one of its candidates. The expression replaces the whole collection, because the collection is not complete without that candidate.

The generator does not generate the container when the container has another error (see [Two levels of checks](#two-levels-of-checks)).

The generator reports ambiguity and missing dependencies only in the full check of a container. The service collection extension leaves the resolution of a single service to MS.DI.

### Multiple services

| Shape | Content | Order |
| --- | --- | --- |
| Collection | All candidates. The priority rule does not apply | By the [ordering](#ordering): derived registrations first |
| `Collection<KeyValuePair<TKey, ...>>` | All candidates whose key type is equal to `TKey`, selected by the key of the dependency site (see [Grammar of wrapper types](#grammar-of-wrapper-types)). The priority rule does not apply | The same as above |
| Dictionary | The candidates are grouped by key. Step 1 of the single service rule applies to each group. If a group still has more than one candidate, the generator reports `SGIOC404` | No meaning |

A Collection or Dictionary without candidates is empty. It is not a missing dependency.

## Decorators

### Checks at the definition level

For each instance definition of an implementation type (concrete or open) and each of its decorators `Dec`, the generator checks the decorator one time, after merging and before closing. `P` is the type parameters of the instance definition. `Q` is the type parameters of `Dec`. `c₁..cₘ` are the parameters of the constructor selected for `Dec`.

Some parameters cannot be the inner parameter. The first group is the parameters that specify a key (`[IocInject(Key = ...)]`, or `[FromKeyedServices(k)]` where `k` is not `null`, see [Key specification](Annotations.spec.md#key-specification)) and the parameters marked with `[ServiceKey]`. `InheritKey` and parameters without an annotation are not excluded. The second group is the parameters whose type is a type parameter of `Dec` itself, for example `T value` in `Dec<T>`. Such a type can be each service type, so it shows no relation to a service type. All these parameters are ordinary dependencies and take no part in the checks or in the mapping.

A parameter `cⱼ` **can be** a service type pattern `S` when one substitution of `P` and `Q` makes the type of `cⱼ` equal to `S`. The comparison follows the structure, as [matching](#matching) does, but type parameters occur on both sides. A type parameter is never equal to a type that contains it. Only the type counts.

For each service type pattern `S` that is not the implementation type itself:

1. Two parameters can be `S` with the same substitution of `P`: `SGIOC013`. Each of the two parameters has its own substitution of `Q`. The generator then cannot decide the inner parameter for a closed service type, or the type arguments of `Dec`.
2. A parameter can be `S`, and a type parameter of `Q` does not occur in the type of that parameter: `SGIOC014`.

If no parameter of `Dec` can be a service type pattern of the instance definition: `SGIOC012`. The generator does not consider generic constraints here.

Each of the three diagnostics makes the generator skip the complete instance definition.

```csharp
#region Define:
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(Logging<>), typeof(IntAudit)])]
public class Repo<T> : IRepo<T>;

// IRepo<Q> can be IRepo<T>: Q is T
public class Logging<Q>(IRepo<Q> inner) : IRepo<Q>;

// IRepo<int> can be IRepo<T>: T is int. The decorator applies only to Repo<int>
public class IntAudit(IRepo<int> inner) : IRepo<int>;

// The type of value is a type parameter of the decorator: an ordinary dependency. For Repo<int>, the container resolves int
public class Configured<Q>(IRepo<Q> inner, Q value) : IRepo<Q>;
#endregion

#region Invalid:
// SGIOC013: for Repo<int>, the two parameters are IRepo<int>
public class Both<Q>(IRepo<Q> first, IRepo<int> second) : IRepo<Q>;

// SGIOC014: R does not occur in IRepo<Q>
public class Converting<Q, R>(IRepo<Q> inner) : IRepo<Q>;

// SGIOC012 on an open registration with the service type pattern IRepo<List<T>>: IRepo<int> is never IRepo<List<T>>
#endregion
```

### Mapping for a closed definition

The generator decides the mapping for each closed definition: for a concrete registration, and for a derived registration when closing produces it. For each service type `S` of the closed definition that is not the implementation type itself, and each decorator `Dec`:

1. Use the type of each parameter that can be the inner parameter as a pattern (the variables are `Q`) and [match](#matching) `S` against it.
2. Exactly one parameter matches: `Dec` **applies to** `S`, and that parameter is the **inner parameter**. The substitution from the match gives the type arguments of `Dec`. The inner parameter always receives the inner instance. A default value or a nullable annotation on it has no effect.
3. No parameter matches: `Dec` does not apply to `S`.

The [checks at the definition level](#checks-at-the-definition-level) make sure that no more than one parameter matches, and that the match binds each type parameter of `Q`.

A decorator can apply to no service type of a derived registration. This is not an error. Thus a closed decorator on an open registration applies only to the derived registrations that have the service type of its inner parameter.

An open generic decorator can get different type arguments on two decorator chains of one closed definition. Each set of type arguments gives one closed decorator type.

The mapping can give a generic decorator of an imported module a type argument that the composition root cannot write. The composition root then needs an accept entry for that type (see [Closing by the composition root](Module.Output.spec.md#closing-by-the-composition-root)). Without it, closing does not produce the derived registration, and it reports `SGIOC405`.

The dependencies of a decorator belong to the closed definition (see [Decorator chain](#decorator-chain)). Thus a decorator MUST NOT depend on a service type of the closed definition that it decorates. The implementation type itself is one of these service types. Such a dependency makes the closed definition depend on itself, and the generator reports a cycle (`SGIOC301`).

A decorator can apply to two service types with two different inner parameters, for example `Both(IA a, IB b)` on `IA` and `IB`. On the chain of `IA`, the parameter `b` is an ordinary dependency. It resolves to the chain of `IB` of the same closed definition, so the generator reports the same cycle.

See [ADR IocRewrite/0029](../adr/0001_IocRewrite/0029_DecoratorMappingForEachClosedDefinition.md).

### Decorator chain

Each service type `S` of a closed definition that is not the implementation type itself has its own decorator chain:

1. Take the decorators in `Decorators` that apply to `S` and keep the array order (the first one is the outermost layer).
2. Take the type arguments of each decorator from the [mapping](#mapping-for-a-closed-definition).
3. Check the [generic constraints](#check-of-generic-constraints) of the decorator against these type arguments. Remove a decorator that does not fit from this chain and record the reason.
4. Each decorator that stays gets its dependencies from its own constructor (see [Constructor selection](Annotations.spec.md#constructor-selection)) and injected members (see [Injected members](Annotations.spec.md#injected-members)). The inner parameter is not a dependency.

For a request for the implementation type itself, or for a service type on which no decorator stays, the result is the undecorated implementation instance.

The dependencies of a decorator belong to the closed definition. They go into the worklist of closing and take part in all checks. Their lifetime is the lifetime of the closed definition.

## Asynchronous classification

A closed definition is **asynchronous** if and only if one of these is true:

- The implementation type has an asynchronous injection method.
- A decorator that stays on any of its decorator chains has an asynchronous injection method.
- The factory method returns `Task<T>`.

Requirements on the dependency site (the generator reports `SGIOC303` when they are not met):

| Target | The `Async` layer of the dependency site MUST be |
| --- | --- |
| Single service, the target is asynchronous | `Task<T>` |
| Single service, the target is synchronous | `T` or `Task<T>`. With `Task<T>`, the generator wraps the service in a completed task |
| Multiple services, one or more candidates are asynchronous | `Task<T>` |
| Multiple services, all candidates are synchronous | `T` or `Task<T>` |

The generator decides this for each closed definition, after closing. An open registration has no single answer: a decorator can stay on the chain for one type argument and be removed by its generic constraints for another. The module info therefore stores the first and the third condition on the instance definition, and the second condition on each decorator (see [Instance definitions](Module.Json.spec.md#instance-definitions) and [Decorators](Module.Json.spec.md#decorators)).

Asynchrony does not spread. An `A` that depends on `Task<B>` is still synchronous.

## Mapping of `Func<..., T>`

This section applies to `Func<A1, ..., An, T>` and `Func<A1, ..., An, Task<T>>` (`n ≥ 1`). When one of the conditions below is not true, the generator reports `SGIOC305`:

1. `T` resolves to one closed definition by the [single service](#single-service) rule. The result is not an ambiguity, missing, or built-in, and the service does not exist only in the fallback provider.
2. That closed definition is a registration of an implementation type.
3. Its lifetime is Transient.
4. The types of `A1..An` (after normalization) are all different from each other.
5. Each `Ai` has the same type (after normalization) as exactly one parameter of the constructor selected for the implementation type. A parameter with `[ServiceKey]` takes no part in the mapping.

The caller supplies the arguments for the mapped constructor parameters. The container does not resolve them, and their original key annotation and optional setting have no effect. The container (or scope) that resolves this `Func` supplies the other constructor parameters, the injected members, and the decorator chain as usual.

`T` stays a registered service, and its own resolver (a direct dependency, the lookup table) still needs each constructor parameter. Some required parameters are not missing dependencies there. Each one is a parameter of a plain service type (not a wrapper type) that a valid `Func<..., T>` maps and that the container has no candidate for. The caller of the `Func` usually supplies it, so the container does not report it:

- With a fallback provider, the resolver of `T` resolves it from the fallback provider, without `SGIOC501`.
- Without a fallback provider, an expression that throws `InvalidOperationException` replaces the argument.

A mapped parameter that has a candidate, that is optional, or that has a wrapper type is resolved as usual. A parameter that another `Func<..., T>` maps, and that this `Func` does not map, is resolved as usual inside this `Func`, with the usual diagnostics. The service collection extension resolves a mapped parameter from `sp` as usual, so MS.DI throws when `T` is resolved directly.

When `T` is asynchronous, the dependency site MUST use `Func<..., Task<T>>` (`SGIOC303`).

## Checks

### Definite edges

An edge "dependency → closed definition" is **definite** if and only if all of these are true in the assembly view:

- The shape of the dependency is `Deferred` (not Collection, Dictionary, or `KeyValuePair`).
- There is exactly one candidate (concrete registrations and derived registrations together, before the priority rule applies).
- That candidate is a concrete registration and has no tags.
- The closed definition that owns the dependency is not conditional: it has no tags, and it records no suppressor.

The assembly view is the range that the assembly can see: the registrations of the assembly plus the modules that it imports (see [Views](#views)).

A definite edge does not change when tags change or when an importer adds registrations.

The definite check is the check of the assembly view. It uses only definite edges, plus the rules that can be decided without candidates.

### Two levels of checks

| Check | Diagnostic | Definite check (assembly view) | Full check (container view) |
| --- | --- | --- | --- |
| Invalid combination of wrapper types | `SGIOC304` | All dependency sites | All |
| Infinitely recursive generics | `SGIOC306` | During closing | During closing |
| Circular dependency | `SGIOC301` | Each edge of the cycle is definite | All |
| Captive dependency | `SGIOC302` | Each edge of the path is definite | All |
| Asynchronous service injected synchronously | `SGIOC303` | Definite edges | All |
| Rules of `Func<..., T>` | `SGIOC305` | Condition 4 is always checked. The others are checked on definite edges | All |
| Ambiguity | `SGIOC401` | No | Yes |
| Missing dependency | `SGIOC402` / `SGIOC501` | No | Yes |
| Disposable Transient | `SGIOC403` | No | Yes |
| Duplicate key of a Dictionary | `SGIOC404` | No | Yes |
| Closing needs a type that cannot be written, and an accept entry cannot give it | `SGIOC405` | Only in an assembly that generates the service collection extension (it is the composition root) | Yes |
| Singleton depends on Transient (Warning) | `SGIOC502` | Definite edges | All |
| Scoped depends on Transient (Warning) | `SGIOC503` | Definite edges | All |
| Definite ambiguity in the service collection extension (Warning) | `SGIOC504` | Only in an assembly that generates the service collection extension. See [Definite ambiguity](ServiceCollection.Output.spec.md#definite-ambiguity) | No |
| Key that can match only at run time (Warning) | `SGIOC505` | No | Yes. See [Semantics: Keyed services](Semantics.spec.md#keyed-services) |
| Open registration without a demand (Warning) | `SGIOC506` | No. The generator checks all output views together. See [Open registration without a demand](#open-registration-without-a-demand) | No |
| Resolve call that no output generates (Warning) | `SGIOC507` | No. The generator checks all output views together. See [Resolve call that no output generates](#resolve-call-that-no-output-generates) | No |
| `IocDiscoverAttribute` that no output generates (Warning) | `SGIOC508` | No. The generator checks all output views together. See [`IocDiscoverAttribute` that no output generates](#iocdiscoverattribute-that-no-output-generates) | No |

Reporting rules:

- The definite check reports one time for each assembly, at the location of the dependency site (parameter or member). A cycle is reported at the first edge of its message. A captive dependency is reported at the first edge of its path, which is a dependency site of the Singleton. When the dependency site is not declared in source (a type from metadata), the definite check reports at the registration attribute that brings the type in. A dependency site of a derived registration is the dependency site of its open registration.
- The full check reports for each container, on the container class. In the full check of a normal container, a problem that the definite check of this assembly already reported (the same diagnostic and the same edge) is not reported again. That container is still not generated. When two sites give the same diagnostic with the same message, the full check reports it one time.
- The two checks can report the same problem with different paths. For example, a Singleton depends on a Scoped service through two paths, and only one path has a definition with tags. The definite check reports the path without tags at the dependency site. The full check of a container that includes the tag can report the other path on the container class. The messages are different, so both diagnostics stay.
- The private definitions of an `ExplicitOnly` container are not in the assembly view. The full check reports all their problems.
- The Warnings (`SGIOC502`, `SGIOC503`) follow the same rules, but they have no effect on generation. For an edge whose dependency site comes from an imported module, the definite check does not report, because the assembly that declares it has already checked it. The full check still reports, because the registrations of the importer can change the target that the edge resolves to.

### Circular dependencies

The nodes of the graph are the closed definitions. An edge is "closed definition → the closed definition that one of its dependencies resolves to". The dependencies of decorators are included. A dependency on multiple services has one edge for each candidate.

- An edge through `Lazy<...>`, `Func<...>`, or `Func<..., ...>` is a **deferred edge**. It does not count for a cycle.
- An edge through `Task<T>` is not deferred.
- An inner parameter is not an edge.
- Built-in services and the fallback provider are not nodes.

When the graph has a cycle that consists only of edges that are not deferred, the generator reports `SGIOC301`. It reports one time for each strongly connected component that has a cycle (see [ADR IocRewrite/0014](../adr/0001_IocRewrite/0014_CycleReportForEachComponent.md)). The message lists the closed definitions of the shortest cycle through the first closed definition of the component in the ordering. The cycle starts and ends at that closed definition.

An implementation type that asks for a collection of a service type that it provides itself (`Composite : IFoo` depends on `IEnumerable<IFoo>`) is a cycle.

### Lifetime checks

The **singleton context** is defined as follows. It contains each Singleton closed definition. It also contains each Transient closed definition that is reached from the singleton context through `Func<...>` or `Func<..., ...>`. A factory that the Singleton holds creates that Transient, and the Transient is constructed in the context of the root.

For each edge of each closed definition in the singleton context (deferred edges and each candidate of a multiple-service dependency included):

| Lifetime of the target | Shape of the edge | Result |
| --- | --- | --- |
| Scoped | Any | `SGIOC302`. The generator reports each pair of a Singleton and a Scoped closed definition one time, with the shortest path |
| Transient | Through `Func<...>` or `Func<..., ...>` | Valid. The target joins the singleton context |
| Transient | Other (direct, `Lazy`, `Task`, Collection, Dictionary, `KeyValuePair`) | Valid. The target joins the singleton context. When the dependency site is Singleton, the generator reports `SGIOC502` (Warning) |
| Singleton | Any | Valid |

An instance registration is Singleton and has no dependencies. Dependencies that are resolved from the fallback provider are not checked.

When a Transient joins the singleton context through `Func<A1, ..., An, T>`, the caller supplies the mapped constructor parameters. The check does not follow the edges of these parameters from that Transient. It follows them when the same Transient is also reached in another way.

#### Warning for a held Transient

When a Singleton or Scoped closed definition holds a Transient instance directly, that instance lives as long as its holder. This is not always an error (a stateless Transient is not a problem). Thus it is a Warning and has no effect on generation.

| Dependency site (with its decorators) | Target | Shape of the edge | Result |
| --- | --- | --- | --- |
| Singleton | Transient | Direct, `Lazy`, `Task`, Collection, Dictionary, `KeyValuePair` | `SGIOC502` |
| Scoped | Transient | The same as above | `SGIOC503` |
| Singleton or Scoped | Transient | Through `Func<...>` or `Func<..., ...>` | Not reported. Each call creates a new instance, and the holder holds only the factory |
| Transient | Any | Any | Not reported |

- The check uses only the edges of the dependency site itself and does not follow the Transient further. For Scoped → Transient `A` → Transient `B`, the generator reports only the first edge.
- When a dependency on multiple services (Collection, Dictionary) has more than one Transient candidate, the generator reports only one diagnostic for each dependency. The message lists the first candidate.
- The type in the advice of the message (`Func<{2}>`) is the core service type `T` of the dependency.

### Disposable Transient

This check is only in the full check of a container. The generator reports `SGIOC403` for a Transient closed definition when one of these is true:

- The [disposal kind](#disposal-kind) of the implementation type is not "no disposal".
- The disposal kind of a decorator that stays on any of its decorator chains is not "no disposal".
- The disposal kind of the factory is "dispose".

When the disposal kind of a Transient factory is "run-time check", the generator reports no error. The container does not track the object and does not dispose it.

### Disposal kind

The generator decides the disposal kind separately for `IDisposable` and for `IAsyncDisposable`:

| Subject | Dispose | No disposal | Run-time check |
| --- | --- | --- | --- |
| Implementation type, decorator (created with `new`, so the run-time type is known) | The type implements the interface | All others | Never |
| Factory (decided from the return type. For `Task<T>`, use `T`) | The return type implements or inherits the interface | The return type is a sealed class and does not implement the interface | All others (interface, class that is not sealed) |
| Instance | Never | Always | Never |

Known limit: the analysis cannot see an interface that a different generator adds to a partial type. The generator decides that such a type needs no disposal. The user can list the interface on a partial declaration that the user writes (`partial class Foo : IDisposable;`). The interface list is the union of all partial declarations, and the implementation can stay in the generated part.

## Construction plan

The construction plan is the final result of the analysis. The code that generates the container and the service collection extension reads only the construction plan. It does not go back to query types or attributes. There is one plan for each closed definition:

| Field | Content |
| --- | --- |
| Identity, key, lifetime, tags, whether it is asynchronous, disposal kind | As described above |
| List of service types | The types after closing. Each service type that is not the implementation type itself has a decorator chain |
| Creation kind | See the table below |
| Steps | In the sequence that [Order](Annotations.spec.md#order) gives: constructor arguments and object initializer, assignments of fields and properties, synchronous methods, asynchronous methods |
| Each argument | One **resolution result** |
| Decorator chain | For each layer: creation kind, position of the inner parameter, steps, whether it is asynchronous, disposal kind |
| Suppressor | Only for a derived registration in the assembly view |

| Source | Creation kind |
| --- | --- |
| Implementation type of this assembly | `new Impl(...)` |
| Factory of this assembly | Call the static method |
| Instance of this assembly | Read the static member |
| Any imported definition or decorator | Call the construction entry of the module (see [Construction entry](Module.Output.spec.md#construction-entry)). The arguments follow the dependency list of the module info |

A resolution result is one of these:

- Resolved (the target closed definition, the service type, the wrapper structure)
- Built-in
- Fallback (type, key, whether it is required)
- Default value
- Keep the initializer
- Key expression (`[ServiceKey]`)
- Argument of a `Func`
- Error node

## Incremental pipeline

- Only value models that can be compared flow through each stage of the analysis. They contain no `ISymbol`, `SyntaxNode`, `Location`, or `Compilation`.
- The stages are divided so that an unrelated edit does not run the later stages again:

  | Stage | Input | Output |
  | --- | --- | --- |
  | Collect declarations | Each attribute (`ForAttributeWithMetadataName`) | Declarations, plus a **type summary** of each referenced type (constructors, injected members, constraints, implemented interfaces, disposal kind) |
  | Scan resolve calls | The calls that pass the syntax filter | Demands |
  | Import | The module info strings on the referenced assemblies | The imported instance definitions and demands. The content of the string is the cache key |
  | Views | The results of the three stages above | The instance definitions and demands of each view. A step before it merges the declarations of the registration scope of each `ExplicitOnly` container, so that an edit in the assembly scope does not merge them again |
  | Close, resolve, check | A view | Construction plans, diagnostic data |
  | Generate | Construction plans | Source code |

- The [check of generic constraints](#check-of-generic-constraints) is an exception. It needs the symbols, so closing reads the compilation and finds the symbol of each type reference again. Closing reads the compilation only when an open registration of the assembly has a constraint, or when a module of the view gives an accept entry. Closing then runs again for each change of the compilation. Its output is a value model, so the stages after it stay cached when the output does not change. No symbol leaves the closing step. See [ADR IocRewrite/0024](../adr/0001_IocRewrite/0024_ClosingReadsTheCompilation.md).
- The accept entries of a module are the second exception (see [Accept entry](Module.Output.spec.md#accept-entry) in Module output). Their constraints need the symbol of each hidden type. A step of its own reads the compilation, and only when the module has a hidden type. Its output is a value model too.
- The generator reports diagnostics through the two pipelines (see [Two pipelines](Diagnostics.spec.md#two-pipelines)). The model stores only the diagnostic ID, the message arguments, the file path, and the span.

## See also

- [Registration and resolution semantics](Semantics.spec.md)
- [How the generator reads annotations](Annotations.spec.md)
- [Module output](Module.Output.spec.md)
- [Module info JSON](Module.Json.spec.md)
- [Container output](Container.Output.spec.md)
- [Service collection extension output](ServiceCollection.Output.spec.md)
- [Diagnostic list](Diagnostics.spec.md)
