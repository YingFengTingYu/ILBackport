#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections;
using System.Collections.Generic;

namespace ILBackport
{
    // ArraySegment<T> on CLR 2 is a value with no collection interfaces.
    // Keep the same range and backing store when an API needs a list.
    internal sealed class SegmentList<T> : IList<T>
    {
        readonly T[] array;
        readonly int offset;
        public SegmentList(ArraySegment<T> range)
        {
            array = range.Array;
            offset = range.Offset;
            Count = range.Count;
        }
        public int Count { get; }
        public bool IsReadOnly => true;
        int At(int index)
        {
            if (array == null) throw new InvalidOperationException();
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return offset + index;
        }
        public T this[int index]
        {
            get => array[At(index)];
            set => array[At(index)] = value;
        }
        public void CopyTo(T[] dest, int index) => Array.Copy(array, offset, dest, index, Count);
        public int IndexOf(T item)
        {
            for (int i = 0; i < Count; i++)
                if (EqualityComparer<T>.Default.Equals(array[offset + i], item)) return i;
            return -1;
        }
        public bool Contains(T item) => IndexOf(item) >= 0;
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return array[offset + i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(T item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, T item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public bool Remove(T item) => throw new NotSupportedException();
    }
}
#endif
