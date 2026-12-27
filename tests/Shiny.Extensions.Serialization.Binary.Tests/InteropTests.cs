using System.Formats.Cbor;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace Shiny.Extensions.Serialization.Binary.Tests;


/// <summary>
/// Our bytes read by independent decoders, and theirs read by us: MongoDB.Bson for BSON, MessagePack-CSharp for
/// MessagePack, and System.Formats.Cbor's reader walked by hand for CBOR. (Reflection is fine here: only the tests use it.)
/// </summary>
public class InteropTests
{
    static readonly Guid SampleId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");


    // ------------------------------------------------------------------- BSON

    [Fact]
    public void Bson_written_by_us_reads_in_MongoDB()
    {
        var value = new Everything
        {
            Int = 5,
            Long = 1L << 40,
            String = "text",
            Guid = SampleId,
            Decimal = 12.345m,
            DateTime = new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
            Bytes = [1, 2, 3],
            NullableInt = null,
            Bool = true
        };

        var document = BsonSerializer.Deserialize<BsonDocument>(Bson.Default.Serialize(value));

        document["Int"].BsonType.ShouldBe(MongoDB.Bson.BsonType.Int32);
        document["Int"].AsInt32.ShouldBe(5);
        document["Long"].AsInt64.ShouldBe(1L << 40);
        document["String"].AsString.ShouldBe("text");
        document["Guid"].AsBsonBinaryData.SubType.ShouldBe(BsonBinarySubType.UuidStandard);
        document["Guid"].AsBsonBinaryData.ToGuid(GuidRepresentation.Standard).ShouldBe(SampleId);
        document["Decimal"].AsDecimal128.ShouldBe(new Decimal128(12.345m));
        document["DateTime"].ToUniversalTime().ShouldBe(value.DateTime);
        document["Bytes"].AsByteArray.ShouldBe(new byte[] { 1, 2, 3 });
        document["NullableInt"].IsBsonNull.ShouldBeTrue();
        document["Bool"].AsBoolean.ShouldBeTrue();
    }


    [Fact]
    public void Bson_polymorphic_and_nested_reads_in_MongoDB()
    {
        var drawing = new Drawing { Shapes = [new Circle { Radius = 2 }], Pet = new Dog { Name = "Rex" } };
        var document = BsonSerializer.Deserialize<BsonDocument>(Bson.Default.Serialize(drawing));

        var circle = document["Shapes"].AsBsonArray[0].AsBsonDocument;
        circle["kind"].AsString.ShouldBe("circle");
        circle["Radius"].AsDouble.ShouldBe(2);
        document["Pet"]["$type"].AsInt32.ShouldBe(1);
        document["Pet"]["Name"].AsString.ShouldBe("Rex");
    }


    [Fact]
    public void Bson_written_by_MongoDB_reads_in_ours()
    {
        var document = new BsonDocument
        {
            { "Name", "Allan" },
            { "Age", 42L },                                         // int64 into an int
            { "Born", "1984-05-06T07:08:09.0000000-05:00" },
            { "Addresses", new BsonArray { new BsonDocument { { "Street", "1 Main" }, { "City", "Toronto" }, { "Zip", 5 } } } },
            { "Status", 10 },
            { "Favourite", "lime" },
            { "Extra", new BsonDocument { { "ignored", new ObjectId() }, { "too", new BsonRegularExpression("a.*") } } }
        };

        var person = Bson.Default.Deserialize<Person>(document.ToBson());

        person.Name.ShouldBe("Allan");
        person.Age.ShouldBe(42);
        person.Born.Offset.ShouldBe(TimeSpan.FromHours(-5));
        person.Addresses.Single().Zip.ShouldBe(5);
        person.Status.ShouldBe(Status.Suspended);
        person.Favourite.ShouldBe(Color.Green);
    }


    // ------------------------------------------------------------- MessagePack

    [Fact]
    public void MessagePack_written_by_us_reads_in_MessagePack_CSharp()
    {
        var bytes = MsgPack.Default.Serialize(new Person("Allan", 42, DateTimeOffset.UnixEpoch, [new Address("1 Main", "Toronto", 1)])
        {
            Status = Status.Suspended,
            Favourite = Color.Blue
        });

        using var json = JsonDocument.Parse(MessagePack.MessagePackSerializer.ConvertToJson(bytes));
        var root = json.RootElement;
        root.GetProperty("Name").GetString().ShouldBe("Allan");
        root.GetProperty("Age").GetInt32().ShouldBe(42);
        root.GetProperty("Status").GetInt32().ShouldBe(10);
        root.GetProperty("Favourite").GetString().ShouldBe("Blue");
        root.GetProperty("Addresses")[0].GetProperty("City").GetString().ShouldBe("Toronto");
    }


