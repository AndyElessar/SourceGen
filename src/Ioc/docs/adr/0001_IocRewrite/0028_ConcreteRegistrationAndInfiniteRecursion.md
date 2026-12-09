---
status: accepted
date: 2026-12-10
---

# A concrete registration and the check of infinite recursion

## Context and problem statement

The [procedure of closing](../../spec/Analysis.Model.spec.md#procedure) decides in a sequence what to do with a derived registration. Two problems came from the relation between a concrete registration and the check of infinite recursion.

First, the check came before suppression. A derived registration that a concrete registration suppresses was thus reported with `SGIOC306`, and it became an error node. But the generator does not produce a suppressed derived registration: the concrete registration provides the type.

Second, the user had no way to correct `SGIOC306` for a chain that is finite at run time:

```csharp
// The next node is created only when the Lazy is read. But the generator must list each closed type
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(INode<>)])]
public class Node<T>(Lazy<INode<List<T>>> next) : INode<T>;
```

MS.DI closes an open generic at run time, so it has no such limit.

## Decision outcome

- Suppression comes first. The generator does not check a suppressed derived registration for infinite recursion.
- A concrete registration of the same closed implementation type does not end a chain. It has the same constructor as the open registration, so its dependency grows two times again. The chain is infinite at run time too, and `SGIOC306` is correct.
- A concrete registration with a different construction ends a chain: a factory, an instance, or the implementation type of another class. The user adds no new setting.
- The rule belongs to the open registration. Infinite recursion applies to a chain. Each open registration that has a derived registration on the recursive part of that chain is then infinitely recursive in the view. When the generator finds one, it closes the view again from the start.
- For an infinitely recursive open registration, a concrete registration wins. A concrete registration can provide the service type that a demand asks for, with the same key. The generator then produces no derived registration for that demand.
- All other demands close the open registration as usual. A chain from them ends at a concrete registration of a deeper level, or the generator reports `SGIOC306`.
- The generator filters a container view by its `IncludeTags` before it closes the view. A concrete registration with tags counts in the assembly view, and in a container view that includes the tag.
- The message of `SGIOC306` names the service type for which the user can register a factory or an instance.

### Consequences

- Good: the generator reports no error for a registration that it does not produce.
- Good: the rule starts only when the generator is about to report `SGIOC306`. A program that compiled before gives the same output.
- Good: for an infinitely recursive open registration, the rule looks at each demand alone. Another dependency site, a resolve call, or a partial accessor that asks for the end of the chain takes the concrete registration.
- Good: the user can put the concrete registration at each level of the chain. The chain ends at the first level that has one.
- Good: a demand for a service type that no concrete registration provides is not lost. The generator closes it as usual, and the chain from it gives the error.
- Bad: closing runs again when it finds an infinitely recursive open registration. This occurs only in a view that has infinite recursion. The number of runs is not more than the number of open registrations plus one.
- Bad: an infinitely recursive open registration has this rule for each of its closed forms. A collection of a service type that a concrete registration provides then has only the concrete registrations. For other open registrations, the concrete registration and the derived registration are both in the collection.
- Bad: with a concrete registration that has tags, the dependency has no registration in the service collection extension when the tag is not selected. MS.DI then throws when it resolves the dependency. Other dependencies on a registration with tags have the same result.
- Bad: the set of infinitely recursive open registrations comes from the chains that the generator finds. A cycle can have two parallel paths through different open registrations. The sequence of the dependencies then decides which of them are in the set. The output is still the same for each build of the same source.
- Bad: a demand for a service type that no concrete registration provides can produce the closed type of a level that has an end. The derived registration is then a second candidate of the collection at that level.
- Bad: each start of a chain needs its own end. `Node<int>` and `Node<string>` give two chains.

## Rejected options

- **Keep the sequence of the check and suppression.** The generator then reports a derived registration that a concrete registration replaces, and it reports the chain from the concrete registration too.
- **End the chain only at the derived registration that the generator is about to report, as a decision of that one chain.** Another demand that asks for the same closed type does not come from the chain: a second dependency site, a resolve call, a partial accessor. It starts a new chain, the generator produces the derived registration for it, and the error comes back two levels deeper. The first use of the concrete registration from another place breaks the build again.
- **Mark one closed identity as the end: the nearest derived registration on the chain that has a concrete registration.** The view then produces that closed identity for no demand. Two problems came from this. A demand of `IocDiscoverAttribute` or of a resolve call for another service type of that identity gave no output and no diagnostic. The chain is also a result of the sequence of the demands. Thus the names of classes that have no relation to the chain changed the level of the end.
- **Let a concrete registration win for each open registration, before the generator knows that a chain is infinite.** This changes the output of a program that compiles today, in which a concrete registration and a derived registration are both candidates of a collection.
- **A new setting that excludes type arguments from an open registration.** A factory or an instance states the same thing, and the setting would exist only for this rare case.

## Evidence

The tests of the generator check these cases (`GenericClosingTests`):

- A concrete registration of the same closed type at the level that the check reported before: the generator reports one `SGIOC306`, for the chain from the concrete registration.
- A factory, an instance, and the implementation type of another class at the level that the generator is about to report: no diagnostic. The derived registration of that level is not in either output.
- A factory at an earlier level: the chain ends there.
- A second dependency site and a partial accessor that ask for the end of the chain: no diagnostic.
- A demand for a second service type of that level, from a dependency site and from `IocDiscoverAttribute`, without a concrete registration: `SGIOC306`.
- A concrete registration with another key: `SGIOC306`. A chain with a key and a factory with the same key: no diagnostic.
- A factory with a tag: no diagnostic in the assembly view and in a container that includes the tag. A container that does not include the tag reports `SGIOC306`.
- Factories at two levels and a second open registration that enters the chain at the middle. The output is the same when the names of two classes change places.
- Two chains of one open registration, an `ExplicitOnly` container, and a concrete registration for another closed form of the open registration.
- A dictionary and a collection of `KeyValuePair` that ask for all keyed registrations. A factory with the key of the open registration ends the chain. A factory with another key does not.
- A dependency on a closed form that is deeper than the limit on the depth, with and without a concrete registration.
- A cycle with two parallel paths through two open registrations: only the one on the path of the first parameter is infinitely recursive.

The NativeAOT tests run a chain that ends at a factory, in the container and in the service collection extension.
