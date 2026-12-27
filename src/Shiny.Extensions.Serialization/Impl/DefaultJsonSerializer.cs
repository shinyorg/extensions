using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Shiny.Impl;


/// <summary>
/// The JSON serializer: System.Text.Json over registered, source-generated metadata. It is both an
/// <see cref="IStringSerializer"/> (JSON text) and an <see cref="IBinarySerializer"/> (UTF-8 JSON).
/// </summary>
/// <remarks>
/// A registered <see cref="JsonSerializerContext"/> that declares its own options
/// (<c>[JsonSourceGenerationOptions(PropertyNamingPolicy = ...)]</c>, string enums, converters, ignore conditions)
/// keeps them for the types it owns, and collections of them, when they are serialized at the top level. A context
/// owns the types it declares with <c>[JsonSerializable]</c> (passed by the <c>[ShinyJsonContext]</c> generator, or to
/// <see cref="AddContext"/>). A context registered without them owns any type it has metadata for, except primitives.
/// Primitives and BCL value types always use the shared <see cref="Options"/>, so one context's converters can't
/// change how a <c>DateTime</c> or <c>string</c> is stored. Contexts that declare nothing share <see cref="Options"/>.
/// Callbacks given to <see cref="Configure"/> apply to both, so an explicit configuration still wins. A type nested
/// inside another uses the options of the outermost type being serialized.
/// </remarks>
public class DefaultJsonSerializer : IStringSerializer, IBinarySerializer
{
    /// <summary>
    /// The underlying <see cref="JsonSerializerOptions"/>. Production code should configure
    /// AOT-safe sources via <see cref="AddContext"/> (or <c>services.AddJsonContext(...)</c>).
    /// </summary>
    public JsonSerializerOptions Options { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };


    public DefaultJsonSerializer()
    {
        // The built-in context stays last on the options' own chain. Registered contexts still win, and a
        // nullable primitive works: Guid?'s generated converter looks up Guid through these options, so
        // resolving Guid? from the built-in context directly is not enough on its own.
        this.Options.TypeInfoResolverChain.Add(BuiltInJsonContext.Default);
    }


