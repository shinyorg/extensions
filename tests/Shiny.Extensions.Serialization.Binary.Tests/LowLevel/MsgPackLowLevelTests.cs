using System.Buffers;
using System.Text;
using Shiny.Serialization;
using Shiny.Serialization.MsgPack;
using Theirs = MessagePack;

namespace Shiny.Extensions.Serialization.Binary.Tests.LowLevel;


public class MsgPackLowLevelTests
{
    delegate void TheirWrite(ref Theirs.MessagePackWriter writer);


    static byte[] Ours(Action<MsgPackWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        write(new MsgPackWriter(buffer));
        return buffer.WrittenSpan.ToArray();
    }


    static byte[] Their(TheirWrite write)
    {
        var writer = new Theirs.MessagePackWriter();
        try
        {
            write(ref writer);
            return writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }
    }


    static string Hex(byte[] bytes) => Convert.ToHexString(bytes);


    // ---------------------------------------------------------------- integers

    public static TheoryData<long, string> SignedBoundaries => new()
    {
        { 0, "00" },
        { 127, "7F" },
        { 128, "CC80" },
        { 255, "CCFF" },
        { 256, "CD0100" },
        { 65535, "CDFFFF" },
        { 65536, "CE00010000" },
        { uint.MaxValue, "CEFFFFFFFF" },
        { uint.MaxValue + 1L, "CF0000000100000000" },
        { long.MaxValue, "CF7FFFFFFFFFFFFFFF" },
        { -1, "FF" },
        { -32, "E0" },
        { -33, "D0DF" },
        { -128, "D080" },
        { -129, "D1FF7F" },
        { -32768, "D18000" },
        { -32769, "D2FFFF7FFF" },
        { int.MinValue, "D280000000" },
        { int.MinValue - 1L, "D3FFFFFFFF7FFFFFFF" },
        { long.MinValue, "D38000000000000000" }
    };


