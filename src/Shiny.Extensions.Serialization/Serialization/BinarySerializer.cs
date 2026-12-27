using System.Buffers;
using System.Runtime.CompilerServices;

namespace Shiny.Serialization;


/// <summary>
/// The base the binary formats (CBOR, MessagePack, BSON) build on: a format only writes one value to a buffer and
/// reads one back from memory, and every <see cref="IBinarySerializer"/> overload is made from those.
/// </summary>
public abstract class BinarySerializer : IBinarySerializer
{
    public abstract string ContentType { get; }

    /// <summary>Writes <paramref name="value"/> as <typeparamref name="T"/>.</summary>
    protected abstract void Write<T>(IBufferWriter<byte> writer, T value);

    /// <summary>Writes <paramref name="value"/> as <paramref name="type"/>.</summary>
    protected abstract void WriteBoxed(IBufferWriter<byte> writer, object? value, Type type);

    /// <summary>Reads a <typeparamref name="T"/> from the whole of <paramref name="data"/>.</summary>
    protected abstract T Read<T>(ReadOnlyMemory<byte> data);

    /// <summary>Reads a <paramref name="type"/> from the whole of <paramref name="data"/>.</summary>
    protected abstract object? ReadBoxed(ReadOnlyMemory<byte> data, Type type);

    /// <summary>Reads the elements of the top-level array in <paramref name="data"/>, one at a time.</summary>
    protected abstract IEnumerable<T?> ReadArrayItems<T>(ReadOnlyMemory<byte> data);


    public byte[] Serialize<T>(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        this.Serialize(buffer, value);
        return buffer.WrittenSpan.ToArray();
    }


    public byte[] Serialize(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        this.WriteBoxed(buffer, value, value?.GetType() ?? typeof(object));
        return buffer.WrittenSpan.ToArray();
    }


    public byte[] Serialize(object? value, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        var buffer = new ArrayBufferWriter<byte>();
        this.WriteBoxed(buffer, value, type);
        return buffer.WrittenSpan.ToArray();
    }


    public void Serialize<T>(IBufferWriter<byte> writer, T value)
    {
        if (writer is null) throw new ArgumentNullException(nameof(writer));

        // Serialize<object>(x) means "whatever x is": there is no metadata for object itself
        if (typeof(T) == typeof(object))
            this.WriteBoxed(writer, value, value?.GetType() ?? typeof(object));
        else
            this.Write(writer, value);
    }


    public T Deserialize<T>(ReadOnlyMemory<byte> data) => this.Read<T>(data);


    public T Deserialize<T>(ReadOnlySequence<byte> data)
        => this.Read<T>(data.IsSingleSegment ? data.First : data.ToArray());


    public object? Deserialize(ReadOnlyMemory<byte> data, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return this.ReadBoxed(data, type);
    }


    public async Task SerializeAsync<T>(Stream stream, T value, CancellationToken cancellationToken = default)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        var buffer = new ArrayBufferWriter<byte>();
        this.Serialize(buffer, value);
        await stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
    }


    public async ValueTask<T?> DeserializeAsync<T>(Stream stream, CancellationToken cancellationToken = default)
    {
        var data = await ReadAllAsync(stream, cancellationToken).ConfigureAwait(false);
        return this.Read<T>(data);
    }


    public async IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var data = await ReadAllAsync(stream, cancellationToken).ConfigureAwait(false);
        foreach (var item in this.ReadArrayItems<T>(data))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }


    static async Task<ReadOnlyMemory<byte>> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));

        if (stream is MemoryStream ms && ms.TryGetBuffer(out var segment))
        {
            var start = (int)ms.Position;
            ms.Position = ms.Length;
            return segment.AsMemory(start, (int)ms.Length - start);
        }

        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return copy.GetBuffer().AsMemory(0, (int)copy.Length);
    }


    /// <summary>The error every format gives for a type nothing registered.</summary>
    public static CodecNotRegisteredException NotRegistered(string format, Type type) => new(
        $"No {format} codec registered for type '{type.FullName}'. Mark it (or a type that contains it) with " +
        $"[ShinySerializable], or add [assembly: ShinySerializable(typeof({type.Name}))] for a type you don't own, " +
        $"in a project that references Shiny.Extensions.Serialization.{format}."
    );
}
