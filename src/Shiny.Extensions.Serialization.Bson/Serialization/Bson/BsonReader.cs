using System.Buffers.Binary;
using System.Text;

namespace Shiny.Serialization.Bson;


/// <summary>
/// Forward-only BSON 1.1 reader. Open a document or array with <see cref="BeginDocument"/>, walk its elements with
/// <see cref="ReadElement(int, out BsonType, out string)"/>, then read each value body with the matching method or
/// <see cref="Skip"/> it. Malformed input throws <see cref="SerializationFormatException"/>; values that don't fit the
/// CLR type throw <see cref="OverflowException"/>.
/// </summary>
public sealed class BsonReader
{
    /// <summary>The deepest document / array nesting <see cref="Skip"/> walks before rejecting the input.</summary>
    public const int MaxDepth = 512;

    const long MinDateTimeMilliseconds = -62_135_596_800_000L;  // 0001-01-01T00:00:00Z
    const long MaxDateTimeMilliseconds = 253_402_300_799_999L;  // 9999-12-31T23:59:59.999Z
    static readonly long UnixEpochTicks = DateTime.UnixEpoch.Ticks;

    readonly ReadOnlyMemory<byte> data;
    int position;


    /// <summary>Creates a reader over <paramref name="data"/>, positioned at its start.</summary>
    public BsonReader(ReadOnlyMemory<byte> data)
    {
        this.data = data;
    }


    /// <summary>The current byte offset. Settable so callers can peek and rewind.</summary>
    public int Position
    {
        get => this.position;
        set
        {
            if (value < 0 || value > this.data.Length)
                throw new ArgumentOutOfRangeException(nameof(value));

            this.position = value;
        }
    }


    /// <summary>
    /// Reads and validates a document / array length prefix (at least 5, within the data, ending in 0x00).
    /// Returns the end offset (exclusive) of that document, for <see cref="ReadElement(int, out BsonType, out string)"/>.
    /// </summary>
    public int BeginDocument()
    {
        var span = this.data.Span;
        var start = this.position;
        var length = this.ReadInt32();

        if (length < 5)
            throw new SerializationFormatException($"BSON document at offset {start} has an invalid length {length}");

        if (length > span.Length - start)
            throw Truncated();

        var end = start + length;
        if (span[end - 1] != 0)
            throw new SerializationFormatException($"BSON document at offset {start} is missing its terminator");

        return end;
    }


    /// <summary>
    /// Reads the next element header of the document ending at <paramref name="end"/>. Returns false, consuming the
    /// terminator, when the document has no more elements.
    /// </summary>
    public bool ReadElement(int end, out BsonType type, out string name)
    {
        if (!this.ReadElementCore(end, out type, out var utf8Name))
        {
            name = string.Empty;
            return false;
        }
        name = DecodeUtf8(utf8Name);
        return true;
    }


    /// <summary>
    /// Reads the next element header like <see cref="ReadElement(int, out BsonType, out string)"/>, but hands back the
    /// raw UTF-8 name (without its NUL) instead of allocating a string. The span is valid as long as the data is.
    /// </summary>
    public bool ReadElement(int end, out BsonType type, out ReadOnlySpan<byte> utf8Name)
        => this.ReadElementCore(end, out type, out utf8Name);


    /// <summary>Reads a double value body.</summary>
    public double ReadDouble()
    {
        var value = BinaryPrimitives.ReadDoubleLittleEndian(this.Take(8));
        return value;
    }


    /// <summary>Reads a string value body, validating its length and trailing NUL.</summary>
    public string ReadString() => DecodeUtf8(this.ReadStringBytes());


    /// <summary>Reads a binary value body, unwrapping the legacy inner length of subtype 0x02.</summary>
    public byte[] ReadBinary(out BsonBinarySubtype subtype) => this.ReadBinarySpan(out subtype).ToArray();


    /// <summary>
    /// Reads a Guid from a binary value body: subtype 4 (RFC 4122 big-endian) or subtype 3 (legacy C# driver
    /// little-endian layout). Other subtypes or lengths throw <see cref="SerializationFormatException"/>.
    /// </summary>
    public Guid ReadGuid()
    {
        var start = this.position;
        var bytes = this.ReadBinarySpan(out var subtype);
        if (bytes.Length != 16)
            throw new SerializationFormatException($"BSON binary at offset {start} has {bytes.Length} bytes; a Guid needs 16");

        return subtype switch
        {
            BsonBinarySubtype.Uuid => new Guid(bytes, bigEndian: true),
            BsonBinarySubtype.UuidOld => new Guid(bytes),
            _ => throw new SerializationFormatException($"BSON binary at offset {start} has subtype 0x{(byte)subtype:X2}, which isn't a UUID")
        };
    }


