namespace SourceGen.Ioc.TestAot.Module;

// The type arguments of the composition root for the annotated open registrations of the module (ADR IocRewrite/0040).
// No code uses their constructors, their properties or their fields: only the annotation of a generic entry of the
// module makes the trimmer keep these members

/// <summary>A type argument of the annotated implementation type and of its annotated decorator.</summary>
public sealed class HostCast
{
    public int Mark;

    public int First { get; set; }

    public string? Second { get; set; }
}

/// <summary>A type argument of the open registration that has no annotation of its own.</summary>
public sealed class HostCastRead
{
    public int First { get; set; }

    public string? Second { get; set; }
}

/// <summary>A type argument of the annotated generic factory method.</summary>
public sealed class HostCastMade
{
    public int First { get; set; }

    public string? Second { get; set; }
}
