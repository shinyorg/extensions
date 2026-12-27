using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Shiny.Serialization.MsgPack;


/// <summary>
/// Writes MessagePack values straight into an <see cref="IBufferWriter{T}"/>, always picking the smallest encoding.
/// </summary>
public sealed class MsgPackWriter
{
    /// <summary>The extension type code reserved for timestamps.</summary>
    public const sbyte TimestampExtensionType = -1;

    internal const long UnixEpochTicks = 621_355_968_000_000_000L; // DateTime.UnixEpoch.Ticks
    const long TicksPerSecond = TimeSpan.TicksPerSecond;

    readonly IBufferWriter<byte> output;


    /// <summary>Creates a writer that appends to <paramref name="output"/>.</summary>
    public MsgPackWriter(IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        this.output = output;
    }


    /// <summary>Writes nil.</summary>
    public void WriteNil() => this.WriteByte(MsgPackCode.Nil);


    /// <summary>Writes true or false.</summary>
    public void WriteBoolean(bool value) => this.WriteByte(value ? MsgPackCode.True : MsgPackCode.False);


    /// <summary>Writes a signed integer in the smallest integer format that holds it.</summary>
    public void WriteInt64(long value)
    {
        if (value >= 0)
        {
            this.WriteUInt64((ulong)value);
        }
        else if (value >= -32)
        {
            this.WriteByte(unchecked((byte)(sbyte)value));
        }
        else if (value >= sbyte.MinValue)
        {
            var span = this.output.GetSpan(2);
            span[0] = MsgPackCode.Int8;
            span[1] = unchecked((byte)(sbyte)value);
            this.output.Advance(2);
        }
        else if (value >= short.MinValue)
        {
            var span = this.output.GetSpan(3);
            span[0] = MsgPackCode.Int16;
            BinaryPrimitives.WriteInt16BigEndian(span[1..], (short)value);
            this.output.Advance(3);
        }
        else if (value >= int.MinValue)
        {
            var span = this.output.GetSpan(5);
            span[0] = MsgPackCode.Int32;
            BinaryPrimitives.WriteInt32BigEndian(span[1..], (int)value);
            this.output.Advance(5);
        }
        else
        {
            var span = this.output.GetSpan(9);
            span[0] = MsgPackCode.Int64;
            BinaryPrimitives.WriteInt64BigEndian(span[1..], value);
            this.output.Advance(9);
        }
    }


    /// <summary>Writes an unsigned integer in the smallest integer format that holds it.</summary>
    public void WriteUInt64(ulong value)
    {
        if (value <= 0x7F)
        {
            this.WriteByte((byte)value);
        }
        else if (value <= byte.MaxValue)
        {
            var span = this.output.GetSpan(2);
            span[0] = MsgPackCode.UInt8;
            span[1] = (byte)value;
            this.output.Advance(2);
        }
        else if (value <= ushort.MaxValue)
        {
            var span = this.output.GetSpan(3);
            span[0] = MsgPackCode.UInt16;
            BinaryPrimitives.WriteUInt16BigEndian(span[1..], (ushort)value);
            this.output.Advance(3);
        }
        else if (value <= uint.MaxValue)
        {
            var span = this.output.GetSpan(5);
            span[0] = MsgPackCode.UInt32;
            BinaryPrimitives.WriteUInt32BigEndian(span[1..], (uint)value);
            this.output.Advance(5);
        }
        else
        {
            var span = this.output.GetSpan(9);
            span[0] = MsgPackCode.UInt64;
            BinaryPrimitives.WriteUInt64BigEndian(span[1..], value);
            this.output.Advance(9);
        }
    }


    /// <summary>Writes a float32.</summary>
    public void WriteSingle(float value)
    {
        var span = this.output.GetSpan(5);
        span[0] = MsgPackCode.Float32;
        BinaryPrimitives.WriteSingleBigEndian(span[1..], value);
        this.output.Advance(5);
    }


    /// <summary>Writes a float64.</summary>
    public void WriteDouble(double value)
    {
        var span = this.output.GetSpan(9);
        span[0] = MsgPackCode.Float64;
        BinaryPrimitives.WriteDoubleBigEndian(span[1..], value);
        this.output.Advance(9);
    }


    /// <summary>Writes a string as UTF-8, or nil when <paramref name="value"/> is null.</summary>
    public void WriteString(string? value)
    {
        if (value is null)
        {
            this.WriteNil();
        }
        else
        {
            var byteCount = Encoding.UTF8.GetByteCount(value);
            var headerSize = StringHeaderSize(byteCount);
            var span = this.output.GetSpan(headerSize + byteCount);
            WriteStringHeader(span, byteCount);
            var written = Encoding.UTF8.GetBytes(value, span[headerSize..]);
            this.output.Advance(headerSize + written);
        }
    }


