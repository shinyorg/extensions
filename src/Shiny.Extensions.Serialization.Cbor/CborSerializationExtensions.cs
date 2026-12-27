using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Shiny;


public static class CborSerializationExtensions
{
    /// <summary>
    /// Registers the shared CBOR serializer (<see cref="Cbor.Default"/>) as the keyed <see cref="IBinarySerializer"/>
    /// <see cref="Cbor.Key"/> and as <see cref="CborBinarySerializer"/>; as the unkeyed <see cref="IBinarySerializer"/>
    /// too when <paramref name="asDefault"/>, or when nothing else is yet.
    /// </summary>
    public static IServiceCollection AddCborSerialization(this IServiceCollection services, bool asDefault = false)
    {
        services.TryAddSingleton(Cbor.Default);
        return services.AddBinarySerializer(Cbor.Key, Cbor.Default, asDefault);
    }
}
