# Service collection extension output

> Parent document: [Constitution](../Constitution.md). If this document and the constitution disagree, the constitution wins.

The key words MUST, MUST NOT, SHOULD, SHOULD NOT, and MAY in this document are to be interpreted as described in BCP 14 (RFC 2119, RFC 8174) when, and only when, they appear in all capitals.

## Overview

An assembly marked with `[assembly: IocServiceCollectionExtensions]` generates one service collection extension: an `IServiceCollection` extension method named `Add{Name}`. The method is opt-in (see [Conditions for generation](#conditions-for-generation)). It registers the complete dependency graph of the [assembly view](Analysis.Model.spec.md#views) (Analysis model, section "Views") in the `IServiceCollection`. MS.DI owns the instances: MS.DI handles lifetime, caching, the selection of a single service, and disposal.

As with the container, the service collection extension registers everything. The complete dependency graph has two parts:

- The instance definitions of the scope of this assembly.
- The instance definitions of all imported modules, indirect imports included.

The method creates the internal types of other assemblies through the construction entries of the modules.

The service collection extension supports all features of [Semantics](Semantics.spec.md). It implements them with `sp => ...` factory delegates. The exceptions are:

- An instance registration (see [Registration for each lifetime](#registration-for-each-lifetime)).
- An asynchronous service (see [Asynchronous closed definitions](#asynchronous-closed-definitions)).

The service collection extension and the container use the same [construction plan](Analysis.Model.spec.md#construction-plan) (Analysis model, section "Construction plan"). The differences are:

| Item | Container | Service collection extension |
| --- | --- | --- |
| Tags | Compile time (`IncludeTags`) | Run time (a parameter of the method) |
| Checks | Full check | Definite check, plus `SGIOC405` and `SGIOC504` |
| A single service with more than one candidate | Compile-time error | MS.DI takes the last registration. A [definite ambiguity](#definite-ambiguity) is a Warning |
| Missing dependency | Compile-time error or fallback | MS.DI throws at run time |
| Disposable Transient | Compile-time error | Allowed. MS.DI disposes it |

## Conditions for generation

The service collection extension is opt-in. The generator generates it only for an assembly that has the assembly-level attribute below.

```csharp
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
[Conditional("SOURCEGEN")]
public sealed class IocServiceCollectionExtensionsAttribute : Attribute
{
    public string? Name { get; init; }
}
```

```csharp
[assembly: IocServiceCollectionExtensions(Name = "App")]
```

- The name of the attribute matches the generated class `{Name}ServiceCollectionExtensions`. The `Name` property of the attribute gives the `{Name}` part of the method name. The attribute is the only source of the method name.
- An assembly without this attribute does not generate a service collection extension. The definite check, the module output, and the containers are not affected.
- When the assembly has this attribute but the assembly view has no instance definition (its own or imported), the generator still generates the method. The method does only the [guard against duplicate registration](#guard-against-duplicate-registration).
- When the definite check has an Error, the generator does not generate the method (see [Checks](#checks)).
- Reason: each service collection extension contains all the modules that it imports. If each assembly generated one, the registration code of a module that is imported through several levels would compile again at each level. The user could also think that the method of each module must be called.

## Method

```csharp
namespace {RootNamespace};

public static class {Name}ServiceCollectionExtensions
{
    public static IServiceCollection Add{Name}(this IServiceCollection services, params ReadOnlySpan<string> tags);
}
```

| Item | Source |
| --- | --- |
| `{Name}` | `IocServiceCollectionExtensionsAttribute.Name`. When it is not set, the assembly name. Characters that are not identifier characters (including `.`) are removed. When no character remains, or when the first character that remains cannot start a C# identifier (for example a digit), the generator reports `SGIOC108` and does not generate the method |
| Namespace | The MSBuild property `RootNamespace`. When it is not set, the assembly name. A part that is a C# keyword gets `@`, so `My.event` becomes `My.@event`. The generator does not check the namespace. When it is not a valid namespace, the compiler reports an error in the generated file |
| `tags` | The tags to include. An instance definition without tags is always registered. An instance definition with tags is registered only when at least one of its tags is in `tags`. A derived registration that records a suppressor has one more condition (see [Tags](#tags)) |

- The class name contains `{Name}`. This prevents two classes with the same name when two assemblies use the same namespace.
- The user calls only the service collection extension of the final assembly. A module MUST NOT be imported and also have its own service collection extension called separately. On a violation, the [guard against duplicate registration](#guard-against-duplicate-registration) throws at run time.

## Guard against duplicate registration

Before it registers any service, the service collection extension checks for markers and leaves markers. The `SourceGen.Ioc` library gives:

```csharp
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001")]
public sealed class IocRegistrationMarker
{
    public string Assembly { get; }   // The name of the registered assembly
    public string Method { get; }     // The method that registered it, for example "App.AppServiceCollectionExtensions.AddApp"

    // Checks if one of the assemblies already has a marker. If yes, it throws. If no, it adds a marker for each one
    public static void Enter(IServiceCollection services, string method, params ReadOnlySpan<string> assemblies);
}
```

- `assemblies` holds all the assemblies that the assembly view covers: this assembly and the assemblies of all imported modules, including indirect imports. They are sorted by name with ordinal comparison.
- A marker is registered as an instance with `IocRegistrationMarker` as the service type. MS.DI does not dispose an object that is registered as an instance. The check scans `services` linearly one time.
- When one of the `assemblies` already has a marker, the method throws `InvalidOperationException`. The message names that assembly, the method that registered it before, and the rule "call only the method of the final assembly". In this case `services` is not modified.
- The guard stops three situations:
  - The same service collection extension is called two times. This includes one call for each of two different sets of tags: all tags MUST be given in the same call.
  - A module is imported, and its own service collection extension is also called separately, in either order.
  - The host calls two service collection extensions that import the same module. This combination is not supported. In this case the user MUST create a final assembly that imports both.
- This is not a compile-time check. A compile-time diagnostic is left for a later evaluation, because the project of the caller does not always have the generator.

## Registration order

The method processes the closed definitions one by one in their [ordering](Analysis.Model.spec.md#ordering) (Analysis model, section "Ordering"): derived registrations first, then concrete registrations. For a single service, MS.DI takes the last registration. For a collection, MS.DI uses the registration order. Thus:

- A concrete registration wins over a derived registration, the same as in the container.
- The order of a collection is the same as in the container, without the merge with the fallback.
- When more than one concrete registration gives the same "service type + key", the last one in the ordering wins. In the container this situation is a compile-time error.
  - The sort name decides the winner. The assembly that declares the registration and the direction of the imports have no effect. **A registration of this assembly does not override a registration of an imported module.** This differs from the MS.DI convention that a later registration overrides an earlier one.
  - To replace an implementation that a module gives, use a different key. As an alternative, the module gives that registration with a tag, and the composition root decides whether to enable it.
  - This applies only inside one service collection extension. A service that the user registers after the call to the service collection extension still overrides it by the rules of MS.DI.

## Tags

At its start, the method converts `tags` to one boolean value for each tag. The registration of each closed definition that has tags is inside the related condition.

- When a derived registration records a [suppressor](Analysis.Model.spec.md#suppression) (Analysis model, section "Suppression"), it is registered only when the suppressor is not included. The method filters first, then suppresses.
  - The condition of such a derived registration has two parts. The call includes one of its own tags (when it has tags). The call includes no tag of the suppressor.
  - The derived registration and its suppressor have the same implementation type and key. The names of the generated members of the derived registration use a different hash, so the two sets of members have different names.
- The registrations of decorator chains, wrapper types, and collections follow the closed definition that they belong to. A collection type whose element is the service itself has no condition (see [Wrapper types and collections](#wrapper-types-and-collections)).
- The content of a dictionary is decided by the tags at the call to the service collection extension. When one key still has more than one instance definition after concrete registrations win, the service collection extension throws `InvalidOperationException`. It throws before it registers a service. The message lists each registration of that key, also one that the tags of the call exclude.
  - A concrete registration wins over a derived registration of the same key only when the tags of the call include it. Thus a derived registration is in the dictionary only when the call includes no concrete registration of its key.
  - A derived registration that records a suppressor has the same name as the suppressor, so the message adds `(derived registration)` to it.
- The same applies to the content of a collection of `KeyValuePair<TKey, X>`. A candidate of a dictionary or of such a collection can have tags. The factory delegate of the registration then captures the boolean values of the tags.
- A hidden registration that only a closed definition with tags uses has the same condition.

## Registration of closed definitions

### Creation method

The generator generates one private static creation method for each closed definition. Its content is the construction plan:

```csharp
private static global::Mod.Service __Create_Service(global::System.IServiceProvider sp)
    => new global::Mod.Service(
        global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<global::Mod.IRepo>(sp));
```

Each dependency is always resolved from `sp` (see [Dependency resolution](#dependency-resolution)). The target is not decided at compile time.

The creation method of a factory calls the static method. When the method returns `null`, the creation method throws `InvalidOperationException`, the same as the [container](Container.Output.spec.md#resolution-of-a-closed-definition) (Container output, section "Resolution of a closed definition"). A holder never holds `null`, and a registration of a service type never returns `null` for a factory. MS.DI accepts `null` from a factory delegate, so this is a [documented difference](../Constitution.md#8-documented-differences-from-msdi) (see [ADR IocRewrite/0021](../adr/0001_IocRewrite/0021_NullFromFactoryThrows.md)).

The creation method of an asynchronous factory is an `async` method that awaits the task of the static method. The static method can return `null` in place of a task, or a task whose result is `null`. In the two cases, the task of the creation method fails with `InvalidOperationException`.

The creation method of an instance registration reads the static member, with the same check for `null`. Only a wrapper type, a collection, a `KeyValuePair` and a dictionary use it, because each of them is an object of its own that holds the instance. The registration of each service type does not use it (see [Registration for each lifetime](#registration-for-each-lifetime)). It reads the static member one time, when `Add{Name}` runs, and passes the object to MS.DI. When the member is `null`, MS.DI throws `ArgumentNullException` at that call.

For an imported instance registration, the creation method and the registration in `Add{Name}` call the construction entry of the module in place of the static member. `Add{Name}` calls it one time. When the member is `null`, the entry throws `InvalidOperationException`.

An `in` or `ref readonly` parameter gets its value through a local variable of the creation method, and the call passes the variable with `in`. A value that is passed directly to a `ref readonly` parameter gives warning CS9193. The generated code MUST NOT have warnings. A `ref` or `out` parameter cannot take a resolved value. The compiler reports that error in the generated code. The generator reports no diagnostic (see the [constitution](../Constitution.md)).

### Holder

MS.DI can address a registration only by "service type + key". All service types of one closed definition must share one instance, and a wrapper type must be able to point to a specific closed definition. For this, the instance of a Singleton or Scoped closed definition is put in a **holder**, which is registered with a key that is private to the generator. A decorator chain has its own holder (see [Decorator chain](#decorator-chain)). A Transient closed definition can have a holder only when it has a decorator chain.

The `SourceGen.Ioc` library gives:

```csharp
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001")]
public sealed class IocHolder<T> : IDisposable, IAsyncDisposable
{
    public T Value { get; }
    // Fills a holder of Deferred, and returns value. On disposal, the holder does not dispose value. It disposes only inner, in sequence
    public T Fill(T value, params ReadOnlySpan<object> inner);
}

[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001")]
public static class IocHolder
{
    // On disposal, disposes value
    public static IocHolder<T> Own<T>(T value);
    // On disposal, does not dispose value. It disposes only inner, in sequence (the layers of the decorator chain that it owns, outer layers first. For Transient, the last one is the implementation instance)
    public static IocHolder<T> Chain<T>(T value, params ReadOnlySpan<object> inner);
    // Holds the Task of an asynchronous service. On disposal, it handles the result of the Task (see "Asynchronous closed definitions")
    // provider is the provider of the factory delegate. The holder asks it when the Task fails (see "Disposal of OwnTask")
    public static IocHolder<Task<T>> OwnTask<T>(Task<T> task, IServiceProvider provider);
    // Holds the Task<S> of a service type of an asynchronous service. It disposes nothing, and it uses provider as OwnTask does
    public static IocHolder<T> KeepTask<T>(T task, IServiceProvider provider) where T : class;
    // Creates an empty holder. Fill gives it the objects later (see "Decorator chain")
    public static IocHolder<T> Deferred<T>();
}
```

`IocHolder` is the only type that is responsible for disposal. Synchronous and asynchronous services share it. Thus there is only one set of disposal rules.

- The service type is `IocHolder<instance type>`. When the instance type is inaccessible, it is `IocHolder<object>`. The key is a `private static readonly object` in the generated class.
- The holder of a disposable Transient that a wrapper type resolves has the service type `IocHolder<S>`. It has one private key for each service type `S` of the closed definition (see [Number of disposals](#number-of-disposals)).
- The holder of the task of a service type `S` of a Singleton or Scoped asynchronous closed definition has the service type `IocHolder<Task<S>>`. When `S` is inaccessible, it is `IocHolder<object>`. It has one private key for each such service type (see [Asynchronous closed definitions](#asynchronous-closed-definitions)).
- The registration uses the holder type and not the real service type, so that it does not pollute the result of `GetKeyedServices<S>(KeyedService.AnyKey)`. MS.DI includes all keyed registrations of the same service type in that result.
- The holder is the only object that MS.DI always tracks. On disposal, it disposes the objects that it owns. The holder of an instance disposes the instance. The holder of a decorator chain disposes the layers that it owns. For Singleton and Scoped, it owns each layer. For Transient, it owns the middle layers and the implementation instance.
- An exception during the disposal of a holder follows the rules of the [container](Container.Output.spec.md#exceptions) (Container output, section "Exceptions"):
  - When the holder owns more than one object and one of them throws, the holder continues to dispose the others and throws after all are done. When there is only one exception, the holder throws it unchanged. When there is more than one, the holder wraps them in an `AggregateException`.
  - `DisposeAsync` calls `IAsyncDisposable.DisposeAsync` first. It calls `IDisposable.Dispose` only when the object does not implement `IAsyncDisposable`.
  - When synchronous `Dispose` finds an object that implements only `IAsyncDisposable`, the holder does not dispose it. The holder creates an `InvalidOperationException`, which is counted the same way. Its message follows MS.DI: the type implements only `IAsyncDisposable`, and the caller should use `DisposeAsync`. MS.DI does the same for the objects that it tracks itself. Thus the result of synchronous disposal is the same for one definition, whichever service type the caller resolved.
  - After a holder throws an exception, MS.DI stops the disposal of the other services, the same as for an ordinary service.

### Registration for each lifetime

`n` is a closed definition. `S` is one of its service types, including its own type.

| Lifetime | Hidden registration | Registration of each service type `S` |
| --- | --- | --- |
| Singleton, Scoped | `IocHolder<instance type>` with the same lifetime. The factory delegate calls the creation method | The same lifetime. The factory delegate takes the instance from the holder and casts it to `S` |
| Transient | None. There are two exceptions. A service type with a decorator chain can have a holder of the chain (see [Decorator chain](#decorator-chain)). A disposable Transient that a wrapper type resolves has a holder (see [Number of disposals](#number-of-disposals)) | Transient. The factory delegate calls the creation method directly |
| Instance registration | None | MUST use the overload that **takes the instance directly**. It MUST NOT use a factory delegate. With a factory delegate, MS.DI would dispose that static object |

- For consistency, a Singleton or Scoped closed definition always uses a holder, also when it has only one service type.
- When the service type has a key, the method uses the keyed registration methods. For the key expression, see [Module info JSON](Module.Json.spec.md#key) (section "Key").
- When the type is accessible, the method uses the generic registration methods. A static cast `(S)instance` makes a type error appear at compile time. When the type is inaccessible (an imported internal type), the method gets the `Type` from the [type entry](Module.Output.spec.md#type-entry-and-wrapper-entry) of the module (Module output, section "Type entry and wrapper entry"). It uses the registration method that takes a `Type`, which creates a non-generic `ServiceDescriptor`.
- An imported closed definition is created with the [construction entry](Module.Output.spec.md#construction-entry) of the module (Module output, section "Construction entry").

### Decorator chain

For a service type `S` that has a decorator chain:

| Lifetime | Hidden registration | Registration of `S` |
| --- | --- | --- |
| Singleton, Scoped | `IocHolder<S>`: its value is the outermost layer, and it owns each layer of the chain | Takes the outermost layer from the holder of the chain |
| Transient | When one of the middle layers or the implementation instance is disposable: `IocHolder<S>` (Transient). Its value is the outermost layer, and it owns the middle layers and the implementation instance. In all other cases: none. A decorator chain occurs only on a registration of an implementation type, so the generator knows at compile time whether the objects are disposable | When there is a holder of the chain, takes the outermost layer from it. If not, creates the complete chain directly and returns the outermost layer |

Each decorator layer MUST be disposed, and the decorated implementation instance too. MS.DI tracks only the objects that a factory delegate returns. Thus the generated code MUST give each other object to MS.DI to track separately, through a holder:

- The outermost layer: the registration of `S` returns it, and MS.DI tracks it.
  - For Singleton and Scoped, the holder of the chain owns the outermost layer too. A wrapper type (`Lazy<S>`, `Func<S>`, a `KeyValuePair`, a dictionary) takes the outermost layer from the holder. Thus the layer can exist when no registration of `S` returned it, and only the holder can dispose it. When a registration of `S` also returned the layer, MS.DI disposes it one more time (see [Number of disposals](#number-of-disposals)).
  - For Transient, the holder of the chain does not own the outermost layer. Thus a resolution of `S` disposes each object one time.
- The middle layers: the holder of the chain disposes them, outer layers first and inner layers last.
- The implementation instance: for Singleton and Scoped, the holder of the instance disposes it. For Transient, there is no holder of the instance, and the implementation instance is not the return value of a factory delegate. Thus MS.DI does not track it, and without special handling its `Dispose` is not called (tested, see the ADRs). For this reason the holder of the chain disposes it after the middle layers.

MS.DI disposes the objects that it tracks in the reverse order of their creation. The creation order is the holder of the instance (Singleton and Scoped), the holder of the chain, the outermost layer. Thus the disposal order is the outermost layer, the layers that the holder of the chain owns (outer layers first), the implementation instance. This is the same as in the container. The facts below hold for all three lifetimes (tested, see the ADRs):

- The order is as given above.
- For Transient, each resolution gets an independent chain, and each object is disposed exactly one time.
- A keyed definition behaves the same.
- The holders are not in the results of `GetServices<S>()` and `GetKeyedServices<S>(AnyKey)`.

A `Func<A..., S>` builds the chain in generated code, with the arguments of its caller. A factory delegate of MS.DI cannot receive these arguments. Thus the holder of the chain cannot come from a factory delegate that builds the chain. When a Transient chain has a holder (see the table above), the generated code uses an empty holder:

- The method registers a Transient `IocHolder<S>` with a second private key. Its factory delegate returns `IocHolder.Deferred<S>()`.
- Each call of the `Func` first resolves one empty holder from `sp`, and MS.DI tracks it. Then the call creates the instance and builds the layers. `Fill` gives the middle layers and the implementation instance to the holder.
- The holder does not own the outermost layer. The caller of the `Func` disposes it (see [Wrapper types and collections](#wrapper-types-and-collections)). Thus each object is disposed one time.
- After the disposal of the scope that resolved the `Func`, the resolution of the holder throws `ObjectDisposedException` before the call creates an object.
- The disposal of the holder can occur during the call. `Fill` then disposes each object of the chain, the outermost layer too, and throws `ObjectDisposedException`. No caller can receive an exception of that disposal, so it goes to the [dispose-exception callback](Container.Output.spec.md#dispose-exception-callback) (Container output, section "Dispose-exception callback").
- MS.DI keeps each holder until the disposal of the scope that resolved the `Func`. A `Func` that the caller calls many times thus collects the middle layers and the implementation instances until that disposal.

A `Func<A..., S>` of a chain that has no holder, or of a service type with no chain, uses no holder. For the reasons, see [ADR IocRewrite/0023](../adr/0001_IocRewrite/0023_HolderOfAChainFromAFuncWithArguments.md).

### Number of disposals

MS.DI tracks each object that a factory delegate returns. Thus the same Singleton or Scoped instance is disposed more than one time: one time by the holder of the instance, and one time by each service type registration that returns it. The same applies to the outermost layer of a Singleton or Scoped decorator chain. The holder of the chain disposes it one time. MS.DI disposes it one more time when the registration of its service type returned it. For Transient, each service type creates its own instance, and each object is disposed only one time. This is a [documented difference](../Constitution.md#8-documented-differences-from-msdi) of the constitution. By .NET convention, `Dispose` MUST be safe to call more than one time.

MS.DI does not track an object that the generated code creates inside a `Lazy<S>`, a `Func<S>`, a `KeyValuePair`, or a dictionary. No factory delegate returns that object.

A Transient `S` needs special handling there when its object can be disposable. This is the case when the type is disposable, or when a factory does not show the type at compile time. The generated code registers a Transient `IocHolder<S>` with a private key and resolves the object through it. MS.DI tracks the holder, and the holder disposes the object one time. The service type of this registration is the holder, so the registration is not in the results of `GetKeyedServices<S>(AnyKey)`.

When a Transient is not disposable, the generated code creates it directly. `Func<A..., S>` does not use this holder: its caller disposes the object that the `Func` returns (see [Wrapper types and collections](#wrapper-types-and-collections)). For the other objects of its decorator chain, see [Decorator chain](#decorator-chain). For the reasons, see [ADR IocRewrite/0022](../adr/0001_IocRewrite/0022_DisposableTransientInWrapper.md).

A wrapper of a disposable Transient resolves the holder from `sp`. Thus it throws `ObjectDisposedException` after the disposal of the scope that resolved the wrapper. A wrapper of a Transient that is not disposable does not do this check.

MS.DI keeps each holder until the disposal of the scope that resolved the wrapper. A `Func<S>` that the caller calls many times thus collects its disposable objects until that disposal. A Singleton that holds a `Func<S>` resolves from the root provider, so the root provider keeps the objects until the application disposes it. MS.DI does the same for a disposable Transient that the root provider resolves directly.

## Asynchronous closed definitions

The service collection extension does not register `Task<T>`. MS.DI tracks and disposes the Task that a factory delegate returns. A Task that is not complete throws when it is disposed, and this stops the disposal of the other services (tested, see the ADRs).

The method registers an asynchronous service with a hidden holder. The holder caches the Task and, on disposal, disposes the result of the Task. The dependency site gets the Task through a stand-in type that disposes nothing. Thus an asynchronous service needs two roles. Two types fill them.

| Role | Type | Does it dispose something? |
| --- | --- | --- |
| Owner: caches the Task and, on disposal, disposes its result | `IocHolder<Task<T>>`, created with `IocHolder.OwnTask` | Yes |
| Stand-in for `Task<S>`: lets a dependency site get the Task by "service type + key" | `IocTask<S>` | No. It does not implement `IDisposable` |

```csharp
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001")]
public sealed class IocTask<T>(Task<T> task) : IIocTask
{
    public Task<T> Task { get; } = task;
}

// Gives the task when the generated code cannot write T
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001")]
public interface IIocTask
{
    Task Task { get; }
}
```

| Registration | Service type | Key | Content |
| --- | --- | --- | --- |
| Hidden owner | `IocHolder<Task<instance type>>` | The private key | `IocHolder.OwnTask(asynchronous creation method(sp), sp)` |
| Holder of the task of `S`, only for some service types (see below) | `IocHolder<Task<S>>` | A private key for each such service type | `IocHolder.KeepTask(Task<S>, sp)`. The `Task<S>` is the projection of the Task of the owner. For a decorator chain and for an inaccessible `S`, see below |
| Each service type `S` | `IocTask<S>` | The key of the closed definition | The `Task<S>` from the holder of the task of `S`. When `S` has no holder of the task, the projection of the Task of the owner |

- All these registrations have the same lifetime as the closed definition. A Transient closed definition also has an owner, so that MS.DI tracks the owner and disposes the result.
- The projection converts the instance to `S` with a static cast, the same as in the [container](Container.Output.spec.md#asynchronous-closed-definitions) (Container output, section "Asynchronous closed definitions").
- A Singleton or Scoped closed definition has a holder of the task for each service type `S` whose `Task<S>` is not the Task of the owner. This is the case when `S` is not the instance type, or when `S` is inaccessible. The holder keeps one `Task<S>` for a Singleton, and one for each scope for a Scoped. It does not dispose anything: the owner disposes the result. It observes a failure of its `Task<S>` by the same rule as the owner (see [Disposal of `OwnTask`](#disposal-of-owntask)). The service type of the holder is not `IocTask<S>`, so the holder is not in the result of `GetKeyedServices<IocTask<S>>(KeyedService.AnyKey)`.
- Thus all requests in one scope get the same `Task<S>` of a Singleton or Scoped closed definition. This applies to the dependency site, a wrapper of `Task<S>` other than `Func<A..., Task<S>>`, a `KeyValuePair<TKey, Task<S>>`, and a dictionary. This is the same as in the [container](Container.Output.spec.md#asynchronous-closed-definitions) (Container output, section "Asynchronous closed definitions"). A Transient closed definition has no holder of the task, because each request creates a new instance. For the reasons, see [ADR IocRewrite/0037](../adr/0001_IocRewrite/0037_SameTaskOfAServiceTypeInAScope.md).
- The sources of the keys:
  - The private key is a `private static readonly object` field in the generated class of the service collection extension. There is one for each closed definition, the same as for the [holder](#holder). Code outside the class cannot get this object, so it cannot collide with another registration.
  - The key of the closed definition is the key that the user gives on the registration attribute. When no key is given, the registration is not keyed.
- When a dependency site asks for `Task<S>`, the generated code resolves `IocTask<S>` from `sp` and reads `Task`. When there is more than one candidate, MS.DI takes the last registration. `IEnumerable<Task<S>>` gets all of them from `sp.GetServices<IocTask<S>>()`.
  - The generator decides this at compile time. The site uses `IocTask<S>` when a closed definition of the assembly view that provides `S` with the key of the site is asynchronous. A closed definition with tags counts too. In all other cases the site wraps the synchronous service with `Task.FromResult`.
  - The key of an asynchronous closed definition can have another identity than the key of the site, and be equal to it at run time (see [Keyed services](Semantics.spec.md#keyed-services)). The generated code then compares the two keys with `Equals`, as MS.DI does. The site uses `IocTask<S>` only when they are equal. When they are not equal, the service can come from a registration of the user, which has no `IocTask<S>`. The same rule applies to a wrapper that the site creates, and to a collection of `Task<S>` with a specified key.
  - A registered wrapper of `Task<S>`, such as `Lazy<Task<S>>`, points to its closed definition. It gets the `Task<S>` from the holder of the task of that closed definition. When there is no holder of the task, it gets the Task from the owner. A `Func<A..., Task<S>>` creates a new instance for each call, so it creates its `Task<S>` itself.
- When `S` is inaccessible, the method cannot write `IocTask<S>`. The module gives a type entry and a wrapper entry for it (see "Which types have a type entry" in [Module output](Module.Output.spec.md#which-types-have-a-type-entry), and [ADR IocRewrite/0033](../adr/0001_IocRewrite/0033_StandInOfAnErasedTask.md)):
  - The method registers `IocTask<S>` with the `Type` of its type entry. The wrapper entry of `IocTask<S>` creates the stand-in from the `Task<S>` that the wrapper entry of `Task<S>` creates. The holder of the task of a Singleton or a Scoped keeps that `Task<S>`, and its service type is `IocHolder<object>`.
  - A dependency site resolves `IocTask<S>` by that `Type` and reads the task through `IIocTask`. It passes the task as an `object`.
  - `IEnumerable<Task<S>>` gets the stand-ins with the type entry of `IEnumerable<IocTask<S>>`.
  - The keys are the same as for an accessible `S`, and MS.DI compares them with `Equals`.
- An asynchronous closed definition of the assembly view can provide `S`, with any key or without a key. Each synchronous closed definition that provides `S` then also registers an `IocTask<S>`. Its content is a completed Task of the synchronous service, and it has the lifetime and the key of the synchronous closed definition. Thus the site of `Task<S>` gets the last registration of all candidates, and `IEnumerable<Task<S>>` has each candidate.
  - A collection of all keyed registrations (`KeyedService.AnyKey`) reads the `IocTask<S>` of each key.
  - The collection that the method registers without a demand reads them too (see [Wrapper types and collections](#wrapper-types-and-collections)).
- When only a decorator is asynchronous, the creation method gives a completed task of the instance. When the creation fails, it gives a failed task. This is the same as in the [container](Container.Output.spec.md#asynchronous-closed-definitions) (Container output, section "Asynchronous closed definitions").
- An asynchronous closed definition has only wrappers of `Task<S>`. The method registers no `Lazy<S>` or `Func<S>` for it. A `KeyValuePair<TKey, S>`, a collection of them, and a dictionary with the value `S` do not contain it, the same as `sp.GetServices<S>()`.
- The `S` of an asynchronous service has no registration itself. `sp.GetService<S>()` is `null`, and `sp.GetServices<S>()` has only the synchronous candidates (both are [documented differences](../Constitution.md#8-documented-differences-from-msdi)).

### Disposal of `OwnTask`

The behavior depends on the state of the Task at disposal. It is the same as in the [container](Container.Output.spec.md#asynchronous-closed-definitions-1) (Container output, section "Asynchronous closed definitions" under "Disposal").

| State of the Task | `DisposeAsync` | `Dispose` |
| --- | --- | --- |
| Completed successfully | Disposes the result | The same |
| Faulted or canceled | Skips. The creation method itself disposes the objects that it created when it fails (see [Failure during creation](#failure-during-creation)) | Skips |
| Not complete | Waits for it to complete and ignores its exception. On success, disposes the result | Does not wait. Attaches a continuation that disposes the result after the Task completes successfully |

- The holder does not read the exception of a Task that failed before disposal started, the same as the [container](Container.Output.spec.md#asynchronous-closed-definitions-1) (Container output, section "Asynchronous closed definitions" under "Disposal"). The caller that got the `Task<S>` awaits it. The dispose-exception callback does not receive the failure of a creation. See [ADR IocRewrite/0020](../adr/0001_IocRewrite/0020_CreationFailureAtDisposal.md).
- A Task that fails after disposal started has an observer, the same as in the container. This applies to the Task of each `OwnTask` holder and to the `Task<S>` of each holder of the task. Such a failure gives no signal when no caller awaits the Task.
  - "Disposal started" means the start of the disposal of the provider that owns the holder: the scope, or the root for a Singleton. MS.DI gives no event for this. It disposes its services one after the other. Thus a holder cannot use its own disposal as that moment. MS.DI can dispose another service first, wait for it, or stop after an exception (tested, see the ADR).
  - Thus each holder gets the provider of its factory delegate. When its Task fails, the holder asks that provider for a service. A provider of MS.DI throws `ObjectDisposedException` for each resolution from the start of its disposal (tested, see the ADR). The holder then reads the exception of the Task. When the provider gives the service, the holder does not read the exception.
  - A Task that already failed when the provider creates the holder gets this check at that moment. The disposal of the provider can start while the factory delegate of the holder runs. MS.DI then disposes the holder and throws `ObjectDisposedException`, so the caller gets no Task.
  - The disposal can also start after that check and before MS.DI tracks the holder. A Task that already failed has no observer in this case.
  - A scope of MS.DI also throws after the disposal of its root started. Thus a holder in a scope that is not disposed observes a failure after the disposal of the root started. The container does not do this for a scope. The use of a scope after the disposal of its root is an error of the caller.
  - With a provider that does not throw `ObjectDisposedException` after its disposal started, no holder observes a failure in this way.
  - The stand-in disposes nothing and observes nothing. It gives the `Task<S>` of the holder of the task, or the Task of the owner.
  - A Transient closed definition has no holder of the task. Each request creates a new projection, or a new `Task<S>` of the chain, and nothing observes it. The container does not keep the `Task<S>` of a Transient either. The owner of a Transient, and the owner of each chain, is an `OwnTask` holder. It observes its own Task by the rule above.
- An exception from the disposal of the result is **thrown** by the rules of the [holder](#holder), the same as for a synchronous service. MS.DI then stops the disposal of the other services. The holder does not give these exceptions to the dispose-exception callback. When the disposal of an object that MS.DI tracks directly fails, the exception is always thrown. If the holder hid the exception, the same kind of error would or would not stop the disposal, as a function of whether a holder wraps the object.
- Only the continuation in the lower right cell of the table gives its exception to [`IocContainerGlobalOptions.OnDisposeException`](Container.Output.spec.md#dispose-exception-callback) (Container output, section "Dispose-exception callback"). When the continuation runs, `Dispose` returned long before, and no caller can receive the exception. When the result is a decorator chain and more than one layer fails, each exception goes to the callback separately.
- The continuation does not have the limits of synchronous `Dispose`. It disposes the result by the rules of `DisposeAsync` (it calls `IAsyncDisposable.DisposeAsync` first). Thus a result that implements only `IAsyncDisposable` is also disposed.
- A Task that is not complete at synchronous `Dispose` is a situation with **no guarantee** (tested, see the ADRs). The continuation guarantees only that each object is disposed exactly one time in the end. It does not guarantee the order: with a decorator chain, the implementation instance can be disposed before a decorator. It also does not guarantee that the dependencies used during creation are still valid: the scope is already disposed, and a decorator created after that can get a disposed dependency. When there are asynchronous services, the user SHOULD use `DisposeAsync`. It waits for the initialization to complete, and the order and the validity are correct.
- Only the owner disposes the result of an asynchronous definition, one time, whatever the number of its service types. `IocTask<S>` is not disposable, the holder of the task disposes nothing, and `Task<S>` is not the return value of a factory delegate. This differs from synchronous Singleton and Scoped definitions (see [Number of disposals](#number-of-disposals)).

### Asynchronous decorator chain

When a service type `S` has a decorator chain, the layers can be created only after the Task of the instance completes. Thus the owner of the chain is also an `OwnTask`:

| Registration | Service type | Key | Content |
| --- | --- | --- | --- |
| Owner of the chain | `IocHolder<Task<IocHolder<S>>>` | The private key | `IocHolder.OwnTask(asynchronous chain-building method(sp), sp)` |
| `S` | `IocTask<S>` | The key of the closed definition | The task of `Value` (the outermost layer) of the Task of the owner of the chain. For a Singleton and a Scoped, the holder of the task of `S` keeps this task (see [Asynchronous closed definitions](#asynchronous-closed-definitions)) |

- The asynchronous chain-building method waits for the Task of the instance, creates the layers, and returns `IocHolder.Chain<S>(outermost layer, outermost layer, middle layers...)`. `inner` **includes the outermost layer**. `S` itself has no registration, so MS.DI does not track the outermost layer, and the holder MUST dispose it.
- The result of `OwnTask` is an `IocHolder<S>`. To dispose it is to dispose the complete chain, outermost layer first. The hidden owner disposes the implementation instance, for all lifetimes.
- A generated asynchronous method (a creation method or a chain-building method) resolves all its dependencies from `sp` before the first `await`. There are two reasons. After an `await`, the scope can already be disposed. MS.DI also disposes in the reverse order of creation: a dependency that is resolved after an `await` is tracked later and disposed earlier than the object that uses it. This occurs when the Task of the instance is not complete at the time of resolution (tested, see the ADRs).
- The chain-building method gets the owner of the instance from `sp` **last**, after all dependencies of the decorators. The disposal order of MS.DI depends on the sequence of resolution. If the owner of the instance is resolved first, the dependencies of the decorators are disposed between the chain and the implementation instance (tested, see the ADRs).
- Thus the disposal order is: the owner of the chain (outermost layer, middle layers), then the owner of the instance (implementation instance), then the dependencies of the decorators.
- When the `Dispose` of a decorator layer throws, the other layers of the chain are still disposed (the rules of the [holder](#holder)). But MS.DI then stops, and the implementation instance, which comes later, is not disposed.
- A `Func<A..., Task<S>>` builds the chain in generated code, the same as a `Func<A..., S>` of a synchronous chain (see [Decorator chain](#decorator-chain)). It resolves the empty holder first, when the chain has one. Then it creates the task of the instance with the arguments of the caller. Then it resolves the dependencies of the layers and waits for the task. Then it creates the layers. `Fill` gives the middle layers and the implementation instance to the holder.
  - The caller disposes the outermost layer.

### Failure during creation

An asynchronous creation method or chain-building method has steps after `new` that can fail: asynchronous injection methods, and the constructors of the later decorator layers. In that case the Task ends as faulted, the owner has nothing to dispose, and the objects that were already created leak (tested, see the ADRs).

- For this reason, the generated asynchronous creation methods and chain-building methods have a try/catch. On failure or cancellation, the method disposes the objects that it already created, outer layers first and inner layers last. Then it throws the original exception again.
- The disposal follows the rules of `DisposeAsync`. An exception from the disposal itself does not replace the original exception. It goes to [`IocContainerGlobalOptions.OnDisposeException`](Container.Output.spec.md#dispose-exception-callback) (Container output, section "Dispose-exception callback").
- The chain-building method disposes only the layers that it created itself. The implementation instance belongs to the owner of the instance, which disposes it.
- With this correction, no object leaks in these cases (tested, see the ADRs): an asynchronous injection method of the instance fails, the constructor of a decorator layer throws, an asynchronous injection method of a decorator layer fails.

Synchronous creation methods and chain-building methods have the same problem, and the same rules apply:

- Creation method: when a step after `new` (the assignment of fields and properties, injection methods) throws, the method disposes the instance that it created. Then it throws the exception again.
- Chain-building method: when the creation of a decorator layer fails, the method disposes the layers that it already created, outer layers first. It disposes the implementation instance also, but only when the instance has no other owner, which is the Transient case. A Singleton or Scoped implementation instance is already in the holder of the instance, which disposes it.
- The generator generates the try/catch only when the instance is disposable and there are steps after `new` that can fail. The generator knows at compile time whether the instance is disposable.
- A synchronous method cannot wait. When the object implements `IDisposable`, the method calls `Dispose`. When the object implements only `IAsyncDisposable`, the method calls `DisposeAsync` but does not wait for it. The exception from that call goes to the dispose-exception callback, both when the call throws synchronously and when the returned Task fails later.
- An exception from the disposal itself does not replace the original exception. It goes to the dispose-exception callback. When there is more than one object to dispose, the method disposes them one by one. When the disposal of one object throws, the method continues to dispose the others, and each exception goes to the dispose-exception callback separately.
- No object leaks, and no object is disposed two times. The caller receives the same original exception object, and MS.DI does not wrap it (tested, see the ADRs).
- MS.DI does not cache a failure. Each retry calls the factory delegate again. MS.DI still tracks the dependencies that a failed attempt resolved, and it disposes them only when the scope or the provider is disposed. When a Singleton fails and is tried again repeatedly, these dependencies collect on the root. This is the original behavior of MS.DI, and this rule does not change it.

## Wrapper types and collections

Closed generics, wrapper types and dictionaries use the same analysis result as the container. The method registers each demand that the generator finds at compile time.

The method registers these only for the [demands](Analysis.Model.spec.md#sources-of-demands) in the assembly view (Analysis model, section "Sources of demands"). Unless stated differently, there is one registration for each "closed definition × service type". The registration points to **that** closed definition, through the holder or the creation method. Thus the rule of MS.DI that the last registration wins, and the collection of all registrations by MS.DI, work without more code.

| Demand | Registration | Lifetime |
| --- | --- | --- |
| `Lazy<S>` | One for each candidate | The same as the closed definition |
| `Func<S>` | One for each candidate. The delegate captures the `sp` of the factory delegate | Singleton when the closed definition is Singleton. If not, Transient |
| `Func<A..., S>` | One for each candidate | Transient |
| `Lazy<Task<S>>`, `Func<Task<S>>`, `Func<A..., Task<S>>` | The same as above. The content is the `Task<S>` of the candidate (see [Asynchronous closed definitions](#asynchronous-closed-definitions)). A `Func<A..., Task<S>>` creates a new one for each call. A synchronous candidate is wrapped with `Task.FromResult` | The same as above |
| `Task<S>` | **Not registered.** The dependency site gets it from `IocTask<S>`, or wraps a synchronous service with `Task.FromResult` | Not applicable |
| `KeyValuePair<TKey, X>` | One for each candidate, registered with a non-generic `ServiceDescriptor` | Transient |
| `IEnumerable<S>`, `IEnumerable<Lazy<S>>`, `IEnumerable<Func<S>>`, and other collections whose element is a reference type | **Not registered.** MS.DI collects them in registration order | Not applicable |
| `IEnumerable<Task<S>>` | The complete collection is registered as one service (because `Task<S>` has no registration) | Transient |
| A collection whose element is `KeyValuePair<TKey, X>` | The complete collection is registered as one service. With NativeAOT, MS.DI refuses to collect a collection whose element is a value type (tested, see the ADRs) | Transient |
| Other collection types (`IReadOnlyList<X>`, `X[]`, and so on) | The complete collection is registered as one service. The content comes from `IEnumerable<X>` | Transient |
| Dictionary | The complete dictionary is registered as one service | Transient |

- The table applies to the candidates of `S`. When `S` has no candidate, the method registers no wrapper for it. A dependency site that asks for a wrapper of such a service builds the wrapper itself (see [Dependency resolution](#dependency-resolution)).
- A collection of `KeyValuePair<TKey, X>` and a dictionary are registered without a key when the dependency site has no key or has `KeyedService.AnyKey`: the two ask for the same content (see [Grammar of wrapper types](Analysis.Model.spec.md#grammar-of-wrapper-types)). With a specified key, they are registered with that key.
  - For a specified key, the content has each candidate whose key is equal to it at run time, as `sp.GetKeyedServices<S>(key)` has. When the key of a candidate has another identity but can be equal (see [Keyed services](Semantics.spec.md#keyed-services)), the generated code compares the two keys with `Equals`.
- A collection type other than `IEnumerable<X>` whose element is the service itself is the exception. The method registers it for each demand (with no key or with a specified key), also when `X` has no candidate, and without a tag condition. Its content comes from `IEnumerable<X>` at run time, so it is correct for each set of tags and for each registration of the user.
- MS.DI resolves one registration with `KeyedService.AnyKey` only when its type is an `IEnumerable<T>`. MS.DI collects the registrations of `T` for it. This does not give the content for the two types below, so the method registers them also with the key `KeyedService.AnyKey` (see [ADR IocRewrite/0031](../adr/0001_IocRewrite/0031_AnyKeyForACollectionOrADictionary.md)):
  - `IEnumerable<KeyValuePair<TKey, X>>`, for each collection of `KeyValuePair<TKey, X>` that the method registers without a key. MS.DI collects only the single pairs that a demand registers, and it throws with NativeAOT.
  - `IEnumerable<Task<S>>`, for a demand with `KeyedService.AnyKey`. `Task<S>` has no registration.
- A candidate of `S` can be asynchronous, with any key or without a key. The method then registers `IEnumerable<Task<S>>` also without a demand, as the table of the container has it (see [Contents of the table](Container.Output.spec.md#contents-of-the-table)).
  - It registers the type without a key when `S` has a candidate without a key. It registers the type with `KeyedService.AnyKey` when `S` has a candidate with a key.
  - The content is the `Task<S>` of each `IocTask<S>`. A `Task<S>` that the user registers is not in it.
  - It uses `TryAdd`. Another assembly can have a demand for the same type, and its earlier registration stays.
- The content of a collection of `Task<S>` is complete only for the closed definitions of the assembly view. The generator decides at compile time when the collection reads `IocTask<S>` and when it reads `S` (see [Asynchronous closed definitions](#asynchronous-closed-definitions)). When other registrations exist, a service can be missing, without an exception and without a diagnostic (see [ADR IocRewrite/0031](../adr/0001_IocRewrite/0031_AnyKeyForACollectionOrADictionary.md)):
  - The host can call the methods of two assemblies that do not import each other. A collection that reads `S` does not have the asynchronous services of the other assembly. A collection that reads `IocTask<S>` does not have a synchronous service of the other assembly that has no `IocTask<S>`. When both methods register the collection, MS.DI uses the last registration. A dependency site of one assembly can then get the collection of the other assembly, and a service of its own assembly can be missing. The [guard](#guard-against-duplicate-registration) throws only when the two assembly views have an assembly in common.
  - To get all services of two assemblies, import the module of one assembly into the other, and call only the method of the importer.
  - When the collection reads `IocTask<S>`, a service `S` that the user registers is not in it.
- MS.DI also uses a registration with `KeyedService.AnyKey` for each key that has no registration of its own. For such a key, the content has only the candidates whose key is equal to it at run time.
- A request by `Type` with `KeyedService.AnyKey` throws for a dictionary and for a collection type other than `IEnumerable<T>`. The container returns the content for such a request (see [Contents of the table](Container.Output.spec.md#contents-of-the-table)). This is a [documented difference](../Constitution.md#8-documented-differences-from-msdi). A dependency site is not affected.
- When the closed definition is not Singleton, `Func<S>` is registered as Transient and not as Scoped. A Singleton service can legally depend on a `Func<T>` of a Transient service (see [Dependency resolution](Semantics.spec.md#dependency-resolution)). If the registration were Scoped, MS.DI would reject it when `ValidateScopes` is on. "One cached `Func` for each scope" is an optimization of the container and not an observable behavior.
- A registered `Func<A..., S>` creates the instance in generated code and not in an MS.DI factory delegate. MS.DI does not know the instance, so it does not dispose it. The caller of the `Func` owns the instance and is responsible for its disposal. With a decorator chain, the caller owns only the outermost layer, and a holder disposes the other objects (see [Decorator chain](#decorator-chain)). The generator reports nothing. A container does not have this case, because it rejects a disposable Transient closed definition (see [Disposable Transient](Analysis.Model.spec.md#disposable-transient)).
- With NativeAOT, MS.DI refuses to collect a collection whose element is a value type, such as `IEnumerable<KeyValuePair<TKey, T>>`. It throws `InvalidOperationException` at run time, with no warning at publish. A registration of the complete collection as one service works (tested, see the ADRs).
- A keyed wrapper type is registered with the key of the closed definition. A demand with `KeyedService.AnyKey` registers the wrapper for each keyed candidate, with the key of that candidate. A demand whose key can be equal at run time to the key of a candidate (see [Keyed services](Semantics.spec.md#keyed-services)) also registers the wrapper of that candidate, with the key of that candidate: MS.DI compares the keys with `Equals`, so a collection of wrappers gets the same candidates as the collection of the service.
- A registered `Lazy<S>` whose lifetime is Singleton or Scoped uses `LazyThreadSafetyMode.PublicationOnly`, as in the container (see [Wrapper types](Container.Output.spec.md#wrapper-types)): it does not keep an exception, and MS.DI creates `S` again after a failure. A Transient one uses `ExecutionAndPublication`.
- For an inaccessible wrapper type, the method gets the `Type` from the type entry of the module and creates the object with the [wrapper entry](Module.Output.spec.md#type-entry-and-wrapper-entry) (Module output, section "Type entry and wrapper entry").
- Closed generics: the method registers only the derived registrations that the closing process makes. It does not register the open generic itself (a [documented difference](../Constitution.md#8-documented-differences-from-msdi)).

## Dependency resolution

The generator generates each argument in a creation method from the shape of the resolution result. It does not select a target at compile time.

| Dependency | Generated expression |
| --- | --- |
| A required single service, a registered wrapper type | `sp.GetRequiredService<X>()` or `sp.GetRequiredKeyedService<X>(key)` |
| Optional, has a default value | `sp.GetService<X>() ?? default value` |
| Optional, reference type with the default value `null` | `sp.GetService<X>()!`. The parameter type can be non-nullable (`IRepo repo = null!`) |
| Optional, keeps the initializer | `if (sp.GetService<X>() is { } value) instance.Member = value;` |
| Optional, `X` is a value type (`KeyValuePair<TKey, T>`) | `sp.GetService(typeof(X)) is X value ? value : default value`. The generated code MUST NOT use the generic `GetService<X>()`: when there is no registration, it throws `NullReferenceException` for a value type (tested, see the ADRs). It also MUST NOT use `GetService<X?>()`, which is a different service type. When `X` is `Nullable<U>`, the pattern tests `U`, because a pattern cannot use a nullable value type |
| `Func<S>`, `Lazy<S>`, `Func<Task<S>>`, `Lazy<Task<S>>`, and `S` has no candidate in the assembly view that the method always registers (each candidate has tags or records a suppressor) | `sp.GetService<W>() ?? {wrapper}`, or the keyed version. `W` is the requested wrapper type. When a registration of `W` exists (a conditional candidate that the tags select, or a registration of the user), it is used. Otherwise the dependency site creates the wrapper, and the wrapper resolves `S` from `sp` with `GetRequiredService` when it is called. An optional dependency site resolves `S` with `sp.GetService(typeof(S))` and tests the result for `null` before the cast. Thus the value is `null` when `S` is missing, or the default value when `S` is a value type, as in the container (see [Behavior for each request](Container.Output.spec.md#behavior-for-each-request)). For `Task<S>`, the wrapper uses `Task.FromResult` |
| `IEnumerable<X>` | `sp.GetServices<X>()` or its keyed version |
| Another collection type of `X` (`IReadOnlyList<X>`, `X[]`, and so on) | The registered collection: `sp.GetRequiredService<C>()` or its keyed version. With `KeyedService.AnyKey`, the dependency site builds the array itself from `sp.GetKeyedServices<X>(KeyedService.AnyKey)`: MS.DI cannot resolve a single service with `AnyKey`, so no registration is made for it |
| A collection, optional | The same as a required collection. A collection is never missing (see [Multiple services](Analysis.Model.spec.md#multiple-services)) |
| `Task<S>` | See [Asynchronous closed definitions](#asynchronous-closed-definitions) |
| Built-in service | `sp`, or a resolution from `sp` |
| An optional dependency of an imported closed definition | The construction entry takes a flag and the value. The method passes `sp.GetService(typeof(X))`, or its keyed version, as the value. The flag tells whether the result is not `null`. The flag is always `true` for a collection, a wrapper that the dependency site creates, an `IServiceProvider` without a key, and a parameter that the caller of a `Func<A..., T>` supplies |
| `[ServiceKey]` | The key expression |
| `InheritKey` | Already replaced with the key of the closed definition that it belongs to |
| Inaccessible type | `sp.GetRequiredService(type entry())`, passed as `object` |

Thus MS.DI handles ambiguity and missing dependencies at run time, by its own settings (a [documented difference](../Constitution.md#8-documented-differences-from-msdi)). The same applies to a captive dependency that is not on a definite edge. The definite check still reports the errors that it can decide at compile time, and for an ambiguity the generator gives a warning for a [definite ambiguity](#definite-ambiguity).

## Checks

- The generator generates the service collection extension only when the [definite check](Analysis.Model.spec.md#two-levels-of-checks) (Analysis model, section "Two levels of checks") has no Error.
- An open generic can need a type argument that the composition root cannot write. The service collection extension then closes it through an accept entry of a module (see [Closing by the composition root](Module.Output.spec.md#closing-by-the-composition-root) in Module output). It registers that derived registration as an imported one. The entries are the closing entries that it generates in a private nested class of the extension class. When it cannot close through an accept entry, the generator reports `SGIOC405`: there is no code that it can generate.
- The generator does not report a diagnostic for missing dependencies, disposable Transient services, or duplicate keys of a dictionary. For the last one, the method throws when it is called.
- The method finds duplicate keys of a dictionary by the compile-time identity of the keys. For a dictionary with a specified key, it checks only the candidates whose key has the identity of that key. Two registered keys with different identities can be equal at run time (see [Keyed services](Semantics.spec.md#keyed-services)). The generator reports no diagnostic for such keys, and the method does not throw. The resolution of the dictionary throws `ArgumentException`. The container fails for the same keys when its type is initialized (see [Lookup by `Type`](Container.Output.spec.md#lookup-by-type)).
- The generator checks only the definite part of ambiguity. The level is Warning (see below).

### Definite ambiguity

The service collection extension is not a closed world. The tags are decided at run time, and the user can also register other services in the `IServiceCollection`. Thus an ambiguity cannot be an Error. But one situation is true for every set of tags.

For each dependency in the assembly view that asks for a single service (its shape is `Deferred`, including wrappers such as `Lazy<S>` and `Func<S>`), the generator finds the candidates by `(S, key)`. It counts only the closed definitions **without tags**. A derived registration that records a suppressor does not count, because the tags decide whether it exists:

| Candidates | Result |
| --- | --- |
| Two or more concrete registrations without tags | `SGIOC504` |
| No concrete registration at all (also none with tags), and two or more derived registrations without tags | `SGIOC504` |
| Other | No diagnostic |

- For a `Func<A..., S>`, a candidate counts only when it has a valid [mapping](Analysis.Model.spec.md#mapping-of-func-t) (Analysis model, section "Mapping of `Func<..., T>`"). The method registers the `Func` only for such a candidate.
- The message lists all candidates without tags. It also names the candidate that wins when no tag is given, which is the last one in the [ordering](Analysis.Model.spec.md#ordering) (Analysis model, section "Ordering").
- The diagnostic is reported at the location of the dependency site (parameter or member). When the dependency site comes from an imported module, the diagnostic is reported on `IocServiceCollectionExtensionsAttribute`. There is one diagnostic for each dependency.
- The generator also reports the diagnostic when an Error of the definite check stops the generation of the method. The ambiguity is still true after the user corrects the Error.
- The diagnostic is reported only in the assembly that generates the service collection extension. For the same situation, a container reports `SGIOC401` (Error). Each one reports independently, and they do not suppress each other.
- The Warning does not affect generation. The user can change its level.

## Requirements for generated code

The requirements are the same as for the [container](Container.Output.spec.md#requirements-for-the-generated-code) (Container output, section "Requirements for the generated code"): the marker at the start of the file, `[GeneratedCode]` on each type that the generator declares, names qualified with `global::`, no `var`, deterministic output, no reflection, and no warnings when published with NativeAOT.

## Example

```csharp
#region Define:
[assembly: IocServiceCollectionExtensions(Name = "App")]

public interface IRepo;
public interface IService : IDisposable;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)])]
internal sealed class Repo : IRepo;

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IService)],
    Decorators = [typeof(LoggingService)], Tags = ["feature"])]
internal sealed class Service(IRepo repo, Lazy<IRepo> lazyRepo) : IService
{
    public void Dispose() { }
}

internal sealed class LoggingService(IService inner) : IService
{
    public void Dispose() { }
}
#endregion

#region Generate:
// Illustration: global:: and the full form of some extension methods are omitted
public static class AppServiceCollectionExtensions
{
    private static readonly object __k_Repo = new();
    private static readonly object __k_Service = new();
    private static readonly object __k_Service_IService = new();

    public static IServiceCollection AddApp(this IServiceCollection services, params ReadOnlySpan<string> tags)
    {
        bool tag0 = tags.Contains("feature");
        IocRegistrationMarker.Enter(services, "AppServiceCollectionExtensions.AddApp", "App");

        // Repo: no tags
        services.AddKeyedSingleton<IocHolder<Repo>>(__k_Repo, static (sp, _) => IocHolder.Own(__Create_Repo(sp)));
        services.AddSingleton<Repo>(static sp => __Get_Repo(sp));
        services.AddSingleton<IRepo>(static sp => (IRepo)__Get_Repo(sp));
        // Lazy<IRepo>: a demand from a dependency of Service
        services.AddSingleton<Lazy<IRepo>>(static sp => new Lazy<IRepo>(() => (IRepo)__Get_Repo(sp)));

        // Service: has tags
        if (tag0)
        {
            services.AddKeyedScoped<IocHolder<Service>>(__k_Service, static (sp, _) => IocHolder.Own(__Create_Service(sp)));
            services.AddScoped<Service>(static sp => __Get_Service(sp));
            // The decorator chain of IService has only one layer
            services.AddKeyedScoped<IocHolder<IService>>(__k_Service_IService, static (sp, _) => __Chain_Service_IService(sp));
            services.AddScoped<IService>(static sp => sp.GetRequiredKeyedService<IocHolder<IService>>(__k_Service_IService).Value);
        }

        return services;
    }

    private static Repo __Create_Repo(IServiceProvider sp) => new Repo();
    private static Repo __Get_Repo(IServiceProvider sp) => sp.GetRequiredKeyedService<IocHolder<Repo>>(__k_Repo).Value;

    private static Service __Create_Service(IServiceProvider sp)
        => new Service(sp.GetRequiredService<IRepo>(), sp.GetRequiredService<Lazy<IRepo>>());
    private static Service __Get_Service(IServiceProvider sp) => sp.GetRequiredKeyedService<IocHolder<Service>>(__k_Service).Value;

    private static IocHolder<IService> __Chain_Service_IService(IServiceProvider sp)
    {
        LoggingService l0 = new LoggingService((IService)__Get_Service(sp));
        return IocHolder.Chain<IService>(l0, l0);
    }
}
#endregion
```

`IocHolder.Own` creates a holder that disposes its value. `IocHolder.Chain` creates a holder that disposes the layers of the chain that it owns (in this example the only layer). When the scope is disposed, MS.DI calls in sequence: `LoggingService.Dispose` (tracked by the registration of `IService`), the holder of the chain (`LoggingService.Dispose` one more time), `Service.Dispose` (by the holder of the instance).

## See also

- [Analysis model](Analysis.Model.spec.md)
- [Module output](Module.Output.spec.md)
- [Module info JSON](Module.Json.spec.md)
- [Container output](Container.Output.spec.md)
- [Diagnostic list](Diagnostics.spec.md)
