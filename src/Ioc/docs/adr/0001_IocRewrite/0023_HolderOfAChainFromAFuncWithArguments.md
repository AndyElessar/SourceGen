---
status: accepted
date: 2026-12-07
---

# A holder owns the inner objects of a chain that a Func with arguments builds

## Context and problem statement

In the service collection extension, a registered `Func<A..., S>` creates the instance with the arguments of its caller. When `S` has a decorator chain, the generated code then builds the layers around the instance and returns the outermost layer.

The caller of the `Func` disposes the object that it gets (see [0022](0022_DisposableTransientInWrapper.md)). But the caller gets only the outermost layer. It cannot dispose a middle layer or the implementation instance. MS.DI did not track them, because no factory delegate returned them. Thus nobody disposed them.

For a direct resolution of the same Transient `S`, the holder of the chain owns the middle layers and the implementation instance, and MS.DI disposes the holder. A factory delegate creates that holder. A factory delegate cannot receive the arguments of the caller of a `Func`, so the same registration cannot build the chain of a `Func<A..., S>`.

## Decision outcome

A Transient chain that has a holder gets one more hidden registration for `Func<A..., S>`:

- The generated code registers a Transient `IocHolder<S>` with a second private key. The factory delegate returns an empty holder, `IocHolder.Deferred<S>()`.
- Each call of the `Func` resolves the empty holder first. Then it creates the instance and builds the layers. `IocHolder<S>.Fill` gives the middle layers and the implementation instance to the holder.
- The holder does not own the outermost layer. The caller of the `Func` disposes it, as before.
- When the holder is already disposed, `Fill` disposes each object of the chain and throws `ObjectDisposedException`. MS.DI does the same for a service that a factory delegate returns after the disposal of the scope.

The library gets two public members for this: `IocHolder.Deferred<T>()` and `IocHolder<T>.Fill`.

### Consequences

- Good: each object of the chain is disposed one time, as for a direct resolution of `S`.
- Good: `IocHolder` stays the only type that is responsible for disposal. [0008](0008_HoldersAndAsyncServices.md) now lists `Deferred` as the fourth way to create a holder.
- Bad: a holder is no longer immutable. `Fill` and the disposal can run at the same time, and the holder must make sure that only one of them takes the objects.
- Bad: MS.DI keeps each holder until the disposal of the scope that resolved the `Func`. A `Func` that the caller calls many times collects the inner objects until that disposal.
- Bad: after the disposal of that scope, the `Func` of such a chain throws `ObjectDisposedException`. A `Func<A..., S>` with no holder still creates an instance.
- Bad: the outermost layer and the inner objects have different owners. When the caller disposes the outermost layer early, the inner objects stay until the disposal of the scope.

## Rejected options

- **Write the limit into the specification and dispose nothing.** A disposable middle layer or implementation instance would never be disposed, and the user has no way to dispose it.
- **A separate owner type that MS.DI tracks and that collects objects.** `IocHolder` would no longer be the only type that is responsible for disposal (see [0008](0008_HoldersAndAsyncServices.md)).
- **The holder owns the outermost layer too.** The caller also disposes the outermost layer, so it would be disposed two times. A `Func<A..., S>` with no chain would still give the disposal to the caller, so the two cases would have different rules for the same object.
- **MS.DI disposes each object that a `Func<A..., S>` creates.** This changes the decision that the caller of the `Func` owns the instance. Each call would keep its object until the disposal of the scope, also when the caller disposes it at once.

## Evidence

Tested with the unit tests of SourceGen.Ioc, net10.0 and net11.0.

- Before the change, `DecoratorTests.Decorator_FuncWithArgumentsAndDisposableInnerObjects_AHolderOwnsTheMiddleLayerAndTheInstance` failed. The method that decorates the instance returned only the outermost layer. No generated code referred to the middle layer or the implementation instance after that.
- After the change, the snapshot of the same test shows the registration of the empty holder. It also shows that the call resolves the holder before the creation of the instance, and the call of `Fill`.
- `IocHolderTests` covers a holder of `Deferred`: it disposes only the objects of `Fill`, in sequence. A disposal with no `Fill` disposes nothing. A `Fill` after the disposal disposes each object and throws `ObjectDisposedException`.
- `IocHolderTests.Deferred_FillConcurrentWithDispose_DisposesInnerExactlyOnce` starts `Fill` and `Dispose` of one holder at the same time, one million times. With a `Volatile.Write` of the objects in `Fill`, 2593 objects had no disposal (net10.0, x64). With `Interlocked.Exchange`, each object has exactly one disposal.

Tested with the NativeAOT tests of SourceGen.Ioc, net10.0 with `Microsoft.Extensions.DependencyInjection` 10.0.15 and net11.0 with 11.0.0. The services have a tag, so the containers of the test project do not have them.

- `TagTests.AddTestAot_ChainThatAFuncWithArgumentsBuilds_ScopeDisposesTheInnerObjectsAndTheCallerTheOutermostLayer` calls a `Func<int, S>` two times. The disposal of the scope disposes the middle layer and the implementation instance of each call one time. It does not dispose the outermost layers.
- A call of the `Func` after the disposal of the scope throws `ObjectDisposedException`.
