#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;

namespace System
{
    public class AggregateException : Exception
    {
        public ReadOnlyCollection<Exception> InnerExceptions { get; }
        public AggregateException(IEnumerable<Exception> errors) : this("One or more errors occurred.", errors) { }
        public AggregateException(params Exception[] errors) : this("One or more errors occurred.", errors) { }
        public AggregateException(string message, IEnumerable<Exception> errors) : this(message, new List<Exception>(errors).ToArray()) { }
        public AggregateException(string message, params Exception[] errors) : base(message, errors.Length == 0 ? null : errors[0])
        {
            var copy = new List<Exception>(errors);
            if (copy.Contains(null)) throw new ArgumentException();
            InnerExceptions = new ReadOnlyCollection<Exception>(copy);
        }
    }
}

namespace ILBackport
{
    // The key owns the values. A value pointing back at its key cannot make
    // the key live via the table. Dead tables are swept on the next access.
    public interface IAssociationKey { Associations GetAssociations(); }
    public sealed class Associations
    {
        sealed class Entry
        {
            internal WeakReference Table;
            internal object Value;
        }
        readonly List<Entry> entries = new List<Entry>();
        public static Associations Get(ref Associations slot)
        {
            var current = Interlocked.CompareExchange(ref slot, null, null);
            if (current != null) return current;
            var fresh = new Associations();
            return Interlocked.CompareExchange(ref slot, fresh, null) ?? fresh;
        }
        int Find(object table)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                object candidate = entries[i].Table.Target;
                if (candidate == null) entries.RemoveAt(i);
                else if (ReferenceEquals(candidate, table)) return i;
            }
            return -1;
        }
        internal void Add(object table, object value)
        {
            lock (entries)
            {
                if (Find(table) >= 0) throw new ArgumentException();
                entries.Add(new Entry { Table = new WeakReference(table), Value = value });
            }
        }
        internal bool Get(object table, bool remove, out object value)
        {
            lock (entries)
            {
                int index = Find(table);
                value = index < 0 ? null : entries[index].Value;
                if (remove && index >= 0) entries.RemoveAt(index);
                return index >= 0;
            }
        }
    }
}

namespace System.Runtime.CompilerServices
{
    public sealed class ConditionalWeakTable<K,V> where K : class, ILBackport.IAssociationKey where V : class
    {
        static ILBackport.Associations Items(K key) =>
            key == null ? throw new ArgumentNullException() : key.GetAssociations();
        public void AddOrUpdate(K key, V value)
        {
            var items = Items(key);
            lock (items) { items.Get(this, true, out _); items.Add(this, value); }
        }
        public void Add(K key, V value) => Items(key).Add(this, value);
        public bool Remove(K key) => Items(key).Get(this, true, out _);
        public bool TryGetValue(K key, out V value)
        {
            bool found = Items(key).Get(this, false, out object item);
            value = (V)item;
            return found;
        }
    }
}
#endif
