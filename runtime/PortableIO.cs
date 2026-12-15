#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.IO;
using System.Text;
using System.Threading;

namespace ILBackport
{
#if WP7
    // An XAP need not have a filesystem location. Hosts which actually
    // mount a readable directory can supply it before loading the app.
    [PhoneOperations("System.Runtime", "System.AppContext")]
    public static class PhonePaths
    {
        static string root;
        public static string BaseDirectory
        {
            get => root ?? throw new PlatformNotSupportedException(
                "This phone host has no application directory. Supply a stream provider or configure PhonePaths.BaseDirectory.");
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentException("A directory is required.", "value");
                root = value;
            }
        }
    }
#endif
    public static partial class Library
    {
        // Keep BaseStream identical to the caller's stream, including after Close.
        private sealed class BorrowingReader : StreamReader
        {
            internal BorrowingReader(Stream input, Encoding encoding, bool detect, int size)
                : base(input, encoding, detect, size) { }
            protected override void Dispose(bool disposing) { /* no owned stream */ }
        }
        public static StreamReader OpenStreamReader(Stream input, Encoding encoding, bool detect, int size, bool leaveOpen) =>
            leaveOpen ? new BorrowingReader(input, encoding, detect, size) : new StreamReader(input, encoding, detect, size);

#if WP7
        // The SDK has synchronous file handles only. Async stream methods use queued I/O.
        public static FileStream OpenFileStream(string path, FileMode mode, FileAccess access, FileShare share, int size, bool useAsync) =>
            new FileStream(path, mode, access, share, size);

        public static byte[] ReadAllBytes(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > int.MaxValue) throw new IOException("File is too large.");
            byte[] bytes = new byte[(int)file.Length];
            for (int offset = 0; offset < bytes.Length;)
            {
                int n = file.Read(bytes, offset, bytes.Length - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            return bytes;
        }

        public static string ProcessPath => null; // The sandbox does not expose the host executable.

        public static void SetThreadPriority(Thread thread, ThreadPriority priority)
        {
            if (thread == null) throw new NullReferenceException();
            throw new PlatformNotSupportedException("Thread priority is unavailable in the phone SDK.");
        }

        public static string ToBase64String(ReadOnlySpan<byte> value, Base64FormattingOptions options)
        {
            if (options != Base64FormattingOptions.None && options != Base64FormattingOptions.InsertLineBreaks)
                throw new ArgumentException("Invalid Base64 formatting options.", nameof(options));
            string text = Convert.ToBase64String(value.ToArray());
            if (options == Base64FormattingOptions.None || text.Length <= 76) return text;
            var formatted = new StringBuilder(text.Length);
            for (int offset = 0; offset < text.Length;)
            {
                if (offset != 0) formatted.Append("\r\n");
                int count = Math.Min(text.Length - offset, 76);
                formatted.Append(text, offset, count);
                offset += count;
            }
            return formatted.ToString();
        }
#endif
    }
}
#if WP7
namespace System
{
    [Flags]
    public enum Base64FormattingOptions { None, InsertLineBreaks }
}
namespace System.Threading
{
    public enum ThreadPriority { Lowest, BelowNormal, Normal, AboveNormal, Highest }
}
#endif
#endif
