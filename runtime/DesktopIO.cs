#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace System.Threading
{
    public interface ITimer : IDisposable
    {
        bool Change(TimeSpan dueTime, TimeSpan period);
    }
}

namespace ILBackport
{
    sealed class ClockTimer : ITimer
    {
        readonly Timer timer;
        public ClockTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period) =>
            timer = new Timer(callback, state, dueTime, period);
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            try { return timer.Change(dueTime, period); }
            catch (ObjectDisposedException) { return false; }
        }
        public void Dispose() => timer.Dispose();
    }

    public struct InvocationListEnumerator<T> where T : Delegate
    {
        readonly Delegate[] list;
        int index;
        internal InvocationListEnumerator(T callback)
        {
            list = callback?.GetInvocationList();
            index = -1;
        }
        public InvocationListEnumerator<T> GetEnumerator() => this;
        public bool MoveNext() => list != null && ++index < list.Length;
        public T Current => (T)list[index];
    }

    public sealed class BinaryStreamWriter : BinaryWriter
    {
        readonly bool leaveOpen;
        public BinaryStreamWriter(Stream stream, Encoding encoding, bool leaveOpen) : base(stream, encoding)
            => this.leaveOpen = leaveOpen;
        protected override void Dispose(bool disposing)
        {
            if (leaveOpen) { if (disposing) Flush(); }
            else base.Dispose(disposing);
        }
    }

#if !WP7
    public delegate int FlushHandle(IntPtr handle);
#endif

    public static partial class Library
    {
        public static readonly TimeSpan InfiniteTimeSpan = TimeSpan.FromMilliseconds(-1);
        public static InvocationListEnumerator<T> EnumerateInvocationList<T>(T callback) where T : Delegate =>
            new InvocationListEnumerator<T>(callback);
#if !WP7
        // Exception.HResult has a protected getter on CLR 2.
        public static int ExceptionCode(Exception error)
        {
            if (error == null) throw new NullReferenceException();
            return Marshal.GetHRForException(error);
        }
#endif
        public static Task WriteAllBytesAsync(string path, byte[] data, CancellationToken token)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException(nameof(path));
            if (data == null) throw new ArgumentNullException(nameof(data));
            return QueueIO(token, () =>
            {
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    for (int offset = 0; offset < data.Length;)
                    {
                        token.ThrowIfCancellationRequested();
                        int size = Math.Min(data.Length - offset, 65536);
                        stream.Write(data, offset, size);
                        offset += size;
                    }
                }
                return true;
            });
        }

#if !WP7
        // The native import lives in the caller, subject to its normal
        // DesktopInterop allowlist. Keep the handle alive across the call.
        public static void FlushFile(FileStream stream, bool toDisk, FlushHandle flush)
        {
            if (stream == null) throw new NullReferenceException();
            stream.Flush();
            if (!toDisk || !stream.CanWrite) return;
            var handle = stream.SafeFileHandle;
            bool added = false;
            try
            {
                handle.DangerousAddRef(ref added);
                if (flush(handle.DangerousGetHandle()) == 0)
                    throw new IOException("FlushFileBuffers failed", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
            finally { if (added) handle.DangerousRelease(); }
        }
#endif
    }
}
#endif
