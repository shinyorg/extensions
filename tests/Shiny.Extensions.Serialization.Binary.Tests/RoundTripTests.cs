using System.Buffers;
using System.Collections.ObjectModel;
using Shiny.Serialization;

namespace Shiny.Extensions.Serialization.Binary.Tests;


/// <summary>The same round trips, run against every binary format.</summary>
public abstract class RoundTripTests
{
    protected abstract IBinarySerializer Serializer { get; }

    /// <summary>BSON can only write a document at the top level.</summary>
    protected virtual bool TopLevelValuesAllowed => true;

    protected abstract string Name { get; }


    T RoundTrip<T>(T value)
    {
        var bytes = this.Serializer.Serialize(value);
        bytes.ShouldNotBeEmpty();
        return this.Serializer.Deserialize<T>(bytes);
    }


    static Person SamplePerson() => new(
        "Allan",
        42,
        new DateTimeOffset(1984, 5, 6, 7, 8, 9, TimeSpan.FromHours(-5)),
        [new Address("1 Main St", "Toronto", 12345), new Address("2 Side Rd", "Ottawa")]
    )
    {
        Status = Status.Suspended,
        Favourite = Color.Green,
        Nickname = null
    };


    [Fact]
    public void Record_with_nested_list_and_enums()
    {
        var person = SamplePerson();
        var back = this.RoundTrip(person);

        back.ShouldBeEquivalentTo(person);
        back.Addresses[1].Zip.ShouldBeNull();
    }


    [Fact]
    public void Every_builtin_type()
    {
        var value = new Everything
        {
            Bool = true,
            Byte = byte.MaxValue,
            SByte = sbyte.MinValue,
            Short = short.MinValue,
            UShort = ushort.MaxValue,
            Int = int.MinValue,
            UInt = uint.MaxValue,
            Long = long.MinValue,
            ULong = long.MaxValue, // BSON has no unsigned 64-bit type: past long.MaxValue it throws (tested on its own)
            Float = 1.25f,
            Double = Math.PI,
            Decimal = 79228162514264337593543950.335m,
            Char = 'é',
            String = "héllo wörld",
            Guid = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
            DateTime = new DateTime(2026, 12, 26, 13, 14, 15, 123, DateTimeKind.Utc),
            DateTimeOffset = new DateTimeOffset(2026, 12, 26, 13, 14, 15, 123, TimeSpan.FromHours(5.5)),
            DateOnly = new DateOnly(2026, 2, 28),
            TimeOnly = new TimeOnly(23, 59, 58, 999),
            TimeSpan = TimeSpan.FromMinutes(90.5),
            Uri = new Uri("https://shinylib.net/docs?x=1"),
            Bytes = [0, 1, 2, 254, 255],
            NullableInt = 7,
            NullableGuid = null,
            NullableStatus = Status.Active,
            Permissions = Permissions.Read | Permissions.Admin
        };

        var back = this.RoundTrip(value);
        back.ShouldBeEquivalentTo(value);
        back.DateTime.Kind.ShouldBe(DateTimeKind.Utc);
        back.DateTimeOffset.Offset.ShouldBe(TimeSpan.FromHours(5.5));
    }


    [Fact]
    public void Defaults_and_nulls()
    {
        var value = new Everything();
        this.RoundTrip(value).ShouldBeEquivalentTo(value);
    }


