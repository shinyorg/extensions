namespace Shiny.Serialization.Bson;


/// <summary>
/// The element type byte that precedes every element in a BSON document (BSON 1.1).
/// </summary>
public enum BsonType : byte
{
    /// <summary>64-bit IEEE 754 binary floating point.</summary>
    Double = 0x01,
    /// <summary>UTF-8 string.</summary>
    String = 0x02,
    /// <summary>Embedded document.</summary>
    Document = 0x03,
    /// <summary>Array: a document whose keys are "0", "1", ...</summary>
    Array = 0x04,
    /// <summary>Binary data with a subtype.</summary>
    Binary = 0x05,
    /// <summary>Undefined (deprecated).</summary>
    Undefined = 0x06,
    /// <summary>12-byte ObjectId.</summary>
    ObjectId = 0x07,
    /// <summary>Boolean.</summary>
    Boolean = 0x08,
    /// <summary>UTC milliseconds since the Unix epoch.</summary>
    DateTime = 0x09,
    /// <summary>Null value.</summary>
    Null = 0x0A,
    /// <summary>Regular expression: pattern and options cstrings.</summary>
    RegularExpression = 0x0B,
    /// <summary>DBPointer (deprecated).</summary>
    DbPointer = 0x0C,
    /// <summary>JavaScript code.</summary>
    JavaScript = 0x0D,
    /// <summary>Symbol (deprecated).</summary>
    Symbol = 0x0E,
    /// <summary>JavaScript code with scope (deprecated).</summary>
    JavaScriptWithScope = 0x0F,
    /// <summary>32-bit signed integer.</summary>
    Int32 = 0x10,
    /// <summary>Internal MongoDB timestamp (uint64).</summary>
    Timestamp = 0x11,
    /// <summary>64-bit signed integer.</summary>
    Int64 = 0x12,
    /// <summary>IEEE 754-2008 128-bit decimal floating point.</summary>
    Decimal128 = 0x13,
    /// <summary>Min key.</summary>
    MinKey = 0xFF,
    /// <summary>Max key.</summary>
    MaxKey = 0x7F
}


/// <summary>
/// The subtype byte of a BSON binary value.
/// </summary>
public enum BsonBinarySubtype : byte
{
    /// <summary>Generic binary.</summary>
    Generic = 0x00,
    /// <summary>Function.</summary>
    Function = 0x01,
    /// <summary>Old binary (carries a redundant inner int32 length).</summary>
    BinaryOld = 0x02,
    /// <summary>Old UUID (legacy, driver-specific byte order).</summary>
    UuidOld = 0x03,
    /// <summary>RFC 4122 UUID, big-endian.</summary>
    Uuid = 0x04,
    /// <summary>MD5 hash.</summary>
    Md5 = 0x05,
    /// <summary>Encrypted BSON value.</summary>
    Encrypted = 0x06,
    /// <summary>Compressed BSON column.</summary>
    Column = 0x07,
    /// <summary>Sensitive data.</summary>
    Sensitive = 0x08,
    /// <summary>Vector.</summary>
    Vector = 0x09,
    /// <summary>Start of the user-defined range.</summary>
    UserDefined = 0x80
}
