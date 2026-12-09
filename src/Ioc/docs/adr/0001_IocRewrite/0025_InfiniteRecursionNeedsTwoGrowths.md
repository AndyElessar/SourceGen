---
status: accepted
date: 2026-12-09
---

# An infinitely recursive generic needs two growths at one position

## Context and problem statement

The [analysis model](../../spec/Analysis.Model.spec.md#infinitely-recursive-generics) had this rule for a derived registration `(o, σ)`. The generator looked on its derivation chain for a derived registration `(o, σ₀)` of the same open registration. It reported `SGIOC306` when two conditions were true. `σ` had more nodes than `σ₀`. A type argument of `σ` contained a type argument of `σ₀` as a proper subtree. The rule did not compare positions, and one growth was sufficient.

This rule reported a chain that ends after one step:

```csharp
// Mapper<Order, List<Order>> → Mapper<List<Order>, List<Order>> → the same closed identity
public class Mapper<TSource, TDest>(Lazy<Mapper<TDest, TDest>> cloner);
```

## Decision outcome

- The generator compares the type arguments at the same position only.
- The type argument at one position must grow two times on the derivation chain: `σ₀` is inside `σ₁`, and `σ₁` is inside `σ`, each as a proper subtree.
- The message names `(o, σ₀)` and `(o, σ)`.
- The generator reports one time for each dependency site.
- A limit of 32 levels on the depth of a type argument is a second barrier. The generator reports `SGIOC306` there too. The rule has no proof that closing ends. With the limit, the closed types are a finite set.

### Consequences

- Good: a chain that grows one time and then repeats a closed identity is not an error.
- Good: closing always ends, and a type with `n` growing dependencies gives `n` reports.
- Bad: the generator produces one more derived registration on each chain before it reports.
- Bad: a dependency on a type whose type arguments are deeper than 32 levels is an error, also when it is finite. Such a type does not occur in practice.
- Bad: a chain that grows two times and then stops is still reported. A rule that looks at a fixed number of steps cannot decide all cases.

## Rejected options

- **Keep the rule.** It reports the example above, which is valid code.
- **A static analysis of the open registrations**, as in the previous design. Each type parameter is a node. A cycle with a nested link (`List<T>`) is an expanding cycle. The analysis can report without a demand and it has an argument that closing ends. But the argument is valid only while the model of the analysis is the same as the behavior of closing. Each feature that gives demands (decorators, generic factories, imported registrations) needs its own rules in the analysis. This was one of the most repaired parts of the previous design.
- **Compare the same position, with one growth.** `List<Order>` at the first position contains `Order` at the first position, so the example above is still reported.
- **Only a limit on the depth of the type arguments, without a rule.** The number of derived registrations grows exponentially with the depth before the limit stops it, and the message cannot name the cause.

## Evidence

The tests of the generator check the two examples, a type with two growing dependencies, and two open registrations that grow in turn (`GenericClosingTests`).

A search that takes only the nearest `(o, σ₁)` does not end for `X<A, B>(X<B, A> x, X<List<B>, A> y)` with a demand for `X<int, int>`. The nearest registration has `int` at the position, which is not on the path of the growth. Thus the generator examines each pair on the derivation chain. A test runs this input with a time limit.

Not tested: a proof that closing ends with the rule alone. The limit on the depth does not need this proof.
