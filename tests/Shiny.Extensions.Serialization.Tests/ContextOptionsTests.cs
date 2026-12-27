using System.Text.Json;
using System.Text.Json.Serialization;
using Shiny.Impl;

namespace Shiny.Extensions.Serialization.Tests;


public enum WireState { Todo, InProgress }


public class WireItem
{
    public string DisplayName { get; set; } = "";
    public WireState State { get; set; }
    public Dictionary<string, int> Counts { get; set; } = new();
}


public class WirePage
{
    public List<WireItem> Items { get; set; } = new();
    public ForeignType? Foreign { get; set; }
}


// Declares how its JSON is shaped - registered on its own, not through [ShinyJsonContext],
// so it doesn't leak into the shared Json.Default the other tests use
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(WireItem))]
[JsonSerializable(typeof(WirePage))]
[JsonSerializable(typeof(WireItem[]))]
public partial class CamelWireJsonContext : JsonSerializerContext;


public class PlainItem
{
    public string PlainValue { get; set; } = "";
}


// No options: its types keep the shared options
[JsonSerializable(typeof(PlainItem))]
public partial class PlainJsonContext : JsonSerializerContext;


public class ContextOptionsTests
{
    static DefaultJsonSerializer Create()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(CamelWireJsonContext.Default);
        serializer.AddContext(PlainJsonContext.Default);
        return serializer;
    }


    [Fact(DisplayName = "Json - a context's naming policy and string enums are honored")]
    public void ContextNamingPolicy_IsHonored()
    {
        var json = Create().Serialize(new WireItem { DisplayName = "a", State = WireState.InProgress });

        json.ShouldContain("\"displayName\":\"a\"");
        json.ShouldContain("\"state\":\"InProgress\"");
        json.Contains("\"DisplayName\"", StringComparison.Ordinal).ShouldBeFalse();
    }


    [Fact(DisplayName = "Json - output matches serializing through the context directly")]
    public void Output_MatchesContext()
    {
        var item = new WireItem { DisplayName = "a", State = WireState.Todo, Counts = { ["x"] = 1 } };
        var direct = JsonSerializer.Serialize(item, CamelWireJsonContext.Default.WireItem);

        Create().Serialize(item).ShouldBe(direct);
    }


    [Fact(DisplayName = "Json - nested types and arrays of a context's type follow that context")]
    public void NestedAndCollections_FollowContext()
    {
        var serializer = Create();
        var page = new WirePage
        {
            Items = { new WireItem { DisplayName = "n" } },
            Foreign = new ForeignType { Foreign = "f", Number = 2 }
        };

        var json = serializer.Serialize(page);
        json.ShouldContain("\"items\":[{\"displayName\":\"n\"");
        json.ShouldContain("\"foreign\":{\"foreign\":\"f\"");

        serializer.Serialize(new[] { new WireItem { DisplayName = "z" } }).ShouldContain("\"displayName\":\"z\"");
    }


    [Fact(DisplayName = "Json - a context without options keeps the shared options")]
    public void PlainContext_Unchanged()
    {
        Create().Serialize(new PlainItem { PlainValue = "p" }).ShouldBe("{\"PlainValue\":\"p\"}");
    }


    [Fact(DisplayName = "Json - reading a context's type stays case-insensitive")]
    public void Reading_IsCaseInsensitive()
    {
        var back = Create().Deserialize<WireItem>("{\"DisplayName\":\"p\",\"state\":\"InProgress\"}");

        back.DisplayName.ShouldBe("p");
        back.State.ShouldBe(WireState.InProgress);
    }


    [Fact(DisplayName = "Json - Configure still wins over a context's options")]
    public void Configure_WinsOverContext()
    {
        var serializer = Create();
        serializer.Configure(o => o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        serializer.Serialize(new WireItem { DisplayName = "s" }).ShouldContain("\"display_name\":\"s\"");
        serializer.Serialize(new PlainItem { PlainValue = "p" }).ShouldContain("\"plain_value\":\"p\"");
    }


    [Fact(DisplayName = "Json - GetTypeInfo(Type) gives the same options a typed call uses")]
    public void GetTypeInfo_UsesContextOptions()
    {
        var info = Create().GetTypeInfo(typeof(WireItem));
        JsonSerializer.Serialize(new WireItem { DisplayName = "t" }, info).ShouldContain("\"displayName\"");
    }
}


[Collection("ShinyJson")]
public class SharedContextOptionsTests
{
    [Fact(DisplayName = "Json - Json.Default honors a registered context's naming policy")]
    public void SharedJson_HonorsContext()
    {
        using var scope = Json.CreateTestScope([CamelWireJsonContext.Default]);

        Json.Default.Serialize(new WireItem { DisplayName = "d", State = WireState.InProgress })
            .ShouldBe("{\"displayName\":\"d\",\"state\":\"InProgress\",\"counts\":{}}");

        // and the shared types the other tests rely on are untouched
        Json.Default.Serialize(new AutoType { Title = "x" }).ShouldContain("\"Title\":\"x\"");
    }
}


// ---------- ownership: declared types, primitives, and which context wins ----------