    /// <summary>Writes a string from bytes that are already UTF-8.</summary>
    public void WriteString(ReadOnlySpan<byte> utf8)
    {
        var headerSize = StringHeaderSize(utf8.Length);
        var span = this.output.GetSpan(headerSize + utf8.Length);
        WriteStringHeader(span, utf8.Length);
        utf8.CopyTo(span[headerSize..]);
        this.output.Advance(headerSize + utf8.Length);
    }


    /// <summary>Writes a byte array as bin8, bin16 or bin32.</summary>
    public void WriteBinary(ReadOnlySpan<byte> value)
    {
        var length = value.Length;
        var headerSize = length <= byte.MaxValue ? 2 : length <= ushort.MaxValue ? 3 : 5;
        var span = this.output.GetSpan(headerSize + length);
        if (headerSize == 2)
        {
            span[0] = MsgPackCode.Bin8;
            span[1] = (byte)length;
        }
        else if (headerSize == 3)
        {
            span[0] = MsgPackCode.Bin16;
            BinaryPrimitives.WriteUInt16BigEndian(span[1..], (ushort)length);
        }
        else
        {
            span[0] = MsgPackCode.Bin32;
            BinaryPrimitives.WriteUInt32BigEndian(span[1..], (uint)length);
        }
        value.CopyTo(span[headerSize..]);
        this.output.Advance(headerSize + length);
    }


    /// <summary>Writes an array header; the <paramref name="count"/> elements must follow.</summary>
    public void WriteArrayHeader(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        this.WriteContainerHeader(count, MsgPackCode.MinFixArray, MsgPackCode.Array16, MsgPackCode.Array32);
    }


    /// <summary>Writes a map header; <paramref name="count"/> key/value pairs must follow.</summary>
    public void WriteMapHeader(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        this.WriteContainerHeader(count, MsgPackCode.MinFixMap, MsgPackCode.Map16, MsgPackCode.Map32);
    }


    /// <summary>
    /// Writes an extension header (fixext when the length is 1, 2, 4, 8 or 16, otherwise ext8/16/32);
    /// <paramref name="length"/> bytes of payload must follow via <see cref="WriteRaw"/>.
    /// </summary>
    public void WriteExtensionHeader(sbyte type, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var fixCode = length switch
        {
            1 => MsgPackCode.FixExt1,
            2 => MsgPackCode.FixExt2,
            4 => MsgPackCode.FixExt4,
            8 => MsgPackCode.FixExt8,
            16 => MsgPackCode.FixExt16,
            _ => (byte)0
        };

        if (fixCode != 0)
        {
            var span = this.output.GetSpan(2);
            span[0] = fixCode;
            span[1] = unchecked((byte)type);
            this.output.Advance(2);
        }
        else if (length <= byte.MaxValue)
        {
            var span = this.output.GetSpan(3);
            span[0] = MsgPackCode.Ext8;
            span[1] = (byte)length;
            span[2] = unchecked((byte)type);
            this.output.Advance(3);
        }
        else if (length <= ushort.MaxValue)
        {
            var span = this.output.GetSpan(4);
            span[0] = MsgPackCode.Ext16;
            BinaryPrimitives.WriteUInt16BigEndian(span[1..], (ushort)length);
            span[3] = unchecked((byte)type);
            this.output.Advance(4);
        }
        else
        {
            var span = this.output.GetSpan(6);
            span[0] = MsgPackCode.Ext32;
            BinaryPrimitives.WriteUInt32BigEndian(span[1..], (uint)length);
            span[5] = unchecked((byte)type);
            this.output.Advance(6);
        }
    }


