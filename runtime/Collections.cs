using System;
using System.Collections;
using System.Collections.Generic;

#if !NETSTANDARD2_1
namespace System
{
    public struct HashCode
    {
        int hash;
        public void Add<T>(T item) => Add(item, null);
        public void Add<T>(T item, IEqualityComparer<T> comparer)
        {
            int x = item == null ? 0 : (comparer ?? EqualityComparer<T>.Default).GetHashCode(item);
            hash = unchecked((hash * 16777619) ^ x);
        }
        public int ToHashCode() => hash;
        public static int Combine<T0>(T0 v0)
        {
            HashCode code = default;
            code.Add(v0);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1>(T0 v0, T1 v1)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2>(T0 v0, T1 v1, T2 v2)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2, T3>(T0 v0, T1 v1, T2 v2, T3 v3)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2); code.Add(v3);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2, T3, T4>(T0 v0, T1 v1, T2 v2, T3 v3, T4 v4)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2); code.Add(v3); code.Add(v4);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2, T3, T4, T5>(T0 v0, T1 v1, T2 v2, T3 v3, T4 v4, T5 v5)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2); code.Add(v3); code.Add(v4); code.Add(v5);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2, T3, T4, T5, T6>(T0 v0, T1 v1, T2 v2, T3 v3, T4 v4, T5 v5, T6 v6)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2); code.Add(v3); code.Add(v4); code.Add(v5); code.Add(v6);
            return code.ToHashCode();
        }
        public static int Combine<T0, T1, T2, T3, T4, T5, T6, T7>(T0 v0, T1 v1, T2 v2, T3 v3, T4 v4, T5 v5, T6 v6, T7 v7)
        {
            HashCode code = default;
            code.Add(v0); code.Add(v1); code.Add(v2); code.Add(v3); code.Add(v4); code.Add(v5); code.Add(v6); code.Add(v7);
            return code.ToHashCode();
        }
    }
}

#endif
namespace System.Threading
{
    public sealed class Lock
    {
        readonly object gate = new object();
        public Scope EnterScope() { Monitor.Enter(gate); return new Scope(gate); }
        public struct Scope
        {
            object held;
            internal Scope(object gate) { held = gate; }
            public void Dispose()
            {
                if (held == null) return;
                Monitor.Exit(held);
                held = null;
            }
        }
    }
}

#if WP7
namespace System.Collections.Generic
{
    public sealed class HashSet<T> : ICollection<T>
    {
        readonly Dictionary<T, byte> items;
        bool hasNull;
        public HashSet() : this((IEqualityComparer<T>)null) { }
        public HashSet(IEqualityComparer<T> comparer) { items = new Dictionary<T, byte>(comparer); }
        public HashSet(int capacity) { items = new Dictionary<T, byte>(capacity); }
        public HashSet(IEnumerable<T> source) : this(source, null) { }
        public HashSet(IEnumerable<T> source, IEqualityComparer<T> comparer) : this(comparer)
        {
            foreach (T item in source) Add(item);
        }
        public int Count => items.Count + (hasNull ? 1 : 0);
        bool ICollection<T>.IsReadOnly => false;
        public bool Add(T item)
        {
            if (Contains(item)) return false;
            if (item == null) hasNull = true;
            else items.Add(item, 0);
            return true;
        }
        void ICollection<T>.Add(T item) => Add(item);
        public void Clear() { items.Clear(); hasNull = false; }
        public bool Contains(T item) => item == null ? hasNull : items.ContainsKey(item);
        public bool Remove(T item)
        {
            if (item != null) return items.Remove(item);
            bool result = hasNull;
            hasNull = false;
            return result;
        }
        public int RemoveWhere(Predicate<T> test)
        {
            if (test == null) throw new ArgumentNullException();
            var remove = new List<T>();
            foreach (T item in this) if (test(item)) remove.Add(item);
            foreach (T item in remove) Remove(item);
            return remove.Count;
        }
        public bool SetEquals(IEnumerable<T> source)
        {
            var other = new HashSet<T>(source, items.Comparer);
            if (Count != other.Count) return false;
            foreach (T item in other) if (!Contains(item)) return false;
            return true;
        }
        public void CopyTo(T[] dest, int start)
        {
            if (start < 0 || start > dest.Length - Count) throw new ArgumentOutOfRangeException();
            foreach (T item in this) dest[start++] = item;
        }
        public Enumerator GetEnumerator() => new Enumerator(this);
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public struct Enumerator : IEnumerator<T>
        {
            Dictionary<T, byte>.KeyCollection.Enumerator keys;
            bool pending, atNull;
            internal Enumerator(HashSet<T> set)
            {
                keys = set.items.Keys.GetEnumerator();
                pending = set.hasNull;
                atNull = false;
            }
            public T Current => atNull ? default : keys.Current;
            object IEnumerator.Current => Current;
            public bool MoveNext()
            {
                atNull = pending;
                pending = false;
                return atNull || keys.MoveNext();
            }
            void IEnumerator.Reset() => throw new NotSupportedException();
            public void Dispose() => keys.Dispose();
        }
    }
}
#endif
