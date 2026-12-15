#if WP7
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ILBackport
{
    public static partial class Library
    {
        sealed class Decomposition
        {
            internal readonly Dictionary<int,string> Mapping = new Dictionary<int,string>();
            internal readonly Dictionary<int,byte> Rank = new Dictionary<int,byte>();
            internal readonly string Data;
            internal Decomposition(string data)
            {
                Data = data;
                using var reader = new BinaryReader(new MemoryStream(Convert.FromBase64String(data)));
                for (int i = reader.ReadInt32(); i > 0; i--) Mapping.Add(reader.ReadInt32(), reader.ReadString());
                for (int i = reader.ReadInt32(); i > 0; i--) Rank.Add(reader.ReadInt32(), reader.ReadByte());
            }
        }
        static volatile Decomposition currentDecomposition;
        internal static int ScalarAt(string text, ref int i)
        {
            char c = text[i];
            if (c < 0xd800 || c >= 0xe000) return c;
            if (c >= 0xdc00 || ++i >= text.Length || text[i] < 0xdc00 || text[i] >= 0xe000)
                throw new ArgumentException("Invalid UTF-16.");
            return 0x10000 + ((c - 0xd800) << 10) + text[i] - 0xdc00;
        }
        public static string NormalizeD(string value, string data)
        {
            if (value == null) throw new NullReferenceException();
            int start = 0;
            while (start < value.Length && value[start] < 128) start++;
            if (start == value.Length) return value;
            var table = currentDecomposition;
            if (table == null || table.Data != data) currentDecomposition = table = new Decomposition(data);
            var output = new StringBuilder(value.Length);
            output.Append(value, 0, start);
            StringBuilder[] marks = null;
            int low = 256, high = 0;
            void Flush()
            {
                for (int r = low; r <= high; r++)
                {
                    if (marks[r] == null || marks[r].Length == 0) continue;
                    output.Append(marks[r].ToString());
                    marks[r].Length = 0;
                }
                low = 256;
                high = 0;
            }
            void Emit(int scalar)
            {
                if (table.Rank.TryGetValue(scalar, out byte r))
                {
                    marks ??= new StringBuilder[256];
                    (marks[r] ??= new StringBuilder()).Append(new Rune(scalar).ToString());
                    low = Math.Min(low, (int)r);
                    high = Math.Max(high, (int)r);
                }
                else
                {
                    Flush();
                    if (scalar <= 65535) output.Append((char)scalar);
                    else output.Append(new Rune(scalar).ToString());
                }
            }
            for (int i = start; i < value.Length; i++)
            {
                int cp = ScalarAt(value, ref i);
                int s = cp - 0xac00;
                if ((uint)s < 11172)
                {
                    Emit(0x1100 + s / 588);
                    Emit(0x1161 + s / 28 % 21);
                    if (s % 28 != 0) Emit(0x11a7 + s % 28);
                }
                else if (table.Mapping.TryGetValue(cp, out string mapping))
                    for (int j = 0; j < mapping.Length; j++) Emit(ScalarAt(mapping, ref j));
                else Emit(cp);
            }
            Flush();
            return output.ToString();
        }
    }
}
#endif
