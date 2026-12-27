using Microsoft.Extensions.DependencyInjection;

namespace Shiny.Extensions.Serialization.Binary.Tests;


public class DiTests
{
    [Fact]
    public void Each_format_is_keyed_and_json_stays_the_default()
    {
        var provider = new ServiceCollection()
            .AddJsonSerialization()
            .AddCborSerialization()
            .AddMessagePackSerialization()
            .AddBsonSerialization()
            .BuildServiceProvider();

        provider.GetRequiredKeyedService<IBinarySerializer>(SerializerExtensions.JsonKey).ShouldBeSameAs(Json.Default);
        provider.GetRequiredKeyedService<IBinarySerializer>(Cbor.Key).ShouldBeSameAs(Cbor.Default);
        provider.GetRequiredKeyedService<IBinarySerializer>(MsgPack.Key).ShouldBeSameAs(MsgPack.Default);
        provider.GetRequiredKeyedService<IBinarySerializer>(Bson.Key).ShouldBeSameAs(Bson.Default);
        provider.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(Json.Default);
        provider.GetRequiredService<IStringSerializer>().ShouldBeSameAs(Json.Default);
        provider.GetRequiredService<CborBinarySerializer>().ShouldBeSameAs(Cbor.Default);
    }


    [Fact]
    public void As_default_replaces_the_unkeyed_binary_serializer()
    {
        var provider = new ServiceCollection()
            .AddJsonSerialization()
            .AddMessagePackSerialization(asDefault: true)
            .BuildServiceProvider();

        provider.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(MsgPack.Default);
        provider.GetRequiredService<IStringSerializer>().ShouldBeSameAs(Json.Default);
        provider.GetServices<IBinarySerializer>().Count().ShouldBe(1);
    }


    [Fact]
    public void The_first_binary_format_is_the_default_without_json()
    {
        var provider = new ServiceCollection()
            .AddBsonSerialization()
            .AddCborSerialization()
            .BuildServiceProvider();

        provider.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(Bson.Default);
        provider.GetRequiredService<IBinarySerializer>().ContentType.ShouldBe("application/bson");
    }


    [Fact]
    public void Json_is_the_default_whichever_order_formats_are_added()
    {
        var formatFirst = new ServiceCollection()
            .AddCborSerialization()
            .AddJsonSerialization()
            .BuildServiceProvider();
        formatFirst.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(Json.Default);

        var jsonFirst = new ServiceCollection()
            .AddJsonSerialization()
            .AddCborSerialization()
            .BuildServiceProvider();
        jsonFirst.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(Json.Default);
    }


    [Fact]
    public void An_explicit_default_survives_json_registered_afterwards()
    {
        var services = new ServiceCollection()
            .AddBsonSerialization(asDefault: true)
            .AddJsonSerialization();

        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IBinarySerializer>().ShouldBeSameAs(Bson.Default);
        provider.GetRequiredKeyedService<IBinarySerializer>(SerializerExtensions.JsonKey).ShouldBeSameAs(Json.Default);
        services.Count(d => d.ServiceType == typeof(IBinarySerializer) && !d.IsKeyedService).ShouldBe(1);
    }


    [Fact]
    public void Registering_twice_is_harmless()
    {
        var services = new ServiceCollection().AddCborSerialization().AddCborSerialization();
        services.Count(d => d.ServiceType == typeof(CborBinarySerializer)).ShouldBe(1);
        services.Count(d => d.ServiceType == typeof(IBinarySerializer) && d.IsKeyedService).ShouldBe(1);
    }


    [Fact]
    public void Content_types()
    {
        Json.Default.ContentType.ShouldBe("application/json");
        Cbor.Default.ContentType.ShouldBe("application/cbor");
        MsgPack.Default.ContentType.ShouldBe("application/vnd.msgpack");
        Bson.Default.ContentType.ShouldBe("application/bson");
    }
}
