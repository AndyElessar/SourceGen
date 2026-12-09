using SourceGen.Ioc;
using SourceGen.Ioc.TestAot.Container;

// One attribute registers closed and open implementation types with the closed forms of one open service type
// (Annotations.spec, "Batch registration")
[assembly: IocRegisterBatch(
    Lifetime = ServiceLifetime.Singleton,
    ServiceTypes = [typeof(ISorter<>), typeof(ISorterMarker)],
    ImplementationTypes = [typeof(ParcelSorter), typeof(LetterSorter)])]
[assembly: IocRegisterBatch(
    Lifetime = ServiceLifetime.Singleton,
    ServiceTypes = [typeof(ISorter<>)],
    ImplementationTypes = [typeof(AnySorter<>)])]

namespace SourceGen.Ioc.TestAot.Container;

public interface ISorter<T>;

public interface ISorterMarker;

public sealed class Parcel;

public sealed class Letter;

public sealed class ParcelSorter : ISorter<Parcel>, ISorterMarker;

public sealed class LetterSorter : ISorter<Letter>, ISorterMarker;

public sealed class AnySorter<T> : ISorter<T>;

/// <summary>The dependencies of this type are the demands that close <see cref="AnySorter{T}"/>.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class SorterConsumer(ISorter<Parcel> parcels, ISorter<Letter> letters, ISorter<int> numbers, IEnumerable<ISorter<Parcel>> allParcels, IEnumerable<ISorterMarker> markers)
{
    public ISorter<Parcel> Parcels => parcels;

    public ISorter<Letter> Letters => letters;

    public ISorter<int> Numbers => numbers;

    public IEnumerable<ISorter<Parcel>> AllParcels => allParcels;

    public IEnumerable<ISorterMarker> Markers => markers;
}
