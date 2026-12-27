namespace Shiny;


/// <summary>
/// Serializes objects to and from text. Implemented by the JSON serializer (<see cref="Json.Default"/>);
/// the key/value stores take one of these because the platform stores they sit on keep strings.
/// </summary>
/// <remarks>
/// Every overload resolves the type's metadata from what source generators registered — never by
/// reflection. The <see cref="object"/> overloads look a type up by <see cref="Type"/>: without one
/// the value's runtime type is used, so pass the declared base type when it is polymorphic and the
/// discriminator must be written.
/// </remarks>
public interface IStringSerializer
{
    /// <summary>The MIME type of what this serializer writes, e.g. <c>application/json</c>.</summary>
    string ContentType { get; }

    /// <summary>Serializes <paramref name="value"/> as <typeparamref name="T"/>.</summary>
    string Serialize<T>(T value);

    /// <summary>Serializes <paramref name="value"/> as its runtime type; null writes the format's null.</summary>
    string Serialize(object? value);

    /// <summary>Serializes <paramref name="value"/> as <paramref name="type"/>.</summary>
    string Serialize(object? value, Type type);

    /// <summary>Deserializes <paramref name="value"/> to <typeparamref name="T"/>.</summary>
    T Deserialize<T>(string value);

    /// <summary>Deserializes <paramref name="value"/> to <paramref name="type"/>.</summary>
    object? Deserialize(string value, Type type);
}
