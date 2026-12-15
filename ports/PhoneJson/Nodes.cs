#if WP7
using System;
using System.Collections.Generic;
using System.Globalization;

namespace System.Text.Json.Nodes
{
    public struct JsonNodeOptions { public bool PropertyNameCaseInsensitive { get; set; } }

    // Mutable subset for document editing. Preserve parsed numbers verbatim, including
    // large values that cannot make a round trip through a double.
    public abstract class JsonNode
    {
        JsonNode parent;
        internal JsonNode() { }
        internal void Adopt(JsonNode value)
        {
            if (value == null) return;
            if (value.parent != null) throw new InvalidOperationException("Node already has a parent.");
            for (var ancestor = this; ancestor != null; ancestor = ancestor.parent)
                if (ancestor == value) throw new InvalidOperationException("Cyclic JSON.");
            value.parent = this;
        }
        internal void Detach() => parent = null;
        JsonObject Object => this as JsonObject ?? throw new InvalidOperationException("Expected an object.");
        public JsonNode this[string key]
        {
            get => Object.TryGetPropertyValue(key, out var item) ? item : null;
            set => Object.Set(key, value);
        }
        public static implicit operator JsonNode(string value) => JsonValue.Create(value);
        public static implicit operator JsonNode(long value) => JsonValue.Create(value);
        public static implicit operator JsonNode(int value) => JsonValue.Create(value);
        public static implicit operator JsonNode(bool value) => JsonValue.Create(value);
        public static implicit operator JsonNode(double value) => JsonValue.Create(value);

        public static JsonNode Parse(ReadOnlySpan<byte> json, JsonNodeOptions? options = null, JsonDocumentOptions documentOptions = default)
        {
            using var document = JsonDocument.FromBytes(json.ToArray(), documentOptions);
            return Import(document.RootNode, options);
        }
        static JsonNode Import(JsonDocument.Node node, JsonNodeOptions? options)
        {
            switch (node.Kind)
            {
                case JsonValueKind.Null: return null;
                case JsonValueKind.Object:
                    var result = new JsonObject(options);
                    foreach (var child in node.Children)
                    {
                        if (result.TryGetPropertyValue(child.Key, out _)) throw new ArgumentException("Duplicate JSON key.");
                        result.Set(child.Key, Import(child, options));
                    }
                    return result;
                case JsonValueKind.Array:
                    var list = new JsonArray(options);
                    foreach (var child in node.Children) list.Add(Import(child, options));
                    return list;
                case JsonValueKind.True: case JsonValueKind.False: return JsonValue.Create(node.Kind == JsonValueKind.True);
                case JsonValueKind.String: return JsonValue.Create(node.Text);
                case JsonValueKind.Number: return JsonValue.Number(node.Text);
                default: throw new JsonException("Unknown JSON value.");
            }
        }
        internal abstract void Emit(Utf8JsonWriter writer);
        public void WriteTo(Utf8JsonWriter writer, JsonSerializerOptions options = null)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (options != null && options.Converters.Count != 0) throw new NotSupportedException("Custom JSON node converters.");
            Emit(writer);
        }
        public string ToJsonString(JsonSerializerOptions options = null)
        {
            var writer = new Utf8JsonWriter(options != null && options.WriteIndented);
            WriteTo(writer, options);
            return writer.Finish();
        }
    }

    public sealed class JsonObject : JsonNode
    {
        readonly Dictionary<string, JsonNode> items;
        readonly List<string> keys = new List<string>();
        public JsonObject(JsonNodeOptions? options = null)
        {
            items = new Dictionary<string, JsonNode>(options?.PropertyNameCaseInsensitive == true ?
                StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        }
        public bool TryGetPropertyValue(string key, out JsonNode value) => items.TryGetValue(key, out value);
        internal void Set(string key, JsonNode value)
        {
            bool present = items.TryGetValue(key, out var previous);
            if (present && previous == value) return;
            Adopt(value);
            previous?.Detach();
            if (!present) keys.Add(key);
            items[key] = value;
        }
        public bool Remove(string key)
        {
            if (!items.TryGetValue(key, out var previous)) return false;
            previous?.Detach();
            items.Remove(key);
            for (int i = 0; i < keys.Count; i++)
                if (items.Comparer.Equals(keys[i], key)) { keys.RemoveAt(i); break; }
            return true;
        }
        internal override void Emit(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            foreach (var key in keys)
            {
                writer.WritePropertyName(key);
                if (items[key] is JsonNode node) node.Emit(writer); else writer.WriteNullValue();
            }
            writer.WriteEndObject();
        }
    }

    public sealed class JsonArray : JsonNode
    {
        readonly List<JsonNode> items = new List<JsonNode>();
        public JsonArray(JsonNodeOptions? options = null) { }
        public void Add(JsonNode value) { Adopt(value); items.Add(value); }
        internal override void Emit(Utf8JsonWriter writer)
        {
            writer.WriteStartArray();
            foreach (var item in items)
                if (item == null) writer.WriteNullValue(); else item.Emit(writer);
            writer.WriteEndArray();
        }
    }

    public abstract class JsonValue : JsonNode
    {
        sealed class Scalar : JsonValue
        {
            internal Scalar(object item, bool raw) : base(item, raw) { }
        }
        readonly object value;
        readonly bool number;
        JsonValue(object item, bool raw = false) { value = item; number = raw; }
        internal static JsonValue Number(string text) => new Scalar(text, true);
        public static JsonValue Create(string v, JsonNodeOptions? options = null) => v == null ? null : new Scalar(v, false);
        public static JsonValue Create(int v, JsonNodeOptions? options = null) => new Scalar(v, false);
        public static JsonValue Create(long v, JsonNodeOptions? options = null) => new Scalar(v, false);
        public static JsonValue Create(double v, JsonNodeOptions? options = null) => new Scalar(v, false);
        public static JsonValue Create(bool v, JsonNodeOptions? options = null) => new Scalar(v, false);
        public bool TryGetValue<T>(out T result)
        {
            if (!number && value is T exact) { result = exact; return true; }
            if (number)
            {
                var culture = CultureInfo.InvariantCulture;
                var text = (string)value;
                if (typeof(T) == typeof(int) && int.TryParse(text, NumberStyles.AllowLeadingSign, culture, out int i))
                { result = (T)(object)i; return true; }
                if (typeof(T) == typeof(long) && long.TryParse(text, NumberStyles.AllowLeadingSign, culture, out long l))
                { result = (T)(object)l; return true; }
                if (typeof(T) == typeof(double) && double.TryParse(text, NumberStyles.Float, culture, out double d))
                { result = (T)(object)d; return true; }
            }
            result = default;
            return false;
        }
        internal override void Emit(Utf8JsonWriter writer)
        {
            if (number) writer.ParsedNumber((string)value);
            else if (value is string text) writer.WriteStringValue(text);
            else if (value is int i) writer.WriteNumberValue(i);
            else if (value is long l) writer.WriteNumberValue(l);
            else if (value is bool b) writer.WriteBooleanValue(b);
            else writer.WriteNumberValue((double)value);
        }
    }
}
#endif
