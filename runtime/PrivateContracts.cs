#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System.Collections.Generic;
using System.Threading;

namespace ILBackport
{
    public interface IReadOnlyCollection<T> : IEnumerable<T> { int Count { get; } }
    public interface IReadOnlyList<T> : IReadOnlyCollection<T> { T this[int index] { get; } }
    public interface IReadOnlyDictionary<K,V> : IReadOnlyCollection<KeyValuePair<K,V>>
    {
        V this[K key] { get; }
        IEnumerable<K> Keys { get; }
        IEnumerable<V> Values { get; }
        bool ContainsKey(K key);
        bool TryGetValue(K key, out V value);
    }

    public sealed class OwnedMonitor
    {
        volatile Thread owner;
        int depth;
        public static bool IsEntered(object obj) => ((OwnedMonitor)obj).owner == Thread.CurrentThread;
        public static void Enter(object obj)
        {
            var gate = (OwnedMonitor)obj;
            Monitor.Enter(gate);
            gate.owner = Thread.CurrentThread;
            gate.depth++;
        }
        public static void Exit(object obj)
        {
            var gate = (OwnedMonitor)obj;
            // Let the runtime raise its own synchronization exception. Phone
            // assemblies cannot construct SynchronizationLockException.
            if (!IsEntered(gate)) { Monitor.Exit(gate); return; }
            if (--gate.depth == 0) gate.owner = null;
            Monitor.Exit(gate);
        }
    }
}
#endif
