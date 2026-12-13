---
status: accepted
date: 2026-12-11
---

# The generator decides the mapping of a decorator for each closed definition

## Context and problem statement

A decorator applies to a service type when it has an inner parameter of that type. The generator decided this mapping one time for each instance definition, before closing. For an open registration it compared the type of each parameter with the service type pattern, and the type parameters of the registration were constants.

Thus a closed decorator on an open registration was an error:

```csharp
// SGIOC012: IRepo<int> is not equal to the pattern IRepo<T>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IRepo<>)], Decorators = [typeof(IntAudit)])]
public class Repo<T> : IRepo<T>;

public class IntAudit(IRepo<int> inner) : IRepo<int>;
```

The user wants this registration to be legal. `IntAudit` then decorates `Repo<int>` and no other closed type.

## Decision outcome

- The generator decides the mapping for each closed definition: for a concrete registration, and for a derived registration when closing produces it. It matches the closed service type against the type of each parameter of the decorator. The match also gives the type arguments of an open generic decorator.
- The checks stay at the definition level, so a diagnostic does not depend on which closed types the assembly asks for. They compare in both directions: a parameter can be a service type pattern when one substitution of the type parameters of both sides makes the two types equal.
  - `SGIOC012`: no parameter can be a service type pattern.
  - `SGIOC013`: two parameters can be the same closed service type.
  - `SGIOC014`: a type parameter of the decorator does not occur in a parameter that can be the inner parameter.
- A parameter whose type is a type parameter of the decorator itself (`T value` in `Configured<T>(IRepo<T> inner, T value)`) is never the inner parameter. Such a type can be each service type. Without this rule, the check for two parameters reports `SGIOC013` for each decorator that depends on its own type argument.
- A decorator that applies to no service type of one derived registration is not an error.
- An open generic decorator on a definition with two service types can get two sets of type arguments. Each set gives one closed decorator type.
- In the module info, each element of `chains` is a parameter that can be the inner parameter of a service type. The property `arguments` does not exist. The composition root matches the closed service type against the type of that parameter.

### Consequences

- Good: a decorator for one closed type can sit on an open registration, next to open generic decorators.
- Good: a concrete registration and a derived registration use the same mapping code.
- Bad: the composition root must match types for the decorators of an imported module. Before, it only substituted type arguments.
- Bad: `Any<T>(T inner)` cannot be a decorator. It cannot implement `T`, so it has no real use.
- Bad: `SGIOC013` is stricter for an open registration. `Both<Q>(IRepo<Q> first, IRepo<int> second)` is an error, also when the assembly never asks for `IRepo<int>`.

## Rejected options

- **Decide the mapping one time before closing, with the type parameters of the registration as constants.** This was the earlier decision. The composition root needs no matching. But a closed decorator on an open registration is `SGIOC012`. To decorate one closed type, the user must write an open generic decorator with a constraint, or a concrete registration.
- **Report `SGIOC012` and `SGIOC013` for each closed definition.** The diagnostics then depend on the demands of the assembly. A new dependency in an unrelated class can cause an error on a registration that did not change.
- **Keep `arguments` in the module info and add a condition on the type parameters of the instance definition.** A match of `IRepo<List<Q>>` against `IRepo<T>` binds `T` to a type that contains `Q`. The type parameters of the instance definition then cannot express the type arguments of the decorator, so the composition root must match in this case too.

## Evidence

Tested with the unit tests of the generator (`OpenGenericDecoratorTests`) and the NativeAOT tests (`DecoratorTests`, `ServiceCollectionExtensionTests`), on .NET SDK 11 with the targets net10.0 and net11.0:

- An open registration with an open generic decorator, an open generic decorator with a `struct` constraint, and a closed decorator. The chain of `IStage<int>` has the three decorators. The chain of `IStage<string>` has only the open generic decorator without the constraint. Both outputs agree.
- An open generic decorator on a concrete registration with the service types `IRepo<int>` and `IRepo<string>` gives two closed decorator types.
- A dependency of an open generic decorator that grows without end gets `SGIOC306` at the parameter of the decorator.
- `Configured<T>(IRepo<T> inner, T value)` on a registration of `IRepo<Settings>` gives `Configured<Settings>` in both outputs, without `SGIOC013`. Before the rule for a parameter of a type parameter, the generator reported `SGIOC013` for it.

Tested with the unit tests of the generator (`ModuleGenericDecoratorTests`, `ImportedGenericDecoratorTests`) for the module info and the importer, on the same SDK and targets:

- The module writes a generic decorator as the unbound generic with its type parameters. Each element of `chains` is a parameter that can be the inner parameter of a service type pattern. One pattern can have two elements.
- The composition root maps the decorators of an imported concrete registration when it imports it, and those of an imported open registration when it closes it. It matches the closed service types against the `inner` dependencies of `chains`, and it calls the generic decorator entries with the type arguments. The container and the service collection extension give the same chains.
- The composition root checks the constraint of an internal decorator with the module info, and the constraint of a public decorator with its symbol.
- A type argument can be an internal type of the composition root. The type entries of a dependency of a generic decorator get the same type arguments.
- When the mapping gives a type argument that the composition root cannot write, the composition root reports `SGIOC405` for the decorator.

Not tested: the generated code of the composition root at run time under NativeAOT. [ADR IocRewrite/0002](0002_CrossAssemblyComposition.md) tested a generic decorator across assemblies with a prototype that had `arguments` in the JSON.
