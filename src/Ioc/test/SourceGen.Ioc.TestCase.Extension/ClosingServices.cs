namespace SourceGen.Ioc.TestCase.Extension;

// The requests of this module for the open registrations of the imported module, closed with the internal types of this
// module. Each request is a demand that makes this module close the open registration and give a closing entry, which
// calls the generic entry of the imported module (Module.Output.spec, "Closing entry"). Each request for a service that
// a test does not always need is behind a Func.

/// <summary>The closed forms of the open registrations of implementation types and of generic factory methods.</summary>
public interface IExtensionLedger
{
    IModuleText Tray { get; }

    /// <summary>Gets the tray whose type argument is a value type.</summary>
    IModuleText PointTray { get; }

    IModuleText Single { get; }

    IModuleText Transient();

    IModuleText Reel();

    /// <summary>Gets the closed form of an open registration of this module. Its dependencies close the ones of the imported module.</summary>
    IModuleText Bin();

    /// <summary>Gets the closed form of an open registration whose type parameter has an annotation.</summary>
    IModuleText Mold();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionLedger)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionLedger(
    IModuleTray<ExtensionDto> tray,
    IModuleTray<ExtensionPoint> pointTray,
    [IocInject(Key = ModuleKit.Single)] IModuleTray<ExtensionDto> single,
    [IocInject(Key = ModuleKit.Transient)] Func<IModuleTray<ExtensionDto>> transient,
    Func<IModuleReel<ExtensionDto>> reel,
    Func<IExtensionBin<ExtensionDto>> bin,
    Func<IModuleMold<ExtensionPoint>> mold) : IExtensionLedger
{
    public IModuleText Mold() => mold();

    public IModuleText Tray => tray;

    public IModuleText PointTray => pointTray;

    public IModuleText Single => single;

    public IModuleText Transient() => transient();

    public IModuleText Reel() => reel();

    public IModuleText Bin() => bin();
}

/// <summary>
/// The closed forms whose types have inaccessible nodes of the two modules: the implementation types, a decorator and
/// some dependencies are internal to the imported module. The entries of this module call the entries of that module
/// for each type that this module cannot write.
/// </summary>
public interface IExtensionCellar
{
    IModuleText Vat { get; }

    /// <summary>Gets the vat whose type argument is a value type.</summary>
    IModuleText PointVat { get; }

    IModuleText MainVat { get; }

    IModuleText Cask();

    Task Still();

    Task<string> StillAsync();

    /// <summary>Gets the text of a stamp that the imported module creates with a seed of this module.</summary>
    string Press();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionCellar)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionCellar(
    IModuleVat<ExtensionDto> vat,
    IModuleVat<ExtensionPoint> pointVat,
    [IocInject(Key = ModuleKit.Main)] IModuleVat<ExtensionDto> mainVat,
    Func<IModuleCask<ExtensionDto>> cask,
    Func<Task<IModuleStill<ExtensionDto>>> still,
    IModulePress<ExtensionMemo> press,
    ExtensionMemo memo) : IExtensionCellar
{
    public IModuleText Vat => vat;

    public IModuleText PointVat => pointVat;

    public IModuleText MainVat => mainVat;

    public IModuleText Cask() => cask();

    public Task Still() => still();

    public async Task<string> StillAsync() => (await still()).Describe();

    public string Press() => press.Press(memo);
}

/// <summary>
/// The requests for the closed form that has a concrete registration of this module. The lifetime shows which
/// registration a composition root has: the derived one is a Singleton, and the concrete one is Scoped.
/// </summary>
public interface IExtensionDrafts
{
    IModuleText Single { get; }

    /// <summary>Gets the text of each tray with a key, in the order of the collection.</summary>
    string AnyKey { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IExtensionDrafts)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionDrafts(
    [IocInject(Key = ModuleKit.Single)] IModuleTray<ExtensionDraft> single,
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IModuleTray<ExtensionDraft>> anyKey) : IExtensionDrafts
{
    public IModuleText Single => single;

    public string AnyKey => string.Join(";", anyKey.Select(static tray => tray.Describe()));
}

/// <summary>
/// The tasks of the asynchronous closed forms. A member without a text gives the task itself, so that a test can
/// compare the references.
/// </summary>
public interface IExtensionTasks
{
    Task Kiln();

    Task<string> KilnAsync();

    Task AsyncReel();

    Task<string> AsyncReelAsync();

    Task Wick();

