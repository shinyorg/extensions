namespace Shiny.Serialization.Bson;


/// <summary>
/// Converts between <see cref="decimal"/> and the IEEE 754-2008 decimal128 binary integer decimal (BID) encoding
/// that BSON uses.
/// </summary>
static class BsonDecimal128
{
    const int ExponentBias = 6176;
    const int MaxDecimalScale = 28;
    const ulong SignBit = 0x8000_0000_0000_0000UL;
    static readonly UInt128 MaxDecimalCoefficient = (UInt128.One << 96) - 1;
    static readonly UInt128 MaxCanonicalCoefficient = UInt128.Parse("9999999999999999999999999999999999", System.Globalization.CultureInfo.InvariantCulture); // 10^34 - 1


    /// <summary>Encodes a decimal, keeping its scale and sign (negative zero included).</summary>
    public static void Encode(decimal value, out ulong high, out ulong low)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);

        var negative = bits[3] < 0;
        var scale = (bits[3] >> 16) & 0xFF;
        var exponent = (ulong)(ExponentBias - scale);

        high = (negative ? SignBit : 0UL) | (exponent << 49) | (uint)bits[2];
        low = ((ulong)(uint)bits[1] << 32) | (uint)bits[0];
    }


    /// <summary>
    /// Decodes a decimal128. NaN, infinity and values System.Decimal can't hold exactly throw <see cref="OverflowException"/>;
    /// only trailing zeros may be dropped to bring the scale into range.
    /// </summary>
    public static decimal Decode(ulong high, ulong low)
    {
        var negative = (high & SignBit) != 0;
        int biasedExponent;
        UInt128 coefficient;

        if (((high >> 61) & 0b11) == 0b11)
        {
            if (((high >> 59) & 0b11) == 0b11)
                throw new OverflowException((high & 0x7C00_0000_0000_0000UL) == 0x7C00_0000_0000_0000UL
                    ? "BSON decimal128 NaN can't be converted to System.Decimal"
                    : "BSON decimal128 infinity can't be converted to System.Decimal");

            // "11" combination form: the implicit 100 prefix makes the coefficient at least 2^113, which is above
            // 10^34 - 1, so it is non-canonical and the value is zero.
            biasedExponent = (int)((high >> 47) & 0x3FFF);
            coefficient = UInt128.Zero;
        }
        else
        {
            biasedExponent = (int)((high >> 49) & 0x3FFF);
            coefficient = new UInt128(high & 0x0001_FFFF_FFFF_FFFFUL, low);
            if (coefficient > MaxCanonicalCoefficient)
                coefficient = UInt128.Zero;
        }

        var exponent = biasedExponent - ExponentBias;
        if (coefficient == UInt128.Zero)
            return new decimal(0, 0, 0, negative, (byte)Math.Clamp(-exponent, 0, MaxDecimalScale));

        // drop trailing zeros only while they are needed to fit
        while ((coefficient > MaxDecimalCoefficient || exponent < -MaxDecimalScale) && coefficient % 10 == UInt128.Zero)
        {
            coefficient /= 10;
            exponent++;
        }

        if (exponent < -MaxDecimalScale || coefficient > MaxDecimalCoefficient)
            throw new OverflowException("BSON decimal128 value can't be represented exactly as System.Decimal");

        while (exponent > 0)
        {
            coefficient *= 10;
            if (coefficient > MaxDecimalCoefficient)
                throw new OverflowException("BSON decimal128 value is outside the range of System.Decimal");

            exponent--;
        }

        var lo = (int)(uint)coefficient;
        var mid = (int)(uint)(coefficient >> 32);
        var hi = (int)(uint)(coefficient >> 64);
        return new decimal(lo, mid, hi, negative, (byte)-exponent);
    }
}
