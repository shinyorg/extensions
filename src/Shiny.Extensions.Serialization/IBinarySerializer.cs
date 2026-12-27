using System.Buffers;

namespace Shiny;


/// <summary>
/// Serializes objects to and from bytes: JSON's UTF-8 (<see cref="Json.Default"/>), CBOR, MessagePack or BSON.
/// </summary>
/// <remarks>
/// Every overload resolves the type's metadata from what source generators registered — never by
/// reflection. The <see cref="object"/> overloads look a type up by <see cref="Type"/>: without one
/// the value's runtime type is used, so pass the declared base type when it is polymorphic and the
/// discriminator must be written.
/// </remarks>
public interface IBinarySerializer
{
    /// <summary>The MIME type of what this serializer writes, e.g. <c>application/cbor</c>.</summary>
    string ContentType { get; }

    /// <summary>Serializes <paramref name="value"/> as <typeparamref name="T"/>.</summary>
    byte[] Serialize<T>(T value);

    /// <summary>Serializes <paramref name="value"/> as its runtime type; null writes the format's null.</summary>
    byte[] Serialize(object? value);

    /// <summary>Serializes <paramref name="value"/> as <paramref name="type"/>.</summary>
    byte[] Serialize(object? value, Type type);

    /// <summary>Serializes <paramref name="value"/> as <typeparamref name="T"/> into <paramref name="writer"/>.</summary>
    void Serialize<T>(IBufferWriter<byte> writer, T value);

    /// <summary>Deserializes <paramref name="data"/> to <typeparamref name="T"/>.</summary>
    T Deserialize<T>(ReadOnlyMemory<byte> data);

    /// <summary>Deserializes <paramref name="data"/>, which may span several segments, to <typeparamref name="T"/>.</summary>
    T Deserialize<T>(ReadOnlySequence<byte> data);

    /// <summary>Deserializes <paramref name="data"/> to <paramref name="type"/>.</summary>
    object? Deserialize(ReadOnlyMemory<byte> data, Type type);

    /// <summary>Serializes <paramref name="value"/> as <typeparamref name="T"/> to <paramref name="stream"/>.</summary>
    Task SerializeAsync<T>(Stream stream, T value, CancellationToken cancellationToken = default);

    /// <summary>Deserializes the whole of <paramref name="stream"/> to <typeparamref name="T"/>.</summary>
    ValueTask<T?> DeserializeAsync<T>(Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deserializes a top-level array in <paramref name="stream"/>, yielding its elements one at a time.
    /// </summary>
    IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(Stream stream, CancellationToken cancellationToken = default);
}
