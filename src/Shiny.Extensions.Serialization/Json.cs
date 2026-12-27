using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Shiny.Impl;

namespace Shiny;


/// <summary>
/// Static accessor for the shared JSON serializer. Contexts, custom resolvers, and option
/// configurators registered here flow through both the static <see cref="Default"/> accessor and the
/// DI-resolved <see cref="IStringSerializer"/>/<see cref="IBinarySerializer"/> registered by
/// <c>services.AddJsonSerialization()</c>.
///
/// Source-generated module initializers (emitted for assemblies that use
/// <c>[ShinyJsonContext]</c> or <c>[ShinyJsonInclude]</c>) call <see cref="AddContext"/> /
/// <see cref="AddResolver"/> before <c>Main</c>, so the shared chain is populated before
/// any DI runs and before <see cref="Shiny.Stores"/> bootstraps its platform-native stores
/// on mobile.
/// </summary>
public static class Json
{
    static readonly object syncLock = new();
    static readonly List<IJsonTypeInfoResolver> resolvers = new();
    static readonly List<Action<JsonSerializerOptions>> configurators = new();
    static readonly MutableResolverChain liveChain = new();
    static DefaultJsonSerializer? cached;


    /// <summary>
    /// The shared JSON serializer: an <see cref="IStringSerializer"/> and an <see cref="IBinarySerializer"/>.
    /// Built on first access from registered resolvers and configurators.
    /// </summary>
    public static DefaultJsonSerializer Default
    {
        get
        {
            var c = cached;
            if (c is not null)
                return c;

            lock (syncLock)
                return cached ??= Build();
        }
    }


