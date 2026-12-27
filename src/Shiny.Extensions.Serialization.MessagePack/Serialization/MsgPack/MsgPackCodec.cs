
namespace Shiny.Serialization.MsgPack;


/// <summary>Writes and reads one type as MessagePack, without its type: what the non-generic overloads look up by <see cref="Type"/>.</summary>
public abstract class MsgPackCodec
{
    /// <summary>The type this codec writes and reads.</summary>
    public abstract Type Type { get; }

    /// <summary>Writes <paramref name="value"/>, which must be a <see cref="Type"/> (or null).</summary>
    public abstract void WriteBoxed(MsgPackWriter writer, object? value);

    /// <summary>Reads one value as <see cref="Type"/>.</summary>
    public abstract object? ReadBoxed(MsgPackReader reader);
}


/// <summary>
/// Writes and reads <typeparamref name="T"/> as MessagePack. The source generator emits one for each <c>[ShinySerializable]</c>
/// type (and every type reachable from it) and registers it with <see cref="Shiny.MsgPack.Add{T}"/>; write one by hand for a
/// type the generator can't see into.
/// </summary>
public abstract class MsgPackCodec<T> : MsgPackCodec
{
    public sealed override Type Type => typeof(T);

    /// <summary>Writes <paramref name="value"/> as exactly one MessagePack data item (null as MessagePack null).</summary>
    public abstract void Write(MsgPackWriter writer, T value);

    /// <summary>Reads exactly one MessagePack data item.</summary>
    public abstract T Read(MsgPackReader reader);

    public sealed override void WriteBoxed(MsgPackWriter writer, object? value) => this.Write(writer, (T)value!);

    public sealed override object? ReadBoxed(MsgPackReader reader) => this.Read(reader);
}


/// <summary>
/// The registered <see cref="MsgPackCodec{T}"/> for <typeparamref name="T"/>, cached in a static generic field so a typed
/// call never looks anything up.
/// </summary>
public static class MsgPackCodecs<T>
{
    static MsgPackCodec<T>? codec;

    /// <summary>The codec for <typeparamref name="T"/>; throws when nothing registered one.</summary>
    public static MsgPackCodec<T> Instance => codec ?? Shiny.MsgPack.Resolve<T>();

    internal static MsgPackCodec<T>? Current => codec;

    internal static void Set(MsgPackCodec<T> value) => codec = value;
}
