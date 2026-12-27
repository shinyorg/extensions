using System.Globalization;
using System.Runtime.CompilerServices;

namespace Shiny.Serialization.Bson;


/// <summary><see cref="Nullable{T}"/> over <typeparamref name="T"/>'s codec: null as a BSON null.</summary>
public sealed class NullableCodec<T> : BsonCodec<T?> where T : struct
{
    public override void Write(BsonWriter writer, string name, T? value)
    {
        if (value.HasValue)
            BsonCodecs<T>.Instance.Write(writer, name, value.GetValueOrDefault());
        else
            writer.WriteNull(name);
    }

    public override T? Read(BsonReader reader, BsonType type)
        => type is BsonType.Null or BsonType.Undefined ? null : BsonCodecs<T>.Instance.Read(reader, type);
}


/// <summary>An enum as its underlying integer. The generator supplies <typeparamref name="TUnderlying"/>, so nothing is looked up.</summary>
public sealed class EnumCodec<TEnum, TUnderlying> : BsonCodec<TEnum>
    where TEnum : struct, Enum
    where TUnderlying : struct
{
    public override void Write(BsonWriter writer, string name, TEnum value)
        => BsonCodecs<TUnderlying>.Instance.Write(writer, name, Unsafe.As<TEnum, TUnderlying>(ref value));

    public override TEnum Read(BsonReader reader, BsonType type)
    {
        var raw = BsonCodecs<TUnderlying>.Instance.Read(reader, type);
        return Unsafe.As<TUnderlying, TEnum>(ref raw);
    }
}


/// <summary>An enum as its name (from <c>JsonStringEnumConverter</c> / <c>[JsonStringEnumMemberName]</c>); a number is read too.</summary>
public sealed class EnumStringCodec<TEnum, TUnderlying> : BsonCodec<TEnum>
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

    public override void Write(BsonWriter writer, string name, TEnum value)
    {
        if (this.names.TryGetValue(value, out var text))
            writer.WriteString(name, text);
        else
            BsonCodecs<TUnderlying>.Instance.Write(writer, name, Unsafe.As<TEnum, TUnderlying>(ref value));
    }

    public override TEnum Read(BsonReader reader, BsonType type)
    {
        if (type != BsonType.String)
        {
            var raw = BsonCodecs<TUnderlying>.Instance.Read(reader, type);
            return Unsafe.As<TUnderlying, TEnum>(ref raw);
        }

        var name = reader.ReadString();
        return this.values.TryGetValue(name, out var value)
            ? value
            : throw new SerializationFormatException($"'{name}' is not a value of {typeof(TEnum).Name}.");
    }
}


/// <summary>
/// A collection as a BSON array (a document keyed "0", "1", ...). Read into a <see cref="List{T}"/> and handed to
/// <c>create</c>, which the generator supplies for the declared type.
/// </summary>
public sealed class SequenceCodec<TCollection, TItem>(Func<List<TItem>, TCollection> create) : BsonCodec<TCollection?>
    where TCollection : IEnumerable<TItem>
{
    public override void Write(BsonWriter writer, string name, TCollection? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
            return;
        }

        var codec = BsonCodecs<TItem>.Instance;
        writer.WriteName(BsonType.Array, name);
        var start = writer.BeginDocument();
        var index = 0;
        foreach (var item in value)
            codec.Write(writer, BsonIndex.Name(index++), item);

        writer.EndDocument(start);
    }

    public override TCollection? Read(BsonReader reader, BsonType type)
    {
        if (type is BsonType.Null or BsonType.Undefined)
            return default;

        if (type != BsonType.Array)
            throw Unexpected(type);

        var codec = BsonCodecs<TItem>.Instance;
        var list = new List<TItem>();
        var end = reader.BeginDocument();
        while (reader.ReadElement(end, out BsonType itemType, out ReadOnlySpan<byte> _))
            list.Add(codec.Read(reader, itemType));

        return create(list);
    }
}


