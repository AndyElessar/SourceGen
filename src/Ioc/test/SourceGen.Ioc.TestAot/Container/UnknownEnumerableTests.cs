using System.Runtime.CompilerServices;

namespace SourceGen.Ioc.TestAot.Container;

/// <summary>A service type without a registration and without a demand at compile time.</summary>
public interface INeverRegistered;

/// <summary>A value type without a registration. No code of the tests has an array of it.</summary>
public struct NeverRegisteredValue
{
    public int Value;
}

/// <summary>
/// A request by <c>Type</c> for an <c>IEnumerable&lt;T&gt;</c> that a container without a fallback provider does not know
/// (Container.Output.spec, "Unknown <c>IEnumerable&lt;T&gt;</c>"; ADR IocRewrite/0030): the result of MS.DI.
/// </summary>
public class UnknownEnumerableTests
{
    // A resolve call that is visible in source is a demand, and the container then knows the type. The generator
    // ignores a call whose type is a type parameter, so these methods ask as a library does
    private static IEnumerable<T> All<T>(IServiceProvider provider) => provider.GetServices<T>();

    private static IEnumerable<T> AllKeyed<T>(IServiceProvider provider, object key) => provider.GetKeyedServices<T>(key);

    private static Type EnumerableOf<T>() => typeof(IEnumerable<T>);

    private static Type ListOf<T>() => typeof(IReadOnlyList<T>);

    // The strongly typed methods of the container. T is a type parameter here, so the call is not a demand either
    private static IEnumerable<T> Typed<T>(AppContainer container) => container.GetServices<T>();

    private static IEnumerable<T> TypedKeyed<T>(AppContainer container, object? key) => container.GetKeyedServices<T>(key);

    [Test]
    public async Task GetServices_ReferenceTypeWithoutARegistration_EmptyArrayOfTheElement()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        IEnumerable<INeverRegistered> fromRoot = All<INeverRegistered>(root);
        IEnumerable<INeverRegistered> fromScope = All<INeverRegistered>(scope);
        object? byType = root.GetService(EnumerableOf<INeverRegistered>());

        await Assert.That(fromRoot is INeverRegistered[] { Length: 0 }).IsTrue();
        await Assert.That(fromScope is INeverRegistered[] { Length: 0 }).IsTrue();
        await Assert.That(byType is INeverRegistered[] { Length: 0 }).IsTrue();
    }

    [Test]
    public async Task GetKeyedServices_ReferenceTypeWithoutARegistration_EmptyArrayForEachKey()
    {
        using AppContainer root = new();

        IEnumerable<INeverRegistered> keyed = AllKeyed<INeverRegistered>(root, "any key");
        IEnumerable<INeverRegistered> anyKey = AllKeyed<INeverRegistered>(root, KeyedService.AnyKey);
        object? withoutKey = root.GetKeyedService(EnumerableOf<INeverRegistered>(), null);

        await Assert.That(keyed is INeverRegistered[] { Length: 0 }).IsTrue();
        await Assert.That(anyKey is INeverRegistered[] { Length: 0 }).IsTrue();
        await Assert.That(withoutKey is INeverRegistered[] { Length: 0 }).IsTrue();
    }

    [Test]
    public async Task GetKeyedServices_Scope_EmptyArrayAndAnotherCollectionTypeIsNull()
    {
        using AppContainer root = new();
        using AppContainer scope = root.CreateScope();

        await Assert.That(AllKeyed<INeverRegistered>(scope, "any key") is INeverRegistered[] { Length: 0 }).IsTrue();
        await Assert.That(scope.GetKeyedService(ListOf<INeverRegistered>(), "any key") is null).IsTrue();
        await Assert.That(scope.GetKeyedService(typeof(IEnumerable<>), "any key") is null).IsTrue();
    }

    [Test]
    public async Task StronglyTypedGetServices_TypeWithoutARegistration_EmptyAlsoForAValueType()
    {
        // T is known at compile time: the methods need no array from reflection, so a value type does not throw
        using AppContainer root = new();

        await Assert.That(Typed<INeverRegistered>(root).Count()).IsEqualTo(0);
        await Assert.That(Typed<NeverRegisteredValue>(root).Count()).IsEqualTo(0);
        await Assert.That(TypedKeyed<INeverRegistered>(root, "any key").Count()).IsEqualTo(0);
        await Assert.That(TypedKeyed<NeverRegisteredValue>(root, "any key").Count()).IsEqualTo(0);
        await Assert.That(TypedKeyed<NeverRegisteredValue>(root, null).Count()).IsEqualTo(0);
        await Assert.That(TypedKeyed<NeverRegisteredValue>(root, KeyedService.AnyKey).Count()).IsEqualTo(0);
    }

    [Test]
    public async Task GetServices_DisposedContainer_ThrowsObjectDisposedException()
    {
        AppContainer root = new();
        root.Dispose();

        await Assert.That(() => All<INeverRegistered>(root)).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(() => Typed<INeverRegistered>(root)).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(() => TypedKeyed<INeverRegistered>(root, "any key")).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task IsService_EnumerableWithoutARegistration_TrueAndAnotherCollectionTypeFalse()
    {
        using AppContainer root = new();

        await Assert.That(root.IsService(EnumerableOf<INeverRegistered>())).IsTrue();
        await Assert.That(root.IsKeyedService(EnumerableOf<INeverRegistered>(), "any key")).IsTrue();
        await Assert.That(root.IsKeyedService(EnumerableOf<INeverRegistered>(), null)).IsTrue();
        await Assert.That(root.IsKeyedService(EnumerableOf<INeverRegistered>(), KeyedService.AnyKey)).IsTrue();
        await Assert.That(root.IsService(EnumerableOf<NeverRegisteredValue>())).IsTrue();

        // Only IEnumerable<T> has this rule, as in MS.DI
        await Assert.That(root.IsService(ListOf<INeverRegistered>())).IsFalse();
        await Assert.That(root.GetService(ListOf<INeverRegistered>()) is null).IsTrue();
        await Assert.That(root.IsService(typeof(IEnumerable<>))).IsFalse();
    }

    [Test]
    public async Task GetServices_ValueTypeWithoutARegistration_ThrowsWithoutDynamicCode()
    {
        using AppContainer root = new();
        InvalidOperationException? thrown = null;
        IEnumerable<NeverRegisteredValue>? result = null;
        try
        {
            result = All<NeverRegisteredValue>(root);
        }
        catch(InvalidOperationException exception)
        {
            thrown = exception;
        }

        // NativeAOT has no dynamic code: the native code of the array can be missing, so the container throws, as MS.DI does
        if(RuntimeFeature.IsDynamicCodeSupported)
        {
            await Assert.That(result is NeverRegisteredValue[] { Length: 0 }).IsTrue();
        }
        else
        {
            await Assert.That(thrown is not null).IsTrue();
            await Assert.That(thrown!.Message.Contains("because it is a ValueType")).IsTrue();
        }
    }
}
