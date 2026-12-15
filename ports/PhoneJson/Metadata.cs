#if WP7
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace System.Text.Json
{
    public sealed class JsonSerializerOptions
    {
        readonly Dictionary<Type, JsonTypeInfo> cache = new Dictionary<Type, JsonTypeInfo>();
        internal JsonSerializerContext Context;
        public JsonIgnoreCondition DefaultIgnoreCondition { get; set; }
        public JsonNamingPolicy PropertyNamingPolicy { get; set; }
        public bool WriteIndented { get; set; }
        public IList<JsonConverter> Converters { get; } = new List<JsonConverter>();
        public JsonSerializerOptions() { }
        public JsonSerializerOptions(JsonSerializerOptions other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            DefaultIgnoreCondition = other.DefaultIgnoreCondition;
            PropertyNamingPolicy = other.PropertyNamingPolicy;
            WriteIndented = other.WriteIndented;
            foreach (var item in other.Converters) Converters.Add(item);
        }
        public bool TryGetTypeInfo(Type type, out JsonTypeInfo info)
        {
            lock (cache)
            {
                if (cache.TryGetValue(type, out info)) return true;
                info = (Context as IJsonTypeInfoResolver)?.GetTypeInfo(type, this);
                if (info == null) return false;
                cache.Add(type, info);
                return true;
            }
        }
        public JsonTypeInfo GetTypeInfo(Type type) => Resolve(type);
        internal JsonTypeInfo Resolve(Type type) => TryGetTypeInfo(type, out var info) ? info :
            throw new NotSupportedException("No generated JSON metadata for " + type);
    }

    public abstract class JsonNamingPolicy
    {
        public static JsonNamingPolicy CamelCase { get; } = new Camel();
        public abstract string ConvertName(string name);
        sealed class Camel : JsonNamingPolicy
        {
            public override string ConvertName(string name)
            {
                if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0])) return name;
                var chars = name.ToCharArray();
                for (int i = 0; i < chars.Length; i++)
                {
                    if (i > 0 && !char.IsUpper(chars[i])) break;
                    if (i > 0 && i + 1 < chars.Length && !char.IsUpper(chars[i + 1]) && chars[i + 1] != ' ') break;
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }
                return new string(chars);
            }
        }
    }
}