public class Shared
{
    public string SharedName { get; set; } = "";
}


public class Outer
{
    public Shared Inner { get; set; } = new();
    public DateTime At { get; set; }
}


public sealed class EpochDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => DateTime.UnixEpoch.AddSeconds(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        => writer.WriteNumberValue((long)(value - DateTime.UnixEpoch).TotalSeconds);
}


// camelCase and epoch dates - and, through Outer, metadata for Shared, DateTime and string too
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, Converters = new[] { typeof(EpochDateTimeConverter) })]
[JsonSerializable(typeof(Outer))]
public partial class EpochOuterJsonContext : JsonSerializerContext;


[JsonSerializable(typeof(Shared))]
public partial class PlainSharedJsonContext : JsonSerializerContext;


public class OwnershipTests
{
    static readonly DateTime When = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);


    [Fact(DisplayName = "Json - a context's converters never take over primitives it merely references")]
    public void Primitives_AreNotOwnedByAContext()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(EpochOuterJsonContext.Default);

        // the context's own type gets its converter and naming policy...
        serializer.Serialize(new Outer { At = When }).ShouldContain("\"at\":1767323045");

        // ...but a DateTime or string stored on its own is untouched (what Shiny.Stores writes)
        serializer.Serialize(When).ShouldBe("\"2026-01-02T03:04:05Z\"");
        serializer.Deserialize<DateTime>("\"2026-01-02T03:04:05Z\"").ShouldBe(When);
        serializer.Serialize("text").ShouldBe("\"text\"");
        serializer.Serialize<DateTime?>(When).ShouldBe("\"2026-01-02T03:04:05Z\"");
    }


    [Fact(DisplayName = "Json - a type belongs to the context that declares it, not one that references it")]
    public void DeclaredContext_OwnsItsType()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(EpochOuterJsonContext.Default, typeof(Outer));     // registered first, references Shared
        serializer.AddContext(PlainSharedJsonContext.Default, typeof(Shared));

        serializer.Serialize(new Shared { SharedName = "s" }).ShouldBe("{\"SharedName\":\"s\"}");
        serializer.Serialize(new Outer()).ShouldContain("\"inner\":");
    }


    [Fact(DisplayName = "Json - a declaring context wins over an earlier one registered without declarations")]
    public void Declarations_BeatRegistrationOrder()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(EpochOuterJsonContext.Default);                    // no declarations, registered first
        serializer.AddContext(PlainSharedJsonContext.Default, typeof(Shared));

        serializer.Serialize(new Shared { SharedName = "s" }).ShouldBe("{\"SharedName\":\"s\"}");
    }


    [Fact(DisplayName = "Json - [ShinyJsonContext] registers the types each context declares")]
    public void Generator_PassesDeclaredTypes()
    {
        // GeneratedCamelJsonContext references GeneratedShared, which plain AppJsonContext declares; both register
        // through the same module initializer, so only the declarations make the outcome deterministic
        Json.Default.Serialize(new GeneratedShared { Name = "g" }).ShouldBe("{\"Name\":\"g\"}");
        Json.Default.Serialize(new GeneratedOuter { Inner = new() { Name = "g" } }).ShouldBe("{\"inner\":{\"name\":\"g\"}}");
    }


    [Fact(DisplayName = "Json - a collection a context can't build falls back to the descriptive error")]
    public void UnbuildableCollection_ThrowsInvalidOperation()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(CamelWireJsonContext.Default);

        var ex = Should.Throw<InvalidOperationException>(() => serializer.Serialize(new HashSet<WireItem>()));
        ex.Message.ShouldContain("No JsonTypeInfo registered");
    }


    [Fact(DisplayName = "Json - resolution is cached, and a context added later is still seen")]
    public void Cache_IsInvalidatedByNewContexts()
    {
        var serializer = new DefaultJsonSerializer();
        serializer.AddContext(PlainJsonContext.Default);
        Should.Throw<InvalidOperationException>(() => serializer.Serialize(new Shared()));

        serializer.AddContext(PlainSharedJsonContext.Default, typeof(Shared));
        serializer.Serialize(new Shared { SharedName = "late" }).ShouldContain("late");
        serializer.GetTypeInfo(typeof(Shared)).ShouldBeSameAs(serializer.GetTypeInfo(typeof(Shared)));
    }
}


[Collection("ShinyJson")]
public class ContextReplacementTests
{
    [Fact(DisplayName = "Json - another instance of a registered context type replaces it")]
    public void SecondInstance_ReplacesTheFirst()
    {
        using var scope = Json.CreateTestScope();
        Json.AddContext(PlainJsonContext.Default);
        Json.Default.Serialize(new PlainItem { PlainValue = "v" }).ShouldBe("{\"PlainValue\":\"v\"}");

        Json.AddContext(new PlainJsonContext(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }));
        Json.Default.Serialize(new PlainItem { PlainValue = "v" }).ShouldBe("{\"plain_value\":\"v\"}");

        // the very same instance again is just a repeat
        Json.AddContext(PlainJsonContext.Default);
        Json.AddContext(PlainJsonContext.Default);
    }
}