    Task<string> WickAsync();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionTasks)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionTasks(
    Func<Task<IModuleKiln<ExtensionDto>>> kiln,
    [IocInject(Key = ModuleKit.Async)] Func<Task<IModuleReel<ExtensionDto>>> asyncReel,
    Func<Task<IModuleWick<ExtensionDto>>> wick) : IExtensionTasks
{
    public Task Kiln() => kiln();

    public Task<string> KilnAsync() => DescribeAsync(kiln());

    public Task AsyncReel() => asyncReel();

    public Task<string> AsyncReelAsync() => DescribeAsync(asyncReel());

    public Task Wick() => wick();

    public Task<string> WickAsync() => DescribeAsync(wick());

    private static async Task<string> DescribeAsync<T>(Task<T> task)
        where T : IModuleText
        => (await task).Describe();
}

/// <summary>The decorator chains of the closed forms. The closed decorators of each chain have their own entries.</summary>
public interface IExtensionChains
{
    /// <summary>Gets the Scoped chain whose type argument is a class.</summary>
    IModuleText Hose();

    /// <summary>Gets the Scoped chain whose type argument is a value type.</summary>
    IModuleText PointHose();

    /// <summary>Gets the Singleton chain with a key.</summary>
    IModuleText MainHose();

    /// <summary>Gets the chain of the concrete registration of this module.</summary>
    IModuleText OwnHose();
}

[IocRegister(ServiceLifetime.Scoped, ServiceTypes = [typeof(IExtensionChains)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionChains(
    Func<IModuleHose<ExtensionDto>> hose,
    Func<IModuleHose<ExtensionPoint>> pointHose,
    [IocInject(Key = ModuleKit.Main)] Func<IModuleHose<ExtensionDto>> mainHose,
    [IocInject(Key = ExtensionHost.Own)] Func<IModuleHose<ExtensionDto>> ownHose) : IExtensionChains
{
    public IModuleText Hose() => hose();

    public IModuleText PointHose() => pointHose();

    public IModuleText MainHose() => mainHose();

    public IModuleText OwnHose() => ownHose();
}

/// <summary>
/// A concrete registration of this module with a generic decorator of the imported module. The mapping gives the
/// decorator the internal type argument, so this module gives an entry for the closed decorator. This module creates
/// that decorator itself, with the members that it sees. The same closed decorator is a layer of the derived
/// registration too: the entry for that one calls the decorator entry of the imported module (Module.Output.spec,
/// "Decorator entry").
/// </summary>
[IocRegister(
    ServiceLifetime.Singleton,
    ServiceTypes = [typeof(IModuleHose<ExtensionDto>)],
    Key = ExtensionHost.Own,
    Decorators = [typeof(HoseGuard<>)],
    Tags = [ModuleTags.Module])]
internal sealed class ExtensionHose : IModuleHose<ExtensionDto>
{
    public string Describe() => "extension-hose";
}

/// <summary>The chains with a key of one closed service type, from the two modules.</summary>
public interface IExtensionHoseLists
{
    /// <summary>Gets the text of each chain with a key, in the order of the collection.</summary>
    string AnyKey { get; }

    /// <summary>Gets the keys of the dictionary, in order.</summary>
    string Keys { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IExtensionHoseLists)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionHoseLists(
    [IocInject(KeyType = KeyType.Csharp, Key = nameof(KeyedService.AnyKey))] IEnumerable<IModuleHose<ExtensionDto>> anyKey,
    IReadOnlyDictionary<string, IModuleHose<ExtensionDto>> dictionary) : IExtensionHoseLists
{
    public string AnyKey => string.Join(";", anyKey.Select(static hose => hose.Describe()));

    public string Keys => string.Join(",", dictionary.Keys.Order(StringComparer.Ordinal));
}

/// <summary>
/// Requests by resolve calls of this module for closed forms of the open registrations of the imported module. Each
/// call is a demand of this module, without a tag. This module closes the form with its internal type argument, and the
/// composition root closes the other one from the demand list of the module info.
/// </summary>
public interface IExtensionLocator
{
    IModuleText TrayOfMemo { get; }

    IModuleText TrayOfGuid { get; }
}

[IocRegister(ServiceLifetime.Transient, ServiceTypes = [typeof(IExtensionLocator)], Tags = [ModuleTags.Module])]
internal sealed class ExtensionLocator(IServiceProvider provider) : IExtensionLocator
{
    public IModuleText TrayOfMemo => provider.GetRequiredService<IModuleTray<ExtensionMemo>>();

    public IModuleText TrayOfGuid => provider.GetRequiredService<IModuleTray<Guid>>();
}
