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
- A resolver that stores a task after disposal started observes the failure of that task itself. The container sets a mark when its disposal starts, before it reads the cached tasks. A resolver reads the mark after it stores a task. Each side writes and then reads, so at least one side sees the other.
- The dispose-exception callback does not receive the failure of a creation. It is only for the failures of disposal.
- The service collection extension follows the same rule. MS.DI gives no event when a disposal starts, and it disposes its services one after the other. Thus a holder does not use its own disposal as the start of the disposal.
- Each holder of a task gets the provider of its factory delegate. These holders are the `OwnTask` holder, and the holder of the task of each service type whose `Task<S>` is not the task of the owner (`IocHolder.KeepTask`). When its task fails, the holder asks the provider for a service. A provider whose disposal started throws `ObjectDisposedException`. The holder then reads the exception of the task. A task that already failed when the provider creates the holder gets this check at that moment.

### Consequences

- Good: a failure of creation that no code awaited still gives a signal when the task failed before disposal.
- Good: the `ObjectDisposedException` of a chain that ends after the disposal started does not reach `TaskScheduler.UnobservedTaskException`.
- Good: the container has one rule for each cached task of a closed definition. The result does not depend on the service type that the caller asked for, or on the accessibility of that type. It also does not depend on the layers of the chain or on the method of disposal.
- Good: the dispose-exception callback keeps one meaning.
- Bad: a failure of creation that occurs after disposal started, and that no code awaits, gives no signal. The continuation cannot observe only `ObjectDisposedException`, because a read of the exception of a task observes it.
- Bad: the generated disposal has one more statement for each cached task of an asynchronous closed definition.
- Good: a task that a resolver stores after disposal started has an observer too. This applies to a resolution that runs at the same time as the disposal, and to a wrapper that the caller uses after the disposal.
- Bad: a container with a Singleton or a Scoped asynchronous closed definition has one more field. The creation of each cached task reads it one time.
- Good: the two outputs have the same rule. The result in the service collection extension does not depend on the sequence in which MS.DI disposes the services.
- Bad: the rule of the service collection extension relies on a behavior of the provider: each resolution throws `ObjectDisposedException` from the start of the disposal. With a provider that does not do this, no holder observes a failure.
- Bad: a scope of MS.DI also throws after the disposal of its root started. A holder in a scope that is not disposed then observes a failure, and the container does not. This occurs only when the caller uses a scope after the disposal of its root, and that is an error of the caller.
- Bad: each holder of a task that is not complete attaches one continuation. A failure of the task costs one resolution, and one exception when the disposal started.
- Bad: `IocHolder.OwnTask` gets one more parameter, and the library has one more public member that is only for generated code.

## Rejected options