    /// <summary>Copies bytes to the output as-is (an extension payload or a pre-encoded value).</summary>
    public void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0)
        {
            var span = this.output.GetSpan(bytes.Length);
            bytes.CopyTo(span);
            this.output.Advance(bytes.Length);
        }
    }


    /// <summary>
    /// Writes a timestamp (extension -1) after converting to UTC (Unspecified is taken as UTC), using timestamp32,
    /// timestamp64 or timestamp96 as the value needs.
    /// </summary>
    public void WriteTimestamp(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value
        };

        var ticks = utc.Ticks - UnixEpochTicks;
        var seconds = Math.DivRem(ticks, TicksPerSecond, out var remainderTicks);
        if (remainderTicks < 0)
        {
            seconds--;
            remainderTicks += TicksPerSecond;
        }
        var nanoseconds = (uint)(remainderTicks * 100);

        if ((ulong)seconds >> 34 == 0)
        {
            if (nanoseconds == 0 && seconds <= uint.MaxValue)
            {
                var span = this.output.GetSpan(6);
                span[0] = MsgPackCode.FixExt4;
                span[1] = unchecked((byte)TimestampExtensionType);
                BinaryPrimitives.WriteUInt32BigEndian(span[2..], (uint)seconds);
                this.output.Advance(6);
            }
            else
            {
                var span = this.output.GetSpan(10);
                span[0] = MsgPackCode.FixExt8;
                span[1] = unchecked((byte)TimestampExtensionType);
                var data64 = ((ulong)nanoseconds << 34) | (ulong)seconds;
                BinaryPrimitives.WriteUInt64BigEndian(span[2..], data64);
                this.output.Advance(10);
            }
        }
        else
        {
            var span = this.output.GetSpan(15);
            span[0] = MsgPackCode.Ext8;
            span[1] = 12;
            span[2] = unchecked((byte)TimestampExtensionType);
            BinaryPrimitives.WriteUInt32BigEndian(span[3..], nanoseconds);
            BinaryPrimitives.WriteInt64BigEndian(span[7..], seconds);
            this.output.Advance(15);
        }
    }


    void WriteByte(byte value)
    {
        var span = this.output.GetSpan(1);
        span[0] = value;
        this.output.Advance(1);
    }


    void WriteContainerHeader(int count, byte fixBase, byte code16, byte code32)
    {
        if (count <= 15)
        {
            this.WriteByte((byte)(fixBase | count));
        }
        else if (count <= ushort.MaxValue)
        {
            var span = this.output.GetSpan(3);
            span[0] = code16;
            BinaryPrimitives.WriteUInt16BigEndian(span[1..], (ushort)count);
            this.output.Advance(3);
        }
        else
        {
            var span = this.output.GetSpan(5);
            span[0] = code32;
            BinaryPrimitives.WriteUInt32BigEndian(span[1..], (uint)count);
            this.output.Advance(5);
        }
    }


    static int StringHeaderSize(int byteCount) => byteCount switch
    {
        <= 31 => 1,
        <= byte.MaxValue => 2,
        <= ushort.MaxValue => 3,
        _ => 5
    };


    static void WriteStringHeader(Span<byte> span, int byteCount)
    {
        if (byteCount <= 31)
        {
            span[0] = (byte)(MsgPackCode.MinFixStr | byteCount);
        }
        else if (byteCount <= byte.MaxValue)
        {
            span[0] = MsgPackCode.Str8;
            span[1] = (byte)byteCount;
        }
        else if (byteCount <= ushort.MaxValue)
        {
            span[0] = MsgPackCode.Str16;
            BinaryPrimitives.WriteUInt16BigEndian(span[1..], (ushort)byteCount);
        }
        else
        {
            span[0] = MsgPackCode.Str32;
            BinaryPrimitives.WriteUInt32BigEndian(span[1..], (uint)byteCount);
        }
    }
}


/// <summary>MessagePack format bytes.</summary>
static class MsgPackCode
{
    public const byte MaxPositiveFixInt = 0x7F;
    public const byte MinFixMap = 0x80;
    public const byte MaxFixMap = 0x8F;
    public const byte MinFixArray = 0x90;
    public const byte MaxFixArray = 0x9F;
    public const byte MinFixStr = 0xA0;
    public const byte MaxFixStr = 0xBF;
    public const byte Nil = 0xC0;
    public const byte NeverUsed = 0xC1;
    public const byte False = 0xC2;
    public const byte True = 0xC3;
    public const byte Bin8 = 0xC4;
    public const byte Bin16 = 0xC5;
    public const byte Bin32 = 0xC6;
    public const byte Ext8 = 0xC7;
    public const byte Ext16 = 0xC8;
    public const byte Ext32 = 0xC9;
    public const byte Float32 = 0xCA;
    public const byte Float64 = 0xCB;
    public const byte UInt8 = 0xCC;
    public const byte UInt16 = 0xCD;
    public const byte UInt32 = 0xCE;
    public const byte UInt64 = 0xCF;
    public const byte Int8 = 0xD0;
    public const byte Int16 = 0xD1;
    public const byte Int32 = 0xD2;
    public const byte Int64 = 0xD3;
    public const byte FixExt1 = 0xD4;
    public const byte FixExt2 = 0xD5;
    public const byte FixExt4 = 0xD6;
    public const byte FixExt8 = 0xD7;
    public const byte FixExt16 = 0xD8;
    public const byte Str8 = 0xD9;
    public const byte Str16 = 0xDA;
    public const byte Str32 = 0xDB;
    public const byte Array16 = 0xDC;
    public const byte Array32 = 0xDD;
    public const byte Map16 = 0xDE;
    public const byte Map32 = 0xDF;
    public const byte MinNegativeFixInt = 0xE0;
}
