---
status: accepted
date: 2026-12-17
---

# `AnyKey` for a collection or a dictionary

## Context and problem statement

A dependency site can ask for a collection of `KeyValuePair<TKey, X>` or for a dictionary. Without a key or with `KeyedService.AnyKey`, such a site gets all keyed registrations whose key type is `TKey`. The two forms ask for the same content.

A request by `Type` at run time did not follow this rule. The lookup tables of the container had such a type only without a key. `GetKeyedService(type, KeyedService.AnyKey)` then threw `InvalidOperationException` with the message of a request for one service. `IsKeyedService(type, KeyedService.AnyKey)` was `false` for a dictionary and `true` for an `IEnumerable<KeyValuePair<TKey, X>>`, which is an `IEnumerable<T>`.

The service collection extension did not give the content for such a request either, and the result depended on the type:

- A dictionary and a collection type other than `IEnumerable<T>`, such as `IReadOnlyList<S>`, threw.
- `IEnumerable<KeyValuePair<TKey, X>>` was empty with dynamic code and threw under NativeAOT.
- `IEnumerable<Task<S>>` was empty. `SGIOC507` did not report a resolve call for it.

An empty collection hides the problem from the user.

## Decision outcome

### Container

In the container, a request by `Type` with `KeyedService.AnyKey` for such a type gets the same content as a request without a key. `IsKeyedService(type, KeyedService.AnyKey)` returns `true` for it.

- The rule applies to each collection of pairs and each dictionary whose demand has no key or `KeyedService.AnyKey`.
- A collection of pairs or a dictionary whose demand has a specified key does not change. It is in the table only with that key.
- The keyed lookup table gets one entry with `KeyedService.AnyKey` for each such type. A static set holds the types, so that `IsKeyedService` can tell them from the entries of one service, which throw.

### Service collection extension

MS.DI resolves one registration with `KeyedService.AnyKey` only when its type is an `IEnumerable<T>`. MS.DI collects the registrations of `T` for it. This does not give the content for two types, so the method registers them also with the key `KeyedService.AnyKey`:

- `IEnumerable<KeyValuePair<TKey, X>>`, for each collection of pairs that it registers without a key. MS.DI collects only the single pairs that a demand registers, and it throws with NativeAOT.
- `IEnumerable<Task<S>>`, for a demand with `KeyedService.AnyKey`. `Task<S>` has no registration.

The container has `IEnumerable<Task<S>>` without a demand when a candidate of `S` is asynchronous. The method does the same. It registers the type without a key when `S` has a candidate without a key, and with `KeyedService.AnyKey` when `S` has a candidate with a key. Thus a request by `Type` that the generator does not see gets the content in both outputs. The method uses `TryAdd` for these registrations, so they do not replace the registration of another assembly that has a demand.

MS.DI also uses such a registration for each key that has no registration of its own. The factory delegate gets the requested key and returns only the candidates with that key. It does not create the other services.

These registrations come from the generator. A user still cannot register a service with `KeyedService.AnyKey` (see [A registration cannot use KeyedService.AnyKey as its key](0018_NoAnyKeyRegistration.md)).

A dictionary and a collection type other than `IEnumerable<T>` still throw, also with a registration for `KeyedService.AnyKey`. This is a documented difference of the constitution. A dependency site has the same result in both outputs.

### Consequences

- Good: a dependency site and a request by `Type` follow one rule in the container.
- Good: the message about one service no longer occurs for a collection.
- Good: the service collection extension returns the content for the two types that it registers with `KeyedService.AnyKey`.
- Bad: the service collection extension has one or two more registrations for each service type with an asynchronous candidate, the implementation type included.
- Bad: these registrations hide a `Task<S>` that the user registers from a request by `Type` for `IEnumerable<Task<S>>`.
- Bad: the two outputs differ for a dictionary and for a collection type other than `IEnumerable<T>`.
- Bad: the service collection extension has one more registration for each `IEnumerable<KeyValuePair<TKey, X>>`.
- Bad: a container that has such a type has one more static set.

## Rejected options

- **Keep the exception and correct only the inconsistency.** The message would name a collection, and `IsKeyedService` would return `false`. The change is smaller, and the two outputs agree. But a request at run time then has another rule than a dependency site.
- **Add an entry for each specified key too.** A request with a specified key for which no demand exists returns `null`. To answer it, the table needs one entry for each key that a registration has, for each such type. The generated code grows for a request that is rare.
- **Record all these types as a documented difference of the service collection extension.** No generated code changes. But the constitution asks for the same behavior where possible, and it is possible for `IEnumerable<T>`.
- **Register `IEnumerable<Task<S>>` only for a demand.** The method has fewer registrations. But a request by `Type` that the generator does not see gets an empty collection, while the container returns the content.
- **Replace an earlier registration of `IEnumerable<Task<S>>` without a demand.** MS.DI uses the last registration. The registration of another assembly with a demand can have more content, and its dependency sites would lose it.
- **Return an empty collection of pairs for each key other than `KeyedService.AnyKey`.** The generated code is smaller. But with dynamic code, MS.DI collects the single pairs that are registered with the requested key. The registration for `KeyedService.AnyKey` would hide them.

## Evidence

### Container

Tested with a generated container without a fallback provider, published with NativeAOT on net10.0, before the change:

| Request | Dictionary | `IEnumerable<KeyValuePair<TKey, X>>` |
| --- | --- | --- |
| `GetService(type)` and `GetKeyedService(type, null)` | The content | The content |
| `GetKeyedService(type, KeyedService.AnyKey)` | `InvalidOperationException`: "KeyedService.AnyKey cannot be used to resolve a single service of type ..." | The same exception |
| `IsKeyedService(type, KeyedService.AnyKey)` | `false` | `true` |

The NativeAOT tests of the generator check the new results in a container with and without a fallback provider.

### Service collection extension

Tested with `Microsoft.Extensions.DependencyInjection` 10.0.15 on net10.0 and 11.0.0 on net11.0, with dynamic code and with NativeAOT. The registrations were the ones that the method writes, written by hand. The results were the same in both versions. The request was `GetKeyedService(type, KeyedService.AnyKey)`:

| Type | Registered without a key | Registered with `KeyedService.AnyKey` |
| --- | --- | --- |
| `IReadOnlyList<S>`, `IReadOnlyList<KeyValuePair<TKey, S>>`, `IReadOnlyDictionary<TKey, S>` | `InvalidOperationException` | `InvalidOperationException` |
| `IEnumerable<Task<S>>` | Empty | The content |
| `IEnumerable<KeyValuePair<TKey, S>>` | Empty with dynamic code. `InvalidOperationException` with NativeAOT | The content |

- A request with the key `"a"` uses the registration for `KeyedService.AnyKey` when no registration with `"a"` exists. The factory delegate gets `"a"`.
- When a registration with `"a"` exists for the same `IEnumerable<T>`, MS.DI uses that one.
- A request without a key does not use the registration for `KeyedService.AnyKey`.

The NativeAOT tests of the generator check these results with the generated method, also with tags, with an asynchronous candidate, and for `IEnumerable<Task<S>>` without a demand.