- **Observe a failure only as a side effect of a wait.** This was the first decision of this ADR. Disposal never observed an exception on purpose. `DisposeAsync` waited for the task of an instance that needs disposal, and for the task of a chain with a layer that needs disposal. Only that wait observed the exception. Thus the result depended on which task the caller held (see [Evidence](#evidence)):
  - The `Task<S>` of an inaccessible service type, a projection, and the task of a chain without a layer that needs disposal had no observer.
  - Synchronous `Dispose` waits for nothing, so no task of a chain had an observer.
  - In these cases the `ObjectDisposedException` that the container gives to a chain reached `TaskScheduler.UnobservedTaskException`.
- **Observe only the `Task<S>` of an inaccessible service type and each projection, when `DisposeAsync` waits for the task that they come from.** The task of an accessible chain without a layer that needs disposal still has no observer. Each task of a chain at a synchronous `Dispose` has none either.
- **Observe the exception of each failed task, also of a task that failed before disposal.** A failure of creation that no code awaited then gives no signal at all.
- **Change the container only.** This was the decision at first. In the service collection extension, only the `OwnTask` holder observed its own task. A `Task<S>` of another service type could then fail after disposal started without an observer (see [Evidence](#evidence)). Its chains do not fail with `ObjectDisposedException`, so this applied only to a failure of the creation itself.
- **Let the holder of the task observe its task at its own disposal.** `IocHolder.KeepTask` did this at first: its disposal attached a continuation when the task was not complete. But MS.DI disposes the services of a scope one after the other. A task that failed after the disposal of the scope started, and before MS.DI disposed its holder, had no observer (see [Evidence](#evidence)). The `OwnTask` holder had the same limit for its own task.
- **A mark for each scope of the service collection extension, which the first holder sets at its disposal.** Each holder would then observe a task that fails after the mark. This removes the cases where a holder of the library waits before MS.DI disposes the next holder. It does not remove the cases where a service of the user is slow at its disposal or throws. MS.DI disposes that service before the first holder.
- **Leave a task that a resolver stores after the container read the cached tasks to the caller of that resolution.** This was a limit of this decision at first. But the caller cannot always await that task. A resolver that sees the disposal after it stored the task of an instance throws `ObjectDisposedException` and keeps the task. When the creation fails later, no code can observe the failure (see [Evidence](#evidence)).
- **Let the resolver observe its task when it sees the disposed state.** This needs no new field. But the container reads the cached tasks before it sets its disposed state. A resolver that stores a task between these two steps sees no disposal, and the container did not read the task.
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

With this decision, the container and the service collection extension have no unobserved exception in each case of the table and in the Singleton cases. The tests run these cases for a container with and without a fallback provider, and for the service collection extension.

The unit tests `TaskHolder_TaskFailsAfterTheDisposalOfTheProviderStarted_ObservesTheFailure` of `IocHolderTests` create a holder of `IocHolder.OwnTask` and of `IocHolder.KeepTask` with a provider of the test. The disposal of the provider starts, and nothing disposes the holder. Then the task fails, and no code awaits it. No exception reaches `TaskScheduler.UnobservedTaskException` (.NET SDK 11.0.101, net10.0 and net11.0). With a check that never sees the disposal, each test reports one. The tests `TaskHolder_TaskAlreadyFailedAndTheDisposalOfTheProviderStarted_ObservesTheFailure` do the same with a task that failed before the provider created the holder.

### The sequence of disposal in MS.DI

Each case above has one task that is not complete. A console program showed what occurs with more than one (.NET SDK 11.0.101, net10.0, MS.DI 10.0.15). Its first run used a holder of `IocHolder.KeepTask` that observed its task at its own disposal, when the task was not complete. The program registers holders by hand in the form of the generated code:

- an `OwnTask` owner for each of two Scoped instances A and B,
- a `KeepTask` holder for a projection of each one,
- an owner and a `KeepTask` holder for a chain of A.

The program resolves the tasks in a scope and does not await them. It starts the disposal of the scope, then the creation of A fails, and 100 ms later the creation of B succeeds. It records each `TaskScheduler.UnobservedTaskException` as above.

| Tasks that the program resolves, in sequence | `DisposeAsync` | `Dispose` |
| --- | --- | --- |
| The projection of A | No | No |
| The projection of A, then the projection of B | Yes | No |
| The projection of A, then the task of the chain of A | Yes | No |
| The task of the chain of A, then the projection of A | No | No |
| The task of the instance A, then the task of the instance B (only `OwnTask` holders) | Yes | No |
| The projection of A, then a service whose `Dispose` throws | Yes | Yes |
| The projection of A, then a service whose disposal takes 300 ms | Yes | No |

"Yes" means that the failure of A reached `TaskScheduler.UnobservedTaskException`. In each such case, MS.DI did not dispose the holder of the task of A before the task failed:

- `DisposeAsync` waited for the task of an `OwnTask` holder that MS.DI created later, or for the slow service.
- After the exception of a disposal, MS.DI did not dispose the other holders.

The case with only `OwnTask` holders had the same result before `IocHolder.KeepTask`. In the cases with "No" for `Dispose`, each holder attached its continuation before the task failed. The program did not let the creation fail during the slow synchronous disposal.

With the holders of this decision, which ask the provider when the task fails, no case of the table has an unobserved exception, for `DisposeAsync` and for `Dispose`.

The AOT test `Disposal_ALaterServiceStopsOrDelaysTheDisposalAndTheCreationsFail_NoFailureIsWithoutAnObserver` runs two of these cases with the generated service collection extension. In the first case, the disposal of a later service throws. In the second case, the `DisposeAsync` of a later service ends only after the creations failed. With the holder that observed at its own disposal, each case had an unobserved exception. With the holders of this decision, no case has one (net10.0 and net11.0, with the JIT and with NativeAOT).

Each case also runs a pair that starts with the task of an instance itself. With an `OwnTask` holder that does not ask the provider, that pair had an unobserved exception in each case.

### The provider of MS.DI after its disposal started

A console program resolved `IServiceProvider` from the provider that MS.DI gives to the factory delegate of a keyed Scoped service and of a Singleton service. It ran with .NET SDK 11.0.101: MS.DI 10.0.15 on .NET 10.0.16, and MS.DI 11.0.0 on .NET 11.0.1. A service that MS.DI created later did the same resolution in its `Dispose` and in its `DisposeAsync`. Thus that resolution runs while the disposal of the provider is in progress.

| Moment of the resolution | Provider of the scope | Provider of the root |
| --- | --- | --- |
| Before the disposal | Gives the service | Gives the service |
| In the disposal of a later service of the scope | Throws `ObjectDisposedException` | Not applicable |
| After the disposal of the scope | Throws `ObjectDisposedException` | Gives the service |
| In the disposal of a later Singleton, at the disposal of the root | Not applicable | Throws `ObjectDisposedException` |
| After the disposal of the root | Not applicable | Throws `ObjectDisposedException` |
| After the disposal of the root, in a second scope that the program did not dispose | Throws `ObjectDisposedException` | Not applicable |

The result was the same for `Dispose` and `DisposeAsync`, and for the two versions of MS.DI.

### A task that a resolver stores after the disposal

The test `Resolution_StoresATaskAfterTheDisposal_NoFailureIsWithoutAnObserver` of `PendingTaskDisposalTests` gets an object with a `Func<Task<S>>` from a scope, or from the root for a Singleton. It disposes that container and then calls the `Func`. It opens the gate, does not await a task, and records each `TaskScheduler.UnobservedTaskException` as above. The instance needs no disposal in each case. For the case with a task of the instance that exists, the test calls the `Func` of the instance type before the disposal.

Before the mark of the disposal, the generator of commit `c0e6e16` gave this result (.NET SDK 11.0.101, net10.0, with the JIT). The result was the same after `Dispose` and after `DisposeAsync`, and for a container with and without a fallback provider:

| Call after the disposal | Result of the call | Exception without an observer |
| --- | --- | --- |
| The task of a Scoped instance, and the creation fails | Throws `ObjectDisposedException`. The resolver keeps the task that it started | The failure of the creation |
| The task of a Singleton instance, and the creation fails | The same | The failure of the creation |
| A projection, when the Scoped instance has no task yet, and the creation fails | The same: the resolver of the instance throws | The failure of the creation |
| A projection, when the task of the Scoped instance exists and is not complete, and the creation fails | A task that fails with the failure of the creation | The failure of the creation |
| The task of a Scoped chain with a layer that needs disposal | A task that fails with `ObjectDisposedException` | `ObjectDisposedException` |
| The same, and the creation of the instance fails | A task that fails with `ObjectDisposedException` | `ObjectDisposedException` and the failure of the creation |

With the mark, no case has an exception without an observer (net10.0 and net11.0, with the JIT and with NativeAOT).

The test `EagerResolution_FailsWhileATaskIsNotComplete_NoFailureIsWithoutAnObserver` has a container whose eager resolution fails. Before the failure, a dependency on `Task<T>` starts the creation of a Singleton that needs no disposal. After the failure, the test calls a `Func<Task<T>>` that a service gave to outside code. Then the two creations fail.

The handling of the failed eager resolution sets the mark and reads the cached tasks, as a disposal does. Without this, the two failures had no observer (net10.0, with the JIT). With it, each failure has an observer.

The test has the same case for a scope, with Scoped services and `EagerResolveOptions.Scoped`. The creation of the scope fails, and the two tasks are tasks of that scope. For one run, a temporary change of the generator removed two steps from the handling of a failed scope. The handling then did not set the mark and did not read the cached tasks. The two failures had no observer (net10.0, with the JIT). With the generator of this decision, each failure has an observer (net10.0 and net11.0, with the JIT and with NativeAOT).

Not tested:

- A resolver that stores a task between the two steps of the disposal, after the mark and before the read of the cached tasks. A test cannot hold the two threads there.
- Two disposals of one container that run at the same time. The disposal that sets the disposed state must read the cached tasks first. The tests of the generator check only the sequence of the statements.
- That a holder does not read the exception of a task that fails before the disposal of its provider started. A test of this must leave an exception without an observer, and that fails the test session. A unit test checks only that the holder asks the provider at the moment of the failure.
- A provider of another library than MS.DI.
- A disposal of the provider that starts after the check of a task that already failed, and before MS.DI tracks the holder of that task. A task that already failed then has no observer.