    [Fact]
    public void Collections_of_every_kind()
    {
        var value = new Collections
        {
            Numbers = [1, -2, int.MaxValue],
            Tags = ["a", "b", ""],
            Places = [new Address("x", "y", 1)],
            Ids = [Guid.NewGuid(), Guid.NewGuid()],
            History = new ObservableCollection<Status> { Status.Active, Status.Suspended },
            Counts = new() { ["one"] = 1, ["two"] = 2 },
            ByName = new Dictionary<string, Address> { ["home"] = new("1", "2", 3) },
            ByNumber = new() { [1] = "one", [-40] = "minus forty" },
            Grid = [[1, 2], [], [3]],
            Lazy = new[] { "p", "q" }.Select(s => s)
        };

        var back = this.RoundTrip(value);
        back.Numbers.ShouldBe(value.Numbers);
        back.Tags.ShouldBe(value.Tags);
        back.Places.ShouldBeEquivalentTo(value.Places.ToList());
        back.Ids.ShouldBe(value.Ids, ignoreOrder: true);
        back.History.ShouldBeOfType<ObservableCollection<Status>>().ShouldBe(value.History);
        back.Counts.ShouldBe(value.Counts, ignoreOrder: true);
        back.ByName["home"].ShouldBe(value.ByName["home"]);
        back.ByNumber.ShouldBe(value.ByNumber, ignoreOrder: true);
        back.Grid!.Select(r => r.ToArray()).ShouldBe(value.Grid.Select(r => r.ToArray()));
        back.Lazy.ShouldBe(["p", "q"]);
    }


    [Fact]
    public void Json_attributes_are_honored()
    {
        var value = new Attributed { Name = "abc", Secret = "changed", Optional = null, Zero = 0, First = 5, Field = 9 };
        var back = this.RoundTrip(value);

        back.Name.ShouldBe("abc");
        back.Secret.ShouldBe("hidden");
        back.Optional.ShouldBeNull();
        back.First.ShouldBe(5);
        back.Field.ShouldBe(9);
        back.Upper.ShouldBe("ABC");
    }


    [Fact]
    public void Ignored_and_conditional_members_are_not_written()
    {
        var bytes = this.Serializer.Serialize(new Attributed { Name = "abc", Optional = null, Zero = 0 });
        var text = System.Text.Encoding.UTF8.GetString(bytes);

        text.ShouldNotContain("Secret");
        text.ShouldNotContain("Optional");
        text.ShouldNotContain("Zero");
        text.ShouldNotContain("Name");   // written as "n"
        text.ShouldContain("Upper");

        var withValues = System.Text.Encoding.UTF8.GetString(this.Serializer.Serialize(new Attributed { Optional = "o", Zero = 1 }));
        withValues.ShouldContain("Optional");
        withValues.ShouldContain("Zero");
    }


    [Fact]
    public void Constructor_parameters_defaults_and_required_members()
    {
        var value = new Constructed("abc", 7) { Owner = "me", Label = "custom" };
        var back = this.RoundTrip(value);

        back.Id.ShouldBe("abc");
        back.Retries.ShouldBe(7);
        back.Owner.ShouldBe("me");
        back.Label.ShouldBe("custom");
    }


    [Fact]
    public void Missing_members_keep_their_defaults()
    {
        // only "Owner" is present: everything else keeps its constructor default or initializer
        var bytes = this.Serializer.Serialize(new OwnerOnly { Owner = "me" });
        var constructed = this.Serializer.Deserialize<Constructed>(bytes);

        constructed.Owner.ShouldBe("me");
        constructed.Id.ShouldBeNull();                   // a constructor parameter without a default
        constructed.Retries.ShouldBe(3);                 // the parameter's own default
        constructed.Label.ShouldBe("default label");     // a setter that wasn't called keeps its initializer
    }


    [Fact]
    public void A_missing_required_member_throws()
    {
        var bytes = this.Serializer.Serialize(new PersonSummary { Name = "no owner here" });
        var ex = Should.Throw<SerializationFormatException>(() => this.Serializer.Deserialize<Constructed>(bytes));
        ex.Message.ShouldContain("Owner");
    }


    [Fact]
    public void Missing_init_members_keep_their_initializers()
    {
        var bytes = this.Serializer.Serialize(new PersonSummary { Name = "x" });
        var settings = this.Serializer.Deserialize<Settings>(bytes);

        settings.Retries.ShouldBe(3);
        settings.Tags.ShouldBe(["default"]);
        settings.Name.ShouldBe("x");

        var full = this.RoundTrip(new Settings { Retries = 7, Tags = ["a", "b"], Name = "n" });
        full.Retries.ShouldBe(7);
        full.Tags.ShouldBe(["a", "b"]);
    }


