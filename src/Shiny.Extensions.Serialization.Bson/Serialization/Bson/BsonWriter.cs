using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Shiny.Serialization.Bson;


/// <summary>
/// Forward-only BSON 1.1 writer over its own growable buffer. Write an element with <see cref="WriteName(BsonType, string)"/>
/// followed by the matching value method, or use the whole-element helpers. Documents and arrays are framed with
/// <see cref="BeginDocument"/> / <see cref="EndDocument"/>.
/// </summary>
public sealed class BsonWriter
{
    internal static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static readonly long UnixEpochTicks = DateTime.UnixEpoch.Ticks;
    const int DefaultCapacity = 256;

    byte[] buffer;
    int position;


    /// <summary>Creates a writer with an empty buffer.</summary>
    public BsonWriter()
    {
        this.buffer = new byte[DefaultCapacity];
    }


    /// <summary>Number of bytes written so far.</summary>
    public int Length => this.position;

    /// <summary>The bytes written so far. Invalidated by further writes.</summary>
    public ReadOnlySpan<byte> WrittenSpan => this.buffer.AsSpan(0, this.position);


    /// <summary>Copies the written bytes to <paramref name="output"/>.</summary>
    public void CopyTo(IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Write(this.WrittenSpan);
    }


    /// <summary>Discards everything written, keeping the buffer for reuse.</summary>
    public void Reset() => this.position = 0;


    /// <summary>Starts a document or array by writing a length placeholder. Returns the offset to pass to <see cref="EndDocument"/>.</summary>
    public int BeginDocument()
    {
        var start = this.position;
        this.Ensure(4);
        this.position += 4;
        return start;
    }


    /// <summary>Writes the document terminator and back-patches the length written at <paramref name="start"/>.</summary>
    public void EndDocument(int start)
    {
        if (start < 0 || start > this.position - 4)
            throw new ArgumentOutOfRangeException(nameof(start), "Not an offset returned by BeginDocument");

        this.WriteByte(0);
        BinaryPrimitives.WriteInt32LittleEndian(this.buffer.AsSpan(start, 4), this.position - start);
    }


    /// <summary>Writes an element header: the type byte and the name as a cstring.</summary>
    public void WriteName(BsonType type, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Contains('\0'))
            throw new ArgumentException("BSON element names can't contain a NUL character", nameof(name));

