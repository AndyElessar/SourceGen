namespace SourceGen.Ioc.TestAot.Container;

public interface ILink<T>
{
    ILink<List<T>> Next { get; }
}

/// <summary>
/// A chain that is finite at run time and has no end at compile time: the next link is created only when the
/// <see cref="Lazy{T}"/> is read (Analysis.Model.spec, "End of an infinitely recursive chain").
/// </summary>
[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(ILink<>)])]
public sealed class Link<T>(Lazy<ILink<List<T>>> next) : ILink<T>
{
    public ILink<List<T>> Next => next.Value;
}

/// <summary>The end of the chain from <c>ILink&lt;int&gt;</c>: a factory provides this level, so the generator does not close it.</summary>
public sealed class LastLink : ILink<List<List<int>>>
{
    public ILink<List<List<List<int>>>> Next => throw new InvalidOperationException("The chain ends here.");
}

public static class LinkEnds
{
    [IocFactory(ServiceLifetime.Singleton)]
    public static ILink<List<List<int>>> Create() => new LastLink();
}

[IocRegister(ServiceLifetime.Transient)]
public sealed class LinkHost(ILink<int> first, IEnumerable<ILink<List<List<int>>>> ends)
{
    public ILink<int> First => first;

    public IEnumerable<ILink<List<List<int>>>> Ends => ends;
}
