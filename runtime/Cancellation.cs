#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Threading;

#if WP7
namespace System
{
    public class OperationCanceledException : SystemException
    {
        public OperationCanceledException() : base("The operation was canceled.") { }
        public OperationCanceledException(string message) : base(message) { }
    }
}
#endif

namespace ILBackport
{
    internal sealed class Canceled : OperationCanceledException
    {
        internal readonly CancellationToken Token;
        internal Canceled(CancellationToken token) { Token = token; }
#if !WP7
        internal Canceled(string message, Exception inner, CancellationToken token) : base(message, inner) { Token = token; }
#endif
    }

    public static partial class Library
    {
#if !WP7
        public static OperationCanceledException CancellationError(string message, Exception inner, CancellationToken token) =>
            new Canceled(message, inner, token);
#endif
        public static CancellationToken GetCancellationToken(OperationCanceledException error)
        {
            if (error == null) throw new NullReferenceException();
            return error is Canceled canceled ? canceled.Token : default;
        }
    }
}

namespace System.Threading
{
    public struct CancellationToken : IEquatable<CancellationToken>
    {
        readonly CancellationTokenSource source;
        readonly bool canceled;
        public static CancellationToken None => default;
        public CancellationToken(bool canceled) { this.canceled = canceled; source = null; }
        internal CancellationToken(CancellationTokenSource source) { this.source = source; canceled = false; }
        public bool CanBeCanceled => canceled || source != null;
        public bool IsCancellationRequested => canceled || (source != null && source.IsCancellationRequested);
        public bool Equals(CancellationToken other) => source == other.source && canceled == other.canceled;
        public override bool Equals(object value) => value is CancellationToken token && Equals(token);
        public override int GetHashCode() => source == null ? canceled.GetHashCode() : source.GetHashCode();
        public static bool operator ==(CancellationToken left, CancellationToken right) => left.Equals(right);
        public static bool operator !=(CancellationToken left, CancellationToken right) => !left.Equals(right);
        public void ThrowIfCancellationRequested()
        {
            if (IsCancellationRequested) throw new ILBackport.Canceled(this);
        }
        public CancellationTokenRegistration Register(Action callback)
        {
            if (callback == null) throw new ArgumentNullException("callback");
            if (canceled) callback();
            return source == null ? default : source.Add(callback);
        }
        public CancellationTokenRegistration UnsafeRegister(Action<object> callback, object state)
        {
            if (callback == null) throw new ArgumentNullException("callback");
            return Register(() => callback(state));
        }
#if !WP7
        public CancellationTokenRegistration Register(Action<object> callback, object state)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var context = ExecutionContext.Capture();
            if (context == null) return UnsafeRegister(callback, state);
            return Register(() => ExecutionContext.Run(context, s => callback(s), state));
        }
#endif
    }

    public struct CancellationTokenRegistration : IDisposable, IEquatable<CancellationTokenRegistration>
    {
        readonly CancellationTokenSource.Subscription entry;
        internal CancellationTokenRegistration(CancellationTokenSource.Subscription entry) { this.entry = entry; }
        public bool Equals(CancellationTokenRegistration other) => entry == other.entry;
        public override bool Equals(object value) => value is CancellationTokenRegistration other && Equals(other);
        public override int GetHashCode() => entry == null ? 0 : entry.GetHashCode();
        public static bool operator ==(CancellationTokenRegistration left, CancellationTokenRegistration right) => left.Equals(right);
        public static bool operator !=(CancellationTokenRegistration left, CancellationTokenRegistration right) => !left.Equals(right);
        public bool Unregister() => entry != null && entry.Owner.Remove(entry, false);
        public void Dispose() { if (entry != null) entry.Owner.Remove(entry, true); }
    }

    // Desktop deadlines use a one-shot timer. Linked callbacks use the
    // lightweight Action registration, without capturing a caller context.
    public sealed class CancellationTokenSource : IDisposable
    {
        internal sealed class Subscription
        {
            internal CancellationTokenSource Owner;
            internal Action Callback;
            internal Thread Running;
        }
        readonly object gate = new object();
        readonly List<Subscription> callbacks = new List<Subscription>();
        bool closed;
        volatile bool canceled;
#if !WP7
        Timer timer;
        object deadline;
        CancellationTokenRegistration first, second;
        public static CancellationTokenSource CreateLinkedTokenSource(CancellationToken token1, CancellationToken token2)
        {
            var linked = new CancellationTokenSource();
            try
            {
                linked.first = token1.Register(linked.CancelLinked);
                linked.second = token2.Register(linked.CancelLinked);
                return linked;
            }
            catch { linked.Dispose(); throw; }
        }
        void CancelLinked() => CancelCore(null, true);
        public CancellationTokenSource() { }
        public CancellationTokenSource(TimeSpan delay)
        {
            if (Milliseconds(delay) == 0) canceled = true;
            else CancelAfter(delay);
        }
        public CancellationTokenSource(int millisecondsDelay) : this(TimeSpan.FromMilliseconds(millisecondsDelay)) { }
        static long Milliseconds(TimeSpan delay)
        {
            long value = delay.Ticks / TimeSpan.TicksPerMillisecond;
            if (value < -1 || value > uint.MaxValue - 1L) throw new ArgumentOutOfRangeException("delay");
            return value;
        }
        public void CancelAfter(int millisecondsDelay) => CancelAfter(TimeSpan.FromMilliseconds(millisecondsDelay));
        public void CancelAfter(TimeSpan delay)
        {
            long ms = Milliseconds(delay);
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException("CancellationTokenSource");
                if (canceled) return;
                ClearDeadline();
                if (ms >= 0)
                {
                    deadline = new object();
                    timer = new Timer(CancelCore, deadline, ms, -1L);
                }
            }
        }
        void ClearDeadline()
        {
            deadline = null;
            timer?.Dispose();
            timer = null;
        }
