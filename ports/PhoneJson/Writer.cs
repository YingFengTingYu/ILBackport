#if WP7
using System;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization.Metadata;

namespace System.Text.Encodings.Web
{
    public abstract class JavaScriptEncoder { internal JavaScriptEncoder() { } }
}

namespace System.Text.Json
{
    public readonly struct JsonEncodedText
    {
        internal readonly string Text;
        JsonEncodedText(string text) { Text = text; }
        public static JsonEncodedText Encode(string value, JavaScriptEncoder encoder = null)
        {
            if (encoder != null) throw new NotSupportedException("Custom JSON encoder");
            return new JsonEncodedText(value ?? throw new ArgumentNullException(nameof(value)));
        }
    }

    public struct JsonWriterOptions { public bool Indented { get; set; } }

    public sealed class Utf8JsonWriter : IDisposable
    {
        readonly IO.Stream stream;
        bool disposed;
        public Utf8JsonWriter(IO.Stream utf8Json, JsonWriterOptions options = default) : this(options.Indented)
        {
            if (utf8Json == null) throw new ArgumentNullException(nameof(utf8Json));
            if (!utf8Json.CanWrite) throw new ArgumentException("Stream is not writable.");
            stream = utf8Json;
        }
        public void Flush()
        {
            if (disposed) throw new ObjectDisposedException(nameof(Utf8JsonWriter));
            if (stream == null) return;
            byte[] bytes = Encoding.UTF8.GetBytes(output.ToString());
            stream.Write(bytes, 0, bytes.Length);
            output.Length = 0;
            stream.Flush();
        }
        public void Dispose()
        {
            if (disposed) return;
            Flush();
            disposed = true;
        }
        readonly StringBuilder output = new StringBuilder();
        readonly char[] containers = new char[64];
        readonly bool indent;
        int depth;
        bool populated, needsValue;
        internal Utf8JsonWriter(bool indent) { this.indent = indent; }
        internal string Finish()
        {
            if (depth != 0 || !populated) throw new JsonException("Incomplete JSON");
            return output.ToString();
        }
        void NewLine()
        {
            if (indent) output.Append("\r\n").Append(' ', depth * 2);
        }
        void Next(bool property = false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(Utf8JsonWriter));
            if (needsValue)
            {
                if (property) throw new JsonException("Missing property value");
                needsValue = false;
                return;
            }
            if (property != (depth > 0 && containers[depth - 1] == '{'))
                throw new JsonException("Expected a property inside an object");
            if (populated)
            {
                if (depth == 0) throw new JsonException("Multiple root values");
                output.Append(',');
            }
            if (depth > 0) NewLine();
            populated = true;
            needsValue = property;
        }
        void Start(char value)
        {
            if (depth == containers.Length) throw new JsonException("Exceeded maximum depth");
            Next();
            output.Append(value);
            containers[depth++] = value;
            populated = false;
        }
        void End(char start, char end)
        {
            if (disposed) throw new ObjectDisposedException(nameof(Utf8JsonWriter));
            if (needsValue || depth == 0 || containers[depth - 1] != start) throw new JsonException("Invalid nesting");
            depth--;
            if (populated) NewLine();
            output.Append(end);
            populated = true;
        }
        void Quote(string value)
        {
            output.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                switch (ch)
                {
                    case '\b': output.Append("\\b"); break;
                    case '\f': output.Append("\\f"); break;
                    case '\r': output.Append("\\r"); break;
                    case '\n': output.Append("\\n"); break;
                    case '\t': output.Append("\\t"); break;
                    case '\\': output.Append("\\\\"); break;
                    default:
                        if (ch < 32 || ch >= 127 || "\"&'+<>`".IndexOf(ch) >= 0)
                        {
                            if ((ch >= 0xd800 && ch <= 0xdbff && (i + 1 == value.Length || (value[i + 1] >> 10) != 55)) ||
                                (ch >= 0xdc00 && ch <= 0xdfff && (i == 0 || (value[i - 1] >> 10) != 54))) ch = '\ufffd';
                            output.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else output.Append(ch);
                        break;
                }
            }
            output.Append('"');
        }
        public void WriteStartArray() => Start('[');
        public void WriteEndArray() => End('[', ']');
        public void WriteStartObject() => Start('{');
        public void WriteEndObject() => End('{', '}');
        public void WritePropertyName(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            Next(true);
            Quote(name);
            output.Append(indent ? ": " : ":");
        }
        public void WritePropertyName(JsonEncodedText name) => WritePropertyName(name.Text);
        public void WriteNullValue() { Next(); output.Append("null"); }
        internal void ParsedNumber(string text) { Next(); output.Append(text); }
        public void WriteNumberValue(long value) => ParsedNumber(value.ToString(CultureInfo.InvariantCulture));
        public void WriteNumberValue(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Non-finite JSON number");
            ParsedNumber(value.ToString("R", CultureInfo.InvariantCulture));
        }
        public void WriteBooleanValue(bool value) { Next(); output.Append(value ? "true" : "false"); }
        public void WriteNumberValue(int value) { Next(); output.Append(value.ToString(CultureInfo.InvariantCulture)); }
        public void WriteNumberValue(uint value) { Next(); output.Append(value.ToString(CultureInfo.InvariantCulture)); }
        public void WriteNumberValue(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Non-finite JSON number");
            Next();
            output.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }
        public void WriteStringValue(string value)
        {
            if (value == null) { WriteNullValue(); return; }
            Next();
            Quote(value);
        }
        public void WriteBoolean(string name, bool value) { WritePropertyName(name); WriteBooleanValue(value); }
        public void WriteBoolean(JsonEncodedText name, bool value) => WriteBoolean(name.Text, value);
        public void WriteNumber(string name, int value) { WritePropertyName(name); WriteNumberValue(value); }
        public void WriteNumber(string name, uint value) { WritePropertyName(name); WriteNumberValue(value); }
        public void WriteNumber(string name, float value) { WritePropertyName(name); WriteNumberValue(value); }
        public void WriteNumber(JsonEncodedText name, int value) => WriteNumber(name.Text, value);
        public void WriteNumber(JsonEncodedText name, uint value) => WriteNumber(name.Text, value);
        public void WriteNumber(JsonEncodedText name, float value) => WriteNumber(name.Text, value);
        public void WriteString(string name, string value) { WritePropertyName(name); WriteStringValue(value); }
        public void WriteString(JsonEncodedText name, string value) => WriteString(name.Text, value);
    }

    public static class JsonSerializer
    {
        public static T Deserialize<T>(ReadOnlySpan<byte> data, JsonTypeInfo<T> info) =>
            Read(JsonDocument.FromBytes(data.ToArray()), info);
        public static T Deserialize<T>(string data, JsonTypeInfo<T> info) => Read(JsonDocument.Parse(data), info);
        static T Read<T>(JsonDocument document, JsonTypeInfo<T> info)
        {
            using (document)
            {
                if (info == null) throw new ArgumentNullException(nameof(info));
                try { return (T)info.Read(document.RootElement); }
                catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is OverflowException)
                { throw new JsonException("Unexpected JSON value for " + typeof(T), e); }
            }
        }
        public static void Serialize<T>(Utf8JsonWriter writer, T value, JsonTypeInfo<T> info) => info.Write(writer, value);
        public static string Serialize<T>(T value, JsonTypeInfo<T> info)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));
            var writer = new Utf8JsonWriter(info.Options.WriteIndented);
            Serialize(writer, value, info);
            return writer.Finish();
        }
        public static byte[] SerializeToUtf8Bytes<T>(T value, JsonTypeInfo<T> info) =>
            Encoding.UTF8.GetBytes(Serialize(value, info));
    }
}
#endif
