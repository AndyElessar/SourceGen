using SourceGen.Ioc;
using SourceGen.Ioc.TestCase.Tagged;

// Only the assembly scope imports this module: its registrations are in the service collection extension, and in no
// container. The module imports TestCaseModule too, which is a third path to that module
[assembly: IocImportModule(typeof(TaggedModule))]

namespace SourceGen.Ioc.TestAot.Module;

/// <summary>The wrapper types of the Transient chains of the module. Each call of a <c>Func</c> builds a new chain.</summary>
[IocRegister(ServiceLifetime.Scoped, Tags = [TaggedTags.Tagged])]
public sealed class HostTaggedPanel(Func<string, ITaggedTicket> ticket, Func<ITaggedParcel> parcel, Lazy<ITaggedParcel> lazy)
{
    public Func<string, ITaggedTicket> Ticket => ticket;

    public Func<ITaggedParcel> Parcel => parcel;

    public Lazy<ITaggedParcel> Lazy => lazy;
}
