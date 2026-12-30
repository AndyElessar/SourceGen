---
status: accepted
date: 2026-12-15
---

# Internal types and members of a friend assembly

## Context and problem statement

The analysis model said that `InternalsVisibleTo` has no effect. An internal type of another assembly was always inaccessible. When an imported module brought such a type, the composition root erased it to `object`. It got the `Type` and the wrappers of that type from the entries of the module.

The composition root also writes the types of its own registrations. A registration of the composition root can use an internal type of another assembly through `InternalsVisibleTo`. Then one type had two forms:

- An imported definition and a registration of the composition root used the same internal type of a module. The container erased the type everywhere, also in the code of its own registration. The module had no type entry for that use, so the generator threw an exception.
- Closing did not close an open registration with an internal type of a friend assembly. It reported `SGIOC405`, but the composition root could write that type.

The injected members and the marked constructors of a type of another assembly had a similar problem. A DLL reference does not load the private members, and it loads the internal members only with `InternalsVisibleTo`. A project reference in the IDE gives all members.

The generator injected each member that it found. Thus the two builds injected different members. In the IDE, the generated code also assigned private members and internal members without `InternalsVisibleTo`. Constructor selection had the same difference for a constructor with `[IocInject]`.

## Decision outcome

- A composition root can write a type when it can write each node of the type. See [Analysis model](../../spec/Analysis.Model.spec.md#accessibility), "Accessibility". A node is writable in these cases:
  - It is accessible.
  - It is a type of the assembly of the composition root.
  - It is a type of another assembly that gives `InternalsVisibleTo` to the composition root. The type and each of its outer types must be `public`, `internal` or `protected internal`.
- The composition root does not erase a type that it can write. It writes the type, it uses `typeof`, and it creates the wrappers itself. When an entry returns `object` for such a type, the composition root casts the result.
- Closing uses the same rule. `SGIOC405` occurs only for a type argument that the composition root cannot write.
- The importer builds an inaccessible node of a friend assembly again from its symbol, as it does for an accessible node. Thus the node is equal to the same type in the registrations of the composition root.
- The signatures of the module output use only accessible types. The body of an entry can write a type through `InternalsVisibleTo`, as the other code of the module can. The module does not output a derived registration whose type arguments it can write only through `InternalsVisibleTo`. The assembly view of the module still closes open registrations with such types, so the closing can reach more derived registrations. The module outputs those by the usual rules.
- For a type of another assembly, the generator ignores each member that a DLL reference does not give. These are the private members, and the internal and `private protected` members without `InternalsVisibleTo`. It reports no diagnostic. It injects the other members as usual, and the compiler reports a member that the current compilation cannot access, such as a protected member. Constructor selection ignores the same constructors. See [Annotations](../../spec/Annotations.spec.md#types-that-the-user-owns), "Types that the user owns".

### Consequences

- Good: one type has one form in the generated code of a composition root. The exception for the missing type entry does not occur.
- Good: a friend assembly, such as a test project, can close the open registrations of a module with internal types of that module.
- Good: the composition root calls fewer entries for a friend module. `typeof` replaces the call of a type entry.
- Good: a DLL reference and a project reference inject the same members and select the same constructor.
- Bad: the importer needs the symbol of an inaccessible node of a friend assembly. When it cannot resolve the symbol, the node stays inaccessible and the composition root erases it.
- Bad: the module output and the composition root follow different rules.
- Bad: the generator ignores a private member of another assembly, and an internal member without `InternalsVisibleTo`. It reports no diagnostic, so the user sees no message when such a member is not injected.

## Rejected options

- **`InternalsVisibleTo` has no effect.** This was the previous rule. A registration of the composition root can still use an internal type of a friend assembly, because the compiler allows it. Thus the conflict between the two forms of one type stays. To remove it, the generator would have to erase the type also in the code of the registrations of the composition root.
- **Erase only the types that an import brings.** The form of a type would then depend on the place where it occurs. A registration of the composition root can depend on a service of a module, and the reverse. Each such dependency would need a conversion between the two forms.
- **The module output also uses `InternalsVisibleTo`.** A module that gets the internals of another module could then close an open registration of that module with its internal types. The module output does not need `InternalsVisibleTo` for a derived registration that has an inaccessible node of an imported module. Its entries call the entries of that module (see [ADR IocRewrite/0002](0002_CrossAssemblyComposition.md)). A derived registration whose type arguments the module can write only through `InternalsVisibleTo` stays out of the module output.
- **Inject each member that the symbols give.** The result depends on the kind of reference. With a project reference, the generated code does not compile.
- **Ignore each member that the current compilation cannot access.** The generator would then skip a protected member of another assembly, and the user would get no message. The [constitution](../../Constitution.md#7-diagnostic-policy), "Diagnostic policy", leaves the errors that the compiler reports to the compiler.
- **Report a diagnostic for a member that a DLL reference does not give.** A DLL reference does not load such a member, so the diagnostic would occur only in the IDE.

## Evidence

Tested with Microsoft.CodeAnalysis 5.12.0 (unit tests `TypeRefTests`, `ImportedInaccessibleTypeTests`, `UnwritableClosingTests`):

- `IAssemblySymbol.GivesAccessTo` is true for a metadata reference with `[InternalsVisibleTo]` for the compilation.
- With the default `MetadataImportOptions.Public`, the importer finds an internal type, an internal nested type and a `protected internal` nested type of such an assembly by its metadata name.
- The generated code of the container and of the service collection extension compiles when it writes these types and casts the results of the entries.
- With a DLL reference, Roslyn loads the protected members of a type, but not its private members. It loads the internal members only with `InternalsVisibleTo`. A project reference (`CompilationReference`) gives all members. With the rule above, both references give the same injected members (`MemberInjectionTests`, `InjectMemberTests`). A protected member gives `CS0122` in both builds. The same holds for the constructors with `[IocInject]`.
