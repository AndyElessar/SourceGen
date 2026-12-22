namespace SourceGen.Ioc.TestCase.Tagged;

/// <summary>
/// A module with registrations that a container rejects: Transient decorator chains with disposable objects
/// (ServiceCollection.Output.spec, "Decorator chain"). An ExplicitOnly container includes each registration that it
/// imports, so only the assembly scope of the composition root imports this module, for its service collection
/// extension. Each registration has <see cref="TaggedTags.Tagged"/>, and no container includes that tag.
/// </summary>
[IocModule]
[IocImportModule(typeof(TestCaseModule))]
public partial class TaggedModule;

/// <summary>The tag of each registration of the module.</summary>
public static class TaggedTags
{
    public const string Tagged = "module-tagged";
}

/// <summary>A Transient service with a decorator chain. The instance and each layer need disposal.</summary>
public interface ITaggedParcel
{
    /// <summary>Gets the names of the layers from the outermost one.</summary>
    string Describe();

    /// <summary>Gets the instance under the layers.</summary>
    object Core { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ITaggedParcel)], Decorators = [typeof(ParcelWrap), typeof(ParcelBand)], Tags = [TaggedTags.Tagged])]
internal sealed class TaggedParcel(ModuleJournal journal) : ITaggedParcel, IDisposable
{
    public string Describe() => "parcel";

    public object Core => this;

    public void Dispose() => journal.OnDisposed("parcel");
}

/// <summary>The middle layer implements only <see cref="IAsyncDisposable"/>: the record is before the first await.</summary>
internal sealed class ParcelBand(ITaggedParcel inner, ModuleJournal journal) : ITaggedParcel, IAsyncDisposable
{
    public string Describe() => $"band({inner.Describe()})";

    public object Core => inner.Core;

    public ValueTask DisposeAsync()
    {
        journal.OnDisposed("band");
        return default;
    }
}

internal sealed class ParcelWrap(ITaggedParcel inner, ModuleJournal journal) : ITaggedParcel, IDisposable
{
    public string Describe() => $"wrap({inner.Describe()})";

    public object Core => inner.Core;

    public void Dispose() => journal.OnDisposed("wrap");
}

/// <summary>
/// A Transient service with a decorator chain that a <c>Func</c> builds from an argument of its caller. The caller
/// disposes the outermost layer, and a holder owns the other objects.
/// </summary>
public interface ITaggedTicket : IDisposable
{
    string Describe();
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ITaggedTicket)], Decorators = [typeof(TicketFrame), typeof(TicketInk)], Tags = [TaggedTags.Tagged])]
internal sealed class TaggedTicket : ITaggedTicket
{
    private readonly ModuleJournal journal;
    private readonly string text;

    public TaggedTicket(ModuleJournal journal, string text)
    {
        this.journal = journal;
        this.text = text;
        journal.OnCreated($"ticket:{text}");
    }

    public string Describe() => $"ticket:{text}";

    public void Dispose() => journal.OnDisposed($"ticket:{text}");
}

internal sealed class TicketInk(ITaggedTicket inner, ModuleJournal journal) : ITaggedTicket
{
    public string Describe() => $"ink({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"ink({inner.Describe()})");
}

internal sealed class TicketFrame(ITaggedTicket inner, ModuleJournal journal) : ITaggedTicket
{
    public string Describe() => $"frame({inner.Describe()})";

    public void Dispose() => journal.OnDisposed($"frame({inner.Describe()})");
}
