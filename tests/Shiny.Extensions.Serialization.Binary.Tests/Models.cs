using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

[assembly: ShinySerializable(typeof(Shiny.Extensions.Serialization.Binary.Tests.Page<Shiny.Extensions.Serialization.Binary.Tests.Person>))]
[assembly: ShinySerializable(typeof(Shiny.Extensions.Serialization.Binary.Tests.Vendor.ForeignPayload))]
[assembly: ShinySerializable(typeof(Shiny.Extensions.Serialization.Binary.Tests.Envelope<Shiny.Extensions.Serialization.Binary.Tests.Address>))]

namespace Shiny.Extensions.Serialization.Binary.Tests;


public enum Status { Unknown, Active, Suspended = 10 }

[JsonConverter(typeof(JsonStringEnumConverter<Color>))]
public enum Color : byte
{
    Red,
    [JsonStringEnumMemberName("lime")] Green,
    Blue
}

[Flags]
public enum Permissions : long { None = 0, Read = 1, Write = 2, Admin = 1L << 40 }


[ShinySerializable]
public record Address(string Street, string City, int? Zip = null);


[ShinySerializable]
public record Person(string Name, int Age, DateTimeOffset Born, List<Address> Addresses)
{
    public Status Status { get; set; } = Status.Active;
    public Color Favourite { get; init; }
    public string? Nickname { get; set; }
}


/// <summary>Every built-in type, as settable properties.</summary>
[ShinySerializable]
public class Everything
{
    public bool Bool { get; set; }
    public byte Byte { get; set; }
    public sbyte SByte { get; set; }
    public short Short { get; set; }
    public ushort UShort { get; set; }
    public int Int { get; set; }
    public uint UInt { get; set; }
    public long Long { get; set; }
    public ulong ULong { get; set; }
    public float Float { get; set; }
    public double Double { get; set; }
    public decimal Decimal { get; set; }
    public char Char { get; set; }
    public string? String { get; set; }
    public Guid Guid { get; set; }
    public DateTime DateTime { get; set; }
    public DateTimeOffset DateTimeOffset { get; set; }
    public DateOnly DateOnly { get; set; }
    public TimeOnly TimeOnly { get; set; }
    public TimeSpan TimeSpan { get; set; }
    public Uri? Uri { get; set; }
    public byte[]? Bytes { get; set; }
    public int? NullableInt { get; set; }
    public Guid? NullableGuid { get; set; }
    public Status? NullableStatus { get; set; }
    public Permissions Permissions { get; set; }
}


[ShinySerializable]
public class Collections
{
    public int[] Numbers { get; set; } = [];
    public List<string> Tags { get; set; } = new();
    public IReadOnlyList<Address> Places { get; set; } = [];
    public HashSet<Guid> Ids { get; set; } = new();
    public ObservableCollection<Status> History { get; set; } = new();
    public Dictionary<string, int> Counts { get; set; } = new();
    public IReadOnlyDictionary<string, Address> ByName { get; set; } = new Dictionary<string, Address>();
    public Dictionary<int, string>? ByNumber { get; set; }
    public List<List<int>>? Grid { get; set; }
    public IEnumerable<string>? Lazy { get; set; }
}


[ShinySerializable]
public class Attributed
{
    [JsonPropertyName("n")]
    public string Name { get; set; } = "";

    [JsonIgnore]
    public string Secret { get; set; } = "hidden";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Optional { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Zero { get; set; }

    [JsonPropertyOrder(-1)]
    public int First { get; set; }

    // A computed member: written, never read back
    public string Upper => this.Name.ToUpperInvariant();

    [JsonInclude]
    public int Field;
}


[ShinySerializable]
public class Constructed
{
    [JsonConstructor]
    public Constructed(string id, int retries = 3)
    {
        this.Id = id;
        this.Retries = retries;
    }

    public Constructed() : this("none") { }

