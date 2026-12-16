---
status: accepted
date: 2026-12-17
---

# Warnings when discovery gives nothing

## Context and problem statement

An open registration gives code only for the closed types that closing finds from the demands (see [IocRewrite/0026](0026_DiscoverHasNoRegistrationScope.md) and [IocRewrite/0027](0027_ResolveCallWithATypeThatCannotBeNamed.md)). A resolve call whose type contains a type parameter is not a demand. A typical example is a library that calls `GetServices<IPipelineBehavior<TRequest, TResponse>>()` with its own type parameters. Then no output of the assembly has a closed type of the open registration. At run time, the container returns an empty collection, and the service collection extension has no registration for it. The generator reported nothing, so the user did not know that an `IocDiscoverAttribute` was necessary.

## Decision outcome

- The generator reports `SGIOC506` (Warning) for an open registration of the assembly when no demand matches it in any output view that contains it. An output view is the view of a container, or the assembly view of the service collection extension. The message tells the user to add `IocDiscoverAttribute`.
- A configuration error or an import problem removes the output view. The generator does not build the view, or the view does not have the definitions and the demands of a module. An output that an Error of the dependency graph stops keeps its output view. Thus the warning does not depend on the other errors.
- A demand matches when its key fits, its type matches a service type pattern, and the type arguments fit the generic constraints. The match counts also when closing does not produce the derived registration after it, for example because a concrete registration suppresses it.
- The generator checks all output views together. It reports the warning at each registration attribute that declares the open registration. Each attribute gets the warning one time.
- The generator does not report it in an assembly that has a module class, or in an assembly without an output view.

### Consequences

- Good: an open registration that gives nothing has a diagnostic at its attribute, with the fix in the message.
- Good: the user can disable the warning for one registration with `#pragma`, or for the assembly with `.editorconfig`.
- Bad: an open registration that the user keeps for later use gets a warning until a demand matches it.

## Rejected options

- **Report nothing.** The empty result shows only at run time, and nothing points to the open registration.
- **Report an Error.** An open registration without a demand is not always wrong. The user can accept the empty result. An Error would also stop the output.
- **Report it for each view.** A container with `IncludeTags` can leave out a demand that another output has. The open registration is useful when one output closes it. A diagnostic for each view would also repeat one message.
- **Count only the outputs that the generator generates.** An Error of the dependency graph stops an output. Then the warning would come and go with the other errors.
- **Report it one time at the first registration attribute.** The other attributes of the same open registration would get no diagnostic, and `#pragma` on them would have no effect.
- **Report it in a module.** An importer closes the open registrations of a module with its own demands. The module does not know them.
- **Count a match whose generic constraints do not fit.** Such a match gives no derived registration. When all matches are of this kind, the open registration gives nothing, and the user needs to know.

## Evidence

No tested fact is necessary for this decision. The unit tests `OpenRegistrationWithoutDemandTests` check the rules.
