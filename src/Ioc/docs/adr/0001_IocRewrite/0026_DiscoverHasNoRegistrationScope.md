---
status: accepted
date: 2026-12-10
---

# `IocDiscoverAttribute` has no registration scope

## Context and problem statement

The [semantics specification](../../spec/Semantics.spec.md#registration-scope) put `IocDiscoverAttribute` in the same row as the registration attributes that go on the assembly or on a class. An attribute on an `ExplicitOnly` container class belonged to that container only. An attribute on the assembly did not reach an `ExplicitOnly` container.

A resolve call had a different rule. It belongs to the whole assembly, and it also has an effect on an `ExplicitOnly` container.

Both are demands. A demand states that a type must be resolvable. It adds no instance definition to a view. Thus the isolation of an `ExplicitOnly` container, which is about registrations and imports, gives no reason to limit a demand.

## Decision outcome

- `IocDiscoverAttribute` is a demand and not a registration. It has no registration scope.
- On each target that it can have (the assembly, a module class, a container class with or without `ExplicitOnly`), it is a demand of the whole assembly. Each view has it, the same as a resolve call.
- A view generates only for the registrations that it has. It ignores a demand that has no matching registration in it.
- `SGIOC025` does not change: on a class that is neither a module nor a container, the attribute is an error.

### Consequences

- Good: the two sources of demands that are not dependency sites have one rule.
- Good: a demand on the assembly reaches an `ExplicitOnly` container. Before, the user had to repeat the attribute on each such container.
- Bad: the user cannot limit a demand to one `ExplicitOnly` container. Another view that has a matching open registration also generates the closed type. The cost is code that no one uses.

## Rejected options

- **`IocDiscoverAttribute` follows the registration scope of its target.** It treats a demand as a registration. It also gives two rules for the two sources of demands, and a resolve call cannot follow a registration scope because it has no target.

## Evidence

The tests of the generator check an attribute on the assembly and an attribute on an `ExplicitOnly` container class. Two `ExplicitOnly` containers that have a matching open registration close both demands. A normal container without the registration generates nothing for them (`DiscoverTests`).
