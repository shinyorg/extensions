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
