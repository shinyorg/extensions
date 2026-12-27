using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shiny.Impl;

namespace Shiny;


public static class SerializerExtensions
{
    /// <summary>The DI key the JSON serializer is registered under as an <see cref="IBinarySerializer"/>.</summary>
    public const string JsonKey = "json";


    // Present once a binary format was registered with asDefault: true. Until then JSON claims the unkeyed
    // IBinarySerializer whenever it is registered, before or after other formats, so the outcome doesn't depend on order.
    sealed class ExplicitBinaryDefault;


    /// <summary>
    /// Registers the shared JSON serializer (<see cref="Json.Default"/>) in DI: as <see cref="DefaultJsonSerializer"/>,
    /// as <see cref="IStringSerializer"/>, as the keyed <see cref="IBinarySerializer"/> <see cref="JsonKey"/>, and as the
    /// unkeyed <see cref="IBinarySerializer"/> unless a binary format was registered with <c>asDefault: true</c>
    /// (in either order). Idempotent.
    /// </summary>
    public static IServiceCollection AddJsonSerialization(this IServiceCollection services)
    {
        services.TryAddSingleton<DefaultJsonSerializer>(_ => Json.Default);
        services.TryAddSingleton<IStringSerializer>(_ => Json.Default);
        services.TryAddKeyedSingleton<IBinarySerializer>(JsonKey, (_, _) => Json.Default);

        var explicitDefault = services.Any(d => d.ServiceType == typeof(ExplicitBinaryDefault));
        if (!explicitDefault)
            services.Replace(ServiceDescriptor.Singleton<IBinarySerializer>(_ => Json.Default));

        return services;
    }


    /// <summary>
    /// Adds a <see cref="JsonSerializerContext"/> to the shared serializer chain so its
    /// types can be (de)serialized in an AOT-compatible way. Ensures the JSON serializer is registered in DI.
    /// <paramref name="declaredTypes"/>: see <see cref="Json.AddContext"/>.
    /// </summary>
    public static IServiceCollection AddJsonContext(this IServiceCollection services, JsonSerializerContext context, params Type[] declaredTypes)
    {
        Json.AddContext(context, declaredTypes);
        return services.AddJsonSerialization();
    }


    /// <summary>
    /// Registers a callback that mutates the shared <see cref="JsonSerializerOptions"/>.
    /// Must be called before the serializer is first used.
    /// </summary>
    public static IServiceCollection ConfigureJsonSerializer(this IServiceCollection services, Action<JsonSerializerOptions> configure)
    {
        Json.Configure(configure);
        return services.AddJsonSerialization();
    }


    /// <summary>
    /// Makes <paramref name="serializer"/> the unkeyed <see cref="IStringSerializer"/> in DI, replacing JSON. The static
    /// stores keep their own (<c>Shiny.Stores.Serializer</c>); set it there too if they should use the same one.
    /// </summary>
    public static IServiceCollection AddStringSerializer(this IServiceCollection services, IStringSerializer serializer)
    {
        if (serializer is null) throw new ArgumentNullException(nameof(serializer));
        services.Replace(ServiceDescriptor.Singleton<IStringSerializer>(serializer));
        return services;
    }


    /// <summary>
    /// Makes <typeparamref name="TSerializer"/>, built by the container, the unkeyed <see cref="IStringSerializer"/> in DI.
    /// </summary>
    public static IServiceCollection AddStringSerializer<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSerializer
    >(this IServiceCollection services)
        where TSerializer : class, IStringSerializer
    {
        services.Replace(ServiceDescriptor.Singleton<IStringSerializer, TSerializer>());
        return services;
    }


    /// <summary>
    /// Registers <paramref name="serializer"/> as the keyed <see cref="IBinarySerializer"/> <paramref name="key"/>. With
    /// <paramref name="asDefault"/> it is also the unkeyed one, replacing JSON or an earlier default, whatever is
    /// registered afterwards. Without it, it is the unkeyed one only while there is no other: JSON, registered before
    /// or after, takes that place.
    /// </summary>
    public static IServiceCollection AddBinarySerializer(this IServiceCollection services, string key, IBinarySerializer serializer, bool asDefault = false)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (serializer is null) throw new ArgumentNullException(nameof(serializer));

        services.Replace(ServiceDescriptor.KeyedSingleton<IBinarySerializer>(key, serializer));
        if (asDefault)
        {
            services.Replace(ServiceDescriptor.Singleton<IBinarySerializer>(serializer));
            services.TryAddSingleton<ExplicitBinaryDefault>();
        }
        else
            services.TryAddSingleton<IBinarySerializer>(serializer);

        return services;
    }
}
