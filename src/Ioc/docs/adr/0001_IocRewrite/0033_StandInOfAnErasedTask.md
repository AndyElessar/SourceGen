---
status: accepted
date: 2026-12-13
---

# Stand-in of an erased `Task<S>` in the service collection extension

## Context and problem statement

The service collection extension registers an asynchronous service with an owner and a stand-in (see [IocRewrite/0008](0008_HoldersAndAsyncServices.md)). The stand-in `IocTask<S>` lets a dependency site get the `Task<S>` by service type and key. MS.DI compares the keys with `Equals`.

An imported module can have an asynchronous instance definition with an internal service type `S`. The service collection extension of the importer cannot write `IocTask<S>`. The module info had no type entry for it. Thus the service collection extension could not register such a definition. The container could register it.

## Decision outcome

- For each inaccessible service type `S` of an asynchronous instance definition, the module output adds a type entry for `IocTask<S>` and one for `IEnumerable<IocTask<S>>`.
- `IocTask<X>` has a wrapper entry. It takes the `Task<X>` after erasure and returns the new stand-in.
- The library gives the non-generic interface `IIocTask`, and `IocTask<T>` implements it. Its `Task` property gives the task when the generated code cannot write `T`.
- The service collection extension registers `IocTask<S>` with the `Type` of its type entry and with the key of the closed definition. A dependency site resolves it by that `Type` and reads the task through `IIocTask`. `IEnumerable<Task<S>>` gets the stand-ins with the type entry of `IEnumerable<IocTask<S>>`.
- For a Singleton and a Scoped, the holder of the task of `S` keeps the `Task<S>` that the wrapper entry of `Task<S>` creates. The stand-in and the wrappers of `Task<S>` read it, so all requests in one scope get the same `Task<S>` (see [IocRewrite/0037](0037_SameTaskOfAServiceTypeInAScope.md)).

### Consequences

- Good: the keys work as for an accessible `S`. MS.DI compares them with `Equals`, also for `KeyedService.AnyKey`.
- Good: the service collection extension uses the same mechanism as for the other inaccessible types: type entries and wrapper entries.
- Good: the container does not change.
- Bad: the module info has two more type entries for each inaccessible service type of an asynchronous definition, also when no importer has a service collection extension.
- Bad: the library has one more public type. Only the generated code uses it.

## Rejected options

- **A stand-in `IocTask<object>` with a private key for each service type and key.** The key would then have a compile-time identity. Two keys that are equal only at run time (see [IocRewrite/0019](0019_KeyMatchesOnlyAtRunTime.md)) would not match, and MS.DI matches them. A composite key of the `Type` of `S` and the key of the registration keeps `Equals`, but two problems stay:
  - `IocTask<object>` holds a `Task<object>`, which is not a `Task<S>`. Each dependency site would create a new `Task<S>` with the wrapper entry, so the requests in one scope would not get the same `Task<S>`.
  - A collection with `KeyedService.AnyKey` would get the stand-ins of all service types and filter them at run time.
- **Keep the limit.** The service collection extension would not register the definition, and the container would. The two outputs of one assembly would then differ.

## Evidence

The tests of the generator compile the service collection extension of a module with asynchronous definitions whose service types are internal (`ImportedInaccessibleTypeTests`). The NativeAOT tests of slice 12f of the rewrite will test the behavior at run time.
