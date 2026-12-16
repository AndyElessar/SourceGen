---
status: accepted
date: 2026-12-17
---

# Warnings when discovery gives nothing

## Context and problem statement

An open registration gives code only for the closed types that closing finds from the demands (see [IocRewrite/0026](0026_DiscoverHasNoRegistrationScope.md) and [IocRewrite/0027](0027_ResolveCallWithATypeThatCannotBeNamed.md)). A resolve call whose type contains a type parameter is not a demand. A typical example is a library that calls `GetServices<IPipelineBehavior<TRequest, TResponse>>()` with its own type parameters. Then no output of the assembly has a closed type of the open registration. At run time, the container returns an empty collection, and the service collection extension has no registration for it. The generator reported nothing, so the user did not know that an `IocDiscoverAttribute` was necessary.

A resolve call that is a demand can also give nothing. A view ignores the call when it cannot generate the requested type, also when a registration matches. Examples are an invalid combination of wrapper types, a dictionary with a duplicate key, and a `Func<A..., T>` whose `T` is not Transient. A dependency site gets an Error in these cases. The generator does not know which provider a resolve call targets, so it did not report an error for the call. It reported nothing at all, and the call got no service at run time.

## Decision outcome

- The generator reports `SGIOC506` (Warning) for an open registration of the assembly when no demand matches it in any output view that contains it. An output view is the view of a container, or the assembly view of the service collection extension. The message tells the user to add `IocDiscoverAttribute`.
- A configuration error or an import problem removes the output view. The generator does not build the view, or the view does not have the definitions and the demands of a module. An output that an Error of the dependency graph stops keeps its output view. Thus the warning does not depend on the other errors.
- A demand matches when its key fits, its type matches a service type pattern, and the type arguments fit the generic constraints. The match counts also when closing does not produce the derived registration after it, for example because a concrete registration suppresses it.
- The generator checks all output views together. It reports the warning at each registration attribute that declares the open registration. Each attribute gets the warning one time.
- The generator does not report it in an assembly that has a module class, or in an assembly without an output view.
- The generator reports `SGIOC507` (Warning) for a resolve call that no output generates. At least one output view has a candidate for the call, and no output view with a candidate generates the requested type. The rule is general. It covers each case in which a view has a candidate and does not generate the type. A documented difference that leaves out the requested type counts too, for example `Task<T>` alone in the service collection extension.
- The message of `SGIOC507` gives the reason of the first output view with a candidate. The service collection extension comes first. The containers follow in the ordinal order of their full names.
- `SGIOC507` uses the same output views as `SGIOC506`. The generator does not report it in an assembly that has a module class, because the call can target the provider of an importer. The generator reports it one time for each resolve call, at the requested type.

### Consequences

- Good: an open registration that gives nothing has a diagnostic at its attribute, with the fix in the message.
- Good: the user can disable the warning for one registration with `#pragma`, or for the assembly with `.editorconfig`.
- Good: a resolve call that gives no service because of a wrong type or a wrong registration has a diagnostic.
- Bad: `SGIOC507` can report a call that targets another provider, for example a provider that the user builds without the generated code. The user then disables the warning for that call.
- Bad: an open registration that the user keeps for later use gets a warning until a demand matches it.

## Rejected options

- **Report nothing.** The empty result shows only at run time, and nothing points to the open registration.
- **Report an Error.** An open registration without a demand is not always wrong. The user can accept the empty result. An Error would also stop the output.
- **Report it for each view.** A container with `IncludeTags` can leave out a demand that another output has. The open registration is useful when one output closes it. A diagnostic for each view would also repeat one message.
- **Count only the outputs that the generator generates.** An Error of the dependency graph stops an output. Then the warning would come and go with the other errors.
- **Report it one time at the first registration attribute.** The other attributes of the same open registration would get no diagnostic, and `#pragma` on them would have no effect.
- **Report it in a module.** An importer closes the open registrations of a module with its own demands. The module does not know them.
- **Report the error of a dependency site for a resolve call.** The call can target a provider that the generator does not see. An Error would stop an output that has no problem.
- **Report `SGIOC507` only for four cases.** Two of them are an invalid combination of wrapper types and a dictionary with a duplicate key. The other two are a `Func<A..., T>` that cannot resolve another parameter, and a type that the generated code cannot name. A `Func<A..., T>` with an invalid mapping, a wrapper of an ambiguous service, and a synchronous wrapper of an asynchronous service give nothing in the same way. A general rule leaves no silent case.
- **Do not count a documented difference.** The call then gets no service in the same way, also when the difference is on purpose. The warning tells the user to resolve it in another way.
- **Report `SGIOC507` in a module.** An importer adds its own registrations, and the call can target its provider.
- **Count a match whose generic constraints do not fit.** Such a match gives no derived registration. When all matches are of this kind, the open registration gives nothing, and the user needs to know.

## Evidence

No tested fact is necessary for this decision. The unit tests `OpenRegistrationWithoutDemandTests` and `ResolveCallWithoutOutputTests` check the rules.
