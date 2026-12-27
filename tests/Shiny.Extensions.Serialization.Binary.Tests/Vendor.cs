namespace Shiny.Extensions.Serialization.Binary.Tests.Vendor;


// A type that lives "outside", registered with [assembly: ShinySerializable(typeof(...))]
public class ForeignPayload
{
    public string Code { get; set; } = "";
    public long Amount { get; set; }
}
