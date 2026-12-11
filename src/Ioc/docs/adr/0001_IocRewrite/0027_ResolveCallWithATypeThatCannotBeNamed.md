---
status: accepted
date: 2026-12-10
---

# A resolve call with a type that the generated code cannot name

## Context and problem statement

A resolve call that is visible in source is a demand. The generated code is in a file of its own. It cannot name a `file` type, or a `private` or `protected` nested type. A call in the class that owns such a type is valid code:

```csharp
public class OrderService(IServiceProvider sp)
{
    private sealed class Marker;
    private sealed class Handler;

    void Run()
    {
        sp.GetRequiredService<ILogger<Marker>>();
        sp.GetServices<Handler>();
    }
}
```

A `GetServices<T>()` call that is visible at compile time always had a resolver, also when `T` has no registration. For `Handler` above, that resolver does not compile (CS0122), and the user has no registration to correct. The first implementation ignored each call with such a type. The user did not accept a rule that ignores a call silently when a registration matches it.

## Decision outcome

- A view generates for a resolve call with such a type only when the view has a registration of the core service type of the call. The generated code then names the type because of the registration, and the C# compiler reports the error. This is the same result as for a dependency site.
- Without such a registration, the generator ignores the call. The call then gives no resolver for an empty collection and no wrapper around the fallback provider. The container answers the request as it answers each request by `Type` for a type that it does not know.
- For a `file` type, the compile error in the generated file does not show the cause. When closing derives a registration for the call from an open registration, the generator reports `SGIOC004` at the type of the call. The check uses the open registrations of the assembly view and of each `ExplicitOnly` container, and it checks the generic constraints.
- The type without a name in the generated code must be a part of the core service type. In another part of the requested type, no registration names it, and the generator ignores the call.
- A constant key whose type the generated code cannot name gives the key mode all keyed.
- `IocDiscoverAttribute` is an explicit setting and has a different rule: the generator generates as usual, and it reports `SGIOC004` for a `file` type.

### Consequences

- Good: a valid call that has nothing to do with the generated container does not break the build.
- Good: a call that would close an open registration is not lost silently. The user gets a compile error or `SGIOC004`.
- An ignored `sp.GetServices<T>()` call still gets an empty collection from the container: a container without a fallback provider answers each unknown `IEnumerable<T>` with an empty array (see [An unknown `IEnumerable<T>` gets an empty collection](0030_EmptyCollectionForAnUnknownEnumerable.md)). An ignored call for a wrapper type gets `null`.
- Bad: the check for a `file` type reads the compilation in the diagnostics output, to check the generic constraints. It does this only when a resolve call uses a `file` type.

## Rejected options

- **Ignore each call with such a type.** A call that would close an open registration then fails only at run time.
- **Generate for each call.** A call that matches no registration, for example `sp.GetServices<Handler>()` on a provider of MS.DI, then breaks the build with an error in the generated file.
- **Keep the call ignored and report a warning when a registration matches.** Each view would then need the position of each resolve call in its diagnostics pipeline.

## Evidence

The tests of the generator check each rule (`ResolveCallTests`, `DiscoverTests`). The ignored calls compile. A `private` type that an open registration matches gives a compile error in the generated code. A `file` type that an open registration matches gives `SGIOC004`.
