---
status: accepted
date: 2026-12-15
---

# The cached task of a service type after disposal

## Context and problem statement

For a Singleton or a Scoped asynchronous closed definition, the container caches the task of the instance. It also caches the `Task<S>` of each other service type `S`. This task is one of these:

- the projection of the task of the instance,
- the task of the decorator chain of `S`,
- the task that the wrapper entry of a module creates for an inaccessible `S`.

The disposal removed the task of the instance and each layer of a chain that needs disposal. It kept each cached `Task<S>`. Thus a `Func<Task<S>>` that the caller got before the disposal gave a task with a disposed result. [Container output](../../spec/Container.Output.spec.md#after-disposal-and-concurrency), "After disposal, and concurrency", requires the resolver to throw in this case.

The container also created a projection and the task of an inaccessible `S` with `Interlocked.CompareExchange`, without a lock. Two concurrent first resolutions could each create a task, and the container kept one of them. The lost task waited for the task of the instance. When the task of the instance failed, no code observed the failure of the lost task.

## Decision outcome

- A lock protects the step "create and store" of each cached `Task<S>`. This is the same as for the task of the instance. With `ThreadSafeStrategy.None`, there is no guarantee. For the lock that each cached `Task<S>` uses, see [ADR IocRewrite/0005](0005_LifetimeAndThreadSafety.md).
- The disposal removes a cached `Task<S>` when it disposes the result of that task. The result is the outermost layer of the decorator chain of `S`. When `S` has no chain, the result is the instance. When the result needs no disposal, the disposal keeps the task.
- When the disposal removes the `Task<S>`, the resolver checks the disposal after it stores a new task. If the disposal started, the resolver removes this task. It does not throw. It gives the task to its caller.

### Consequences

- Good: a wrapper that the caller got before the disposal follows the same rule for `Task<S>` as for `S`. It gets the cached result only when that result needs no disposal. When the container must create the result again, the wrapper throws `ObjectDisposedException` or gets a task that fails with it.
- Good: a concurrent first resolution creates one projection. No lost task can fail without an observer.
- Bad: the first creation of each cached `Task<S>` takes a lock, also with `ThreadSafeStrategy.CompareExchange`.
- Bad: a call that runs at the same time as the disposal can get a task with a disposed result. The resolver of the instance has the same rule.

## Rejected options

- **Remove each cached `Task<S>` of a closed definition together with the task of the instance.** For a decorator chain, this rule looks at the wrong object. A disposable instance with an outermost layer that needs no disposal would lose the task of its chain. The specification keeps such an outermost layer. An instance that needs no disposal, with a disposable outermost layer, would keep a task with a disposed result.
- **Throw `ObjectDisposedException` when the resolver sees the disposal after it stores a new task, as the resolver of the instance does.** The new task can still run. No code would await it, so a failure of the task would go to `TaskScheduler.UnobservedTaskException`. The task itself needs no disposal, so the resolver does not need the right to dispose it. Each later call fails in any case, because the disposal removed the task of the instance or the outermost layer.
- **Keep `Interlocked.CompareExchange` for a projection.** A lost task can then fail without an observer. Also, the specification requires the lock for the step "create and store the task" of an asynchronous closed definition.

## Evidence

Tested with .NET SDK 11.0.101, NativeAOT, net10.0 and net11.0 (AOT tests `AsyncTests` and `AsyncDecoratorTests`):

- When the disposal disposes the instance and `S` has no chain, a `Func<Task<S>>` that the caller got before the disposal throws `ObjectDisposedException`. This is true after `Dispose` and after `DisposeAsync`.
- When the disposal disposes the outermost layer of the chain of `S`, the task from the wrapper fails with `ObjectDisposedException`. In this test the instance needs no disposal.
- When the outermost layer needs no disposal, the wrapper gives the same task. The disposal disposes only the instance.
- When the instance needs no disposal, a `Task<S>` that the container creates after the disposal gives the same instance.

The unit tests check the generated code of the task of an inaccessible `S` (`ImportedInaccessibleTypeTests`). The AOT tests `AsynchronousEntryTests` cover that task with the services of an imported module, for a container with and without a fallback provider (net10.0 and net11.0, with the JIT and with NativeAOT):

- `AfterDisposal_TaskOfAnInternalServiceTypeWhoseResultIsDisposed_FuncThrows`: a `Func<Task<S>>` that the caller got before the disposal throws `ObjectDisposedException`. This is true for a Scoped after the disposal of its scope, and for a Singleton after the disposal of the root.
- `AfterDisposal_TaskOfAnInternalServiceTypeWhoseResultNeedsNoDisposal_ContainerKeepsTheTask`: when the instance needs no disposal, the wrapper gives the same task after the disposal.