    /// <summary>
    /// Registers a <see cref="JsonSerializerContext"/> so its types can be serialized in an AOT-compatible way.
    /// <paramref name="declaredTypes"/> are the types it declares with <c>[JsonSerializable]</c>: when given, a context
    /// that declares its own options applies them to those types (and collections of them) only.
    /// </summary>
    public void AddContext(JsonSerializerContext context, params Type[] declaredTypes)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        ContextDeclarations.Declare(context, declaredTypes);
        this.AddResolver(context);
    }


    /// <summary>
    /// Applies <paramref name="configure"/> to <see cref="Options"/> and to the options of every context that declares
    /// its own. Throws when the options are already in use (frozen).
    /// </summary>
    public void Configure(Action<JsonSerializerOptions> configure)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));

        // applied to everything first, recorded only once that worked, and under the same lock that creates context
        // options - so a context's options get each configuration exactly once, and a failed one never sticks
        lock (this.configurators)
        {
            configure(this.Options);
            foreach (var options in this.contextOptions.Values)
                configure(options);

            this.configurators.Add(configure);
        }
        this.InvalidateResolution();
    }


    /// <summary>
    /// The <see cref="JsonTypeInfo"/> this serializer uses for <paramref name="type"/> - for callers that serialize by
    /// <see cref="Type"/> at runtime and want the same options a typed call would get.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing registered can serialize <paramref name="type"/>.</exception>
    public JsonTypeInfo GetTypeInfo(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return this.GetRequiredTypeInfo(type);
    }


    /// <summary>Adds a resolver ahead of the built-in primitives, so it takes precedence over them.</summary>
    internal void AddResolver(IJsonTypeInfoResolver resolver)
    {
        var chain = this.Options.TypeInfoResolverChain;
        var builtIn = chain.IndexOf(BuiltInJsonContext.Default);
        chain.Insert(builtIn < 0 ? chain.Count : builtIn, resolver);
        this.InvalidateResolution();
    }


    /// <summary>Forgets every resolved type, after the registered resolvers change.</summary>
    internal void InvalidateResolution() => this.resolved.Clear();


    public string ContentType => "application/json";


    // ---------- IStringSerializer ----------

    public T Deserialize<T>(string value)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return (T)JsonSerializer.Deserialize(value, typeInfo)!;
    }


    public object? Deserialize(string value, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return JsonSerializer.Deserialize(value, this.GetRequiredTypeInfo(type));
    }


    public string Serialize<T>(T value)
    {
        if (typeof(T) == typeof(object))
            return this.Serialize((object?)value);

        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return JsonSerializer.Serialize(value, typeInfo);
    }


    public string Serialize(object? value)
        => value is null ? "null" : JsonSerializer.Serialize(value, this.GetRequiredTypeInfo(value.GetType()));


    public string Serialize(object? value, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return JsonSerializer.Serialize(value, this.GetRequiredTypeInfo(type));
    }


    // ---------- IBinarySerializer (UTF-8 JSON) ----------
    // Implemented explicitly: Serialize<T>(T) returning byte[] differs from the string one only by its return type.

    byte[] IBinarySerializer.Serialize<T>(T value)
    {
        if (typeof(T) == typeof(object))
            return ((IBinarySerializer)this).Serialize((object?)value);

        return JsonSerializer.SerializeToUtf8Bytes(value, this.GetRequiredTypeInfo(typeof(T)));
    }


    byte[] IBinarySerializer.Serialize(object? value)
        => value is null ? "null"u8.ToArray() : JsonSerializer.SerializeToUtf8Bytes(value, this.GetRequiredTypeInfo(value.GetType()));


    byte[] IBinarySerializer.Serialize(object? value, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return JsonSerializer.SerializeToUtf8Bytes(value, this.GetRequiredTypeInfo(type));
    }


    void IBinarySerializer.Serialize<T>(IBufferWriter<byte> writer, T value)
    {
        if (writer is null) throw new ArgumentNullException(nameof(writer));
        var type = typeof(T) == typeof(object) && value is not null ? value.GetType() : typeof(T);

        using var json = new Utf8JsonWriter(writer);
        JsonSerializer.Serialize(json, value, this.GetRequiredTypeInfo(type));
    }


    public T Deserialize<T>(ReadOnlyMemory<byte> data)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return (T)JsonSerializer.Deserialize(data.Span, typeInfo)!;
    }


    public T Deserialize<T>(ReadOnlySequence<byte> data)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        var reader = new Utf8JsonReader(data);
        return (T)JsonSerializer.Deserialize(ref reader, typeInfo)!;
    }


    public object? Deserialize(ReadOnlyMemory<byte> data, Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        return JsonSerializer.Deserialize(data.Span, this.GetRequiredTypeInfo(type));
    }


    public Task SerializeAsync<T>(Stream stream, T value, CancellationToken cancellationToken = default)
    {
        var type = typeof(T) == typeof(object) && value is not null ? value.GetType() : typeof(T);
        return JsonSerializer.SerializeAsync(stream, value, this.GetRequiredTypeInfo(type), cancellationToken);
    }


    public async ValueTask<T?> DeserializeAsync<T>(Stream stream, CancellationToken cancellationToken = default)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        var result = await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false);
        return (T?)result;
    }


    public async IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var typeInfo = (JsonTypeInfo<T>)this.GetRequiredTypeInfo(typeof(T));
        await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable(stream, typeInfo, cancellationToken).ConfigureAwait(false))
            yield return item;
    }


    // Every type's resolved metadata, whichever path found it: one lookup per call once warm.
    // Cleared when resolvers or configuration change.
    readonly ConcurrentDictionary<Type, JsonTypeInfo> resolved = new();
    readonly ConcurrentDictionary<JsonSerializerContext, JsonSerializerOptions> contextOptions = new();
    readonly List<Action<JsonSerializerOptions>> configurators = new();

    JsonTypeInfo GetRequiredTypeInfo(Type type)
    {
        if (this.resolved.TryGetValue(type, out var known))
            return known;

        return this.resolved.GetOrAdd(type, this.Resolve(type));
    }


    JsonTypeInfo Resolve(Type type)
    {
        var ownOptions = this.FindContextOptions(type);
        if (ownOptions is not null)
        {
            // a collection routed here through its element may not be something the context can build; then it falls
            // through to the shared options and, failing those, the descriptive error below
            var own = TryGetTypeInfo(ownOptions, type);
            if (own is not null)
                return own;
        }

        // The built-in context is already on the chain; the fallback only catches a configurator that replaced
        // Options.TypeInfoResolver outright, so primitives still work without the app registering anything.
        var typeInfo = TryGetTypeInfo(this.Options, type)
            ?? ((IJsonTypeInfoResolver)BuiltInJsonContext.Default).GetTypeInfo(type, this.Options);

        return typeInfo ?? throw new InvalidOperationException(
            $"No JsonTypeInfo registered for type '{type.FullName}'. " +
            $"Register a JsonSerializerContext containing this type via services.AddJsonContext(...), " +
            $"add [ShinyJsonInclude] to opt in collection support, or call Shiny.Json.AddContext/AddResolver."
        );
    }


    static JsonTypeInfo? TryGetTypeInfo(JsonSerializerOptions options, Type type)
    {
        try
        {
            return options.GetTypeInfo(type);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }


    // ---------- contexts that declare their own options ----------

    // The context that owns a type decides how it is written. A collection the context does not declare itself
    // (List<T> from a [ShinyJsonInclude] wrapper, say) follows the context that owns its element, so a list of
    // camel-cased items is camel-cased too.
    JsonSerializerOptions? FindContextOptions(Type type)
    {
        // primitives and BCL value types always use the shared options: a context reaches them transitively (every
        // context with a DateTime property has DateTime metadata), and its converters must not change how they're stored
        if (IsBuiltIn(type))
            return null;

        var owner = this.FindOwningContext(type);
        if (owner is null)
        {
            var element = ElementTypeOf(type);
            if (element is not null && !IsBuiltIn(element))
                owner = this.FindOwningContext(element);
        }

        if (owner is null || !DeclaresOwnOptions(owner))
            return null;

        if (this.contextOptions.TryGetValue(owner, out var existing))
            return existing;

        // created and added under the lock Configure takes, so none of its configurations is missed or doubled
        lock (this.configurators)
        {
            if (!this.contextOptions.TryGetValue(owner, out existing))
            {
                existing = this.CreateContextOptions(owner);
                this.contextOptions[owner] = existing;
            }
            return existing;
        }
    }


    // A context that declared its types owns exactly those, wherever it sits in the chain. One registered without them
    // owns what it has metadata for, but only when no context declared the type: metadata also covers everything a
    // context merely references, so declarations decide first and registration order can't.
    JsonSerializerContext? FindOwningContext(Type type)
    {
        JsonSerializerContext? undeclared = null;
        foreach (var context in this.Resolvers().OfType<JsonSerializerContext>())
        {
            var declared = ContextDeclarations.Of(context);
            if (declared is not null)
            {
                if (declared.Contains(type))
                    return context;
            }
            else if (undeclared is null && context.GetTypeInfo(type) is not null)
            {
                undeclared = context;
            }
        }
        return undeclared;
    }


    static bool IsBuiltIn(Type type) => BuiltInJsonContext.Default.GetTypeInfo(type) is not null;


    IEnumerable<IJsonTypeInfoResolver> Resolvers()
    {
        foreach (var resolver in this.Options.TypeInfoResolverChain)
        {
            if (resolver is IResolverSet set)
            {
                foreach (var inner in set.Resolvers)
                    yield return inner;
            }
            else
            {
                yield return resolver;
            }
        }
    }


    // The context's own options, plus everything else registered (so a nested type from another context still
    // resolves), plus the lenient reading and configuration every Shiny.Json caller gets
    JsonSerializerOptions CreateContextOptions(JsonSerializerContext context)
    {
        var options = new JsonSerializerOptions(context.Options)
        {
            PropertyNameCaseInsensitive = true
        };
        options.TypeInfoResolverChain.Clear();
        options.TypeInfoResolverChain.Add(context);
        foreach (var resolver in this.Options.TypeInfoResolverChain)
            options.TypeInfoResolverChain.Add(resolver);

        // called under the configurators lock (FindContextOptions)
        foreach (var configure in this.configurators)
            configure(options);

        return options;
    }


    static readonly JsonSerializerOptions plain = new();

    // Only a context that changes how JSON is shaped gets options of its own; one that declares nothing keeps
    // sharing Options exactly as before
    static bool DeclaresOwnOptions(JsonSerializerContext context)
    {
        if (context is BuiltInJsonContext)
            return false;

        var o = context.Options;
        return o.PropertyNamingPolicy is not null
            || o.DictionaryKeyPolicy is not null
            || o.Converters.Count > 0
            || o.DefaultIgnoreCondition != plain.DefaultIgnoreCondition
            || o.NumberHandling != plain.NumberHandling
            || o.IncludeFields != plain.IncludeFields
            || o.IgnoreReadOnlyProperties != plain.IgnoreReadOnlyProperties
            || o.IgnoreReadOnlyFields != plain.IgnoreReadOnlyFields
            || o.UnmappedMemberHandling != plain.UnmappedMemberHandling
            || o.PreferredObjectCreationHandling != plain.PreferredObjectCreationHandling
            || o.RespectNullableAnnotations != plain.RespectNullableAnnotations
            || o.RespectRequiredConstructorParameters != plain.RespectRequiredConstructorParameters
            || o.AllowTrailingCommas != plain.AllowTrailingCommas
            || o.ReadCommentHandling != plain.ReadCommentHandling
            || o.WriteIndented != plain.WriteIndented;
    }


    static Type? ElementTypeOf(Type type)
    {
        if (type.IsArray)
            return type.GetElementType();

        if (type.IsGenericType)
        {
            var args = type.GetGenericArguments();
            if (args.Length == 1)
                return args[0];
        }
        return null;
    }
}


/// <summary>
/// The types each context type declares with <c>[JsonSerializable]</c>, as the <c>[ShinyJsonContext]</c> generator (or a
/// caller of AddContext) supplies them. Keyed by the context's type: the declarations belong to the class, so every
/// instance of it - <c>Default</c> or one built with other options - shares them.
/// </summary>
internal static class ContextDeclarations
{
    static readonly ConcurrentDictionary<Type, HashSet<Type>> declarations = new();

    public static void Declare(JsonSerializerContext context, Type[]? types)
    {
        if (types is { Length: > 0 })
            declarations[context.GetType()] = new HashSet<Type>(types);
    }

    public static HashSet<Type>? Of(JsonSerializerContext context)
        => declarations.TryGetValue(context.GetType(), out var types) ? types : null;
}


/// <summary>A resolver made of other resolvers, which <see cref="DefaultJsonSerializer"/> looks through to find contexts.</summary>
internal interface IResolverSet
{
    IReadOnlyList<IJsonTypeInfoResolver> Resolvers { get; }
}
