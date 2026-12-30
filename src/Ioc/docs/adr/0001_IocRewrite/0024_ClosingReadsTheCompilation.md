---
status: accepted
date: 2026-12-08
---

# Closing reads the compilation for the check of generic constraints

## Context and problem statement

[ADR 0003](0003_GenericsAndConstraints.md) decided that the generator checks generic constraints with its own rule table, and that `Compilation.ClassifyConversion` decides type constraints.

The [analysis model](../../spec/Analysis.Model.spec.md#incremental-pipeline) said that only value models flow through the stages of the pipeline, and that they contain no `Compilation`. Closing is one of these stages. It gets the type arguments only when it runs: a demand gives them, and a derived registration can give new demands. Thus the generator cannot check the constraints when it reads the declarations.

The two rules do not agree. The check needs the symbols at a stage that has only value models.

## Decision outcome

- Closing reads the compilation only when an open registration of the assembly has a constraint that a type argument can fail: `class`, `struct`, `unmanaged`, `new()`, or a type constraint.
- Closing also reads the compilation when a module of the view gives an accept entry. The composition root then checks the constraints of each generic type that has the hidden type in a type argument (see [ADR IocRewrite/0039](0039_AcceptEntryForAHiddenType.md)).
- With the compilation, closing finds the symbol of each type reference again, from the assembly name and the full metadata name. Then it uses the rule table of ADR 0003.
- No symbol leaves the closing step. Its output is the same value model as before.
- When closing cannot find a symbol, the constraint fits. The compiler then reports the problem in the generated code.

### Consequences

- Good: an assembly without constrained open registrations has the same incremental behavior as before. Most assemblies are in this group.
- Good: the check uses the compiler, so it agrees with the tested matrix of ADR 0003.
- Bad: in an assembly with a constrained open registration, closing runs again for each change of the compilation. The stages after closing stay cached when its output does not change.
- Bad: without the compilation, the generator does not check that a ref struct needs `allows ref struct`. The generated code then gives a compile error. A ref struct as the type argument of a service is rare.

## Rejected options

- **Closing always reads the compilation.** The step is simpler, but closing runs again for each edit in each assembly, also when no open registration has a constraint.
- **A check on value models only.** The generator would collect a summary of each type argument (base types, interfaces, variance, constructors) and decide conversions itself. This repeats `ClassifyConversion`. The new implementation needs a new test of the matrix of ADR 0003. A type argument that closing builds from other type arguments has no summary.
- **Check the constraints when the generator reads the declarations.** The type arguments are not known at that time.

## Evidence

The tests of the generator check the rule table for each kind of constraint, and that an edit in another file does not run the analysis again (`GenericClosingTests`).

Not tested: the cost of closing for each change of the compilation in a large assembly.
