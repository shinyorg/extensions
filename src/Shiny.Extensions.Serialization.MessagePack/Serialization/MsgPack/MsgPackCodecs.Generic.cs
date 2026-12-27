using System.Runtime.CompilerServices;

namespace Shiny.Serialization.MsgPack;


/// <summary><see cref="Nullable{T}"/> over <typeparamref name="T"/>'s codec: null as nil.</summary>
public sealed class NullableCodec<T> : MsgPackCodec<T?> where T : struct
{
    public override void Write(MsgPackWriter writer, T? value)
    {
        if (value.HasValue)
            MsgPackCodecs<T>.Instance.Write(writer, value.GetValueOrDefault());
        else
            writer.WriteNil();
    }

    public override T? Read(MsgPackReader reader)
        => reader.TryReadNil() ? null : MsgPackCodecs<T>.Instance.Read(reader);
}


/// <summary>An enum as its underlying integer. The generator supplies <typeparamref name="TUnderlying"/>, so nothing is looked up.</summary>
public sealed class EnumCodec<TEnum, TUnderlying> : MsgPackCodec<TEnum>
    where TEnum : struct, Enum
    where TUnderlying : struct
{
    public override void Write(MsgPackWriter writer, TEnum value)
        => MsgPackCodecs<TUnderlying>.Instance.Write(writer, Unsafe.As<TEnum, TUnderlying>(ref value));

    public override TEnum Read(MsgPackReader reader)
    {
        var raw = MsgPackCodecs<TUnderlying>.Instance.Read(reader);
        return Unsafe.As<TUnderlying, TEnum>(ref raw);
    }
}


/// <summary>An enum as its name (from <c>JsonStringEnumConverter</c> / <c>[JsonStringEnumMemberName]</c>); a number is read too.</summary>
public sealed class EnumStringCodec<TEnum, TUnderlying> : MsgPackCodec<TEnum>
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

    public override void Write(MsgPackWriter writer, TEnum value)
    {
        if (this.names.TryGetValue(value, out var name))
            writer.WriteString(name);
        else
            MsgPackCodecs<TUnderlying>.Instance.Write(writer, Unsafe.As<TEnum, TUnderlying>(ref value));
    }

    public override TEnum Read(MsgPackReader reader)
    {
        if (reader.PeekType() != MsgPackType.String)
        {
            var raw = MsgPackCodecs<TUnderlying>.Instance.Read(reader);
            return Unsafe.As<TUnderlying, TEnum>(ref raw);
        }

        var name = reader.ReadString()!;
        return this.values.TryGetValue(name, out var value)
            ? value
            : throw new SerializationFormatException($"'{name}' is not a value of {typeof(TEnum).Name}.");
    }
}


/// <summary>
/// A collection as a MessagePack array. Read into a <see cref="List{T}"/> and handed to <c>create</c>, which the
/// generator supplies for the declared type.
/// </summary>
public sealed class SequenceCodec<TCollection, TItem>(Func<List<TItem>, TCollection> create) : MsgPackCodec<TCollection?>
    where TCollection : IEnumerable<TItem>
{
    public override void Write(MsgPackWriter writer, TCollection? value)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        var codec = MsgPackCodecs<TItem>.Instance;
        var items = value as IReadOnlyCollection<TItem> ?? value.ToList();
        writer.WriteArrayHeader(items.Count);
        foreach (var item in items)
            codec.Write(writer, item);
    }

    public override TCollection? Read(MsgPackReader reader)
    {
        if (reader.TryReadNil())
            return default;

        var codec = MsgPackCodecs<TItem>.Instance;
        var count = reader.ReadArrayHeader();
        var list = new List<TItem>(count);
        for (var i = 0; i < count; i++)
            list.Add(codec.Read(reader));

        return create(list);
    }
}


/// <summary>A dictionary as a MessagePack map, keys through their own codec.</summary>
public sealed class DictionaryCodec<TDictionary, TKey, TValue>(Func<Dictionary<TKey, TValue>, TDictionary> create) : MsgPackCodec<TDictionary?>
    where TDictionary : IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    public override void Write(MsgPackWriter writer, TDictionary? value)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        var keys = MsgPackCodecs<TKey>.Instance;
        var values = MsgPackCodecs<TValue>.Instance;
        var pairs = value as IReadOnlyCollection<KeyValuePair<TKey, TValue>> ?? value.ToList();
        writer.WriteMapHeader(pairs.Count);
        foreach (var pair in pairs)
        {
            keys.Write(writer, pair.Key);
            values.Write(writer, pair.Value);
        }
    }

    public override TDictionary? Read(MsgPackReader reader)
    {
        if (reader.TryReadNil())
            return default;

        var keys = MsgPackCodecs<TKey>.Instance;
        var values = MsgPackCodecs<TValue>.Instance;
        var count = reader.ReadMapHeader();
        var dictionary = new Dictionary<TKey, TValue>(count);
        for (var i = 0; i < count; i++)
        {
            var key = keys.Read(reader);
            dictionary[key] = values.Read(reader);
        }
        return create(dictionary);
    }
}


/// <summary>What the generated polymorphic codecs call to write and find a type discriminator.</summary>
public static class MsgPackPolymorphism
{
    /// <summary>Writes a discriminator value: a string, or an integer.</summary>
    public static void WriteDiscriminator(MsgPackWriter writer, object discriminator)
    {
        if (discriminator is string text)
            writer.WriteString(text);
        else
            writer.WriteInt64(Convert.ToInt64(discriminator, System.Globalization.CultureInfo.InvariantCulture));
    }


    /// <summary>
    /// The value of <paramref name="key"/> in the map at the reader's position, wherever it is in the map: a
    /// <see cref="string"/>, a <see cref="long"/>, or null when the map has no such key. Moves the reader; the caller
    /// puts <see cref="MsgPackReader.Position"/> back.
    /// </summary>
    public static object? FindDiscriminator(MsgPackReader reader, string key)
    {
        var count = reader.ReadMapHeader();
        for (var i = 0; i < count; i++)
        {
            var isText = reader.PeekType() == MsgPackType.String;
            var isMatch = isText && reader.ReadString() == key;
            if (!isText)
                reader.Skip();

            if (isMatch)
                return reader.PeekType() == MsgPackType.String ? reader.ReadString() : reader.ReadInt64();

            reader.Skip();
        }
        return null;
    }
}
