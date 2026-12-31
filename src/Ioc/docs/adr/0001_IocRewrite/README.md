---
status: open
date: 2026-11-23
---

# Rewrite of SourceGen.Ioc

This document is the entry point of the ADR set of the rewrite, the folder `0001_IocRewrite`. It gives the background and the goal that all ADRs of the set share, and it links to each of them. Other documents refer to an ADR of the set as `IocRewrite/NNNN`, for example `IocRewrite/0016`. The set is open while the rewrite goes on, so its ADRs are edited in place when a decision changes (see [IocRewrite/0010](0010_DesignDocumentLayout.md)).

## Context and problem statement

The previous design of SourceGen.Ioc had two problems.

It was not explicit, and it was hard to use:

- Many settings worked through default values. A user could not see from a registration which lifetime, service types, or key applied.
- One set of attributes mixed three different things: registration of an implementation type, registration of a factory method, and registration of an instance. The meaning of a property depended on which of the three the attribute described.

It became hard to maintain:

- As features were added, many situations appeared that the first design did not consider.
- Those situations caused many bugs. Each fix made the next one harder, because the fixes worked around the design and did not change it.

## Decision drivers

- A user must be able to read a registration and know what it does.
- The limits and the supported range must be stated before the code is written.
- Each difference from `Microsoft.Extensions.DependencyInjection` (MS.DI) must be recorded.
- A rule must have one implementation, so that two code paths cannot disagree.

## Decision outcome

SourceGen.Ioc is rewritten. The rewrite does not keep compatibility with the previous version.

The goal of the rewrite is to:

1. Design the way of use again, so that every setting is explicit.
2. Define the limits and the supported range clearly.
3. Record the differences from MS.DI.
4. Avoid the confusion and the maintenance problems of the previous design.

The [constitution](../../Constitution.md) holds the principles, the scope and limits, and the documented differences that follow from this goal. The [specifications](../../spec/SPEC.spec.md) hold the behavior.

### Decisions of this set

