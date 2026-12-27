using System.Globalization;

namespace Shiny.Serialization.Bson;


/// <summary>
/// The codecs for primitives and common BCL types, registered before anything else. Integers up to 32 bits are int32,
/// wider ones int64; <see cref="decimal"/> is decimal128, <see cref="Guid"/> binary subtype 4, <see cref="DateTime"/> a
/// UTC datetime (millisecond precision). Types BSON has nothing for are strings (<see cref="DateTimeOffset"/>,
/// <see cref="DateOnly"/>, <see cref="TimeOnly"/>, <see cref="Uri"/>) or ticks (<see cref="TimeSpan"/>).
/// Numbers are read from any numeric BSON type that holds them exactly.
/// </summary>
static class BsonBuiltIns
{
    public static void Register()
    {
        Add(new Codec<bool>(BsonType.Boolean, (w, v) => w.WriteBooleanValue(v), ReadBoolean));
        Add(new Codec<byte>(BsonType.Int32, (w, v) => w.WriteInt32Value(v), (r, t) => checked((byte)ReadInt64(r, t))));
        Add(new Codec<sbyte>(BsonType.Int32, (w, v) => w.WriteInt32Value(v), (r, t) => checked((sbyte)ReadInt64(r, t))));
        Add(new Codec<short>(BsonType.Int32, (w, v) => w.WriteInt32Value(v), (r, t) => checked((short)ReadInt64(r, t))));
        Add(new Codec<ushort>(BsonType.Int32, (w, v) => w.WriteInt32Value(v), (r, t) => checked((ushort)ReadInt64(r, t))));
        Add(new Codec<int>(BsonType.Int32, (w, v) => w.WriteInt32Value(v), (r, t) => checked((int)ReadInt64(r, t))));
        Add(new Codec<uint>(BsonType.Int64, (w, v) => w.WriteInt64Value(v), (r, t) => checked((uint)ReadInt64(r, t))));
        Add(new Codec<long>(BsonType.Int64, (w, v) => w.WriteInt64Value(v), ReadInt64));
        Add(new Codec<ulong>(BsonType.Int64, (w, v) => w.WriteInt64Value(checked((long)v)), (r, t) => checked((ulong)ReadInt64(r, t))));
        Add(new Codec<float>(BsonType.Double, (w, v) => w.WriteDoubleValue(v), (r, t) => (float)ReadDouble(r, t)));
        Add(new Codec<double>(BsonType.Double, (w, v) => w.WriteDoubleValue(v), ReadDouble));
        Add(new Codec<decimal>(BsonType.Decimal128, (w, v) => w.WriteDecimal128Value(v), ReadDecimal));
        Add(new Codec<char>(BsonType.String, (w, v) => w.WriteStringValue(v.ToString()), ReadChar));
        Add(new Codec<Guid>(BsonType.Binary, (w, v) => w.WriteGuidValue(v), ReadGuid));
        Add(new Codec<DateTime>(BsonType.DateTime, (w, v) => w.WriteDateTimeValue(v), ReadDateTime));
        Add(new Codec<DateTimeOffset>(BsonType.String, (w, v) => w.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture)), ReadDateTimeOffset));
        Add(new Codec<DateOnly>(BsonType.String, (w, v) => w.WriteStringValue(v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), (r, t) => DateOnly.ParseExact(ReadText(r, t), "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        Add(new Codec<TimeOnly>(BsonType.String, (w, v) => w.WriteStringValue(v.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)), (r, t) => TimeOnly.Parse(ReadText(r, t), CultureInfo.InvariantCulture)));
        Add(new Codec<TimeSpan>(BsonType.Int64, (w, v) => w.WriteInt64Value(v.Ticks), (r, t) => TimeSpan.FromTicks(ReadInt64(r, t))));

        Add(new NullableCodec<bool>());
        Add(new NullableCodec<byte>());
        Add(new NullableCodec<sbyte>());
        Add(new NullableCodec<short>());
        Add(new NullableCodec<ushort>());
        Add(new NullableCodec<int>());
        Add(new NullableCodec<uint>());
        Add(new NullableCodec<long>());
        Add(new NullableCodec<ulong>());
        Add(new NullableCodec<float>());
        Add(new NullableCodec<double>());
        Add(new NullableCodec<decimal>());
        Add(new NullableCodec<char>());
        Add(new NullableCodec<Guid>());
        Add(new NullableCodec<DateTime>());
        Add(new NullableCodec<DateTimeOffset>());
        Add(new NullableCodec<DateOnly>());
        Add(new NullableCodec<TimeOnly>());
        Add(new NullableCodec<TimeSpan>());

        Add(new ReferenceCodec<string>(BsonType.String, (w, v) => w.WriteStringValue(v), ReadText));
        Add(new ReferenceCodec<byte[]>(BsonType.Binary, (w, v) => w.WriteBinaryValue(v, BsonBinarySubtype.Generic), ReadBytes));
        Add(new ReferenceCodec<Uri>(BsonType.String, (w, v) => w.WriteStringValue(v.OriginalString), (r, t) => new Uri(ReadText(r, t), UriKind.RelativeOrAbsolute)));

        Add(new SequenceCodec<string[], string>(static l => l.ToArray()));
        Add(new SequenceCodec<List<string>, string>(static l => l));
        Add(new DictionaryCodec<Dictionary<string, string>, string>(static d => d));
    }


    static void Add<T>(BsonCodec<T> codec) => Shiny.Bson.Add(codec);


    static SerializationFormatException Unexpected(string expected, BsonType type)
        => new($"Expected a BSON {expected}, found {type}.");


    static bool ReadBoolean(BsonReader reader, BsonType type)
        => type == BsonType.Boolean ? reader.ReadBoolean() : throw Unexpected("boolean", type);


    static long ReadInt64(BsonReader reader, BsonType type)
    {
        switch (type)
        {
            case BsonType.Int32:
                return reader.ReadInt32();

            case BsonType.Int64:
                return reader.ReadInt64();

            case BsonType.Double:
                var d = reader.ReadDouble();
                var whole = Math.Truncate(d);
                if (whole != d || d < long.MinValue || d >= 9223372036854775808d)
                    throw new OverflowException($"The BSON double {d.ToString(CultureInfo.InvariantCulture)} is not a whole number that fits.");
                return (long)d;

            case BsonType.Decimal128:
                var m = reader.ReadDecimal128();
                if (decimal.Truncate(m) != m)
                    throw new OverflowException($"The BSON decimal {m.ToString(CultureInfo.InvariantCulture)} is not a whole number.");
                return decimal.ToInt64(m);

            default:
                throw Unexpected("integer", type);
        }
    }


    static double ReadDouble(BsonReader reader, BsonType type) => type switch
    {
        BsonType.Double => reader.ReadDouble(),
        BsonType.Int32 => reader.ReadInt32(),
        BsonType.Int64 => reader.ReadInt64(),
        BsonType.Decimal128 => (double)reader.ReadDecimal128(),
        _ => throw Unexpected("number", type)
    };


    static decimal ReadDecimal(BsonReader reader, BsonType type) => type switch
    {
        BsonType.Decimal128 => reader.ReadDecimal128(),
        BsonType.Int32 => reader.ReadInt32(),
        BsonType.Int64 => reader.ReadInt64(),
        BsonType.Double => (decimal)reader.ReadDouble(),
        BsonType.String => decimal.Parse(reader.ReadString(), NumberStyles.Float, CultureInfo.InvariantCulture),
        _ => throw Unexpected("decimal", type)
    };


    static string ReadText(BsonReader reader, BsonType type)
        => type is BsonType.String or BsonType.Symbol or BsonType.JavaScript ? reader.ReadString() : throw Unexpected("string", type);


    static char ReadChar(BsonReader reader, BsonType type)
    {
        var text = ReadText(reader, type);
        if (text.Length != 1)
            throw new SerializationFormatException($"Expected a one-character BSON string for a char, found {text.Length} characters.");

        return text[0];
    }


    static byte[] ReadBytes(BsonReader reader, BsonType type)
        => type == BsonType.Binary ? reader.ReadBinary(out _) : throw Unexpected("binary", type);


    static Guid ReadGuid(BsonReader reader, BsonType type) => type switch
    {
        BsonType.Binary => reader.ReadGuid(),
        BsonType.String => Guid.Parse(reader.ReadString()),
        _ => throw Unexpected("UUID", type)
    };


    static DateTime ReadDateTime(BsonReader reader, BsonType type) => type switch
    {
        BsonType.DateTime => reader.ReadDateTime(),
        BsonType.String => DateTime.Parse(reader.ReadString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        _ => throw Unexpected("datetime", type)
    };


    static DateTimeOffset ReadDateTimeOffset(BsonReader reader, BsonType type) => type switch
    {
        BsonType.String => DateTimeOffset.Parse(reader.ReadString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        BsonType.DateTime => new DateTimeOffset(reader.ReadDateTime()),
        _ => throw Unexpected("date string", type)
    };


    sealed class Codec<T>(BsonType bsonType, Action<BsonWriter, T> write, Func<BsonReader, BsonType, T> read) : BsonCodec<T>
    {
        public override void Write(BsonWriter writer, string name, T value)
        {
            writer.WriteName(bsonType, name);
            write(writer, value);
        }

        public override T Read(BsonReader reader, BsonType type) => read(reader, type);
    }


    sealed class ReferenceCodec<T>(BsonType bsonType, Action<BsonWriter, T> write, Func<BsonReader, BsonType, T> read) : BsonCodec<T?> where T : class
    {
        public override void Write(BsonWriter writer, string name, T? value)
        {
            if (value is null)
            {
                writer.WriteNull(name);
                return;
            }
            writer.WriteName(bsonType, name);
            write(writer, value);
        }

        public override T? Read(BsonReader reader, BsonType type)
            => type is BsonType.Null or BsonType.Undefined ? null : read(reader, type);
    }
}
