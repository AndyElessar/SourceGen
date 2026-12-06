namespace SourceGen.Ioc.TestAot.Container;

/// <summary>Records the disposals of the decorator services of one root container, and makes a constructor fail.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class DecoratorLog
{
    private readonly List<string> disposed = [];

    /// <summary>Gets or sets the name of the type whose constructor throws.</summary>
    public string? FailOn { get; set; }

    /// <summary>Gets the disposed objects, in the order of disposal.</summary>
    public IReadOnlyList<string> Disposed
    {
        get
        {
            lock(disposed)
            {
                return [.. disposed];
            }
        }
    }

    public void Created(string name)
    {
        if(FailOn == name)
        {
            throw new InvalidOperationException($"{name} failed.");
        }
    }

    public void OnDisposed(string name)
    {
        lock(disposed)
        {
            disposed.Add(name);
        }
    }
}

public interface IPipeline
{
    /// <summary>Gets the inner instance of a decorator, or <see langword="null"/> for the implementation.</summary>
    IPipeline? Inner { get; }
}

/// <summary>A service type that no decorator applies to.</summary>
public interface IPipelineInfo;

/// <summary>A Singleton with two decorators: <see cref="OuterPipeline"/> is the outermost layer.</summary>
[IocRegister(ServiceLifetime.Singleton, ServiceTypes = [typeof(IPipeline), typeof(IPipelineInfo)], Decorators = [typeof(OuterPipeline), typeof(InnerPipeline)])]
public sealed class Pipeline(DecoratorLog log) : IPipeline, IPipelineInfo, IDisposable
{
    public IPipeline? Inner => null;

    public void Dispose() => log.OnDisposed(nameof(Pipeline));
}

public sealed class OuterPipeline : IPipeline, IDisposable
{
    private readonly DecoratorLog log;

    public OuterPipeline(IPipeline inner, DecoratorLog log)
    {
        log.Created(nameof(OuterPipeline));
        Inner = inner;
        this.log = log;
    }

    public IPipeline? Inner { get; }

    public void Dispose() => log.OnDisposed(nameof(OuterPipeline));
}

/// <summary>The inner parameter is not the first parameter, and a member is injected.</summary>
public sealed class InnerPipeline(DecoratorLog log, IPipeline inner) : IPipeline, IDisposable
{
    public IPipeline? Inner => inner;

    [IocInject]
    public IClock? Clock { get; set; }

    public void Dispose() => log.OnDisposed(nameof(InnerPipeline));
}

/// <summary>Asks only for the wrapper type: no registration of <see cref="IPipeline"/> returns the outermost layer.</summary>
[IocRegister(ServiceLifetime.Singleton)]
public sealed class PipelineUser(Lazy<IPipeline> pipeline)
{
    public IPipeline Pipeline => pipeline.Value;
}

public interface IScopedStep
{
    IScopedStep? Inner { get; }
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IScopedStep)], Decorators = [typeof(ScopedStepDecorator)])]
public sealed class ScopedStep : IScopedStep
{
    public IScopedStep? Inner => null;
}

/// <summary>A decorator of a Scoped service with a Scoped dependency.</summary>
public sealed class ScopedStepDecorator(IScopedStep inner, Session session) : IScopedStep
{
    public IScopedStep? Inner => inner;

    public Session Session => session;
}

public interface IKeyedStep
{
    IKeyedStep? Inner { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IKeyedStep)], Decorators = [typeof(KeyedStepDecorator)], Key = KeyedStep.Key)]
public sealed class KeyedStep : IKeyedStep
{
    public const string Key = "step";

    public IKeyedStep? Inner => null;
}

/// <summary>Asks for a decorated service through a <c>Func</c>, a <c>KeyValuePair</c> and a dictionary.</summary>
[IocRegister(ServiceLifetime.Transient)]
public sealed class StepUser(
    Func<IPipeline> pipeline,
    [FromKeyedServices(KeyedStep.Key)] KeyValuePair<string, IKeyedStep> pair,
    IEnumerable<KeyValuePair<string, IKeyedStep>> pairs,
    IReadOnlyDictionary<string, IKeyedStep> steps)
{
    public IEnumerable<KeyValuePair<string, IKeyedStep>> Pairs => pairs;

    public IPipeline Pipeline => pipeline();

    public KeyValuePair<string, IKeyedStep> Pair => pair;

    public IReadOnlyDictionary<string, IKeyedStep> Steps => steps;
}

/// <summary>A decorator of a keyed Transient service: it receives the key of the instance definition that it decorates.</summary>
public sealed class KeyedStepDecorator(IKeyedStep inner, [ServiceKey] string key) : IKeyedStep
{
    public IKeyedStep? Inner => inner;

    public string ServiceKey => key;
}
