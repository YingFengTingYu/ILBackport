#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7
using System;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ILBackport
{
    // Explicit type mapping for a library with a single signed integer
    // recognizer. CLR 2 Regex has no timeout. Keep a linear scan with a
    // deadline and reject any other pattern at conversion and construction.
    public sealed class IntegerPattern
    {
        readonly long timeoutTicks;
        public IntegerPattern(string pattern, RegexOptions options, TimeSpan timeout)
        {
            if (pattern != @"^\s*(?:\+|\-)?[0-9]+\s*$" || options != RegexOptions.Compiled)
                throw new NotSupportedException("Only the checked signed decimal integer pattern is supported.");
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
            timeoutTicks = checked((long)Math.Ceiling(timeout.TotalSeconds * Stopwatch.Frequency));
        }
        public bool IsMatch(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            long start = Stopwatch.GetTimestamp();
            int phase = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                if ((i & 255) == 0 && Stopwatch.GetTimestamp() - start >= timeoutTicks)
                    throw new TimeoutException("Integer recognition timed out.");
                char ch = text[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (phase == 1) return false;
                    if (phase == 2) phase = 3;
                }
                else if (phase == 0 && (ch == '-' || ch == '+')) phase = 1;
                else if (phase != 3 && ch >= '0' && ch <= '9') phase = 2;
                else return false;
            }
            return phase >= 2;
        }
    }
}
#endif
