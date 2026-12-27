using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Shiny;


public static class MsgPackSerializationExtensions
{
    /// <summary>
    /// Registers the shared MessagePack serializer (<see cref="MsgPack.Default"/>) as the keyed <see cref="IBinarySerializer"/>
    /// <see cref="MsgPack.Key"/> and as <see cref="MsgPackBinarySerializer"/>; as the unkeyed <see cref="IBinarySerializer"/>
    /// too when <paramref name="asDefault"/>, or when nothing else is yet.
    /// </summary>
    public static IServiceCollection AddMessagePackSerialization(this IServiceCollection services, bool asDefault = false)
    {
        services.TryAddSingleton(MsgPack.Default);
        return services.AddBinarySerializer(MsgPack.Key, MsgPack.Default, asDefault);
    }
}
