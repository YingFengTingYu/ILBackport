#if WP7
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace System.Text.Json.Serialization.Metadata
{
    public static class JsonMetadataServices
    {
        public static JsonConverter<bool> BooleanConverter { get; } =
            new ValueConverter<bool>(e => e.GetBoolean(), (w, v) => w.WriteBooleanValue(v));
        public static JsonConverter<int> Int32Converter { get; } =
            new ValueConverter<int>(e => e.GetInt32(), (w, v) => w.WriteNumberValue(v));
        public static JsonConverter<uint> UInt32Converter { get; } =
            new ValueConverter<uint>(e => e.GetUInt32(), (w, v) => w.WriteNumberValue(v));
        public static JsonConverter<float> SingleConverter { get; } =
            new ValueConverter<float>(e => e.GetSingle(), (w, v) => w.WriteNumberValue(v));
        public static JsonConverter<string> StringConverter { get; } =
            new ValueConverter<string>(e => e.GetString(), (w, v) => w.WriteStringValue(v));

        public static JsonConverter<T?> GetNullableConverter<T>(JsonSerializerOptions options) where T : struct =>
            new ValueConverter<T?>(e => (T?)options.Resolve(typeof(T)).Read(e),
                (w, v) => options.Resolve(typeof(T)).Write(w, v));

        public static JsonTypeInfo<T> CreateValueInfo<T>(JsonSerializerOptions options, JsonConverter converter)
        {
            if (!converter.CanConvert(typeof(T))) throw new NotSupportedException("Mismatched JSON converter for " + typeof(T));
            return new JsonTypeInfo<T>(options, e => (T)converter.Read(e), (w, v) => converter.Write(w, v));
        }

        public static JsonTypeInfo<T[]> CreateArrayInfo<T>(JsonSerializerOptions options, JsonCollectionInfoValues<T[]> values) =>
            new JsonTypeInfo<T[]>(options, e =>
            {
                var elem = options.Resolve(typeof(T));
                var result = new T[e.GetArrayLength()];
                for (int i = 0; i < result.Length; i++) result[i] = (T)elem.Read(e[i]);
                return result;
            }, values.SerializeHandler ?? ((w, v) => WriteList(w, v, options)));

        public static JsonTypeInfo<C> CreateListInfo<C,T>(JsonSerializerOptions options, JsonCollectionInfoValues<C> values)
            where C : IList<T> =>
            new JsonTypeInfo<C>(options, e =>
            {
                var elem = options.Resolve(typeof(T));
                var result = values.ObjectCreator();
                foreach (var item in e.EnumerateArray()) result.Add((T)elem.Read(item));
                return result;
            }, values.SerializeHandler ?? ((w, v) => WriteList<T>(w, v, options)));

        static void WriteList<T>(Utf8JsonWriter writer, IEnumerable<T> items, JsonSerializerOptions options)
        {
            var elem = options.Resolve(typeof(T));
            writer.WriteStartArray();
            foreach (var item in items) elem.Write(writer, item);
            writer.WriteEndArray();
        }

        public static JsonTypeInfo<C> CreateDictionaryInfo<C,K,V>(JsonSerializerOptions options, JsonCollectionInfoValues<C> values)
            where C : IDictionary<K,V>
        {
            if (!object.Equals(typeof(K), typeof(string))) throw new NotSupportedException("Expected string keys.");
            return new JsonTypeInfo<C>(options, e =>
            {
                var elem = options.Resolve(typeof(V));
                var result = values.ObjectCreator();
                foreach (var pair in e.EnumerateObject()) result[(K)(object)pair.Name] = (V)elem.Read(pair.Value);
                return result;
            }, values.SerializeHandler ?? ((w, v) =>
            {
                var elem = options.Resolve(typeof(V));
                w.WriteStartObject();
                foreach (var pair in v)
                {
                    w.WritePropertyName((string)(object)pair.Key);
                    elem.Write(w, pair.Value);
                }
                w.WriteEndObject();
            }));
        }

        public static JsonPropertyInfo CreatePropertyInfo<T>(JsonSerializerOptions options, JsonPropertyInfoValues<T> value)
        {
            if (value.IsExtensionData || value.NumberHandling.GetValueOrDefault() != JsonNumberHandling.Strict)
                throw new NotSupportedException("Unsupported JSON property options for " + value.PropertyName);
            string key = value.JsonPropertyName ?? options.PropertyNamingPolicy?.ConvertName(value.PropertyName) ?? value.PropertyName;
            var ignore = value.IgnoreCondition ?? options.DefaultIgnoreCondition;
            var prop = new JsonPropertyInfo { Name = value.PropertyName, Key = key, Type = typeof(T), Default = () => default(T) };
            if (ignore == JsonIgnoreCondition.Always || (!value.IsPublic && !value.HasJsonInclude)) return prop;
            if (ignore != JsonIgnoreCondition.WhenReading)
            {
                prop.Read = e => value.Converter != null ? value.Converter.Read(e) : options.Resolve(typeof(T)).Read(e);
                if (value.Setter != null) prop.Set = (obj, argument) => value.Setter(obj, (T)argument);
            }
            if (value.Getter != null && ignore != JsonIgnoreCondition.WhenWriting)
                prop.Write = (writer, obj) =>
                {
                    T result = value.Getter(obj);
                    if (ignore == JsonIgnoreCondition.WhenWritingNull && result is null ||
                        ignore == JsonIgnoreCondition.WhenWritingDefault && EqualityComparer<T>.Default.Equals(result, default)) return;
                    writer.WritePropertyName(key);
                    if (value.Converter != null) value.Converter.Write(writer, result);
                    else options.Resolve(typeof(T)).Write(writer, result);
                };
            return prop;
        }

        // Bind generated constructor and property delegates once. No reflection
        // access to the application's private members is required at run time.
        sealed class Contract<T>
        {
            readonly JsonObjectInfoValues<T> values;
            readonly JsonSerializerOptions options;
            readonly object gate = new object();
            volatile JsonPropertyInfo[] properties;
            Dictionary<string,JsonPropertyInfo> byKey;
            Dictionary<JsonPropertyInfo,int> positions;
            object[] defaults;
            internal JsonTypeInfo<T> TypeInfo;
            internal Contract(JsonSerializerOptions options, JsonObjectInfoValues<T> values)
            {
                this.options = options;
                this.values = values;
            }
            void Bind()
            {
                if (properties != null) return;
                lock (gate)
                {
                    if (properties != null) return;
                    var props = values.PropertyMetadataInitializer?.Invoke(options.Context)
                        ?? throw new NotSupportedException("No property metadata for " + typeof(T));
                    byKey = new Dictionary<string,JsonPropertyInfo>(StringComparer.Ordinal);
                    foreach (var p in props)
                        if (p.Read != null || p.Write != null) byKey.Add(p.Key, p);
                    if (values.ObjectWithParameterizedConstructorCreator != null)
                    {
                        var parameters = values.ConstructorParameterMetadataInitializer();
                        positions = new Dictionary<JsonPropertyInfo,int>();
                        defaults = new object[parameters.Length];
                        foreach (var arg in parameters)
                        {
                            JsonPropertyInfo property = null;
                            foreach (var p in props)
                                if (string.Equals(arg.Name, p.Name, StringComparison.OrdinalIgnoreCase) && object.Equals(p.Type, arg.ParameterType))
                                {
                                    if (property != null) throw new InvalidOperationException("Ambiguous member " + arg.Name);
                                    property = p;
                                }
                            if (property == null) throw new InvalidOperationException("Unknown constructor property " + arg.Name);
                            positions.Add(property, arg.Position);
                            defaults[arg.Position] = arg.HasDefaultValue ? arg.DefaultValue : property.Default();
                        }
                    }
                    properties = props;
                }
            }
            internal T Read(JsonElement element)
            {
                Bind();
                if (element.ValueKind != JsonValueKind.Object) throw new JsonException("Expected object for " + typeof(T));
                var args = defaults == null ? null : (object[])defaults.Clone();
                object result = args == null ? values.ObjectCreator() : null;
                List<KeyValuePair<JsonPropertyInfo,object>> deferred = null;
                foreach (var member in element.EnumerateObject())
                {
                    if (!byKey.TryGetValue(member.Name, out var p))
                    {
                        if (TypeInfo.UnmappedMemberHandling == JsonUnmappedMemberHandling.Disallow)
                            throw new JsonException("Unexpected member " + member.Name);
                        continue;
                    }
                    if (p.Read == null) continue;
                    if (args != null && positions.TryGetValue(p, out int index)) args[index] = p.Read(member.Value);
                    else if (p.Set != null)
                    {
                        var value = p.Read(member.Value);
                        if (args == null) p.Set(result, value);
                        else (deferred ??= new List<KeyValuePair<JsonPropertyInfo,object>>()).Add(new KeyValuePair<JsonPropertyInfo,object>(p, value));
                    }
                }
                if (args != null) result = values.ObjectWithParameterizedConstructorCreator(args);
                if (deferred != null) foreach (var pair in deferred) pair.Key.Set(result, pair.Value);
                return (T)result;
            }
            internal void Write(Utf8JsonWriter writer, T value)
            {
                Bind();
                writer.WriteStartObject();
                foreach (var prop in properties) prop.Write?.Invoke(writer, value);
                writer.WriteEndObject();
            }
        }
        public static JsonTypeInfo<T> CreateObjectInfo<T>(JsonSerializerOptions options, JsonObjectInfoValues<T> values)
        {
            var contract = new Contract<T>(options, values);
            return contract.TypeInfo = new JsonTypeInfo<T>(options, contract.Read, values.SerializeHandler ?? contract.Write);
        }
    }
}
#endif
