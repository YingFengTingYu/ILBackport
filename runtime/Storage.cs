using System;
using System.Collections.Generic;

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System
{
    public sealed class WeakReference<T> where T : class
    {
        readonly WeakReference weak;
        public WeakReference(T value) { weak = new WeakReference(value); }
        public bool TryGetTarget(out T target) { target = weak.Target as T; return target != null; }
        public void SetTarget(T value) => weak.Target = value;
    }
}
namespace System.Buffers
{
    public class ArrayPool<T>
    {
        public static ArrayPool<T> Shared { get; } = new ArrayPool<T>();
        readonly T[][] slots = new T[17][];
        public T[] Rent(int minimumLength)
        {
            if (minimumLength < 0) throw new ArgumentOutOfRangeException();
            int bucket = 0;
            while (bucket < slots.Length && (1 << bucket) < minimumLength) bucket++;
            if (bucket == slots.Length) return new T[minimumLength];
            T[] result;
            lock (slots)
            {
                result = slots[bucket];
                slots[bucket] = null;
            }
            return result ?? new T[1 << bucket];
        }
        public void Return(T[] array, bool clearArray = false)
        {
            if (array == null) throw new ArgumentNullException();
            if (array.Length == 0 || array.Length > 65536 || (array.Length & (array.Length - 1)) != 0) return;
            if (clearArray) Array.Clear(array, 0, array.Length);
            lock (slots) slots[Numerics.BitOperations.Log2((ulong)array.Length)] = array;
        }
    }
}
#if !NATIVE_SPANS
namespace ILBackport
{
    public static partial class Library
    {
        // All logical elements are initialized at the use site. Keep the rental
        // private to one method invocation, even when the initializer is in a loop.
        public static void RentInline<T>(ref T[] slot, int length)
        {
            if (slot == null) slot = BuffersForInline<T>.Pool.Rent(length);
        }
        public static void ClearInline<T>(T[] slot) => Array.Clear(slot, 0, slot.Length);
        public static void ReturnInline<T>(T[] slot)
        {
            if (slot != null) BuffersForInline<T>.Pool.Return(slot, true);
        }
        static class BuffersForInline<T>
        {
            internal static readonly System.Buffers.ArrayPool<T> Pool = new System.Buffers.ArrayPool<T>();
        }
    }
}
#endif
namespace System.Collections.ObjectModel
{
    public sealed class ReadOnlyDictionary<K,V> : IDictionary<K,V>
    {
        readonly IDictionary<K,V> source;
        public ReadOnlyDictionary(IDictionary<K,V> value) { source = value ?? throw new ArgumentNullException(); }
        public static ReadOnlyDictionary<K,V> Empty { get; } = new ReadOnlyDictionary<K,V>(new Dictionary<K,V>());
        public ICollection<K> Keys => source.Keys;
        public ICollection<V> Values => source.Values;
        public int Count => source.Count;
        public bool IsReadOnly => true;
        public V this[K key] { get => source[key]; set => throw new NotSupportedException(); }
        public bool ContainsKey(K key) => source.ContainsKey(key);
        public bool TryGetValue(K key, out V value) => source.TryGetValue(key, out value);
        public bool Contains(KeyValuePair<K,V> item) => source.Contains(item);
        public void CopyTo(KeyValuePair<K,V>[] items, int start) => source.CopyTo(items, start);
        public IEnumerator<KeyValuePair<K,V>> GetEnumerator() => source.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(K key, V value) => throw new NotSupportedException();
        public void Add(KeyValuePair<K,V> item) => throw new NotSupportedException();
        public bool Remove(K key) => throw new NotSupportedException();
        public bool Remove(KeyValuePair<K,V> item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
    }
}
#endif
#if WP7
namespace System.Diagnostics
{
    public sealed class Stopwatch
    {
        public static readonly long Frequency = 1000;
        static readonly object Sync = new object();
        static uint last;
        static long epoch;
        public static long GetTimestamp()
        {
            lock (Sync)
            {
                uint now = unchecked((uint)Environment.TickCount);
                if (now < last) epoch += 1L << 32;
                last = now;
                return epoch + now;
            }
        }
    }
}
#endif
#if !STANDARD_TIME
namespace System
{
    public abstract class TimeProvider
    {
        sealed class Clock : TimeProvider { }
        public static TimeProvider System { get; } = new Clock();
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
        public virtual Threading.ITimer CreateTimer(Threading.TimerCallback callback, object state,
            TimeSpan dueTime, TimeSpan period) => new ILBackport.ClockTimer(callback, state, dueTime, period);
#endif
        public virtual long TimestampFrequency => Diagnostics.Stopwatch.Frequency;
        public virtual long GetTimestamp() => Diagnostics.Stopwatch.GetTimestamp();
        public TimeSpan GetElapsedTime(long start) => GetElapsedTime(start, GetTimestamp());
        public TimeSpan GetElapsedTime(long start, long end) =>
            TimeSpan.FromTicks((long)((end - start) * ((double)TimeSpan.TicksPerSecond / TimestampFrequency)));
    }
}
#endif
