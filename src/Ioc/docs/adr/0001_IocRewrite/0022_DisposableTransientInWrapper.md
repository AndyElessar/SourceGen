---
status: accepted
date: 2026-12-07
---

# A wrapper resolves a disposable Transient through a holder

## Context and problem statement

The service collection extension registers `Lazy<S>` and `Func<S>` for a dependency site that asks for them. It also builds a `KeyValuePair<TKey, S>`, a collection of pairs, and a dictionary. For a Transient `S`, the generated code created the object inside these types with a direct call of the creation method.

MS.DI tracks only an object that a factory delegate returns. An object that the generated code creates inside a `Lazy<S>` or a `Func<S>` is not the return value of a factory delegate. Thus MS.DI did not dispose it (see [Evidence](#evidence)). The scope disposed the object of a direct resolution of the same `S`. A user who changes a dependency from `S` to `Func<S>` does not expect that the disposal stops.

The constitution says that the service collection extension allows a disposable Transient and that MS.DI disposes it.

## Decision outcome

When the object of a Transient `S` can be disposable, the generated code resolves it through a holder:

- The generated code registers a Transient `IocHolder<S>` with a private key. The factory delegate of the holder is the same expression as the registration of `S`: the outermost layer of the decorator chain, or the instance.
- A `Lazy<S>`, a `Func<S>`, a `KeyValuePair`, a collection of pairs, and a dictionary take the object from this holder.
- MS.DI tracks the holder, and the holder disposes the object one time.

"Can be disposable" means that the type is disposable, or that a factory does not show the type at compile time. A Transient that is not disposable has no holder, and the generated code creates it directly.

`Func<A..., S>` does not use the holder. Its caller supplies arguments and disposes the instance, as before.

### Consequences

- Good: the scope that resolved the wrapper disposes a disposable Transient one time, as it does for a direct resolution.
- Good: the holder is the only type that is responsible for disposal, as for Singleton and Scoped.
- Bad: each object that a wrapper creates for a disposable Transient has one more allocation, the holder.
- Bad: MS.DI keeps each holder until the disposal of the scope that resolved the wrapper. A `Func<S>` that a long scope or the root provider calls many times collects the objects until that disposal. MS.DI does the same for a disposable Transient that it resolves directly.
- Bad: after the disposal of that scope, a wrapper of a disposable Transient throws `ObjectDisposedException`, because it resolves the holder from the provider. A wrapper of a Transient that is not disposable still creates an instance.

## Rejected options

- **The caller disposes the object, as for `Func<A..., S>`.** The disposal then depends on how the dependency site asks for `S`. The constitution says that MS.DI disposes a disposable Transient in this output.
- **Register `S` itself with the private key.** MS.DI then tracks the object without a holder. But MS.DI includes each keyed registration of `S` in the result of `GetKeyedServices<S>(KeyedService.AnyKey)`, so the result would have one more object for each private key. The holder type keeps the registration out of that result, as for the holder of a Singleton or Scoped instance.
- **Resolve `S` from the provider with its own key.** With more than one candidate, MS.DI takes the last registration. A wrapper must point to one closed definition.

## Evidence

Tested with the NativeAOT tests of SourceGen.Ioc, net10.0 with `Microsoft.Extensions.DependencyInjection` 10.0.15 and net11.0 with 11.0.0.

- Before the change, `ServiceCollectionExtensionTests.AddTestAot_TransientCreatedByALazyOrAFunc_IsDisposedWithTheScope` failed. The scope disposed the object of a Transient factory that a direct resolution created. It did not dispose the object that `Lazy<S>.Value` created.
- After the change, the same test passes. The scope disposes the objects that a `Lazy<S>`, a `Func<S>` (two calls), a `KeyValuePair`, and a dictionary created. A call of the `Func<S>` after the disposal throws `ObjectDisposedException`.

A container reports a disposable Transient of an implementation type as an error. The services of the tests below have a tag, so the containers of the test project do not have them. `TagTests` of the service collection extension, with the same packages:

- A Transient decorator chain with a disposable outermost layer, a disposable middle layer, and a disposable implementation instance. For a direct resolution, the scope disposes the outermost layer, the middle layer, and the implementation instance, in this sequence, one time each.
- The same chain through `Lazy<S>` and `Func<S>` (two calls): the scope disposes each of the nine objects one time.
- A Transient that implements only `IAsyncDisposable`, through `Func<S>` (two calls): `DisposeAsync` of the scope disposes each object one time.