/// <summary>A string-keyed dictionary as a BSON document: the keys are its element names. It can be a top-level value.</summary>
public sealed class DictionaryCodec<TDictionary, TValue>(Func<Dictionary<string, TValue>, TDictionary> create)
    : BsonCodec<TDictionary?>, IBsonDocumentCodec<TDictionary?>
    where TDictionary : IEnumerable<KeyValuePair<string, TValue>>
{
    public override void Write(BsonWriter writer, string name, TDictionary? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteName(BsonType.Document, name);
        this.WriteDocument(writer, value);
    }

    public void WriteDocument(BsonWriter writer, TDictionary? value)
    {
        if (value is null)
            throw new NotSupportedException("BSON cannot write null as the top-level value: a BSON value is always a document.");

        var codec = BsonCodecs<TValue>.Instance;
        var start = writer.BeginDocument();
        foreach (var pair in value)
            codec.Write(writer, pair.Key, pair.Value);

        writer.EndDocument(start);
    }

    public override TDictionary? Read(BsonReader reader, BsonType type)
    {
        if (type is BsonType.Null or BsonType.Undefined)
            return default;

        if (type != BsonType.Document)
            throw Unexpected(type);

        return this.ReadDocument(reader);
    }

    public TDictionary? ReadDocument(BsonReader reader)
    {
        var codec = BsonCodecs<TValue>.Instance;
        var dictionary = new Dictionary<string, TValue>();
        var end = reader.BeginDocument();
        while (reader.ReadElement(end, out BsonType valueType, out string key))
            dictionary[key] = codec.Read(reader, valueType);

        return create(dictionary);
    }
}


/// <summary>
/// A dictionary with keys that aren't strings (integers, Guid, enums...) as a BSON document: each key becomes its element
/// name through <c>toName</c> and back through <c>fromName</c>, which the generator supplies. It can be a top-level value.
/// </summary>
public sealed class KeyedDictionaryCodec<TDictionary, TKey, TValue>(
    Func<TKey, string> toName,
    Func<string, TKey> fromName,
    Func<Dictionary<TKey, TValue>, TDictionary> create
) : BsonCodec<TDictionary?>, IBsonDocumentCodec<TDictionary?>
    where TDictionary : IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    public override void Write(BsonWriter writer, string name, TDictionary? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteName(BsonType.Document, name);
        this.WriteDocument(writer, value);
    }

    public void WriteDocument(BsonWriter writer, TDictionary? value)
    {
        if (value is null)
            throw new NotSupportedException("BSON cannot write null as the top-level value: a BSON value is always a document.");

        var codec = BsonCodecs<TValue>.Instance;
        var start = writer.BeginDocument();
        foreach (var pair in value)
            codec.Write(writer, toName(pair.Key), pair.Value);

        writer.EndDocument(start);
    }

    public override TDictionary? Read(BsonReader reader, BsonType type)
    {
        if (type is BsonType.Null or BsonType.Undefined)
            return default;

        if (type != BsonType.Document)
            throw Unexpected(type);

        return this.ReadDocument(reader);
    }

    public TDictionary? ReadDocument(BsonReader reader)
    {
        var codec = BsonCodecs<TValue>.Instance;
        var dictionary = new Dictionary<TKey, TValue>();
        var end = reader.BeginDocument();
        while (reader.ReadElement(end, out BsonType valueType, out string name))
        {
            TKey key;
            try
            {
                key = fromName(name);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or IndexOutOfRangeException)
            {
                throw new SerializationFormatException($"'{name}' is not a valid {typeof(TKey).Name} key.", ex);
            }
            dictionary[key] = codec.Read(reader, valueType);
        }
        return create(dictionary);
    }
}


/// <summary>What the generated polymorphic codecs call to write and find a type discriminator.</summary>
public static class BsonPolymorphism
{
    /// <summary>Writes the discriminator element: a string, or an int32.</summary>
    public static void WriteDiscriminator(BsonWriter writer, string key, object discriminator)
    {
        if (discriminator is string text)
            writer.WriteString(key, text);
        else
            writer.WriteInt32(key, Convert.ToInt32(discriminator, CultureInfo.InvariantCulture));
    }


    /// <summary>
    /// The value of <paramref name="key"/> in the document at the reader's position, wherever it is in the document: a
    /// <see cref="string"/>, a <see cref="long"/>, or null when it has no such element. Moves the reader; the caller puts
    /// <see cref="BsonReader.Position"/> back.
    /// </summary>
    public static object? FindDiscriminator(BsonReader reader, string key)
    {
        var end = reader.BeginDocument();
        while (reader.ReadElement(end, out BsonType type, out string name))
        {
            var found = name == key;
            if (found && type == BsonType.String)
                return reader.ReadString();

            if (found && type == BsonType.Int32)
                return (long)reader.ReadInt32();

            if (found && type == BsonType.Int64)
                return reader.ReadInt64();

            reader.Skip(type);
        }
        return null;
    }
}


/// <summary>Array element names ("0", "1", ...), made once.</summary>
static class BsonIndex
{
    static readonly string[] names = Enumerable.Range(0, 256).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();

    public static string Name(int index)
        => index < names.Length ? names[index] : index.ToString(CultureInfo.InvariantCulture);
}
