---
status: accepted
date: 2027-01-01
---

# Annotation of a type parameter for the trimmer

## Context and problem statement

A type parameter of a generic service can have `DynamicallyAccessedMembersAttribute`. The attribute tells the trimmer which members of each type argument to keep. A developer adds it when the service reads the members of `T` with reflection. A developer also adds it when the service gives `T` to an API that has the attribute, for example `Activator.CreateInstance`. The trim analyzer asks for it.

The trimmer applies the annotation where code writes the closed type. Most of the generated code writes closed types, so it needs nothing. Two kinds of generated methods have type parameters of their own:

- A generic entry of a module. `Create_Repo<__T0>()` creates `new Repo<__T0>()`.
- The generic method of a closing entry of a composition root. It does the work of `Visit<__T0>()` of a visitor interface (see [ADR IocRewrite/0039](0039_AcceptEntryForAHiddenType.md)).

These type parameters had no annotation. Such a method also writes types that the code of the developer does not write in a place where a tool asks for an annotation. Examples are the `typeof` of the type of a dependency in a type entry, and `new Lazy<T>(...)` in a wrapper entry.

The constitution says that the generated code publishes with NativeAOT without warnings, and that it handles the limits of trimming correctly. The tests in "Evidence" showed three problems:

- Each such method caused the trim warning `IL2091`. The warning was in generated code, so the developer could not correct it.
- An internal open implementation type of a module failed in the trimmed program when the composition root closed it with a type of its own. `Activator.CreateInstance` threw `MissingMethodException`.
- An open registration of the composition root that it closed through an accept entry got wrong data in the trimmed program. A type with two public properties showed none, and no exception occurred.

The same program was correct without trimming. Thus the tests of a developer on the JIT do not find the problem.

## Decision outcome