    /// <summary>Reads a boolean value body (only 0x00 and 0x01 are valid).</summary>
    public bool ReadBoolean()
    {
        var start = this.position;
        var b = this.Take(1)[0];
        return b switch
        {
            0 => false,
            1 => true,
            _ => throw new SerializationFormatException($"BSON boolean at offset {start} has invalid value 0x{b:X2}")
        };
    }


    /// <summary>Reads a UTC datetime value body. Milliseconds outside the range of <see cref="DateTime"/> throw <see cref="OverflowException"/>.</summary>
    public DateTime ReadDateTime()
    {
        var ms = this.ReadInt64();
        if (ms < MinDateTimeMilliseconds || ms > MaxDateTimeMilliseconds)
            throw new OverflowException($"BSON datetime {ms} ms is outside the range of System.DateTime");

        return new DateTime(UnixEpochTicks + ms * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }


    /// <summary>Reads an int32 value body.</summary>
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(this.Take(4));


    /// <summary>Reads an int64 value body.</summary>
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(this.Take(8));


    /// <summary>
    /// Reads a decimal128 value body. NaN, infinity, and values System.Decimal can't hold exactly throw
    /// <see cref="OverflowException"/>; trailing zeros are dropped when needed to fit the 0-28 scale.
    /// </summary>
    public decimal ReadDecimal128()
    {
        var span = this.Take(16);
        var low = BinaryPrimitives.ReadUInt64LittleEndian(span);
        var high = BinaryPrimitives.ReadUInt64LittleEndian(span[8..]);
        return BsonDecimal128.Decode(high, low);
    }


    /// <summary>
    /// Skips the value body of an element of <paramref name="type"/>, validating its framing. Nested documents are
    /// walked iteratively, up to <see cref="MaxDepth"/> levels.
    /// </summary>
    public void Skip(BsonType type)
    {
        if (type is not (BsonType.Document or BsonType.Array or BsonType.JavaScriptWithScope))
        {
            this.SkipScalar(type);
            return;
        }

        // each frame is a document end offset, plus the end the enclosing code-with-scope must finish at (or -1)
        var frames = new Stack<(int End, int ScopeEnd)>();
        this.PushContainer(frames, type);

        while (frames.Count > 0)
        {
            var frame = frames.Peek();
            if (this.ReadElementCore(frame.End, out var childType, out _))
            {
                if (childType is BsonType.Document or BsonType.Array or BsonType.JavaScriptWithScope)
                    this.PushContainer(frames, childType);
                else
                    this.SkipScalar(childType);
            }
            else
            {
                frames.Pop();
                if (frame.ScopeEnd >= 0 && this.position != frame.ScopeEnd)
                    throw new SerializationFormatException("BSON JavaScript-with-scope length doesn't match its contents");
            }
        }
    }


    void PushContainer(Stack<(int End, int ScopeEnd)> frames, BsonType type)
    {
        if (frames.Count >= MaxDepth)
            throw new SerializationFormatException($"BSON nesting is deeper than {MaxDepth} levels");

        if (type == BsonType.JavaScriptWithScope)
        {
            var start = this.position;
            var total = this.ReadInt32();
            // int32 total + string (int32 length + at least the NUL) + empty document
            if (total < 14)
                throw new SerializationFormatException($"BSON JavaScript-with-scope at offset {start} has an invalid length {total}");

            if (total > this.data.Length - start)
                throw Truncated();

            var scopeEnd = start + total;
            this.ReadStringBytes();
            var end = this.BeginDocument();
            if (end > scopeEnd)
                throw new SerializationFormatException($"BSON JavaScript-with-scope at offset {start} has a scope past its length");

            frames.Push((end, scopeEnd));
        }
        else
        {
            frames.Push((this.BeginDocument(), -1));
        }
    }


    void SkipScalar(BsonType type)
    {
        switch (type)
        {
            case BsonType.Undefined:
            case BsonType.Null:
            case BsonType.MinKey:
            case BsonType.MaxKey:
                break;

            case BsonType.Boolean:
                this.ReadBoolean();
                break;

            case BsonType.Int32:
                this.Take(4);
                break;

            case BsonType.Double:
            case BsonType.DateTime:
            case BsonType.Timestamp:
            case BsonType.Int64:
                this.Take(8);
                break;

            case BsonType.ObjectId:
                this.Take(12);
                break;

            case BsonType.Decimal128:
                this.Take(16);
                break;

            case BsonType.String:
            case BsonType.JavaScript:
            case BsonType.Symbol:
                this.ReadStringBytes();
                break;

            case BsonType.Binary:
                this.ReadBinarySpan(out _);
                break;

            case BsonType.RegularExpression:
                this.ReadCString(this.data.Length);
                this.ReadCString(this.data.Length);
                break;

            case BsonType.DbPointer:
                this.ReadStringBytes();
                this.Take(12);
                break;

            case BsonType.Document:
            case BsonType.Array:
            case BsonType.JavaScriptWithScope:
                this.Skip(type);
                break;

            default:
                throw new SerializationFormatException($"Unknown BSON element type 0x{(byte)type:X2}");
        }
    }


    bool ReadElementCore(int end, out BsonType type, out ReadOnlySpan<byte> utf8Name)
    {
        if (end > this.data.Length)
            throw new ArgumentOutOfRangeException(nameof(end));

        if (this.position >= end)
            throw new SerializationFormatException($"BSON element at offset {this.position} runs past the end of its document");

        var start = this.position;
        var b = this.data.Span[this.position];
        if (b == 0)
        {
            if (this.position != end - 1)
                throw new SerializationFormatException($"BSON document terminator at offset {start} is before the end of the document");

            this.position++;
            type = default;
            utf8Name = default;
            return false;
        }

        if (!IsKnownType(b))
            throw new SerializationFormatException($"Unknown BSON element type 0x{b:X2} at offset {start}");

        this.position++;
        type = (BsonType)b;
        // the name's NUL has to come before the document's own terminator
        utf8Name = this.ReadCString(end - 1);
        return true;
    }


    ReadOnlySpan<byte> ReadCString(int limit)
    {
        var span = this.data.Span;
        var index = span[this.position..limit].IndexOf((byte)0);
        if (index < 0)
            throw new SerializationFormatException($"BSON cstring at offset {this.position} has no terminator");

        var result = span.Slice(this.position, index);
        this.position += index + 1;
        return result;
    }


    ReadOnlySpan<byte> ReadStringBytes()
    {
        var start = this.position;
        var length = this.ReadInt32();
        if (length < 1)
            throw new SerializationFormatException($"BSON string at offset {start} has an invalid length {length}");

        var bytes = this.Take(length);
        if (bytes[^1] != 0)
            throw new SerializationFormatException($"BSON string at offset {start} is missing its terminator");

        return bytes[..^1];
    }


    ReadOnlySpan<byte> ReadBinarySpan(out BsonBinarySubtype subtype)
    {
        var start = this.position;
        var length = this.ReadInt32();
        if (length < 0)
            throw new SerializationFormatException($"BSON binary at offset {start} has an invalid length {length}");

        subtype = (BsonBinarySubtype)this.Take(1)[0];
        var bytes = this.Take(length);

        if (subtype == BsonBinarySubtype.BinaryOld)
        {
            if (length < 4)
                throw new SerializationFormatException($"BSON binary subtype 0x02 at offset {start} is missing its inner length");

            var inner = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            if (inner != length - 4)
                throw new SerializationFormatException($"BSON binary subtype 0x02 at offset {start} has an inner length {inner} that doesn't match {length - 4}");

            bytes = bytes[4..];
        }
        return bytes;
    }


    ReadOnlySpan<byte> Take(int count)
    {
        if (count > this.data.Length - this.position)
            throw Truncated();

        var result = this.data.Span.Slice(this.position, count);
        this.position += count;
        return result;
    }


    static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return BsonWriter.StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new SerializationFormatException("BSON string isn't valid UTF-8", ex);
        }
    }


    static bool IsKnownType(byte b) => b is (>= 0x01 and <= 0x13) or 0x7F or 0xFF;

    static SerializationFormatException Truncated() => new("Unexpected end of data in BSON input");
}
