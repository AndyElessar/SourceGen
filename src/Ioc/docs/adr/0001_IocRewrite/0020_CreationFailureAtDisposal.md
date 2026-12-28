---
status: accepted
date: 2026-12-29
---

# The failure of an asynchronous creation at disposal

## Context and problem statement

The task of an asynchronous service can fail. At disposal, the container and the `OwnTask` holder of the service collection extension skip a failed task, because no instance exists (see [Container output: Asynchronous closed definitions](../../spec/Container.Output.spec.md#asynchronous-closed-definitions-1) and [Service collection extension output: Disposal of `OwnTask`](../../spec/ServiceCollection.Output.spec.md#disposal-of-owntask)).

When no caller awaits a failed task, its exception reaches `TaskScheduler.UnobservedTaskException` when the garbage collector collects the task. Disposal can observe the exception. Then the exception does not reach that event. This ADR records when disposal observes it.

The container caches more than one task for a Singleton or a Scoped asynchronous closed definition: the task of the instance, and the `Task<S>` of each service type. This `Task<S>` is a projection, the task of a decorator chain, or the task that the wrapper entry of a module creates for an inaccessible `S`. A caller holds one of them.

A decorator chain that ends after the disposal of its container started fails with `ObjectDisposedException` (see [Container output: Asynchronous closed definitions](../../spec/Container.Output.spec.md#asynchronous-closed-definitions)). The container causes this failure itself. A caller that does not await its task, and disposes the scope during the creation, does nothing wrong.

## Decision outcome

- Disposal does not read the exception of a task that failed before disposal started. The caller that got the `Task<S>` awaits it and receives the exception. This is the usual rule of .NET: the code that gets a task is responsible for it. When no caller awaits such a task, the exception reaches `TaskScheduler.UnobservedTaskException`. The library does not hide it.
- The container observes the failure of each cached task that is not complete when its disposal starts. This applies to the task of the instance and to the `Task<S>` of each service type, in `Dispose` and in `DisposeAsync`. The container attaches a continuation that reads the exception. It does not wait for a task because of this rule.
- The container reads the cached tasks before it sets its disposed state. A chain fails with `ObjectDisposedException` only after it sees that state. Thus the task of such a chain was not complete when the container read it.
- The dispose-exception callback does not receive the failure of a creation. It is only for the failures of disposal.
- This decision changes the container only. In the service collection extension, the `OwnTask` holder observes the exception of its own task when `DisposeAsync` waits for it, or when the continuation of `Dispose` runs. Nothing observes the `Task<S>` of the other service types.

### Consequences

- Good: a failure of creation that no code awaited still gives a signal when the task failed before disposal.
- Good: the `ObjectDisposedException` of a chain that ends after the disposal started does not reach `TaskScheduler.UnobservedTaskException`.
- Good: the container has one rule for each cached task of a closed definition. The result does not depend on the service type that the caller asked for, or on the accessibility of that type. It also does not depend on the layers of the chain or on the method of disposal.
- Good: the dispose-exception callback keeps one meaning.
- Bad: a failure of creation that occurs after disposal started, and that no code awaits, gives no signal. The continuation cannot observe only `ObjectDisposedException`, because a read of the exception of a task observes it.
- Bad: the generated disposal has one more statement for each cached task of an asynchronous closed definition.
- Bad: the container does not observe a task that a resolver stores after the container read the cached tasks. This occurs when a resolution runs at the same time as the disposal, or when the caller uses a wrapper after the disposal.
- Bad: the two outputs differ. In the service collection extension, a `Task<S>` that is not the task of an `OwnTask` holder can fail after disposal started without an observer. Its chains do not fail with `ObjectDisposedException`, so this applies only to a failure of the creation itself.

## Rejected options

- **Observe a failure only as a side effect of a wait.** This was the first decision of this ADR. Disposal never observed an exception on purpose. `DisposeAsync` waited for the task of an instance that needs disposal, and for the task of a chain with a layer that needs disposal. Only that wait observed the exception. Thus the result depended on which task the caller held (see [Evidence](#evidence)):
  - The `Task<S>` of an inaccessible service type, a projection, and the task of a chain without a layer that needs disposal had no observer.
  - Synchronous `Dispose` waits for nothing, so no task of a chain had an observer.
  - In these cases the `ObjectDisposedException` that the container gives to a chain reached `TaskScheduler.UnobservedTaskException`.
- **Observe only the `Task<S>` of an inaccessible service type and each projection, when `DisposeAsync` waits for the task that they come from.** The task of an accessible chain without a layer that needs disposal still has no observer. Each task of a chain at a synchronous `Dispose` has none either.
- **Observe the exception of each failed task, also of a task that failed before disposal.** A failure of creation that no code awaited then gives no signal at all.
- **Give the failure of creation to the dispose-exception callback.** This changes the meaning of the callback. A failure of creation that a caller already received through `await` also reaches the callback a second time.

## Evidence

### The holder

Tested with SourceGen.Ioc after commit `7c9f6d0`, .NET SDK 11.0.100, on net10.0 and net11.0. The tests are the unit tests of `IocHolderTests`. To see unobserved exceptions, a temporary hook of the test session wrote each `TaskScheduler.UnobservedTaskException` to a file, and a hook after each test called `GC.Collect` and `GC.WaitForPendingFinalizers`. The hooks are not part of the test project.

| Case | Result |
| --- | --- |
| `IocHolder.OwnTask` with a task that already failed, then `Dispose`, and the test does not read the exception | One unobserved `FormatException` in the test session (the cause of the message that each run of the tests showed before commit `7c9f6d0`). |
| The same, and the test reads `Task.Exception` | No unobserved exception. |
| `Dispose` on a task that is not complete, and the task fails later (`OwnTask_DisposeOnTaskThatFaultsLater_ReportsNothing`) | The callback receives nothing. The hooks recorded no unobserved exception for the complete test session. |

### The cached tasks of the container

The tests ran with .NET SDK 11.0.101 on net10.0 and net11.0, with the JIT and with NativeAOT (AOT tests `PendingTaskDisposalTests`). The asynchronous injection method of a service waits for a gate. The tests use Scoped services and Singleton services. Most of them are in an imported module.

The test gets the `Task<S>` from a `Func<Task<S>>` and does not await it. It starts the disposal of the scope, or of the root for a Singleton, and opens the gate. It waits for the end of the task with `Task.WhenAny`, which does not observe the exception. Then it releases each object, forces garbage collections, and records each `TaskScheduler.UnobservedTaskException`.

Before this decision, the generator of commit `f324df0` gave this result (net10.0, the same with the JIT and with NativeAOT). "Yes" means that an exception reached `TaskScheduler.UnobservedTaskException`:

| Task that the caller holds | Chain ends after disposal started (`ObjectDisposedException`): `DisposeAsync` | Chain ends after disposal started: `Dispose` | Creation fails after disposal started: `DisposeAsync` | Creation fails after disposal started: `Dispose` |
| --- | --- | --- | --- | --- |
| Inaccessible `S` without a chain | No failure | No failure | Yes | Yes |
| Inaccessible `S`, chain without a layer that needs disposal | Yes | Yes | Yes | Yes |
| Inaccessible `S`, chain with a layer that needs disposal | Yes | Yes | Yes | Yes |
| Accessible `S` without a chain (a projection) | No failure | No failure | Yes | Yes |
| Accessible `S`, chain without a layer that needs disposal | Yes | Yes | Yes | Yes |
| Accessible `S`, chain with a layer that needs disposal | No | Yes | No | Yes |
| The task of the instance itself, for an instance that needs no disposal | No failure | No failure | Yes | Yes |

The instance needs disposal in each other case. The table is for a Scoped service and the disposal of its scope.

The tests also have three cases for a Singleton, where the root does the disposal. They are an inaccessible `S` with a chain without a layer that needs disposal, a projection, and the task of the instance. With the JIT, they gave the same result as the Scoped cases.

The service collection extension had no unobserved exception when the chain ended after disposal started. When the creation failed after disposal started, it had one in each case of the module, for `DisposeAsync` and for `Dispose`.

With this decision, the container has no unobserved exception in each case of the table and in the Singleton cases. The tests run these cases for a container with and without a fallback provider. They run only the cases of a chain that ends after disposal started for the service collection extension.

Not tested: a resolution that runs at the same time as the disposal.