    [Theory]
    [MemberData(nameof(SignedBoundaries))]
    public void Int64_EncodesSmallestAndInterops(long value, string expectedHex)
    {
        var ours = Ours(w => w.WriteInt64(value));
        Hex(ours).ShouldBe(expectedHex);

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadInt64().ShouldBe(value);
        theirReader.End.ShouldBeTrue();

        var theirs = Their((ref Theirs.MessagePackWriter w) => w.WriteInt64(value));
        Hex(theirs).ShouldBe(expectedHex);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Integer);
        reader.ReadInt64().ShouldBe(value);
        reader.End.ShouldBeTrue();
    }


    [Theory]
    [InlineData(0UL, "00")]
    [InlineData(127UL, "7F")]
    [InlineData(128UL, "CC80")]
    [InlineData(255UL, "CCFF")]
    [InlineData(256UL, "CD0100")]
    [InlineData(65535UL, "CDFFFF")]
    [InlineData(65536UL, "CE00010000")]
    [InlineData(4294967295UL, "CEFFFFFFFF")]
    [InlineData(4294967296UL, "CF0000000100000000")]
    [InlineData(9223372036854775807UL, "CF7FFFFFFFFFFFFFFF")]
    [InlineData(9223372036854775808UL, "CF8000000000000000")]
    [InlineData(18446744073709551615UL, "CFFFFFFFFFFFFFFFFF")]
    public void UInt64_EncodesSmallestAndInterops(ulong value, string expectedHex)
    {
        var ours = Ours(w => w.WriteUInt64(value));
        Hex(ours).ShouldBe(expectedHex);

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadUInt64().ShouldBe(value);

        var theirs = Their((ref Theirs.MessagePackWriter w) => w.WriteUInt64(value));
        Hex(theirs).ShouldBe(expectedHex);
        new MsgPackReader(theirs).ReadUInt64().ShouldBe(value);
    }


    [Fact]
    public void Integers_ReadFromEveryForcedFormat()
    {
        var theirs = Their((ref Theirs.MessagePackWriter w) =>
        {
            w.WriteForcedUInt8(5);
            w.WriteForcedUInt16(5);
            w.WriteForcedUInt32(5);
            w.WriteForcedUInt64(5);
            w.WriteForcedInt8(-5);
            w.WriteForcedInt16(-5);
            w.WriteForcedInt32(-5);
            w.WriteForcedInt64(-5);
            w.WriteForcedInt8(5);
            w.WriteForcedInt64(5);
        });
        Hex(theirs).ShouldStartWith("CC05CD0005CE00000005CF0000000000000005D0FB");

        var reader = new MsgPackReader(theirs);
        for (var i = 0; i < 4; i++)
            reader.ReadInt64().ShouldBe(5);
        for (var i = 0; i < 4; i++)
            reader.ReadInt64().ShouldBe(-5);

        // signed formats holding non-negative values are fine for unsigned reads
        reader.ReadUInt64().ShouldBe(5UL);
        reader.ReadUInt64().ShouldBe(5UL);
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void ReadInt64_UInt64AboveLongMax_Overflows()
    {
        var reader = new MsgPackReader(Ours(w => w.WriteUInt64(ulong.MaxValue)));
        Should.Throw<OverflowException>(() => reader.ReadInt64());
        reader.Position.ShouldBe(0);
        reader.ReadUInt64().ShouldBe(ulong.MaxValue);
    }


    [Theory]
    [InlineData(-1L)]
    [InlineData(-33L)]
    [InlineData(-129L)]
    [InlineData(-32769L)]
    [InlineData(long.MinValue)]
    public void ReadUInt64_Negative_Overflows(long value)
    {
        var reader = new MsgPackReader(Ours(w => w.WriteInt64(value)));
        Should.Throw<OverflowException>(() => reader.ReadUInt64());
        reader.Position.ShouldBe(0);
        reader.ReadInt64().ShouldBe(value);
    }


    [Fact]
    public void ReadInt64_OnString_ThrowsAndDoesNotMove()
    {
        var reader = new MsgPackReader(Ours(w => w.WriteString("hi")));
        var ex = Should.Throw<SerializationFormatException>(() => reader.ReadInt64());
        ex.Message.ShouldContain("Expected an integer");
        ex.Message.ShouldContain("a string");
        reader.Position.ShouldBe(0);
        reader.ReadString().ShouldBe("hi");
    }


    [Fact]
    public void ReadInt64_OnFloat_Throws()
    {
        var reader = new MsgPackReader(Ours(w => w.WriteDouble(1)));
        Should.Throw<SerializationFormatException>(() => reader.ReadInt64()).Message.ShouldContain("a float");
    }


    // ---------------------------------------------------------------- nil / boolean

    [Fact]
    public void NilAndBooleans()
    {
        var ours = Ours(w =>
        {
            w.WriteNil();
            w.WriteBoolean(true);
            w.WriteBoolean(false);
            w.WriteString((string?)null);
        });
        Hex(ours).ShouldBe("C0C3C2C0");

        var reader = new MsgPackReader(ours);
        reader.PeekType().ShouldBe(MsgPackType.Nil);
        reader.TryReadNil().ShouldBeTrue();
        reader.TryReadNil().ShouldBeFalse();
        reader.Position.ShouldBe(1);
        reader.PeekType().ShouldBe(MsgPackType.Boolean);
        reader.ReadBoolean().ShouldBeTrue();
        reader.ReadBoolean().ShouldBeFalse();
        reader.ReadString().ShouldBeNull();
        reader.End.ShouldBeTrue();

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.TryReadNil().ShouldBeTrue();
        theirReader.ReadBoolean().ShouldBeTrue();
        theirReader.ReadBoolean().ShouldBeFalse();
    }


    [Fact]
    public void ReadBoolean_OnInteger_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0x01 });
        Should.Throw<SerializationFormatException>(() => reader.ReadBoolean()).Message.ShouldContain("Expected a boolean");
    }


    // ---------------------------------------------------------------- strings

    [Theory]
    [InlineData(0, 0xA0, 1)]
    [InlineData(31, 0xBF, 1)]
    [InlineData(32, 0xD9, 2)]
    [InlineData(255, 0xD9, 2)]
    [InlineData(256, 0xDA, 3)]
    [InlineData(65535, 0xDA, 3)]
    [InlineData(65536, 0xDB, 5)]
    public void String_Ascii_Boundaries(int length, int expectedFormat, int headerSize)
    {
        var value = new string('x', length);
        AssertString(value, length, (byte)expectedFormat, headerSize);
    }


    [Theory]
    [InlineData(15, 0xA0 | 30, 1)]   // 30 bytes
    [InlineData(16, 0xD9, 2)]        // 32 bytes
    [InlineData(127, 0xD9, 2)]       // 254 bytes
    [InlineData(128, 0xDA, 3)]       // 256 bytes
    [InlineData(32767, 0xDA, 3)]     // 65534 bytes
    [InlineData(32768, 0xDB, 5)]     // 65536 bytes
    public void String_NonAscii_BoundariesCountBytesNotChars(int chars, int expectedFormat, int headerSize)
    {
        var value = new string('é', chars);
        AssertString(value, chars * 2, (byte)expectedFormat, headerSize);
    }


    [Fact]
    public void String_Mixed_Unicode_RoundTrips()
    {
        const string value = "héllo wörld — 日本語 🎉"; // 32 UTF-8 bytes from 22 chars
        Encoding.UTF8.GetByteCount(value).ShouldBe(32);
        AssertString(value, 32, 0xD9, 2);
        AssertString("日本", 6, 0xA6, 1);
    }


    static void AssertString(string value, int byteCount, byte expectedFormat, int headerSize)
    {
        var ours = Ours(w => w.WriteString(value));
        ours[0].ShouldBe(expectedFormat);
        ours.Length.ShouldBe(headerSize + byteCount);

        var theirs = Their((ref Theirs.MessagePackWriter w) => w.WriteString(value));
        Hex(ours).ShouldBe(Hex(theirs));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadString().ShouldBe(value);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.String);
        reader.ReadString().ShouldBe(value);
        reader.End.ShouldBeTrue();

        reader.Position = 0;
        reader.ReadStringUtf8().ToArray().ShouldBe(Encoding.UTF8.GetBytes(value));

        // the UTF-8 overload produces identical bytes
        Hex(Ours(w => w.WriteString(Encoding.UTF8.GetBytes(value)))).ShouldBe(Hex(ours));
    }


    [Fact]
    public void ReadStringUtf8_OnNil_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0xC0 });
        Should.Throw<SerializationFormatException>(() => reader.ReadStringUtf8()).Message.ShouldContain("nil");
    }


    [Fact]
    public void ReadString_InvalidUtf8_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0xA2, 0xC3, 0x28 });
        Should.Throw<SerializationFormatException>(() => reader.ReadString());
        reader.Position.ShouldBe(0);
    }


    [Fact]
    public void ReadString_OnBinary_Throws()
    {
        var reader = new MsgPackReader(Ours(w => w.WriteBinary(new byte[] { 1 })));
        Should.Throw<SerializationFormatException>(() => reader.ReadString()).Message.ShouldContain("Expected a string");
    }


    // ---------------------------------------------------------------- binary

    [Theory]
    [InlineData(0, 0xC4, 2)]
    [InlineData(1, 0xC4, 2)]
    [InlineData(255, 0xC4, 2)]
    [InlineData(256, 0xC5, 3)]
    [InlineData(65535, 0xC5, 3)]
    [InlineData(65536, 0xC6, 5)]
    public void Binary_Boundaries(int length, int expectedFormat, int headerSize)
    {
        var value = new byte[length];
        new Random(length).NextBytes(value);

        var ours = Ours(w => w.WriteBinary(value));
        ours[0].ShouldBe((byte)expectedFormat);
        ours.Length.ShouldBe(headerSize + length);

        var theirs = Their((ref Theirs.MessagePackWriter w) => w.WriteBinary(value));
        Hex(ours).ShouldBe(Hex(theirs));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadBinary().ShouldBe(value);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Binary);
        reader.ReadBinary().ShouldBe(value);
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void ReadBinary_AcceptsNilAndStr()
    {
        var reader = new MsgPackReader(Ours(w =>
        {
            w.WriteNil();
            w.WriteString("abc");
        }));
        reader.ReadBinary().ShouldBeNull();
        reader.ReadBinary().ShouldBe("abc"u8.ToArray());
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void ReadBinary_OnInteger_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0x05 });
        Should.Throw<SerializationFormatException>(() => reader.ReadBinary()).Message.ShouldContain("Expected binary");
    }


    // ---------------------------------------------------------------- arrays / maps

    [Theory]
    [InlineData(0, "90")]
    [InlineData(15, "9F")]
    [InlineData(16, "DC0010")]
    [InlineData(65535, "DCFFFF")]
    [InlineData(65536, "DD00010000")]
    public void ArrayHeader_Boundaries(int count, string expectedHex)
    {
        var ours = Ours(w =>
        {
            w.WriteArrayHeader(count);
            for (var i = 0; i < count; i++)
                w.WriteNil();
        });
        Hex(ours[..(expectedHex.Length / 2)]).ShouldBe(expectedHex);

        var theirs = Their((ref Theirs.MessagePackWriter w) =>
        {
            w.WriteArrayHeader(count);
            for (var i = 0; i < count; i++)
                w.WriteNil();
        });
        Hex(ours).ShouldBe(Hex(theirs));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadArrayHeader().ShouldBe(count);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Array);
        reader.ReadArrayHeader().ShouldBe(count);
        reader.Position = 0;
        reader.Skip();
        reader.End.ShouldBeTrue();
    }


    [Theory]
    [InlineData(0, "80")]
    [InlineData(15, "8F")]
    [InlineData(16, "DE0010")]
    [InlineData(65535, "DEFFFF")]
    [InlineData(65536, "DF00010000")]
    public void MapHeader_Boundaries(int count, string expectedHex)
    {
        var ours = Ours(w =>
        {
            w.WriteMapHeader(count);
            for (var i = 0; i < count; i++)
            {
                w.WriteInt64(i);
                w.WriteNil();
            }
        });
        Hex(ours[..(expectedHex.Length / 2)]).ShouldBe(expectedHex);

        var theirs = Their((ref Theirs.MessagePackWriter w) =>
        {
            w.WriteMapHeader(count);
            for (var i = 0; i < count; i++)
            {
                w.WriteInt64(i);
                w.WriteNil();
            }
        });
        Hex(ours).ShouldBe(Hex(theirs));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadMapHeader().ShouldBe(count);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Map);
        reader.ReadMapHeader().ShouldBe(count);
        reader.Position = 0;
        reader.Skip();
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void Headers_RejectNegativeCounts()
    {
        var writer = new MsgPackWriter(new ArrayBufferWriter<byte>());
        Should.Throw<ArgumentOutOfRangeException>(() => writer.WriteArrayHeader(-1));
        Should.Throw<ArgumentOutOfRangeException>(() => writer.WriteMapHeader(-1));
        Should.Throw<ArgumentOutOfRangeException>(() => writer.WriteExtensionHeader(1, -1));
    }


    [Fact]
    public void ReadArrayHeader_OnMap_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0x80 });
        Should.Throw<SerializationFormatException>(() => reader.ReadArrayHeader()).Message.ShouldContain("Expected an array");
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(new byte[] { 0x90 }).ReadMapHeader()).Message.ShouldContain("Expected a map");
    }


    // ---------------------------------------------------------------- floats

    public static TheoryData<float> Singles => new()
    {
        0f, -0f, 1.5f, -3.25f, float.Epsilon, float.MinValue, float.MaxValue, float.NaN, float.PositiveInfinity, float.NegativeInfinity
    };

    public static TheoryData<double> Doubles => new()
    {
        0d, -0d, 1.5d, Math.PI, -1e300, double.Epsilon, double.MinValue, double.MaxValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity
    };


    [Theory]
    [MemberData(nameof(Singles))]
    public void Single_Float32(float value)
    {
        var ours = Ours(w => w.WriteSingle(value));
        ours.Length.ShouldBe(5);
        ours[0].ShouldBe((byte)0xCA);
        Hex(ours).ShouldBe(Hex(Their((ref Theirs.MessagePackWriter w) => w.WriteSingle(value))));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        BitConverter.SingleToInt32Bits(theirReader.ReadSingle()).ShouldBe(BitConverter.SingleToInt32Bits(value));

        var reader = new MsgPackReader(ours);
        reader.PeekType().ShouldBe(MsgPackType.Float);
        BitConverter.SingleToInt32Bits(reader.ReadSingle()).ShouldBe(BitConverter.SingleToInt32Bits(value));
        reader.Position = 0;
        reader.ReadDouble().ShouldBe((double)value);
    }


    [Theory]
    [MemberData(nameof(Doubles))]
    public void Double_Float64(double value)
    {
        var ours = Ours(w => w.WriteDouble(value));
        ours.Length.ShouldBe(9);
        ours[0].ShouldBe((byte)0xCB);
        Hex(ours).ShouldBe(Hex(Their((ref Theirs.MessagePackWriter w) => w.WriteDouble(value))));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        BitConverter.DoubleToInt64Bits(theirReader.ReadDouble()).ShouldBe(BitConverter.DoubleToInt64Bits(value));

        var reader = new MsgPackReader(ours);
        BitConverter.DoubleToInt64Bits(reader.ReadDouble()).ShouldBe(BitConverter.DoubleToInt64Bits(value));
        reader.Position = 0;
        reader.ReadSingle().ShouldBe((float)value);
    }


    [Fact]
    public void Floats_FromIntegers()
    {
        var bytes = Ours(w =>
        {
            w.WriteInt64(-5);
            w.WriteInt64(300);
            w.WriteUInt64(ulong.MaxValue);
            w.WriteInt64(long.MinValue);
        });
        var reader = new MsgPackReader(bytes);
        reader.ReadDouble().ShouldBe(-5d);
        reader.ReadSingle().ShouldBe(300f);
        reader.ReadDouble().ShouldBe((double)ulong.MaxValue);
        reader.ReadSingle().ShouldBe((float)long.MinValue);
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void ReadDouble_OnString_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0xA0 });
        Should.Throw<SerializationFormatException>(() => reader.ReadDouble()).Message.ShouldContain("Expected a float or integer");
        Should.Throw<SerializationFormatException>(() => reader.ReadSingle());
        reader.Position.ShouldBe(0);
    }


    // ---------------------------------------------------------------- timestamps

    public static TheoryData<DateTime, string> Timestamps => new()
    {
        { DateTime.UnixEpoch, "D6FF00000000" },
        { new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), "D6FF" + 1704164645u.ToString("X8") },
        { DateTime.UnixEpoch.AddSeconds(uint.MaxValue), "D6FFFFFFFFFF" },            // 2106-02-07 06:28:15, last ts32
        { DateTime.UnixEpoch.AddSeconds(uint.MaxValue + 1L), "D7FF0000000100000000" }, // first second needing ts64
        { DateTime.UnixEpoch.AddTicks(1), "D7FF" + (100UL << 34).ToString("X16") },  // 100ns
        { DateTime.UnixEpoch.AddSeconds((1L << 34) - 1), "D7FF00000003FFFFFFFF" },  // last ts64 second (2514)
        { DateTime.UnixEpoch.AddSeconds(1L << 34), "C70CFF000000000000000400000000" },
        { DateTime.UnixEpoch.AddSeconds(-1), "C70CFF00000000FFFFFFFFFFFFFFFF" },
        { DateTime.UnixEpoch.AddTicks(-1), "C70CFF3B9AC99CFFFFFFFFFFFFFFFF" },      // -1s + 999,999,900ns
        { new DateTime(1900, 6, 15, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234567), "C70CFF" + 123456700u.ToString("X8") + (-2194689600L).ToString("X16") },
        { DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), "C70CFF" + 999999900u.ToString("X8") + 253402300799L.ToString("X16") },
        { DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), "C70CFF00000000" + (-62135596800L).ToString("X16") }
    };


    [Theory]
    [MemberData(nameof(Timestamps))]
    public void Timestamp_EncodesSmallestAndInterops(DateTime value, string expectedHex)
    {
        var ours = Ours(w => w.WriteTimestamp(value));
        Hex(ours).ShouldBe(expectedHex);

        var theirs = Their((ref Theirs.MessagePackWriter w) => w.WriteTimestamp(value));
        Hex(theirs).ShouldBe(expectedHex);

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        theirReader.ReadTimestamp().ShouldBe(value);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Extension);
        var read = reader.ReadTimestamp();
        read.ShouldBe(value);
        read.Kind.ShouldBe(DateTimeKind.Utc);
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void Timestamp_LocalConvertedToUtc_UnspecifiedTreatedAsUtc()
    {
        var utc = new DateTime(2030, 7, 1, 10, 30, 0, DateTimeKind.Utc);
        Hex(Ours(w => w.WriteTimestamp(utc.ToLocalTime()))).ShouldBe(Hex(Ours(w => w.WriteTimestamp(utc))));
        Hex(Ours(w => w.WriteTimestamp(DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)))).ShouldBe(Hex(Ours(w => w.WriteTimestamp(utc))));
    }


    [Fact]
    public void ReadTimestamp_WrongExtensionType_Throws()
    {
        var bytes = Ours(w =>
        {
            w.WriteExtensionHeader(5, 4);
            w.WriteRaw(new byte[4]);
        });
        var reader = new MsgPackReader(bytes);
        Should.Throw<SerializationFormatException>(() => reader.ReadTimestamp()).Message.ShouldContain("extension type 5");
        reader.Position.ShouldBe(0);
    }


    [Fact]
    public void ReadTimestamp_BadLength_Throws()
    {
        var reader = new MsgPackReader(Convert.FromHexString("D5FF0000"));
        Should.Throw<SerializationFormatException>(() => reader.ReadTimestamp()).Message.ShouldContain("invalid length");
    }


    [Fact]
    public void ReadTimestamp_NanosecondsTooLarge_Throws()
    {
        var reader = new MsgPackReader(Convert.FromHexString("C70CFF3B9ACA00" + "0000000000000000"));
        Should.Throw<SerializationFormatException>(() => reader.ReadTimestamp()).Message.ShouldContain("nanoseconds");

        // ts64 can carry up to 2^30-1 nanoseconds in its 30-bit field
        var data64 = (1_000_000_000UL << 34) | 1;
        var reader64 = new MsgPackReader(Convert.FromHexString("D7FF" + data64.ToString("X16")));
        Should.Throw<SerializationFormatException>(() => reader64.ReadTimestamp());
    }


    [Fact]
    public void ReadTimestamp_OutsideDateTimeRange_Overflows()
    {
        Should.Throw<OverflowException>(() => new MsgPackReader(Convert.FromHexString("C70CFF00000000" + 253402300800L.ToString("X16"))).ReadTimestamp());
        Should.Throw<OverflowException>(() => new MsgPackReader(Convert.FromHexString("C70CFF00000000" + (-62135596801L).ToString("X16"))).ReadTimestamp());
        Should.Throw<OverflowException>(() => new MsgPackReader(Convert.FromHexString("C70CFF00000000" + long.MinValue.ToString("X16"))).ReadTimestamp());
    }


    [Fact]
    public void ReadTimestamp_OnInteger_Throws()
    {
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(new byte[] { 0x01 }).ReadTimestamp()).Message.ShouldContain("Expected a timestamp");
    }


    // ---------------------------------------------------------------- extensions

    [Theory]
    [InlineData(1, "D407")]
    [InlineData(2, "D507")]
    [InlineData(4, "D607")]
    [InlineData(8, "D707")]
    [InlineData(16, "D807")]
    [InlineData(0, "C70007")]
    [InlineData(3, "C70307")]
    [InlineData(17, "C71107")]
    [InlineData(255, "C7FF07")]
    [InlineData(256, "C8010007")]
    [InlineData(65535, "C8FFFF07")]
    [InlineData(65536, "C90001000007")]
    public void ExtensionHeader_Boundaries(int length, string expectedHex)
    {
        var payload = new byte[length];
        new Random(length).NextBytes(payload);

        var ours = Ours(w =>
        {
            w.WriteExtensionHeader(7, length);
            w.WriteRaw(payload);
        });
        Hex(ours[..(expectedHex.Length / 2)]).ShouldBe(expectedHex);

        var theirs = Their((ref Theirs.MessagePackWriter w) =>
        {
            w.WriteExtHeader(7, length);
            w.WriteRaw(payload);
        });
        Hex(ours).ShouldBe(Hex(theirs));

        var theirReader = new Theirs.MessagePackReader(ours.AsMemory());
        var theirHeader = theirReader.ReadExtHeader();
        theirHeader.Item1.ShouldBe((sbyte)7);
        theirHeader.Item2.ShouldBe(length);

        var reader = new MsgPackReader(theirs);
        reader.PeekType().ShouldBe(MsgPackType.Extension);
        var (type, len) = reader.ReadExtensionHeader();
        type.ShouldBe((sbyte)7);
        len.ShouldBe(length);
        reader.ReadRaw(len).ToArray().ShouldBe(payload);
        reader.End.ShouldBeTrue();

        reader.Position = 0;
        reader.Skip();
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void ExtensionHeader_NegativeType()
    {
        var ours = Ours(w =>
        {
            w.WriteExtensionHeader(-128, 1);
            w.WriteRaw(new byte[] { 9 });
        });
        Hex(ours).ShouldBe("D48009");
        new MsgPackReader(ours).ReadExtensionHeader().ShouldBe(((sbyte)-128, 1));
    }


    [Fact]
    public void ExtensionHeader_PayloadPastEnd_Throws()
    {
        var reader = new MsgPackReader(Convert.FromHexString("C70507010203"));
        Should.Throw<SerializationFormatException>(() => reader.ReadExtensionHeader());
        reader.Position.ShouldBe(0);
    }


    // ---------------------------------------------------------------- PeekType

    [Theory]
    [InlineData("00", MsgPackType.Integer)]
    [InlineData("7F", MsgPackType.Integer)]
    [InlineData("E0", MsgPackType.Integer)]
    [InlineData("FF", MsgPackType.Integer)]
    [InlineData("CC00", MsgPackType.Integer)]
    [InlineData("D30000000000000000", MsgPackType.Integer)]
    [InlineData("80", MsgPackType.Map)]
    [InlineData("81C0C0", MsgPackType.Map)]
    [InlineData("DE0000", MsgPackType.Map)]
    [InlineData("DF00000000", MsgPackType.Map)]
    [InlineData("90", MsgPackType.Array)]
    [InlineData("DC0000", MsgPackType.Array)]
    [InlineData("DD00000000", MsgPackType.Array)]
    [InlineData("A0", MsgPackType.String)]
    [InlineData("A3616263", MsgPackType.String)]
    [InlineData("D900", MsgPackType.String)]
    [InlineData("DA0000", MsgPackType.String)]
    [InlineData("DB00000000", MsgPackType.String)]
    [InlineData("C0", MsgPackType.Nil)]
    [InlineData("C2", MsgPackType.Boolean)]
    [InlineData("C3", MsgPackType.Boolean)]
    [InlineData("C400", MsgPackType.Binary)]
    [InlineData("C50000", MsgPackType.Binary)]
    [InlineData("C600000000", MsgPackType.Binary)]
    [InlineData("CA00000000", MsgPackType.Float)]
    [InlineData("CB0000000000000000", MsgPackType.Float)]
    [InlineData("C70001", MsgPackType.Extension)]
    [InlineData("C8000001", MsgPackType.Extension)]
    [InlineData("C90000000001", MsgPackType.Extension)]
    [InlineData("D40100", MsgPackType.Extension)]
    [InlineData("D801" + "00000000000000000000000000000000", MsgPackType.Extension)]
    public void PeekType_AndSkip_EveryFormat(string hex, MsgPackType expected)
    {
        var bytes = Convert.FromHexString(hex);
        var reader = new MsgPackReader(bytes);
        reader.PeekType().ShouldBe(expected);
        reader.Position.ShouldBe(0);
        reader.Skip();
        reader.End.ShouldBeTrue();

        var theirReader = new Theirs.MessagePackReader(bytes.AsMemory());
        theirReader.Skip();
        theirReader.End.ShouldBeTrue();
    }


    // ---------------------------------------------------------------- Skip

    [Fact]
    public void Skip_ComplexValueWrittenByThem()
    {
        var theirs = Their((ref Theirs.MessagePackWriter w) =>
        {
            w.WriteMapHeader(3);
            w.WriteString("a");
            w.WriteArrayHeader(4);
            w.WriteInt32(1);
            w.WriteString(new string('z', 300));
            w.WriteBinary(new byte[70000]);
            w.WriteMapHeader(1);
            w.WriteNil();
            w.WriteArrayHeader(0);
            w.WriteString("b");
            w.WriteTimestamp(DateTime.UnixEpoch.AddSeconds(-5));
            w.WriteString("c");
            w.WriteDouble(1.5);
            w.WriteInt32(42); // trailing value after the skipped map
        });

        var reader = new MsgPackReader(theirs);
        reader.Skip();
        reader.ReadInt64().ShouldBe(42);
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void Skip_InsideStructure_LeavesPositionAtNextSibling()
    {
        var bytes = Ours(w =>
        {
            w.WriteArrayHeader(3);
            w.WriteArrayHeader(2);
            w.WriteInt64(1);
            w.WriteInt64(2);
            w.WriteMapHeader(1);
            w.WriteString("k");
            w.WriteString("v");
            w.WriteString("last");
        });
        var reader = new MsgPackReader(bytes);
        reader.ReadArrayHeader().ShouldBe(3);
        reader.Skip();
        reader.Skip();
        reader.ReadString().ShouldBe("last");
        reader.End.ShouldBeTrue();
    }


    static byte[] NestedArrays(int depth)
    {
        // depth arrays of one element each, innermost holding a 1
        var bytes = new byte[depth + 1];
        bytes.AsSpan(0, depth).Fill(0x91);
        bytes[depth] = 0x01;
        return bytes;
    }


    [Fact]
    public void Skip_AtMaxDepth_Succeeds()
    {
        var reader = new MsgPackReader(NestedArrays(MsgPackReader.MaxDepth));
        reader.Skip();
        reader.End.ShouldBeTrue();
    }


    [Fact]
    public void Skip_BeyondMaxDepth_Throws()
    {
        var reader = new MsgPackReader(NestedArrays(MsgPackReader.MaxDepth + 1));
        Should.Throw<SerializationFormatException>(() => reader.Skip()).Message.ShouldContain("depth");
        reader.Position.ShouldBe(0);
    }


    [Fact]
    public void Skip_HostileDeepNesting_ThrowsInsteadOfStackOverflow()
    {
        var bytes = new byte[2_000_001];
        bytes.AsSpan(0, 1_000_000).Fill(0x81); // fixmap(1) chains: key then nested map
        for (var i = 0; i < 1_000_000; i++)
            bytes[i] = (byte)(i % 2 == 0 ? 0x81 : 0x01);
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(bytes).Skip());

        var arrays = new byte[1_000_000];
        arrays.AsSpan().Fill(0x91);
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(arrays).Skip());
    }


    [Fact]
    public void Skip_EmptyContainersCountTowardDepth()
    {
        var bytes = new byte[MsgPackReader.MaxDepth + 1];
        bytes.AsSpan(0, MsgPackReader.MaxDepth).Fill(0x91);
        bytes[MsgPackReader.MaxDepth] = 0x90; // 513th level, empty
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(bytes).Skip());
    }


    [Fact]
    public void Skip_TruncatedNested_ThrowsAndRestoresPosition()
    {
        var bytes = Ours(w =>
        {
            w.WriteArrayHeader(2);
            w.WriteInt64(1);
            w.WriteString("abcdef");
        });
        var truncated = bytes[..^2];
        var reader = new MsgPackReader(truncated);
        Should.Throw<SerializationFormatException>(() => reader.Skip());
        reader.Position.ShouldBe(0);
    }


    // ---------------------------------------------------------------- malformed input

    [Fact]
    public void EmptyInput_Throws()
    {
        var reader = new MsgPackReader(ReadOnlyMemory<byte>.Empty);
        reader.End.ShouldBeTrue();
        Should.Throw<SerializationFormatException>(() => reader.PeekType()).Message.ShouldContain("Unexpected end of data");
        Should.Throw<SerializationFormatException>(() => reader.TryReadNil());
        Should.Throw<SerializationFormatException>(() => reader.ReadInt64());
        Should.Throw<SerializationFormatException>(() => reader.ReadString());
        Should.Throw<SerializationFormatException>(() => reader.Skip());
    }


    [Fact]
    public void NeverUsedByte_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 0xC1 });
        Should.Throw<SerializationFormatException>(() => reader.PeekType()).Message.ShouldContain("0xC1");
        Should.Throw<SerializationFormatException>(() => reader.Skip());
        Should.Throw<SerializationFormatException>(() => reader.ReadInt64());
        reader.Position.ShouldBe(0);
    }


    [Theory]
    [InlineData("CC")]
    [InlineData("CD01")]
    [InlineData("CE010203")]
    [InlineData("CF01020304050607")]
    [InlineData("D0")]
    [InlineData("D1FF")]
    [InlineData("D2FFFFFF")]
    [InlineData("D3FFFFFFFFFFFFFF")]
    public void TruncatedIntegers_Throw(string hex)
    {
        var reader = new MsgPackReader(Convert.FromHexString(hex));
        Should.Throw<SerializationFormatException>(() => reader.ReadInt64()).Message.ShouldContain("Unexpected end of data");
        Should.Throw<SerializationFormatException>(() => reader.ReadUInt64());
        Should.Throw<SerializationFormatException>(() => reader.ReadDouble());
        Should.Throw<SerializationFormatException>(() => reader.Skip());
        reader.Position.ShouldBe(0);
    }


    [Theory]
    [InlineData("CA000000")]
    [InlineData("CB00000000000000")]
    public void TruncatedFloats_Throw(string hex)
    {
        var reader = new MsgPackReader(Convert.FromHexString(hex));
        Should.Throw<SerializationFormatException>(() => reader.ReadDouble());
        Should.Throw<SerializationFormatException>(() => reader.ReadSingle());
        reader.Position.ShouldBe(0);
    }


    [Theory]
    [InlineData("A561")]        // fixstr 5, 1 byte
    [InlineData("D9")]          // str8 no length
    [InlineData("D90361")]
    [InlineData("DA00")]
    [InlineData("DA000361")]
    [InlineData("DB000000")]
    [InlineData("DB0000000361")]
    public void TruncatedStrings_Throw(string hex)
    {
        var reader = new MsgPackReader(Convert.FromHexString(hex));
        Should.Throw<SerializationFormatException>(() => reader.ReadString());
        Should.Throw<SerializationFormatException>(() => reader.ReadStringUtf8());
        Should.Throw<SerializationFormatException>(() => reader.ReadBinary());
        Should.Throw<SerializationFormatException>(() => reader.Skip());
        reader.Position.ShouldBe(0);
    }


    [Theory]
    [InlineData("C40361")]
    [InlineData("C5000361")]
    [InlineData("C60000000361")]
    public void TruncatedBinary_Throws(string hex)
    {
        var reader = new MsgPackReader(Convert.FromHexString(hex));
        Should.Throw<SerializationFormatException>(() => reader.ReadBinary());
        Should.Throw<SerializationFormatException>(() => reader.Skip());
    }


    [Theory]
    [InlineData("DBFFFFFFFF")]
    [InlineData("DB80000000")]
    [InlineData("C6FFFFFFFF")]
    [InlineData("DDFFFFFFFF")]
    [InlineData("DFFFFFFFFF")]
    [InlineData("C9FFFFFFFF01")]
    public void LengthsAboveIntMax_Throw(string hex)
    {
        var reader = new MsgPackReader(Convert.FromHexString(hex));
        Should.Throw<SerializationFormatException>(() => reader.Skip());
        reader.Position.ShouldBe(0);
    }


    [Fact]
    public void ContainerCountsBeyondRemainingData_Throw()
    {
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("DD7FFFFFFF")).ReadArrayHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("DF7FFFFFFF")).ReadMapHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("93C0C0")).ReadArrayHeader());
        // a map of 2 pairs needs 4 values; 3 bytes is not enough
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("82C0C0C0")).ReadMapHeader());
        new MsgPackReader(Convert.FromHexString("82C0C0C0C0")).ReadMapHeader().ShouldBe(2);
    }


    [Fact]
    public void TruncatedHeaders_Throw()
    {
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("DC00")).ReadArrayHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("DD000000")).ReadArrayHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("DE00")).ReadMapHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("D4")).ReadExtensionHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("C7")).ReadExtensionHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("C801")).ReadExtensionHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("C9000000")).ReadExtensionHeader());
        Should.Throw<SerializationFormatException>(() => new MsgPackReader(Convert.FromHexString("D6FF0000")).ReadTimestamp());
    }


    [Fact]
    public void ReadRaw_PastEnd_Throws()
    {
        var reader = new MsgPackReader(new byte[] { 1, 2, 3 });
        reader.ReadRaw(2).ToArray().ShouldBe(new byte[] { 1, 2 });
        Should.Throw<SerializationFormatException>(() => reader.ReadRaw(2));
        reader.Position.ShouldBe(2);
        reader.ReadRaw(0).Length.ShouldBe(0);
        Should.Throw<ArgumentOutOfRangeException>(() => reader.ReadRaw(-1));
    }


    [Fact]
    public void Position_CanRewindAndRejectsOutOfRange()
    {
        var reader = new MsgPackReader(Ours(w =>
        {
            w.WriteInt64(1);
            w.WriteInt64(2);
        }));
        reader.ReadInt64().ShouldBe(1);
        var mark = reader.Position;
        reader.ReadInt64().ShouldBe(2);
        reader.End.ShouldBeTrue();
        reader.Position = mark;
        reader.ReadInt64().ShouldBe(2);

        Should.Throw<ArgumentOutOfRangeException>(() => reader.Position = -1);
        Should.Throw<ArgumentOutOfRangeException>(() => reader.Position = 3);
    }


    [Fact]
    public void Reader_ReadsFromSliceOfLargerBuffer()
    {
        var bytes = Ours(w =>
        {
            w.WriteString("skip-me");
            w.WriteInt64(-1000);
        });
        var reader = new MsgPackReader(bytes.AsMemory(8));
        reader.ReadInt64().ShouldBe(-1000);
        reader.End.ShouldBeTrue();
    }


    // ---------------------------------------------------------------- whole-document interop

    [Fact]
    public void Document_WrittenByUs_ReadByThem()
    {
        var bytes = Ours(w =>
        {
            w.WriteArrayHeader(6);
            w.WriteInt64(-42);
            w.WriteString("name");
            w.WriteBinary(new byte[] { 1, 2, 3 });
            w.WriteMapHeader(1);
            w.WriteString("k");
            w.WriteBoolean(true);
            w.WriteTimestamp(new DateTime(2001, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc));
            w.WriteDouble(2.5);
        });

        var r = new Theirs.MessagePackReader(bytes.AsMemory());
        r.ReadArrayHeader().ShouldBe(6);
        r.ReadInt64().ShouldBe(-42);
        r.ReadString().ShouldBe("name");
        r.ReadBinary().ShouldBe(new byte[] { 1, 2, 3 });
        r.ReadMapHeader().ShouldBe(1);
        r.ReadString().ShouldBe("k");
        r.ReadBoolean().ShouldBeTrue();
        r.ReadTimestamp().ShouldBe(new DateTime(2001, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc));
        r.ReadDouble().ShouldBe(2.5);
        r.End.ShouldBeTrue();
    }
}
