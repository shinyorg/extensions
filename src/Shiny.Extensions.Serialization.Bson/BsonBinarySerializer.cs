using System.Buffers;
using Shiny.Serialization;
using Shiny.Serialization.Bson;

namespace Shiny;


/// <summary>
/// BSON over the codecs registered with <see cref="Bson"/>. A BSON value is always a document, so the top-level value must
/// be an object or a string-keyed dictionary (anything else throws <see cref="NotSupportedException"/>), and
/// <see cref="IBinarySerializer.DeserializeAsyncEnumerable{T}"/> reads a stream of consecutive documents, as
/// <c>mongodump</c> writes them.
/// </summary>
public sealed class BsonBinarySerializer : BinarySerializer
{
    public override string ContentType => "application/bson";


    protected override void Write<T>(IBufferWriter<byte> writer, T value)
    {
        if (value is null)
            throw new NotSupportedException("BSON cannot write null as the top-level value: a BSON value is always a document.");

        var bson = new BsonWriter();
        BsonCodecs<T>.Instance.AsDocument().WriteDocument(bson, value);
        bson.CopyTo(writer);
    }


    protected override void WriteBoxed(IBufferWriter<byte> writer, object? value, Type type)
    {
        var bson = new BsonWriter();
        Bson.GetCodec(type).WriteDocumentBoxed(bson, value);
        bson.CopyTo(writer);
    }


    protected override T Read<T>(ReadOnlyMemory<byte> data)
    {
        var codec = BsonCodecs<T>.Instance.AsDocument();
        var reader = new BsonReader(data);
        var value = codec.ReadDocument(reader);
        EnsureEnd(reader, data.Length);
        return value;
    }


    protected override object? ReadBoxed(ReadOnlyMemory<byte> data, Type type)
    {
        var codec = Bson.GetCodec(type);
        var reader = new BsonReader(data);
        var value = codec.ReadDocumentBoxed(reader);
        EnsureEnd(reader, data.Length);
        return value;
    }


    protected override IEnumerable<T?> ReadArrayItems<T>(ReadOnlyMemory<byte> data) where T : default
    {
        var codec = BsonCodecs<T>.Instance.AsDocument();
        var reader = new BsonReader(data);
        while (reader.Position < data.Length)
            yield return codec.ReadDocument(reader);
    }


    static void EnsureEnd(BsonReader reader, int length)
    {
        if (reader.Position != length)
            throw new SerializationFormatException($"BSON data has {length - reader.Position} byte(s) after the document.");
    }
}
