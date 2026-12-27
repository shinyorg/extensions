using System.Buffers;
using System.Formats.Cbor;
using Shiny.Serialization;
using Shiny.Serialization.Cbor;

namespace Shiny;


/// <summary>
/// CBOR (RFC 8949) over the codecs registered with <see cref="Cbor"/>. Objects are maps keyed by their property names;
/// <see cref="Guid"/> is tag 37, date/times are tag 0 strings, <c>byte[]</c> is a byte string.
/// </summary>
public sealed class CborBinarySerializer : BinarySerializer
{
    public override string ContentType => "application/cbor";


    protected override void Write<T>(IBufferWriter<byte> writer, T value)
    {
        var cbor = new CborWriter(CborConformanceMode.Lax, convertIndefiniteLengthEncodings: false);
        CborCodecs<T>.Instance.Write(cbor, value);
        Flush(cbor, writer);
    }


    protected override void WriteBoxed(IBufferWriter<byte> writer, object? value, Type type)
    {
        var cbor = new CborWriter(CborConformanceMode.Lax, convertIndefiniteLengthEncodings: false);
        if (value is null && type == typeof(object))
            cbor.WriteNull();
        else
            Cbor.GetCodec(type).WriteBoxed(cbor, value);

        Flush(cbor, writer);
    }


    protected override T Read<T>(ReadOnlyMemory<byte> data)
    {
        var codec = CborCodecs<T>.Instance;
        try
        {
            var reader = new CborReader(data, CborConformanceMode.Lax);
            var value = codec.Read(reader);
            EnsureEnd(reader);
            return value;
        }
        catch (Exception ex) when (IsBadData(ex))
        {
            throw BadData(ex);
        }
    }


    protected override object? ReadBoxed(ReadOnlyMemory<byte> data, Type type)
    {
        var codec = Cbor.GetCodec(type);
        try
        {
            var reader = new CborReader(data, CborConformanceMode.Lax);
            var value = codec.ReadBoxed(reader);
            EnsureEnd(reader);
            return value;
        }
        catch (Exception ex) when (IsBadData(ex))
        {
            throw BadData(ex);
        }
    }


    protected override IEnumerable<T?> ReadArrayItems<T>(ReadOnlyMemory<byte> data) where T : default
    {
        var codec = CborCodecs<T>.Instance;
        var reader = new CborReader(data, CborConformanceMode.Lax);
        var count = Step(() => reader.ReadStartArray());
        var index = 0;
        while (count is null ? Step(() => reader.PeekState()) != CborReaderState.EndArray : index < count)
        {
            yield return Step(() => codec.Read(reader));
            index++;
        }
        Step(() =>
        {
            reader.ReadEndArray();
            return true;
        });
    }


    static void Flush(CborWriter cbor, IBufferWriter<byte> writer)
    {
        var size = cbor.BytesWritten;
        var span = writer.GetSpan(size);
        cbor.Encode(span);
        writer.Advance(size);
    }


    static void EnsureEnd(CborReader reader)
    {
        if (reader.BytesRemaining != 0)
            throw new SerializationFormatException($"CBOR data has {reader.BytesRemaining} byte(s) after the value.");
    }


    // CborReader reports bad data as CborContentException, and a read of the wrong kind of item (a string where a map
    // was expected) as InvalidOperationException; both mean the data doesn't fit the type. A codec missing for a type
    // is the caller's mistake, not the data's, so it goes through untouched.
    static bool IsBadData(Exception ex)
        => ex is CborContentException || (ex is InvalidOperationException && ex is not CodecNotRegisteredException);


    static SerializationFormatException BadData(Exception ex)
        => ex as SerializationFormatException ?? new SerializationFormatException("Invalid CBOR data: " + ex.Message, ex);


    static TResult Step<TResult>(Func<TResult> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (IsBadData(ex))
        {
            throw BadData(ex);
        }
    }
}
