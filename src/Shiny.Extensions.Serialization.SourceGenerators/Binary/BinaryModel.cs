using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Shiny.Extensions.Serialization.SourceGenerators.Binary;


/// <summary>How one closed type is written: the generator decides it once, every format emits from it.</summary>
enum TypeShape
{
    /// <summary>A primitive or BCL type every format registers itself (int, string, Guid, byte[], int?...).</summary>
    BuiltIn,
    Nullable,
    Enum,
    Sequence,
    Dictionary,
    Object
}


/// <summary>A closed type the generator registers a codec for.</summary>
sealed class TypeModel
{
    public TypeModel(string name, TypeShape shape)
    {
        this.Name = name;
        this.Shape = shape;
    }

    /// <summary>Fully qualified C# name, e.g. <c>global::MyApp.Person</c>.</summary>
    public string Name { get; }
    public TypeShape Shape { get; }

    /// <summary>Nullable: the value type inside. Sequence: the element. Dictionary: the key. Enum: the underlying type.</summary>
    public string? First { get; set; }

    /// <summary>Dictionary: the value type.</summary>
    public string? Second { get; set; }

    /// <summary>Sequence / Dictionary: the lambda turning the List / Dictionary read into the declared type.</summary>
    public string? Factory { get; set; }

    /// <summary>Dictionary: the key is a string (BSON can only write string keys).</summary>
    public bool HasStringKey { get; set; }

    /// <summary>Dictionary: lambdas turning a non-string key into a BSON element name and back; null when it can't be.</summary>
    public (string ToName, string FromName)? KeyConversion { get; set; }

    /// <summary>Enum written by name: each member and its name.</summary>
    public List<(string Member, string Name)>? EnumNames { get; set; }

    public ObjectModel? Object { get; set; }
}


/// <summary>A class, struct or record: how it's built and which members it has.</summary>
sealed class ObjectModel
{
    public ObjectModel(string name, string codecName)
    {
        this.Name = name;
        this.CodecName = codecName;
    }

    public string Name { get; }

    /// <summary>The generated codec's class name, without the format suffix.</summary>
    public string CodecName { get; }

    public bool IsValueType { get; set; }

    /// <summary>Abstract classes and interfaces: only their derived types are ever built.</summary>
    public bool IsAbstract { get; set; }

    /// <summary>The constructor's parameters, in order, each bound to a member (possibly one only the constructor has).</summary>
    public List<MemberModel> ConstructorParameters { get; } = new();

    public List<MemberModel> Members { get; } = new();

    /// <summary>From <c>[JsonPolymorphic(TypeDiscriminatorPropertyName = ...)]</c>; <c>$type</c> by default.</summary>
    public string DiscriminatorKey { get; set; } = "$type";

    /// <summary>From <c>[JsonDerivedType]</c>, most derived first so the first type test that matches is the right one.</summary>
    public List<DerivedModel> DerivedTypes { get; } = new();

    public bool IsPolymorphic => this.DerivedTypes.Count > 0;
}


sealed class DerivedModel
{
    public DerivedModel(string name, string codecName, string? discriminatorLiteral, int depth, bool isSelf)
    {
        this.Name = name;
        this.CodecName = codecName;
        this.DiscriminatorLiteral = discriminatorLiteral;
        this.Depth = depth;
        this.IsSelf = isSelf;
    }

    public string Name { get; }
    public string CodecName { get; }

    /// <summary>The discriminator as a C# literal (<c>"dog"</c> or <c>3</c>); null when none was given.</summary>
    public string? DiscriminatorLiteral { get; }

    /// <summary>The discriminator as data compares: a string, or the integer's digits.</summary>
    public string? DiscriminatorText { get; set; }
    public bool DiscriminatorIsNumber { get; set; }

    /// <summary>How far it derives from the base, so deeper types are tested first.</summary>
    public int Depth { get; }

    /// <summary>The base type listed among its own derived types.</summary>
    public bool IsSelf { get; }
}


/// <summary>One serialized member: a property or field, or a constructor parameter with no member of its own.</summary>
sealed class MemberModel
{
    public MemberModel(string clrName, string wireName, string type)
    {
        this.ClrName = clrName;
        this.WireName = wireName;
        this.Type = type;
    }

    public string ClrName { get; }
    public string WireName { get; }
    public string Type { get; }

    public bool CanRead { get; set; }

    /// <summary>A public setter (not init): assigned after construction, only when the data had it.</summary>
    public bool CanSet { get; set; }

    /// <summary>required: assigned in the object initializer, and missing data is an error.</summary>
    public bool InInitializer { get; set; }

    /// <summary>The member is <c>required</c>: reading data without it throws, as System.Text.Json does.</summary>
    public bool IsRequired { get; set; }

