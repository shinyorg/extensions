using System.Formats.Cbor;
using System.Globalization;

namespace Shiny.Serialization.Cbor;


/// <summary>The codecs for primitives and common BCL types, registered before anything else.</summary>
static class CborBuiltIns
{
    // Tags from the IANA CBOR tag registry
    const CborTag UriTag = (CborTag)32;
    const CborTag UuidTag = (CborTag)37;
    const CborTag FullDateTag = (CborTag)1004;


    public static void Register()
    {
        Add(new Codec<bool>((w, v) => w.WriteBoolean(v), r => r.ReadBoolean()));
        Add(new Codec<byte>((w, v) => w.WriteUInt32(v), r => checked((byte)r.ReadUInt32())));
        Add(new Codec<sbyte>((w, v) => w.WriteInt32(v), r => checked((sbyte)r.ReadInt32())));
        Add(new Codec<short>((w, v) => w.WriteInt32(v), r => checked((short)r.ReadInt32())));
        Add(new Codec<ushort>((w, v) => w.WriteUInt32(v), r => checked((ushort)r.ReadUInt32())));
        Add(new Codec<int>((w, v) => w.WriteInt32(v), r => r.ReadInt32()));
        Add(new Codec<uint>((w, v) => w.WriteUInt32(v), r => r.ReadUInt32()));
        Add(new Codec<long>((w, v) => w.WriteInt64(v), r => r.ReadInt64()));
        Add(new Codec<ulong>((w, v) => w.WriteUInt64(v), r => r.ReadUInt64()));
        Add(new Codec<float>((w, v) => w.WriteSingle(v), ReadSingle));
        Add(new Codec<double>((w, v) => w.WriteDouble(v), ReadDouble));
        Add(new Codec<decimal>((w, v) => w.WriteDecimal(v), r => r.ReadDecimal()));
        Add(new Codec<char>((w, v) => w.WriteTextString(v.ToString()), ReadChar));
        Add(new Codec<Guid>(WriteGuid, ReadGuid));
        Add(new Codec<DateTime>(WriteDateTime, ReadDateTime));
        Add(new Codec<DateTimeOffset>((w, v) => w.WriteDateTimeOffset(v), r => r.ReadDateTimeOffset()));
        Add(new Codec<DateOnly>(WriteDateOnly, ReadDateOnly));
        Add(new Codec<TimeOnly>((w, v) => w.WriteTextString(v.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)), ReadTimeOnly));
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

        Add(new ReferenceCodec<string>((w, v) => w.WriteTextString(v), r => r.ReadTextString()));
        Add(new ReferenceCodec<byte[]>((w, v) => w.WriteByteString(v), r => r.ReadByteString()));
        Add(new ReferenceCodec<Uri>(WriteUri, ReadUri));

        Add(new SequenceCodec<string[], string>(static l => l.ToArray()));
        Add(new SequenceCodec<List<string>, string>(static l => l));
        Add(new DictionaryCodec<Dictionary<string, string>, string, string>(static d => d));
    }


    static void Add<T>(CborCodec<T> codec) => Shiny.Cbor.Add(codec);


    static float ReadSingle(CborReader reader) => reader.PeekState() switch
    {
        CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger => reader.ReadInt64(),
        _ => reader.ReadSingle()
    };


    static double ReadDouble(CborReader reader) => reader.PeekState() switch
    {
        CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger => reader.ReadInt64(),
        _ => reader.ReadDouble()
    };


    static char ReadChar(CborReader reader)
    {
        var text = reader.ReadTextString();
        if (text.Length != 1)
            throw new SerializationFormatException($"Expected a one-character CBOR text string for a char, found {text.Length} characters.");

        return text[0];
    }


    // RFC 9562 / IANA tag 37: the 16 bytes in network (big-endian) order
    static void WriteGuid(CborWriter writer, Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        writer.WriteTag(UuidTag);
        writer.WriteByteString(bytes);
    }


    static Guid ReadGuid(CborReader reader)
    {
        if (reader.PeekState() == CborReaderState.Tag)
        {
            var tag = reader.ReadTag();
            if (tag != UuidTag)
                throw new SerializationFormatException($"Expected CBOR tag 37 (UUID) for a Guid, found tag {(ulong)tag}.");
        }

        if (reader.PeekState() == CborReaderState.TextString)
            return Guid.Parse(reader.ReadTextString());

        var bytes = reader.ReadByteString();
        if (bytes.Length != 16)
            throw new SerializationFormatException($"Expected 16 bytes for a Guid, found {bytes.Length}.");

        return new Guid(bytes, bigEndian: true);
    }


    // tag 0 (an RFC 3339 string): a UTC or local DateTime keeps its offset, an unspecified one is written as UTC
    static void WriteDateTime(CborWriter writer, DateTime value)
    {
        var offset = value.Kind == DateTimeKind.Local
            ? new DateTimeOffset(value)
            : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));

        writer.WriteDateTimeOffset(offset);
    }


    static DateTime ReadDateTime(CborReader reader)
    {
        var value = reader.ReadDateTimeOffset();
        return value.Offset == TimeSpan.Zero ? value.UtcDateTime : value.LocalDateTime;
    }


    // RFC 8943: tag 1004 over an RFC 3339 full-date string
    static void WriteDateOnly(CborWriter writer, DateOnly value)
    {
        writer.WriteTag(FullDateTag);
        writer.WriteTextString(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }


    static DateOnly ReadDateOnly(CborReader reader)
    {
        if (reader.PeekState() == CborReaderState.Tag)
            reader.ReadTag();

        return DateOnly.ParseExact(reader.ReadTextString(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }


    static TimeOnly ReadTimeOnly(CborReader reader)
        => TimeOnly.Parse(reader.ReadTextString(), CultureInfo.InvariantCulture);


    static void WriteUri(CborWriter writer, Uri value)
    {
        writer.WriteTag(UriTag);
        writer.WriteTextString(value.OriginalString);
    }


    static Uri ReadUri(CborReader reader)
    {
        if (reader.PeekState() == CborReaderState.Tag)
            reader.ReadTag();

        return new Uri(reader.ReadTextString(), UriKind.RelativeOrAbsolute);
    }


    sealed class Codec<T>(Action<CborWriter, T> write, Func<CborReader, T> read) : CborCodec<T>
    {
        public override void Write(CborWriter writer, T value) => write(writer, value);
        public override T Read(CborReader reader) => read(reader);
    }


    sealed class ReferenceCodec<T>(Action<CborWriter, T> write, Func<CborReader, T> read) : CborCodec<T?> where T : class
    {
        public override void Write(CborWriter writer, T? value)
        {
            if (value is null)
                writer.WriteNull();
            else
                write(writer, value);
        }

        public override T? Read(CborReader reader)
        {
            if (reader.PeekState() != CborReaderState.Null)
                return read(reader);

            reader.ReadNull();
            return null;
        }
    }
}
