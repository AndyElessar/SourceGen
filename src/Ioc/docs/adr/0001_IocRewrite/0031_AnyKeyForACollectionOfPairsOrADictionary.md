---
status: accepted
date: 2026-12-12
---

# `AnyKey` for a collection of pairs or a dictionary

## Context and problem statement

A dependency site can ask for a collection of `KeyValuePair<TKey, X>` or for a dictionary. Without a key or with `KeyedService.AnyKey`, such a site gets all keyed registrations whose key type is `TKey`. The two forms ask for the same content.

A request by `Type` at run time did not follow this rule. The lookup tables of the container had such a type only without a key. `GetKeyedService(type, KeyedService.AnyKey)` then threw `InvalidOperationException` with the message of a request for one service. `IsKeyedService(type, KeyedService.AnyKey)` was `false` for a dictionary and `true` for an `IEnumerable<KeyValuePair<TKey, X>>`, which is an `IEnumerable<T>`.

## Decision outcome

In the container, a request by `Type` with `KeyedService.AnyKey` for such a type gets the same content as a request without a key. `IsKeyedService(type, KeyedService.AnyKey)` returns `true` for it.

- The rule applies to each collection of pairs and each dictionary whose demand has no key or `KeyedService.AnyKey`.
- A collection of pairs or a dictionary whose demand has a specified key does not change. It is in the table only with that key.
- The keyed lookup table gets one entry with `KeyedService.AnyKey` for each such type. A static set holds the types, so that `IsKeyedService` can tell them from the entries of one service, which throw.

The service collection extension cannot follow this rule. It registers such a type one time, without a key. MS.DI cannot resolve one registration with `KeyedService.AnyKey`, so the same request throws there. This is a documented difference of the constitution. A dependency site has the same result in both outputs.

### Consequences

- Good: a dependency site and a request by `Type` follow one rule in the container.
- Good: the message about one service no longer occurs for a collection.
- Bad: the two outputs differ for this request.
- Bad: a container that has such a type has one more static set.

## Rejected options

- **Keep the exception and correct only the inconsistency.** The message would name a collection, and `IsKeyedService` would return `false`. The change is smaller, and the two outputs agree. But a request at run time then has another rule than a dependency site.
- **Add an entry for each specified key too.** A request with a specified key for which no demand exists returns `null`. To answer it, the table needs one entry for each key that a registration has, for each such type. The generated code grows for a request that is rare.

## Evidence

Tested with a generated container without a fallback provider, published with NativeAOT on net10.0, before the change:

| Request | Dictionary | `IEnumerable<KeyValuePair<TKey, X>>` |
| --- | --- | --- |
| `GetService(type)` and `GetKeyedService(type, null)` | The content | The content |
| `GetKeyedService(type, KeyedService.AnyKey)` | `InvalidOperationException`: "KeyedService.AnyKey cannot be used to resolve a single service of type ..." | The same exception |
| `IsKeyedService(type, KeyedService.AnyKey)` | `false` | `true` |

The NativeAOT tests of the generator check the new results in a container with and without a fallback provider. They also check that the provider of the service collection extension throws for the same request.

MS.DI throws `InvalidOperationException` for each request of one service with `KeyedService.AnyKey`. See [An unknown `IEnumerable<T>` gets an empty collection](0030_EmptyCollectionForAnUnknownEnumerable.md) for the versions.