#endif
        public CancellationToken Token
        {
            get
            {
                lock (gate)
                {
                    if (closed) throw new ObjectDisposedException("CancellationTokenSource");
                    return new CancellationToken(this);
                }
            }
        }
        public bool IsCancellationRequested => canceled;
        internal CancellationTokenRegistration Add(Action callback)
        {
            lock (gate)
            {
                if (!canceled)
                {
                    if (closed) return default;
                    var entry = new Subscription { Owner = this, Callback = callback };
                    callbacks.Add(entry);
                    return new CancellationTokenRegistration(entry);
                }
            }
            callback();
            return default;
        }
        internal bool Remove(Subscription entry, bool wait)
        {
            lock (gate)
            {
                if (callbacks.Remove(entry)) { entry.Callback = null; return true; }
                while (wait && entry.Running != null && entry.Running != Thread.CurrentThread)
                    Monitor.Wait(gate);
                return false;
            }
        }
        public void Cancel() => CancelCore(null);
        void CancelCore(object expected)
            => CancelCore(expected, false);
        void CancelCore(object expected, bool linked)
        {
            lock (gate)
            {
                if (linked && closed) return;
#if !WP7
                // Dispose does not retract callbacks already queued to the thread pool.
                if (expected != null && expected != deadline) return;
                ClearDeadline();
#endif
                if (closed) throw new ObjectDisposedException("CancellationTokenSource");
                if (canceled) return;
                canceled = true;
            }
            List<Exception> failures = null;
            while (true)
            {
                Subscription entry;
                lock (gate)
                {
                    if (callbacks.Count == 0) break;
                    int last = callbacks.Count - 1;
                    entry = callbacks[last];
                    callbacks.RemoveAt(last);
                    entry.Running = Thread.CurrentThread;
                }
                try { entry.Callback(); }
                catch (Exception error) { (failures ??= new List<Exception>()).Add(error); }
                finally
                {
                    lock (gate)
                    {
                        entry.Callback = null;
                        entry.Running = null;
                        Monitor.PulseAll(gate);
                    }
                }
            }
            if (failures != null) throw new AggregateException(failures);
        }
        public void Dispose()
        {
            lock (gate)
            {
                closed = true;
#if !WP7
                ClearDeadline();
#endif
                if (!canceled)
                {
                    foreach (var entry in callbacks) entry.Callback = null;
                    callbacks.Clear();
                }
            }
#if !WP7
            // Unregister outside gate. A parent callback may already be
            // waiting for this lock, and registration disposal waits for it.
            first.Dispose();
            second.Dispose();
#endif
        }
    }
}
#endif