1. **A generic entry copies the annotation.** Each type parameter of a generic entry has the `DynamicallyAccessedMembersAttribute` of the type parameter of the declaration. The declaration is an open implementation type, a generic factory method, or a generic decorator. A caller that gives a type argument to the entry then satisfies the annotation, and the trimmer keeps the members. See [Module output](../../spec/Module.Output.spec.md#annotation-of-a-type-parameter), "Annotation of a type parameter".
2. **A generic entry also takes the annotation of the types of its dependencies.** A dependency can have a generic type whose type parameter has the attribute, with a type parameter of the declaration as the type argument, for example `IValidator<T>`. The trim analyzer and the native compiler ask for no annotation in the code of the declaration. But a type entry writes `typeof(IValidator<__T0>)`, and the native compiler reports it. So the type parameter of the entry gets the annotation of each such type. The return type of a generic factory method gives its annotations too.
3. **The base class and the interfaces of the declaration are not a source.** The tools report them in the code of the developer, so the developer adds the attribute.
4. **`Lazy<T>` of a type parameter gives no annotation, and the generic method suppresses the warning.** `Lazy<T>` asks for the public constructor without parameters of `T`. Only a `Lazy<T>` without a factory uses it, and the generated code gives each `Lazy<T>` a factory. A generic method that writes `Lazy<T>` with one of its type parameters as `T` has `UnconditionalSuppressMessageAttribute` for `IL2091`. Thus a composition root can close an open registration that takes `Lazy<T>` with a hidden type that has no such constructor.
5. **A `Lazy<T>` in a type argument of a closing keeps its annotation.** An example is `IRepo<Lazy<Order>>`. The code of the developer creates that `Lazy<T>`, and the generator cannot know that it has a factory.
6. **The generator finds the attribute by its namespace and its name.** The trimmer does the same. A library for an older target framework can have its own copy of the attribute.
7. **The entry writes the value as a number.** The generator then needs no list of the names of the enumeration, and each combination of flags is exact.
8. **The module info records the value.** A type parameter has the integer property `dynamicallyAccessedMembers`. The format version stays `1`: the format is not released.
9. **A closing through an accept entry that cannot give an annotation reports `SGIOC405`.** The visitor interface is in the module. The module cannot know which members an open registration of a composition root reads, so the type parameter of `Visit` has no annotation. The method of the composition root that implements it must have the same annotations as the interface. Thus the generic method of the closing entry cannot give an annotation to an open registration.
10. **A constraint of the visitor interface can give one annotation.** The trimmer takes `new()`, `struct` and `unmanaged` as the annotation `PublicParameterlessConstructor`. A closing whose annotation asks only for that member is possible when the type parameter of the visitor interface has one of these constraints.
11. **Only a hidden type itself needs the annotation.** A type argument such as `List<Order>` or `Order[]` is a type that the trimmer knows. This is also true when the hidden type `Order` is a type parameter in the generic method. `Nullable<T>` is the exception: an annotation on it applies to `T`, and the tools do not agree that a constraint gives the annotation there. The generator reports `SGIOC405` for it.

The ways around this `SGIOC405` are the same as for each other one. The developer makes the type public, gives `InternalsVisibleTo` to the composition root, or imports the module that has the open registration.

### Consequences

- Good: a generic entry of a module causes no trim warning, and reflection on the type argument works in a trimmed program.
- Good: a failure that occurred only in a trimmed program is now an error at compile time. In one case, that failure had no exception.
- Good: the annotation for the public constructor without parameters works through an accept entry for a class that has that constructor, and for a value type.
- Good: an open registration that takes `Lazy<T>` of its type parameter works with each type argument, also through an accept entry.
- Bad: a closing with `Lazy<T>` of a hidden type in a type argument of the service reports `SGIOC405` when the hidden type has no public constructor without parameters.
- Bad: a generic method with the suppression reports no `IL2091` at all. A later mistake in the rules for another type in that method would cause no warning.
- Bad: one shape still causes `IL2091` from the trim analyzer. A dependency has a type such as `Annotated<T?>`, and its annotation asks only for the public constructor without parameters. The composition root closes with a hidden value type through an accept entry. The trim analyzer reports `Annotated<__T0?>`, and the native compiler does not.
- Bad: the composition root cannot close an open registration that has another annotation through an accept entry.
- Bad: when the code of a module cannot write the attribute type, the entry has no annotation and the warning stays. This needs a declaration in another assembly with an internal copy of the attribute, and a target framework without the attribute.

## Rejected options

- **Only the annotation on the type parameter of the declaration.** This was the first version. The type entries and the wrapper entries of a dependency with an annotated type still caused `IL2091`. The developer could not correct it: the tools ask for no annotation in the code of the declaration.
- **`SGIOC405` for `Lazy<T>` of a hidden type without a public constructor without parameters.** The rule for the types of the dependencies would give this result without an exception for `Lazy<T>`. The program is correct, because the `Lazy<T>` has a factory. The developer would have to change `Lazy<T>` to `Func<T>` only to remove the error.
- **`DynamicallyAccessedMemberTypes.All` on each type parameter of each visitor interface.** The generic method of the composition root would then satisfy each annotation. But a module gives an accept entry for each hidden type without a setting. The trimmer would keep all members of each hidden type in each application, also when no open registration has an annotation. The size cost of this option was not measured.
- **A setting on the module that selects the annotation of a visitor interface.** The developer of the module does not know the open registrations of a composition root. This is the reason against a setting in [ADR IocRewrite/0039](0039_AcceptEntryForAHiddenType.md) too.
- **Keep the warning and describe it in the documentation.** The constitution does not permit a trim warning from generated code. The failure at run time would stay.
- **Suppress the warning in the generated code.** A suppression removes the message only. The trimmer still does not keep the members.
- **Write the names of the members of the enumeration.** The generator would need the names of each version of the enumeration, and a rule for a value that has no name.

## Evidence

Tested on Windows x64 with .NET SDK 11.0.101 and the target framework net10.0. Each program had one publish with NativeAOT (`PublishAot`) and one with the IL trimmer (`PublishTrimmed`, self-contained). The results of the two were the same, except where a line says otherwise.

A prototype with the generator before the change. A module `Mod` and a composition root `App` have open registrations with the annotation `PublicParameterlessConstructor | PublicProperties`. Each service counts the public properties of `T` and creates an instance with `Activator.CreateInstance(typeof(T))`. Each type argument has two public properties, and no other code uses its members.

| Case | Trim warning | Result after trimming |
| --- | --- | --- |
| An open registration of `App`, closed by `App` | None | Correct |
| An open registration of `Mod` that `Mod` closes with its internal type | None | Correct |
| A public open implementation type of `Mod`, closed by `App` with its own type | `IL2091` in the generic entry of `Mod` | Correct. `App` also writes the closed type in its own code. |
| An internal open implementation type of `Mod`, closed by `App` with its own type | `IL2091` in the generic entries of `Mod` | `MissingMethodException` |
| An open registration of `App`, closed through an accept entry with an internal type of `Mod` | `IL2091` in the generic methods of `App` | 0 properties, and no exception. The constructor exists, because the visitor interface has `new()`. |

- Without trimming, each case is correct.
- With the annotation `PublicParameterlessConstructor` only, the last case has no warning.

The same prototype with the generator after the change:

- The two publishes report no trim warning, and each case is correct.
- The last case reports `SGIOC405` with the full annotation. With `PublicParameterlessConstructor` only, it has no error and creates the instance.

The prototype has three more cases for the types of the dependencies, with the generator after the change:

- An open registration of `Mod` without an annotation depends on an internal annotated type of its type parameter, directly and in `Lazy<T>`. `App` closes it with its own type.
- An open registration of `App` takes `Lazy<T>` of its type parameter. `App` closes it through an accept entry with an internal service of `Mod` that has no public constructor without parameters.
- An open registration of `Mod` takes `Lazy<T>` of its type parameter. `App` closes it with its own service.

Each case is correct with NativeAOT and with the IL trimmer. The NativeAOT publish reports no trim warning. The IL trimmer reports no trim warning in generated code. It reports `IL2091` in the classes of the prototype that keep `Lazy<T>` or the annotated type in a field. Thus the IL trimmer asks the developer for an annotation where the trim analyzer and the native compiler do not.

`Lazy<T>` with a factory:

- The source of `Lazy<T>` (dotnet/runtime, branch `release/10.0`, `System.Private.CoreLib/src/System/Lazy.cs`): the three constructors with a `Func<T>` set a state for a factory (`NoneViaFactory`, `PublicationOnlyViaFactory`, `ExecutionAndPublicationViaFactory`). `CreateValue` calls only the factory for these states, also when the factory throws. `Activator.CreateInstance<T>()` is only in the path of the states for a constructor. Only the constructors without a factory set those states.
- A hand-written program creates `new Lazy<T>(factory, mode)` in a generic method with the suppression, for each `LazyThreadSafetyMode`. `T` is a class without a constructor without parameters, a class with one that counts its calls, and a value type. Each value is correct, the counter stays 0, and a factory that throws gives its exception. NativeAOT does not keep the constructor without parameters, and the result is the same.
- The suppression removes the warning of the trim analyzer, of the native compiler and of the IL trimmer. The same code without it gets `IL2091` from each of them.
- The control: `new Lazy<T>(mode).Value` for the class without the constructor throws `MissingMemberException`.

Where a tool reports `IL2091` for an annotated generic type `G<T>` when `T` is a type parameter without an annotation (hand-written program, each line is one place):

| Place | Trim analyzer | Native compiler | IL trimmer |
| --- | --- | --- | --- |
| Base class or interface of a class | Yes | Yes, when the program uses the class | Yes |
| Type of a constructor parameter or of a method parameter of a class | No | No | No |
| Type of a field or of an automatic property of a class | No | No | Yes |
| `typeof(G<T>)`, `new G<T>[n]`, `new Func<G<T>>(...)` | No | Yes | Yes |
| `typeof(IEnumerable<G<T>>)` | No | No | Yes |
| `new Lazy<G<T>>(...)`, `new KeyValuePair<string, G<T>>(...)`, `new Dictionary<string, G<T>>()` | Yes | Yes | Yes |
| A cast to `G<T>`, a method parameter of the type `G<T>`, a call of a member of `G<T>` in a generic method | No | No | Yes |
| A call of an annotated generic method with `T` | Yes | Yes | Yes |

The rules of the trimmer, from a hand-written program with a generic class `NeedCtor<T>` (`PublicParameterlessConstructor`) and a generic class `NeedProps<T>` (`PublicProperties`). Each line is the result for a generic method that writes the type:

- `NeedCtor<T>` with `where T : new()`, `struct` or `unmanaged`: no warning.
- `NeedCtor<T>` with `where T : class` or `where T : Enum`: `IL2091`.
- `NeedProps<T>` with `where T : new()` or `struct`: `IL2091`.
- `NeedProps<List<T>>` and `NeedProps<T[]>`: no warning, and reflection finds the properties.
- `NeedProps<T?>` with `where T : struct`: `IL2091`.
- `NeedCtor<T?>` with `where T : struct`: the trim analyzer reports `IL2091`, and the native compiler does not.
- A type parameter with `[DynamicallyAccessedMembers((DynamicallyAccessedMemberTypes)513)]` satisfies `NeedProps<T>`: the number is a valid form of the value.

The generator, with .NET SDK 11.0.101, net10.0 and net11.0:

- The tests of the generator cover the annotation on four declarations (`ModuleGenericEntryTests`). The declarations are an implementation type, a generic decorator, an internal implementation type with generic type entries, and a generic factory method. They cover the value in the module info (`ModuleInfoWriterTests`, `ModuleInfoReaderTests`).
- The tests of the generator cover the annotation from the types of the dependencies (`ModuleGenericEntryTests`). The cases are a constructor parameter in a wrapper, an injected member with `Nullable<T>`, a generic decorator, and the second of two type parameters. More cases are a parameter and the return type of a generic factory method, and a nested type of an annotated generic type. They cover `Lazy<T>`, an array and `List<T>` of the type parameter, which give none.
- The tests of the generator cover each row of the rule for an accept entry (`UnwritableClosingTests`). The annotation is on an open registration of the composition root, and on one of a second module. It is also on a generic decorator, and on a generic type around the hidden type.
- The AOT test project runs `AnnotatedTypeParameterTests` with JIT and with NativeAOT, for a container, a container with a fallback provider, and the service collection extension. The NativeAOT publish has no warnings.
  - The composition root closes an internal open implementation type of a module, its generic decorator and a generic factory method with its own types.
  - A second module closes the same open registration with its internal value type.
  - The composition root closes its own open registration through an accept entry, with the annotation `PublicParameterlessConstructor`, for an internal class and for an internal value type.
  - The composition root closes an open registration of a module that has no annotation and depends on an internal annotated type.
  - The composition root closes its own open registration that takes `Lazy<T>` through an accept entry, with an internal service that has no public constructor without parameters.
- The module of these tests does not build with the generator before the change: its project makes each trim warning an error, and the build reports `IL2091`.

Not tested:

- A module for `netstandard2.0` or `net48` with its own copy of the attribute.
- A module whose code cannot write the attribute type.
- The size cost of the rejected option with `All`.
- A publish of the AOT test project with the IL trimmer. Only the prototype has one.
- The shape with `Annotated<T?>` and a hidden value type in "Consequences". The fact about the two tools comes from the hand-written program.
