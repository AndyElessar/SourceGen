---
status: accepted
date: 2026-12-14
---

# Language version of the generated code

## Context and problem statement

The specifications did not state which C# version the generated code needs. The carrier type of a module is `public static class {module class name}__IocModuleInfo;`, which needs C# 12. A project for netstandard2.0 uses C# 7.3 by default. Thus such a module would not compile.

The `SourceGen.Ioc` library targets only .NET 10 and later. The default language version of these target frameworks is C# 14 (.NET 10) or C# 15 (.NET 11). A project for netstandard2.0 cannot reference the library.

## Decision outcome

- The generated code MUST compile with C# 13 and later. [SPEC](../../spec/SPEC.spec.md), "Language version of the generated code", lists the features that set the limit.
- A test of the generator compiles the module output, the container, and the service collection extension with C# 13 (`LanguageVersionTests`). The other tests use the preview version.
- The carrier type keeps its form `public static class {module class name}__IocModuleInfo;`.
- When a project sets a lower language version, the generator reports no diagnostic. The compiler reports the error. This agrees with the [constitution](../../Constitution.md#7-diagnostic-policy), "Diagnostic policy": the generator reports no diagnostic for errors that the C# compiler reports.

### Consequences

- Good: the generated code can use the features of C# 13, such as `params ReadOnlySpan<T>` and `System.Threading.Lock`. These features remove allocations and are faster.
- Good: the projects that the library supports compile the generated code with their default language version.
- Bad: a project that sets a language version lower than C# 13 gets compile errors in the generated files. The error tells the version that the project needs.

## Rejected options

- **Write the carrier type as `public static class {module class name}__IocModuleInfo { }`.** The module output would then need a lower version. But the library does not support the target frameworks whose default version is lower, and the outputs would have different limits to record.
- **Report a diagnostic when the language version is lower than C# 13.** The compiler already reports the feature and the version that it needs. A diagnostic of the generator would repeat that error.

## Evidence

A build of the test project `SourceGen.Ioc.TestAot` for net10.0 with `LangVersion` from 9 to 14 (.NET SDK 11.0.101) gave these errors in the generated files:

| `LangVersion` | Errors in the generated files |
| --- | --- |
| 14, 13 | None |
| 12, 11, 10 | `CS9202`, `CS9058` or `CS8936` for `params ReadOnlySpan<string>` of the service collection extension; `CS8703` for the implementation of a partial property |
| 9 | Also `CS8773` for the file-scoped namespace |

- With 13, the build reported an error in a method body of the user code (`CS9260`). Thus the compiler also checked the method bodies of the generated code, and they had no error.
- With 12 and lower, the build reported no error in a method body of the generated code. The generated code has many `lock` statements on a `System.Threading.Lock` field. Thus the table is not complete for these versions.
- A separate net10.0 project tested a `lock` statement on a `System.Threading.Lock` field. It reports `CS8936` with `LangVersion` 10 and `CS9202` with 12. It compiles with 13.
- The module output was not compiled with a lower version, because `SourceGen.Ioc.TestAot` has no module.
