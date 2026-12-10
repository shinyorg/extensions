using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Shiny.Impl;


/// <summary>
/// The default <see cref="ISerializer"/>: System.Text.Json over registered, source-generated metadata.
/// </summary>
/// <remarks>
/// A registered <see cref="JsonSerializerContext"/> that declares its own options
/// (<c>[JsonSourceGenerationOptions(PropertyNamingPolicy = ...)]</c>, string enums, converters, ignore conditions)
/// keeps them: its types, and collections of them, serialize exactly as they would through the context directly.
/// Contexts that declare nothing share <see cref="Options"/>. Callbacks given to <see cref="Configure"/> apply to
/// both, so an explicit configuration still wins.
/// </remarks>
public class DefaultJsonSerializer : ISerializer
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
    /// Registers a <see cref="JsonSerializerContext"/> so its types can be
    /// serialized/deserialized in an AOT-compatible way.
    /// </summary>
    public void AddContext(JsonSerializerContext context)
        => this.AddResolver(context);


    /// <summary>
    /// Applies <paramref name="configure"/> to <see cref="Options"/> and to the options of every context that declares
    /// its own. Throws when the options are already in use (frozen).
    /// </summary>
    public void Configure(Action<JsonSerializerOptions> configure)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));

        lock (this.configurators)
            this.configurators.Add(configure);

        configure(this.Options);
        foreach (var options in this.contextOptions.Values)
            configure(options);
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
    }


    public T Deserialize<T>(string value)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return (T)JsonSerializer.Deserialize(value, typeInfo)!;
    }


    public string Serialize<T>(T value)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return JsonSerializer.Serialize(value, typeInfo);
    }


    // ---------- UTF-8 byte overloads (native STJ paths) ----------

    public byte[] SerializeToUtf8Bytes<T>(T value)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
    }


    public T Deserialize<T>(ReadOnlySpan<byte> utf8Json)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return (T)JsonSerializer.Deserialize(utf8Json, typeInfo)!;
    }


    // ---------- Stream overloads (native STJ paths) ----------

    public Task SerializeAsync<T>(Stream stream, T value, CancellationToken cancellationToken = default)
    {
        var typeInfo = this.GetRequiredTypeInfo(typeof(T));
        return JsonSerializer.SerializeAsync(stream, value, typeInfo, cancellationToken);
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


    readonly ConcurrentDictionary<Type, JsonTypeInfo> builtIns = new();
    readonly ConcurrentDictionary<Type, JsonTypeInfo> contextTypeInfos = new();
    readonly ConcurrentDictionary<JsonSerializerContext, JsonSerializerOptions> contextOptions = new();
    readonly List<Action<JsonSerializerOptions>> configurators = new();

    JsonTypeInfo GetRequiredTypeInfo(Type type)
    {
        if (this.builtIns.TryGetValue(type, out var builtIn))
            return builtIn;

        if (this.contextTypeInfos.TryGetValue(type, out var fromContext))
            return fromContext;

        var ownOptions = this.FindContextOptions(type);
        if (ownOptions is not null)
            return this.contextTypeInfos.GetOrAdd(type, ownOptions.GetTypeInfo(type));

        JsonTypeInfo? typeInfo = null;
        try
        {
            typeInfo = this.Options.GetTypeInfo(type);
        }
        catch (InvalidOperationException) { }
        catch (NotSupportedException) { }

        // The built-in context is already on the chain; this only catches a configurator that replaced
        // Options.TypeInfoResolver outright, so primitives still work without the app registering anything.
        if (typeInfo == null)
        {
            typeInfo = ((IJsonTypeInfoResolver)BuiltInJsonContext.Default).GetTypeInfo(type, this.Options);
            if (typeInfo != null)
                typeInfo = this.builtIns.GetOrAdd(type, typeInfo);
        }

        if (typeInfo == null)
            throw new InvalidOperationException(
                $"No JsonTypeInfo registered for type '{type.FullName}'. " +
                $"Register a JsonSerializerContext containing this type via services.AddJsonContext(...), " +
                $"add [ShinyJsonInclude] to opt in collection support, or call Shiny.Json.AddContext/AddResolver."
            );

        return typeInfo;
    }


    // ---------- contexts that declare their own options ----------

    // The context that owns a type decides how it is written. A collection the context does not declare itself
    // (List<T> from a [ShinyJsonInclude] wrapper, say) follows the context that owns its element, so a list of
    // camel-cased items is camel-cased too.
    JsonSerializerOptions? FindContextOptions(Type type)
    {
        var owner = this.FindOwningContext(type);
        if (owner is null)
        {
            var element = ElementTypeOf(type);
            if (element is not null)
                owner = this.FindOwningContext(element);
        }

        if (owner is null || !DeclaresOwnOptions(owner))
            return null;

        return this.contextOptions.GetOrAdd(owner, this.CreateContextOptions);
    }


    JsonSerializerContext? FindOwningContext(Type type)
    {
        foreach (var resolver in this.Resolvers())
        {
            if (resolver is JsonSerializerContext context && context.GetTypeInfo(type) is not null)
                return context;
        }
        return null;
    }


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

        lock (this.configurators)
        {
            foreach (var configure in this.configurators)
                configure(options);
        }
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


/// <summary>A resolver made of other resolvers, which <see cref="DefaultJsonSerializer"/> looks through to find contexts.</summary>
internal interface IResolverSet
{
    IReadOnlyList<IJsonTypeInfoResolver> Resolvers { get; }
}
