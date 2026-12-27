---
name: shiny-serialization
description: Generate and configure Shiny.Extensions.Serialization for .NET - IStringSerializer/IBinarySerializer, a centralized AOT-safe JSON serializer with source-generated context registration and collection wrappers, and zero-reflection source-generated CBOR, MessagePack and BSON serializers via [ShinySerializable]
auto_invoke: true
triggers:
  - IStringSerializer
  - IBinarySerializer
  - ShinySerializable
  - Shiny.Cbor
  - Shiny.MsgPack
  - Shiny.Bson
  - AddCborSerialization
  - AddMessagePackSerialization
  - AddBsonSerialization
  - CBOR
  - MessagePack
  - BSON
  - Shiny.Json
  - AddJsonSerialization
  - AddJsonContext
  - ConfigureJsonSerializer
  - ShinyJsonContext
  - ShinyJsonInclude
  - Shiny.Extensions.Serialization
---

# Shiny Serialization Skill

You are an expert in Shiny.Extensions.Serialization, a .NET library providing two serializer contracts (`IStringSerializer` and `IBinarySerializer`), a centralized AOT-safe JSON serializer with source-generated chaining of `JsonSerializerContext`s and collection wrappers, and source-generated, zero-reflection CBOR, MessagePack and BSON serializers.

## When to Use This Skill

Invoke this skill when the user wants to:
- Replace ad-hoc `JsonSerializer.Serialize/Deserialize` calls with a centralized `IStringSerializer`
- Serialize to a compact binary format (CBOR, MessagePack, BSON) without reflection, for AOT/trimmed apps, wire protocols, caches or MongoDB-shaped documents
- Inject a serializer by format (`[FromKeyedServices("cbor")] IBinarySerializer`) or choose which format is the default `IBinarySerializer`
- Make multiple library-owned `JsonSerializerContext`s compose without manual `services.AddJsonContext(...)` calls
- Add AOT-safe `List<T>`, `T[]`, or `IEnumerable<T>` support for a type whose element-level `JsonTypeInfo` is already source-generated (the "inline `[JsonConverter]` works, but `List<T>` throws" case)
- Provide a static serializer accessor that's usable before DI exists (e.g. mobile cold-start through `Shiny.Stores`)

## Library Overview

**Documentation**: https://shinylib.net/serialization/
**Repository**: https://github.com/shinyorg/extensions
**Packages**: `Shiny.Extensions.Serialization` (contracts, JSON, generators), `Shiny.Extensions.Serialization.Cbor`, `Shiny.Extensions.Serialization.MessagePack`, `Shiny.Extensions.Serialization.Bson`

## The two contracts

There is no combined `ISerializer` (it was removed in v7, with no shim). Use:

| Interface | Shape | Implemented by |
|---|---|---|
| `IStringSerializer` | `ContentType`; `string Serialize<T>(T)`, `Serialize(object?)`, `Serialize(object?, Type)`; `T Deserialize<T>(string)`, `object? Deserialize(string, Type)` | JSON (`Shiny.Json.Default`) |
| `IBinarySerializer` | `ContentType`; `byte[] Serialize<T>(T)`, `Serialize(object?)`, `Serialize(object?, Type)`, `Serialize<T>(IBufferWriter<byte>, T)`; `T Deserialize<T>(ReadOnlyMemory<byte>)`, `Deserialize<T>(ReadOnlySequence<byte>)`, `object? Deserialize(ReadOnlyMemory<byte>, Type)`; `SerializeAsync`, `DeserializeAsync`, `DeserializeAsyncEnumerable` over a `Stream` | JSON (UTF-8), CBOR, MessagePack, BSON |

`Serialize(object?)` uses the value's runtime type (`GetType()`, not reflection), and `Serialize<object>(x)` does the same. Codecs are looked up from generated registrations, never discovered by reflection.

