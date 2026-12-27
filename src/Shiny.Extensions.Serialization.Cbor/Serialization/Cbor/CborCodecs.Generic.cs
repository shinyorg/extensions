using System.Formats.Cbor;
using System.Runtime.CompilerServices;

namespace Shiny.Serialization.Cbor;


/// <summary><see cref="Nullable{T}"/> over <typeparamref name="T"/>'s codec: null as CBOR null.</summary>
public sealed class NullableCodec<T> : CborCodec<T?> where T : struct
{
    public override void Write(CborWriter writer, T? value)
    {
        if (value.HasValue)
            CborCodecs<T>.Instance.Write(writer, value.GetValueOrDefault());
        else
            writer.WriteNull();
    }

    public override T? Read(CborReader reader)
    {
        if (reader.PeekState() != CborReaderState.Null)
            return CborCodecs<T>.Instance.Read(reader);

        reader.ReadNull();
        return null;
    }
}


/// <summary>An enum as its underlying integer. The generator supplies <typeparamref name="TUnderlying"/>, so nothing is looked up.</summary>
public sealed class EnumCodec<TEnum, TUnderlying> : CborCodec<TEnum>
    where TEnum : struct, Enum
    where TUnderlying : struct
{
    public override void Write(CborWriter writer, TEnum value)
        => CborCodecs<TUnderlying>.Instance.Write(writer, Unsafe.As<TEnum, TUnderlying>(ref value));

    public override TEnum Read(CborReader reader)
    {
        var raw = CborCodecs<TUnderlying>.Instance.Read(reader);
        return Unsafe.As<TUnderlying, TEnum>(ref raw);
    }
}


/// <summary>An enum as its name (from <c>JsonStringEnumConverter</c> / <c>[JsonStringEnumMemberName]</c>); a number is read too.</summary>
public sealed class EnumStringCodec<TEnum, TUnderlying> : CborCodec<TEnum>
    where TEnum : struct, Enum
    where TUnderlying : struct
{
    readonly Dictionary<TEnum, string> names = new();
    readonly Dictionary<string, TEnum> values = new(StringComparer.OrdinalIgnoreCase);

    public EnumStringCodec(params (TEnum Value, string Name)[] members)
    {
        foreach (var (value, name) in members)
        {
            this.names.TryAdd(value, name);
            this.values.TryAdd(name, value);
        }
    }

    public override void Write(CborWriter writer, TEnum value)
    {
        if (this.names.TryGetValue(value, out var name))
            writer.WriteTextString(name);
        else
            CborCodecs<TUnderlying>.Instance.Write(writer, Unsafe.As<TEnum, TUnderlying>(ref value));
    }

    public override TEnum Read(CborReader reader)
    {
        if (reader.PeekState() != CborReaderState.TextString)
        {
            var raw = CborCodecs<TUnderlying>.Instance.Read(reader);
            return Unsafe.As<TUnderlying, TEnum>(ref raw);
        }

        var name = reader.ReadTextString();
        return this.values.TryGetValue(name, out var value)
            ? value
            : throw new SerializationFormatException($"'{name}' is not a value of {typeof(TEnum).Name}.");
    }
}


/// <summary>
/// A collection as a CBOR array. Read into a <see cref="List{T}"/> and handed to <c>create</c>, which the generator
/// supplies for the declared type (<c>l => l</c>, <c>l => l.ToArray()</c>, <c>l => new HashSet&lt;T&gt;(l)</c>).
/// </summary>
public sealed class SequenceCodec<TCollection, TItem>(Func<List<TItem>, TCollection> create) : CborCodec<TCollection?>
    where TCollection : IEnumerable<TItem>
{
    public override void Write(CborWriter writer, TCollection? value)
    {
        if (value is null)
        {
            writer.WriteNull();
            return;
        }

        var codec = CborCodecs<TItem>.Instance;
        var items = value as IReadOnlyCollection<TItem> ?? value.ToList();
        writer.WriteStartArray(items.Count);
        foreach (var item in items)
            codec.Write(writer, item);

        writer.WriteEndArray();
    }

    public override TCollection? Read(CborReader reader)
    {
        if (reader.PeekState() == CborReaderState.Null)
        {
            reader.ReadNull();
            return default;
        }

        var codec = CborCodecs<TItem>.Instance;
        var count = reader.ReadStartArray();
        var list = new List<TItem>(count ?? 4);
        while (reader.PeekState() != CborReaderState.EndArray)
            list.Add(codec.Read(reader));

        reader.ReadEndArray();
        return create(list);
    }
}


