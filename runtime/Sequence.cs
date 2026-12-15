#if WP7
using System;
using System.Collections;
using System.Collections.Generic;

namespace ILBackport
{
    // The phone sandbox does not permit access to List<T>._items.
    public sealed class Sequence<T> : IList<T>
    {
        T[] items;
        int version;
        public Sequence() : this(0) { }
        public Sequence(int capacity) { items = new T[capacity]; }
        public Sequence(IEnumerable<T> source) : this() { AddRange(source); }
        public int Count { get; private set; }
        public bool IsReadOnly => false;
        public int Capacity
        {
            get => items.Length;
            set
            {
                if (value < Count) throw new ArgumentOutOfRangeException();
                if (value != items.Length) Array.Resize(ref items, value);
            }
        }
        public T this[int i]
        {
            get { Check(i); return items[i]; }
            set { Check(i); items[i] = value; version++; }
        }
        void Check(int i) { if ((uint)i >= (uint)Count) throw new ArgumentOutOfRangeException(); }
        internal Span<T> View() => new Span<T>(items, 0, Count);
        public int EnsureCapacity(int capacity)
        {
            if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (capacity > Capacity)
            {
                int size = Capacity == 0 ? 4 : (int)Math.Min(int.MaxValue, (long)Capacity * 2);
                Capacity = Math.Max(capacity, size);
            }
            return Capacity;
        }
        internal void Resize(int n)
        {
            EnsureCapacity(n);
            if (n < Count) Array.Clear(items, n, Count - n);
            Count = n;
            version++;
        }
        public void Clear() => Resize(0);
        public void Add(T item) { Resize(checked(Count + 1)); items[Count - 1] = item; }
        public void AddRange(IEnumerable<T> source)
        {
            if (source == null) throw new ArgumentNullException();
            if (source == this) source = ToArray();
            foreach (T item in source) Add(item);
        }
        public int IndexOf(T item) => Array.IndexOf(items, item, 0, Count);
        public int IndexOf(T item, int index, int count)
        {
            if ((uint)index > (uint)Count || (uint)count > (uint)(Count - index)) throw new ArgumentOutOfRangeException();
            for (int i = index; i < index + count; i++) if (EqualityComparer<T>.Default.Equals(items[i], item)) return i;
            return -1;
        }
        public int FindIndex(Predicate<T> match) => FindIndex(0, Count, match);
        public int FindIndex(int index, Predicate<T> match) => FindIndex(index, Count - index, match);
        public int FindIndex(int index, int count, Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            if ((uint)index > (uint)Count || (uint)count > (uint)(Count - index)) throw new ArgumentOutOfRangeException();
            for (int i = index; i < index + count; i++) if (match(items[i])) return i;
            return -1;
        }
        public int BinarySearch(T item) => Array.BinarySearch(items, 0, Count, item, Comparer<T>.Default);
        public int FindLastIndex(int index, int count, Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            if ((Count == 0 ? index != -1 : (uint)index >= Count) || count < 0 || count > index + 1)
                throw new ArgumentOutOfRangeException();
            for (int i = index; i > index - count; i--) if (match(items[i])) return i;
            return -1;
        }
        public int FindLastIndex(Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            for (int i = Count - 1; i >= 0; i--) if (match(items[i])) return i;
            return -1;
        }
        public T Find(Predicate<T> match)
        {
            int i = FindIndex(match);
            return i < 0 ? default : items[i];
        }
        public bool Exists(Predicate<T> match) => FindIndex(match) >= 0;
        public int RemoveAll(Predicate<T> match)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            int end = 0;
            for (int i = 0; i < Count; i++)
                if (!match(items[i])) items[end++] = items[i];
            int removed = Count - end;
            if (removed != 0) Resize(end);
            return removed;
        }
        public System.Collections.ObjectModel.ReadOnlyCollection<T> AsReadOnly() =>
            new System.Collections.ObjectModel.ReadOnlyCollection<T>(this);
        public bool Contains(T item) => IndexOf(item) >= 0;
        public void InsertRange(int index, IEnumerable<T> source)
        {
            if ((uint)index > (uint)Count) throw new ArgumentOutOfRangeException();
            var copy = new List<T>(source).ToArray();
            Resize(checked(Count + copy.Length));
            Array.Copy(items, index, items, index + copy.Length, Count - index - copy.Length);
            Array.Copy(copy, 0, items, index, copy.Length);
        }
        public void Insert(int index, T item)
        {
            if ((uint)index > (uint)Count) throw new ArgumentOutOfRangeException();
            Resize(checked(Count + 1));
            Array.Copy(items, index, items, index + 1, Count - 1 - index);
            items[index] = item;
        }
        public bool Remove(T item)
        {
            int index = IndexOf(item);
            if (index < 0) return false;
            RemoveAt(index);
            return true;
        }
        public Sequence<T> GetRange(int index, int count)
        {
            if (count < 0 || index < 0 || index > Count - count) throw new ArgumentOutOfRangeException();
            var copy = new Sequence<T>(count);
            copy.Resize(count);
            Array.Copy(items, index, copy.items, 0, count);
            return copy;
        }
        public void RemoveAt(int index) => RemoveRange(index, 1);
        public void RemoveRange(int index, int count)
        {
            if (count < 0 || index < 0 || index > Count - count) throw new ArgumentOutOfRangeException();
            Array.Copy(items, index + count, items, index, Count - index - count);
            Resize(Count - count);
        }
        public void CopyTo(T[] array, int index) => Array.Copy(items, 0, array, index, Count);
        public void CopyTo(T[] array) => CopyTo(array, 0);
        public T[] ToArray() => View().ToArray();
        public void Reverse() { Array.Reverse(items, 0, Count); version++; }
        public void Sort() { Array.Sort(items, 0, Count); version++; }
        public void Sort(IComparer<T> comparer) { Array.Sort(items, 0, Count, comparer); version++; }
        public void Sort(Comparison<T> comparison)
        {
            if (comparison == null) throw new ArgumentNullException(nameof(comparison));
            Sort(new ComparisonAdapter(comparison));
        }
        sealed class ComparisonAdapter : IComparer<T>
        {
            readonly Comparison<T> comparison;
            public ComparisonAdapter(Comparison<T> comparison) { this.comparison = comparison; }
            public int Compare(T x, T y) => comparison(x, y);
        }
        public Enumerator GetEnumerator() => new Enumerator(this);
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public struct Enumerator : IEnumerator<T>
        {
            readonly Sequence<T> list;
            readonly int version;
            int index;
            internal Enumerator(Sequence<T> list) { this.list = list; version = list.version; index = -1; }
            public T Current => list[index];
            object IEnumerator.Current => Current;
            public bool MoveNext()
            {
                if (version != list.version) throw new InvalidOperationException();
                return ++index < list.Count;
            }
            public void Reset() { index = -1; }
            public void Dispose() { }
        }
    }
    public static partial class Library
    {
        public static T[] FindAll<T>(T[] array, Predicate<T> match)
        {
            if (array == null) throw new ArgumentNullException(nameof(array));
            if (match == null) throw new ArgumentNullException(nameof(match));
            var results = new List<T>();
            foreach (T item in array) if (match(item)) results.Add(item);
            return results.ToArray();
        }
    }
}
#endif