    [Fact]
    public void JsonInclude_non_public_members_round_trip()
    {
        var account = new Account { Note = "internal note", Secret = "s3cret" }.Deposit(12.5m).Bump().Bump().SetHidden("changed");
        var back = this.RoundTrip(account);

        back.Balance.ShouldBe(12.5m);         // private setter
        back.Note.ShouldBe("internal note");   // internal property
        back.RevealSecret().ShouldBe("s3cret"); // private getter
        back.Version.ShouldBe(2);              // private field
        back.Stamp.ShouldBe("fixed");          // readonly field: written, never assigned
        back.Hidden.ShouldBe("untouched");     // public getter is written, but a private setter without [JsonInclude] is never used

        var text = System.Text.Encoding.UTF8.GetString(this.Serializer.Serialize(account));
        text.ShouldContain("stamp");
        text.ShouldContain("Hidden");
    }


    [Fact]
    public void Inherited_non_public_members_and_init()
    {
        var savings = (SavingsAccount)new SavingsAccount { Rate = 0.05 }.Deposit(100).Bump();
        var back = this.RoundTrip(savings);

        back.Balance.ShouldBe(100);
        back.Version.ShouldBe(1);
        back.Rate.ShouldBe(0.05);
    }


    [Fact]
    public void Generic_types_with_init_and_private_members()
    {
        var envelope = new Envelope<Address> { Body = new Address("1 Main", "Toronto", 9), Kind = "mail" }.WithSequence(42);
        var back = this.RoundTrip(envelope);

        back.Body.ShouldBe(envelope.Body);
        back.Kind.ShouldBe("mail");
        back.Sequence.ShouldBe(42);
    }


    [Fact]
    public void Structs_with_init_and_private_members()
    {
        var back = this.RoundTrip(new Dimensions { Width = 4 }.WithDepth(6));

        back.Width.ShouldBe(4);
        back.Height.ShouldBe(1);
        back.Depth.ShouldBe(6);
    }


    [Fact]
    public void Unknown_members_are_skipped()
    {
        var person = SamplePerson();
        var summary = this.Serializer.Deserialize<PersonSummary>(this.Serializer.Serialize(person));

        summary.Name.ShouldBe("Allan");
        summary.Status.ShouldBe(Status.Suspended);
    }


    [Fact]
    public void Structs()
    {
        this.RoundTrip(new Point(1.5, -2.25)).ShouldBe(new Point(1.5, -2.25));

        var mutable = this.RoundTrip(new MutablePoint { X = 3, Y = 4 });
        mutable.X.ShouldBe(3);
        mutable.Y.ShouldBe(4);
    }


    [Fact]
    public void Polymorphism_by_string_discriminator()
    {
        var drawing = new Drawing
        {
            Shapes =
            [
                new Circle { Radius = 2, Label = "c" },
                new Square { Side = 3 },
                new RoundedSquare { Side = 4, Corner = 0.5, Label = "r" }
            ],
            Background = null,
            Pet = new Dog { Name = "Rex", GoodBoy = false }
        };

        var back = this.RoundTrip(drawing);

        back.Shapes[0].ShouldBeOfType<Circle>().Radius.ShouldBe(2);
        back.Shapes[0].Label.ShouldBe("c");
        back.Shapes[1].ShouldBeOfType<Square>().Side.ShouldBe(3);
        var rounded = back.Shapes[2].ShouldBeOfType<RoundedSquare>();
        rounded.Side.ShouldBe(4);
        rounded.Corner.ShouldBe(0.5);
        back.Background.ShouldBeNull();
        var dog = back.Pet.ShouldBeOfType<Dog>();
        dog.Name.ShouldBe("Rex");
        dog.GoodBoy.ShouldBeFalse();
    }


    [Fact]
    public void Polymorphism_by_number_and_a_concrete_base()
    {
        this.RoundTrip<Animal>(new Cat { Name = "Tom", Lives = 3 }).ShouldBeOfType<Cat>().Lives.ShouldBe(3);
        this.RoundTrip<Animal>(new Animal { Name = "Generic" }).ShouldBeOfType<Animal>().Name.ShouldBe("Generic");
    }


