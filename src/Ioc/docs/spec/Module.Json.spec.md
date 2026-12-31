# Module info JSON

> Parent document: [Constitution](../Constitution.md). If this document and the constitution disagree, the constitution wins.

The key words MUST, MUST NOT, SHOULD, SHOULD NOT, and MAY in this document are to be interpreted as described in BCP 14 (RFC 2119, RFC 8174) when, and only when, they appear in all capitals.

## Overview

This document specifies the JSON string of the module info. [Module output](Module.Output.spec.md) specifies the carrier type that holds the string, the entries that the JSON names, and how the importer uses the JSON.

The module info MUST be self-contained: the importer does not depend on a symbol in the module that it cannot access. For an accessible type, the importer can query the symbol, for example to check a generic constraint.

## Reader and writer

The generator has its own JSON reader and writer. It does not reference `System.Text.Json`. The generator and the CLI share the same source code. Each of them compiles the code as linked source files, so there is no additional DLL.

- Reason: the generator runs in the compiler process of another party. If a DLL that it depends on does not load, the full generation result disappears (`CS8785`). Also, the output MUST be the same bit for bit. It MUST NOT depend on the library version that the host has.
- Both approaches were built as prototypes and compared: the custom reader and writer, which this specification uses, and `System.Text.Json` (tested, see the ADRs).
- The generator converts the argument of the generated attribute to a C# string literal with `SymbolDisplay.FormatLiteral` of Roslyn.

## Write rules

The output MUST be deterministic: the same input gives a string that is the same bit for bit.

- The output contains no whitespace and no line breaks.
- The writer writes the properties in the order of the tables in this document.
- The writer omits a property that is equal to its default value. The writer always writes a property that is marked "Required" in the "Default" column of a table, also when it is an empty array.
- The writer escapes only the characters below in a string. It writes all other characters as they are. This includes all characters at U+007F and above, and paired surrogates.

  | Character | Output |
  | --- | --- |
  | `"`, `\` | `\"`, `\\` |
  | U+0008, U+000C, U+000A, U+000D, U+0009 | `\b`, `\f`, `\n`, `\r`, `\t` |
  | The other characters in U+0000 to U+001F | `\uXXXX`, four upper-case hexadecimal digits |
  | An unpaired surrogate | `\uXXXX`, four upper-case hexadecimal digits. Without the escape, the string is damaged after it goes through metadata (tested, see the ADRs). |

Order:

| List | Order |
| --- | --- |
| `definitions` | The entries with `derived` equal to `true` come first. The others come after them, with no separation between concrete registrations and open registrations. Each group follows steps 2 to 4 of [Ordering](Analysis.Model.spec.md#ordering). |
| `imports`, `serviceTypes` | The type sort key |
| `types` | The type sort key. When the keys are equal, an entry without `definition` comes first. Then the order follows the index in `definition`. Then it follows `decorator`: an entry without it comes first, then by index. |
| `visitors` | The number of items in `types`, then the type sort keys of the items |
| `demands` | The sort key of `type`, then `mode` (`none`, `key`, `allKeyed`), then the canonical form of the key |
| `tags` | Ordinal |
| `typeParameters` | The order of declaration (ordinal position) |
| `constraints` | Special constraints come first, in the order `class`, `struct`, `unmanaged`, `notnull`, `new`, `allowsRefStruct`. Type constraints come after them, by the type sort key. In an accept entry, a class type constraint comes before the other type constraints (see [Accept entries](#accept-entries)). This is the order in the JSON. When the generator generates the `where` clause of an entry, it MUST put the constraints in the order of C# syntax: the primary constraint, then the type constraints with a class type constraint first, then `new()`, then `allows ref struct`. |
| `dependencies` | The parameter order of the entry (the order has meaning) |
| `decorators` | The outermost layer first (the order has meaning) |
| `chains` | The index in `service` |

**Type sort key**: take the canonical string of the type reference (see [Canonical string of a type](Analysis.Model.spec.md#canonical-string-of-a-type)), remove each `[{Assembly}]`, and compare with ordinal comparison. When the results are equal, compare the full canonical strings.

The writer does not sort. `chains` and `types` contain indexes, so the party that builds the model MUST sort before it calculates the indexes.

## Read rules

A read has one of three results: success, unknown version, or format error. The reader does not throw exceptions.

How the reader decides the version:

1. The reader scans the properties of the root object from the start and stops at the first `version`. If the content before it is not valid JSON, or if there is no `version`, the result is a format error.
2. If the value is not a JSON number, has a fraction or an exponent, or is outside the range of `int`, the result is a format error. The value ends at the next `,` or `}`. Any other character there is a format error, so `01` is not read as `0`.
3. If the value is an integer that the importer does not know, the result is unknown version. The generator reports `SGIOC202`, and the diagnostic names the module to rebuild. The importer does not try to be compatible. The reader does not read or check the remaining content, also when a second `version` comes later.
4. If the value is an integer that the importer knows, the reader reads all the content and applies the rules below.

General rules:

- The reader does not depend on the order of the properties.
- The reader ignores a property that it does not know. The value of that property MUST still be valid JSON, and the objects in it MUST NOT have duplicate properties.
- A property of a type reference that does not belong to the form of that reference is handled as an unknown property, and the reader ignores it. Examples are `accessible` on a type parameter and `rank` on a named type.
- The reader accepts an explicit default value (`"accessible":true`, `"rank":1`, `"mode":"none"`). It also accepts `[]` for an array that is marked "Omitted". The writer does not produce them. The only exception is `arguments` of a type reference. An empty array there is a format error, because "omitted" has a different meaning.
- `"key":null` is the same as no `key`.

Each of the cases below is a format error, and the generator reports `SGIOC206`:

- The JSON cannot be parsed.
- A property marked "Required" is missing, or the value of a property is not the JSON type that the table specifies.
- A property appears two times in the same object. This includes a second `version` in the root object.
- An enumeration string is unknown (`kind`, `lifetime`, `mode`, `disposable`, special constraints). Enumeration strings are case-sensitive.
- An explicit `null` appears in a property that the reader knows. Only `key` is an exception. A property that the reader does not know can have the value `null`.
- An index is out of range: `chains[].service`, `chains[].inner`, `types[].definition`, `types[].decorator`, or the `parameter` ordinal of a type parameter (see the table below for the ranges).
- A combination of properties is not valid:
  - A type reference is not exactly one of the three forms. `arguments` is an empty array. `rank` is less than 1. `parameter` is less than 0.
  - The `mode` of a demand is not `"key"` and the demand has `key`, or the `mode` is `"key"` and the demand has no `key`.
  - A key contains a property that is marked "-" for that kind of key.
  - `kind` and `instanceType` do not agree. The form of `id` does not agree with `kind`: the `id` of `implementation` is not a named type, or the `id` of `instance` has `parameters` or `arguments`.
  - The `id` of a factory has an `arity` that is less than 0, or a `refKinds` that does not have one string for each parameter.
  - A type entry has `decorator` and no `definition`.
  - The `types` of an accept entry is an empty array, or it does not have one item for each item of `typeParameters`.
- The nesting depth of the JSON is more than 64 levels. The root object is level 1. Each level of generic arguments in a type reference uses two levels, so a generic type with approximately 28 nested levels is over the limit. The writer does not check this separately. The importer reports such a module info.

Range of the `parameter` ordinal (the ordinal MUST be less than the number of type parameters in the range):

| Location | Range |
| --- | --- |
| The `id` of an instance definition (`type` and `arguments` of a factory), `instanceType`, `serviceTypes`, `dependencies`, the constraints of its type parameters | The `typeParameters` of that instance definition |
| The `parameters` in the `id` of a factory | The type parameters of the method. Their number is `arity`. A derived registration has no `typeParameters`, but its `parameters` keep the types of the open method. |
| The `type` of a decorator, its `dependencies`, the constraints of its type parameters | The `typeParameters` of that decorator |
| The `type` of a type entry | The decorator, when the type entry has `decorator`. If not, the instance definition that `definition` points to. |
| The constraints of the type parameters of an accept entry | The `typeParameters` of that accept entry |
| `imports`, `demands`, the types in a key, the `types` of an accept entry | A type parameter MUST NOT appear |

The reader checks only the structure of the JSON:

- Some rules need an understanding of the types, for example that `wrap` is required when `type` is a wrapper type or `IocTask<X>`. The importer checks these rules when it uses the data. A violation also causes `SGIOC206`. The module info MUST also have a type entry for each type that the importer needs for an instance definition or a demand (see [Which types have a type entry](Module.Output.spec.md#which-types-have-a-type-entry)). A missing type entry also causes `SGIOC206`.
- The reader cannot know which range a `{"parameter": n}` came from. It can only check the ordinal with the table above. If the module puts a type entry on the wrong owner, the reader cannot find the error.

The format version is an integer. It is `1` now. It increases with each incompatible change to the structure of the JSON, to the signature conventions of the entries, or to the semantics of the entries.

## Root object

| Property | Type | Default | Content |
| --- | --- | --- | --- |
| `version` | Number | Required | The format version |
| `imports` | Type[] | `[]` | The module classes that this module imports at assembly scope |
| `demands` | Demand[] | `[]` | The `IocDiscoverAttribute` declarations and the resolve calls of this assembly |
| `definitions` | Instance definition[] | `[]` | The instance definitions of the assembly scope, and the derived registrations that the module closes itself |
| `types` | Type entry[] | `[]` | The types that the composition root cannot write |
| `visitors` | Accept entry[] | `[]` | The accept entries of the hidden types |

## Types

A type is always in a structured form: the type definition, the tree of type arguments, the array dimensions, the type arguments of the containing type, and whether the type is accessible outside the assembly. The module info does not use a single display string for a type. This avoids type parameter substitution on strings.

A type reference (see [Type model](Analysis.Model.spec.md#type-model)) has three forms:

| Form | Property | Default | Content |
| --- | --- | --- | --- |
| Named type | `definition` | Required | The full metadata name, for example ``Mod.Outer`1+Inner`` |
|  | `assembly` | Required | The simple name of the assembly that defines the type in the compilation of the module: `ContainingAssembly.Name` of the symbol. For a type of the base class library, this is the reference assembly of the target framework of the module (for example `System.Runtime` or `netstandard`), not the implementation assembly. |
|  | `accessible` | `true` | Whether this node itself is accessible (type arguments not included) |
|  | `arguments` | Omitted | The flattened type arguments. Omitted means a non-generic type or an unbound generic. It MUST NOT be an empty array. |
| Array | `array` | Required | The element type |
|  | `rank` | `1` | The number of dimensions, 1 at least |
| Type parameter | `parameter` | Required | The ordinal, which starts at 0 |

A type reference MUST be exactly one of the three forms: exactly one of `definition`, `array`, and `parameter` appears.

```jsonc
{ "definition": "Mod.IHandler`1", "assembly": "Mod",
  "arguments": [ { "definition": "Mod.Dto", "assembly": "Mod", "accessible": false } ] }
{ "array": { "parameter": 0 } }
```

## Key

`null` means no key. Each other key is an object.

In the table below, each property that is not marked "-" is required. A property marked "-" MUST NOT appear for that kind of key.

| Property | Value key | Symbol key |
| --- | --- | --- |
| `kind` | `"value"` | `"symbol"` |
| `type` | The type of the value | The type that contains the member |
| `value` | The text of the value (see [Canonical form of a key](Annotations.spec.md#canonical-form-of-a-key)). It is always a JSON string. | - |
| `member` | - | The member name |
| `valueType` | - | The declared type of the member (the key type) |

A key in the module output is always accessible (`SGIOC105`). The importer writes its expression directly: a value key as a literal, an enum as `(global::Ns.Color)2`, and a symbol key as `global::Ns.Keys.Member`.

## Demands

The demand list holds the dependency demands of this assembly that belong to no instance definition: the types that `IocDiscoverAttribute` and resolve calls ask for. With it, the composition root can generate closed generics and wrapper types for the code in the module. The key of each demand is in one of three states: no key, a specified key, or all keyed registrations of that type.

| Property | Default | Content |
| --- | --- | --- |
| `type` | Required | The requested type (it can be a wrapper type) |
| `mode` | `"none"` | `"none"` / `"key"` / `"allKeyed"` |
| `key` | Omitted | Required when `mode` is `"key"`. In the other cases it MUST NOT appear. |

## Instance definitions

| Property | Default | Content |
| --- | --- | --- |
| `kind` | Required | `"implementation"` / `"factory"` / `"instance"` |
| `id` | Required | See below |
| `derived` | `false` | This is a derived registration that the module closes itself (see [Closing entry](Module.Output.spec.md#closing-entry)) |
| `key` | `null` | The key |
| `lifetime` | Required | `"Singleton"` / `"Scoped"` / `"Transient"` |
| `instanceType` | See the content | The return type of the factory (`T` for `Task<T>`), or the type of the instance member. Required when `kind` is `factory` or `instance`. It MUST NOT appear for `implementation`, where the instance type is `id`. |
| `serviceTypes` | `[]` | For `implementation`: the service types other than the implementation type itself. The implementation type itself is implicit and is not in this list. A decorator does not apply to the implementation type itself, so `chains[].service` always has a target. For `factory` and `instance`: all service types, with no implicit entry. When `ServiceTypes` is not set, the list holds the return type of the factory or the type of the instance member. When `ServiceTypes` is set, the list holds the specified types only. |
| `tags` | `[]` | The tags |
| `async` | `false` | Whether the instance itself is asynchronous: the implementation type has an asynchronous injection method, or the factory method returns `Task<T>`. The decorators do not count. Each decorator has its own `async`. The importer decides whether a closed definition is asynchronous after closing (see [Asynchronous classification](Analysis.Model.spec.md#asynchronous-classification)). |
| `disposable` | `"no"` | `"yes"` / `"no"` / `"runtime"` |
| `asyncDisposable` | `"no"` | Same as above |
| `typeParameters` | Omitted | The type parameters and constraints of an open registration |
| `entry` | Required | The method name of the [construction entry](Module.Output.spec.md#construction-entry) |
| `dependencies` | `[]` | The dependencies. Their order is the parameter order of the entry. |
| `decorators` | `[]` | The decorators. The first one is the outermost layer. |

Forms of `id`:

| `kind` | `id` |
| --- | --- |
| `implementation` | The implementation type. For an open registration it is an unbound generic (no `arguments`). |
| `factory` | `{ "type": containing type, "member": method name, "arity": number of type parameters, "parameters": [parameter types], "refKinds": [ref kinds], "arguments": [type arguments] }`. `type` and `member` are required. The default of `arity` is `0`, and it is omitted for a non-generic method. The default of `parameters` is `[]`, and it is omitted when the method has no parameters. `refKinds` has one string for each parameter: `"none"`, `"in"`, `"refReadonly"`, `"ref"`, or `"out"`. It is omitted when all parameters are `"none"`. With these, the `id` has all parts of the identity (see [Identity](Analysis.Model.spec.md#identity) in the analysis model). `arguments` appears only on a derived registration. |
| `instance` | `{ "type": containing type, "member": member name }`. Both are required. |

In an open registration, the types in `serviceTypes`, `instanceType`, and `dependencies` point to `typeParameters` with `{"parameter": n}`.

Disposal kind: `disposable` is for `IDisposable`, and `asyncDisposable` is for `IAsyncDisposable`. Each has one of three states:

| Value | Meaning |
| --- | --- |
| `"yes"` | Dispose |
| `"no"` | No disposal necessary |
| `"runtime"` | Check at run time. This state occurs only for a factory. |

## Type parameters

| Property | Default | Content |
| --- | --- | --- |
| `name` | Required | The declared name. It is used only to show the dependency graph. The generic entries do not use it (see [Type parameters of a generic entry](Module.Output.spec.md#type-parameters-of-a-generic-entry) in Module output). |
| `constraints` | Required | An array. Write `[]` when there are no constraints. A string is a special constraint: `"class"`, `"struct"`, `"unmanaged"`, `"notnull"`, `"new"`, `"allowsRefStruct"`. `unmanaged` includes `struct`, so a type parameter with `"unmanaged"` does not also have `"struct"`. An object is a type constraint. It can use `parameter` to point to a type parameter in the same list. |
| `dynamicallyAccessedMembers` | `0` | An integer: the value of the `DynamicallyAccessedMemberTypes` of the annotation of the type parameter. The annotation is the `DynamicallyAccessedMembersAttribute` on the type parameter, together with the annotations that the types of the dependencies give. `0` is a type parameter without an annotation, and `-1` is `All`. The generic entries have the same annotation (see [Annotation of a type parameter](Module.Output.spec.md#annotation-of-a-type-parameter) in Module output). The writer does not write this property for a type parameter of an accept entry, and the composition root does not use it there. |

## Dependencies

| Property | Default | Content |
| --- | --- | --- |
| `type` | Required | The requested type |
| `name` | Required | The name of the parameter or the member. The diagnostic messages of the importer use it, and a tool uses it to show the dependency graph. |
| `key` | `null` | The key. The module has already replaced `InheritKey` with the key of the instance definition that owns the dependency. |
| `optional` | `false` | Whether the dependency is optional |
| `constructor` | `false` | Whether the dependency is a constructor parameter (used to map `Func<..., T>`) |
| `serviceKey` | `false` | Appears only on a decorator: this parameter has `[ServiceKey]`, and the composition root passes the key of the decorated instance definition |

The `[ServiceKey]` parameters of the instance definition itself are not in `dependencies`. An entry belongs to one instance definition, and the entry supplies the key itself.

## Decorators

| Property | Default | Content |
| --- | --- | --- |
| `type` | Required | The decorator type. A generic decorator is an unbound generic. |
| `typeParameters` | Omitted | The type parameters and constraints of a generic decorator |
| `entry` | Required | The method name of the [decorator entry](Module.Output.spec.md#decorator-entry) |
| `async` | `false` | Whether the decorator has an asynchronous injection method |
| `disposable`, `asyncDisposable` | `"no"` | The disposal kind |
| `dependencies` | Required | All parameters of the constructor (the inner parameter included) and the injected members. Their order is the parameter order of the entry. The types are expressed with the type parameters of the decorator itself. |
| `chains` | Required | The service types that this decorator can apply to |

Each element of `chains` is a parameter that can be the inner parameter for a service type (see [Checks at the definition level](Analysis.Model.spec.md#checks-at-the-definition-level)). One service type can have more than one element:

| Property | Default | Content |
| --- | --- | --- |
| `service` | Required | The index in `serviceTypes` |
| `inner` | Required | The index in `dependencies`: the parameter that can be the inner parameter |

An inner parameter can have a default value. The module then marks its dependency as optional, because the same parameter can be an ordinary dependency on another chain. At the position of the inner parameter, the composition root always passes the inner instance and sets the flag to `true`.

When the composition root closes an instance definition, it decides the mapping of each decorator (see [Mapping for a closed definition](Analysis.Model.spec.md#mapping-for-a-closed-definition)). For each closed service type, it matches the service type against the type of the `inner` dependency of each element of `chains` for that service type. One element at most matches. The match gives the type arguments of the decorator. Then the composition root substitutes those into the `dependencies` of the decorator.

The composition root can also match each closed service type against the `inner` dependencies of all elements of `chains` together. The result is the same. Suppose that the type of a parameter matches a closed service type. Then the parameter can also be the inner parameter of the pattern of that service type. Thus `chains` has an element for this parameter and this pattern.

## Type entries

| Property | Default | Content |
| --- | --- | --- |
| `type` | Required | The inaccessible type |
| `entry` | Required | The name of the entry method that returns `System.Type` |
| `wrap` | Omitted | The method name of the [wrapper entry](Module.Output.spec.md#type-entry-and-wrapper-entry). Required when `type` is a wrapper type or `IocTask<X>`. |
| `definition` | Omitted | The index in `definitions`. Required when `type` contains a type parameter: both entries are generic methods with the same type parameters as that instance definition. |
| `decorator` | Omitted | The index in the `decorators` of the instance definition that `definition` points to. Required when the type parameters in `type` belong to a decorator (they come from a dependency of a generic decorator): the type parameters and constraints of the entry then come from that decorator. |

The `type` of an entry without an owner can have inaccessible nodes of more than one assembly. An example is a type of a derived registration that the module produces when it closes an open registration of an imported module (see [Closing entry](Module.Output.spec.md#closing-entry) in Module output).

The owner of a type entry, and how type entries are matched:

- A type entry belongs to one scope at most. A type entry without type parameters has no owner. In the other cases the owner is one instance definition or one decorator type. One `type` never contains type parameters of two scopes, because the dependencies of a decorator are expressed only with the type parameters of the decorator itself.
- The key for the removal of duplicates is "type + owner", not the type only. `IInternalLog<{parameter 0}>` as a service type of an open registration and as a dependency of a generic decorator gives the same JSON. But the constraints of the entry come from different owners, so there MUST be two type entries.
- When more than one instance definition uses the same decorator type, the generator generates the type entries of its dependencies only once. `definition` and `decorator` point to the first such instance definition in `definitions`.
- How the composition root matches:
  - An entry that belongs to an instance definition: `definition` is equal to the instance definition that the composition root closes, and `type` is structurally equal to the requested type.
  - An entry that belongs to a decorator: `decorators[].type` is equal to the decorator type in use, and `type` is structurally equal to the type of the dependency (expressed with the type parameters of the decorator). The composition root does not compare the index of the instance definition.
  - An entry without an owner: `type` is structurally equal.
- `definition` and `decorator` are structural pointers. The composition root resolves them before it filters tags and applies suppression. The type entry stays valid also when the composition root filters out the instance definition that it points to.
- Type arguments of an entry that belongs to a decorator: the mapping gives them for each chain. When the same decorator applies to more than one service type of the same definition, the composition root calculates each chain separately.

The rules above work when an open registration and a concrete registration share one generic decorator, and the importer uses only the JSON that it reads.

## Accept entries

Each item of `visitors` is one [accept entry](Module.Output.spec.md#accept-entry) with its visitor interface.

| Property | Default | Content |
| --- | --- | --- |
| `types` | Required | The hidden types that the accept entry gives to the visitor, one for each type parameter of `Visit`, by the type sort key |
| `interface` | Required | The name of the visitor interface in `__IocModule` |
| `entry` | Required | The method name of the accept entry |
| `typeParameters` | Required | The type parameters of `Visit` and their constraints (see [Type parameters](#type-parameters)), in the order of `types`. The `name` is the name in the generated interface. A type constraint uses `parameter` where a hidden type of this accept entry occurs. |

```jsonc
{ "types": [ { "definition": "Mod.Order", "assembly": "Mod", "accessible": false } ],
  "interface": "IVisitor_Order", "entry": "Accept_Order",
  "typeParameters": [ { "name": "__T0", "constraints": [ "class", "new" ] } ] }
```

The composition root matches an accept entry by its hidden types: `types` has each type that the closing needs and that the composition root cannot write. The comparison is structural. When more than one accept entry matches, the composition root takes the one with the fewest items in `types`.

The type constraints of an accept entry do not follow the type sort key only: a class type constraint comes before the other type constraints. The composition root keeps the order of the type constraints in the `where` clauses of the methods that it generates. A `where` clause needs the class type first.

A constraint type can be in an assembly that the importer does not reference. This is not an import problem, and the generator does not report `SGIOC204` for it. The composition root cannot use that accept entry: a closing that needs it reports `SGIOC405`.

## Content that is not in the module info

The module info does not contain these items:

- How a Lifetime is implemented (locks, caching, eager resolution).
- The wrapper types and closed generics of accessible types.
- Construction details (which constructor is used, the kinds and order of the injected members, default values).

## Complete example

The first example is the module info of the examples in [Construction entry](Module.Output.spec.md#construction-entry) and [Decorator entry](Module.Output.spec.md#decorator-entry) of the module output. The examples in this document use simplified method names. The real names follow the rules in [Entries](Module.Output.spec.md#entries).

```jsonc
// The JSON on Mod.ModModule__IocModuleInfo (the real output has no whitespace and no comments)
{
  "version": 1,
  "definitions": [
    {
      "kind": "implementation",
      "id": { "definition": "Mod.Handler`1", "assembly": "Mod", "accessible": false },
      "lifetime": "Scoped",
      "serviceTypes": [
        { "definition": "Mod.IHandler`1", "assembly": "Mod", "arguments": [ { "parameter": 0 } ] }
      ],
      "typeParameters": [ { "name": "T", "constraints": [ "class" ] } ],
      "entry": "Create_Handler",
      "dependencies": [
        { "type": { "definition": "Mod.IClock", "assembly": "Mod" }, "name": "clock", "constructor": true }
      ],
      "decorators": [
        {
          "type": { "definition": "Mod.LoggingHandler`1", "assembly": "Mod", "accessible": false },
          "typeParameters": [ { "name": "T", "constraints": [] } ],
          "entry": "Decorate_LoggingHandler",
          "dependencies": [
            { "type": { "definition": "Mod.IHandler`1", "assembly": "Mod", "arguments": [ { "parameter": 0 } ] }, "name": "inner", "constructor": true },
            { "type": { "definition": "Mod.ILogger", "assembly": "Mod" }, "name": "logger", "constructor": true }
          ],
          "chains": [ { "service": 0, "inner": 0 } ]
        }
      ]
    },
    {
      "kind": "implementation",
      "id": { "definition": "Mod.Repo", "assembly": "Mod", "accessible": false },
      "lifetime": "Singleton",
      "serviceTypes": [ { "definition": "Mod.IRepo", "assembly": "Mod", "accessible": false } ],
      "entry": "Create_Repo"
    },
    {
      "kind": "implementation",
      "id": { "definition": "Mod.Service", "assembly": "Mod", "accessible": false },
      "lifetime": "Singleton",
      "serviceTypes": [ { "definition": "Mod.IService", "assembly": "Mod" } ],
      "entry": "Create_Service",
      "dependencies": [
        { "type": { "definition": "Mod.IRepo", "assembly": "Mod", "accessible": false }, "name": "repo", "constructor": true }
      ]
    }
  ],
  "types": [
    { "type": { "definition": "Mod.Handler`1", "assembly": "Mod", "accessible": false, "arguments": [ { "parameter": 0 } ] },
      "entry": "Type_Handler", "definition": 0 },
    { "type": { "definition": "Mod.IRepo", "assembly": "Mod", "accessible": false }, "entry": "Type_IRepo" },
    { "type": { "definition": "Mod.Repo", "assembly": "Mod", "accessible": false }, "entry": "Type_Repo" },
    { "type": { "definition": "Mod.Service", "assembly": "Mod", "accessible": false }, "entry": "Type_Service" }
    // and the IEnumerable<...> of each, with wrap
  ]
}
```

### Example with all features

This example uses each part of the format one time at least. The assembly `Core` contains the module class `Core.CoreModule`. That module registers `Core.ILogger` as a Singleton.

```csharp
#region Define:
namespace Mod;

public static class Keys
{
    // Not const, so a symbol key
    public static readonly string UtcClock = "utc";
}

public interface IEntity;
public interface IClock;
public interface IStore;
public interface IReport;
public interface IHandler<T>;

public sealed class Order : IEntity;

[IocModule]
[IocImportModule(typeof(Core.CoreModule))]
[IocDiscover(typeof(IHandler<Order>), Key = "main")]
[IocInstanceFor(nameof(Clocks.Utc), KeyType = KeyType.Csharp, Key = nameof(Keys.UtcClock))]
public partial class ModModule;

public static class Clocks
{
    public static readonly IClock Utc = new UtcClock();
}

internal sealed class UtcClock : IClock;

[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IStore)])]
public sealed class Store : IStore, IDisposable
{
    public void Dispose() { }
}

// An open registration with a value key, two tags and two decorators. The type is inaccessible
[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IHandler<>)], Key = "main",
    Decorators = [typeof(RetryHandler<>), typeof(LoggingHandler<>)], Tags = ["web", "api"])]
internal sealed class Handler<T>(
    IStore store,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(Keys.UtcClock))] IClock? clock = null) : IHandler<T>
    where T : class, IEntity, new();

public sealed class RetryHandler<T>(IHandler<T> inner) : IHandler<T>;

public sealed class LoggingHandler<T>(Core.ILogger logger, IHandler<T> inner) : IHandler<T>;

internal sealed class Report(Core.ILogger logger) : IReport;

public static class Reports
{
    // Returns Task<T>, so an asynchronous factory of IReport
    [IocFactory(ServiceLifetime.Singleton)]
    public static Task<IReport> CreateAsync(Core.ILogger logger)
        => Task.FromResult<IReport>(new Report(logger));
}
#endregion
```

The JSON on `Mod.ModModule__IocModuleInfo` follows. The real output has no whitespace and no line breaks.

```json
{
  "version": 1,
  "imports": [
    { "definition": "Core.CoreModule", "assembly": "Core" }
  ],
  "demands": [
    {
      "type": {
        "definition": "Mod.IHandler`1", "assembly": "Mod",
        "arguments": [ { "definition": "Mod.Order", "assembly": "Mod" } ]
      },
      "mode": "key",
      "key": { "kind": "value", "type": { "definition": "System.String", "assembly": "System.Runtime" }, "value": "main" }
    }
  ],
  "definitions": [
    {
      "kind": "instance",
      "id": { "type": { "definition": "Mod.Clocks", "assembly": "Mod" }, "member": "Utc" },
      "key": {
        "kind": "symbol",
        "type": { "definition": "Mod.Keys", "assembly": "Mod" },
        "member": "UtcClock",
        "valueType": { "definition": "System.String", "assembly": "System.Runtime" }
      },
      "lifetime": "Singleton",
      "instanceType": { "definition": "Mod.IClock", "assembly": "Mod" },
      "serviceTypes": [ { "definition": "Mod.IClock", "assembly": "Mod" } ],
      "entry": "Create_Clocks_Utc"
    },
    {
      "kind": "implementation",
      "id": { "definition": "Mod.Handler`1", "assembly": "Mod", "accessible": false },
      "key": { "kind": "value", "type": { "definition": "System.String", "assembly": "System.Runtime" }, "value": "main" },
      "lifetime": "Scoped",
      "serviceTypes": [
        { "definition": "Mod.IHandler`1", "assembly": "Mod", "arguments": [ { "parameter": 0 } ] }
      ],
      "tags": [ "api", "web" ],
      "typeParameters": [
        { "name": "T", "constraints": [ "class", "new", { "definition": "Mod.IEntity", "assembly": "Mod" } ] }
      ],
      "entry": "Create_Handler",
      "dependencies": [
        { "type": { "definition": "Mod.IStore", "assembly": "Mod" }, "name": "store", "constructor": true },
        {
          "type": { "definition": "Mod.IClock", "assembly": "Mod" },
          "name": "clock",
          "key": {
            "kind": "symbol",
            "type": { "definition": "Mod.Keys", "assembly": "Mod" },
            "member": "UtcClock",
            "valueType": { "definition": "System.String", "assembly": "System.Runtime" }
          },
          "optional": true,
          "constructor": true
        }
      ],
      "decorators": [
        {
          "type": { "definition": "Mod.RetryHandler`1", "assembly": "Mod" },
          "typeParameters": [ { "name": "T", "constraints": [] } ],
          "entry": "Decorate_RetryHandler",
          "dependencies": [
            { "type": { "definition": "Mod.IHandler`1", "assembly": "Mod", "arguments": [ { "parameter": 0 } ] }, "name": "inner", "constructor": true }
          ],
          "chains": [ { "service": 0, "inner": 0 } ]
        },
        {
          "type": { "definition": "Mod.LoggingHandler`1", "assembly": "Mod" },
          "typeParameters": [ { "name": "T", "constraints": [] } ],
          "entry": "Decorate_LoggingHandler",
          "dependencies": [
            { "type": { "definition": "Core.ILogger", "assembly": "Core" }, "name": "logger", "constructor": true },
            { "type": { "definition": "Mod.IHandler`1", "assembly": "Mod", "arguments": [ { "parameter": 0 } ] }, "name": "inner", "constructor": true }
          ],
          "chains": [ { "service": 0, "inner": 1 } ]
        }
      ]
    },
    {
      "kind": "factory",
      "id": {
        "type": { "definition": "Mod.Reports", "assembly": "Mod" },
        "member": "CreateAsync",
        "parameters": [ { "definition": "Core.ILogger", "assembly": "Core" } ]
      },
      "lifetime": "Singleton",
      "instanceType": { "definition": "Mod.IReport", "assembly": "Mod" },
      "serviceTypes": [ { "definition": "Mod.IReport", "assembly": "Mod" } ],
      "async": true,
      "disposable": "runtime",
      "asyncDisposable": "runtime",
      "entry": "Create_Reports_CreateAsync",
      "dependencies": [
        { "type": { "definition": "Core.ILogger", "assembly": "Core" }, "name": "logger" }
      ]
    },
    {
      "kind": "implementation",
      "id": { "definition": "Mod.Store", "assembly": "Mod" },
      "lifetime": "Singleton",
      "serviceTypes": [ { "definition": "Mod.IStore", "assembly": "Mod" } ],
      "disposable": "yes",
      "entry": "Create_Store"
    }
  ],
  "types": [
    {
      "type": { "definition": "Mod.Handler`1", "assembly": "Mod", "accessible": false, "arguments": [ { "parameter": 0 } ] },
      "entry": "Type_Handler",
      "definition": 1
    },
    {
      "type": {
        "definition": "System.Collections.Generic.IEnumerable`1", "assembly": "System.Runtime",
        "arguments": [
          { "definition": "Mod.Handler`1", "assembly": "Mod", "accessible": false, "arguments": [ { "parameter": 0 } ] }
        ]
      },
      "entry": "Type_IEnumerable_Handler",
      "wrap": "Wrap_IEnumerable_Handler",
      "definition": 1
    }
  ]
}
```

Notes on this output:

- `imports` records only the module class. The definitions of `Core.CoreModule` are not in this JSON.
- The demand comes from `IocDiscoverAttribute`. Its `mode` is `"key"`, so it has a `key`. All type arguments of `IHandler<Order>` are accessible, so the module outputs no derived registration. The composition root closes `Handler<Order>` with the generic entry `Create_Handler`.
- The order of `definitions` follows the sort names: `Mod.Clocks.Utc`, ``Mod.Handler`1``, `Mod.Reports.CreateAsync(...)`, `Mod.Store`. The type entries use the index `1` of `Handler<>` in this order.
- `Keys.UtcClock` is a static field that is not `const`, so it is a symbol key. `"main"` is a value key.
- The source code gives the tags as `web`, `api`. The JSON has them in ordinal order.
- The constraints of `T` are in the order of the JSON: `class`, `new`, then the type constraint `IEntity`. The `where` clause of `Create_Handler` uses the order of C# syntax.
- `clock` has a default value, so its dependency has `optional`. Its key is specified on the parameter.
- `RetryHandler<>` is first in `Decorators`, so it is the outermost layer. The inner parameter of `LoggingHandler<>` is its second constructor parameter, so `inner` is `1`.
- The service type of the factory and the service type of the instance are in `serviceTypes`. A factory and an instance have no implementation type, so no service type is implicit.
- The factory returns `Task<IReport>`. Thus `async` is `true` and `instanceType` is `IReport`. `IReport` is an interface, so the two disposal kinds are `"runtime"`.
- A factory parameter is not a constructor parameter, so the dependency of the factory has no `constructor`.
- `Store` implements `IDisposable`, so `disposable` is `"yes"`.
- `Handler<>` is the only inaccessible type. It gets a type entry for itself and one for its `IEnumerable<>`, which is a wrapper type and thus has `wrap`. Both contain a type parameter, so both have `definition`.

## See also

- [Module output](Module.Output.spec.md)
- [Analysis model of the dependency graph](Analysis.Model.spec.md)
- [Diagnostic list](Diagnostics.spec.md)