namespace System.Text.Json.Serialization
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class JsonSerializableAttribute : Attribute
    {
        public JsonSerializableAttribute(Type type) { Type = type; }
        public Type Type { get; }
        public string TypeInfoPropertyName { get; set; }
        public JsonSourceGenerationMode GenerationMode { get; set; }
    }
    public enum JsonKnownNamingPolicy { Unspecified, CamelCase }
    [Flags] public enum JsonSourceGenerationMode { Default, Metadata, Serialization }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class JsonSourceGenerationOptionsAttribute : Attribute
    {
        public JsonIgnoreCondition DefaultIgnoreCondition { get; set; }
        public JsonKnownNamingPolicy PropertyNamingPolicy { get; set; }
        public JsonSourceGenerationMode GenerationMode { get; set; }
        public bool UseStringEnumConverter { get; set; }
        public bool WriteIndented { get; set; }
    }
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class JsonPropertyNameAttribute : Attribute
    {
        public JsonPropertyNameAttribute(string name) { Name = name; }
        public string Name { get; }
    }
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public sealed class JsonIgnoreAttribute : Attribute
    {
        public JsonIgnoreCondition Condition { get; set; } = JsonIgnoreCondition.Always;
    }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface)]
    public sealed class JsonUnmappedMemberHandlingAttribute : Attribute
    {
        public JsonUnmappedMemberHandlingAttribute(JsonUnmappedMemberHandling unmappedMemberHandling)
        {
            UnmappedMemberHandling = unmappedMemberHandling;
        }
        public JsonUnmappedMemberHandling UnmappedMemberHandling { get; }
    }
    public enum JsonIgnoreCondition { Never, Always, WhenWritingDefault, WhenWritingNull, WhenWriting, WhenReading }
    [Flags] public enum JsonNumberHandling { Strict = 0, AllowReadingFromString = 1, WriteAsString = 2, AllowNamedFloatingPointLiterals = 4 }
    public enum JsonUnmappedMemberHandling { Skip, Disallow }

    public abstract class JsonSerializerContext
    {
        protected abstract JsonSerializerOptions GeneratedSerializerOptions { get; }
        public JsonSerializerOptions Options { get; }
        protected JsonSerializerContext(JsonSerializerOptions options)
        {
            Options = options ?? new JsonSerializerOptions(GeneratedSerializerOptions ?? new JsonSerializerOptions());
            if (Options.Context != null) throw new InvalidOperationException("Options already bound.");
            Options.Context = this;
        }
        public abstract JsonTypeInfo GetTypeInfo(Type type);
    }

    public abstract class JsonConverter
    {
        public abstract bool CanConvert(Type type);
        internal abstract object Read(JsonElement value);
        internal abstract void Write(Utf8JsonWriter writer, object value);
    }
    public abstract class JsonConverter<T> : JsonConverter
    {
        public override bool CanConvert(Type type) => object.Equals(type, typeof(T));
    }
    public abstract class JsonConverterFactory : JsonConverter
    {
        public abstract JsonConverter CreateConverter(Type type, JsonSerializerOptions options);
        internal override object Read(JsonElement value) => throw new InvalidOperationException("Unbound converter factory");
        internal override void Write(Utf8JsonWriter writer, object value) => throw new InvalidOperationException("Unbound converter factory");
    }
    public sealed class JsonStringEnumConverter<T> : JsonConverterFactory where T : struct
    {
        public override bool CanConvert(Type type) => object.Equals(type, typeof(T)) && type.IsEnum;
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
        {
            if (!CanConvert(type)) throw new NotSupportedException("Expected an enum");
            return new ValueConverter<T>(e => e.ValueKind == JsonValueKind.String
                ? (T)Enum.Parse(type, e.GetString(), true) : (T)Enum.ToObject(type, e.GetInt32()),
                (w, v) => { if (Enum.IsDefined(type, v)) w.WriteStringValue(v.ToString());
                    else w.WriteNumberValue(Convert.ToInt32(v)); });
        }
    }
    internal sealed class ValueConverter<T>(Func<JsonElement, T> read, Action<Utf8JsonWriter, T> write) : JsonConverter<T>
    {
        internal override object Read(JsonElement value) => read(value);
        internal override void Write(Utf8JsonWriter writer, object value) => write(writer, (T)value);
    }
}

namespace System.Text.Json.Serialization.Metadata
{
    public interface IJsonTypeInfoResolver
    {
        JsonTypeInfo GetTypeInfo(Type type, JsonSerializerOptions options);
    }

    public abstract class JsonTypeInfo
    {
        public JsonSerializerOptions Options { get; }
        public IJsonTypeInfoResolver OriginatingResolver { get; set; }
        public JsonNumberHandling? NumberHandling { get; set; }
        public JsonUnmappedMemberHandling? UnmappedMemberHandling { get; set; }
        internal JsonTypeInfo(JsonSerializerOptions options) { Options = options; }
        internal void Validate()
        {
            if (NumberHandling.GetValueOrDefault() != JsonNumberHandling.Strict)
                throw new NotSupportedException("Only strict JSON numbers are supported.");
        }
        internal abstract object Read(JsonElement value);
        internal abstract void Write(Utf8JsonWriter writer, object value);
    }

    public sealed class JsonTypeInfo<T> : JsonTypeInfo
    {
        readonly Func<JsonElement,T> read;
        readonly Action<Utf8JsonWriter,T> write;
        internal JsonTypeInfo(JsonSerializerOptions options, Func<JsonElement,T> read, Action<Utf8JsonWriter,T> write)
            : base(options) { this.read = read; this.write = write; }
        internal override object Read(JsonElement element)
        {
            Validate();
            if (element.ValueKind != JsonValueKind.Null) return read(element);
            if (default(T) is not null) throw new JsonException("Unexpected null for " + typeof(T));
            return null;
        }
        internal override void Write(Utf8JsonWriter writer, object value)
        {
            Validate();
            if (value == null) writer.WriteNullValue();
            else write(writer, (T)value);
        }
    }

