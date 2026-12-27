using System.Buffers.Binary;
using System.Globalization;

namespace Shiny.Serialization.MsgPack;


/// <summary>
/// The codecs for primitives and common BCL types, registered before anything else. Where MessagePack has no type of its
/// own, MessagePack-CSharp's choice is followed so other MessagePack readers agree: <see cref="Guid"/> and
/// <see cref="decimal"/> as strings, <see cref="TimeSpan"/> as ticks, <see cref="char"/> as an integer,
/// <see cref="DateTimeOffset"/> as <c>[timestamp, offset minutes]</c>.
/// </summary>
static class MsgPackBuiltIns
{
    public static void Register()
    {
        Add(new Codec<bool>((w, v) => w.WriteBoolean(v), r => r.ReadBoolean()));
        Add(new Codec<byte>((w, v) => w.WriteUInt64(v), r => checked((byte)r.ReadUInt64())));
        Add(new Codec<sbyte>((w, v) => w.WriteInt64(v), r => checked((sbyte)r.ReadInt64())));
        Add(new Codec<short>((w, v) => w.WriteInt64(v), r => checked((short)r.ReadInt64())));
        Add(new Codec<ushort>((w, v) => w.WriteUInt64(v), r => checked((ushort)r.ReadUInt64())));
        Add(new Codec<int>((w, v) => w.WriteInt64(v), r => checked((int)r.ReadInt64())));
        Add(new Codec<uint>((w, v) => w.WriteUInt64(v), r => checked((uint)r.ReadUInt64())));
        Add(new Codec<long>((w, v) => w.WriteInt64(v), r => r.ReadInt64()));
        Add(new Codec<ulong>((w, v) => w.WriteUInt64(v), r => r.ReadUInt64()));
        Add(new Codec<float>((w, v) => w.WriteSingle(v), r => r.ReadSingle()));
        Add(new Codec<double>((w, v) => w.WriteDouble(v), r => r.ReadDouble()));
        Add(new Codec<decimal>((w, v) => w.WriteString(v.ToString(CultureInfo.InvariantCulture)), ReadDecimal));
        Add(new Codec<char>((w, v) => w.WriteUInt64(v), r => checked((char)r.ReadUInt64())));
        Add(new Codec<Guid>((w, v) => w.WriteString(v.ToString("D")), ReadGuid));
        Add(new Codec<DateTime>((w, v) => w.WriteTimestamp(v), r => r.ReadTimestamp()));
        Add(new Codec<DateTimeOffset>(WriteDateTimeOffset, ReadDateTimeOffset));
        Add(new Codec<DateOnly>((w, v) => w.WriteString(v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), r => DateOnly.ParseExact(Text(r), "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        Add(new Codec<TimeOnly>((w, v) => w.WriteString(v.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)), r => TimeOnly.Parse(Text(r), CultureInfo.InvariantCulture)));
        Add(new Codec<TimeSpan>((w, v) => w.WriteInt64(v.Ticks), r => TimeSpan.FromTicks(r.ReadInt64())));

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

        Add(new ReferenceCodec<string>((w, v) => w.WriteString(v), Text));
        Add(new ReferenceCodec<byte[]>((w, v) => w.WriteBinary(v), r => r.ReadBinary()!));
        Add(new ReferenceCodec<Uri>((w, v) => w.WriteString(v.OriginalString), r => new Uri(Text(r), UriKind.RelativeOrAbsolute)));

        Add(new SequenceCodec<string[], string>(static l => l.ToArray()));
        Add(new SequenceCodec<List<string>, string>(static l => l));
        Add(new DictionaryCodec<Dictionary<string, string>, string, string>(static d => d));
    }


    static void Add<T>(MsgPackCodec<T> codec) => Shiny.MsgPack.Add(codec);


    static string Text(MsgPackReader reader)
        => reader.ReadString() ?? throw new SerializationFormatException("Expected a MessagePack string, found nil.");


    static decimal ReadDecimal(MsgPackReader reader) => reader.PeekType() switch
    {
        MsgPackType.Integer => reader.ReadInt64(),
        MsgPackType.Float => (decimal)reader.ReadDouble(),
        _ => decimal.Parse(Text(reader), NumberStyles.Float, CultureInfo.InvariantCulture)
    };


    // A string as MessagePack-CSharp writes it; 16 raw bytes (RFC 9562 order) are read too
    static Guid ReadGuid(MsgPackReader reader)
    {
        if (reader.PeekType() != MsgPackType.Binary)
            return Guid.Parse(Text(reader));

        var bytes = reader.ReadBinary()!;
        if (bytes.Length != 16)
            throw new SerializationFormatException($"Expected 16 bytes for a Guid, found {bytes.Length}.");

        return new Guid(bytes, bigEndian: true);
    }


    // MessagePack-CSharp's layout: [the local clock time stamped as UTC, offset minutes as int16] - not the UTC instant
    static void WriteDateTimeOffset(MsgPackWriter writer, DateTimeOffset value)
    {
        writer.WriteArrayHeader(2);
        writer.WriteTimestamp(new DateTime(value.Ticks, DateTimeKind.Utc));
        writer.WriteInt64((short)value.Offset.TotalMinutes);
    }


    static DateTimeOffset ReadDateTimeOffset(MsgPackReader reader)
    {
        if (reader.PeekType() == MsgPackType.Extension)
            return new DateTimeOffset(reader.ReadTimestamp());

        var count = reader.ReadArrayHeader();
        if (count != 2)
            throw new SerializationFormatException($"Expected [timestamp, offset] for a DateTimeOffset, found an array of {count}.");

        var local = reader.ReadTimestamp();
        var offset = TimeSpan.FromMinutes(reader.ReadInt64());
        return new DateTimeOffset(local.Ticks, offset);
    }


    sealed class Codec<T>(Action<MsgPackWriter, T> write, Func<MsgPackReader, T> read) : MsgPackCodec<T>
    {
        public override void Write(MsgPackWriter writer, T value) => write(writer, value);
        public override T Read(MsgPackReader reader) => read(reader);
    }


    sealed class ReferenceCodec<T>(Action<MsgPackWriter, T> write, Func<MsgPackReader, T> read) : MsgPackCodec<T?> where T : class
    {
        public override void Write(MsgPackWriter writer, T? value)
        {
            if (value is null)
                writer.WriteNil();
            else
                write(writer, value);
        }

        public override T? Read(MsgPackReader reader) => reader.TryReadNil() ? null : read(reader);
    }
}