    [Fact]
    public void Polymorphic_base_as_the_top_level_type()
    {
        var back = this.RoundTrip<Shape>(new Circle { Radius = 9 });
        back.ShouldBeOfType<Circle>().Radius.ShouldBe(9);
    }


    [Fact]
    public void Unknown_discriminator_throws()
    {
        // a Circle read as an Animal: Animal's discriminator ("$type") isn't there and Animal's codec reads it as itself;
        // a Shape needs "kind", so data without it can't choose a type
        var bytes = this.Serializer.Serialize(new PersonSummary { Name = "x" });
        Should.Throw<SerializationFormatException>(() => this.Serializer.Deserialize<Shape>(bytes));
    }


    [Fact]
    public void Closed_generic_and_foreign_types_from_assembly_attributes()
    {
        var page = new Page<Person> { Items = [SamplePerson()], Total = 1, Next = "token" };
        this.RoundTrip(page).ShouldBeEquivalentTo(page);

        var foreign = new Vendor.ForeignPayload { Code = "X", Amount = long.MaxValue };
        this.RoundTrip(foreign).ShouldBeEquivalentTo(foreign);
    }


    [Fact]
    public void Recursive_types()
    {
        var tree = new Tree
        {
            Value = "root",
            Children = [new Tree { Value = "a" }, new Tree { Value = "b", Children = [new Tree { Value = "c" }] }]
        };
        this.RoundTrip(tree).ShouldBeEquivalentTo(tree);
    }


    [Fact]
    public void Top_level_collections_and_primitives()
    {
        if (!this.TopLevelValuesAllowed)
            return;

        var people = new List<Person> { SamplePerson(), SamplePerson() with { Name = "Second" } };
        this.RoundTrip(people).ShouldBeEquivalentTo(people);
        this.RoundTrip<IReadOnlyList<Person>>(people).Count.ShouldBe(2);
        this.RoundTrip(people.ToArray()).Length.ShouldBe(2);
        this.RoundTrip(42).ShouldBe(42);
        this.RoundTrip("text").ShouldBe("text");
        this.RoundTrip<string?>(null).ShouldBeNull();
        this.RoundTrip<int?>(null).ShouldBeNull();
        this.RoundTrip(new[] { "a", "b" }).ShouldBe(["a", "b"]);
        this.RoundTrip<Person?>(null).ShouldBeNull();
    }


    [Fact]
    public void Object_and_type_overloads()
    {
        var person = SamplePerson();
        object boxed = person;

        var fromRuntimeType = this.Serializer.Serialize(boxed);
        this.Serializer.Deserialize(fromRuntimeType, typeof(Person)).ShouldBeOfType<Person>().Name.ShouldBe("Allan");

        var fromGivenType = this.Serializer.Serialize(new Circle { Radius = 1 }, typeof(Shape));
        this.Serializer.Deserialize(fromGivenType, typeof(Shape)).ShouldBeOfType<Circle>();

        // Serialize<object> means "whatever it is"
        var generic = this.Serializer.Serialize<object>(person);
        generic.ShouldBe(fromRuntimeType);
    }


    [Fact]
    public void Buffer_writer_and_sequence_overloads()
    {
        var person = SamplePerson();
        var buffer = new ArrayBufferWriter<byte>();
        this.Serializer.Serialize(buffer, person);

        var bytes = buffer.WrittenMemory;
        var half = bytes.Length / 2;
        var first = new Segment(bytes[..half]);
        var last = first.Append(bytes[half..]);
        var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        sequence.IsSingleSegment.ShouldBeFalse();

        this.Serializer.Deserialize<Person>(sequence).ShouldBeEquivalentTo(person);
    }


    [Fact]
    public async Task Stream_overloads()
    {
        var person = SamplePerson();
        using var stream = new MemoryStream();
        await this.Serializer.SerializeAsync(stream, person);

        stream.Position = 0;
        (await this.Serializer.DeserializeAsync<Person>(stream)).ShouldBeEquivalentTo(person);

        // through a stream that isn't a MemoryStream
        stream.Position = 0;
        using var buffered = new BufferedStream(stream);
        (await this.Serializer.DeserializeAsync<Person>(buffered))!.Name.ShouldBe("Allan");
    }


