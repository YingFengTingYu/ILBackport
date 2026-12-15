#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7
using System;
using System.Collections.Generic;

// Nonblocking operations on bounded, single-process queues. Do not expose
// async completion or waiting APIs until their contracts can be honored.
namespace System.Threading.Channels
{
    public static class Channel
    {
        public static Channel<T> CreateBounded<T>(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            return new BoundedChannel<T>(capacity);
        }
    }

    public abstract class Channel<TWrite, TRead>
    {
        public ChannelReader<TRead> Reader { get; protected set; }
        public ChannelWriter<TWrite> Writer { get; protected set; }
    }
    public abstract class Channel<T> : Channel<T,T> { }
    public abstract class ChannelReader<T> { public abstract bool TryRead(out T value); }
    public abstract class ChannelWriter<T>
    {
        public abstract bool TryWrite(T value);
        public abstract bool TryComplete(Exception error = null);
    }

    sealed class BoundedChannel<T> : Channel<T>
    {
        readonly Queue<T> items = new Queue<T>();
        readonly int capacity;
        bool closed;

        public BoundedChannel(int capacity)
        {
            this.capacity = capacity;
            Reader = new Source(this);
            Writer = new Sink(this);
        }

        sealed class Source(BoundedChannel<T> queue) : ChannelReader<T>
        {
            public override bool TryRead(out T value)
            {
                lock (queue.items)
                {
                    if (queue.items.Count == 0) { value = default; return false; }
                    value = queue.items.Dequeue();
                    return true;
                }
            }
        }

        sealed class Sink(BoundedChannel<T> queue) : ChannelWriter<T>
        {
            public override bool TryWrite(T value)
            {
                lock (queue.items)
                {
                    if (queue.closed || queue.items.Count >= queue.capacity) return false;
                    queue.items.Enqueue(value);
                    return true;
                }
            }
            public override bool TryComplete(Exception error)
            {
                lock (queue.items)
                {
                    if (queue.closed) return false;
                    queue.closed = true;
                    return true;
                }
            }
        }
    }
}
#endif
