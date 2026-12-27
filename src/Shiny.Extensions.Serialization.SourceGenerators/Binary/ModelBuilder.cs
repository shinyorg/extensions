using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Shiny.Extensions.Serialization.SourceGenerators.Binary;


/// <summary>
/// Walks every type reachable from the <c>[ShinySerializable]</c> roots (members, elements, keys, derived types) and
/// decides how each is written. Everything is read from symbols at compile time, so the runtime never reflects.
/// </summary>
sealed class ModelBuilder
{
    static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    const string JsonNamespace = "System.Text.Json.Serialization.";

    // Element collections and how a List<T> read from the data becomes each one
    static readonly Dictionary<string, string> SequenceFactories = new()
    {
        ["System.Collections.Generic.List<T>"] = "static l => l",
        ["System.Collections.Generic.IList<T>"] = "static l => l",
        ["System.Collections.Generic.ICollection<T>"] = "static l => l",
        ["System.Collections.Generic.IEnumerable<T>"] = "static l => l",
        ["System.Collections.Generic.IReadOnlyList<T>"] = "static l => l",
        ["System.Collections.Generic.IReadOnlyCollection<T>"] = "static l => l",
        ["System.Collections.Generic.HashSet<T>"] = "static l => new global::System.Collections.Generic.HashSet<{0}>(l)",
        ["System.Collections.Generic.ISet<T>"] = "static l => new global::System.Collections.Generic.HashSet<{0}>(l)",
        ["System.Collections.Generic.IReadOnlySet<T>"] = "static l => new global::System.Collections.Generic.HashSet<{0}>(l)",
        ["System.Collections.Generic.Queue<T>"] = "static l => new global::System.Collections.Generic.Queue<{0}>(l)",
        ["System.Collections.ObjectModel.Collection<T>"] = "static l => new global::System.Collections.ObjectModel.Collection<{0}>(l)",
        ["System.Collections.ObjectModel.ObservableCollection<T>"] = "static l => new global::System.Collections.ObjectModel.ObservableCollection<{0}>(l)",
        ["System.Collections.ObjectModel.ReadOnlyCollection<T>"] = "static l => l.AsReadOnly()"
    };

    static readonly Dictionary<string, string> DictionaryFactories = new()
    {
        ["System.Collections.Generic.Dictionary<TKey, TValue>"] = "static d => d",
        ["System.Collections.Generic.IDictionary<TKey, TValue>"] = "static d => d",
        ["System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"] = "static d => d",
        ["System.Collections.Generic.SortedDictionary<TKey, TValue>"] = "static d => new global::System.Collections.Generic.SortedDictionary<{0}, {1}>(d)",
        ["System.Collections.Concurrent.ConcurrentDictionary<TKey, TValue>"] = "static d => new global::System.Collections.Concurrent.ConcurrentDictionary<{0}, {1}>(d)",
        ["System.Collections.ObjectModel.ReadOnlyDictionary<TKey, TValue>"] = "static d => new global::System.Collections.ObjectModel.ReadOnlyDictionary<{0}, {1}>(d)"
    };

    // Registered by each format's runtime itself
    static readonly HashSet<string> BuiltInNames = new()
    {
        "System.Guid", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.Uri"
    };

    // The collections a root also gets, so Serialize(List<Person>) works with only Person marked
    static readonly string[] RootCollections =
    {
        "System.Collections.Generic.List`1",
        "System.Collections.Generic.IList`1",
        "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IEnumerable`1",
        "System.Collections.Generic.IReadOnlyList`1",
        "System.Collections.Generic.IReadOnlyCollection`1"
    };

    readonly Compilation compilation;
    readonly Dictionary<string, TypeModel> byName = new(StringComparer.Ordinal);
    readonly HashSet<string> codecNames = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> codecByType = new(StringComparer.Ordinal);
    readonly Queue<(ITypeSymbol Type, Location? Location, string Owner)> pending = new();

    public ModelBuilder(Compilation compilation) => this.compilation = compilation;

    /// <summary>Every type that needs a codec, in the order found.</summary>
    public List<TypeModel> Types { get; } = new();

    public List<ModelDiagnostic> Diagnostics { get; } = new();


