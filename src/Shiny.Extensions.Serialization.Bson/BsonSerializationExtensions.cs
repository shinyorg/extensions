using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Shiny;


public static class BsonSerializationExtensions
{
    /// <summary>
    /// Registers the shared BSON serializer (<see cref="Bson.Default"/>) as the keyed <see cref="IBinarySerializer"/>
    /// <see cref="Bson.Key"/> and as <see cref="BsonBinarySerializer"/>; as the unkeyed <see cref="IBinarySerializer"/>
    /// too when <paramref name="asDefault"/>, or when nothing else is yet.
    /// </summary>
    public static IServiceCollection AddBsonSerialization(this IServiceCollection services, bool asDefault = false)
    {
        services.TryAddSingleton(Bson.Default);
        return services.AddBinarySerializer(Bson.Key, Bson.Default, asDefault);
    }
}
