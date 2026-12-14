#if NETSTANDARD2_0 || NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

#if NETSTANDARD2_0
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Struct)]
    public sealed class IsByRefLikeAttribute : Attribute { }
}
#endif

namespace ILBackport
{
    // Opt-in replacement for UnsafeRegister/Unregister pairs. Claim the callback
    // or its cancellation exactly once. Never wait for a callback already running.
    public struct Registration : IDisposable
    {
        internal sealed class Entry
        {
            internal Action<object> Callback;
            internal object State;
            internal void Invoke() => Interlocked.Exchange(ref Callback, null)?.Invoke(State);
        }
        internal CancellationTokenRegistration Token;
        internal Entry Handler;
        public bool Unregister()
        {
            if (Handler == null || Interlocked.Exchange(ref Handler.Callback, null) == null) return false;
            Token.Dispose();
            return true;
        }
        public void Dispose() => Token.Dispose();
    }

    public static partial class Library
    {
        public static Registration RegisterCallback(ref CancellationToken token, Action callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            if (!token.CanBeCanceled) return default;
            var entry = new Registration.Entry { Callback = s => ((Action)s)(), State = callback };
            return new Registration { Handler = entry, Token = token.Register(s => ((Registration.Entry)s).Invoke(), entry, false) };
        }
        public static Registration UnsafeRegister(ref CancellationToken token, Action<object> callback, object state)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            if (!token.CanBeCanceled) return default;
            var entry = new Registration.Entry { Callback = callback, State = state };
            bool flow = !ExecutionContext.IsFlowSuppressed();
            var control = flow ? ExecutionContext.SuppressFlow() : default;
            try
            {
                return new Registration { Handler = entry, Token = token.Register(s => ((Registration.Entry)s).Invoke(), entry, false) };
            }
            finally { if (flow) control.Undo(); }
        }
        public static Task Wait(Task work, CancellationToken token)
        {
            if (work.IsCompleted || !token.CanBeCanceled) return work;
            return WaitCore(work, token);
        }
        public static Task<T> WaitValue<T>(Task<T> work, CancellationToken token)
        {
            if (work.IsCompleted || !token.CanBeCanceled) return work;
            return WaitValueCore(work, token);
        }
        static async Task WaitCore(Task work, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => stop.TrySetResult(true)))
            {
                if (await Task.WhenAny(work, stop.Task).ConfigureAwait(false) != work)
                    throw new OperationCanceledException(token);
                await work.ConfigureAwait(false);
            }
        }
        static async Task<T> WaitValueCore<T>(Task<T> work, CancellationToken token)
        {
            await WaitCore(work, token).ConfigureAwait(false);
            return await work.ConfigureAwait(false);
        }
        public static bool CompletedSuccessfully(Task task) => task.Status == TaskStatus.RanToCompletion;
#if NETSTANDARD2_1 || STANDARD_TASKS
        public static ValueTask CompletedValueTask => default;
        public static ValueTask<T> FromCanceled<T>(CancellationToken token) => new ValueTask<T>(Task.FromCanceled<T>(token));
        public static ValueTask FromCanceled(CancellationToken token) => new ValueTask(Task.FromCanceled(token));
#if NETSTANDARD2_0
        public static ValueTask WriteBufferAsync(Stream stream, ReadOnlyMemory<byte> memory, CancellationToken token)
        {
            byte[] copy = memory.ToArray();
            return new ValueTask(stream.WriteAsync(copy, 0, copy.Length, token));
        }
#endif
#endif
        static class EmptyMap<K,V>
        {
            internal static readonly ReadOnlyDictionary<K,V> Value = new ReadOnlyDictionary<K,V>(new Dictionary<K,V>());
        }
        public static ReadOnlyDictionary<K,V> EmptyDictionary<K,V>() => EmptyMap<K,V>.Value;
        public static bool EqualWithComparer<T>(ReadOnlySpan<T> x, ReadOnlySpan<T> y, IEqualityComparer<T> comparer)
        {
            if (x.Length != y.Length) return false;
            comparer = comparer ?? EqualityComparer<T>.Default;
            for (int i = 0; i < x.Length; i++) if (!comparer.Equals(x[i], y[i])) return false;
            return true;
        }
        public static void Clear(Array array) => Array.Clear(array, 0, array.Length);
#if NETSTANDARD2_0
        public static void SplitPair<K,V>(ref KeyValuePair<K,V> pair, out K key, out V value)
        {
            key = pair.Key;
            value = pair.Value;
        }
#endif
    }
}
#endif
