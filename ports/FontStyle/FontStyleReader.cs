using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using WindEngine.Fonts;

namespace WindEditor
{
    // Strict subset of WindPack's canonical font style JSON. Reject unsupported
    // fields before any lease is acquired. WindEngine still resolves all IDs.
    internal sealed class FontStyleReader
    {
        readonly string text;
        int at;
        FontStyleReader(string json) => text = json ?? throw new ArgumentNullException("json");

        static InvalidDataException Invalid() => new InvalidDataException("Invalid font style JSON.");
        char Peek()
        {
            while (at < text.Length && " \t\r\n".IndexOf(text[at]) >= 0) at++;
            return at < text.Length ? text[at] : '\0';
        }
        bool Take(char c) { if (Peek() != c) return false; at++; return true; }
        void Need(char c) { if (!Take(c)) throw Invalid(); }

        string StringValue()
        {
            Need('"');
            var value = new StringBuilder();
            while (at < text.Length)
            {
                char c = text[at++];
                if (c == '"') return value.ToString();
                if (c < 32) throw Invalid();
                if (c != '\\') { value.Append(c); continue; }
                if (at == text.Length) throw Invalid();
                c = text[at++];
                int pos = "\"\\/bfnrt".IndexOf(c);
                if (pos >= 0) value.Append("\"\\/\b\f\n\r\t"[pos]);
                else if (c == 'u' && text.Length - at >= 4)
                {
                    value.Append((char)int.Parse(text.Substring(at,4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                    at += 4;
                }
                else throw Invalid();
            }
            throw Invalid();
        }

        int Number()
        {
            Peek();
            int start = at;
            if (at < text.Length && text[at] == '-') at++;
            int digits = at;
            while (at < text.Length && text[at] >= '0' && text[at] <= '9') at++;
            if (at == digits || at > digits+1 && text[digits] == '0') throw Invalid();
            return int.Parse(text.Substring(start, at-start), CultureInfo.InvariantCulture);
        }

        string[] List()
        {
            var ids = new List<string>();
            Need('[');
            if (!Take(']'))
            {
                do { ids.Add(StringValue()); } while (Take(','));
                Need(']');
            }
            return ids.ToArray();
        }

        FontStyleDefinition Read()
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var result = new FontStyleDefinition();
            Need('{');
            do
            {
                string key = StringValue();
                if (!keys.Add(key)) throw Invalid();
                Need(':');
                switch (key)
                {
                    case "version": result.Version = Number(); break;
                    case "font": result.Font = StringValue(); break;
                    case "fallback": result.Fallback = List(); break;
                    case "palette_index": result.PaletteIndex = Number(); break;
                    case "line_spacing_offset": result.LineSpacingOffset = Number(); break;
                    default: throw new NotSupportedException("Unsupported font style property " + key);
                }
            } while (Take(','));
            Need('}');
            Peek();
            if (at != text.Length || result.Version != 1 || string.IsNullOrEmpty(result.Font)) throw Invalid();
            return result;
        }
        public static FontStyleDefinition Parse(string json) => new FontStyleReader(json).Read();
    }
}