    public void AddRoot(ITypeSymbol type, Location? location)
    {
        if (type is INamedTypeSymbol named && (named.IsUnboundGenericType || named.TypeArguments.Any(t => t is ITypeParameterSymbol)))
        {
            this.Diagnostics.Add(new ModelDiagnostic(BinaryDiagnostics.OpenGeneric, location, named.Name));
            return;
        }

        this.pending.Enqueue((type, location, type.Name));
        foreach (var definition in RootCollections.Select(this.compilation.GetTypeByMetadataName).Where(d => d is not null))
            this.pending.Enqueue((definition!.Construct(type), location, type.Name));

        this.pending.Enqueue((this.compilation.CreateArrayTypeSymbol(type), location, type.Name));
    }


    public void Run()
    {
        while (this.pending.Count > 0)
        {
            var (type, location, owner) = this.pending.Dequeue();
            this.Visit(type, location, owner);
        }
    }


    static string NameOf(ITypeSymbol type)
        => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(TypeFormat);


    void Visit(ITypeSymbol type, Location? location, string owner)
    {
        var name = NameOf(type);
        if (this.byName.ContainsKey(name))
            return;

        var model = this.Classify(type, name, location, owner);
        this.byName[name] = model ?? new TypeModel(name, TypeShape.BuiltIn);
        if (model is not null && model.Shape != TypeShape.BuiltIn)
            this.Types.Add(model);
    }


    void Unsupported(ITypeSymbol type, Location? location, string owner, string reason)
        => this.Diagnostics.Add(new ModelDiagnostic(BinaryDiagnostics.Unsupported, location, type.ToDisplayString(), owner, reason));


    TypeModel? Classify(ITypeSymbol type, string name, Location? location, string owner)
    {
        if (IsBuiltIn(type))
            return new TypeModel(name, TypeShape.BuiltIn);

        switch (type)
        {
            case ITypeParameterSymbol:
                this.Unsupported(type, location, owner, "it is an unsubstituted type parameter");
                return null;

            case IArrayTypeSymbol array:
                if (array.Rank != 1)
                {
                    this.Unsupported(type, location, owner, "only single-dimensional arrays are supported");
                    return null;
                }
                return this.Sequence(name, array.ElementType, "static l => l.ToArray()", location, owner);

            case IPointerTypeSymbol or IFunctionPointerTypeSymbol or IDynamicTypeSymbol:
                this.Unsupported(type, location, owner, "pointers and dynamic have no serialized form");
                return null;
        }

        if (type is not INamedTypeSymbol named)
        {
            this.Unsupported(type, location, owner, "it is not a named type");
            return null;
        }

        if (type.SpecialType == SpecialType.System_Object)
        {
            this.Unsupported(type, location, owner, "'object' has no shape to generate; use a concrete type, or a base type with [JsonDerivedType]");
            return null;
        }

        if (!this.IsAccessible(named))
        {
            this.Diagnostics.Add(new ModelDiagnostic(BinaryDiagnostics.Inaccessible, location, type.ToDisplayString()));
            return null;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            var inner = named.TypeArguments[0];
            this.pending.Enqueue((inner, location, owner));
            return new TypeModel(name, TypeShape.Nullable) { First = NameOf(inner) };
        }

        if (named.TypeKind == TypeKind.Enum)
            return this.Enum(named, name);

        if (named.IsGenericType)
        {
            var definition = named.OriginalDefinition.ToDisplayString();
            if (SequenceFactories.TryGetValue(definition, out var sequence))
            {
                var element = named.TypeArguments[0];
                return this.Sequence(name, element, string.Format(sequence, NameOf(element)), location, owner);
            }

            if (DictionaryFactories.TryGetValue(definition, out var dictionary))
            {
                var key = named.TypeArguments[0];
                var value = named.TypeArguments[1];
                this.pending.Enqueue((key, location, owner));
                this.pending.Enqueue((value, location, owner));
                return new TypeModel(name, TypeShape.Dictionary)
                {
                    First = NameOf(key),
                    Second = NameOf(value),
                    Factory = string.Format(dictionary, NameOf(key), NameOf(value)),
                    HasStringKey = key.SpecialType == SpecialType.System_String,
                    KeyConversion = KeyConversion(key)
                };
            }

            if (named.IsTupleType || IsBcl(named))
            {
                this.Unsupported(type, location, owner, "this generic BCL type has no binary codec; use an array, a List<T>, a set or a dictionary");
                return null;
            }
        }

        if (named.TypeKind == TypeKind.Delegate)
        {
            this.Unsupported(type, location, owner, "delegates have no serialized form");
            return null;
        }

        // Any other BCL type (Int128, Half, nint, BigInteger, Version, IPAddress...) has no built-in codec, and generating
        // one from its public members would write an empty map and read back zero - so say so instead
        if (IsBcl(named))
        {
            this.Unsupported(type, location, owner, "this BCL type has no binary codec; store it as a supported type (a string, long or byte[]) or mark the member [JsonIgnore]");
            return null;
        }

        return this.Object(named, name, location, owner);
    }


