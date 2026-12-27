using Shiny.Serialization;
using Shiny.Serialization.Cbor;

namespace Shiny;


/// <summary>
/// The shared CBOR serializer and the codecs it uses. Source-generated module initializers (emitted for assemblies that
/// use <c>[ShinySerializable]</c> and reference this package) call <see cref="Add{T}"/> before <c>Main</c>; nothing is
/// ever discovered by reflection.
/// </summary>
public static class Cbor
{
    static readonly object syncLock = new();
    static readonly Dictionary<Type, CborCodec> codecs = new();

    static Cbor() => CborBuiltIns.Register();

    /// <summary>The DI key the CBOR serializer is registered under as an <see cref="IBinarySerializer"/>.</summary>
    public const string Key = "cbor";

    /// <summary>The shared CBOR serializer.</summary>
    public static CborBinarySerializer Default { get; } = new();


    /// <summary>
    /// Registers <paramref name="codec"/> for <typeparamref name="T"/>. The first codec registered for a type wins, so a
    /// type generated in more than one assembly (or registered by hand first) keeps one codec.
    /// </summary>
    public static void Add<T>(CborCodec<T> codec)
    {
        if (codec is null) throw new ArgumentNullException(nameof(codec));
        lock (syncLock)
        {
            if (codecs.TryAdd(typeof(T), codec))
                CborCodecs<T>.Set(codec);
        }
    }


    /// <summary>Whether a codec is registered for <paramref name="type"/>.</summary>
    public static bool IsRegistered(Type type)
    {
        lock (syncLock)
            return codecs.ContainsKey(type);
    }


    /// <summary>The codec registered for <paramref name="type"/>; throws when there is none.</summary>
    public static CborCodec GetCodec(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        lock (syncLock)
        {
            if (codecs.TryGetValue(type, out var codec))
                return codec;
        }
        throw BinarySerializer.NotRegistered("Cbor", type);
    }


    // Reached only when the static generic cache is empty: running this class's static constructor registers the
    // built-ins, which may be what was asked for.
    internal static CborCodec<T> Resolve<T>()
        => CborCodecs<T>.Current ?? throw BinarySerializer.NotRegistered("Cbor", typeof(T));
}
