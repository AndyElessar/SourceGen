---
status: accepted
date: 2026-12-15
---

# The same `Task<S>` in one scope of the service collection extension

## Context and problem statement

The service collection extension registers an asynchronous closed definition with an owner of the task of the instance. Each service type `S` has a stand-in `IocTask<S>` (see [IocRewrite/0008](0008_HoldersAndAsyncServices.md)). A registered `Lazy<Task<S>>`, `Func<Task<S>>`, `KeyValuePair<TKey, Task<S>>`, and dictionary point to their closed definition. Thus they do not read the stand-in. They read the owner.

The task of the owner is a `Task<S>` only when `S` is the instance type and the composition root can write `S`. In the other cases, the generated code creates a new `Task<S>` from the task of the owner:

- a projection that casts the instance to `S`,
- the task of the outermost layer, from the owner of the decorator chain of `S`,
- the task that the wrapper entry of a module creates for an inaccessible `S` (see [IocRewrite/0033](0033_StandInOfAnErasedTask.md)).

The stand-in, each `Lazy<Task<S>>`, and each call of `Func<Task<S>>` created such a task separately. Thus two requests for `Task<S>` in one scope got two different tasks of one Singleton or Scoped instance. The container creates the `Task<S>` of a Singleton or a Scoped one time for each scope and keeps it (see [Container output](../../spec/Container.Output.spec.md#asynchronous-closed-definitions), "Asynchronous closed definitions").

## Decision outcome

- A Singleton or Scoped asynchronous closed definition has a **holder of the task** for each service type `S` whose `Task<S>` is not the task of the owner. The registration of this holder has:
  - the service type `IocHolder<Task<S>>`, or `IocHolder<object>` when `S` is inaccessible,
  - a private key, one for each such service type of the closed definition,
  - the lifetime of the closed definition,
  - the content `IocHolder.KeepTask(task, sp)`. The holder disposes nothing. The owner disposes the result. The holder observes a failure of the task after disposal started (see [IocRewrite/0020](0020_CreationFailureAtDisposal.md)).
- The stand-in, `Lazy<Task<S>>`, `Func<Task<S>>`, `KeyValuePair<TKey, Task<S>>`, and the dictionary get the `Task<S>` from this holder.
- Thus all requests in one scope get the same `Task<S>`, as in the container.
- A Transient closed definition has no holder of the task. Each request creates a new instance, so it gets a new `Task<S>`. A `Func<A..., Task<S>>` also creates a new instance for each call, so it does not use the holder.

### Consequences

- Good: the service collection extension and the container give the same `Task<S>` to all requests in one scope.
- Good: one rule applies to a projection, to a decorator chain, and to an inaccessible `S`.
- Bad: each such service type of a Singleton or a Scoped has one more registration, also when no wrapper reads it. Each scope that resolves it tracks one more holder.
- Bad: the first resolution of the stand-in resolves one more keyed service.

## Rejected options

- **Register `IocTask<S>` with a private key, and let the wrappers read it.** MS.DI includes each keyed registration of `IocTask<S>` in the result of `GetKeyedServices<IocTask<S>>(KeyedService.AnyKey)`. A collection of tasks with `KeyedService.AnyKey` reads that result, so it would get each task two times. [IocRewrite/0022](0022_DisposableTransientInWrapper.md) rejects the same option for the same reason.
- **Let the wrappers resolve the stand-in with the key of the closed definition.** With more than one candidate, MS.DI gives the last registration. A wrapper must point to its own closed definition.
- **Register the holder only when a wrapper of `Task<S>` reads it.** Without a wrapper, the stand-in alone keeps one task for each scope. But the stand-in would then have two forms, and the form would depend on the wrapper, pair, and dictionary demands of the closed definition. One rule for each service type is simpler, and one more registration costs little.
- **Keep the different tasks, and document the difference.** No other rule needs the different tasks. A user who changes a dependency from `Task<S>` to `Lazy<Task<S>>` would get another task of the same instance.

## Evidence

Tested with .NET SDK 11.0.101, NativeAOT, net10.0 with `Microsoft.Extensions.DependencyInjection` 10.0.15 and net11.0 with 11.0.0 (AOT tests `AsyncTests`):

- Before the change, `AddTestAot_SingletonAndScopedServiceTypes_EachRequestInTheScopeGetsTheSameTask` failed. The `Task<IAsyncService>` of `Lazy<Task<IAsyncService>>` was not the task of the dependency site.
- After the change, the same test passes. In one scope, the dependency site, `Lazy<Task<S>>`, `Func<Task<S>>`, the pair, and the dictionary give the same `Task<S>`. The test covers a projection of a Singleton, a projection of a Scoped, a decorator chain of a Scoped, and a keyed Singleton. Two scopes get different tasks of the Scoped.
- The same test of the container passes before and after the change.

The unit tests check the generated code for an inaccessible `S` (`ImportedInaccessibleTypeTests`). The AOT test `InternalServiceType_EachRequestInTheScope_GetsTheSameTask` of `AsynchronousEntryTests` covers an inaccessible `S` of an imported module (net10.0 and net11.0, with the JIT and with NativeAOT). In one scope, the dependency site, `Lazy<Task<S>>`, and `Func<Task<S>>` give the same `Task<S>`. Two scopes get the same task of a Singleton and different tasks of a Scoped.