/// <summary>A dictionary as a CBOR map, keys through their own codec. <c>create</c> turns the read <see cref="Dictionary{TKey,TValue}"/> into the declared type.</summary>
public sealed class DictionaryCodec<TDictionary, TKey, TValue>(Func<Dictionary<TKey, TValue>, TDictionary> create) : CborCodec<TDictionary?>
    where TDictionary : IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    public override void Write(CborWriter writer, TDictionary? value)
    {
        if (value is null)
        {
            writer.WriteNull();
            return;
        }

        var keys = CborCodecs<TKey>.Instance;
        var values = CborCodecs<TValue>.Instance;
        var pairs = value as IReadOnlyCollection<KeyValuePair<TKey, TValue>> ?? value.ToList();
        writer.WriteStartMap(pairs.Count);
        foreach (var pair in pairs)
        {
            keys.Write(writer, pair.Key);
            values.Write(writer, pair.Value);
        }
        writer.WriteEndMap();
    }

    public override TDictionary? Read(CborReader reader)
    {
        if (reader.PeekState() == CborReaderState.Null)
        {
            reader.ReadNull();
            return default;
        }

        var keys = CborCodecs<TKey>.Instance;
        var values = CborCodecs<TValue>.Instance;
        var count = reader.ReadStartMap();
        var dictionary = new Dictionary<TKey, TValue>(count ?? 4);
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            var key = keys.Read(reader);
            dictionary[key] = values.Read(reader);
        }
        reader.ReadEndMap();
        return create(dictionary);
    }
}


/// <summary>What the generated codecs call: null checks, and writing and finding a type discriminator.</summary>
public static class CborPolymorphism
{
    /// <summary>Reads a CBOR null and returns true when one is next; otherwise reads nothing.</summary>
    public static bool TryReadNull(CborReader reader)
    {
        if (reader.PeekState() != CborReaderState.Null)
            return false;

        reader.ReadNull();
        return true;
    }


    /// <summary>Writes a discriminator value: a string, or an integer.</summary>
    public static void WriteDiscriminator(CborWriter writer, object discriminator)
    {
        if (discriminator is string text)
            writer.WriteTextString(text);
        else
            writer.WriteInt64(Convert.ToInt64(discriminator, System.Globalization.CultureInfo.InvariantCulture));
    }


    /// <summary>
    /// The value of <paramref name="key"/> in the map encoded in <paramref name="encoded"/>, wherever it is in the map:
    /// a <see cref="string"/>, a <see cref="long"/>, or null when the map has no such key.
    /// </summary>
    public static object? FindDiscriminator(ReadOnlyMemory<byte> encoded, string key)
    {
        var reader = new CborReader(encoded, CborConformanceMode.Lax);
        reader.ReadStartMap();
        object? found = null;
        var searching = true;
        while (searching && reader.PeekState() != CborReaderState.EndMap)
        {
            var isText = reader.PeekState() == CborReaderState.TextString;
            var isMatch = isText && reader.ReadTextString() == key;
            if (!isText)
                reader.SkipValue();

            if (isMatch)
            {
                found = reader.PeekState() == CborReaderState.TextString ? reader.ReadTextString() : reader.ReadInt64();
                searching = false;
            }
            else
            {
                reader.SkipValue();
            }
        }
        return found;
    }
}
