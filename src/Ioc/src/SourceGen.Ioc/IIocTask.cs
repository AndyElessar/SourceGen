using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace SourceGen.Ioc;

/// <summary>
/// Gives the task of an <see cref="IocTask{T}"/> when the generated code cannot write its service type: an internal type
/// of another assembly.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("SGIOCEXP001", Message = "This type is only for the code that SourceGen.Ioc generates. Do not use it directly.")]
public interface IIocTask
{
    /// <summary>Gets the task of the service.</summary>
    Task Task { get; }
}
