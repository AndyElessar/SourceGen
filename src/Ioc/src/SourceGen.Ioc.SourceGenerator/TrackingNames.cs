namespace SourceGen.Ioc;

/// <summary>
/// The tracking names of the pipeline stages (Analysis.Model.spec, "Incremental pipeline"). The incremental tests check
/// the reasons of these steps and look for symbols in their outputs.
/// </summary>
internal static class TrackingNames
{
    /// <summary>
    /// The declarations and type summaries that each attribute gives. The step of each registration attribute uses this
    /// name: they are one stage of the specification, and a test checks them together.
    /// </summary>
    public const string Declarations = nameof(Declarations);

    /// <summary>The demands of the resolve calls.</summary>
    public const string ResolveCalls = nameof(ResolveCalls);

    /// <summary>The imported instance definitions and demands.</summary>
    public const string Imports = nameof(Imports);

    /// <summary>The instance definitions of the registration scope of each <c>ExplicitOnly</c> container, after merging.</summary>
    public const string ScopedDefinitions = nameof(ScopedDefinitions);

    /// <summary>The instance definitions and demands of each view.</summary>
    public const string Views = nameof(Views);

    /// <summary>The construction plans and the diagnostic data of each view.</summary>
    public const string Analysis = nameof(Analysis);

    /// <summary>The plan of the module output.</summary>
    public const string Module = nameof(Module);
}
