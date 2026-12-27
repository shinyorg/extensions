using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Shiny.Serialization;
using Shiny.Serialization.Bson;
using MB = MongoDB.Bson;
using MBS = MongoDB.Bson.Serialization;
using static MongoDB.Bson.BsonExtensionMethods;

namespace Shiny.Extensions.Serialization.Binary.Tests.LowLevel;


public class BsonLowLevelTests
{
    // ---------------------------------------------------------------- helpers

    static byte[] Doc(Action<BsonWriter> body)
    {
        var w = new BsonWriter();
        var start = w.BeginDocument();
        body(w);
        w.EndDocument(start);
        return w.WrittenSpan.ToArray();
    }

    static MB.BsonDocument Mongo(byte[] bytes) => MBS.BsonSerializer.Deserialize<MB.BsonDocument>(bytes);

    static (BsonReader Reader, int End) Open(byte[] bytes)
    {
        var r = new BsonReader(bytes);
        var end = r.BeginDocument();
        return (r, end);
    }

    static void ExpectElement(BsonReader r, int end, BsonType type, string name)
    {
        r.ReadElement(end, out BsonType t, out string n).ShouldBeTrue();
        t.ShouldBe(type);
        n.ShouldBe(name);
    }

    static void ExpectEnd(BsonReader r, int end, int totalLength)
    {
        r.ReadElement(end, out BsonType _, out string _).ShouldBeFalse();
        r.Position.ShouldBe(end);
        r.Position.ShouldBe(totalLength);
    }

    static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    static decimal D(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    static int Scale(decimal d) => (decimal.GetBits(d)[3] >> 16) & 0xFF;

    static bool IsNegative(decimal d) => decimal.GetBits(d)[3] < 0;

    static decimal NegativeZero(byte scale = 0) => new(0, 0, 0, true, scale);

    static byte[] Decimal128Doc(MB.Decimal128 value)
        => new MB.BsonDocument("d", new MB.BsonDecimal128(value)).ToBson();

    static decimal ReadDecimalDoc(byte[] bytes)
    {
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.Decimal128, "d");
        return r.ReadDecimal128();
    }

    static decimal ReadIeee(ulong high, ulong low) => ReadDecimalDoc(Decimal128Doc(MB.Decimal128.FromIEEEBits(high, low)));


    // ---------------------------------------------------------------- framing

    [Fact]
    public void EmptyDocument_IsFiveBytes()
    {
        var bytes = Doc(_ => { });
        bytes.ShouldBe(new byte[] { 5, 0, 0, 0, 0 });
        Mongo(bytes).ElementCount.ShouldBe(0);

        var (r, end) = Open(bytes);
        end.ShouldBe(5);
        ExpectEnd(r, end, 5);
    }

    [Fact]
    public void Int32Element_MatchesSpecBytes()
    {
        // {"a": 1} from the spec style: len, 0x10 'a' 0x00, int32, 0x00
        var bytes = Doc(w => w.WriteInt32("a", 1));
        bytes.ShouldBe(Hex("0C000000 10 6100 01000000 00"));
        bytes.ShouldBe(new MB.BsonDocument("a", 1).ToBson());
    }

    [Fact]
    public void StringElement_MatchesMongoBytes()
    {
        var bytes = Doc(w => w.WriteString("hello", "world"));
        bytes.ShouldBe(Hex("16000000 02 68656C6C6F00 06000000 776F726C6400 00"));
        bytes.ShouldBe(new MB.BsonDocument("hello", "world").ToBson());
    }

    [Fact]
    public void Writer_CopyTo_Reset_And_Growth()
    {
        var w = new BsonWriter();
        var big = new string('x', 100_000);
        var start = w.BeginDocument();
        w.WriteString("big", big);
        w.EndDocument(start);

        var output = new ArrayBufferWriter<byte>();
        w.CopyTo(output);
        output.WrittenSpan.ToArray().ShouldBe(w.WrittenSpan.ToArray());
        w.Length.ShouldBe(output.WrittenCount);
        Mongo(output.WrittenSpan.ToArray())["big"].AsString.ShouldBe(big);

        w.Reset();
        w.Length.ShouldBe(0);
        start = w.BeginDocument();
        w.WriteInt32("a", 1);
        w.EndDocument(start);
        w.WrittenSpan.ToArray().ShouldBe(new MB.BsonDocument("a", 1).ToBson());
    }

    [Fact]
    public void Writer_NameWithNul_Throws()
    {
        var w = new BsonWriter();
        Should.Throw<ArgumentException>(() => w.WriteName(BsonType.Int32, "a\0b"));
        Should.Throw<ArgumentException>(() => w.WriteInt32("\0", 1));
    }

    [Fact]
    public void Writer_EndDocument_BadOffset_Throws()
    {
        var w = new BsonWriter();
        Should.Throw<ArgumentOutOfRangeException>(() => w.EndDocument(0));
        w.BeginDocument();
        Should.Throw<ArgumentOutOfRangeException>(() => w.EndDocument(-1));
        Should.Throw<ArgumentOutOfRangeException>(() => w.EndDocument(1));
    }

    [Fact]
    public void Reader_Position_CanPeekAndRewind()
    {
        var bytes = Doc(w =>
        {
            w.WriteInt32("a", 7);
            w.WriteString("b", "x");
        });
        var (r, end) = Open(bytes);
        var mark = r.Position;
        ExpectElement(r, end, BsonType.Int32, "a");
        r.Position = mark;
        ExpectElement(r, end, BsonType.Int32, "a");
        r.ReadInt32().ShouldBe(7);
        ExpectElement(r, end, BsonType.String, "b");
        r.ReadString().ShouldBe("x");
        ExpectEnd(r, end, bytes.Length);

        Should.Throw<ArgumentOutOfRangeException>(() => r.Position = -1);
        Should.Throw<ArgumentOutOfRangeException>(() => r.Position = bytes.Length + 1);
    }