    [Fact]
    public void MessagePack_timestamp_and_guid_read_in_MessagePack_CSharp()
    {
        var when = new DateTime(2026, 12, 26, 1, 2, 3, DateTimeKind.Utc);
        var ours = MsgPack.Default.Serialize(new Everything { DateTime = when, Guid = SampleId });

        // Walk the map with MessagePack-CSharp's own reader up to the two values
        var reader = new MessagePack.MessagePackReader(ours.AsMemory());
        var count = reader.ReadMapHeader();
        DateTime? timestamp = null;
        string? guid = null;
        for (var i = 0; i < count; i++)
        {
            var key = reader.ReadString();
            if (key == "DateTime")
                timestamp = reader.ReadTimestamp();
            else if (key == "Guid")
                guid = reader.ReadString();
            else
                reader.Skip();
        }

        timestamp.ShouldBe(when);
        guid.ShouldBe(SampleId.ToString("D"));
    }


    [Fact]
    public void MessagePack_written_by_MessagePack_CSharp_reads_in_ours()
    {
        var writer = new MessagePack.MessagePackWriter();
        byte[] bytes;
        try
        {
            writer.WriteMapHeader(3);
            writer.WriteString("Unknown");
            writer.WriteArrayHeader(2);
            writer.WriteInt64(1);
            writer.WriteMapHeader(1);
            writer.WriteString("deep");
            writer.WriteDouble(3.5);
            writer.WriteString("Amount");
            writer.WriteInt64(1234567890123L);
            writer.WriteString("Code");
            writer.WriteString("X1");
            bytes = writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }

        var payload = MsgPack.Default.Deserialize<Vendor.ForeignPayload>(bytes);
        payload.Code.ShouldBe("X1");
        payload.Amount.ShouldBe(1234567890123L);
    }


    [Theory]
    [InlineData(-5 * 60)]
    [InlineData(0)]
    [InlineData(5 * 60 + 30)]
    public void MessagePack_DateTimeOffset_matches_MessagePack_CSharp(int offsetMinutes)
    {
        var value = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromMinutes(offsetMinutes));

        var ours = MsgPack.Default.Serialize(value);
        var theirs = MessagePack.MessagePackSerializer.Serialize(value);

        ours.ShouldBe(theirs);
        MessagePack.MessagePackSerializer.Deserialize<DateTimeOffset>(ours).ShouldBe(value);
        MessagePack.MessagePackSerializer.Deserialize<DateTimeOffset>(ours).Offset.ShouldBe(value.Offset);
        MsgPack.Default.Deserialize<DateTimeOffset>(theirs).ShouldBe(value);
        MsgPack.Default.Deserialize<DateTimeOffset>(theirs).Offset.ShouldBe(value.Offset);
    }


    // -------------------------------------------------------------------- CBOR

    [Fact]
    public void Cbor_uses_standard_tags()
    {
        var bytes = Cbor.Default.Serialize(new Everything
        {
            Guid = SampleId,
            DateTimeOffset = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            DateOnly = new DateOnly(2026, 1, 2),
            Uri = new Uri("https://example.com")
        });

        var tags = new Dictionary<string, CborTag>();
        var reader = new CborReader(bytes);
        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            var key = reader.ReadTextString();
            var isTagged = reader.PeekState() == CborReaderState.Tag;
            if (isTagged)
                tags[key] = reader.PeekTag();

            reader.SkipValue();
        }

        tags["Guid"].ShouldBe((CborTag)37);
        tags["DateTimeOffset"].ShouldBe(CborTag.DateTimeString);
        tags["DateOnly"].ShouldBe((CborTag)1004);
        tags["Uri"].ShouldBe(CborTag.Uri);
    }


    [Fact]
    public void Cbor_written_by_hand_reads_in_ours()
    {
        // A map with keys out of order, an unknown nested key and an indefinite-length array
        var writer = new CborWriter(CborConformanceMode.Lax, convertIndefiniteLengthEncodings: false);
        writer.WriteStartMap(null);
        writer.WriteTextString("Addresses");
        writer.WriteStartArray(null);
        writer.WriteStartMap(2);
        writer.WriteTextString("City");
        writer.WriteTextString("Toronto");
        writer.WriteTextString("Street");
        writer.WriteTextString("1 Main");
        writer.WriteEndMap();
        writer.WriteEndArray();
        writer.WriteTextString("unknown");
        writer.WriteStartMap(1);
        writer.WriteTextString("nested");
        writer.WriteDouble(1.5);
        writer.WriteEndMap();
        writer.WriteTextString("Name");
        writer.WriteTextString("Allan");
        writer.WriteTextString("Age");
        writer.WriteInt32(42);
        writer.WriteTextString("Born");
        writer.WriteDateTimeOffset(DateTimeOffset.UnixEpoch);
        writer.WriteEndMap();

        var person = Cbor.Default.Deserialize<Person>(writer.Encode());
        person.Name.ShouldBe("Allan");
        person.Age.ShouldBe(42);
        person.Addresses.Single().City.ShouldBe("Toronto");
    }
}