    public string Id { get; }
    public int Retries { get; }
    public required string Owner { get; init; }
    public string Label { get; set; } = "default label";
}


[ShinySerializable]
public readonly record struct Point(double X, double Y);


[ShinySerializable]
public struct MutablePoint
{
    public int X { get; set; }
    public int Y { get; set; }
}


[ShinySerializable]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Circle), "circle")]
[JsonDerivedType(typeof(Square), "square")]
[JsonDerivedType(typeof(RoundedSquare), "rounded")]
public abstract class Shape
{
    public string? Label { get; set; }
}

public class Circle : Shape
{
    public double Radius { get; set; }
}

public class Square : Shape
{
    public double Side { get; set; }
}

public class RoundedSquare : Square
{
    public double Corner { get; set; }
}


[ShinySerializable]
[JsonDerivedType(typeof(Animal), 0)]
[JsonDerivedType(typeof(Dog), 1)]
[JsonDerivedType(typeof(Cat), 2)]
public class Animal
{
    public string Name { get; set; } = "";
}

public class Dog : Animal
{
    public bool GoodBoy { get; set; } = true;
}

public class Cat : Animal
{
    public int Lives { get; set; } = 9;
}


[ShinySerializable]
public class Drawing
{
    public List<Shape> Shapes { get; set; } = new();
    public Shape? Background { get; set; }
    public Animal? Pet { get; set; }
}


public class Page<T>
{
    public List<T> Items { get; set; } = new();
    public int Total { get; set; }
    public string? Next { get; set; }
}


[ShinySerializable]
public class Tree
{
    public string Value { get; set; } = "";
    public List<Tree>? Children { get; set; }
}


/// <summary>Fewer members than <see cref="Person"/>: reading a Person as this skips what it doesn't have.</summary>
[ShinySerializable]
public class PersonSummary
{
    public string Name { get; set; } = "";
    public Status Status { get; set; }
}


/// <summary>Never marked: nothing generates a codec for it.</summary>
public class Unregistered
{
    public string Value { get; set; } = "";
}


/// <summary>init members with initializers: absent from the data, they keep them.</summary>
[ShinySerializable]
public class Settings
{
    public int Retries { get; init; } = 3;
    public List<string> Tags { get; init; } = new() { "default" };
    public string Name { get; set; } = "unnamed";
}


/// <summary>[JsonInclude] on non-public members, reached through generated [UnsafeAccessor]s.</summary>
[ShinySerializable]
public class Account
{
    [JsonInclude] public decimal Balance { get; private set; }
    [JsonInclude] internal string Note { get; set; } = "";
    [JsonInclude] public string Secret { private get; set; } = "";
    [JsonInclude] int version;
    [JsonInclude] readonly string stamp = "fixed";

    public string Hidden { get; private set; } = "untouched";   // no [JsonInclude]: neither written nor read

    public Account Deposit(decimal amount) { this.Balance += amount; return this; }
    public Account Bump() { this.version++; return this; }
    public int Version => this.version;
    public string Stamp => this.stamp;
    public string RevealSecret() => this.Secret;
    public Account SetHidden(string value) { this.Hidden = value; return this; }
}


/// <summary>Inherits [JsonInclude] private members, so the accessors target the base type.</summary>
[ShinySerializable]
public class SavingsAccount : Account
{
    public double Rate { get; init; } = 0.01;
}


/// <summary>Generic, so its accessors sit in generic holders called with the type arguments.</summary>
public class Envelope<T>
{
    public T? Body { get; init; }
    public string Kind { get; init; } = "envelope";
    [JsonInclude] private int sequence;

    public Envelope<T> WithSequence(int value) { this.sequence = value; return this; }
    public int Sequence => this.sequence;
}


/// <summary>A struct with init members: accessors take it by ref.</summary>
[ShinySerializable]
public struct Dimensions
{
    public Dimensions() { }
    public int Width { get; init; } = 1;
    public int Height { get; init; } = 1;
    [JsonInclude] private int depth;

    public Dimensions WithDepth(int value) { this.depth = value; return this; }
    public int Depth => this.depth;
}


/// <summary>Writes only what <see cref="Constructed"/> requires.</summary>
[ShinySerializable]
public class OwnerOnly
{
    public string Owner { get; set; } = "";
}