| ADR | Topic |
| --- | --- |
| [0001](0001_DiagnosticsByGenerator.md) | The generator reports diagnostics. Levels and numbering of diagnostics. |
| [0002](0002_CrossAssemblyComposition.md) | Modules, module info, entries, and the JSON reader and writer. |
| [0003](0003_GenericsAndConstraints.md) | Open generics and the check of generic constraints. |
| [0004](0004_RegistrationRules.md) | Constructor selection, the inner parameter of a decorator, and registrations that are refused. |
| [0005](0005_LifetimeAndThreadSafety.md) | Rules between lifetimes, thread safety strategies, root and scope. |
| [0006](0006_ContainerDisposalAndFallback.md) | Disposal in the container and the fallback provider. |
| [0007](0007_ServiceCollectionExtensionGeneration.md) | Generation of the service collection extension. |
| [0008](0008_HoldersAndAsyncServices.md) | Holders, asynchronous services, and failure during creation in the service collection extension and the container. |
| [0009](0009_RemovedFeatures.md) | Features of the previous version that the rewrite removes. |
| [0010](0010_DesignDocumentLayout.md) | Layout and rules of the design documents. |
| [0011](0011_ImplicitRulesInConstitution.md) | Initializers and the `object` key type in the list of implicit rules of the constitution. |
| [0012](0012_ServiceCollectionExtensionWrapperWithoutCandidate.md) | A wrapper of a service that the service collection extension does not register. |
| [0013](0013_CompositionRootAndServiceCollectionExtension.md) | The terms "composition root" and "service collection extension". |
| [0014](0014_CycleReportForEachComponent.md) | One report of a circular dependency for each strongly connected component. |
| [0015](0015_ContainerClassIsNotAService.md) | A container class cannot be registered as a service. |
| [0016](0016_OptionalDependencies.md) | Which dependencies are optional: only an explicit default value or a real initializer, not a nullable annotation. A partial accessor is the exception. |
| [0017](0017_FallbackInterfacesAsServices.md) | The container gets `IServiceProviderIsService` and `IServiceProviderIsKeyedService` from the fallback provider as services. |
| [0018](0018_NoAnyKeyRegistration.md) | A registration cannot use `KeyedService.AnyKey` as its key. A documented difference of the constitution. |
| [0019](0019_KeyMatchesOnlyAtRunTime.md) | A key of a dependency site that can be equal to a registered key only at run time is a warning (`SGIOC505`). The container keeps the match by compile-time identity. |
| [0020](0020_CreationFailureAtDisposal.md) | Disposal does not read the exception of an asynchronous creation that failed before disposal started. The caller that got the task awaits it. The container observes the failure of each cached task that is not complete when its disposal starts. A resolver that stores a task after disposal started observes it itself. In the service collection extension, each holder of a task asks its provider when the task fails, so the rule is the same. |
| [0021](0021_NullFromFactoryThrows.md) | A factory that returns `null`, or an instance member that is `null`, throws. A documented difference of the constitution. |
| [0022](0022_DisposableTransientInWrapper.md) | In the service collection extension, a wrapper type resolves a disposable Transient through a holder, so that MS.DI disposes it. |
| [0023](0023_HolderOfAChainFromAFuncWithArguments.md) | In the service collection extension, an empty holder that MS.DI tracks takes the middle layers and the implementation instance of a decorator chain that a `Func<A..., S>` builds. |
| [0024](0024_ClosingReadsTheCompilation.md) | Closing reads the compilation for the check of generic constraints, only when an open registration of the assembly has a constraint. No symbol leaves the closing step. |
| [0025](0025_InfiniteRecursionNeedsTwoGrowths.md) | `SGIOC306` needs two growths of the type argument at one position on the derivation chain. One growth can be the last step before a fixed point. |
| [0026](0026_DiscoverHasNoRegistrationScope.md) | `IocDiscoverAttribute` is a demand and has no registration scope. On each target it is a demand of the whole assembly, the same as a resolve call. |
| [0027](0027_ResolveCallWithATypeThatCannotBeNamed.md) | A resolve call with a type that the generated code cannot name is a demand only in a view that has a registration of its core service type. A `file` type that an open registration matches is `SGIOC004`. |
| [0028](0028_ConcreteRegistrationAndInfiniteRecursion.md) | In closing, suppression comes before the check of infinite recursion. A concrete registration with a different construction (a factory, an instance, another class) ends an infinitely recursive chain. |
| [0029](0029_DecoratorMappingForEachClosedDefinition.md) | The generator decides the mapping of a decorator for each closed definition, so a closed decorator can sit on an open registration. The checks `SGIOC012` to `SGIOC014` stay at the definition level. |
| [0030](0030_EmptyCollectionForAnUnknownEnumerable.md) | A container without a fallback provider answers an `IEnumerable<T>` that it does not know with an empty array, as MS.DI does. The generated code has one use of `Array.CreateInstance`, with the NativeAOT warning suppressed. |
| [0031](0031_AnyKeyForACollectionOrADictionary.md) | A request by `Type` with `KeyedService.AnyKey` for a collection or a dictionary gets the content of all keyed registrations. In the service collection extension, only an `IEnumerable<T>` can do this, and another type throws. A documented difference of the constitution. A collection of `Task<S>` is complete only for the assembly view. |
| [0032](0032_ImportProblemsInEachRegistrationScope.md) | No registration scope can import the module of its own assembly (`SGIOC104`). Each import problem is reported one time for each registration scope that it affects. |
| [0033](0033_StandInOfAnErasedTask.md) | The module gives a type entry and a wrapper entry for `IocTask<S>` of an inaccessible asynchronous service type. The service collection extension registers the stand-in by that `Type` and reads the task through `IIocTask`. |
| [0034](0034_LanguageVersionOfTheGeneratedCode.md) | The generated code must compile with C# 13 and later. The carrier type keeps the form `public static class {module class name}__IocModuleInfo;`. The generator reports no diagnostic for a lower language version. |
| [0035](0035_InternalsVisibleTo.md) | A composition root writes an internal type of an assembly that gives it `InternalsVisibleTo`. It does not erase that type, and closing can use it. The signatures of the module output do not use it. The generator ignores a member or a constructor of another assembly that a DLL reference does not give. |
| [0036](0036_CachedTaskOfAServiceTypeAfterDisposal.md) | A lock protects the creation of each cached `Task<S>` of an asynchronous closed definition. The disposal removes a cached `Task<S>` when it disposes its result: the outermost layer of the chain, or the instance. A resolver that stores a new task after the disposal starts removes the task and does not throw. |
| [0037](0037_SameTaskOfAServiceTypeInAScope.md) | In the service collection extension, a Singleton or Scoped asynchronous closed definition registers a holder of the task for each service type whose `Task<S>` is not the task of the owner. The stand-in and the wrappers of `Task<S>` read it, so all requests in one scope get the same `Task<S>`. |
| [0038](0038_DiscoveryThatGivesNothing.md) | The generator reports a Warning for an open registration of the assembly that no demand matches (`SGIOC506`), for a resolve call that an output view has a candidate for but no output generates (`SGIOC507`), and for an `IocDiscoverAttribute` that no output generates (`SGIOC508`). It checks all output views together and does not report them in a module. |
| [0039](0039_AcceptEntryForAHiddenType.md) | A module gives an accept entry for each internal type in a type argument of a service that it asks for. The composition root closes an open registration with such a type through the accept entry: it generates closing entries of its own, and each one calls the accept entry with a visitor. The generic visitor is not a deferred feature. `SGIOC405` gives the reason when the composition root cannot close. |
| [0040](0040_AnnotationOfATypeParameterForTheTrimmer.md) | A generic entry of a module copies the `DynamicallyAccessedMembersAttribute` of a type parameter of its declaration, takes the annotations of the types of its dependencies, and the module info records the value. `Lazy<T>` of a type parameter gives no annotation: the generic method suppresses the trim warning. A closing through an accept entry that cannot give the annotation to the trimmer reports `SGIOC405`. The constraints `new()`, `struct` and `unmanaged` of a visitor interface give the annotation for the public constructor without parameters. |

### Consequences

- Good: one analysis gives both the generated code and the diagnostics.
- Good: a registration states its lifetime, its service types, and its kind (implementation type, factory, or instance) directly.
- Bad: users of the previous version must change their code. The attributes, the diagnostics, and the generated API are different.
- Bad: some features of the previous version do not exist in the rewrite. See [0009](0009_RemovedFeatures.md).

## Rejected options

- **Continue to repair the previous design.** The bugs came from situations that the design did not consider. More repairs would add more special cases.
- **Rewrite and keep the previous attributes and defaults.** The defaults and the mixed attributes are the cause of the first problem.

## Evidence

No tests apply to this decision. Each ADR of the set lists its own tested facts.