    // BSON element names are strings: how a key of another type becomes one and back, without reflection
    static (string ToName, string FromName)? KeyConversion(ITypeSymbol key)
    {
        const string invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
        var type = key.ToDisplayString(TypeFormat);
        switch (key.SpecialType)
        {
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return ($"static k => k.ToString({invariant})", $"static n => {type}.Parse(n, {invariant})");
            case SpecialType.System_Char:
                return ("static k => k.ToString()", "static n => n[0]");
            case SpecialType.System_Boolean:
                return ("static k => k ? \"true\" : \"false\"", "static n => bool.Parse(n)");
        }

        if (key is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            var raw = underlying.ToDisplayString(TypeFormat);
            return ($"static k => (({raw})k).ToString({invariant})", $"static n => ({type}){raw}.Parse(n, {invariant})");
        }

        if (key.ToDisplayString() == "System.Guid")
            return ("static k => k.ToString(\"D\")", "static n => global::System.Guid.Parse(n)");

        return null;
    }


    TypeModel Sequence(string name, ITypeSymbol element, string factory, Location? location, string owner)
    {
        this.pending.Enqueue((element, location, owner));
        return new TypeModel(name, TypeShape.Sequence) { First = NameOf(element), Factory = factory };
    }


    TypeModel Enum(INamedTypeSymbol type, string name)
    {
        var model = new TypeModel(name, TypeShape.Enum)
        {
            First = type.EnumUnderlyingType!.ToDisplayString(TypeFormat)
        };

        if (HasStringEnumConverter(type))
        {
            model.EnumNames = type.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(f => f.HasConstantValue)
                .Select(f => ($"{name}.{f.Name}", StringArgument(f, JsonNamespace + "JsonStringEnumMemberNameAttribute") ?? f.Name))
                .ToList();
        }
        return model;
    }


