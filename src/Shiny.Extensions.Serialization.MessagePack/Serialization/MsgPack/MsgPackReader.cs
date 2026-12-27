using System.Buffers.Binary;
using System.Text;

namespace Shiny.Serialization.MsgPack;


/// <summary>
/// Reads MessagePack values from a block of memory. A read that fails (wrong type, truncated data) throws
/// <see cref="SerializationFormatException"/> and leaves <see cref="Position"/> where it was.
/// </summary>
public sealed class MsgPackReader
{
    /// <summary>The deepest nesting of arrays, maps and extensions <see cref="Skip"/> will walk into.</summary>
    public const int MaxDepth = 512;

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    readonly ReadOnlyMemory<byte> data;
    int position;


    /// <summary>Creates a reader over <paramref name="data"/>, starting at offset 0.</summary>
    public MsgPackReader(ReadOnlyMemory<byte> data) => this.data = data;


    /// <summary>The byte offset of the next value; set it to rewind after peeking.</summary>
    public int Position
    {
        get => this.position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, this.data.Length);
            this.position = value;
        }
    }


    /// <summary>True when every byte has been read.</summary>
    public bool End => this.position >= this.data.Length;


    /// <summary>The type of the next value, without consuming it.</summary>
    public MsgPackType PeekType()
    {
        var code = this.PeekCode();
        return code switch
        {
            <= MsgPackCode.MaxPositiveFixInt => MsgPackType.Integer,
            <= MsgPackCode.MaxFixMap => MsgPackType.Map,
            <= MsgPackCode.MaxFixArray => MsgPackType.Array,
            <= MsgPackCode.MaxFixStr => MsgPackType.String,
            MsgPackCode.Nil => MsgPackType.Nil,
            MsgPackCode.NeverUsed => throw this.Error("the never-used format byte 0xC1", this.position),
            MsgPackCode.False or MsgPackCode.True => MsgPackType.Boolean,
            MsgPackCode.Bin8 or MsgPackCode.Bin16 or MsgPackCode.Bin32 => MsgPackType.Binary,
            MsgPackCode.Ext8 or MsgPackCode.Ext16 or MsgPackCode.Ext32 => MsgPackType.Extension,
            MsgPackCode.Float32 or MsgPackCode.Float64 => MsgPackType.Float,
            >= MsgPackCode.UInt8 and <= MsgPackCode.Int64 => MsgPackType.Integer,
            >= MsgPackCode.FixExt1 and <= MsgPackCode.FixExt16 => MsgPackType.Extension,
            MsgPackCode.Str8 or MsgPackCode.Str16 or MsgPackCode.Str32 => MsgPackType.String,
            MsgPackCode.Array16 or MsgPackCode.Array32 => MsgPackType.Array,
            MsgPackCode.Map16 or MsgPackCode.Map32 => MsgPackType.Map,
            _ => MsgPackType.Integer // negative fixint 0xE0..0xFF
        };
    }


    /// <summary>Consumes the next value and returns true if it is nil; otherwise returns false and consumes nothing.</summary>
    public bool TryReadNil()
    {
        var isNil = this.PeekCode() == MsgPackCode.Nil;
        if (isNil)
            this.position++;

        return isNil;
    }


    /// <summary>Reads true or false.</summary>
    public bool ReadBoolean()
    {
        var code = this.PeekCode();
        var result = code switch
        {
            MsgPackCode.True => true,
            MsgPackCode.False => false,
            _ => throw this.Mismatch("a boolean", code)
        };
        this.position++;
        return result;
    }


    /// <summary>Reads an integer in any integer format.</summary>
    /// <exception cref="OverflowException">The value is a uint64 above <see cref="long.MaxValue"/>.</exception>
    public long ReadInt64()
    {
        var code = this.PeekCode();
        if (code == MsgPackCode.UInt64)
        {
            var span = this.Need(9);
            var u = BinaryPrimitives.ReadUInt64BigEndian(span[1..]);
            if (u > long.MaxValue)
                throw new OverflowException($"The integer {u} at offset {this.position} does not fit in a signed 64-bit integer.");

            this.position += 9;
            return (long)u;
        }
        return this.ReadSignedInteger(code);
    }


    /// <summary>Reads a non-negative integer in any integer format.</summary>
    /// <exception cref="OverflowException">The value is negative.</exception>
    public ulong ReadUInt64()
    {
        var code = this.PeekCode();
        if (code == MsgPackCode.UInt64)
        {
            var span = this.Need(9);
            this.position += 9;
            return BinaryPrimitives.ReadUInt64BigEndian(span[1..]);
        }

        var start = this.position;
        var value = this.ReadSignedInteger(code);
        if (value < 0)
        {
            this.position = start;
            throw new OverflowException($"The integer {value} at offset {start} is negative and does not fit in an unsigned integer.");
        }
        return (ulong)value;
    }


    /// <summary>Reads a float32, a float64 (narrowed) or an integer as a <see cref="float"/>.</summary>
    public float ReadSingle()
    {
        var code = this.PeekCode();
        if (code == MsgPackCode.Float32)
        {
            var span = this.Need(5);
            this.position += 5;
            return BinaryPrimitives.ReadSingleBigEndian(span[1..]);
        }
        return (float)this.ReadDouble();
    }


    /// <summary>Reads a float32, a float64 or an integer as a <see cref="double"/>.</summary>
    public double ReadDouble()
    {
        var code = this.PeekCode();
        switch (code)
        {
            case MsgPackCode.Float32:
            {
                var span = this.Need(5);
                this.position += 5;
                return BinaryPrimitives.ReadSingleBigEndian(span[1..]);
            }
            case MsgPackCode.Float64:
            {
                var span = this.Need(9);
                this.position += 9;
                return BinaryPrimitives.ReadDoubleBigEndian(span[1..]);
            }
            case MsgPackCode.UInt64:
                return this.ReadUInt64();

            default:
                if (!IsInteger(code))
                    throw this.Mismatch("a float or integer", code);

                return this.ReadSignedInteger(code);
        }
    }


    /// <summary>Reads a string, or null for nil.</summary>
    public string? ReadString()
    {
        if (this.TryReadNil())
            return null;

        var start = this.position;
        var utf8 = this.ReadStringUtf8();
        try
        {
            return StrictUtf8.GetString(utf8.Span);
        }
        catch (DecoderFallbackException ex)
        {
            this.position = start;
            throw new SerializationFormatException($"The string at offset {start} is not valid UTF-8.", ex);
        }
    }


    /// <summary>Reads the raw UTF-8 bytes of a string (nil is not accepted).</summary>
    public ReadOnlyMemory<byte> ReadStringUtf8()
    {
        var code = this.PeekCode();
        var (headerSize, length) = this.ReadStringHeader(code) ?? throw this.Mismatch("a string", code);
        return this.TakePayload(headerSize, length);
    }


    /// <summary>Reads a bin value (or, for older MessagePack writers, a str value's raw bytes), or null for nil.</summary>
    public byte[]? ReadBinary()
    {
        if (this.TryReadNil())
            return null;

        var code = this.PeekCode();
        var header = this.ReadBinaryHeader(code) ?? this.ReadStringHeader(code) ?? throw this.Mismatch("binary", code);
        return this.TakePayload(header.HeaderSize, header.Length).ToArray();
    }


    /// <summary>Reads an array header and returns its element count.</summary>
    public int ReadArrayHeader()
    {
        var code = this.PeekCode();
        var (headerSize, count) = this.ReadArrayHeaderCore(code) ?? throw this.Mismatch("an array", code);
        this.position += headerSize;
        return count;
    }


    /// <summary>Reads a map header and returns its key/value pair count.</summary>
    public int ReadMapHeader()
    {
        var code = this.PeekCode();
        var (headerSize, count) = this.ReadMapHeaderCore(code) ?? throw this.Mismatch("a map", code);
        this.position += headerSize;
        return count;
    }


    /// <summary>Reads an extension header; the payload (<c>Length</c> bytes) follows and can be read with <see cref="ReadRaw"/>.</summary>
    public (sbyte Type, int Length) ReadExtensionHeader()
    {
        var code = this.PeekCode();
        var (headerSize, type, length) = this.ReadExtensionHeaderCore(code) ?? throw this.Mismatch("an extension", code);
        this.position += headerSize;
        return (type, length);
    }


    /// <summary>Reads the next <paramref name="length"/> bytes as-is.</summary>
    public ReadOnlyMemory<byte> ReadRaw(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        this.Need(length);
        var result = this.data.Slice(this.position, length);
        this.position += length;
        return result;
    }


    /// <summary>Reads a timestamp (extension -1, 32, 64 or 96 bit) as a UTC <see cref="DateTime"/>.</summary>
    /// <exception cref="OverflowException">The timestamp lies outside the range of <see cref="DateTime"/>.</exception>
    public DateTime ReadTimestamp()
    {
        var start = this.position;
        var code = this.PeekCode();
        var (headerSize, type, length) = this.ReadExtensionHeaderCore(code) ?? throw this.Mismatch("a timestamp", code);
        if (type != MsgPackWriter.TimestampExtensionType)
            throw new SerializationFormatException($"Expected a timestamp (extension -1) at offset {start} but found extension type {type}.");

        var payload = this.Need(headerSize + length)[headerSize..];
        long seconds;
        uint nanoseconds;
        switch (length)
        {
            case 4:
                seconds = BinaryPrimitives.ReadUInt32BigEndian(payload);
                nanoseconds = 0;
                break;

            case 8:
                var data64 = BinaryPrimitives.ReadUInt64BigEndian(payload);
                nanoseconds = (uint)(data64 >> 34);
                seconds = (long)(data64 & 0x3_FFFF_FFFFUL);
                break;

            case 12:
                nanoseconds = BinaryPrimitives.ReadUInt32BigEndian(payload);
                seconds = BinaryPrimitives.ReadInt64BigEndian(payload[4..]);
                break;

            default:
                throw new SerializationFormatException($"The timestamp at offset {start} has an invalid length of {length} bytes (expected 4, 8 or 12).");
        }

        if (nanoseconds > 999_999_999)
            throw new SerializationFormatException($"The timestamp at offset {start} has {nanoseconds} nanoseconds (must be below 1,000,000,000).");

        // DateTime spans years 1..9999: roughly -62,135,596,800 .. 253,402,300,799 seconds from the Unix epoch
        const long minSeconds = -62_135_596_800L;
        const long maxSeconds = 253_402_300_799L;
        if (seconds < minSeconds || seconds > maxSeconds)
            throw new OverflowException($"The timestamp at offset {start} ({seconds} seconds from the Unix epoch) is outside the range of DateTime.");

        var ticks = MsgPackWriter.UnixEpochTicks + seconds * TimeSpan.TicksPerSecond + nanoseconds / 100;
        if (ticks > DateTime.MaxValue.Ticks)
            throw new OverflowException($"The timestamp at offset {start} is outside the range of DateTime.");

        this.position += headerSize + length;
        return new DateTime(ticks, DateTimeKind.Utc);
    }


    /// <summary>
    /// Skips exactly one complete value, including everything nested inside it. Nesting deeper than
    /// <see cref="MaxDepth"/> throws <see cref="SerializationFormatException"/>.
    /// </summary>
    public void Skip()
    {
        var start = this.position;
        try
        {
            this.SkipCore();
        }
        catch
        {
            this.position = start;
            throw;
        }
    }


    void SkipCore()
    {
        // remaining[d] = values still to skip at depth d; an explicit stack so hostile input cannot overflow the call stack
        Span<long> remaining = stackalloc long[MaxDepth + 1];
        var depth = 0;
        remaining[0] = 1;

        while (depth >= 0)
        {
            if (remaining[depth] == 0)
            {
                depth--;
            }
            else
            {
                remaining[depth]--;
                var children = this.SkipOne();
                if (children >= 0)
                {
                    depth++;
                    if (depth > MaxDepth)
                        throw new SerializationFormatException($"Nesting at offset {this.position} exceeds the maximum depth of {MaxDepth}.");

                    remaining[depth] = children;
                }
            }
        }
    }


    // skips a scalar (returns -1) or a container header (returns the number of child values that follow)
    long SkipOne()
    {
        var code = this.PeekCode();

        var array = this.ReadArrayHeaderCore(code);
        if (array is { } a)
        {
            this.position += a.HeaderSize;
            return a.Count;
        }

        var map = this.ReadMapHeaderCore(code);
        if (map is { } m)
        {
            this.position += m.HeaderSize;
            return 2L * m.Count;
        }

        var payload = this.ReadStringHeader(code) ?? this.ReadBinaryHeader(code);
        if (payload is { } p)
        {
            this.TakePayload(p.HeaderSize, p.Length);
            return -1;
        }

        var ext = this.ReadExtensionHeaderCore(code);
        if (ext is { } e)
        {
            this.TakePayload(e.HeaderSize, e.Length);
            return -1;
        }

        var size = code switch
        {
            <= MsgPackCode.MaxPositiveFixInt => 1,
            >= MsgPackCode.MinNegativeFixInt => 1,
            MsgPackCode.Nil or MsgPackCode.False or MsgPackCode.True => 1,
            MsgPackCode.UInt8 or MsgPackCode.Int8 => 2,
            MsgPackCode.UInt16 or MsgPackCode.Int16 => 3,
            MsgPackCode.UInt32 or MsgPackCode.Int32 or MsgPackCode.Float32 => 5,
            MsgPackCode.UInt64 or MsgPackCode.Int64 or MsgPackCode.Float64 => 9,
            _ => throw this.Error("the never-used format byte 0xC1", this.position)
        };
        this.Need(size);
        this.position += size;
        return -1;
    }


    long ReadSignedInteger(byte code)
    {
        if (code <= MsgPackCode.MaxPositiveFixInt)
        {
            this.position++;
            return code;
        }
        if (code >= MsgPackCode.MinNegativeFixInt)
        {
            this.position++;
            return unchecked((sbyte)code);
        }

        long value;
        int size;
        switch (code)
        {
            case MsgPackCode.UInt8:
                value = this.Need(2)[1];
                size = 2;
                break;
            case MsgPackCode.UInt16:
                value = BinaryPrimitives.ReadUInt16BigEndian(this.Need(3)[1..]);
                size = 3;
                break;
            case MsgPackCode.UInt32:
                value = BinaryPrimitives.ReadUInt32BigEndian(this.Need(5)[1..]);
                size = 5;
                break;
            case MsgPackCode.Int8:
                value = unchecked((sbyte)this.Need(2)[1]);
                size = 2;
                break;
            case MsgPackCode.Int16:
                value = BinaryPrimitives.ReadInt16BigEndian(this.Need(3)[1..]);
                size = 3;
                break;
            case MsgPackCode.Int32:
                value = BinaryPrimitives.ReadInt32BigEndian(this.Need(5)[1..]);
                size = 5;
                break;
            case MsgPackCode.Int64:
                value = BinaryPrimitives.ReadInt64BigEndian(this.Need(9)[1..]);
                size = 9;
                break;
            default:
                throw this.Mismatch("an integer", code);
        }
        this.position += size;
        return value;
    }


    static bool IsInteger(byte code) =>
        code <= MsgPackCode.MaxPositiveFixInt ||
        code >= MsgPackCode.MinNegativeFixInt ||
        code is >= MsgPackCode.UInt8 and <= MsgPackCode.Int64;


    (int HeaderSize, int Length)? ReadStringHeader(byte code)
    {
        if (code is >= MsgPackCode.MinFixStr and <= MsgPackCode.MaxFixStr)
            return (1, code & 0x1F);

        return code switch
        {
            MsgPackCode.Str8 => (2, this.Need(2)[1]),
            MsgPackCode.Str16 => (3, BinaryPrimitives.ReadUInt16BigEndian(this.Need(3)[1..])),
            MsgPackCode.Str32 => (5, this.ToLength(BinaryPrimitives.ReadUInt32BigEndian(this.Need(5)[1..]))),
            _ => null
        };
    }


    (int HeaderSize, int Length)? ReadBinaryHeader(byte code) => code switch
    {
        MsgPackCode.Bin8 => (2, this.Need(2)[1]),
        MsgPackCode.Bin16 => (3, BinaryPrimitives.ReadUInt16BigEndian(this.Need(3)[1..])),
        MsgPackCode.Bin32 => (5, this.ToLength(BinaryPrimitives.ReadUInt32BigEndian(this.Need(5)[1..]))),
        _ => null
    };


    (int HeaderSize, int Count)? ReadArrayHeaderCore(byte code)
    {
        (int HeaderSize, int Count)? header = code switch
        {
            >= MsgPackCode.MinFixArray and <= MsgPackCode.MaxFixArray => (1, code & 0x0F),
            MsgPackCode.Array16 => (3, BinaryPrimitives.ReadUInt16BigEndian(this.Need(3)[1..])),
            MsgPackCode.Array32 => (5, this.ToLength(BinaryPrimitives.ReadUInt32BigEndian(this.Need(5)[1..]))),
            _ => null
        };
        // every element takes at least one byte, so a count past the remaining data is malformed
        if (header is { } h)
            this.EnsureElements(h.HeaderSize, h.Count);

        return header;
    }


    (int HeaderSize, int Count)? ReadMapHeaderCore(byte code)
    {
        (int HeaderSize, int Count)? header = code switch
        {
            >= MsgPackCode.MinFixMap and <= MsgPackCode.MaxFixMap => (1, code & 0x0F),
            MsgPackCode.Map16 => (3, BinaryPrimitives.ReadUInt16BigEndian(this.Need(3)[1..])),
            MsgPackCode.Map32 => (5, this.ToLength(BinaryPrimitives.ReadUInt32BigEndian(this.Need(5)[1..]))),
            _ => null
        };
        if (header is { } h)
            this.EnsureElements(h.HeaderSize, 2L * h.Count);

        return header;
    }


    (int HeaderSize, sbyte Type, int Length)? ReadExtensionHeaderCore(byte code)
    {
        (int HeaderSize, sbyte Type, int Length)? header = code switch
        {
            MsgPackCode.FixExt1 => (2, (sbyte)this.Need(2)[1], 1),
            MsgPackCode.FixExt2 => (2, (sbyte)this.Need(2)[1], 2),
            MsgPackCode.FixExt4 => (2, (sbyte)this.Need(2)[1], 4),
            MsgPackCode.FixExt8 => (2, (sbyte)this.Need(2)[1], 8),
            MsgPackCode.FixExt16 => (2, (sbyte)this.Need(2)[1], 16),
            MsgPackCode.Ext8 => (3, (sbyte)this.Need(3)[2], this.Need(3)[1]),
            MsgPackCode.Ext16 => (4, (sbyte)this.Need(4)[3], BinaryPrimitives.ReadUInt16BigEndian(this.Need(4)[1..])),
            MsgPackCode.Ext32 => (6, (sbyte)this.Need(6)[5], this.ToLength(BinaryPrimitives.ReadUInt32BigEndian(this.Need(6)[1..]))),
            _ => null
        };
        if (header is { } h)
            this.Need(h.HeaderSize + (long)h.Length);

        return header;
    }


    ReadOnlyMemory<byte> TakePayload(int headerSize, int length)
    {
        this.Need(headerSize + (long)length);
        var result = this.data.Slice(this.position + headerSize, length);
        this.position += headerSize + length;
        return result;
    }


    void EnsureElements(int headerSize, long elements)
    {
        var available = this.data.Length - this.position - headerSize;
        if (elements > available)
            throw new SerializationFormatException($"The container at offset {this.position} declares {elements} elements but only {available} bytes remain.");
    }


    int ToLength(uint length)
    {
        if (length > int.MaxValue)
            throw new SerializationFormatException($"The length {length} at offset {this.position} is too large.");

        return (int)length;
    }


    byte PeekCode()
    {
        if (this.position >= this.data.Length)
            throw new SerializationFormatException($"Unexpected end of data at offset {this.position}.");

        return this.data.Span[this.position];
    }


    // the bytes from the current position, which must hold at least `count` of them
    ReadOnlySpan<byte> Need(long count)
    {
        var available = this.data.Length - this.position;
        if (count > available)
            throw new SerializationFormatException($"Unexpected end of data at offset {this.position}: needed {count} bytes but only {available} remain.");

        return this.data.Span.Slice(this.position, (int)count);
    }


    SerializationFormatException Mismatch(string expected, byte code) =>
        new($"Expected {expected} at offset {this.position} but found {Describe(code)} (0x{code:X2}).");


    SerializationFormatException Error(string what, int offset) =>
        new($"Malformed MessagePack: found {what} at offset {offset}.");


    static string Describe(byte code) => code switch
    {
        <= MsgPackCode.MaxPositiveFixInt => "an integer",
        <= MsgPackCode.MaxFixMap => "a map",
        <= MsgPackCode.MaxFixArray => "an array",
        <= MsgPackCode.MaxFixStr => "a string",
        MsgPackCode.Nil => "nil",
        MsgPackCode.NeverUsed => "the never-used byte",
        MsgPackCode.False or MsgPackCode.True => "a boolean",
        MsgPackCode.Bin8 or MsgPackCode.Bin16 or MsgPackCode.Bin32 => "binary",
        MsgPackCode.Ext8 or MsgPackCode.Ext16 or MsgPackCode.Ext32 => "an extension",
        MsgPackCode.Float32 or MsgPackCode.Float64 => "a float",
        >= MsgPackCode.UInt8 and <= MsgPackCode.Int64 => "an integer",
        >= MsgPackCode.FixExt1 and <= MsgPackCode.FixExt16 => "an extension",
        MsgPackCode.Str8 or MsgPackCode.Str16 or MsgPackCode.Str32 => "a string",
        MsgPackCode.Array16 or MsgPackCode.Array32 => "an array",
        MsgPackCode.Map16 or MsgPackCode.Map32 => "a map",
        _ => "an integer"
    };
}
