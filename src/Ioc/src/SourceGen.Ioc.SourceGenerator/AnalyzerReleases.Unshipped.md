### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SGIOC001 | SourceGen.Ioc | Error | Inconsistent registration settings
SGIOC002 | SourceGen.Ioc | Error | Constructor cannot be determined
SGIOC003 | SourceGen.Ioc | Error | Invalid implementation type
SGIOC004 | SourceGen.Ioc | Error | Invalid service type
SGIOC005 | SourceGen.Ioc | Error | Nested open generic is not supported
SGIOC006 | SourceGen.Ioc | Error | Wrapper type cannot be registered
SGIOC007 | SourceGen.Ioc | Error | AnyKey cannot be used here
SGIOC008 | SourceGen.Ioc | Error | Batch implementation does not implement service type
SGIOC009 | SourceGen.Ioc | Error | Generic factory cannot specify ServiceTypes
SGIOC010 | SourceGen.Ioc | Error | nameof refers to overloaded members
SGIOC011 | SourceGen.Ioc | Error | nameof target not found
SGIOC012 | SourceGen.Ioc | Error | Decorator applies to no service type
SGIOC013 | SourceGen.Ioc | Error | Decorator has multiple inner parameters
SGIOC014 | SourceGen.Ioc | Error | Decorator type parameter cannot be inferred
SGIOC015 | SourceGen.Ioc | Error | Decorators require a service type
SGIOC016 | SourceGen.Ioc | Error | Invalid injection method
SGIOC017 | SourceGen.Ioc | Error | LookupMode conflicts with Key
SGIOC018 | SourceGen.Ioc | Error | Conflicting key annotations
SGIOC019 | SourceGen.Ioc | Error | Key specified on constructor or method
SGIOC020 | SourceGen.Ioc | Error | IocInjectMember key on method
SGIOC021 | SourceGen.Ioc | Error | IocInjectMember without registration in scope
SGIOC022 | SourceGen.Ioc | Error | Unsupported key value
SGIOC023 | SourceGen.Ioc | Error | ServiceKey on non-keyed registration
SGIOC024 | SourceGen.Ioc | Error | Member has two injection settings
SGIOC025 | SourceGen.Ioc | Error | Attribute on a class that is neither module nor container
SGIOC026 | SourceGen.Ioc | Error | Invalid factory or instance member
SGIOC027 | SourceGen.Ioc | Error | Undefined enum value
SGIOC101 | SourceGen.Ioc | Error | ExplicitOnly with IncludeTags
SGIOC102 | SourceGen.Ioc | Error | Module is an ExplicitOnly container
SGIOC103 | SourceGen.Ioc | Error | Multiple modules in one assembly
SGIOC104 | SourceGen.Ioc | Error | Import of the module of its own assembly
SGIOC105 | SourceGen.Ioc | Error | Inaccessible key in module output
SGIOC106 | SourceGen.Ioc | Error | Inaccessible constraint in module output
SGIOC107 | SourceGen.Ioc | Error | Unsupported module or container class
SGIOC108 | SourceGen.Ioc | Error | Invalid Add method name
SGIOC109 | SourceGen.Ioc | Error | Undefined container option value
SGIOC201 | SourceGen.Ioc | Error | Module information is missing
SGIOC202 | SourceGen.Ioc | Error | Unrecognized module information version
SGIOC203 | SourceGen.Ioc | Error | Circular module import
SGIOC204 | SourceGen.Ioc | Error | Missing assembly reference
SGIOC205 | SourceGen.Ioc | Error | Registration declared in multiple assemblies
SGIOC206 | SourceGen.Ioc | Error | Malformed module information
SGIOC207 | SourceGen.Ioc | Error | Ambiguous assembly name
SGIOC301 | SourceGen.Ioc | Error | Circular dependency
SGIOC302 | SourceGen.Ioc | Error | Captive dependency
SGIOC303 | SourceGen.Ioc | Error | Asynchronous service injected synchronously
SGIOC304 | SourceGen.Ioc | Error | Unsupported wrapper combination
SGIOC305 | SourceGen.Ioc | Error | Invalid Func with arguments
SGIOC306 | SourceGen.Ioc | Error | Infinitely recursive generic
SGIOC401 | SourceGen.Ioc | Error | Ambiguous dependency
SGIOC402 | SourceGen.Ioc | Error | Missing dependency
SGIOC403 | SourceGen.Ioc | Error | Disposable Transient
SGIOC404 | SourceGen.Ioc | Error | Duplicate dictionary key
SGIOC405 | SourceGen.Ioc | Error | Open generic cannot be closed here
SGIOC501 | SourceGen.Ioc | Info | Dependency resolved from the fallback provider
SGIOC502 | SourceGen.Ioc | Warning | Singleton holds a transient service
SGIOC503 | SourceGen.Ioc | Warning | Scoped service holds a transient service
SGIOC504 | SourceGen.Ioc | Warning | Ambiguous registrations in Add method
SGIOC505 | SourceGen.Ioc | Warning | Key can match only at run time
SGIOC506 | SourceGen.Ioc | Warning | Open registration without a demand
SGIOC507 | SourceGen.Ioc | Warning | Resolve call that no output generates
SGIOC508 | SourceGen.Ioc | Warning | IocDiscover that no output generates