    [Fact]
    public void Reader_Utf8NameOverload()
    {
        var bytes = Doc(w => w.WriteInt32("näme", 3));
        var (r, end) = Open(bytes);
        r.ReadElement(end, out BsonType type, out ReadOnlySpan<byte> name).ShouldBeTrue();
        type.ShouldBe(BsonType.Int32);
        name.SequenceEqual("näme"u8).ShouldBeTrue();
        r.ReadInt32().ShouldBe(3);
        r.ReadElement(end, out BsonType _, out ReadOnlySpan<byte> _).ShouldBeFalse();
    }


    // ---------------------------------------------------------------- our writer -> MongoDB.Bson

    static readonly Guid SampleGuid = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    [Fact]
    public void OurWriter_EveryType_DecodedByMongo()
    {
        var bin16 = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var vector = new byte[] { 0x03, 0x00, 1, 2, 3 }; // int8 vector
        var when = new DateTime(2024, 5, 6, 7, 8, 9, 123, DateTimeKind.Utc).AddTicks(4567);

        var bytes = Doc(w =>
        {
            w.WriteDouble("dbl", 3.25);
            w.WriteDouble("nan", double.NaN);
            w.WriteDouble("pinf", double.PositiveInfinity);
            w.WriteDouble("ninf", double.NegativeInfinity);
            w.WriteDouble("negz", -0.0);
            w.WriteDouble("eps", double.Epsilon);
            w.WriteString("empty", "");
            w.WriteString("unicode", "héllo wörld ✓ 日本語 🎉");
            w.WriteString("embeddednul", "a\0b");

            w.WriteName(BsonType.Document, "sub");
            var sub = w.BeginDocument();
            w.WriteInt32("x", 1);
            w.WriteName(BsonType.Document, "deeper");
            var deeper = w.BeginDocument();
            w.WriteString("y", "z");
            w.EndDocument(deeper);
            w.EndDocument(sub);

            w.WriteName(BsonType.Array, "arr");
            var arr = w.BeginDocument();
            for (var i = 0; i < 12; i++)
            {
                w.WriteName(BsonType.Int32, i);
                w.WriteInt32Value(i * 10);
            }
            w.EndDocument(arr);

            w.WriteName(BsonType.Array, "emptyarr");
            w.EndDocument(w.BeginDocument());

            w.WriteName(BsonType.Binary, "bin0");
            w.WriteBinaryValue(new byte[] { 1, 2, 3 }, BsonBinarySubtype.Generic);
            w.WriteName(BsonType.Binary, "binempty");
            w.WriteBinaryValue(ReadOnlySpan<byte>.Empty, BsonBinarySubtype.Generic);
            w.WriteName(BsonType.Binary, "bin1");
            w.WriteBinaryValue(new byte[] { 9 }, BsonBinarySubtype.Function);
            w.WriteName(BsonType.Binary, "bin2");
            w.WriteBinaryValue(new byte[] { 4, 5, 6, 7 }, BsonBinarySubtype.BinaryOld);
            w.WriteName(BsonType.Binary, "bin3");
            w.WriteBinaryValue(bin16, BsonBinarySubtype.UuidOld);
            w.WriteName(BsonType.Binary, "bin4");
            w.WriteBinaryValue(bin16, BsonBinarySubtype.Uuid);
            w.WriteName(BsonType.Binary, "bin5");
            w.WriteBinaryValue(bin16, BsonBinarySubtype.Md5);
            w.WriteName(BsonType.Binary, "bin6");
            w.WriteBinaryValue(new byte[] { 1, 2 }, BsonBinarySubtype.Encrypted);
            w.WriteName(BsonType.Binary, "bin7");
            w.WriteBinaryValue(new byte[] { 3, 4 }, BsonBinarySubtype.Column);
            w.WriteName(BsonType.Binary, "bin8");
            w.WriteBinaryValue(new byte[] { 5 }, BsonBinarySubtype.Sensitive);
            w.WriteName(BsonType.Binary, "bin9");
            w.WriteBinaryValue(vector, BsonBinarySubtype.Vector);
            w.WriteName(BsonType.Binary, "bin80");
            w.WriteBinaryValue(new byte[] { 0xAA }, BsonBinarySubtype.UserDefined);

            w.WriteName(BsonType.Binary, "guid");
            w.WriteGuidValue(SampleGuid);

            w.WriteBoolean("t", true);
            w.WriteBoolean("f", false);

            w.WriteName(BsonType.DateTime, "when");
            w.WriteDateTimeValue(when);
            w.WriteName(BsonType.DateTime, "epoch");
            w.WriteDateTimeValue(DateTime.UnixEpoch);
            w.WriteName(BsonType.DateTime, "pre1970");
            w.WriteDateTimeValue(new DateTime(1969, 7, 20, 20, 17, 40, DateTimeKind.Utc));
            w.WriteName(BsonType.DateTime, "min");
            w.WriteDateTimeValue(DateTime.MinValue);
            w.WriteName(BsonType.DateTime, "max");
            w.WriteDateTimeValue(DateTime.MaxValue);

            w.WriteNull("nul");
            w.WriteInt32("i32min", int.MinValue);
            w.WriteInt32("i32max", int.MaxValue);
            w.WriteInt64("i64min", long.MinValue);
            w.WriteInt64("i64max", long.MaxValue);

            w.WriteName(BsonType.Decimal128, "dec");
            w.WriteDecimal128Value(1.50m);
            w.WriteName(BsonType.Decimal128, "decmax");
            w.WriteDecimal128Value(decimal.MaxValue);
        });

        var d = Mongo(bytes);
        d["dbl"].AsDouble.ShouldBe(3.25);
        double.IsNaN(d["nan"].AsDouble).ShouldBeTrue();
        d["pinf"].AsDouble.ShouldBe(double.PositiveInfinity);
        d["ninf"].AsDouble.ShouldBe(double.NegativeInfinity);
        d["negz"].AsDouble.ShouldBe(0.0); // MongoDB caches small BsonDouble values, so it loses the sign; the bytes are checked below
        bytes.AsSpan().IndexOf(BitConverter.GetBytes(-0.0)).ShouldBeGreaterThan(0);
        d["eps"].AsDouble.ShouldBe(double.Epsilon);
        d["empty"].AsString.ShouldBe("");
        d["unicode"].AsString.ShouldBe("héllo wörld ✓ 日本語 🎉");
        d["embeddednul"].AsString.ShouldBe("a\0b");

        d["sub"].AsBsonDocument["x"].AsInt32.ShouldBe(1);
        d["sub"].AsBsonDocument["deeper"].AsBsonDocument["y"].AsString.ShouldBe("z");
        d["arr"].AsBsonArray.Select(v => v.AsInt32).ShouldBe(Enumerable.Range(0, 12).Select(i => i * 10));
        d["emptyarr"].AsBsonArray.Count.ShouldBe(0);

        d["bin0"].AsBsonBinaryData.Bytes.ShouldBe(new byte[] { 1, 2, 3 });
        d["bin0"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.Binary);
        d["binempty"].AsBsonBinaryData.Bytes.Length.ShouldBe(0);
        d["bin1"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.Function);
        d["bin1"].AsBsonBinaryData.Bytes.ShouldBe(new byte[] { 9 });
        // MongoDB validates the 0x02 inner length and (by default) reports it as subtype 0
        d["bin2"].AsBsonBinaryData.Bytes.ShouldBe(new byte[] { 4, 5, 6, 7 });
        d["bin3"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.UuidLegacy);
        d["bin3"].AsBsonBinaryData.Bytes.ShouldBe(bin16);
        d["bin4"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.UuidStandard);
        d["bin5"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.MD5);
        d["bin5"].AsBsonBinaryData.Bytes.ShouldBe(bin16);
        d["bin6"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.Encrypted);
        ((byte)d["bin7"].AsBsonBinaryData.SubType).ShouldBe((byte)0x07);
        ((byte)d["bin8"].AsBsonBinaryData.SubType).ShouldBe((byte)0x08);
        ((byte)d["bin9"].AsBsonBinaryData.SubType).ShouldBe((byte)0x09);
        d["bin9"].AsBsonBinaryData.Bytes.ShouldBe(vector);
        d["bin80"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.UserDefined);
        d["bin80"].AsBsonBinaryData.Bytes.ShouldBe(new byte[] { 0xAA });

        d["guid"].AsBsonBinaryData.SubType.ShouldBe(MB.BsonBinarySubType.UuidStandard);
        d["guid"].AsBsonBinaryData.ToGuid(MB.GuidRepresentation.Standard).ShouldBe(SampleGuid);
        d["guid"].AsBsonBinaryData.Bytes.ShouldBe(Hex("00112233445566778899AABBCCDDEEFF"));

        d["t"].AsBoolean.ShouldBeTrue();
        d["f"].AsBoolean.ShouldBeFalse();

        d["when"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(new DateTimeOffset(when).ToUnixTimeMilliseconds());
        d["when"].ToUniversalTime().ShouldBe(new DateTime(2024, 5, 6, 7, 8, 9, 123, DateTimeKind.Utc));
        d["epoch"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(0);
        d["pre1970"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(-14182940000L);
        d["min"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(-62135596800000L);
        d["min"].ToUniversalTime().ShouldBe(DateTime.MinValue);
        d["max"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(253402300799999L);
        d["max"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(new MB.BsonDateTime(DateTime.MaxValue).MillisecondsSinceEpoch);

        d["nul"].IsBsonNull.ShouldBeTrue();
        d["i32min"].AsInt32.ShouldBe(int.MinValue);
        d["i32max"].AsInt32.ShouldBe(int.MaxValue);
        d["i64min"].AsInt64.ShouldBe(long.MinValue);
        d["i64max"].AsInt64.ShouldBe(long.MaxValue);

        d["dec"].AsDecimal128.ToString().ShouldBe("1.50");
        MB.Decimal128.ToDecimal(d["dec"].AsDecimal128).ShouldBe(1.50m);
        MB.Decimal128.ToDecimal(d["decmax"].AsDecimal128).ShouldBe(decimal.MaxValue);

        // RawBsonDocument walks the bytes lazily: make sure it agrees too
        using var raw = new MB.RawBsonDocument(bytes);
        raw.ElementCount.ShouldBe(d.ElementCount);
        raw["unicode"].AsString.ShouldBe("héllo wörld ✓ 日本語 🎉");
        raw["sub"].AsBsonDocument["deeper"].AsBsonDocument["y"].AsString.ShouldBe("z");
        raw["arr"].AsBsonArray.Count.ShouldBe(12);
        raw["i64min"].AsInt64.ShouldBe(long.MinValue);
        raw.Names.ShouldBe(d.Names);

        // and our own reader reads everything back
        ReadEverythingBack(bytes, bin16, vector, when);
    }

    static void ReadEverythingBack(byte[] bytes, byte[] bin16, byte[] vector, DateTime when)
    {
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.Double, "dbl"); r.ReadDouble().ShouldBe(3.25);
        ExpectElement(r, end, BsonType.Double, "nan"); double.IsNaN(r.ReadDouble()).ShouldBeTrue();
        ExpectElement(r, end, BsonType.Double, "pinf"); r.ReadDouble().ShouldBe(double.PositiveInfinity);
        ExpectElement(r, end, BsonType.Double, "ninf"); r.ReadDouble().ShouldBe(double.NegativeInfinity);
        ExpectElement(r, end, BsonType.Double, "negz"); double.IsNegative(r.ReadDouble()).ShouldBeTrue();
        ExpectElement(r, end, BsonType.Double, "eps"); r.ReadDouble().ShouldBe(double.Epsilon);
        ExpectElement(r, end, BsonType.String, "empty"); r.ReadString().ShouldBe("");
        ExpectElement(r, end, BsonType.String, "unicode"); r.ReadString().ShouldBe("héllo wörld ✓ 日本語 🎉");
        ExpectElement(r, end, BsonType.String, "embeddednul"); r.ReadString().ShouldBe("a\0b");

        ExpectElement(r, end, BsonType.Document, "sub");
        var sub = r.BeginDocument();
        ExpectElement(r, sub, BsonType.Int32, "x"); r.ReadInt32().ShouldBe(1);
        ExpectElement(r, sub, BsonType.Document, "deeper");
        var deeper = r.BeginDocument();
        ExpectElement(r, deeper, BsonType.String, "y"); r.ReadString().ShouldBe("z");
        r.ReadElement(deeper, out BsonType _, out string _).ShouldBeFalse();
        r.ReadElement(sub, out BsonType _, out string _).ShouldBeFalse();

        ExpectElement(r, end, BsonType.Array, "arr");
        var arr = r.BeginDocument();
        var values = new List<int>();
        var names = new List<string>();
        while (r.ReadElement(arr, out BsonType t, out string n))
        {
            t.ShouldBe(BsonType.Int32);
            names.Add(n);
            values.Add(r.ReadInt32());
        }
        names.ShouldBe(Enumerable.Range(0, 12).Select(i => i.ToString(CultureInfo.InvariantCulture)));
        values.ShouldBe(Enumerable.Range(0, 12).Select(i => i * 10));

        ExpectElement(r, end, BsonType.Array, "emptyarr");
        var ea = r.BeginDocument();
        r.ReadElement(ea, out BsonType _, out string _).ShouldBeFalse();

        void Bin(string name, BsonBinarySubtype subtype, byte[] expected)
        {
            ExpectElement(r, end, BsonType.Binary, name);
            r.ReadBinary(out var st).ShouldBe(expected);
            st.ShouldBe(subtype);
        }
        Bin("bin0", BsonBinarySubtype.Generic, new byte[] { 1, 2, 3 });
        Bin("binempty", BsonBinarySubtype.Generic, Array.Empty<byte>());
        Bin("bin1", BsonBinarySubtype.Function, new byte[] { 9 });
        Bin("bin2", BsonBinarySubtype.BinaryOld, new byte[] { 4, 5, 6, 7 });
        Bin("bin3", BsonBinarySubtype.UuidOld, bin16);
        Bin("bin4", BsonBinarySubtype.Uuid, bin16);
        Bin("bin5", BsonBinarySubtype.Md5, bin16);
        Bin("bin6", BsonBinarySubtype.Encrypted, new byte[] { 1, 2 });
        Bin("bin7", BsonBinarySubtype.Column, new byte[] { 3, 4 });
        Bin("bin8", BsonBinarySubtype.Sensitive, new byte[] { 5 });
        Bin("bin9", BsonBinarySubtype.Vector, vector);
        Bin("bin80", BsonBinarySubtype.UserDefined, new byte[] { 0xAA });

        ExpectElement(r, end, BsonType.Binary, "guid"); r.ReadGuid().ShouldBe(SampleGuid);
        ExpectElement(r, end, BsonType.Boolean, "t"); r.ReadBoolean().ShouldBeTrue();
        ExpectElement(r, end, BsonType.Boolean, "f"); r.ReadBoolean().ShouldBeFalse();

        ExpectElement(r, end, BsonType.DateTime, "when");
        var w = r.ReadDateTime();
        w.Kind.ShouldBe(DateTimeKind.Utc);
        w.ShouldBe(new DateTime(when.Ticks - when.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc));
        ExpectElement(r, end, BsonType.DateTime, "epoch"); r.ReadDateTime().ShouldBe(DateTime.UnixEpoch);
        ExpectElement(r, end, BsonType.DateTime, "pre1970"); r.ReadDateTime().ShouldBe(new DateTime(1969, 7, 20, 20, 17, 40, DateTimeKind.Utc));
        ExpectElement(r, end, BsonType.DateTime, "min"); r.ReadDateTime().ShouldBe(DateTime.MinValue);
        ExpectElement(r, end, BsonType.DateTime, "max"); r.ReadDateTime().ShouldBe(new DateTime(9999, 12, 31, 23, 59, 59, 999, DateTimeKind.Utc));

        ExpectElement(r, end, BsonType.Null, "nul");
        ExpectElement(r, end, BsonType.Int32, "i32min"); r.ReadInt32().ShouldBe(int.MinValue);
        ExpectElement(r, end, BsonType.Int32, "i32max"); r.ReadInt32().ShouldBe(int.MaxValue);
        ExpectElement(r, end, BsonType.Int64, "i64min"); r.ReadInt64().ShouldBe(long.MinValue);
        ExpectElement(r, end, BsonType.Int64, "i64max"); r.ReadInt64().ShouldBe(long.MaxValue);
        ExpectElement(r, end, BsonType.Decimal128, "dec");
        var dec = r.ReadDecimal128();
        dec.ShouldBe(1.50m);
        Scale(dec).ShouldBe(2);
        ExpectElement(r, end, BsonType.Decimal128, "decmax"); r.ReadDecimal128().ShouldBe(decimal.MaxValue);
        ExpectEnd(r, end, bytes.Length);
    }

    [Fact]
    public void DateTime_KindHandling()
    {
        var utc = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var unspecified = DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
        var local = utc.ToLocalTime();

        var bytes = Doc(w =>
        {
            w.WriteName(BsonType.DateTime, "u"); w.WriteDateTimeValue(utc);
            w.WriteName(BsonType.DateTime, "s"); w.WriteDateTimeValue(unspecified);
            w.WriteName(BsonType.DateTime, "l"); w.WriteDateTimeValue(local);
        });
        var d = Mongo(bytes);
        var expected = new DateTimeOffset(utc).ToUnixTimeMilliseconds();
        d["u"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(expected);
        d["s"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(expected);
        d["l"].AsBsonDateTime.MillisecondsSinceEpoch.ShouldBe(expected);
    }

    [Fact]
    public void DateTime_PreEpochSubMillisecond_MatchesMongoTruncation()
    {
        var value = new DateTime(1960, 3, 4, 5, 6, 7, 8, DateTimeKind.Utc).AddTicks(9999);
        var ours = Doc(w => { w.WriteName(BsonType.DateTime, "d"); w.WriteDateTimeValue(value); });
        var theirs = new MB.BsonDocument("d", new MB.BsonDateTime(value)).ToBson();
        ours.ShouldBe(theirs);
    }

    [Theory]
    [InlineData(-62135596800001L)]
    [InlineData(253402300800000L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void DateTime_OutOfRange_Overflows(long ms)
    {
        var bytes = new MB.BsonDocument("d", new MB.BsonDateTime(ms)).ToBson();
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.DateTime, "d");
        Should.Throw<OverflowException>(() => r.ReadDateTime());
    }

    [Fact]
    public void Guid_StandardAndLegacy_ReadFromMongo()
    {
        var doc = new MB.BsonDocument
        {
            { "std", new MB.BsonBinaryData(SampleGuid, MB.GuidRepresentation.Standard) },
            { "legacy", new MB.BsonBinaryData(SampleGuid, MB.GuidRepresentation.CSharpLegacy) },
            { "md5", new MB.BsonBinaryData(new byte[16], MB.BsonBinarySubType.MD5) },
            { "short", new MB.BsonBinaryData(new byte[15], MB.BsonBinarySubType.Binary) }
        };
        var bytes = doc.ToBson();
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.Binary, "std"); r.ReadGuid().ShouldBe(SampleGuid);
        ExpectElement(r, end, BsonType.Binary, "legacy"); r.ReadGuid().ShouldBe(SampleGuid);
        ExpectElement(r, end, BsonType.Binary, "md5"); Should.Throw<SerializationFormatException>(() => r.ReadGuid());

        var (r2, end2) = Open(bytes);
        r2.ReadElement(end2, out BsonType t, out string _); r2.Skip(t);
        r2.ReadElement(end2, out t, out string _); r2.Skip(t);
        r2.ReadElement(end2, out t, out string _); r2.Skip(t);
        ExpectElement(r2, end2, BsonType.Binary, "short");
        Should.Throw<SerializationFormatException>(() => r2.ReadGuid());
    }


    // ---------------------------------------------------------------- MongoDB.Bson -> our reader

    static MB.BsonDocument EverythingMongo() => new()
    {
        { "dbl", 1.5 },
        { "str", "héllo" },
        { "doc", new MB.BsonDocument { { "a", 1 }, { "b", new MB.BsonDocument("c", "d") } } },
        { "arr", new MB.BsonArray { 1, "two", new MB.BsonDocument("three", 3), new MB.BsonArray { 4, 5 } } },
        { "bin", new MB.BsonBinaryData(new byte[] { 1, 2, 3 }) },
        { "undef", MB.BsonUndefined.Value },
        { "oid", new MB.ObjectId("0123456789abcdef01234567") },
        { "bool", true },
        { "date", new MB.BsonDateTime(1_700_000_000_123L) },
        { "nul", MB.BsonNull.Value },
        { "regex", new MB.BsonRegularExpression("^a.*b$", "imx") },
        { "js", new MB.BsonJavaScript("function() { return 1; }") },
        { "sym", MB.BsonSymbol.Create("symbol") },
        { "jsscope", new MB.BsonJavaScriptWithScope("function() { return x; }", new MB.BsonDocument { { "x", 1 }, { "nested", new MB.BsonDocument("y", new MB.BsonArray { 1, 2 }) } }) },
        { "i32", -42 },
        { "ts", new MB.BsonTimestamp(1234567, 89) },
        { "i64", 9_000_000_000L },
        { "dec", new MB.BsonDecimal128(MB.Decimal128.Parse("-12.340")) },
        { "min", MB.BsonMinKey.Value },
        { "max", MB.BsonMaxKey.Value },
        { "last", "end" }
    };

    [Fact]
    public void MongoWriter_EveryType_ReadOrSkippedByOurs()
    {
        var bytes = EverythingMongo().ToBson();
        var (r, end) = Open(bytes);

        ExpectElement(r, end, BsonType.Double, "dbl"); r.ReadDouble().ShouldBe(1.5);
        ExpectElement(r, end, BsonType.String, "str"); r.ReadString().ShouldBe("héllo");

        ExpectElement(r, end, BsonType.Document, "doc");
        var doc = r.BeginDocument();
        ExpectElement(r, doc, BsonType.Int32, "a"); r.ReadInt32().ShouldBe(1);
        ExpectElement(r, doc, BsonType.Document, "b");
        var b = r.BeginDocument();
        ExpectElement(r, b, BsonType.String, "c"); r.ReadString().ShouldBe("d");
        r.ReadElement(b, out BsonType _, out string _).ShouldBeFalse();
        r.ReadElement(doc, out BsonType _, out string _).ShouldBeFalse();

        ExpectElement(r, end, BsonType.Array, "arr");
        var arr = r.BeginDocument();
        ExpectElement(r, arr, BsonType.Int32, "0"); r.ReadInt32().ShouldBe(1);
        ExpectElement(r, arr, BsonType.String, "1"); r.ReadString().ShouldBe("two");
        ExpectElement(r, arr, BsonType.Document, "2"); r.Skip(BsonType.Document);
        ExpectElement(r, arr, BsonType.Array, "3");
        var inner = r.BeginDocument();
        ExpectElement(r, inner, BsonType.Int32, "0"); r.ReadInt32().ShouldBe(4);
        ExpectElement(r, inner, BsonType.Int32, "1"); r.ReadInt32().ShouldBe(5);
        r.ReadElement(inner, out BsonType _, out string _).ShouldBeFalse();
        r.ReadElement(arr, out BsonType _, out string _).ShouldBeFalse();

        ExpectElement(r, end, BsonType.Binary, "bin");
        r.ReadBinary(out var st).ShouldBe(new byte[] { 1, 2, 3 });
        st.ShouldBe(BsonBinarySubtype.Generic);

        ExpectElement(r, end, BsonType.Undefined, "undef"); r.Skip(BsonType.Undefined);

        ExpectElement(r, end, BsonType.ObjectId, "oid");
        var oidStart = r.Position;
        r.Skip(BsonType.ObjectId);
        (r.Position - oidStart).ShouldBe(12);
        bytes.AsSpan(oidStart, 12).ToArray().ShouldBe(Hex("0123456789abcdef01234567"));

        ExpectElement(r, end, BsonType.Boolean, "bool"); r.ReadBoolean().ShouldBeTrue();
        ExpectElement(r, end, BsonType.DateTime, "date");
        r.ReadDateTime().ShouldBe(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123L).UtcDateTime);
        ExpectElement(r, end, BsonType.Null, "nul");

        ExpectElement(r, end, BsonType.RegularExpression, "regex"); r.Skip(BsonType.RegularExpression);
        ExpectElement(r, end, BsonType.JavaScript, "js");
        r.ReadString().ShouldBe("function() { return 1; }"); // same body layout as a string
        ExpectElement(r, end, BsonType.Symbol, "sym");
        r.ReadString().ShouldBe("symbol");
        ExpectElement(r, end, BsonType.JavaScriptWithScope, "jsscope"); r.Skip(BsonType.JavaScriptWithScope);

        ExpectElement(r, end, BsonType.Int32, "i32"); r.ReadInt32().ShouldBe(-42);
        ExpectElement(r, end, BsonType.Timestamp, "ts");
        var tsStart = r.Position;
        r.Skip(BsonType.Timestamp);
        BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(tsStart, 8)).ShouldBe(((ulong)1234567 << 32) | 89);

        ExpectElement(r, end, BsonType.Int64, "i64"); r.ReadInt64().ShouldBe(9_000_000_000L);
        ExpectElement(r, end, BsonType.Decimal128, "dec");
        var dec = r.ReadDecimal128();
        dec.ShouldBe(-12.340m);
        Scale(dec).ShouldBe(3);
        ExpectElement(r, end, BsonType.MinKey, "min"); r.Skip(BsonType.MinKey);
        ExpectElement(r, end, BsonType.MaxKey, "max"); r.Skip(BsonType.MaxKey);
        ExpectElement(r, end, BsonType.String, "last"); r.ReadString().ShouldBe("end");
        ExpectEnd(r, end, bytes.Length);
    }

    [Fact]
    public void MongoWriter_EveryType_SkipAll()
    {
        var bytes = EverythingMongo().ToBson();
        var (r, end) = Open(bytes);
        var names = new List<string>();
        while (r.ReadElement(end, out BsonType type, out string name))
        {
            names.Add(name);
            r.Skip(type);
        }
        r.Position.ShouldBe(bytes.Length);
        names.ShouldBe(EverythingMongo().Names);
    }

    [Fact]
    public void MongoWriter_WholeDocument_Skip()
    {
        // skipping the root document from the very start walks every nested element
        var bytes = EverythingMongo().ToBson();
        var r = new BsonReader(bytes);
        r.Skip(BsonType.Document);
        r.Position.ShouldBe(bytes.Length);
    }

    [Fact]
    public void DbPointer_Skipped()
    {
        // {"p": DBPointer("coll", oid), "after": 7}; MongoDB.Bson has no DBPointer value type, so hand-build it
        var bytes = Hex("28000000 0C 7000 05000000 636F6C6C00 0123456789abcdef01234567 10 616674657200 07000000 00");
        bytes.Length.ShouldBe(0x28);

        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.DbPointer, "p");
        r.Skip(BsonType.DbPointer);
        ExpectElement(r, end, BsonType.Int32, "after");
        r.ReadInt32().ShouldBe(7);
        ExpectEnd(r, end, bytes.Length);
    }

    [Fact]
    public void LegacyBinaryOld_FromHandBuiltBytes()
    {
        // MongoDB rewrites subtype 0x02 to 0x00 on output, so build it by hand: total 7 = inner int32 + 3 bytes
        var bytes = Hex("1B000000 05 6200 07000000 02 03000000 AABBCC 10 6300 05000000 00");
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.Binary, "b");
        r.ReadBinary(out var st).ShouldBe(new byte[] { 0xAA, 0xBB, 0xCC });
        st.ShouldBe(BsonBinarySubtype.BinaryOld);
        ExpectElement(r, end, BsonType.Int32, "c");
        r.ReadInt32().ShouldBe(5);
        ExpectEnd(r, end, bytes.Length);

        Mongo(bytes)["b"].AsBsonBinaryData.Bytes.ShouldBe(new byte[] { 0xAA, 0xBB, 0xCC });

        var ours = Doc(w =>
        {
            w.WriteName(BsonType.Binary, "b");
            w.WriteBinaryValue(new byte[] { 0xAA, 0xBB, 0xCC }, BsonBinarySubtype.BinaryOld);
            w.WriteInt32("c", 5);
        });
        ours.ShouldBe(bytes);
    }


    // ---------------------------------------------------------------- decimal128

    public static IEnumerable<object[]> DecimalCases()
    {
        var cases = new List<decimal>
        {
            0m, NegativeZero(), NegativeZero(5), new decimal(0, 0, 0, false, 28), 1m, -1m, 0.1m, -0.1m, 1.50m, -1.50m, 1.0m, 100m,
            decimal.MaxValue, decimal.MinValue, 0.0000000000000000000000000001m, -0.0000000000000000000000000001m,
            79228162514264337593543950335m, 123456789.0123456789m, 7.9228162514264337593543950335m,
            0.5m, 12345678901234567890m, 1e10m, 3.14159265358979323846264338m, decimal.One / 3m, 2m / 3m
        };
        for (byte scale = 0; scale <= 28; scale++)
        {
            cases.Add(new decimal(123456789, 0, 0, false, scale));
            cases.Add(new decimal(123456789, 0, 0, true, scale));
            cases.Add(new decimal(-1, -1, -1, false, scale));
            cases.Add(new decimal(-1, -1, -1, true, scale));
            cases.Add(new decimal(1, 0, 0, false, scale));
            cases.Add(new decimal(0, 0, 0, false, scale));
            cases.Add(new decimal(0, 1, 0, false, scale));
            cases.Add(new decimal(0, 0, 1, true, scale));
        }
        return cases.DistinctBy(c => string.Join(",", decimal.GetBits(c))).Select(c => new object[] { c.ToString(CultureInfo.InvariantCulture), IsNegative(c), Scale(c), decimal.GetBits(c) });
    }

    static decimal FromCase(int[] bits) => new(bits);

    [Theory]
    [MemberData(nameof(DecimalCases))]
    public void Decimal128_MatchesMongoAndRoundTrips(string display, bool negative, int scale, int[] bits)
    {
        var value = FromCase(bits);
        value.ToString(CultureInfo.InvariantCulture).ShouldBe(display);

        var ours = Doc(w => { w.WriteName(BsonType.Decimal128, "d"); w.WriteDecimal128Value(value); });
        var mongo = new MB.Decimal128(value);
        var theirs = Decimal128Doc(mongo);
        ours.ShouldBe(theirs);

        var low = BinaryPrimitives.ReadUInt64LittleEndian(ours.AsSpan(7, 8));
        var high = BinaryPrimitives.ReadUInt64LittleEndian(ours.AsSpan(15, 8));
        low.ShouldBe(mongo.GetIEEELowBits());
        high.ShouldBe(mongo.GetIEEEHighBits());

        var back = ReadDecimalDoc(ours);
        back.ShouldBe(value);
        Scale(back).ShouldBe(scale);
        IsNegative(back).ShouldBe(negative);
        back.ToString(CultureInfo.InvariantCulture).ShouldBe(display);
        decimal.GetBits(back).ShouldBe(bits);

        // MongoDB reads our bytes to the same value
        MB.Decimal128.ToDecimal(Mongo(ours)["d"].AsDecimal128).ShouldBe(value);
    }

    [Theory]
    [InlineData("1E+5", "100000")]
    [InlineData("12E+3", "12000")]
    [InlineData("7.9228162514264337593543950335E+28", "79228162514264337593543950335")]
    [InlineData("-7.9228162514264337593543950335E+28", "-79228162514264337593543950335")]
    [InlineData("1.000000000000000000000000000000000", "1.0000000000000000000000000000")]
    [InlineData("1000000000000000000000000000000000E-10", "100000000000000000000000.00000")]
    [InlineData("1.00000000000000000000000000000E-1", "0.1000000000000000000000000000")]
    [InlineData("1234567890123456789012345678.000000", "1234567890123456789012345678.0")]
    [InlineData("0E+10", "0")]
    [InlineData("0E-40", "0.0000000000000000000000000000")]
    [InlineData("0E+6111", "0")]
    [InlineData("0E-6176", "0.0000000000000000000000000000")]
    [InlineData("1E-28", "0.0000000000000000000000000001")]
    [InlineData("-1.50", "-1.50")]
    [InlineData("9999999999999999999999999999", "9999999999999999999999999999")]
    public void Decimal128_FromMongoParsed(string mongoText, string expected)
    {
        var value = ReadDecimalDoc(Decimal128Doc(MB.Decimal128.Parse(mongoText)));
        value.ToString(CultureInfo.InvariantCulture).ShouldBe(expected);
    }

    [Fact]
    public void Decimal128_NegativeZeroFromMongo()
    {
        var value = ReadDecimalDoc(Decimal128Doc(MB.Decimal128.Parse("-0.00")));
        value.ShouldBe(0m);
        IsNegative(value).ShouldBeTrue();
        Scale(value).ShouldBe(2);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1E-29")]
    [InlineData("1.5E-28")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("-79228162514264337593543950336")]
    [InlineData("1E+29")]
    [InlineData("1E+6111")]
    [InlineData("9999999999999999999999999999999999")]
    [InlineData("1.234567890123456789012345678901234")]
    [InlineData("1E-6176")]
    public void Decimal128_Unrepresentable_Overflows(string mongoText)
    {
        var bytes = Decimal128Doc(MB.Decimal128.Parse(mongoText));
        Should.Throw<OverflowException>(() => ReadDecimalDoc(bytes));
    }

    [Fact]
    public void Decimal128_SignalingNaN_Overflows()
    {
        Should.Throw<OverflowException>(() => ReadIeee(0x7E00_0000_0000_0000UL, 0));
    }

    [Fact]
    public void Decimal128_NonCanonical_TreatedAsZero()
    {
        // "11" combination form with exponent bias (0): implicit 100 prefix -> coefficient >= 2^113 -> zero
        var elevenForm = ReadIeee(0x6000_0000_0000_0000UL | (6176UL << 47), 1);
        elevenForm.ShouldBe(0m);
        Scale(elevenForm).ShouldBe(0);

        var elevenFormNeg = ReadIeee(0xE000_0000_0000_0000UL | (6174UL << 47), 5);
        elevenFormNeg.ShouldBe(0m);
        IsNegative(elevenFormNeg).ShouldBeTrue();
        Scale(elevenFormNeg).ShouldBe(2);

        // first form, coefficient 10^34 (just above the canonical max) -> zero
        var tenTo34 = UInt128.Parse("10000000000000000000000000000000000", CultureInfo.InvariantCulture);
        var high = (6176UL << 49) | (ulong)(tenTo34 >> 64);
        var nonCanonical = ReadIeee(high, (ulong)tenTo34);
        nonCanonical.ShouldBe(0m);

        // 10^34 - 1 with exponent 0 is canonical and simply too large
        var max = tenTo34 - 1;
        Should.Throw<OverflowException>(() => ReadIeee((6176UL << 49) | (ulong)(max >> 64), (ulong)max));
    }


    // ---------------------------------------------------------------- malformed input

    static void ReadAll(byte[] bytes)
    {
        var r = new BsonReader(bytes);
        r.Skip(BsonType.Document);
    }

    [Theory]
    [InlineData("")]                                  // nothing
    [InlineData("0500")]                              // truncated length
    [InlineData("04000000 00")]                       // length < 5
    [InlineData("00000000")]                          // length 0
    [InlineData("FFFFFFFF 00")]                       // negative length
    [InlineData("06000000 00")]                       // length past the data
    [InlineData("05000000 01")]                       // missing terminator
    [InlineData("0C000000 10 6100 01000000 01")]      // last byte not 0x00
    [InlineData("0C000000 00 6100 01000000 00")]      // early terminator
    [InlineData("0C000000 14 6100 01000000 00")]      // unknown type 0x14
    [InlineData("0C000000 80 6100 01000000 00")]      // unknown type 0x80
    [InlineData("0C000000 10 6161 61616161 00")]      // name runs into the terminator
    [InlineData("0B000000 10 6100 010000 00")]        // int32 truncated by the document
    [InlineData("0E000000 02 6100 05000000 6162 00")] // string length past the data
    [InlineData("0E000000 02 6100 02000000 6162 00")] // string missing trailing NUL
    [InlineData("0E000000 02 6100 00000000 6162 00")] // string length 0
    [InlineData("0E000000 02 6100 FFFFFFFF 6162 00")] // string length negative
    [InlineData("0E000000 02 6100 FFFFFF7F 6162 00")] // string length huge
    [InlineData("09000000 08 6100 02 00")]            // invalid bool 0x02
    [InlineData("09000000 08 6100 FF 00")]            // invalid bool 0xFF
    [InlineData("0D000000 05 6100 FFFFFFFF 00 00 00")] // binary negative length
    [InlineData("0D000000 05 6100 10000000 00 00 00")] // binary past end
    [InlineData("12000000 05 6200 05000000 02 03000000 AA 00")] // old binary inner length mismatch
    [InlineData("10000000 05 6200 03000000 02 AABBCC 00")] // old binary missing inner length
    [InlineData("10000000 03 6400 04000000 00 00000000")] // nested doc length too small
    [InlineData("10000000 03 6400 06000000 00 01 0000 00")] // nested doc not terminated
    [InlineData("10000000 03 6400 0D000000 0000000000 00000000")] // nested doc past parent
    [InlineData("0C000000 0B 6100 6162 6300 00")]     // regex options missing NUL
    [InlineData("10000000 0F 6A00 05000000 01000000 00")] // code-with-scope too small
    [InlineData("1C000000 0F 6A00 0E000000 02000000 6100 05000000 00 0000000000 00")] // code-with-scope length mismatch
    public void Malformed_Throws(string hex)
    {
        Should.Throw<SerializationFormatException>(() => ReadAll(Hex(hex)));
    }

    [Fact]
    public void Truncated_Message()
    {
        var ex = Should.Throw<SerializationFormatException>(() => new BsonReader(Hex("0500")).BeginDocument());
        ex.Message.ShouldContain("nexpected end of data");
    }

    [Fact]
    public void Truncated_Values_Throw()
    {
        Should.Throw<SerializationFormatException>(() => new BsonReader(new byte[3]).ReadInt32());
        Should.Throw<SerializationFormatException>(() => new BsonReader(new byte[7]).ReadInt64());
        Should.Throw<SerializationFormatException>(() => new BsonReader(new byte[7]).ReadDouble());
        Should.Throw<SerializationFormatException>(() => new BsonReader(new byte[15]).ReadDecimal128());
        Should.Throw<SerializationFormatException>(() => new BsonReader(new byte[7]).ReadDateTime());
        Should.Throw<SerializationFormatException>(() => new BsonReader(Array.Empty<byte>()).ReadBoolean());
        Should.Throw<SerializationFormatException>(() => new BsonReader(Hex("05000000 6162")).ReadString());
        Should.Throw<SerializationFormatException>(() => new BsonReader(Hex("10000000 04 0102")).ReadGuid());
        Should.Throw<SerializationFormatException>(() => new BsonReader(Hex("03000000 00 01")).ReadBinary(out _));
    }

    [Fact]
    public void InvalidUtf8_Throws()
    {
        var bad = Hex("0F000000 02 6100 03000000 C328 00 00");
        var (r, end) = Open(bad);
        ExpectElement(r, end, BsonType.String, "a");
        Should.Throw<SerializationFormatException>(() => r.ReadString());

        var badName = Hex("0C000000 10 FF00 01000000 00");
        var (r2, end2) = Open(badName);
        Should.Throw<SerializationFormatException>(() => r2.ReadElement(end2, out BsonType _, out string _));
    }

    [Fact]
    public void ReadElement_PastEnd_Throws()
    {
        var bytes = Doc(w =>
        {
            w.WriteName(BsonType.Document, "s");
            var s = w.BeginDocument();
            w.WriteInt32("a", 1);
            w.EndDocument(s);
            w.WriteInt64("b", 2);
        });
        var (r, end) = Open(bytes);
        ExpectElement(r, end, BsonType.Document, "s");
        var sub = r.BeginDocument();
        ExpectElement(r, sub, BsonType.Int32, "a");
        r.ReadInt64(); // reads 8 bytes where the value is 4: runs past the nested document
        Should.Throw<SerializationFormatException>(() => r.ReadElement(sub, out BsonType _, out string _));
    }

    [Fact]
    public void Skip_UnknownType_Throws()
    {
        var r = new BsonReader(new byte[16]);
        Should.Throw<SerializationFormatException>(() => r.Skip((BsonType)0x14));
        Should.Throw<SerializationFormatException>(() => r.Skip((BsonType)0x00));
    }

    static byte[] Nested(int depth)
    {
        var w = new BsonWriter();
        var starts = new Stack<int>();
        starts.Push(w.BeginDocument());
        for (var i = 1; i < depth; i++)
        {
            w.WriteName(i % 2 == 0 ? BsonType.Array : BsonType.Document, i % 2 == 0 ? "0" : "d");
            starts.Push(w.BeginDocument());
        }
        w.WriteInt32("leaf", 1);
        while (starts.Count > 0)
            w.EndDocument(starts.Pop());
        return w.WrittenSpan.ToArray();
    }

    [Fact]
    public void Skip_AtNestingCap_Succeeds()
    {
        var bytes = Nested(BsonReader.MaxDepth);
        var r = new BsonReader(bytes);
        r.Skip(BsonType.Document);
        r.Position.ShouldBe(bytes.Length);
    }

    [Fact]
    public void Skip_PastNestingCap_Throws()
    {
        var bytes = Nested(BsonReader.MaxDepth + 1);
        Should.Throw<SerializationFormatException>(() => new BsonReader(bytes).Skip(BsonType.Document));

        // hostile depth well beyond any stack: still a clean format error
        var hostile = Nested(100_000);
        Should.Throw<SerializationFormatException>(() => new BsonReader(hostile).Skip(BsonType.Document));
    }

    [Fact]
    public void Skip_NestedCodeWithScope_CountsTowardDepth()
    {
        var doc = new MB.BsonDocument("j", new MB.BsonJavaScriptWithScope("x", new MB.BsonDocument("s", new MB.BsonJavaScriptWithScope("y", new MB.BsonDocument("t", 1)))));
        var bytes = doc.ToBson();
        var r = new BsonReader(bytes);
        r.Skip(BsonType.Document);
        r.Position.ShouldBe(bytes.Length);
    }
}
