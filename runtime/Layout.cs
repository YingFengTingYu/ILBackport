#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace System
{
    public delegate void Action<in A, in B, in C, in D, in E>(A a, B b, C c, D d, E e);
#if WP7
    public enum MidpointRounding { ToEven, AwayFromZero }
#endif
}

namespace System.Collections.Generic
{
    // The layout engine uses identity semantics for owners. CLR 2 has no
    // contravariant IEqualityComparer, so the rewritten calls use a typed instance.
    public sealed class IdentityComparer<T> : IEqualityComparer<T>
    {
        public static readonly IdentityComparer<T> Instance = new IdentityComparer<T>();
        public bool Equals(T a, T b) => ReferenceEquals(a, b);
        public int GetHashCode(T item) => RuntimeHelpers.GetHashCode(item);
    }
    public sealed class SortedSet<T>
    {
        readonly List<T> items = new List<T>();
        public void Clear() => items.Clear();
        public bool Add(T item)
        {
            int i = 0, end = items.Count;
            while (i < end)
            {
                int mid = (i + end) >> 1;
                int cmp = Comparer<T>.Default.Compare(items[mid], item);
                if (cmp == 0) return false;
                if (cmp < 0) i = mid + 1; else end = mid;
            }
            items.Insert(i, item);
            return true;
        }
        public Enumerator GetEnumerator() => new Enumerator(items);
        public struct Enumerator : IDisposable
        {
            List<T>.Enumerator current;
            internal Enumerator(List<T> items) => current = items.GetEnumerator();
            public T Current => current.Current;
            public bool MoveNext() => current.MoveNext();
            public void Dispose() => current.Dispose();
        }
    }
}
namespace System.Collections.Frozen
{
    public static class FrozenDictionary
    {
        public static FrozenDictionary<K,V> ToFrozenDictionary<K,V>(IEnumerable<KeyValuePair<K,V>> source, IEqualityComparer<K> comparer)
            => new FrozenDictionary<K,V>(source, comparer);
    }
    public sealed class FrozenDictionary<K,V> : IDictionary<K,V>
    {
        readonly Dictionary<K,V> data;
        internal FrozenDictionary(IEnumerable<KeyValuePair<K,V>> source, IEqualityComparer<K> comparer)
        {
            data = new Dictionary<K,V>(comparer);
            foreach (var item in source) data[item.Key] = item.Value;
        }
        public int Count => data.Count;
        public ICollection<K> Keys => data.Keys;
        public ICollection<V> Values => data.Values;
        public V this[K k] { get => data[k]; set => throw new NotSupportedException(); }
        public bool ContainsKey(K key) => data.ContainsKey(key);
        public bool TryGetValue(K key, out V value) => data.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<K,V>> GetEnumerator() => data.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsReadOnly => true;
        public bool Contains(KeyValuePair<K,V> item) => ((ICollection<KeyValuePair<K,V>>)data).Contains(item);
        public void CopyTo(KeyValuePair<K,V>[] array, int first) => ((ICollection<KeyValuePair<K,V>>)data).CopyTo(array, first);
        public void Add(K key, V value) => throw new NotSupportedException();
        public void Add(KeyValuePair<K,V> item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Remove(K key) => throw new NotSupportedException();
        public bool Remove(KeyValuePair<K,V> item) => throw new NotSupportedException();
    }
}
namespace ILBackport
{
    public static partial class Library
    {
        public static string Concat(IEnumerable<string> values)
        {
            if (values == null) throw new ArgumentNullException("values");
            var result = new System.Text.StringBuilder();
            foreach (string value in values) result.Append(value);
            return result.ToString();
        }
        public static int ListIndexOf<T>(IList<T> list, T item)
        {
            for (int i = 0; i < list.Count; i++)
                if (EqualityComparer<T>.Default.Equals(list[i], item)) return i;
            return -1;
        }
        public static bool ListContains<T>(IList<T> list, T item) => ListIndexOf(list, item) >= 0;
        public static void ListCopyTo<T>(IList<T> list, T[] array, int index)
        {
            if (array == null) throw new ArgumentNullException("array");
            if (index < 0) throw new ArgumentOutOfRangeException("index");
            if (array.Length - index < list.Count) throw new ArgumentException("Not enough space");
            for (int i = 0; i < list.Count; i++) array[index++] = list[i];
        }
        public static IEqualityComparer<T> Identity<T>() => IdentityComparer<T>.Instance;
        public static IEqualityComparer<T> NarrowComparer<T>(IEqualityComparer<object> comparer) where T : class
        {
            if (comparer == null) return null;
            if (comparer is IEqualityComparer<T> typed) return typed;
#if !WP7
            if (ReferenceEquals(comparer, ReferenceEqualityComparer.Instance)) return Identity<T>();
#endif
            return new ObjectComparer<T>(comparer);
        }
        sealed class ObjectComparer<T>(IEqualityComparer<object> inner) : IEqualityComparer<T> where T : class
        {
            public bool Equals(T x, T y) => inner.Equals(x, y);
            public int GetHashCode(T value) => inner.GetHashCode(value);
        }
        public static void SplitPair<K,V>(ref KeyValuePair<K,V> pair, out K key, out V value)
        {
            key = pair.Key;
            value = pair.Value;
        }
        public static bool Remove<K,V>(Dictionary<K,V> source, K key, out V value) =>
            source.TryGetValue(key, out value) && source.Remove(key);
        public static IEnumerable<K> DictionaryKeys<K,V>(IDictionary<K,V> source) => source.Keys;
        public static Dictionary<K,V> ToDictionary<K,V>(IEnumerable<KeyValuePair<K,V>> source)
        {
            var result = new Dictionary<K,V>();
            foreach (var pair in source) result.Add(pair.Key, pair.Value);
            return result;
        }
        public static T[] GetSubArray<T>(T[] array, Range range)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            int start = range.Start.GetOffset(array.Length), end = range.End.GetOffset(array.Length);
            if (start < 0 || end < start || end > array.Length) throw new ArgumentOutOfRangeException(nameof(range));
            var items = new T[end - start];
            Array.Copy(array, start, items, 0, items.Length);
            return items;
        }
        public static string Format(string format, ReadOnlySpan<object> args) => string.Format(format, args.ToArray());
        public static double Hypot(double x, double y)
        {
            x = Math.Abs(x); y = Math.Abs(y);
            if (double.IsInfinity(x) || double.IsInfinity(y)) return double.PositiveInfinity;
            double m = Math.Max(x, y);
            if (m == 0) return 0;
            double r = Math.Min(x, y) / m;
            return m * Math.Sqrt(1 + r * r);
        }
        public static float Hypot(float x, float y) => (float)Hypot((double)x, y);
        public static void Clear(Array items) => Array.Clear(items, 0, items.Length);
#if WP7
        public static int FindIndex<T>(T[] items, Predicate<T> match)
        {
            if (items == null || match == null) throw new ArgumentNullException();
            for (int i = 0; i < items.Length; i++) if (match(items[i])) return i;
            return -1;
        }
#endif
    }
}
#endif
