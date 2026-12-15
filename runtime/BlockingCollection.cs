#if !WP7 && !NETSTANDARD2_0 && !NETSTANDARD2_1
using System.Collections.Generic;
using System.Threading;

namespace System.Collections.Concurrent
{
    // Bounded FIFO subset. Register outside the monitor so waiting for a
    // running cancellation callback during disposal cannot deadlock the queue.
    public class BlockingCollection<T> : IDisposable
    {
        readonly Queue<T> queue = new Queue<T>();
        readonly int capacity;
        bool closed, disposed;

        public BlockingCollection(int boundedCapacity)
        {
            if (boundedCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(boundedCapacity));
            capacity = boundedCapacity;
        }
        void CheckDisposed()
        {
            if (disposed) throw new ObjectDisposedException(GetType().FullName);
        }
        public bool IsCompleted
        {
            get { lock (queue) { CheckDisposed(); return closed && queue.Count == 0; } }
        }
        public void CompleteAdding()
        {
            lock (queue)
            {
                CheckDisposed();
                closed = true;
                Monitor.PulseAll(queue);
            }
        }
        public void Add(T item) => Enqueue(item, true);
        public bool TryAdd(T item) => Enqueue(item, false);
        bool Enqueue(T item, bool wait)
        {
            lock (queue)
            {
                while (true)
                {
                    CheckDisposed();
                    if (closed) throw new InvalidOperationException("Adding has completed.");
                    if (queue.Count < capacity) break;
                    if (!wait) return false;
                    Monitor.Wait(queue);
                }
                queue.Enqueue(item);
                Monitor.PulseAll(queue);
                return true;
            }
        }
        void Wake() { lock (queue) Monitor.PulseAll(queue); }
        public bool TryTake(out T item, int millisecondsTimeout, CancellationToken cancellationToken)
        {
            if (millisecondsTimeout < -1) throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
            item = default;
            int start = Environment.TickCount;
            using (cancellationToken.Register(Wake))
            lock (queue)
            {
                while (true)
                {
                    CheckDisposed();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (queue.Count != 0) break;
                    if (closed || millisecondsTimeout == 0) return false;
                    int remaining = millisecondsTimeout;
                    if (remaining > 0)
                    {
                        uint elapsed = unchecked((uint)(Environment.TickCount - start));
                        if (elapsed >= remaining) return false;
                        remaining -= (int)elapsed;
                    }
                    Monitor.Wait(queue, remaining);
                }
                item = queue.Dequeue();
                Monitor.PulseAll(queue);
                return true;
            }
        }
        public void Dispose()
        {
            lock (queue)
            {
                disposed = true;
                queue.Clear();
                Monitor.PulseAll(queue);
            }
        }
    }
}
#endif