    static bool HasStringEnumConverter(INamedTypeSymbol type)
    {
        foreach (var attribute in type.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == JsonNamespace + "JsonConverterAttribute"))
        {
            var converter = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as INamedTypeSymbol : null;
            var converterName = converter?.OriginalDefinition.ToDisplayString() ?? "";
            if (converterName.StartsWith(JsonNamespace + "JsonStringEnumConverter", StringComparison.Ordinal))
                return true;
        }
        return false;
    }


    TypeModel? Object(INamedTypeSymbol type, string name, Location? location, string owner)
    {
        var model = new ObjectModel(name, this.CodecName(name))
        {
            IsValueType = type.IsValueType,
            IsAbstract = type.IsAbstract || type.TypeKind == TypeKind.Interface
        };

        this.Polymorphism(type, model, location);

        if (model.IsAbstract && !model.IsPolymorphic)
        {
            this.Unsupported(type, location, owner, "abstract classes and interfaces need [JsonDerivedType] for each type they can be");
            return null;
        }

        if (!model.IsAbstract)
        {
            this.Members(type, model, location);
            if (!this.Constructor(type, model, location))
                return null;
        }

        var index = 0;
        foreach (var member in model.Members.Concat(model.ConstructorParameters).Distinct())
            member.Index = index++;

        return new TypeModel(name, TypeShape.Object) { Object = model };
    }


    void Polymorphism(INamedTypeSymbol type, ObjectModel model, Location? location)
    {
        foreach (var attribute in type.GetAttributes())
        {
            var attributeName = attribute.AttributeClass?.ToDisplayString();
            if (attributeName == JsonNamespace + "JsonPolymorphicAttribute")
            {
                var key = attribute.NamedArguments.FirstOrDefault(a => a.Key == "TypeDiscriminatorPropertyName").Value.Value as string;
                if (!string.IsNullOrEmpty(key))
                    model.DiscriminatorKey = key!;
            }
            else if (attributeName == JsonNamespace + "JsonDerivedTypeAttribute" && attribute.ConstructorArguments.Length > 0)
            {
                var derived = attribute.ConstructorArguments[0].Value as INamedTypeSymbol;
                var discriminator = attribute.ConstructorArguments.Length > 1 ? attribute.ConstructorArguments[1].Value : null;
                this.AddDerived(type, model, derived, discriminator, location);
            }
        }

        model.DerivedTypes.Sort((a, b) => b.Depth.CompareTo(a.Depth));
    }


    void AddDerived(INamedTypeSymbol type, ObjectModel model, INamedTypeSymbol? derived, object? discriminator, Location? location)
    {
        // An abstract derived type is only ever one of its own derived types, which it lists itself
        if (derived is null || derived.IsAbstract || derived.TypeKind == TypeKind.Interface)
            return;

        var derivedName = NameOf(derived);
        var literal = discriminator switch
        {
            string text => SymbolDisplay.FormatLiteral(text, true),
            int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null
        };

        var isSelf = SymbolEqualityComparer.Default.Equals(derived, type);
        model.DerivedTypes.Add(new DerivedModel(derivedName, this.CodecName(derivedName), literal, Depth(derived), isSelf)
        {
            DiscriminatorText = discriminator?.ToString(),
            DiscriminatorIsNumber = discriminator is int
        });

        if (!isSelf)
            this.pending.Enqueue((derived, location, type.Name));
    }


    static int Depth(ITypeSymbol type)
    {
        var depth = 0;
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            depth++;

        return depth;
    }


    void Members(INamedTypeSymbol type, ObjectModel model, Location? location)
    {
        // Base members first, as System.Text.Json orders them; a derived declaration replaces the one it hides
        var chain = new List<INamedTypeSymbol>();
        for (var current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
            chain.Insert(0, current);

        var byName = new Dictionary<string, MemberModel>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var symbol in chain.SelectMany(t => t.GetMembers()))
        {
            var member = this.Member(symbol, type, location);
            if (member is not null)
            {
                if (!byName.ContainsKey(member.ClrName))
                    ordered.Add(member.ClrName);

                byName[member.ClrName] = member;
            }
        }

        var wireNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in ordered.Select(n => byName[n]).OrderBy(m => m.Order))
        {
            if (wireNames.Add(member.WireName))
                model.Members.Add(member);
            else
                this.Unsupported(type, location, type.Name, $"more than one member is named '{member.WireName}'");
        }
    }


    MemberModel? Member(ISymbol symbol, INamedTypeSymbol owner, Location? location)
    {
        if (symbol.IsStatic || symbol.IsImplicitlyDeclared)
            return null;

        // System.Text.Json's rules: public members, plus non-public ones marked [JsonInclude]; fields only with [JsonInclude]
        var include = HasAttribute(symbol, JsonNamespace + "JsonIncludeAttribute");
        var isPublic = symbol.DeclaredAccessibility == Accessibility.Public;
        if (!isPublic && !include)
            return null;

        ITypeSymbol type;
        bool canRead, canSet = false, inInitializer = false, isRequired = false;
        string? get = null, set = null;
        (string Name, bool CanSet)? field = null;
        switch (symbol)
        {
            case IPropertySymbol { IsIndexer: false, GetMethod: { } getter } property:
                var getterPublic = isPublic && getter.DeclaredAccessibility == Accessibility.Public;
                if (!getterPublic && !include)
                    return null;

                type = property.Type;
                canRead = true;
                if (!getterPublic)
                    get = getter.Name;

                var setter = property.SetMethod;
                var setterPublic = setter is not null && isPublic && setter.DeclaredAccessibility == Accessibility.Public;
                if (property.IsRequired)
                {
                    inInitializer = true;
                    isRequired = true;
                }
                else if (setter is { IsInitOnly: true } && (setterPublic || include))
                {
                    // init: set after construction, only when the data has it, so the initializer's value survives
                    set = setter.Name;
                }
                else if (setterPublic)
                {
                    canSet = true;
                }
                else if (setter is not null && include)
                {
                    set = setter.Name;
                }
                break;

            case IFieldSymbol { IsConst: false } fieldSymbol when include:
                type = fieldSymbol.Type;
                canRead = true;
                if (fieldSymbol.IsRequired)
                {
                    inInitializer = true;
                    isRequired = true;
                }
                else if (!isPublic)
                {
                    field = (fieldSymbol.Name, !fieldSymbol.IsReadOnly);
                }
                else
                {
                    canSet = !fieldSymbol.IsReadOnly;
                }
                break;

            default:
                return null;
        }

        var ignore = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == JsonNamespace + "JsonIgnoreAttribute");
        var condition = 0;
        if (ignore is not null)
        {
            // JsonIgnoreCondition: Never 0, Always 1, WhenWritingDefault 2, WhenWritingNull 3, WhenWriting 4, WhenReading 5
            var named = ignore.NamedArguments.FirstOrDefault(a => a.Key == "Condition").Value.Value;
            condition = named is int value ? value : 1;
        }
        if (condition == 1 || HasAttribute(symbol, JsonNamespace + "JsonExtensionDataAttribute"))
            return null;

        this.pending.Enqueue((type, location, owner.Name));

        var orderAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == JsonNamespace + "JsonPropertyOrderAttribute");
        return new MemberModel(symbol.Name, StringArgument(symbol, JsonNamespace + "JsonPropertyNameAttribute") ?? symbol.Name, NameOf(type))
        {
            CanRead = canRead && condition != 4,
            CanSet = canSet && condition != 5,
            InInitializer = inInitializer,
            IsRequired = isRequired,
            Accessor = get is null && set is null && field is null
                ? null
                : this.Accessor(symbol, type, get, condition != 5 ? set : null, field is { } f ? (f.Name, f.CanSet && condition != 5) : null),
            IgnoreCondition = condition is 2 or 3 ? condition : 0,
            IsReferenceOrNullable = type.IsReferenceType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T,
            Order = orderAttribute?.ConstructorArguments.FirstOrDefault().Value is int order ? order : 0
        };
    }


    AccessorModel Accessor(ISymbol member, ITypeSymbol type, string? get, string? set, (string, bool)? field)
    {
        var declaring = member.ContainingType;
        var accessor = new AccessorModel
        {
            DeclaringIsValueType = declaring.IsValueType,
            Get = get,
            Set = set,
            Field = field
        };

        var arguments = new List<ITypeSymbol>();
        var parameters = new List<ITypeParameterSymbol>();
        for (var t = declaring; t is not null; t = t.ContainingType)
        {
            arguments.InsertRange(0, t.TypeArguments);
            parameters.InsertRange(0, t.OriginalDefinition.TypeParameters);
        }

        if (arguments.Count == 0)
        {
            accessor.DeclaringType = NameOf(declaring);
            accessor.ValueType = NameOf(type);
            return accessor;
        }

        var definition = member.OriginalDefinition switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => type
        };
        accessor.DeclaringType = declaring.OriginalDefinition.ToDisplayString(TypeFormat);
        accessor.ValueType = NameOf(definition);
        accessor.TypeParameters = "<" + string.Join(", ", parameters.Select(p => p.Name)) + ">";
        accessor.TypeArguments = "<" + string.Join(", ", arguments.Select(NameOf)) + ">";
        return accessor;
    }


    bool Constructor(INamedTypeSymbol type, ObjectModel model, Location? location)
    {
        var constructors = type.InstanceConstructors.Where(c => this.IsCallable(c, type)).ToList();
        var marked = constructors.Where(c => HasAttribute(c, JsonNamespace + "JsonConstructorAttribute")).ToList();

        IMethodSymbol? chosen;
        if (marked.Count == 1)
            chosen = marked[0];
        else if (type.IsValueType || constructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public))
            chosen = null;
        else if (constructors.Count(c => c.DeclaredAccessibility == Accessibility.Public) == 1)
            chosen = constructors.Single(c => c.DeclaredAccessibility == Accessibility.Public);
        else
        {
            this.Diagnostics.Add(new ModelDiagnostic(BinaryDiagnostics.NoConstructor, location, type.ToDisplayString()));
            return false;
        }

        if (chosen is null)
            return true;

        for (var i = 0; i < chosen.Parameters.Length; i++)
        {
            var parameter = chosen.Parameters[i];
            var member = model.Members.FirstOrDefault(m => string.Equals(m.ClrName, parameter.Name, StringComparison.OrdinalIgnoreCase));
            if (member is null)
            {
                member = new MemberModel(parameter.Name, parameter.Name, NameOf(parameter.Type));
                this.pending.Enqueue((parameter.Type, location, type.Name));
            }

            // The constructor sets it; assigning it again after would be wasted at best
            member.ConstructorIndex = i;
            member.CanSet = false;
            if (member.Accessor is not null)
            {
                member.Accessor.Set = null;
                member.Accessor.Field = member.Accessor.Field is { } f ? (f.Name, false) : null;
            }
            member.InInitializer = member.InInitializer && !SetsRequiredMembers(chosen) && IsRequired(type, member.ClrName);
            member.DefaultValue = DefaultLiteral(parameter);
            model.ConstructorParameters.Add(member);
        }
        return true;
    }


    bool IsCallable(IMethodSymbol constructor, INamedTypeSymbol type)
        => !constructor.IsStatic
            && (constructor.DeclaredAccessibility == Accessibility.Public
                || (constructor.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal
                    && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, this.compilation.Assembly)))
            && !(constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type));


    static bool SetsRequiredMembers(IMethodSymbol constructor)
        => HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");


    static bool IsRequired(INamedTypeSymbol type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var symbol = current.GetMembers(name).FirstOrDefault();
            if (symbol is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                return true;
        }
        return false;
    }


    static string? DefaultLiteral(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue)
            return null;

        var type = parameter.Type.ToDisplayString(TypeFormat);
        var value = parameter.ExplicitDefaultValue;
        return value switch
        {
            null => $"default({type})",
            string text => SymbolDisplay.FormatLiteral(text, true),
            char c => SymbolDisplay.FormatLiteral(c, true),
            bool b => b ? "true" : "false",
            double d when double.IsNaN(d) || double.IsInfinity(d) => $"default({type})",
            float f when float.IsNaN(f) || float.IsInfinity(f) => $"default({type})",
            decimal => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}m)",
            float => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}f)",
            double => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}d)",
            ulong => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}UL)",
            long => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}L)",
            uint => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)}U)",
            _ => $"({type})({SymbolDisplay.FormatPrimitive(value, false, false)})"
        };
    }


    bool IsAccessible(INamedTypeSymbol type)
    {
        var isOwn = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, this.compilation.Assembly);
        for (ISymbol? current = type; current is INamedTypeSymbol named; current = named.ContainingType)
        {
            var accessibility = named.DeclaredAccessibility;
            var visible = accessibility == Accessibility.Public
                || (isOwn && accessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal);
            if (!visible)
                return false;
        }
        return type.TypeArguments.OfType<INamedTypeSymbol>().All(this.IsAccessible);
    }


    static bool IsBcl(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal);
    }


    static bool IsBuiltIn(ITypeSymbol type)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
            case SpecialType.System_Char:
            case SpecialType.System_String:
            case SpecialType.System_DateTime:
                return true;
        }

        if (type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte })
            return true;

        if (type is not INamedTypeSymbol named)
            return false;

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return IsBuiltIn(named.TypeArguments[0]);

        return BuiltInNames.Contains(named.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
    }


    static bool HasAttribute(ISymbol symbol, string name)
        => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);


    static string? StringArgument(ISymbol symbol, string attributeName)
    {
        var attribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == attributeName);
        return attribute?.ConstructorArguments.FirstOrDefault().Value as string;
    }


    // One name per type, however many times it's asked for (a base names its derived types before they're visited)
    string CodecName(string typeName)
    {
        if (this.codecByType.TryGetValue(typeName, out var existing))
            return existing;

        var sb = new StringBuilder(typeName.Length);
        var name = typeName.StartsWith("global::", StringComparison.Ordinal) ? typeName.Substring(8) : typeName;
        foreach (var c in name)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');

        var candidate = sb.ToString();
        var unique = candidate;
        var n = 2;
        while (!this.codecNames.Add(unique))
            unique = candidate + "_" + n++;

        this.codecByType[typeName] = unique;
        return unique;
    }
}
