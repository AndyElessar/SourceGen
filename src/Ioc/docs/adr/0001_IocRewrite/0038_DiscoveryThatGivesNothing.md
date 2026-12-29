---
status: accepted
date: 2026-12-30
---

# Warnings when discovery gives nothing

## Context and problem statement

An open registration gives code only for the closed types that closing finds from the demands (see [IocRewrite/0026](0026_DiscoverHasNoRegistrationScope.md) and [IocRewrite/0027](0027_ResolveCallWithATypeThatCannotBeNamed.md)). A resolve call whose type contains a type parameter is not a demand. A typical example is a library that calls `GetServices<IPipelineBehavior<TRequest, TResponse>>()` with its own type parameters. Then no output of the assembly has a closed type of the open registration. At run time, the container returns an empty collection, and the service collection extension has no registration for it. The generator reported nothing, so the user did not know that an `IocDiscoverAttribute` was necessary.

A resolve call that is a demand can also give nothing. A view ignores the call when it cannot generate the requested type, also when a registration matches. Examples are an invalid combination of wrapper types, a dictionary with a duplicate key, and a `Func<A..., T>` whose `T` is not Transient. A dependency site gets an Error in these cases. The generator does not know which provider a resolve call targets, so it did not report an error for the call. It reported nothing at all, and the call got no service at run time.

An `IocDiscoverAttribute` can give nothing too. A view ignores a demand that it cannot generate. For the attribute, a container reported only two errors of a dependency site. One is a dictionary with a duplicate key. The other is a `Func<A..., T>` that cannot resolve another parameter of `T`.

A wrong type, a wrong key, or a registration that the user removed gave no diagnostic. The attribute then stayed in the code and had no effect.

## Decision outcome

- The generator reports `SGIOC506` (Warning) for an open registration of the assembly when no demand matches it in any output view that contains it. An output view is the view of a container, or the assembly view of the service collection extension. The message tells the user to add `IocDiscoverAttribute`.
- A configuration error or an import problem removes the output view. The generator does not build the view, or the view does not have the definitions and the demands of a module. An output that an Error of the dependency graph stops keeps its output view. Thus the warning does not depend on the other errors.
- A demand matches when its key fits, its type matches a service type pattern, and the type arguments fit the generic constraints. The match counts also when closing does not produce the derived registration after it, for example because a concrete registration suppresses it.
- The generator checks all output views together. It reports the warning at each registration attribute that declares the open registration. Each attribute gets the warning one time.
- The generator does not report it in an assembly that has a module class, or in an assembly without an output view.
- The generator reports `SGIOC507` (Warning) for a resolve call that no output generates. At least one output view has a candidate for the call, and no output view with a candidate generates the requested type. The rule is general. It covers each case in which a view has a candidate and does not generate the type. A documented difference that leaves out the requested type counts too, for example `Task<T>` alone in the service collection extension.
- The message of `SGIOC507` gives the reason of the first output view with a candidate. The service collection extension comes first. The containers follow in the ordinal order of their full names.
- `SGIOC507` uses the same output views as `SGIOC506`. The generator does not report it in an assembly that has a module class, because the call can target the provider of an importer. The generator reports it one time for each resolve call, at the requested type.
- The generator reports `SGIOC508` (Warning) for an `IocDiscoverAttribute` of the assembly when no output view generates its type. The rule uses the result and not the candidates. An output view generates the type when a request for it gets a result that the output supplies. An empty collection is a result.
- `SGIOC508` covers an attribute without a candidate, and an attribute with a candidate that no output generates. The message gives the reason of the first output view, in the sequence of `SGIOC507`.
- A service type without a candidate gets `SGIOC508` also when a container has a fallback provider, and in the service collection extension. The attribute changes nothing there.
- When the key of the attribute can be equal to the key of a registration only at run time, the reason says so. `SGIOC505` does the same for a dependency site.
- `SGIOC508` uses the same output views as `SGIOC506`. The generator does not report it in an assembly that has a module class, or for a demand of an imported module. It does not report it when a container reports an Error for the demand of the attribute. The generator reports it one time for each attribute, at the type argument.
- `SGIOC506` and `SGIOC508` can occur together. An example is an attribute whose type does not fit the generic constraints of an open registration. When that open registration has no other demand, it gets `SGIOC506`. Each diagnostic has its own location.

### Consequences

- Good: an open registration that gives nothing has a diagnostic at its attribute, with the fix in the message.
- Good: the user can disable the warning for one registration with `#pragma`, or for the assembly with `.editorconfig`.
- Good: a resolve call that gives no service because of a wrong type or a wrong registration has a diagnostic.
- Bad: `SGIOC507` can report a call that targets another provider, for example a provider that the user builds without the generated code. The user then disables the warning for that call.
- Bad: an open registration that the user keeps for later use gets a warning until a demand matches it.
- Good: an `IocDiscoverAttribute` that gives nothing has a diagnostic at its type, with the reason.
- Good: a dictionary with a duplicate key in an assembly that has only the service collection extension has a diagnostic at compile time. Before, the user saw the problem only when the method threw.
- Bad: an attribute for a service that only the fallback provider or the user supplies gets `SGIOC508`, although the request works at run time. The user removes the attribute.
- Bad: an attribute for a collection with a wrong element type gets no warning, because the outputs generate an empty collection.
- Bad: an attribute that closes an open registration gets `SGIOC508` when its own type is not a result. An example is `Task<T>` alone in an assembly that has only the service collection extension. The user changes the type of the attribute, for example to `IEnumerable<Task<T>>`.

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
- **Decide `SGIOC508` by the candidates.** A view without a candidate still generates some types. A container with a fallback provider generates `Lazy<T>`, and the wrapper resolves `T` from the fallback provider. The service collection extension registers `IReadOnlyList<T>` with the services that the user registers. A container generates a wrapper of a built-in service. A rule by candidates reports these attributes, or it needs an exception for each case.
- **Report an Error for the attribute.** The attribute is a demand of the complete assembly. A view without a registration for it is usual, and only the complete set of output views shows a problem. An Error would also need an output to stop, and no output is wrong.
- **Extend `SGIOC507` to the attribute.** The location and the correction are different, and the user can want to disable only one of them.
- **Do not report `SGIOC508` when a fallback provider or the user can supply the service.** The outputs generate nothing for the attribute, and the request has the same result without it.
- **Count an empty collection as nothing.** An empty collection is a correct result, for example when no plugin has a registration. The attribute also has an effect: without it, a request for `IReadOnlyList<T>` gets no result.
- **Report only one of `SGIOC506` and `SGIOC508`.** The two locations and the two corrections are different. A rule that removes one of them needs a check across the two diagnostics.
- **Give the general reason for a key that can be equal only at run time.** The user sees a registration with a key that looks the same. The message "no registration provides" would then not help.

## Evidence

No tested fact is necessary for this decision. The unit tests `OpenRegistrationWithoutDemandTests`, `ResolveCallWithoutOutputTests`, and `DiscoverWithoutOutputTests` check the rules.