`Shiny.Extensions.Serialization` ships a runtime + Roslyn source generator. The runtime owns one shared `JsonSerializerOptions` whose `TypeInfoResolverChain` collects every contributed `JsonSerializerContext` and custom resolver. Primitives and common BCL value types (`string`, `bool`, numerics, `decimal`, `char`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Uri`, `byte[]` and their nullable forms) work out of the box — no context needed. Registered contexts still take precedence (via a built-in source-generated fallback), so storing a plain `string` token in `Stores.Secure` never needs a context. Only your own DTOs/collections need `[JsonSerializable]`. The generator emits `[ModuleInitializer]`s that auto-register user contexts at load time, and AOT-safe collection wrappers for opted-in types.

## Core Pieces

| API | Purpose |
|---|---|
| `Shiny.Json.Default` | The shared `DefaultJsonSerializer` (an `IStringSerializer` and an `IBinarySerializer`). Self-bootstrapping. Returned to DI by `AddJsonSerialization()`. |
| `Shiny.Json.AddContext(JsonSerializerContext, params Type[] declaredTypes)` | Register a context into the shared chain (the declared types say which types it owns). Called by generated module inits, which pass them. |
| `Shiny.Json.AddResolver(IJsonTypeInfoResolver)` | Register any custom resolver into the chain. |
| `Shiny.Json.Configure(Action<JsonSerializerOptions>)` | Mutate options before the serializer is first used. |
| `Shiny.Json.Reset()` / `Shiny.Json.CreateTestScope(...)` | Test isolation — rebuild from the registered set on next access. |
| `services.AddJsonSerialization()` | DI: register `IStringSerializer`, `IBinarySerializer` (unkeyed, unless a format was added with `asDefault: true`, in either order) and keyed `"json"` `IBinarySerializer`, all resolving to `Shiny.Json.Default`. |
| `services.AddStringSerializer(instance)` / `AddStringSerializer<T>()` | DI: replace the unkeyed `IStringSerializer` (e.g. a custom JSON setup). |
| `services.AddBinarySerializer(key, instance, asDefault)` | DI: register a keyed `IBinarySerializer`; `asDefault: true` also makes it the unkeyed one. |
| `services.AddJsonContext(context, params Type[] declaredTypes)` | DI shortcut: `Json.AddContext` + `AddJsonSerialization`. Pass the context's `[JsonSerializable]` types when it declares its own options. |
| `services.ConfigureJsonSerializer(cfg)` | DI shortcut: `Json.Configure` + `AddJsonSerialization`. |
| `[Shiny.ShinyJsonContext]` | On a user-declared `JsonSerializerContext` partial → generator emits a `[ModuleInitializer]` calling `Shiny.Json.AddContext`. |
| `[Shiny.ShinyJsonInclude]` (type-level) | Opt a type into AOT-safe collection wrappers (`List<T>`, `T[]`, `IEnumerable<T>`, `IReadOnlyList<T>`, `IList<T>`, `ICollection<T>`, `IAsyncEnumerable<T>`). |
| `[assembly: Shiny.ShinyJsonInclude(typeof(T))]` | Same opt-in but for foreign types you don't own. |

## Setup

```csharp
// DI (optional — Shiny.Json.Default works without it)
services.AddJsonSerialization();
```

That's it for DI. The generator does the rest by reading `[ShinyJsonContext]`/`[ShinyJsonInclude]` markers in your source.

### Auto-registering a hand-written context

The recommended path. Decorate any normal STJ source-generator context with `[Shiny.ShinyJsonContext]`:

```csharp
using System.Text.Json.Serialization;
using Shiny;

[ShinyJsonContext]
[JsonSerializable(typeof(MyDto))]
[JsonSerializable(typeof(MyOtherDto))]
internal partial class MyAppJsonContext : JsonSerializerContext;
```

The Shiny generator emits (in a hidden file):

```csharp
[ModuleInitializer]
internal static void Init() => global::Shiny.Json.AddContext(MyAppJsonContext.Default);
```

The context registers before `Main` runs, so the static `Shiny.Json.Default` and any DI-resolved `IStringSerializer` both see the types. **You do not need `services.AddJsonContext(MyAppJsonContext.Default)` anywhere.**

### Adding collection support

If an element type has `JsonTypeInfo` (from some context — auto-registered, hand-written + `AddJsonContext`, or anything else in the chain) but `List<T>`/`T[]` throw "no metadata" under AOT, mark the element type:

```csharp
[ShinyJsonInclude]
public partial class MyDto
{
    public string Name { get; set; } = "";
}
```

Or, for a foreign type you don't own:

```csharp
[assembly: Shiny.ShinyJsonInclude(typeof(SomeExternal.Vendor.Payload))]
```

The generator emits an `IJsonTypeInfoResolver` providing `JsonTypeInfo<List<MyDto>>`, `JsonTypeInfo<MyDto[]>`, `JsonTypeInfo<IEnumerable<MyDto>>`, `JsonTypeInfo<IReadOnlyList<MyDto>>`, `JsonTypeInfo<IList<MyDto>>`, `JsonTypeInfo<ICollection<MyDto>>`, and `JsonTypeInfo<IAsyncEnumerable<MyDto>>`. Each one lazy-resolves the element `JsonTypeInfo<MyDto>` from the chain at runtime — composes with any context that supplies it.

## Composing with Inline `JsonConverter<T>`

This is the original mediator pain point. A type carrying `[JsonConverter(typeof(MyConverter))]` serializes fine in isolation, but `List<MyType>` throws under AOT because STJ has no `JsonTypeInfo<List<MyType>>`. Fix:

```csharp
[ShinyJsonInclude]
[JsonConverter(typeof(BoxedIntConverter))]
public partial class BoxedInt { public int Value { get; set; } }
```

Now `BoxedInt` is serialized through the inline converter (bare number, not an object) AND `List<BoxedInt>`, `BoxedInt[]`, etc. go through the generator-emitted collection wrappers. The wrappers lazy-fetch the element `JsonTypeInfo` which carries the inline converter — composition works.

## DI Patterns

```csharp
// Inject IStringSerializer anywhere
public class MyService(IStringSerializer serializer)
{
    public string Save(MyDto d) => serializer.Serialize(d);
    public MyDto Load(string j) => serializer.Deserialize<MyDto>(j);
}

// Mutate options before first use
services.ConfigureJsonSerializer(opts => opts.WriteIndented = false);

// Hand-add a context (for cases where you can't or won't decorate it with [ShinyJsonContext])
services.AddJsonContext(ThirdPartyJsonContext.Default);
```

## Static Patterns

```csharp
// Anywhere — no DI needed
var json = Shiny.Json.Default.Serialize(new MyDto { Name = "x" });
var back = Shiny.Json.Default.Deserialize<MyDto>(json);

// Late additions (before first Serialize call)
Shiny.Json.Configure(o => o.WriteIndented = false);
Shiny.Json.AddContext(SomeOtherContext.Default);
```

## Diagnostics

| ID | Severity | Meaning |
|---|---|---|
| `SJSON002` | Error | `[ShinyJsonInclude]` applied to an unbound generic — use a closed constructed type. |
| `SJSON003` | Warning | `[ShinyJsonInclude]` was applied to type `T`, but no `[JsonSerializable(typeof(T))]` is declared on any `JsonSerializerContext` in this compilation. Generated collection wrappers will return `null` at runtime and serialization will throw — add the `[JsonSerializable]` to a registered context (or accept the warning if the element comes from a different assembly). |

## Binary Serializers (CBOR, MessagePack, BSON)

Install the format packages you need, then mark root types with `[Shiny.ShinySerializable]`. The attribute is generated into your assembly (internal) **only when a format package is referenced**. Without one, `[ShinySerializable]` doesn't compile (CS0246 plus `SBIN000`, which names the packages to add), so a missing package can never silently generate nothing. Its doc comment lists the formats that are present. One attribute covers every format: the generator emits codecs for each format package the project references, plus a `[ModuleInitializer]` per format that registers them before `Main`.

```csharp
using System.Text.Json.Serialization;
using Shiny;

[ShinySerializable]
public record Order(Guid Id, DateTimeOffset Placed, List<Line> Lines)
{
    public Payment? Payment { get; init; }
    public Dictionary<int, string> Tags { get; init; } = new();
}

public record Line(string Sku, int Quantity, decimal Price);   // reached through Order, no attribute needed

[JsonDerivedType(typeof(Card), "card")]
[JsonDerivedType(typeof(Cash), "cash")]
public abstract class Payment { }

// a type you don't own, or one closed generic
[assembly: ShinySerializable(typeof(Vendor.Payload))]
[assembly: ShinySerializable(typeof(Page<Order>))]
```

What the generator includes automatically: every member type reached from a root, each `[JsonDerivedType]` subtype, and `List<T>`, `IList<T>`, `ICollection<T>`, `IEnumerable<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>` and `T[]` of every root (so `Serialize(List<Order>)` works at the top level).

Usage:

```csharp
byte[] bytes = Shiny.Cbor.Default.Serialize(order);
var back = Shiny.MsgPack.Default.Deserialize<Order>(bytes);
var doc = Shiny.Bson.Default.Serialize(order);

// DI: each format is keyed; JSON stays the unkeyed default unless asDefault is passed
services.AddJsonSerialization();
services.AddCborSerialization();                         // keyed "cbor" (Shiny.Cbor.Key)
services.AddMessagePackSerialization(asDefault: true);   // keyed "msgpack", and the unkeyed IBinarySerializer
services.AddBsonSerialization();                         // keyed "bson"

public class Sync([FromKeyedServices(MsgPack.Key)] IBinarySerializer wire, IStringSerializer json) { }
```

JSON is the unkeyed `IBinarySerializer` whether it is registered before or after other formats; only `asDefault: true` takes that place from it. Without JSON, the first binary format added is the unkeyed one.

### What the codecs honor

System.Text.Json attributes, so one model serves JSON and the binary formats:

- `[JsonPropertyName]`, `[JsonPropertyOrder]`, `[JsonIgnore]` (with `Condition`: `Always`, `WhenWritingNull`, `WhenWritingDefault`), `[JsonInclude]` (fields, non-public properties, and private/internal getters and setters - reached through generated `[UnsafeAccessor]`s, no reflection)
- `[JsonConstructor]`. Without one: `new T()` when there's a public parameterless constructor (and always for structs), otherwise the single public constructor. Parameters bind to members by name (case-insensitive), and missing values use the parameter's default
- `required` members are set in an object initializer, and data without one throws `SerializationFormatException` (as System.Text.Json does). `init` members are set after construction, only when present, so an absent one keeps its initializer. Records and record structs work
- `[JsonConverter(typeof(JsonStringEnumConverter))]` on an enum writes names, with `[JsonStringEnumMemberName]` renames. Other enums write their underlying number. `[Flags]` works
- `[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]` and `[JsonDerivedType(typeof(T), "name" | 1)]`, with string or integer discriminators. The discriminator may appear anywhere in the incoming map, and a concrete base without a discriminator reads as itself
- `[JsonExtensionData]` members are skipped; other converters (`[JsonConverter]` on a member) are not applied

Built-ins: every primitive, `decimal`, `char`, `string`, `byte[]`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Uri` and their nullable forms. Collections: arrays, `List`, `IList`, `ICollection`, `IEnumerable`, `IReadOnlyList`/`Collection`, `HashSet`/`ISet`/`IReadOnlySet`, `Queue`, `ObservableCollection`, `Collection`, `ReadOnlyCollection`, `Dictionary`, `IDictionary`, `IReadOnlyDictionary`, `SortedDictionary`, `ConcurrentDictionary`, `ReadOnlyDictionary`. Other generic BCL types (`Stack<T>`, immutable collections...) are `SBIN001`. Unknown members on read are skipped.

### Formats

| | CBOR | MessagePack | BSON |
|---|---|---|---|
| Static / key | `Shiny.Cbor` / `"cbor"` | `Shiny.MsgPack` / `"msgpack"` | `Shiny.Bson` / `"bson"` |
| Content type | `application/cbor` | `application/vnd.msgpack` | `application/bson` |
| Objects | text-keyed maps | string-keyed maps | documents |
| Guid | tag 37 (16 bytes) | "D" string | binary subtype 4 |
| DateTime | tag 0 (RFC 3339) | timestamp extension (-1) | UTC datetime (ms) |
| DateTimeOffset | tag 0 with offset | `[local time as timestamp, offset minutes]` (MessagePack-CSharp's layout) | "O" string |
| decimal | tag 4 decimal fraction | string | Decimal128 |
| Top level | anything | anything | a document only (object or `string`-keyed dictionary); anything else throws `NotSupportedException` |
| `DeserializeAsyncEnumerable` | top-level array | top-level array | consecutive documents in the stream |

BSON specifics: `ulong` past `long.MaxValue` throws `OverflowException`. Non-string dictionary keys (integers, `char`, `bool`, `Guid`, enums) become element names. Other key types get `SBIN005`, and no BSON codec is generated for that dictionary. MessagePack follows MessagePack-CSharp's conventions, so payloads interoperate with it. BSON reads documents written by MongoDB.Bson, skipping unknown element types such as ObjectId and regex.

Errors: a type with no generated codec throws `Shiny.Serialization.CodecNotRegisteredException`. Malformed, truncated or trailing data throws `Shiny.Serialization.SerializationFormatException` (a `FormatException`).

### Binary diagnostics

| ID | Severity | Meaning |
|---|---|---|
| `SBIN000` | Error | `[ShinySerializable]` is used but no format package is referenced, so the attribute doesn't exist. Add `Shiny.Extensions.Serialization.Cbor`, `.MessagePack` or `.Bson`. |
| `SBIN001` | Error | A member's type can't be serialized (`object`, a pointer, `dynamic`, a multi-dimensional array, an unsupported BCL generic, or any other BCL type without a codec such as `Int128`, `Half`, `nint`, `BigInteger` or `Version`). Mark it `[JsonIgnore]` or change its type. |
| `SBIN002` | Error | No usable constructor: add a public parameterless constructor or mark one `[JsonConstructor]`. |
| `SBIN003` | Error | An open generic was registered. Register a closed type: `[assembly: ShinySerializable(typeof(Page<Order>))]`. |
| `SBIN004` | Error | The type isn't accessible to generated code (it's private or nested in a private type). |
| `SBIN005` | Warning | A BSON dictionary key type has no string form. |

## Custom Serializers

There is no `AddSerializer`/`UseSerializer` and no `Json.SetDefault` anymore. To plug in your own:

```csharp
services.AddStringSerializer(new MyStringSerializer());             // replaces the unkeyed IStringSerializer
services.AddBinarySerializer("protobuf", new MyProtobufSerializer()); // keyed; asDefault: true to make it the unkeyed one
Shiny.Stores.Serializer = new MyStringSerializer();                 // what Shiny.Stores' static stores use before DI
```

## Tests

```csharp
[Collection("ShinyJson")]
public class MyTests
{
    [Fact]
    public void Foo()
    {
        using var scope = Shiny.Json.CreateTestScope(
            extraResolvers: [ExtraContext.Default],
            extraConfigure: o => o.WriteIndented = false
        );
        // Scope disposes → registry trims back, cached serializer reset.
    }
}
```

Tests touching `Shiny.Json` must share an xUnit collection (`[Collection("ShinyJson")]`) because the registry is process-static.

## Best Practices

1. **`[ShinyJsonContext]` over manual `AddJsonContext`** — module-init registration avoids "I forgot to call `services.AddJsonContext(...)` in this code path" bugs (which is exactly the latent bug we just patched in Shiny Locations GPS).
2. **`[ShinyJsonInclude]` per element type, not per collection** — never use `[assembly: ShinyJsonInclude(typeof(List<Foo>))]`. The generator already emits all the standard collection shapes from the element type.
3. **Pair `[ShinyJsonInclude]` with a `[JsonSerializable(typeof(T))]` in the same assembly** to silence `SJSON003`. If the element is registered in another assembly, suppress or accept the warning.
4. **Don't put `[ShinyJsonContext]` on a context owned by another package** — decorate types in your own code, not someone else's. For 3rd-party contexts you don't own, fall back to `services.AddJsonContext(ThirdPartyContext.Default)`.
5. **A context's own `[JsonSourceGenerationOptions]` are honored for the types it owns.** A registered context that declares a naming policy, string enums, converters or ignore conditions applies them to the types it owns, and collections of them, when they're serialized at the top level. A context owns the types it declares with `[JsonSerializable]`: `[ShinyJsonContext]` passes them automatically, and for a manual registration pass them yourself (`services.AddJsonContext(MyContext.Default, typeof(A), typeof(B))`). Without declarations it owns whatever it has metadata for, but a context that declares the type always wins, whatever the registration order. Primitives and BCL value types (`string`, `DateTime`, `Guid`...) always use the shared options, so one context's converter can't change how a value is stored. A nested type uses the outer type's options. Registering another instance of a context type (`new MyContext(options)`) replaces the earlier one. Contexts that declare nothing share Shiny.Json's options. `Configure` applies on top of both, so it still wins; use it for settings the contexts don't declare, not to repeat them.
6. **`Shiny.Json.Configure` runs before first use only.** Once `Default` has been touched, `JsonSerializerOptions` freezes. `Configure` calls after that mutate the same options instance and may throw on certain properties — call early or wrap in `CreateTestScope`.
7. **Binary: mark roots, not everything.** `[ShinySerializable]` on the types you serialize at the top level is enough. Members, subtypes and the standard collections of a root come along automatically.
8. **Binary: never hand-write codecs or reach for a reflection-based serializer** (MessagePack-CSharp's dynamic resolvers, MongoDB.Bson's class maps). The generated codecs are the AOT-safe path.