        var count = StrictUtf8.GetByteCount(name);
        this.Ensure(count + 2);
        this.buffer[this.position++] = (byte)type;
        this.position += StrictUtf8.GetBytes(name, this.buffer.AsSpan(this.position));
        this.buffer[this.position++] = 0;
    }


    /// <summary>Writes an element header whose name is an array index ("0", "1", ...), without allocating.</summary>
    public void WriteName(BsonType type, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        this.Ensure(12);
        this.buffer[this.position++] = (byte)type;
        index.TryFormat(this.buffer.AsSpan(this.position), out var written, default, System.Globalization.CultureInfo.InvariantCulture);
        this.position += written;
        this.buffer[this.position++] = 0;
    }


    /// <summary>Writes a double value body.</summary>
    public void WriteDoubleValue(double value)
    {
        this.Ensure(8);
        BinaryPrimitives.WriteDoubleLittleEndian(this.buffer.AsSpan(this.position), value);
        this.position += 8;
    }


    /// <summary>Writes a string value body: int32 byte length (including the NUL), UTF-8 bytes, NUL.</summary>
    public void WriteStringValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var count = StrictUtf8.GetByteCount(value);
        this.Ensure(count + 5);
        BinaryPrimitives.WriteInt32LittleEndian(this.buffer.AsSpan(this.position), count + 1);
        this.position += 4;
        this.position += StrictUtf8.GetBytes(value, this.buffer.AsSpan(this.position));
        this.buffer[this.position++] = 0;
    }


    /// <summary>Writes a binary value body. Subtype <see cref="BsonBinarySubtype.BinaryOld"/> gets the legacy inner length.</summary>
    public void WriteBinaryValue(ReadOnlySpan<byte> value, BsonBinarySubtype subtype)
    {
        if (value.Length > int.MaxValue - 9)
            throw new ArgumentException("Binary value is too large for BSON", nameof(value));

        if (subtype == BsonBinarySubtype.BinaryOld)
        {
            this.Ensure(value.Length + 9);
            this.WriteInt32Value(value.Length + 4);
            this.buffer[this.position++] = (byte)subtype;
            this.WriteInt32Value(value.Length);
        }
        else
        {
            this.Ensure(value.Length + 5);
            this.WriteInt32Value(value.Length);
            this.buffer[this.position++] = (byte)subtype;
        }
        value.CopyTo(this.buffer.AsSpan(this.position));
        this.position += value.Length;
    }


    /// <summary>Writes a boolean value body.</summary>
    public void WriteBooleanValue(bool value) => this.WriteByte(value ? (byte)1 : (byte)0);


    /// <summary>
    /// Writes a UTC datetime value body (int64 milliseconds since the Unix epoch, sub-millisecond ticks truncated toward
    /// the epoch). Unspecified kinds are treated as UTC; local times are converted.
    /// </summary>
    public void WriteDateTimeValue(DateTime value)
    {
        if (value.Kind == DateTimeKind.Local)
            value = value.ToUniversalTime();

        this.WriteInt64Value((value.Ticks - UnixEpochTicks) / TimeSpan.TicksPerMillisecond);
    }


    /// <summary>Writes an int32 value body.</summary>
    public void WriteInt32Value(int value)
    {
        this.Ensure(4);
        BinaryPrimitives.WriteInt32LittleEndian(this.buffer.AsSpan(this.position), value);
        this.position += 4;
    }


    /// <summary>Writes an int64 value body.</summary>
    public void WriteInt64Value(long value)
    {
        this.Ensure(8);
        BinaryPrimitives.WriteInt64LittleEndian(this.buffer.AsSpan(this.position), value);
        this.position += 8;
    }


    /// <summary>Writes a decimal128 value body, keeping the decimal's scale.</summary>
    public void WriteDecimal128Value(decimal value)
    {
        BsonDecimal128.Encode(value, out var high, out var low);
        this.Ensure(16);
        BinaryPrimitives.WriteUInt64LittleEndian(this.buffer.AsSpan(this.position), low);
        BinaryPrimitives.WriteUInt64LittleEndian(this.buffer.AsSpan(this.position + 8), high);
        this.position += 16;
    }


    /// <summary>Writes a Guid as a binary value body, subtype 4 (RFC 4122 big-endian byte order).</summary>
    public void WriteGuidValue(Guid value)
    {
        this.Ensure(21);
        this.WriteInt32Value(16);
        this.buffer[this.position++] = (byte)BsonBinarySubtype.Uuid;
        value.TryWriteBytes(this.buffer.AsSpan(this.position, 16), bigEndian: true, out _);
        this.position += 16;
    }


    /// <summary>Writes a whole null element.</summary>
    public void WriteNull(string name) => this.WriteName(BsonType.Null, name);


    /// <summary>Writes a whole double element.</summary>
    public void WriteDouble(string name, double value)
    {
        this.WriteName(BsonType.Double, name);
        this.WriteDoubleValue(value);
    }


    /// <summary>Writes a whole string element.</summary>
    public void WriteString(string name, string value)
    {
        this.WriteName(BsonType.String, name);
        this.WriteStringValue(value);
    }


    /// <summary>Writes a whole boolean element.</summary>
    public void WriteBoolean(string name, bool value)
    {
        this.WriteName(BsonType.Boolean, name);
        this.WriteBooleanValue(value);
    }


    /// <summary>Writes a whole int32 element.</summary>
    public void WriteInt32(string name, int value)
    {
        this.WriteName(BsonType.Int32, name);
        this.WriteInt32Value(value);
    }


    /// <summary>Writes a whole int64 element.</summary>
    public void WriteInt64(string name, long value)
    {
        this.WriteName(BsonType.Int64, name);
        this.WriteInt64Value(value);
    }


    void WriteByte(byte value)
    {
        this.Ensure(1);
        this.buffer[this.position++] = value;
    }


    void Ensure(int count)
    {
        if (this.buffer.Length - this.position >= count)
            return;

        var required = (long)this.position + count;
        if (required > Array.MaxLength)
            throw new InvalidOperationException("BSON output exceeds the maximum array size");

        var size = Math.Max(required, Math.Min((long)this.buffer.Length * 2, Array.MaxLength));
        Array.Resize(ref this.buffer, (int)size);
    }
}
