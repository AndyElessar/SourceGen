---
status: accepted
date: 2026-12-10
---

# Suppression comes before the check of infinite recursion

## Context and problem statement

The [procedure of closing](../../spec/Analysis.Model.spec.md#procedure) decides in a sequence what to do with a derived registration. The check of infinite recursion came before suppression. A derived registration that a concrete registration suppresses was thus reported with `SGIOC306`, and it became an error node. But the generator does not produce a suppressed derived registration: the concrete registration provides the type.

## Decision outcome

- Suppression comes first. The generator does not check a suppressed derived registration for infinite recursion.
- The dependencies of the concrete registration are in the worklist from the start. A derivation chain from them has no origin before the concrete registration, so it starts again.

### Consequences

- Good: the generator reports no error for a registration that it does not produce.
- Bad: a concrete registration does not end a recursion. It has the same constructor as the open registration, so its dependency grows two times again, and the generator reports `SGIOC306` there. The report is two steps deeper.

## Rejected options

- **Keep the sequence.** The generator then reports a derived registration that a concrete registration replaces, and it reports the chain from the concrete registration too.

## Evidence

The tests of the generator check a concrete registration at the type that the check reported before (`GenericClosingTests`). The generator reports one `SGIOC306`, for the chain from the concrete registration.