    /// <summary>
    /// Adds a <see cref="JsonSerializerContext"/> to the shared chain. Safe to call from a <c>[ModuleInitializer]</c>,
    /// from DI extensions, or directly. <paramref name="declaredTypes"/> are the types the context declares with
    /// <c>[JsonSerializable]</c> (the <c>[ShinyJsonContext]</c> generator passes them): a context with its own options
    /// then applies them to those types only, rather than to everything it has metadata for. Registering another
    /// instance of an already registered context type (one built with different options) replaces the earlier one.
    /// </summary>
    public static void AddContext(JsonSerializerContext context, params Type[] declaredTypes)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        ContextDeclarations.Declare(context, declaredTypes);
        AddResolver(context);
    }


    /// <summary>
    /// Adds a custom <see cref="IJsonTypeInfoResolver"/> to the shared chain. Used by the
    /// generator-emitted collection wrappers for <c>[ShinyJsonInclude]</c> types and by
    /// any consumer that wants to plug in a hand-rolled resolver alongside source-generated contexts.
    /// </summary>
    public static void AddResolver(IJsonTypeInfoResolver resolver)
    {
        if (resolver is null) throw new ArgumentNullException(nameof(resolver));

        lock (syncLock)
        {
            // The same resolver can be installed from more than one path - a [ModuleInitializer], a DI extension, or a
            // manual call - so repeats are ignored. Another instance of a registered context type is different: it was
            // built with other options on purpose (new MyContext(options) after the module initializer's Default), so it
            // replaces the earlier one. Other resolver types are generated singletons; a second instance is a repeat.
            var index = resolvers.FindIndex(existing => existing.GetType() == resolver.GetType());
            if (index >= 0)
            {
                var existing = resolvers[index];
                if (ReferenceEquals(existing, resolver) || resolver is not JsonSerializerContext)
                    return;

                resolvers[index] = resolver;
                liveChain.Replace(existing, resolver);
                cached?.InvalidateResolution();
                return;
            }

            resolvers.Add(resolver);

            // Feed the live chain rather than the built serializer's options directly. A
            // [ModuleInitializer]-based registration can fire long after Default was first
            // built and used (e.g. AppSupport's storage/cache services are constructed lazily
            // by DI at runtime, and their module initializer only runs then). By that point the
            // options are frozen and TypeInfoResolverChain.Add would throw. The live chain is a
            // single resolver that was added to the options before they froze; it is consulted
            // at resolve-time, so newly registered resolvers still take effect afterwards.
            liveChain.Add(resolver);
            cached?.InvalidateResolution();
        }
    }


    /// <summary>
    /// Registers a callback that mutates <see cref="JsonSerializerOptions"/> before the
    /// serializer is used. Throws on mutating already-frozen options (e.g. after first use).
    /// A registered context's own <c>[JsonSourceGenerationOptions]</c> (naming policy, string enums,
    /// converters) are honored without this; it is for settings the contexts don't declare, and
    /// what it sets wins over them.
    /// </summary>
    public static void Configure(Action<JsonSerializerOptions> configure)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));

        lock (syncLock)
        {
            configurators.Add(configure);
            cached?.Configure(configure);
        }
    }


    /// <summary>
    /// Clears the built serializer. Registered resolvers and configurators are kept and
    /// re-applied on next access. Intended for tests so a fresh, unfrozen
    /// <see cref="JsonSerializerOptions"/> is produced.
    /// </summary>
    public static void Reset()
    {
        lock (syncLock)
            cached = null;
    }


    /// <summary>
    /// Adds extra resolvers/configurators for the scope and returns an <see cref="IDisposable"/>
    /// that removes them and <see cref="Reset"/>s the cached serializer on dispose.
    /// Tests using this helper must not run in parallel against each other — apply
    /// <c>[Collection("ShinyJson")]</c> to every test class that depends on the shared chain.
    /// </summary>
    public static IDisposable CreateTestScope(
        IEnumerable<IJsonTypeInfoResolver>? extraResolvers = null,
        Action<JsonSerializerOptions>? extraConfigure = null
    )
    {
        int resolverSnapshot, configSnapshot;
        lock (syncLock)
        {
            resolverSnapshot = resolvers.Count;
            configSnapshot = configurators.Count;

            if (extraResolvers is not null)
                foreach (var r in extraResolvers)
                    resolvers.Add(r);

            if (extraConfigure is not null)
                configurators.Add(extraConfigure);

            cached = null;
        }

        return new TrimOnDispose(resolverSnapshot, configSnapshot);
    }


    static DefaultJsonSerializer Build()
    {
        var s = new DefaultJsonSerializer();
        foreach (var cfg in configurators)
            s.Configure(cfg);

        // Sync the live chain to the currently registered resolvers, then add it ahead of the built-in
        // primitives in the options' resolver chain. From here on, resolvers added via AddResolver
        // flow through the live chain without ever mutating these (soon-to-be-frozen) options.
        liveChain.Reset(resolvers);
        s.AddResolver(liveChain);
        return s;
    }


    /// <summary>
    /// A single <see cref="IJsonTypeInfoResolver"/> added to the built options' chain that delegates
    /// to a mutable, lock-free-readable snapshot of resolvers. Lets resolvers be registered after the
    /// options have been frozen (first use) without mutating the frozen chain.
    /// </summary>
    sealed class MutableResolverChain : IJsonTypeInfoResolver, IResolverSet
    {
        volatile IJsonTypeInfoResolver[] snapshot = Array.Empty<IJsonTypeInfoResolver>();

        public IReadOnlyList<IJsonTypeInfoResolver> Resolvers => this.snapshot;

        public void Reset(IEnumerable<IJsonTypeInfoResolver> items)
            => this.snapshot = items.ToArray();

        public void Replace(IJsonTypeInfoResolver existing, IJsonTypeInfoResolver replacement)
        {
            var next = (IJsonTypeInfoResolver[])this.snapshot.Clone();
            var index = Array.IndexOf(next, existing);
            if (index >= 0)
            {
                next[index] = replacement;
                this.snapshot = next;
            }
        }

        public void Add(IJsonTypeInfoResolver resolver)
        {
            var current = this.snapshot;
            var next = new IJsonTypeInfoResolver[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[current.Length] = resolver;
            this.snapshot = next;
        }

        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            foreach (var resolver in this.snapshot)
            {
                var info = resolver.GetTypeInfo(type, options);
                if (info is not null)
                    return info;
            }
            return null;
        }
    }


    sealed class TrimOnDispose : IDisposable
    {
        readonly int resolverSnapshot;
        readonly int configSnapshot;
        int disposed;

        public TrimOnDispose(int resolverSnapshot, int configSnapshot)
        {
            this.resolverSnapshot = resolverSnapshot;
            this.configSnapshot = configSnapshot;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            lock (syncLock)
            {
                if (resolvers.Count > resolverSnapshot)
                    resolvers.RemoveRange(resolverSnapshot, resolvers.Count - resolverSnapshot);
                if (configurators.Count > configSnapshot)
                    configurators.RemoveRange(configSnapshot, configurators.Count - configSnapshot);
                cached = null;
            }
        }
    }
}
