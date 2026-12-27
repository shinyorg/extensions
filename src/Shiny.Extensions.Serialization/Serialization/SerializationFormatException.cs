namespace Shiny.Serialization;


/// <summary>
/// The data being read is not valid for its format (truncated, an unexpected type where a value was expected, a length
/// past the end), as opposed to an <see cref="InvalidOperationException"/> for a type nothing registered.
/// </summary>
public sealed class SerializationFormatException : FormatException
{
    public SerializationFormatException(string message) : base(message) { }
    public SerializationFormatException(string message, Exception innerException) : base(message, innerException) { }
}
