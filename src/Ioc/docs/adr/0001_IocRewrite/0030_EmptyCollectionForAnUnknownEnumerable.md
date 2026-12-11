---
status: accepted
date: 2026-12-12
---

# An unknown `IEnumerable<T>` gets an empty collection

## Context and problem statement

A request by `Type` can ask a container for an `IEnumerable<T>` that it does not know: `T` has no registration, and no demand for the collection exists at compile time. The usual source is code that the generator does not see, for example a library that calls `sp.GetServices<IPlugin>()`.

MS.DI answers each such request with an empty collection. A container without a fallback provider returned `null`, so `sp.GetServices<T>()` threw `InvalidOperationException`. This was a documented difference of the constitution. The failure occurs only at run time, in code that the user cannot change. The user can add `IocDiscoverAttribute` for the collection, but only when the user knows each `T` that the library asks for.

The first decision kept one rule: the container answers only for types that it knows at compile time (see [Container disposal and fallback](0006_ContainerDisposalAndFallback.md)). An empty array needs `Array.CreateInstance`, which is reflection.

## Decision outcome

A container without a fallback provider gives the result of MS.DI for an `IEnumerable<T>` that its lookup tables do not have:

- The result is an empty array of `T`. This applies to a request without a key and to a request with each key, also `KeyedService.AnyKey`.
- `IsService` and `IsKeyedService` return `true` for each closed `IEnumerable<T>`.
- `T` can be a value type on a runtime without dynamic code (NativeAOT). The container then throws `InvalidOperationException` with the message of MS.DI. `IsService` still returns `true`, as in MS.DI.
- Only `IEnumerable<T>` has this rule. Another collection type, such as `IReadOnlyList<T>`, has the result of each type that the container does not know. The unbound `IEnumerable<>` has it too.
- A container with a fallback provider does not change: it passes the whole request to the fallback provider.

The generated code creates the array with `Array.CreateInstance(elementType, 0)` in one private method. This is the only use of reflection in the generated code. The method has `[UnconditionalSuppressMessage]` for the NativeAOT warning `IL3050`. The check for a value type makes the suppression correct. Without dynamic code, the method creates an array only for a reference type. All arrays of reference types share one native code.

The constitution no longer lists this difference. A resolve call whose type the generated code cannot name has no special case here. The generator still ignores the call. The container then answers as for each unknown `IEnumerable<T>` (see [A resolve call with a type that the generated code cannot name](0027_ResolveCallWithATypeThatCannotBeNamed.md)).

### Consequences

- Good: a library that calls `GetServices<T>()` for a type without a registration gets an empty collection, as with MS.DI.
- Good: one documented difference less.
- Bad: the generated code has one use of reflection and one suppressed warning. The rule "no reflection" of the container output has this one exception.
- Bad: for a value type, the result depends on the runtime: an empty array with JIT, and an exception with NativeAOT. MS.DI has the same behavior.
- Bad: a collection of an open registration whose closed type no demand asks for is now empty without an error. An example is a library that calls `GetServices<IPipelineBehavior<TRequest, TResponse>>()` with its own type parameters, and the behavior has an open registration. Before this decision the call threw. A container with a fallback provider passes the request to the fallback provider in this case, as before. The user declares the collection with `IocDiscoverAttribute`.
- The added code runs only after a miss of the lookup tables.

## Rejected options

- **Keep `null`.** This was the first decision. It keeps the generated code free of reflection. The failure occurs in code that the user does not own, and the cost of the other choice is small, so the decision changed.
- **Return `null` for a value type.** The code is simpler, and no result depends on the runtime. But the difference from MS.DI then stays for value types. In the test, 4 of 8 requests gave another result than MS.DI, with JIT and with NativeAOT.
- **Create the array for each element type, without the check for a value type.** Under NativeAOT the result then depends on the rest of the program. `int[]` works, because other code uses it. An array of a struct that no code uses in an array throws `NotSupportedException` (missing native code or metadata).
- **Leave the warning `IL3050` in place.** Each NativeAOT publish of a project with such a container would have a warning. The constitution does not allow this.
- **`Array.CreateInstanceFromArrayType`.** It has no warning, but it needs the array type. `Type.MakeArrayType` has the same warning as `Array.CreateInstance`.

## Evidence

Tested with .NET SDK 11.0.101, on net10.0 with `Microsoft.Extensions.DependencyInjection` 10.0.15 and on net11.0 with 11.0.0. The results are the same on both. "JIT" is a run with dynamic code. "NativeAOT" is a published executable, where `RuntimeFeature.IsDynamicCodeSupported` is `false`.

MS.DI, for a type without a registration:

| Request | JIT | NativeAOT |
| --- | --- | --- |
| `GetService(typeof(IEnumerable<T>))`, `T` is a reference type | Empty array of `T` | Empty array of `T` |
| The same, `T` is a value type (`int`, a struct) | Empty array of `T` | `InvalidOperationException`: "Unable to create an Enumerable service of type '{T}' because it is a ValueType. Native code to support creating Enumerable services might not be available with native AOT." |
| `GetKeyedService(typeof(IEnumerable<T>), key)`, with a key, `KeyedService.AnyKey`, or `null` | The same as without a key | The same as without a key |
| `IsService` and `IsKeyedService` for a closed `IEnumerable<T>`, each key, also a value type | `true` | `true` |
| `IReadOnlyList<T>`, and the unbound `IEnumerable<>` | `null`, and `IsService` is `false` | The same |

`Array.CreateInstance(elementType, 0)` with an element type that is known only at run time:

- The build and the NativeAOT publish report `IL3050`. With `[UnconditionalSuppressMessage("AotAnalysis", "IL3050:RequiresDynamicCode")]` on the method, they report nothing.
- Under NativeAOT, the call always creates an array of a reference type. This includes an interface without an implementation, a closed generic interface, and a type that the program names only in a `typeof`.
- Under NativeAOT, the call creates an array of a value type only when other code of the program uses that array type. If not, the call throws `NotSupportedException`.
- A method with the check for a value type gave the result of MS.DI for 8 of 8 requests, with JIT and with NativeAOT.

The NativeAOT tests of the generator check a generated container without a fallback provider: a reference type, each key, `IsService`, another collection type, and a value type. The publish has no warning.

Not tested: a runtime with JIT that has dynamic code disabled by a feature switch.
