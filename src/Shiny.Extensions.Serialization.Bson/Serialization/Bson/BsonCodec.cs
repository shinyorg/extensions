namespace Shiny.Serialization.Bson;


/// <summary>Writes and reads one type as a BSON element, without its type: what the non-generic overloads look up by <see cref="Type"/>.</summary>
public abstract class BsonCodec
{
    /// <summary>The type this codec writes and reads.</summary>
    public abstract Type Type { get; }

    /// <summary>Writes <paramref name="value"/> as the element <paramref name="name"/>.</summary>
    public abstract void WriteBoxed(BsonWriter writer, string name, object? value);

    /// <summary>Reads the body of an element of BSON type <paramref name="type"/>.</summary>
    public abstract object? ReadBoxed(BsonReader reader, BsonType type);

    /// <summary>Writes <paramref name="value"/> as a whole top-level document; only objects and string-keyed dictionaries can be.</summary>
    public abstract void WriteDocumentBoxed(BsonWriter writer, object? value);

    /// <summary>Reads a whole top-level document.</summary>
    public abstract object? ReadDocumentBoxed(BsonReader reader);
}


/// <summary>
/// Writes and reads <typeparamref name="T"/> as a BSON element: <see cref="Write"/> writes the element's type byte, its
/// name and its body; <see cref="Read"/> reads a body whose type byte the caller already read. The source generator emits
/// one for each <c>[ShinySerializable]</c> type (and every type reachable from it).
/// </summary>
public abstract class BsonCodec<T> : BsonCodec
{
    public sealed override Type Type => typeof(T);

    /// <summary>Writes the whole element <paramref name="name"/>: its type byte, name and body (a null as a BSON null).</summary>
    public abstract void Write(BsonWriter writer, string name, T value);

    /// <summary>Reads the body of an element of BSON type <paramref name="type"/>.</summary>
    public abstract T Read(BsonReader reader, BsonType type);

    public sealed override void WriteBoxed(BsonWriter writer, string name, object? value) => this.Write(writer, name, (T)value!);

    public sealed override object? ReadBoxed(BsonReader reader, BsonType type) => this.Read(reader, type);

    public sealed override void WriteDocumentBoxed(BsonWriter writer, object? value)
    {
        if (value is null)
            throw new NotSupportedException("BSON cannot write null as the top-level value: a BSON value is always a document.");

        this.AsDocument().WriteDocument(writer, (T)value);
    }

    public sealed override object? ReadDocumentBoxed(BsonReader reader) => this.AsDocument().ReadDocument(reader);

    internal IBsonDocumentCodec<T> AsDocument() => this as IBsonDocumentCodec<T> ?? throw new NotSupportedException(
        $"BSON can only write an object or a string-keyed dictionary as the top-level value, not '{typeof(T).Name}': " +
        "a BSON value is always a document. Wrap it in a type with a property."
    );


    /// <summary>The error for an element of a BSON type this codec can't read.</summary>
    protected static SerializationFormatException Unexpected(BsonType type)
        => new($"Expected a BSON value for {typeof(T).Name}, found {type}.");
}


/// <summary>A codec whose values are BSON documents, so they can be a top-level value: objects and string-keyed dictionaries.</summary>
public interface IBsonDocumentCodec<T>
{
    /// <summary>Writes <paramref name="value"/>'s document: its length, elements and terminator.</summary>
    void WriteDocument(BsonWriter writer, T value);

    /// <summary>Reads a document at the reader's position.</summary>
    T ReadDocument(BsonReader reader);
}


/// <summary>
/// The registered <see cref="BsonCodec{T}"/> for <typeparamref name="T"/>, cached in a static generic field so a typed
/// call never looks anything up.
/// </summary>
public static class BsonCodecs<T>
{
    static BsonCodec<T>? codec;

    /// <summary>The codec for <typeparamref name="T"/>; throws when nothing registered one.</summary>
    public static BsonCodec<T> Instance => codec ?? Shiny.Bson.Resolve<T>();

    internal static BsonCodec<T>? Current => codec;

    internal static void Set(BsonCodec<T> value) => codec = value;
}
