namespace Shiny.Serialization.MsgPack;


/// <summary>
/// The family of a MessagePack value, as seen from its leading format byte.
/// </summary>
public enum MsgPackType
{
    /// <summary>nil (0xC0).</summary>
    Nil,
    /// <summary>true / false (0xC2, 0xC3).</summary>
    Boolean,
    /// <summary>Any fixint, uint8..uint64 or int8..int64.</summary>
    Integer,
    /// <summary>float32 or float64.</summary>
    Float,
    /// <summary>fixstr, str8, str16 or str32.</summary>
    String,
    /// <summary>bin8, bin16 or bin32.</summary>
    Binary,
    /// <summary>fixarray, array16 or array32.</summary>
    Array,
    /// <summary>fixmap, map16 or map32.</summary>
    Map,
    /// <summary>fixext1..16, ext8, ext16 or ext32 (timestamps included).</summary>
    Extension
}
