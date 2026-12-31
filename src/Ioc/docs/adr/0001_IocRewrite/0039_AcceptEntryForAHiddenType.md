---
status: accepted
date: 2026-12-31
---

# Accept entry for a hidden type

## Context and problem statement

A module can ask for an open generic with one of its internal types as the type argument, for example `IRepo<Order>`. [ADR IocRewrite/0002](0002_CrossAssemblyComposition.md) lets the module do this closing itself when the open registration is in the module or in a module that it imports.

One case had no support. The open registration is in the assembly of the composition root, or in a module that the first module does not import:

- The module can write `Order`, but it cannot see the open registration `Repo<>`.
- The composition root can write `Repo<>`, but it cannot write `Order`.

No assembly can write `Repo<Order>`, and the composition root reported `SGIOC405`. Each way around the error changed the module:

- Make the type public.
- Give `InternalsVisibleTo` to the composition root.
- Import the module that has the open registration. This is not possible when the open registration is in the composition root.

The developer of the composition root does not always own the module. The constitution listed a generic visitor for this case as a deferred feature.

## Decision outcome

1. **The generic visitor is part of the core.** The constitution does not list it as a deferred feature.
2. **A module gives an accept entry for each hidden type.** A hidden type is an internal type of the module in a type argument of a service that the module asks for. The accept entry is a generic method that takes a visitor. It calls the generic method of the visitor with the hidden type as the type argument. See [Module output](../../spec/Module.Output.spec.md#accept-entry), "Accept entry".
3. **A module gives each accept entry without a setting.** A module cannot know at its compile time if a composition root has an open registration for a type. The composition root can also resolve the type from a fallback provider. Thus `ILogger<InternalService>` gives an accept entry for `InternalService` too. The module also does not test if one of its own registrations provides the type. The composition root can have a second open registration for the same service type.
4. **The module generates the visitor interface, one for each hidden type.** The type parameter of its generic method has the constraints that the hidden type satisfies and that another assembly can write: `class`, `struct`, `unmanaged`, `new()`, the nearest accessible base class, and each accessible interface.
5. **One requested type with more than one hidden type gives one more accept entry.** Its visitor has one type parameter for each hidden type. A constraint that mentions another hidden type of the entry has the type parameter of that type, for example `where __T0 : IRequest<__T1>`. The composition root takes the accept entry with the fewest hidden types that has each hidden type of a closing. Thus an accept entry for three types also serves a closing with two of them.
6. **The composition root generates closing entries of its own.** They have the signatures of the closing entries of a module. Each one creates a visitor and calls the accept entry. The visitor does the work with its type parameters in the place of the hidden types. The container and the service collection extension use these entries as they use the entries of a module. See [Module output](../../spec/Module.Output.spec.md#closing-by-the-composition-root), "Closing by the composition root".
7. **The composition root checks the constraints with the type parameters of the visitor interface.** It reads the type parameters of the generic method from the symbol of the interface. It uses them as type arguments in the check of generic constraints of [ADR IocRewrite/0003](0003_GenericsAndConstraints.md). The check then decides what the compiler accepts in the generic method that the composition root generates.
8. **The format version of the module info stays `1`.** The format is not released.
9. **`SGIOC405` gives the reason.** More than one condition can stop a closing, and the message names the one that applies.

The composition root still reports `SGIOC405` in these cases:

- No module of the view gives an accept entry for the hidden types of the closing. An example is a type with inaccessible nodes of two assemblies, such as `Box<Hidden>` when `Box<T>` and `Hidden` are internal types of two modules.
- A constraint type of the accept entry is in an assembly that the composition root does not reference. The composition root cannot implement the visitor interface then.
- A constraint does not fit with the type parameters of the visitor interface. An example is `Pair<A, B> where B : IOf<A>` with a public type `Wrap : IOf<Hidden>` for `B`: the compiler cannot convert `Wrap` to `IOf<__T0>`.
- A type parameter that gets a hidden type has `DynamicallyAccessedMembersAttribute`, and the type parameter of the visitor interface does not give the annotation. See [ADR IocRewrite/0040](0040_AnnotationOfATypeParameterForTheTrimmer.md).

### Consequences

- Good: a module can keep its types internal and depend only on the contracts. The composition root or another module gives the open implementation.
- Good: the container and the service collection extension need no new form for a type. They erase a type with a hidden type to `object`, as they erase each inaccessible type of a module.
- Good: the generator has one rule table for constraints. The compiler confirms it for type parameters too.
- Bad: each module output has one interface and one method more for each hidden type, also when no composition root uses them. A requested type with more than one hidden type adds one more of each. An interface repeats each accessible interface of its hidden type.
- Bad: a hidden type can have a base class or an interface of an assembly that the composition root does not reference. Such a type cannot be a type argument of a closing until the composition root references that assembly.
- Bad: the module reads the compilation to get the constraints of each hidden type. Closing in a composition root reads the compilation when a module of the view gives an accept entry.
- Bad: a wrapper entry that the composition root generates for a collection or a dictionary copies its items to an array. A visitor is a struct, and a struct cannot hold a span.

## Rejected options

- **A setting on the module that selects the hidden types.** The developer of the module does not know which composition root needs an accept entry. The error would stay in the composition root, and its developer would have to change the module.
- **An accept entry only for a type that no registration in the view of the module provides.** A second open registration of the composition root for a type that the module closes itself would still cause `SGIOC405`. The rule would also need more words.
- **One visitor interface in the `SourceGen.Ioc` library.** A generic method of a shared interface has no constraints. The implementation of the composition root cannot write `new Repo<T>()` when `Repo<T>` has `where T : class` (CS0452, see Evidence). Open implementations with such a constraint are frequent.
- **A third form of a type in the container.** The container would write each member of a derived registration in a generic context, with a type parameter for the hidden type. The fields, the resolvers, the lookup table and the wrappers of a container are outside each generic method, so each of them would need a second form. The closing entries keep this in one place.
- **A visitor that is a ref struct, so that it can hold a span.** The accept entry would need `allows ref struct` on its type parameter. That needs a run time with the feature, and a module can target `netstandard2.0`.
- **A table of rules of its own for the constraints of a closing through an accept entry.** The first version had one. It accepted `class`, `struct`, `unmanaged` and `new()` on a type parameter whose type argument is the hidden type. It refused each type constraint. It did not see the constraints of a generic type around the hidden type, such as `Page<T> where T : IEntity`, and the generated code did not compile (CS0311). The check with the type parameters of the visitor interface has no such list of cases.
- **An import problem for a constraint type that the composition root does not reference.** The import of the module would fail with `SGIOC204`, also when the composition root closes nothing through that accept entry. Only a closing that needs the accept entry reports the missing reference, with `SGIOC405`.
- **An accept entry for each subset of the hidden types of a requested type.** A closing can need two of three hidden types. Three hidden types would give seven accept entries. The accept entry of the three types serves each subset: the generic method does not use the other type parameter.

## Evidence

Tested on Windows x64 with .NET SDK 11.0.101, target framework net10.0, with JIT and with NativeAOT (`PublishAot`, warnings as errors).

A hand-written prototype of three assemblies:

- `Contracts` has the public interfaces `IRepo<T>` and `IEntity`.
- `Orders` references only `Contracts`. It has an internal class `Order`, an internal struct `OrderId`, a visitor interface without constraints, a visitor interface with `class, IEntity, new()`, and public accept methods.
- `App` references the two assemblies. It has internal open generic classes and struct visitors.

Results:

- The JIT output and the NativeAOT output are the same. The NativeAOT publish has no warnings.
- A visitor creates `LoggingRepo<T>(new Repo<T>(db))` for the internal class and for the internal struct. The run-time types are `LoggingRepo<Order>` and `LoggingRepo<OrderId>`.
- A visitor returns `typeof(IEnumerable<IRepo<T>>)` for the internal struct. The result is `IEnumerable<IRepo<OrderId>>`.
- A visitor whose method has the constraints `class, IEntity, new()` creates `EntityRepo<T>`, which has the same constraints.
- In a visitor method without constraints, `new EntityRepo<T>()` gives CS0452.

Not tested in the prototype: net11.0, a module for `netstandard2.0` or `net48`, an asynchronous entry, and the time that a call through a visitor takes.

The generator, with .NET SDK 11.0.101, net10.0 and net11.0:

- The tests of the generator compile a module with internal types, a second module with open registrations, and a composition root. They load the assemblies and run the generated container and the generated service collection extension (`AcceptEntryScenarioTests`, `AcceptEntryTests`). The open registrations are in the composition root and in the second module.
  - They cover an internal class, an internal struct, and the class in an array and in `List<T>`.
  - They cover an internal implementation type, an internal dependency, and a generic decorator of each assembly. A dependency of one open registration makes the composition root close a second one.
  - They cover the wrapper types `Lazy<T>`, `Func<T>` and `IEnumerable<T>` of a type with the hidden type, a dictionary, and a collection of `KeyValuePair<K, T>`.
  - They cover an optional dependency with and without a registration, and a member that keeps its initializer.
  - They cover a key with a `[ServiceKey]` parameter, a generic factory method, an injection method with a disposal, and an asynchronous injection method.
- The AOT test project runs `VisitorClosingTests` with JIT and with NativeAOT. The tests use a container, a container with a fallback provider, and the service collection extension. The NativeAOT publish has no warnings.
  - The open registrations are in the composition root and in a module that imports the module of the internal types.
  - The tests cover the lifetimes Scoped and Singleton, a key, a decorator, an asynchronous entry, a resolution by `Type`, and the disposal of a scope.

The check of constraints with a type parameter as the type argument (Roslyn 5.12.0, compilations in memory, `VisitorConstraintMatrixTests`):

- The test compares the check with the compiler in 3,696 cells: 21 constrained generic types, 22 sets of constraints of the type parameter of a visitor, and 8 shapes of the type argument. The ground truth is the result of the compiler for `typeof(P<A>)` in a generic method with those constraints.
- The special constraints of the generic types are `class`, `struct`, `unmanaged`, `new()` and `notnull`. The type constraints are an interface, a base class, a constraint that mentions the type parameter itself, a variant interface, `System.Enum`, and `System.Delegate`.
- The shapes are the type parameter itself, an array, a generic class, a generic struct, a generic type with a constraint of its own, and `Nullable<T>`.
- The check agrees with the compiler in each cell. A changed rule for `new()` gives 66 differences.

The tests of the generator also run a composition root with type constraints and with more than one hidden type in a closing (`AcceptEntryConstraintTests`):

- The constraints are a base class, an interface, a constraint that mentions the type parameter itself, and a constraint from one hidden type to another.
- One closing has two hidden types, and one has three.
- One closing has two of the three hidden types of an accept entry.

Not tested: a module for `netstandard2.0` or `net48`, and the time that a call through a visitor takes. The tests do not use a dictionary or a `KeyValuePair<K, T>` of a type with the hidden type under NativeAOT.
