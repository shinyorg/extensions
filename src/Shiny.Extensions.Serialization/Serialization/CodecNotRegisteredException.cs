namespace Shiny.Serialization;


/// <summary>A binary format was asked to write or read a type no codec is registered for.</summary>
public sealed class CodecNotRegisteredException : InvalidOperationException
{
    public CodecNotRegisteredException(string message) : base(message) { }
}
