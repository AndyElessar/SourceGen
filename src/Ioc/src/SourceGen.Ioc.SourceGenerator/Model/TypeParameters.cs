namespace SourceGen.Ioc.Model;

/// <summary>A type parameter of an open registration or of a generic decorator (Module.Json.spec, "Type parameters").</summary>
/// <param name="Name">The name.</param>
/// <param name="Constraints">The constraints, in the order of the module info.</param>
/// <param name="DynamicallyAccessedMembers">
/// The value of the <c>DynamicallyAccessedMemberTypes</c> of the <c>DynamicallyAccessedMembersAttribute</c> on the type
/// parameter, or 0 when it has none (ADR IocRewrite/0040).
/// </param>
internal sealed record ModuleTypeParameter(string Name, ImmutableEquatableArray<ModuleConstraint> Constraints, int DynamicallyAccessedMembers = 0);

/// <summary>The kind of a constraint of a type parameter.</summary>
internal enum ConstraintKind
{
    /// <summary><c>class</c>.</summary>
    Class,

    /// <summary><c>struct</c>.</summary>
    Struct,

    /// <summary><c>unmanaged</c>.</summary>
    Unmanaged,

    /// <summary><c>notnull</c>.</summary>
    NotNull,

    /// <summary><c>new()</c>.</summary>
    New,

    /// <summary><c>allows ref struct</c>.</summary>
    AllowsRefStruct,

    /// <summary>A type constraint.</summary>
    Type,
}

/// <summary>A constraint of a type parameter.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Type">The type of a type constraint, or <see langword="null"/>.</param>
internal sealed record ModuleConstraint(ConstraintKind Kind, TypeRef? Type = null);
