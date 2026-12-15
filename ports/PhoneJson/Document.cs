#if WP7
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace System.Text.Json
{
    public class JsonException : Exception
    {
        public JsonException(string message) : base(message) { }
        public JsonException(string message, Exception inner) : base(message, inner) { }
    }
    public enum JsonValueKind { Undefined, Object, Array, String, Number, True, False, Null }
    public struct JsonDocumentOptions { public int MaxDepth { get; set; } }

    public sealed class JsonDocument : IDisposable
    {
        internal sealed class Node
        {
            internal string Key, Text;
            internal JsonValueKind Kind;
            internal List<Node> Children;
        }
        Node root;
        internal Node RootNode { get { Check(); return root; } }
        internal void Check()
        {
            if (root == null) throw new ObjectDisposedException(nameof(JsonDocument));
        }
        public JsonElement RootElement { get { Check(); return new JsonElement(this, root); } }
        public void Dispose() => root = null;
        JsonDocument(Node value) { root = value; }
        public static JsonDocument Parse(ReadOnlyMemory<byte> input, JsonDocumentOptions options = default) =>
            FromBytes(input.ToArray(), options);
        public static JsonDocument Parse(Stream stream, JsonDocumentOptions options = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            using var data = new MemoryStream();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0) data.Write(buffer, 0, count);
            var bytes = data.ToArray();
            int start = bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191 ? 3 : 0;
            return FromBytes(bytes, options, start);
        }
        internal static JsonDocument FromBytes(byte[] data, JsonDocumentOptions options = default, int start = 0)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(data, start, data.Length - start); }
            catch (ArgumentException e) { throw new JsonException("Invalid UTF-8.", e); }
            return Parse(text, options);
        }
        public static JsonDocument Parse(string input, JsonDocumentOptions options = default)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            int depth = options.MaxDepth == 0 ? 64 : options.MaxDepth;
            if (depth < 1 || depth > 256) throw new ArgumentOutOfRangeException(nameof(options));
            var parser = new Parser(input, depth);
            var root = parser.Read(0);
            parser.End();
            return new JsonDocument(root);
        }

        sealed class Parser
        {
            readonly string text;
            readonly int limit;
            int i;
            public Parser(string source, int limit) { text = source; this.limit = limit; }
            JsonException Invalid() => new JsonException("Invalid JSON at character " + i);
            char Current => i < text.Length ? text[i] : '\0';
            bool Take(char c) { if (Current != c) return false; i++; return true; }
            void Require(char c) { if (!Take(c)) throw Invalid(); }
            void Space() { while (Current is ' ' or '\t' or '\r' or '\n') i++; }
            public void End() { Space(); if (i != text.Length) throw Invalid(); }
            void Digits()
            {
                int first = i;
                while (Current >= '0' && Current <= '9') i++;
                if (first == i) throw Invalid();
            }
            void Literal(string tail) { foreach (char c in tail) Require(c); }
            internal Node Read(int depth)
            {
                Space();
                var node = new Node();
                if (Current == '[' || Current == '{')
                {
                    if (depth >= limit) throw Invalid();
                    bool obj = text[i++] == '{';
                    char end = obj ? '}' : ']';
                    node.Kind = obj ? JsonValueKind.Object : JsonValueKind.Array;
                    node.Children = new List<Node>();
                    Space();
                    if (Take(end)) return node;
                    do
                    {
                        string key = null;
                        if (obj)
                        {
                            Space();
                            key = StringValue();
                            Space();
                            Require(':');
                        }
                        var value = Read(depth + 1);
                        value.Key = key;
                        node.Children.Add(value);
                        Space();
                    } while (Take(','));
                    Require(end);
                }
                else if (Current == '"') { node.Text = StringValue(); node.Kind = JsonValueKind.String; }
                else if (Take('t')) { Literal("rue"); node.Kind = JsonValueKind.True; }
                else if (Take('f')) { Literal("alse"); node.Kind = JsonValueKind.False; }
                else if (Take('n')) { Literal("ull"); node.Kind = JsonValueKind.Null; }
                else
                {
                    int first = i;
                    Take('-');
                    if (!Take('0')) Digits();
                    if (Take('.')) Digits();
                    if (Take('e') || Take('E'))
                    {
                        if (!Take('+')) Take('-');
                        Digits();
                    }
                    node.Kind = JsonValueKind.Number;
                    node.Text = text.Substring(first, i - first);
                }
                return node;
            }
            static bool High(char c) => (uint)(c - 0xd800) < 1024;
            static bool Low(char c) => (uint)(c - 0xdc00) < 1024;
            char Unit()
            {
                int value = 0;
                for (int j = 0; j < 4; j++)
                {
                    char c = Current;
                    int n = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 :
                        c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                    if (n < 0) throw Invalid();
                    value = 16 * value + n;
                    i++;
                }
                return (char)value;
            }
            string StringValue()
            {
                Require('"');
                int first = i;
                StringBuilder b = null;
                while (i < text.Length)
                {
                    char c = text[i++];
                    if (c == '"')
                    {
                        if (b == null) return text.Substring(first, i - first - 1);
                        return b.Append(text, first, i - first - 1).ToString();
                    }
                    if (c < ' ') throw Invalid();
                    if (c == '\\')
                    {
                        (b ??= new StringBuilder()).Append(text, first, i - first - 1);
                        if (i == text.Length) throw Invalid();
                        char escaped = text[i++];
                        c = escaped switch
                        {
                            '"' or '/' or '\\' => escaped, 'b' => '\b', 'f' => '\f',
                            'n' => '\n', 't' => '\t', 'r' => '\r', 'u' => Unit(), _ => throw Invalid()
                        };
                        if (High(c))
                        {
                            b.Append(c);
                            Require('\\'); Require('u');
                            c = Unit();
                            if (!Low(c)) throw Invalid();
                        }
                        else if (Low(c)) throw Invalid();
                        b.Append(c);
                        first = i;
                    }
                    else if (High(c))
                    {
                        if (!Low(Current)) throw Invalid();
                        i++;
                    }
                    else if (Low(c)) throw Invalid();
                }
                throw Invalid();
            }
        }
    }

    public struct JsonProperty
    {
        public string Name { get; }
        public JsonElement Value { get; }
        internal JsonProperty(string name, JsonElement value) { Name = name; Value = value; }
    }

    public struct JsonElement
    {
        readonly JsonDocument doc;
        readonly JsonDocument.Node node;
        internal JsonElement(JsonDocument doc, JsonDocument.Node node) { this.doc = doc; this.node = node; }
        public JsonValueKind ValueKind { get { doc?.Check(); return node?.Kind ?? JsonValueKind.Undefined; } }
        void Expect(JsonValueKind kind)
        {
            if (ValueKind != kind) throw new InvalidOperationException("Expected " + kind + ", found " + ValueKind);
        }
        public string GetString()
        {
            if (ValueKind == JsonValueKind.Null) return null;
            Expect(JsonValueKind.String);
            return node.Text;
        }
        public bool GetBoolean()
        {
            if (ValueKind == JsonValueKind.True) return true;
            Expect(JsonValueKind.False);
            return false;
        }
        string Number { get { Expect(JsonValueKind.Number); return node.Text; } }
        public int GetInt32() => int.Parse(Number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        public uint GetUInt32() => uint.Parse(Number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        public byte GetByte() => byte.Parse(Number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        public double GetDouble() => double.Parse(Number, NumberStyles.Float, CultureInfo.InvariantCulture);
        public bool TryGetSingle(out float value) =>
            float.TryParse(Number, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        public float GetSingle() => TryGetSingle(out float value) ? value : throw new FormatException();
        public bool TryGetProperty(string name, out JsonElement value)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            Expect(JsonValueKind.Object);
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                var child = node.Children[i];
                if (child.Key == name) { value = new JsonElement(doc, child); return true; }
            }
            value = default;
            return false;
        }
        public JsonElement GetProperty(string name) =>
            TryGetProperty(name, out var value) ? value : throw new KeyNotFoundException(name);
        public int GetArrayLength() { Expect(JsonValueKind.Array); return node.Children.Count; }
        public JsonElement this[int index]
        {
            get
            {
                if ((uint)index >= (uint)GetArrayLength()) throw new IndexOutOfRangeException();
                return new JsonElement(doc, node.Children[index]);
            }
        }
        public ObjectEnumerator EnumerateObject() { Expect(JsonValueKind.Object); return new ObjectEnumerator(this); }
        public ArrayEnumerator EnumerateArray() { Expect(JsonValueKind.Array); return new ArrayEnumerator(this); }
        public struct ArrayEnumerator : IEnumerable<JsonElement>, IEnumerator<JsonElement>
        {
            JsonElement array;
            int index;
            internal ArrayEnumerator(JsonElement array) { this.array = array; index = -1; }
            public ArrayEnumerator GetEnumerator() => new ArrayEnumerator(array);
            IEnumerator<JsonElement> IEnumerable<JsonElement>.GetEnumerator() => GetEnumerator();
            Collections.IEnumerator Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            object Collections.IEnumerator.Current => Current;
            public void Reset() => index = -1;
            public bool MoveNext() => ++index < array.GetArrayLength();
            public JsonElement Current => array[index];
            public void Dispose() => index = int.MaxValue;
        }
        public struct ObjectEnumerator : IEnumerable<JsonProperty>, IEnumerator<JsonProperty>
        {
            JsonElement obj;
            int index;
            internal ObjectEnumerator(JsonElement obj) { this.obj = obj; index = -1; }
            public ObjectEnumerator GetEnumerator() => new ObjectEnumerator(obj);
            IEnumerator<JsonProperty> IEnumerable<JsonProperty>.GetEnumerator() => GetEnumerator();
            Collections.IEnumerator Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            object Collections.IEnumerator.Current => Current;
            public void Reset() => index = -1;
            public bool MoveNext() { obj.doc.Check(); return ++index < obj.node.Children.Count; }
            public JsonProperty Current
            {
                get
                {
                    obj.doc.Check();
                    var child = obj.node.Children[index];
                    return new JsonProperty(child.Key, new JsonElement(obj.doc, child));
                }
            }
            public void Dispose() => index = int.MaxValue;
        }
    }
}
#endif
