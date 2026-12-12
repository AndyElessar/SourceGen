using System.Text;

namespace SourceGen.Ioc.Test.Modules;

/// <summary>The module info samples of the tests, and helpers to build JSON.</summary>
internal static class ModuleInfoSamples
{
    /// <summary>The JSON of "Example with all features" (Module.Json.spec, "Complete example"), with whitespace.</summary>
    public const string AllFeatures = """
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
""";

    /// <summary>Removes the whitespace outside the strings.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The JSON without whitespace.</returns>
    public static string Minify(string json)
    {
        StringBuilder builder = new();
        bool inString = false;
        for(int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if(inString)
            {
                builder.Append(c);
                if(c == '\\')
                {
                    builder.Append(json[++i]);
                }
                else if(c == '"')
                {
                    inString = false;
                }
            }
            else if(c == '"')
            {
                inString = true;
                builder.Append(c);
            }
            else if(!char.IsWhiteSpace(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>A module info with one definition, written in JSON: the root of the format error tests.</summary>
    /// <param name="definition">The JSON of the definition.</param>
    /// <returns>The JSON of the module info.</returns>
    public static string WithDefinition(string definition) => $$"""{"version":1,"definitions":[{{definition}}]}""";

    /// <summary>The JSON of a named type of the assembly <c>Mod</c>.</summary>
    /// <param name="name">The metadata name without the namespace.</param>
    /// <returns>The JSON.</returns>
    public static string Named(string name) => $$"""{"definition":"Mod.{{name}}","assembly":"Mod"}""";
}