    [Fact]
    public virtual async Task Async_enumerable_reads_a_top_level_array()
    {
        var people = new List<Person> { SamplePerson(), SamplePerson() with { Name = "Second" } };
        using var stream = new MemoryStream(this.Serializer.Serialize(people));

        var names = new List<string>();
        await foreach (var person in this.Serializer.DeserializeAsyncEnumerable<Person>(stream))
            names.Add(person!.Name);

        names.ShouldBe(["Allan", "Second"]);
    }


    [Fact]
    public void Unregistered_type_throws()
    {
        var ex = Should.Throw<CodecNotRegisteredException>(() => this.Serializer.Serialize(new Unregistered()));
        ex.Message.ShouldContain(nameof(Unregistered));
        ex.Message.ShouldContain("ShinySerializable");
    }


    [Fact]
    public void Malformed_data_throws_a_format_exception()
    {
        var bytes = this.Serializer.Serialize(SamplePerson());
        Should.Throw<Exception>(() => this.Serializer.Deserialize<Person>(bytes.AsMemory(0, bytes.Length / 2)))
            .ShouldBeAssignableTo<FormatException>();
        Should.Throw<Exception>(() => this.Serializer.Deserialize<Person>(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }))
            .ShouldBeAssignableTo<FormatException>();
    }


    [Fact]
    public void Trailing_bytes_throw()
    {
        var bytes = this.Serializer.Serialize(SamplePerson()).Concat(new byte[] { 0x00 }).ToArray();
        Should.Throw<SerializationFormatException>(() => this.Serializer.Deserialize<Person>(bytes));
    }


    sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => this.Memory = memory;

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = this.RunningIndex + this.Memory.Length };
            this.Next = next;
            return next;
        }
    }
}


public class CborRoundTripTests : RoundTripTests
{
    protected override IBinarySerializer Serializer => Cbor.Default;
    protected override string Name => "cbor";
}


public class MsgPackRoundTripTests : RoundTripTests
{
    protected override IBinarySerializer Serializer => MsgPack.Default;
    protected override string Name => "msgpack";
}


public class BsonRoundTripTests : RoundTripTests
{
    protected override IBinarySerializer Serializer => Bson.Default;
    protected override string Name => "bson";
    protected override bool TopLevelValuesAllowed => false;


    // BSON has no top-level array: a stream of documents one after another is what it reads instead
    public override async Task Async_enumerable_reads_a_top_level_array()
    {
        using var stream = new MemoryStream();
        stream.Write(Bson.Default.Serialize(new PersonSummary { Name = "one" }));
        stream.Write(Bson.Default.Serialize(new PersonSummary { Name = "two" }));
        stream.Position = 0;

        var names = new List<string>();
        await foreach (var summary in Bson.Default.DeserializeAsyncEnumerable<PersonSummary>(stream))
            names.Add(summary!.Name);

        names.ShouldBe(["one", "two"]);
    }


    [Fact]
    public void Top_level_values_that_are_not_documents_throw()
    {
        Should.Throw<NotSupportedException>(() => Bson.Default.Serialize(42));
        Should.Throw<NotSupportedException>(() => Bson.Default.Serialize(new List<Person>()));
        Should.Throw<NotSupportedException>(() => Bson.Default.Serialize<Person?>(null));
    }


    [Fact]
    public void Dictionaries_can_be_top_level_documents()
    {
        var value = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" };
        Bson.Default.Deserialize<Dictionary<string, string>>(Bson.Default.Serialize(value)).ShouldBe(value, ignoreOrder: true);
    }


    [Fact]
    public void Unsigned_64_bit_past_long_overflows()
    {
        Should.Throw<OverflowException>(() => Bson.Default.Serialize(new Everything { ULong = ulong.MaxValue }));
    }
}
