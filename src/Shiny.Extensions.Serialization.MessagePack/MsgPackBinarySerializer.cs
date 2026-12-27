using System.Buffers;
using Shiny.Serialization;
using Shiny.Serialization.MsgPack;

namespace Shiny;


/// <summary>
/// MessagePack over the codecs registered with <see cref="MsgPack"/>. Objects are maps keyed by their property names;
/// <see cref="DateTime"/> is the timestamp extension (-1), <see cref="Guid"/> and <see cref="decimal"/> are strings, as
/// MessagePack-CSharp writes them.
/// </summary>
public sealed class MsgPackBinarySerializer : BinarySerializer
{
    public override string ContentType => "application/vnd.msgpack";


    protected override void Write<T>(IBufferWriter<byte> writer, T value)
        => MsgPackCodecs<T>.Instance.Write(new MsgPackWriter(writer), value);


    protected override void WriteBoxed(IBufferWriter<byte> writer, object? value, Type type)
    {
        var msgpack = new MsgPackWriter(writer);
        if (value is null && type == typeof(object))
            msgpack.WriteNil();
        else
            MsgPack.GetCodec(type).WriteBoxed(msgpack, value);
    }


    protected override T Read<T>(ReadOnlyMemory<byte> data)
    {
        var codec = MsgPackCodecs<T>.Instance;
        var reader = new MsgPackReader(data);
        var value = codec.Read(reader);
        EnsureEnd(reader);
        return value;
    }


    protected override object? ReadBoxed(ReadOnlyMemory<byte> data, Type type)
    {
        var codec = MsgPack.GetCodec(type);
        var reader = new MsgPackReader(data);
        var value = codec.ReadBoxed(reader);
        EnsureEnd(reader);
        return value;
    }


    protected override IEnumerable<T?> ReadArrayItems<T>(ReadOnlyMemory<byte> data) where T : default
    {
        var codec = MsgPackCodecs<T>.Instance;
        var reader = new MsgPackReader(data);
        var count = reader.ReadArrayHeader();
        for (var i = 0; i < count; i++)
            yield return codec.Read(reader);
    }


    static void EnsureEnd(MsgPackReader reader)
    {
        if (!reader.End)
            throw new SerializationFormatException("MessagePack data has bytes after the value.");
    }
}
