using Shiny.Serialization;
using Shiny.Serialization.MsgPack;

namespace Shiny;


/// <summary>
/// The shared MessagePack serializer and the codecs it uses. Source-generated module initializers (emitted for assemblies that
/// use <c>[ShinySerializable]</c> and reference this package) call <see cref="Add{T}"/> before <c>Main</c>; nothing is
/// ever discovered by reflection.
/// </summary>
public static class MsgPack
{
    static readonly object syncLock = new();
    static readonly Dictionary<Type, MsgPackCodec> codecs = new();

    static MsgPack() => MsgPackBuiltIns.Register();

    /// <summary>The DI key the MessagePack serializer is registered under as an <see cref="IBinarySerializer"/>.</summary>
    public const string Key = "msgpack";

    /// <summary>The shared MessagePack serializer.</summary>
    public static MsgPackBinarySerializer Default { get; } = new();


    /// <summary>
    /// Registers <paramref name="codec"/> for <typeparamref name="T"/>. The first codec registered for a type wins, so a
    /// type generated in more than one assembly (or registered by hand first) keeps one codec.
    /// </summary>
    public static void Add<T>(MsgPackCodec<T> codec)
    {
        if (codec is null) throw new ArgumentNullException(nameof(codec));
        lock (syncLock)
        {
            if (codecs.TryAdd(typeof(T), codec))
                MsgPackCodecs<T>.Set(codec);
        }
    }


    /// <summary>Whether a codec is registered for <paramref name="type"/>.</summary>
    public static bool IsRegistered(Type type)
    {
        lock (syncLock)
            return codecs.ContainsKey(type);
    }


    /// <summary>The codec registered for <paramref name="type"/>; throws when there is none.</summary>
    public static MsgPackCodec GetCodec(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        lock (syncLock)
        {
            if (codecs.TryGetValue(type, out var codec))
                return codec;
        }
        throw BinarySerializer.NotRegistered("MessagePack", type);
    }


    // Reached only when the static generic cache is empty: running this class's static constructor registers the
    // built-ins, which may be what was asked for.
    internal static MsgPackCodec<T> Resolve<T>()
        => MsgPackCodecs<T>.Current ?? throw BinarySerializer.NotRegistered("MessagePack", typeof(T));
}
