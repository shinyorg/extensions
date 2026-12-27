using System.Formats.Cbor;

namespace Shiny.Serialization.Cbor;


/// <summary>Writes and reads one type as CBOR, without its type: what the non-generic overloads look up by <see cref="Type"/>.</summary>
public abstract class CborCodec
{
    /// <summary>The type this codec writes and reads.</summary>
    public abstract Type Type { get; }

    /// <summary>Writes <paramref name="value"/>, which must be a <see cref="Type"/> (or null).</summary>
    public abstract void WriteBoxed(CborWriter writer, object? value);

    /// <summary>Reads one value as <see cref="Type"/>.</summary>
    public abstract object? ReadBoxed(CborReader reader);
}


/// <summary>
/// Writes and reads <typeparamref name="T"/> as CBOR. The source generator emits one for each <c>[ShinySerializable]</c>
/// type (and every type reachable from it) and registers it with <see cref="Shiny.Cbor.Add{T}"/>; write one by hand for a
/// type the generator can't see into.
/// </summary>
public abstract class CborCodec<T> : CborCodec
{
    public sealed override Type Type => typeof(T);

    /// <summary>Writes <paramref name="value"/> as exactly one CBOR data item (null as CBOR null).</summary>
    public abstract void Write(CborWriter writer, T value);

    /// <summary>Reads exactly one CBOR data item.</summary>
    public abstract T Read(CborReader reader);

    public sealed override void WriteBoxed(CborWriter writer, object? value) => this.Write(writer, (T)value!);

    public sealed override object? ReadBoxed(CborReader reader) => this.Read(reader);
}


/// <summary>
/// The registered <see cref="CborCodec{T}"/> for <typeparamref name="T"/>, cached in a static generic field so a typed
/// call never looks anything up.
/// </summary>
public static class CborCodecs<T>
{
    static CborCodec<T>? codec;

    /// <summary>The codec for <typeparamref name="T"/>; throws when nothing registered one.</summary>
    public static CborCodec<T> Instance => codec ?? Shiny.Cbor.Resolve<T>();

    internal static CborCodec<T>? Current => codec;

    internal static void Set(CborCodec<T> value) => codec = value;
}