    public sealed class JsonCollectionInfoValues<T>
    {
        Func<T> objectCreator;
        public Func<T> ObjectCreator { get => objectCreator; init => objectCreator = value; }
        Action<Utf8JsonWriter,T> serializeHandler;
        public Action<Utf8JsonWriter,T> SerializeHandler { get => serializeHandler; init => serializeHandler = value; }
    }
    public sealed class JsonObjectInfoValues<T>
    {
        Func<T> objectCreator;
        public Func<T> ObjectCreator { get => objectCreator; init => objectCreator = value; }
        Func<object[],T> objectWithParameterizedConstructorCreator;
        public Func<object[],T> ObjectWithParameterizedConstructorCreator { get => objectWithParameterizedConstructorCreator; init => objectWithParameterizedConstructorCreator = value; }
        Func<JsonSerializerContext,JsonPropertyInfo[]> propertyMetadataInitializer;
        public Func<JsonSerializerContext,JsonPropertyInfo[]> PropertyMetadataInitializer { get => propertyMetadataInitializer; init => propertyMetadataInitializer = value; }
        Func<ICustomAttributeProvider> constructorAttributeProviderFactory;
        public Func<ICustomAttributeProvider> ConstructorAttributeProviderFactory { get => constructorAttributeProviderFactory; init => constructorAttributeProviderFactory = value; }
        Func<JsonParameterInfoValues[]> constructorParameterMetadataInitializer;
        public Func<JsonParameterInfoValues[]> ConstructorParameterMetadataInitializer { get => constructorParameterMetadataInitializer; init => constructorParameterMetadataInitializer = value; }
        Action<Utf8JsonWriter,T> serializeHandler;
        public Action<Utf8JsonWriter,T> SerializeHandler { get => serializeHandler; init => serializeHandler = value; }
    }
    public sealed class JsonParameterInfoValues
    {
        string name;
        public string Name { get => name; init => name = value; }
        Type parameterType;
        public Type ParameterType { get => parameterType; init => parameterType = value; }
        int position;
        public int Position { get => position; init => position = value; }
        bool hasDefaultValue;
        public bool HasDefaultValue { get => hasDefaultValue; init => hasDefaultValue = value; }
        object defaultValue;
        public object DefaultValue { get => defaultValue; init => defaultValue = value; }
        bool isNullable;
        public bool IsNullable { get => isNullable; init => isNullable = value; }
        bool isMemberInitializer;
        public bool IsMemberInitializer { get => isMemberInitializer; init => isMemberInitializer = value; }
    }
    public sealed class JsonPropertyInfoValues<T>
    {
        Type declaringType;
        public Type DeclaringType { get => declaringType; init => declaringType = value; }
        Func<ICustomAttributeProvider> attributeProviderFactory;
        public Func<ICustomAttributeProvider> AttributeProviderFactory { get => attributeProviderFactory; init => attributeProviderFactory = value; }
        string jsonPropertyName;
        public string JsonPropertyName { get => jsonPropertyName; init => jsonPropertyName = value; }
        string propertyName;
        public string PropertyName { get => propertyName; init => propertyName = value; }
        Func<object,T> getter;
        public Func<object,T> Getter { get => getter; init => getter = value; }
        Action<object,T> setter;
        public Action<object,T> Setter { get => setter; init => setter = value; }
        bool isPublic;
        public bool IsPublic { get => isPublic; init => isPublic = value; }
        bool isProperty;
        public bool IsProperty { get => isProperty; init => isProperty = value; }
        bool isVirtual;
        public bool IsVirtual { get => isVirtual; init => isVirtual = value; }
        bool hasJsonInclude;
        public bool HasJsonInclude { get => hasJsonInclude; init => hasJsonInclude = value; }
        bool isExtensionData;
        public bool IsExtensionData { get => isExtensionData; init => isExtensionData = value; }
        JsonConverter<T> converter;
        public JsonConverter<T> Converter { get => converter; init => converter = value; }
        JsonIgnoreCondition? ignoreCondition;
        public JsonIgnoreCondition? IgnoreCondition { get => ignoreCondition; init => ignoreCondition = value; }
        JsonNumberHandling? numberHandling;
        public JsonNumberHandling? NumberHandling { get => numberHandling; init => numberHandling = value; }
    }

    public sealed class JsonPropertyInfo
    {
        public bool IsGetNullable { get; set; }
        public bool IsSetNullable { get; set; }
        internal string Key, Name;
        internal Type Type;
        internal Func<JsonElement,object> Read;
        internal Action<object,object> Set;
        internal Action<Utf8JsonWriter,object> Write;
        internal Func<object> Default;
    }
}
#endif
