#if WP7
using System;
using System.Text;

namespace ILBackport
{
    // Optional text formatter for HTML links, not a general IDNA implementation.
    // Restrict non-ASCII input to precomposed Latin-1 letters and basic CJK.
    // Other inputs go through the caller's existing invalid-host fallback.
    public sealed class LinkHostFormatter
    {
        public string GetAscii(string unicode, int index, int count)
        {
            if (unicode == null) throw new ArgumentNullException(nameof(unicode));
            if (index < 0 || count < 1 || count > 254 || index > unicode.Length - count)
                throw new ArgumentOutOfRangeException();
            var text = unicode.Substring(index, count).Replace('\u3002', '.').Replace('\uff0e', '.').Replace('\uff61', '.');
            var labels = text.Split('.');
            var result = new StringBuilder();
            for (int i = 0; i < labels.Length; i++)
            {
                if (i != 0) result.Append('.');
                if (labels[i].Length == 0 && i > 0 && i == labels.Length - 1) break;
                string label = Label(labels[i]);
                if (label.Length > 63) throw new ArgumentException("Label is too long.");
                result.Append(label);
            }
            if (result.Length > (text[text.Length-1] == '.' ? 254 : 253)) throw new ArgumentException("Host is too long.");
            return result.ToString();
        }

        static string Label(string input)
        {
            if (input.Length == 0 || input.Length > 63) throw new ArgumentException("Invalid label length.");
            string s = input.ToLowerInvariant();
            var output = new StringBuilder("xn--");
            foreach (char ch in s)
            {
                if (ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') output.Append(ch);
                else if (ch is not (>= '\u00df' and <= '\u00f6' or >= '\u00f8' and <= '\u00ff' or >= '\u4e00' and <= '\u9fff'))
                    throw new ArgumentException("Unsupported link hostname.");
            }
            int basic = output.Length - 4;
            if (basic == s.Length) return input;
            if (s.StartsWith("xn--", StringComparison.Ordinal) || s[0] == '-' || s[s.Length-1] == '-')
                throw new ArgumentException("Invalid mixed label.");
            if (basic > 0) output.Append('-');
            // RFC 3492. Input bounds above keep the integer arithmetic bounded.
            int n = 128, delta = 0, bias = 72, handled = basic;
            while (handled < s.Length)
            {
                int minimum = 65536;
                foreach (char c in s) if (c >= n && c < minimum) minimum = c;
                delta += (minimum - n) * (handled + 1);
                n = minimum;
                foreach (char c in s)
                {
                    if (c < n) delta++;
                    if (c != n) continue;
                    int q = delta;
                    for (int k = 36; ; k += 36)
                    {
                        int t = Math.Min(26, Math.Max(1, k - bias));
                        if (q < t) break;
                        output.Append(Digit(t + (q - t) % (36 - t)));
                        q = (q - t) / (36 - t);
                    }
                    output.Append(Digit(q));
                    int d = delta / (handled == basic ? 700 : 2);
                    d += d / (handled + 1);
                    bias = 0;
                    while (d > 455) { d /= 35; bias += 36; }
                    bias += 36 * d / (d + 38);
                    delta = 0;
                    handled++;
                }
                delta++;
                n++;
            }
            return output.ToString();
        }
        static char Digit(int n) => (char)(n < 26 ? 'a' + n : '0' + n - 26);
    }
}
#endif
