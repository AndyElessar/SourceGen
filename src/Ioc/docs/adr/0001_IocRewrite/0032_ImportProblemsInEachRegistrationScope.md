---
status: accepted
date: 2026-12-13
---

# Import problems in each registration scope

## Context and problem statement

The [semantics specification](../../spec/Semantics.spec.md#registration-scope) did not allow an `ExplicitOnly` container to import the module of its own assembly (`SGIOC104`). It had no rule for an import with assembly scope that names the module of its own assembly, for example `[assembly: IocImportModule(typeof(MyModule))]` in the assembly of `MyModule`.

The generator cannot read such an import. The carrier type of the module is an output of the same run of the generator, and the generator does not see its own output. Without a rule, the importer reports `SGIOC201`. Its message says that the class is not a module or that its project has errors. Both are wrong.

The [diagnostic list](../../spec/Diagnostics.spec.md#import-problems) also said that the generator reports each import problem one time only. It did not say where. The assembly scope and an `ExplicitOnly` container can both import one module that the importer cannot read. Two attributes of one scope can also lead to it.

## Decision outcome

- No registration scope can import the module of its own assembly. The generator reports `SGIOC104` on the `IocImportModuleAttribute`. The assembly scope already has the definitions of that module. An `ExplicitOnly` container cannot see the registrations of the assembly scope.
- The outputs that depend on the import are not generated, the same as for the other import problems.
- The generator reports each import problem one time for each registration scope that it affects. It reports the problem on the first `IocImportModuleAttribute` of that scope whose import leads to the problem, by file path and then by position.

### Consequences

- Good: one rule for all registration scopes, and the message names the real cause.
- Good: each scope whose outputs are not generated has a diagnostic on one of its own attributes.
- Bad: one problem can give two diagnostics, one on the assembly scope and one on an `ExplicitOnly` container.

## Rejected options

- **Report `SGIOC203` (circular import).** An assembly with only a container and no module class would then get a message about a cycle of modules.
- **Ignore the import.** The definitions are already in the assembly view, so the result is the same. But the attribute has no effect, and to ignore a setting silently is against explicitness.
- **Report each import problem one time for the whole assembly.** The generator then does not generate the outputs of another scope, and no attribute of that scope shows the reason.

## Evidence

The tests of the generator check an import of the module of its own assembly on the assembly, on an ordinary container, and on an `ExplicitOnly` container. They also check one module that cannot be read and that two scopes import (`ModuleImportTests`).
