using Microsoft.Extensions.DependencyInjection;

namespace Shiny.Extensions.Stores.Tests;


[Collection("ShinyStoresStatic")]
public class StoresStaticTests : IDisposable
{
    public StoresStaticTests() => Shiny.Stores.Reset();
    public void Dispose() => Shiny.Stores.Reset();


    [Fact(DisplayName = "Stores Static - Default self-bootstraps")]
    public void DefaultSelfBootstraps()
    {
        Shiny.Stores.Default.ShouldNotBeNull();
    }


    [Fact(DisplayName = "Stores Static - Secure self-bootstraps and differs from Default")]
    public void SecureSelfBootstraps()
    {
        Shiny.Stores.Secure.ShouldNotBeNull();
        Shiny.Stores.Secure.ShouldNotBeSameAs(Shiny.Stores.Default);
    }


    [Fact(DisplayName = "Stores Static - Round-trip via Default")]
    public void RoundTrip()
    {
        Shiny.Stores.Default.Set("k1", "hello");
        Shiny.Stores.Default.Get<string>("k1").ShouldBe("hello");
    }


    [Fact(DisplayName = "Stores Static - Register overrides Default")]
    public void RegisterOverridesDefault()
    {
        var custom = new MemoryKeyValueStore();
        Shiny.Stores.Register(StoreKeys.Default, custom);
        Shiny.Stores.Default.ShouldBeSameAs(custom);
    }


    [Fact(DisplayName = "Stores Static - Keyed throws for unknown key")]
    public void KeyedThrowsForUnknown()
    {
        Should.Throw<KeyNotFoundException>(() => Shiny.Stores.Keyed("does-not-exist"));
    }


    [Fact(DisplayName = "Stores Static - Keyed returns registered custom key")]
    public void KeyedReturnsRegistered()
    {
        var custom = new MemoryKeyValueStore();
        Shiny.Stores.Register("my-key", custom);
        Shiny.Stores.Keyed("my-key").ShouldBeSameAs(custom);
    }


    [Fact(DisplayName = "Stores Static - Initialize snapshots from DI")]
    public void InitializeSnapshotsFromDi()
    {
        var fromDi = new MemoryKeyValueStore();
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IKeyValueStore>(StoreKeys.Default, (_, _) => fromDi);
        var provider = services.BuildServiceProvider();

        Shiny.Stores.Initialize(provider);
        Shiny.Stores.Default.ShouldBeSameAs(fromDi);
    }


    [Fact(DisplayName = "AddShinyStores - DI keyed store returns same instance as static")]
    public void AddShinyStoresShareInstance()
    {
        var services = new ServiceCollection();
        services.AddShinyStores();
        var provider = services.BuildServiceProvider();

        var fromDi = provider.GetRequiredKeyedService<IKeyValueStore>(StoreKeys.Default);
        fromDi.ShouldBeSameAs(Shiny.Stores.Default);
    }


    [Fact(DisplayName = "AddShinyStores - unkeyed IKeyValueStore resolves the default store")]
    public void AddShinyStoresUnkeyedDefault()
    {
        // containers without keyed service support (Prism/DryIoc, etc) drop [FromKeyedServices]
        // and ask for the plain IKeyValueStore - it must resolve to the same default store
        var services = new ServiceCollection();
        services.AddShinyStores();
        var provider = services.BuildServiceProvider();

        var unkeyed = provider.GetRequiredService<IKeyValueStore>();
        unkeyed.ShouldBeSameAs(Shiny.Stores.Default);
        unkeyed.ShouldBeSameAs(provider.GetRequiredKeyedService<IKeyValueStore>(StoreKeys.Default));
    }


    [Fact(DisplayName = "AddShinyStores - unkeyed IKeyValueStore does not override an app registration")]
    public void AddShinyStoresUnkeyedDoesNotOverride()
    {
        var mine = new MemoryKeyValueStore();
        var services = new ServiceCollection();
        services.AddSingleton<IKeyValueStore>(mine);
        services.AddShinyStores();
        var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IKeyValueStore>().ShouldBeSameAs(mine);
    }


    [Fact(DisplayName = "AddShinyStores - IStringSerializer is the shared Shiny.Json.Default")]
    public void AddShinyStoresSerializerShared()
    {
        var services = new ServiceCollection();
        services.AddShinyStores();
        var provider = services.BuildServiceProvider();

        var fromDi = provider.GetRequiredService<IStringSerializer>();
        fromDi.ShouldBeSameAs(Shiny.Json.Default);
    }


    [Fact(DisplayName = "CreateTestScope - registers fresh memory stores for Default and Secure")]
    public void TestScope_RegistersMemoryStores()
    {
        using var _ = Shiny.Stores.CreateTestScope();

        Shiny.Stores.Default.ShouldBeOfType<MemoryKeyValueStore>();
        Shiny.Stores.Secure.ShouldBeOfType<MemoryKeyValueStore>();
        Shiny.Stores.Secure.ShouldNotBeSameAs(Shiny.Stores.Default);
    }


    [Fact(DisplayName = "CreateTestScope - is isolated from prior Register calls")]
    public void TestScope_IsolatesFromPriorState()
    {
        var preexisting = new MemoryKeyValueStore();
        preexisting.Set("leak", "value");
        Shiny.Stores.Register(StoreKeys.Default, preexisting);

        using var _ = Shiny.Stores.CreateTestScope();

        Shiny.Stores.Default.ShouldNotBeSameAs(preexisting);
        Shiny.Stores.Default.Contains("leak").ShouldBeFalse();
    }


    [Fact(DisplayName = "CreateTestScope - dispose resets to bootstrap-on-next-access state")]
    public void TestScope_DisposeResets()
    {
        var scope = Shiny.Stores.CreateTestScope();
        var inScope = Shiny.Stores.Default;
        scope.Dispose();

        Shiny.Stores.Default.ShouldNotBeSameAs(inScope);
    }


    [Fact(DisplayName = "CreateTestScope - double dispose is a no-op")]
    public void TestScope_DoubleDisposeIsSafe()
    {
        var scope = Shiny.Stores.CreateTestScope();
        scope.Dispose();
        Should.NotThrow(scope.Dispose);
    }
}