    /// <summary>
    /// How generated code reaches a member it can't name directly - an init accessor after construction, or a
    /// [JsonInclude] non-public getter, setter or field - through [UnsafeAccessor]. Null when it can name it.
    /// </summary>
    public AccessorModel? Accessor { get; set; }

    /// <summary>Set by a constructor parameter.</summary>
    public int ConstructorIndex { get; set; } = -1;

    /// <summary>The parameter's default as a C# expression, when it has one.</summary>
    public string? DefaultValue { get; set; }

    /// <summary>0 never, 2 when writing default, 3 when writing null (<c>JsonIgnoreCondition</c>).</summary>
    public int IgnoreCondition { get; set; }

    public bool IsReferenceOrNullable { get; set; }

    public int Order { get; set; }

    /// <summary>Its position among the object's locals: <c>__v{Index}</c>, <c>__h{Index}</c>.</summary>
    public int Index { get; set; }

    public bool IsRead => this.CanSet || this.InInitializer || this.ConstructorIndex >= 0 || this.Accessor?.Set is not null || this.Accessor?.Field is { CanSet: true };
}


/// <summary>
/// [UnsafeAccessor] stubs for one member, emitted in a nested holder class. Accessors on a generic type must sit in a
/// generic class with matching type parameters, so for one the holder is generic and is called with the type arguments.
/// </summary>
sealed class AccessorModel
{
    /// <summary>The type declaring the member, as the accessor names it (open, with the holder's type parameters).</summary>
    public string DeclaringType { get; set; } = "";

    /// <summary>The member's type in the same terms.</summary>
    public string ValueType { get; set; } = "";

    /// <summary><c>&lt;T, TKey&gt;</c> on the holder, or empty.</summary>
    public string TypeParameters { get; set; } = "";

    /// <summary><c>&lt;global::Ns.Person, int&gt;</c> where the holder is called, or empty.</summary>
    public string TypeArguments { get; set; } = "";

    public bool DeclaringIsValueType { get; set; }

    /// <summary>The getter method (<c>get_X</c>) when it isn't public.</summary>
    public string? Get { get; set; }

    /// <summary>The setter method (<c>set_X</c>): an init accessor, or a [JsonInclude] non-public setter.</summary>
    public string? Set { get; set; }

    /// <summary>A [JsonInclude] non-public field.</summary>
    public (string Name, bool CanSet)? Field { get; set; }
}


/// <summary>A diagnostic found while building the model, reported once.</summary>
sealed class ModelDiagnostic
{
    public ModelDiagnostic(DiagnosticDescriptor descriptor, Location? location, params object[] args)
    {
        this.Descriptor = descriptor;
        this.Location = location;
        this.Args = args;
    }

    public DiagnosticDescriptor Descriptor { get; }
    public Location? Location { get; }
    public object[] Args { get; }

    public Diagnostic ToDiagnostic() => Diagnostic.Create(this.Descriptor, this.Location ?? Microsoft.CodeAnalysis.Location.None, this.Args);
}


static class BinaryDiagnostics
{
    const string Category = "Shiny.Extensions.Serialization";

    public static readonly DiagnosticDescriptor NoFormat = new(
        "SBIN000", "No binary format referenced",
        "[ShinySerializable] needs a binary format package: add Shiny.Extensions.Serialization.Cbor, Shiny.Extensions.Serialization.MessagePack or Shiny.Extensions.Serialization.Bson (the attribute is only generated when one is referenced)",
        Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor Unsupported = new(
        "SBIN001", "Type cannot be serialized",
        "'{0}' (in '{1}') cannot be serialized by the binary formats: {2}",
        Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor NoConstructor = new(
        "SBIN002", "No usable constructor",
        "'{0}' has no usable constructor: add a public parameterless constructor, a single public constructor, or mark one with [JsonConstructor]",
        Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor OpenGeneric = new(
        "SBIN003", "Open generic type",
        "[ShinySerializable] cannot be applied to the open generic '{0}'; register a closed type with [assembly: ShinySerializable(typeof({0}<...>))]",
        Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor Inaccessible = new(
        "SBIN004", "Type is not accessible",
        "'{0}' must be public or internal (and so must the types it's nested in) for a codec to be generated",
        Category, DiagnosticSeverity.Error, true);

    public static readonly DiagnosticDescriptor BsonKey = new(
        "SBIN005", "BSON dictionary keys must be strings",
        "'{0}' has keys of type '{1}'; BSON documents are keyed by strings and '{1}' has no string form here (strings, integers, char, bool, Guid and enums do), so no BSON codec is generated for it",
        Category, DiagnosticSeverity.Warning, true);
}
