# Module output

> Parent document: [Constitution](../Constitution.md). If this document and the constitution disagree, the constitution wins.

The key words MUST, MUST NOT, SHOULD, SHOULD NOT, and MAY in this document are to be interpreted as described in BCP 14 (RFC 2119, RFC 8174) when, and only when, they appear in all capitals.

## Overview

A class that has `IocModuleAttribute` makes its assembly a module. The generator generates two things for a module:

| Output | Location | Reader |
| --- | --- | --- |
| Module info | `IocModuleInfoAttribute` on the carrier type. The content is a JSON string. | The generator of the importer, at compile time only |
| Entries | The nested static class `__IocModule` in the module class | The generated code of the composition root, at run time |

A module owns no instance (see [Composition model](../Constitution.md#6-composition-model)). It gives only registration information and entries. The composition root uses the module info to merge the instance definitions of the module into its own dependency graph. The composition root flattens the registrations of all modules into that one graph. The composition root calls an entry when it must create an object, get a `Type`, or get a wrapper type. It also calls an entry to use an internal type of the module as a type argument.

The module output contains only the instance definitions of the assembly scope (see [Registration scope](Semantics.spec.md#registration-scope) and [Views](Analysis.Model.spec.md#views)). An imported module is recorded only in the import list. The module output does not contain the private registrations of an `ExplicitOnly` container.

A public member or type that the generator generates and that the user does not call directly (the entries and the carrier type) SHOULD have `[EditorBrowsable(EditorBrowsableState.Never)]`.

## Module class

- The module class MUST be a `partial class`. A class without `partial` gives the compiler error `CS0260`.
- The module class MUST be public, MUST be a top-level type (not nested), and MUST NOT be generic. If it is not, the generator reports `SGIOC107` and does not generate the module output. Another assembly cannot call the entries of a class that is not public. The names of the carrier type and of the entry class come from the module class. The other two limits keep those names free of ambiguity.
- The module class MUST NOT declare a member whose name starts with `__`. The generator declares the entry class `__IocModule` in the module class.
- The namespace of the module class MUST NOT have a type of this assembly with the name of the carrier type (`{module class name}__IocModuleInfo`). The generator does not see its own output, so it finds only a type that the user declares.
- If the module class breaks one of these two rules, the generator reports `SGIOC107` and does not generate the module output.
- Each assembly can have one module class at most (`SGIOC103`).
- One class can have both `IocModuleAttribute` and `IocContainerAttribute`. An `ExplicitOnly` container is the exception.

## Carrier type

```csharp
#region Define:
namespace Mod;

[IocModule]
public partial class ModModule;
#endregion

#region Generate:
namespace Mod
{
    [global::System.CodeDom.Compiler.GeneratedCode("SourceGen.Ioc", "1.0.0")]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Diagnostics.CodeAnalysis.Experimental("SGIOCEXP001")]
    [global::SourceGen.Ioc.IocModuleInfo("{\"version\":1,...}")]
    public static class ModModule__IocModuleInfo;
}
#endregion
```

- Mapping: the carrier type is in the same namespace as the module class. Its name is `{module class name}__IocModuleInfo`. The importer gets the symbol of the module class from `IocImportModuleAttribute`. Then it looks for the carrier type by metadata name in the assembly that contains that symbol.
- The module info attribute is on the carrier type, which the generator generates separately. It is not on the module class itself. This lets NativeAOT trim the module info completely.
- The carrier type MUST NOT appear in generated code, and this includes `typeof`. The importer reads it only at compile time, through the symbol. NativeAOT can trim the module info only on this condition (tested, see the ADRs).
  - When nothing mentions the carrier type, the string is fully absent from the executable.
  - When the application contains MS.DI, the whole string stays in the executable in each of these cases: code stores `typeof(that type)` as a `Type`, uses it as a dictionary key, reads `.Name`, or puts the attribute on a class of which an instance is created (tested, see the ADRs).
- The module info MUST NOT be in an assembly-level attribute. Any code that calls `GetCustomAttributes()` on that assembly, for example to read version information, keeps the whole string (tested, see the ADRs).
- The module info MUST NOT be in a `private` or `internal` constant field. The generator of another assembly cannot read such a field (tested, see the ADRs).
- `IocModuleInfoAttribute` is defined in the `SourceGen.Ioc` library:

  ```csharp
  [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
  [EditorBrowsable(EditorBrowsableState.Never)]
  [Experimental("SGIOCEXP001")]
  public sealed class IocModuleInfoAttribute(string json) : Attribute
  {
      public string Json { get; } = json;
  }
  ```

  The attribute MUST NOT have `[Conditional]`. With `[Conditional]`, it does not go into metadata.

## JSON of the module info

The content of the module info is a JSON string. [Module info JSON](Module.Json.spec.md) specifies its syntax, the rules of the reader and the writer, and complete examples.

## Entries

All entries are public static methods of `public static class __IocModule` in the module class.

```csharp
partial class ModModule
{
    [global::System.CodeDom.Compiler.GeneratedCode("SourceGen.Ioc", "1.0.0")]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Diagnostics.CodeAnalysis.Experimental("SGIOCEXP001")]
    public static class __IocModule
    {
        // Entries
    }
}
```

Common rules:

- An inaccessible type MUST NOT appear in a signature.
- The module decides the method names and writes them into the module info. The importer does not derive names. A name MUST be unique in `__IocModule` and MUST be deterministic. It SHOULD stay stable across unrelated edits. Recommended: a prefix, the short type name, and an FNV-1a hash of the sort name and the key, for example `Create_Greeter_1a2b3c4d`. The examples in this document use simplified names so that they are easy to read.
- Entries MUST NOT be overloaded.
- The generated code always uses type names qualified with `global::`. Each `await` always uses `ConfigureAwait(false)`.

The shape of the entries passes NativeAOT on .NET 10 without warnings. A hand-written prototype verified this for construction entries, type entries, wrapper entries, asynchronous entries and generic entries (tested, see the ADRs).

### Parameter types

The erasure rule decides the types of the parameters and of the return value of an entry. For a type `X`:

| `X` | After erasure |
| --- | --- |
| Accessible | `X` |
| Inaccessible | `object` |

The entry restores an inaccessible parameter with a cast (`(IRepo)repo`). This is a checked cast. If the caller passes the wrong object, the cast throws `InvalidCastException`.

A parameter whose value can be `null` gets the nullable annotation `?` when its type after erasure is a reference type (`object?`, `global::Mod.IRepo?`). These parameters are the value of an optional dependency and a `[ServiceKey]` parameter of a decorator entry. A value type does not get `?`, because `X?` of a value type is `Nullable<X>`, another type. A type parameter does not get `?` either.

### Type parameters of a generic entry

An entry is generic when the declaration that it belongs to is generic: an open implementation type, a generic factory method, or a generic decorator.

- The entry has one type parameter for each type parameter of the declaration, in the same order.
- The name of the type parameter at position `n` is `__T{n}`: `__T0`, `__T1`, and so on. The entry does not use the declared names. A declared name can be the same as the name of a parameter or a local of the entry (`instance`, `a0`). If the entry used the declared names, it would not compile (`CS0412`).
- The entry copies the constraints of the declaration. A type parameter in a constraint gets its new name.
- The entry copies the `DynamicallyAccessedMembersAttribute` of a type parameter of the declaration. See [Annotation of a type parameter](#annotation-of-a-type-parameter).
- The module info keeps the declared names (see [Type parameters](Module.Json.spec.md#type-parameters) in Module info JSON).

#### Annotation of a type parameter

A type parameter of the declaration can have `DynamicallyAccessedMembersAttribute`. The attribute tells the trimmer which members of each type argument to keep, because the code reads them with reflection. The generic entry gives its own type parameter to the declaration as the type argument. Thus the type parameter of the entry MUST have the same annotation. Without it, the entry causes the trim warning `IL2091`, the trimmer does not keep the members, and the code fails in a trimmed application (tested, see the ADRs).

The annotation of a type parameter of a generic entry has two sources:

- The `DynamicallyAccessedMembersAttribute` on the type parameter of the declaration.
- The types of the dependencies of the declaration. A dependency can have a generic type whose type parameter has the attribute, with a type parameter of the declaration as the type argument. An example is `IValidator<T>` in a constructor parameter of the type `Lazy<IValidator<T>>`. The type parameter of the entry gets the annotation of each such type.

The second source is necessary because the entries write types that the code of the declaration does not write. The trim analyzer and the native compiler ask for no annotation in the code of the declaration. But the type entries and the wrapper entries write the type of a dependency, and a generic method that writes it needs the annotation. For a generic factory method, the return type gives its annotations too. An annotation on `Nullable<T>` applies to `T`.

The base class and the interfaces of the declaration are not a source. The trim analyzer and the native compiler report such a base class or interface in the code of the developer. The developer then adds the attribute to the type parameter.

`Lazy<T>` of a type parameter of the declaration gives no annotation. The annotation of `Lazy<T>` asks for the public constructor without parameters of `T`. Only a `Lazy<T>` without a factory uses that constructor, and the generated code gives each `Lazy<T>` a factory (tested, see the ADRs). A generic method that writes `Lazy<T>` with one of its type parameters as `T` has `UnconditionalSuppressMessageAttribute` for `IL2091`. This applies to a generic entry of a module and to the generic method of a closing entry of a composition root.

- The generator finds the attribute by its namespace `System.Diagnostics.CodeAnalysis` and its name, as the trimmer does. The assembly of the attribute type has no effect.
- Each generic entry of the declaration has the annotation: the construction entry or the decorator entry, and each generic type entry and wrapper entry.
- The entry writes the value of `DynamicallyAccessedMemberTypes` as a number. A name of the enumeration can be missing in an older target framework.
- The code of the module sometimes cannot write the attribute type. The entry then has no annotation, and the module info records none. An example is a declaration in another assembly that has an internal copy of the attribute. The target framework of the module then also does not have the attribute.
- The module info records the value from the two sources (see [Type parameters](Module.Json.spec.md#type-parameters) in Module info JSON). A composition root needs it when it closes the open registration through an accept entry (see [Closing by the composition root](#closing-by-the-composition-root)).

```csharp
#region Define:
internal interface IOptionsReader<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties)] T>;
public interface IOptionsUser<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOptionsReader<>)])]
internal sealed class OptionsReader<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicProperties)] T> : IOptionsReader<T>
    where T : class;

// The type parameter has no annotation. The first dependency has the internal annotated type IOptionsReader<T>.
// The second one is a Lazy<T> of the type parameter
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IOptionsUser<>)])]
internal sealed class OptionsUser<T>(IOptionsReader<T> reader, Lazy<T> value) : IOptionsUser<T>
    where T : class;
#endregion

#region Generate:
// 513 is PublicParameterlessConstructor | PublicProperties
public static object Create_OptionsReader<[global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers((global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes)(513))] __T0>() where __T0 : class
    => new global::Mod.OptionsReader<__T0>();

// The annotation comes from IOptionsReader<T>. Lazy<T> gives none, and the method has the suppression
[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("ReflectionAnalysis", "IL2091", Justification = "The Lazy<T> gets a factory, so it does not use the constructor of T.")]
public static object Create_OptionsUser<[global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers((global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes)(513))] __T0>(object a0, global::System.Lazy<__T0> a1) where __T0 : class
    => new global::Mod.OptionsUser<__T0>((global::Mod.IOptionsReader<__T0>)a0, a1);

public static global::System.Type Type_IOptionsReader<[global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers((global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes)(513))] __T0>() where __T0 : class
    => typeof(global::Mod.IOptionsReader<__T0>);
#endregion
```

### Construction entry

Each instance definition has one construction entry. The composition root creates all imported instance definitions through the construction entry, and this includes types that are fully public. The entry hides which constructor is used, how members are injected, and what the default values are. The entry MUST let the caller omit optional dependencies.

```text
public static {return} {entry}{<type parameters>}({parameters}...) {where constraints}
```

| Part | Rule |
| --- | --- |
| Return | The instance type after erasure. The instance type is the implementation type, the return type of the factory, or the type of the instance member. An asynchronous instance definition returns `Task<that type>`. |
| Type parameters | For an open registration, the type parameters of the implementation type (or of the generic factory method). See [Type parameters of a generic entry](#type-parameters-of-a-generic-entry). |
| Parameters | One for each item of `dependencies`, in order. A required dependency is one parameter. Its type is the requested type after erasure. An optional dependency is two parameters: a `bool` flag (whether a value is supplied) and the value. |

Behavior in the entry:

1. The entry creates the instance and injects members. It follows [Constructor selection](Annotations.spec.md#constructor-selection) and the [Order](Annotations.spec.md#order) of injected members.
2. When an optional dependency is not supplied (the flag pattern):
   - A parameter with a default value: the entry uses the copied default literal.
   - A field or property that keeps its initializer: the entry does not assign it.
3. A `[ServiceKey]` parameter: the entry supplies the key of this instance definition.
4. Asynchronous: after synchronous injection is complete, the entry awaits the asynchronous injection methods one by one. When the factory returns `Task<T>`, the entry awaits it.
5. When a step after `new` throws, the entry disposes the instance and throws the exception again. The caller never gets the instance, so nothing else can dispose it. An asynchronous entry awaits `DisposeAsync` when the instance implements `IAsyncDisposable`. Otherwise it calls `Dispose`. A synchronous entry calls `Dispose`. For an instance that implements only `IAsyncDisposable`, it starts `DisposeAsync` and does not wait. The entry has no callback, so an exception of the disposal is lost.

```csharp
#region Define:
public interface IClock;
public interface ILogger;
public interface IGreeter;
public interface IService;
public interface IWorker;
public interface IAsyncService;
internal interface IRepo;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IGreeter)])]
internal sealed class Greeter(IClock clock) : IGreeter;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo)])]
internal sealed class Repo : IRepo;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IService)])]
internal sealed class Service(IRepo repo) : IService;

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IWorker)])]
internal sealed class Worker(ILogger? logger = null, int retries = 3) : IWorker;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IAsyncService)])]
internal sealed class AsyncService : IAsyncService
{
    [IocInject] public Task InitAsync(IClock clock) => Task.CompletedTask;
}
#endregion

#region Generate:
// The implementation type is inaccessible, so the entry returns object
public static object Create_Greeter(global::Mod.IClock clock)
    => new global::Mod.Greeter(clock);

public static object Create_Repo()
    => new global::Mod.Repo();

// An inaccessible dependency comes in as object, and the entry casts it
public static object Create_Service(object repo)
    => new global::Mod.Service((global::Mod.IRepo)repo);

// An optional dependency = flag + value. The default value is copied into the entry
public static object Create_Worker(bool hasLogger, global::Mod.ILogger? logger, bool hasRetries, int retries)
    => new global::Mod.Worker(hasLogger ? logger! : null, hasRetries ? retries : 3);

// Asynchronous
public static async global::System.Threading.Tasks.Task<object> Create_AsyncService(global::Mod.IClock clock)
{
    global::Mod.AsyncService instance = new global::Mod.AsyncService();
    await instance.InitAsync(clock).ConfigureAwait(false);
    return instance;
}
#endregion
```

In this example, the `int retries` of `Worker` is a dependency (type `System.Int32`, optional). The composition root finds no registration for `int` and passes `hasRetries: false`.

The construction entry of an open registration is a generic method:

```csharp
#region Define:
public interface IHandler<T>;

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)])]
internal sealed class Handler<T>(IClock clock) : IHandler<T> where T : class;
#endregion

#region Generate:
public static object Create_Handler<__T0>(global::Mod.IClock clock) where __T0 : class
    => new global::Mod.Handler<__T0>(clock);
#endregion
```

The composition root calls `ModModule.__IocModule.Create_Handler<global::App.Order>(...)` and casts the result to `IHandler<Order>`.

The construction entry of an instance registration has no parameters. It returns the static member:

```csharp
public static global::Mod.IClock Create_SystemClock() => global::Mod.Clocks.System;
```

### Decorator entry

Each decorator type has one decorator entry. The number of instance definitions that use the decorator does not change this. A closed decorator of an open registration of an imported module is an exception. Its entry calls the decorator entry of that module (see [Closing entry](#closing-entry)), and its dependencies come from the module info of that module. This assembly and each imported module that creates the same closed decorator type have their own entry.

```text
public static {return} {entry}{<type parameters of the decorator>}({parameters}...) {where constraints}
```

- Return: the decorator type after erasure. When `async` is `true`, it is `Task<that type>`.
- Parameters: one for each item of the `dependencies` of the decorator, in order. The rules are the same as for the construction entry. The inner parameter is one of them. The composition root passes the inner instance at the position that `chains[].inner` gives.
- The type of a parameter with `serviceKey` equal to `true` is its declared type after erasure. The composition root passes the key.
- A generic decorator has a generic entry. See [Type parameters of a generic entry](#type-parameters-of-a-generic-entry).

```csharp
#region Define:
internal sealed class LoggingHandler<T>(IHandler<T> inner, ILogger logger) : IHandler<T>;
#endregion

#region Generate:
public static object Decorate_LoggingHandler<__T0>(global::Mod.IHandler<__T0> inner, global::Mod.ILogger logger)
    => new global::Mod.LoggingHandler<__T0>(inner, logger);
#endregion
```

### Type entry and wrapper entry

The composition root cannot write an inaccessible type, but it still needs two things:

- The `Type` object of the type. The composition root uses it to answer a request by `Type` at run time (code in the module calls `sp.GetService(typeof(IRepo))`). It also uses it to resolve from the fallback provider by `Type` (`ILogger<InternalService>`).
- A way to create an instance of the type when it is a wrapper type (`Lazy<IRepo>`, `IRepo[]`).

Each item in `types` has one entry that returns `Type`. A wrapper type and `IocTask<X>` also have a wrapper entry.

```csharp
public static global::System.Type Type_IRepo() => typeof(global::Mod.IRepo);
```

A wrapper entry accepts the inner value after erasure and returns `object`. The outermost wrapper decides the parameters:

| Outermost layer of `type` | Parameters of the wrapper entry | Content |
| --- | --- | --- |
| `Lazy<X>` | `Func<E(X)>`, `LazyThreadSafetyMode` | `new Lazy<X>(() => (X)f(), mode)` |
| `Func<X>` | `Func<E(X)>` | `new Func<X>(() => (X)f())` |
| `Func<A1, ..., An, X>` | `Func<E(A1), ..., E(An), E(X)>` | The matching delegate |
| `Task<X>` | `Task<E(X)>` | A `Task<X>` that converts the result. When the input is already complete, the entry allocates no state machine. |
| `KeyValuePair<K, X>` | `E(K)`, `E(X)` | A boxed `KeyValuePair<K, X>` |
| Collection (each interface or an array) | `ReadOnlySpan<E(X)>` | `X[]` |
| Dictionary (each kind) | `ReadOnlySpan<KeyValuePair<E(K), E(X)>>` | `Dictionary<K, X>` |
| `IocTask<X>` | `E(Task<X>)` | `new IocTask<X>(task)` |

`E(X)` is the type of `X` after erasure: `X` when `X` is accessible, and `object` when it is not. The same rule applies to the key type `K`. When the inner type is also an inaccessible wrapper type, the composition root first calls the wrapper entry of the inner type. Then it passes the resulting `object` to the outer wrapper entry. Thus the entries of the layers together build a wrapper with more than one layer.

The composition root gives the mode of `Lazy<X>`. It uses the same mode as for an accessible type (see [Wrapper types](Container.Output.spec.md#wrapper-types) in Container output).

```csharp
public static global::System.Type Type_Lazy_IRepo() => typeof(global::System.Lazy<global::Mod.IRepo>);
public static object Wrap_Lazy_IRepo(global::System.Func<object> resolve, global::System.Threading.LazyThreadSafetyMode mode)
    => new global::System.Lazy<global::Mod.IRepo>(() => (global::Mod.IRepo)resolve(), mode);

public static global::System.Type Type_IEnumerable_IRepo()
    => typeof(global::System.Collections.Generic.IEnumerable<global::Mod.IRepo>);
public static object Wrap_IEnumerable_IRepo(global::System.ReadOnlySpan<object> items)
{
    global::Mod.IRepo[] array = new global::Mod.IRepo[items.Length];
    for (int i = 0; i < items.Length; i++) array[i] = (global::Mod.IRepo)items[i];
    return array;
}
```

When `type` contains a type parameter (an inaccessible service type or dependency of an open registration), both entries are generic methods. Their type parameters and constraints come from the instance definition that `definition` points to. When the type parameter belongs to a generic decorator (a dependency of the decorator is a type such as `IInternalLog<Q>`), they come from the decorator that `decorator` points to:

```csharp
public static global::System.Type Type_Handler<__T0>() where __T0 : class => typeof(global::Mod.Handler<__T0>);
```

#### Which types have a type entry

After the closing of the assembly view is complete, the generator collects the inaccessible types below. It removes duplicates by "type + [owner](Module.Json.spec.md#type-entries)".

1. The service types of each instance definition of this module, the implementation type itself included.
2. `IEnumerable<S>` for each type `S` of item 1 (always generated for each registered service type). When the instance definition is asynchronous, also `IEnumerable<Task<S>>` and its inner `Task<S>`. A request for `IEnumerable<S>` then throws (see [Lookup rules](Container.Output.spec.md#lookup-rules) in Container output). The composition root needs the `Type` of `IEnumerable<S>` to throw. An asynchronous instance definition also adds `IocTask<S>` and `IEnumerable<IocTask<S>>`. The service collection extension registers the stand-in `IocTask<S>` and collects it (see [Asynchronous closed definitions](ServiceCollection.Output.spec.md#asynchronous-closed-definitions) in Service collection extension output, and [ADR IocRewrite/0033](../adr/0001_IocRewrite/0033_StandInOfAnErasedTask.md)).
3. Each layer of the requested type, for the dependencies of each instance definition and decorator of this module and for the demand list: the full requested type, each wrapper layer, and the core service type. When a layer is a collection type (a collection interface or an array), the module also adds `IEnumerable<X>` of its element `X`. The composition root creates each collection type of `X` with the wrapper entry of `IEnumerable<X>`. It gets the services of the fallback provider for the merge with the `Type` of `IEnumerable<X>` (see [Fallback provider](Container.Output.spec.md#fallback-provider) in Container output).

The core service type of item 3 covers the case of an open generic of the fallback provider in the table of [Closing entry](#closing-entry). `ILogger<InternalService>` has no registration in the module or in its imports. The module still generates a type entry for it, and the composition root resolves from the fallback provider with that `Type`.

An accessible type has no entry. The composition root writes it itself.

### Closing entry

When the core service type of a demand contains an inaccessible type argument (`IValidator<InternalDto>`), the composition root cannot write `Create_Validator<InternalDto>(...)`. The module does this closing in its own assembly view:

1. The closing process of the module (see [Closing](Analysis.Model.spec.md#closing)) produces derived registrations. The module outputs those whose closed type arguments contain an inaccessible type as instance definitions with `derived: true`.
   - The signatures of the module output use only accessible types. The body of an entry can write a type through `InternalsVisibleTo`, as the other code of the module can. The assembly view of the module can close an open registration with an internal type of an assembly that gives `InternalsVisibleTo` to the module. The module does not output a derived registration whose type arguments it can write only through `InternalsVisibleTo`. The closing can still reach other derived registrations through it, for example from its dependencies. The module outputs those by the usual rules.
   - The module also does not output a derived registration whose type argument has an inaccessible node of another assembly. An example is `Store<Box<Hidden>>`, when `Hidden` is internal to this module and `Box<T>` is internal to an imported module. No assembly can write that type argument. The composition root reports `SGIOC405` for the open registration `Store<>`.
2. Each of them has its own construction entry, which is a non-generic method.
   - When the open registration comes from an imported module, the entry calls the generic construction entry of that module. The closing entry passes the flag and the value of each optional dependency on to that entry.
   - A type of the derived registration can have an inaccessible node of the imported module, for example an internal implementation type of its open registration. Such a type can be the instance type, a service type, a decorator type, or the type of a dependency, also of a dependency of a decorator. The entries of the derived registration do not write such a type, also when the imported module gives `InternalsVisibleTo` to this module. The closing entry gets a value of such a type as `object` and passes it on without a cast. When the instance type is such a type, the closing entry returns the `object` that the generic entry gives.
3. Their decorators are closed too. `decorators[].type` is the closed type. `entry` points to the non-generic decorator entry that the module generates for this closing.
   - When the open registration comes from an imported module, the decorator entry calls the decorator entry of that module. It passes the flag and the value of each optional dependency on, as the closing entry does. It also follows the rule of the closing entry for a type with an inaccessible node of the imported module, for example an internal decorator.
   - A concrete registration also gets the closed decorators of its mapping when the mapping gives a generic decorator a type argument that another assembly cannot write. The composition root cannot call the generic decorator entry with that type argument.
4. The closed service types (always inaccessible) get type entries by the rules of the previous section.
   - When the type of a type entry has an inaccessible node of the imported module, the type entry calls the type entry of the imported module. The wrapper entry calls the wrapper entry of the imported module. For a closed form of a type with a type parameter, these are the generic entries of the open registration or of its generic decorator. The module gives them the type arguments of the closing.
   - The two modules erase the parts of a wrapper type by different rules. The imported module erases a part that has an inaccessible node of its own. This module erases each part that the composition root cannot write, for example `IPublic<Hidden>`. Thus the wrapper entry of this module casts a value that only this module erases, and then passes the value on. For `Func<A1, ..., An, X>`, it passes on a delegate of the type that the entry of the imported module takes.
5. The module does not decide suppression by tags. The module outputs the derived registration and also the concrete registration with tags that can suppress it. The composition root applies suppression (see [Suppression](Analysis.Model.spec.md#suppression)) after it filters tags. A suppressor without tags suppresses the derived registration in each view. A suppressor also suppresses it when the derived registration has tags and each of them is also a tag of the suppressor. In both cases the module does not output the derived registration.
6. The composition root does not close the same closed identity again. Thus the closing needs no type argument that the composition root cannot write, and it causes no `SGIOC405`.

```csharp
#region Define:
internal sealed class Dto;

public interface IValidator<T>;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IValidator<>)])]
public sealed class Validator<T> : IValidator<T>;

[IocRegister(ServiceLifetime.Scoped)]
internal sealed class DtoConsumer(IValidator<Dto> validator);
#endregion

#region Generate:
// The generic entry of the open registration
public static global::Mod.Validator<__T0> Create_Validator<__T0>() => new global::Mod.Validator<__T0>();

// The closing entry of Validator<Dto>: the composition root cannot write Dto
public static object Create_Validator_Dto() => new global::Mod.Validator<global::Mod.Dto>();
#endregion
```

A module `Mid` imports the module `Lib` and closes an open registration of `Lib`. The derived registration has inaccessible nodes of the two modules:

```csharp
#region Define:
// Lib
public interface IStore<T>;
internal interface IDb;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore<>)])]
internal sealed class Store<T>(IDb db) : IStore<T>;

// Mid
internal sealed class Order;

[IocRegister(ServiceLifetime.Scoped)]
internal sealed class OrderService(IStore<Order> store);
#endregion

#region Generate:
// Lib: the generic entries of the open registration
public static object Create_Store<__T0>(object db) => new global::Lib.Store<__T0>((global::Lib.IDb)db);
public static global::System.Type Type_Store<__T0>() => typeof(global::Lib.Store<__T0>);

// Mid: it cannot write Store<Order> or IDb
public static object Create_Store_Order(object db) => global::Lib.LibModule.__IocModule.Create_Store<global::Mid.Order>(db);
public static global::System.Type Type_Store_Order() => global::Lib.LibModule.__IocModule.Type_Store<global::Mid.Order>();
#endregion
```

When code in the module needs an open generic closed with an inaccessible type, the handling depends on the source of the open generic:

| Source of the open generic | Output of the module | What the composition root does |
| --- | --- | --- |
| The module itself, or a module that it imports | An instance definition with `derived: true`, and a closing entry | Handles it as a normal closed definition |
| None of them | A type entry for the core service type | With a fallback provider: resolves from the fallback provider by `Type`. Without one: missing dependency. |
| The assembly of the composition root itself, or another module that this module does not import | Same as above (the module cannot know), and an [accept entry](#accept-entry) for the inaccessible type | Closes the open registration through the accept entry (see [Closing by the composition root](#closing-by-the-composition-root)). When it cannot, it reports `SGIOC405` |

An example of the second case is an open generic of the fallback provider, such as `ILogger<>` or `IOptions<>`.

The module cannot know the third case at its compile time. Thus it gives an accept entry for each such type, and an error of this case is at the composition root.

The mapping of a generic decorator of an imported open registration can also give a type argument from the service type pattern. For example, `Hidden` is an internal type of the module, and the pattern `IPair<Hidden, T>` gives the decorator `PairDec<A, B>` the type argument `Hidden` for `A`. The composition root cannot write such a type argument. It needs an accept entry for it, as for a type argument of the open registration (see [Closing by the composition root](#closing-by-the-composition-root)). When it cannot close through an accept entry, it does not produce the derived registration. It reports `SGIOC405` for the decorator.

### Accept entry

A **hidden type** is a named type in a type argument, together with its own type arguments. The named type is inaccessible, and each node between it and the root of the type argument is accessible. `Order` is the hidden type of `IRepo<Order>` and of `IRepo<List<Order>>`. `Hidden<int>` is the hidden type of `IRepo<Hidden<int>>`.

The composition root cannot write a hidden type of a module. With an accept entry, the composition root uses that type as a type argument (see [Closing by the composition root](#closing-by-the-composition-root)).

The module looks at each requested type. The requested types are the dependencies of each instance definition and of each decorator in the module output. The types of the demand list are requested types too. In each one, the module takes the hidden types in the type arguments of the core service type. A hidden type gets an accept entry when it fulfils all these conditions:

- Each inaccessible node of the hidden type is a type of this assembly. The module output does not use `InternalsVisibleTo`.
- The hidden type mentions no type parameter.
- The entry class can name the hidden type: no node of it is a `private`, `protected` or `private protected` nested type.
- The hidden type is not a ref struct.

The module generates one visitor interface and one accept entry for each such hidden type. When one requested type has more than one hidden type, the module also generates one visitor interface and one accept entry for these hidden types together. It does so only when each of them fulfils the conditions. The type parameters of the visitor then follow the type sort key of the hidden types.

The module does not test if a registration provides the requested type. It cannot know the registrations of the composition root.

```text
public interface {interface}
{
    object Visit<__T0, ...>() {where constraints};
}

public static object {entry}<TVisitor>(ref TVisitor visitor) where TVisitor : {interface}
    => visitor.Visit<{hidden type}, ...>();
```

Each type parameter of `Visit` has the constraints that its hidden type satisfies and that another assembly can write:

| Hidden type | Constraint |
| --- | --- |
| A reference type without a base class in the row below | `class` |
| A type with a base class that is not `System.Object`, `System.ValueType` or `System.Array` | The nearest base class that is accessible. It replaces `class`, because a `where` clause cannot have both. Examples are a base class of a class, `System.Enum` of an enum, and `System.MulticastDelegate` of a delegate. A base class that is a hidden type of the same accept entry is a type parameter in the constraint. `class` then stays: the compiler does not take such a type parameter as a reference type. |
| A value type that is not unmanaged | `struct` |
| An unmanaged value type | `unmanaged` |
| A type that implements interfaces | Each interface that is accessible |
| A class that satisfies `new()` by the [check of generic constraints](Analysis.Model.spec.md#check-of-generic-constraints) | `new()` |

A type parameter of `Visit` has no `DynamicallyAccessedMembersAttribute`. The module cannot know which members an open registration of a composition root reads with reflection.

A base class or an interface can mention a hidden type of the same accept entry, for example `IComparable<Order>` or `IRequest<Receipt>`. The constraint then has the type parameter that stands for that hidden type. A base class or an interface that is still inaccessible after this change is not a constraint.

```csharp
#region Define:
public interface IRepo<T>;
public interface IBehavior<TRequest, TResult>;
public interface IRequest<TResult>;
public abstract class Message;
internal sealed class Order : Message, IRequest<Receipt>, IComparable<Order>;
internal sealed class Receipt;
internal readonly struct OrderId;

[IocRegister(ServiceLifetime.Scoped)]
internal sealed class OrderService(IRepo<Order> orders, IRepo<OrderId> ids, IBehavior<Order, Receipt> behavior);
#endregion

#region Generate:
// IRequest<Receipt> is inaccessible, so it is not a constraint here
public interface IVisitor_Order
{
    object Visit<__T0>() where __T0 : global::Mod.Message, global::System.IComparable<__T0>, new();
}

public static object Accept_Order<TVisitor>(ref TVisitor visitor) where TVisitor : IVisitor_Order
    => visitor.Visit<global::Mod.Order>();

public interface IVisitor_OrderId
{
    object Visit<__T0>() where __T0 : unmanaged;
}

public static object Accept_OrderId<TVisitor>(ref TVisitor visitor) where TVisitor : IVisitor_OrderId
    => visitor.Visit<global::Mod.OrderId>();

// The two hidden types of IBehavior<Order, Receipt> together
public interface IVisitor_Order_Receipt
{
    object Visit<__T0, __T1>()
        where __T0 : global::Mod.Message, global::Mod.IRequest<__T1>, global::System.IComparable<__T0>, new()
        where __T1 : class, new();
}

public static object Accept_Order_Receipt<TVisitor>(ref TVisitor visitor) where TVisitor : IVisitor_Order_Receipt
    => visitor.Visit<global::Mod.Order, global::Mod.Receipt>();
#endregion
```

The module also generates the visitor interface and the accept entry of `Receipt` alone. A call through an accept entry works under NativeAOT for a hidden class and for a hidden struct (tested, see the ADRs).

### Closing by the composition root

Closing in a composition root can need a type argument that the composition root cannot write (see [Accessibility](Analysis.Model.spec.md#accessibility) in Analysis model). The type argument can be one of the open registration, or one that the mapping gives to a generic decorator. No module output has that derived registration when the module of the type does not import the open registration. The composition root then closes through an accept entry.

The composition root looks at the type arguments of the open registration and of its generic decorators. In them, it collects each named type that it cannot write and whose outer nodes it can write. These are the hidden types of the closing. It produces the derived registration when all these conditions are true:

1. A module in the view gives an accept entry for the hidden types of the closing. The accept entry can have more hidden types. The composition root takes the one with the fewest hidden types. Each constraint type of that accept entry MUST be a type that the composition root references: without it, the composition root cannot implement the visitor interface.
2. The constraints fit when each hidden type is the type parameter of the visitor interface that stands for it.
3. The type parameter of the visitor interface gives each annotation that a hidden type needs.

For the second condition, the generator uses the [check of generic constraints](Analysis.Model.spec.md#check-of-generic-constraints) with the type parameters of `Visit` as type arguments. A constraint fits in this check if and only if the compiler accepts it in a generic method that has the constraints of the visitor interface (tested, see the ADRs). The generator checks the constraints of:

- Each type parameter of the open registration.
- Each type parameter of each generic decorator.
- Each type parameter of each generic type that has a hidden type in a type argument, such as `Page<T>` in `IRepo<Page<Order>>`.

For the third condition, the generator looks at the same type parameters. One of them can have an annotation (see [Annotation of a type parameter](#annotation-of-a-type-parameter)). The annotation of an open registration or of a generic decorator has the two sources of that section: the attribute, and the types of the dependencies. For an open registration or a generic decorator of a module, the value comes from the module info. The type argument of that type parameter decides the result:

| Type argument | Result |
| --- | --- |
| A hidden type of the accept entry | The generic method of the closing entry has the type parameter of the visitor interface in this place, and that type parameter has no annotation. The condition is true only in one case: the annotation asks only for `PublicParameterlessConstructor`, and the type parameter of the visitor interface has `new()`, `struct` or `unmanaged`. The trimmer takes each of these constraints as that annotation. |
| `Nullable<T>` of a hidden type of the accept entry | The condition is false. An annotation on `Nullable<T>` applies to `T`, and a constraint does not give the annotation there. |
| Each other type, such as `List<Order>` or `Order[]` for the hidden type `Order` | The condition is true. The trimmer knows the members of the type for each type argument. |

A dependency of the type `Lazy<T>` does not make the condition false: the generic methods of the closing entries suppress the trim warning for it. A `Lazy<T>` in a type argument of the closing is different. It is a generic type that has a hidden type in a type argument, and its annotation applies. The generated code does not create that `Lazy<T>`, so the generator cannot know that it has a factory.

When the third condition is false, the generic method would cause the trim warning `IL2091`. The trimmer would not keep the members of the hidden type, and the code that reads them would fail at run time (tested, see the ADRs).

When a condition is false, closing does not produce the derived registration, and the composition root reports `SGIOC405` with the reason. When the compilation does not have the visitor interface, the generator does not check the second condition. The compiler then reports an error in the generated code.

For a derived registration that it produces, the composition root generates closing entries of its own:

- A construction entry.
- A decorator entry for each decorator of this assembly, and for each decorator of a module whose types contain a hidden type.
- A type entry for each type of the derived registration that contains a hidden type, and a wrapper entry for each such wrapper type. The types are the ones that a module gives type entries for (see [Which types have a type entry](#which-types-have-a-type-entry)). A type without a hidden type can have a generic entry in a module that takes a hidden type as a type argument. Such a type gets these entries too.

Each of these entries has the signature of the same entry of a module: the erasure rule decides the types, and the name is unique in its class. The entries are in a private nested class of the container class, or of the class of the service collection extension. The other generated code of the composition root handles the derived registration as an imported instance definition, and each hidden type as an inaccessible type.

Each entry has three parts:

- A generic method does the work. Its type parameters are in the place of the hidden types of the accept entry. They have the constraints of the visitor interface. A hidden type of another accept entry is an inaccessible type in this method. For an open registration of this assembly, the method creates the instance as the construction entry of a module does. For an open registration of a module, it calls the generic entry of that module.
- A struct implements the visitor interface. It keeps the arguments of the entry, and `Visit` calls the generic method.
- The entry creates the struct and calls the accept entry.

A struct cannot keep a span. A wrapper entry for a collection or a dictionary copies its items to an array first.

```csharp
#region Define:
// Contracts
public interface IRepo<T>;

// Mod: it references only Contracts
internal sealed class Order;

[IocRegister(ServiceLifetime.Scoped)]
internal sealed class OrderService(IRepo<Order> orders);

// App: the composition root
internal sealed class Db;

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IRepo<>)])]
internal sealed class Repo<T>(Db db) : IRepo<T> where T : class;
#endregion

#region Generate:
// App, in the private nested class of the container
public static object Create_Repo_Order(object db)
{
    Create_Repo_Order__Visitor visitor = new(db);
    return global::Mod.ModModule.__IocModule.Accept_Order(ref visitor);
}

private readonly struct Create_Repo_Order__Visitor(object db) : global::Mod.ModModule.__IocModule.IVisitor_Order
{
    public object Visit<__T0>() where __T0 : class, new() => Create_Repo_Order__Visit<__T0>(db);
}

private static object Create_Repo_Order__Visit<__T0>(object db) where __T0 : class, new()
    => new global::App.Repo<__T0>((global::App.Db)db);

public static global::System.Type Type_Repo_Order()
{
    Type_Repo_Order__Visitor visitor = default;
    return (global::System.Type)global::Mod.ModModule.__IocModule.Accept_Order(ref visitor);
}

private readonly struct Type_Repo_Order__Visitor : global::Mod.ModModule.__IocModule.IVisitor_Order
{
    public object Visit<__T0>() where __T0 : class, new() => Type_Repo_Order__Visit<__T0>();
}

private static global::System.Type Type_Repo_Order__Visit<__T0>() where __T0 : class, new()
    => typeof(global::App.Repo<__T0>);
#endregion
```

## Checks on the module side

| Condition | Diagnostic | Consequence |
| --- | --- | --- |
| A key in the module output is inaccessible | `SGIOC105` | The module output is not generated |
| An open registration or generic decorator in the output has a constraint that references an inaccessible type | `SGIOC106` | The module output is not generated |
| The module class is not public, is not a top-level type, or is generic. It declares a member whose name starts with `__`, or a type of this assembly has the name of its carrier type | `SGIOC107` | The module output is not generated |
| The module class is an `ExplicitOnly` container | `SGIOC102` | The module output is not generated |
| The same assembly has more than one module | `SGIOC103` | The module output is not generated |
| The definite check finds an error in the dependency graph | `SGIOC3xx` | The module output is not generated |

- `SGIOC105`: a key in the module output MUST be accessible outside the assembly (see [Keyed services](Semantics.spec.md#keyed-services)). The error is in the assembly of the module.
  - The check covers these keys:
    - The key of each instance definition of the assembly scope.
    - Each key that a dependency site of such a definition or of its decorators specifies. Each decorator in `Decorators` counts, also one that applies to no service type. The composition root decides the mapping.
    - The key of each demand.
  - A value key is accessible when its type is accessible. A symbol key is accessible when the type that contains the member, the member itself, and the type of the member are accessible.
- `SGIOC106`: a generic constraint of an open generic implementation or decorator in the module output MUST NOT refer to a type that is not accessible outside the assembly. The error is in the assembly of the module. The importer cannot check such a constraint, and the public generic entry cannot be declared.

When the module output is not generated, the importer sees a class that has `IocModuleAttribute` but no carrier type. The generator reports `SGIOC201`.

## Importer

### Import rules

- The tag settings of the composition root decide the filter. The composition root treats imported registrations and its own registrations the same.
- An `ExplicitOnly` container includes all registrations that it imports.
- The module info of each module contains only the registrations and the import list of its own assembly. The importer walks the imports recursively itself (see [Read sequence](#read-sequence)).
- The composition root applies decorators.
- The composition root decides the closed generics from the complete dependency graph. A closed generic with a type argument that the composition root cannot write is different: a module closes it (see [Closing entry](#closing-entry)), or the composition root closes it through an accept entry (see [Closing by the composition root](#closing-by-the-composition-root)).
- The order of imports does not affect any observable behavior (see the ordering rule in [Registration model](Semantics.spec.md#registration-model)).

### Read sequence

1. Get the symbol of the module class from `IocImportModuleAttribute.Module`. If the module class is in the assembly of the importer, report `SGIOC104`.
2. Look for the carrier type in the assembly that contains that symbol, and read the string argument of `IocModuleInfoAttribute`. A nested type, a generic type, or a type that is not a named type has no carrier type. If the carrier type or the attribute is not found, report `SGIOC201`.
3. Parse the JSON. For an unknown version, report `SGIOC202`. For a format error, report `SGIOC206`.
4. Do the same recursively for each item of `imports`. If the assembly of a module class is not in the references of the importer, report `SGIOC204`.
5. Record the path during the traversal. If the traversal comes back to a module that is already on the path, report `SGIOC203`.
6. When more than one path leads to the same module, process it only once. A module is identified by the assembly and the full metadata name of its module class.
7. Merge the instance definitions of all modules. If an instance definition with the same identity appears in two assemblies, report `SGIOC205`. A derived registration with `derived: true` does not count (see [Closing entry](#closing-entry)).

More than one referenced assembly can have the simple name that the module info gives for the assembly of a type. Then the first step of the type resolution fails, and the generator reports `SGIOC207` instead of `SGIOC201` or `SGIOC204`.

The generator reports each problem one time for each registration scope. See [Import problems](Diagnostics.spec.md#import-problems). When the read of a module fails, the generator does not report the missing dependencies that occur because the instance definitions of that module do not exist. The outputs that depend on that import are not generated.

### How the importer resolves types

| Type | Handling |
| --- | --- |
| The full type reference is accessible | Resolve each named type with the steps below. Then build the type reference again from the symbol. |
| The type reference contains an inaccessible node | Resolve each accessible node with the steps below, and build it again from its symbol. Do not look for a symbol of an inaccessible node. The JSON identifies it by `assembly` and `definition`. The exception is an inaccessible node of an assembly that gives `InternalsVisibleTo` to the importer: resolve it with the same steps, and build it again from its symbol. When this fails, or when the importer cannot write the symbol (see [Accessibility](Analysis.Model.spec.md#accessibility) in Analysis model), the node stays as the JSON gives it. This is not an error. |
| A step below fails | `SGIOC204`: the importer has no reference to the assembly that contains the type. `SGIOC207` when the first step fails because more than one assembly has the simple name |

Steps to resolve a named type from `assembly` and `definition`:

1. Find the assembly with the simple name `assembly` among the assembly of the compilation and the assemblies that it references. The step fails when there is no such assembly, or more than one.
2. Split `definition` at each `+`. Take the outermost type name. Look for it in that assembly as a type that the assembly defines. If the assembly does not define it, look for it as a type that the assembly forwards. The importer MUST try both. The same type is a definition for one target framework and a forwarded type for another.
3. For each further part of `definition`, find the nested type with that metadata name in the type of the step before. A lookup of a forwarded type does not accept a nested name, so the importer goes down one level at a time.
4. The step fails when the result is missing or is an error type.

The importer MUST NOT look for the type by metadata name in the whole compilation. That lookup ignores `assembly`. It can return a different type with the same name, and it succeeds for an assembly that the importer does not reference (tested, see the ADRs).

A module and its importer can have different target frameworks, so the `assembly` of the same type can differ between them. The importer decides whether two accessible types are the same from the resolved symbols. It MUST NOT compare the `assembly` and `definition` strings of the JSON for that purpose. This rule also applies to the accessible nodes of a type with an inaccessible node. Thus a type entry for `IEnumerable<S>` matches the `IEnumerable<S>` that the composition root builds itself.

The importer does not depend on inaccessible symbols in the module. For an inaccessible type that it cannot write, the importer does only three things. It compares the type for equality. It calls the type entry to get the `Type`. It calls the wrapper entry to create an instance.

### How the importer uses entries

| Need | Procedure |
| --- | --- |
| Create an imported instance | Call `entry`. The arguments follow the order of `dependencies`. For an optional dependency, pass the flag and the value. |
| Use the instance as an accessible service type `S` | When the entry returns `object`, cast with `(S)instance` |
| Use the instance as an inaccessible type that the composition root can write | When the entry returns `object`, cast to that type |
| Pass the instance to an inaccessible parameter of another entry | Pass the `object` directly |
| Apply a decorator | Call the `entry` of the decorator. For a generic decorator, give the type arguments that the mapping gives. Pass the inner instance at the position `chains[].inner`. The other positions are normal dependencies. |
| Register or look up an inaccessible service type by `Type` | Call `types[].entry` |
| Create an inaccessible wrapper type | Call `types[].wrap` |
| Close an open registration when the composition root can write each type argument | Call the generic `entry` with the type arguments. A type argument can be an inaccessible type of the composition root itself, or an internal type of an assembly that gives `InternalsVisibleTo` to the composition root. |
| Close an open registration when the composition root cannot write a type argument | Use the `derived` instance definition in the module output. When no module output has it, call the accept entry (`visitors[].entry`) of the module of that type. See [Closing by the composition root](#closing-by-the-composition-root) |

## See also

- [Module info JSON](Module.Json.spec.md)
- [Semantics](Semantics.spec.md)
- [Analysis model of the dependency graph](Analysis.Model.spec.md)
- [Container output](Container.Output.spec.md)
- [Service collection extension output](ServiceCollection.Output.spec.md)
- [Diagnostic list](Diagnostics.spec.md)
