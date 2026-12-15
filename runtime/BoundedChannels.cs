#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Bounded queues with nonblocking writes and cancellable readiness waits.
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
    public abstract class ChannelReader<T>
    {
        public abstract bool TryRead(out T value);
        public abstract ValueTask<bool> WaitToReadAsync(CancellationToken token = default);
    }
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
        Exception error;
        readonly List<Waiter> readers = new List<Waiter>();
        sealed class Waiter
        {
            internal readonly TaskCompletionSource<bool> Ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal CancellationTokenRegistration Registration;
        }
        void WakeReaders()
        {
            foreach (var waiter in readers)
            {
                waiter.Registration.Unregister();
                if (error != null) waiter.Ready.TrySetException(error);
                else waiter.Ready.TrySetResult(!closed);
            }
            readers.Clear();
        }

        public BoundedChannel(int capacity)
        {
            this.capacity = capacity;
            Reader = new Source(this);
            Writer = new Sink(this);
        }

        sealed class Source(BoundedChannel<T> queue) : ChannelReader<T>
        {
            public override ValueTask<bool> WaitToReadAsync(CancellationToken token)
            {
                lock (queue.items)
                {
                    if (token.IsCancellationRequested) return new ValueTask<bool>(Task.FromCanceled<bool>(token));
                    if (queue.items.Count != 0) return new ValueTask<bool>(true);
                    if (queue.closed) return queue.error == null ? new ValueTask<bool>(false)
                        : new ValueTask<bool>(Task.FromException<bool>(queue.error));
                    var waiter = new Waiter();
                    queue.readers.Add(waiter);
                    if (token.CanBeCanceled)
                        waiter.Registration = token.Register(() =>
                        {
                            lock (queue.items)
                                if (queue.readers.Remove(waiter)) waiter.Ready.TrySetCanceled(token);
                        });
                    return new ValueTask<bool>(waiter.Ready.Task);
                }
            }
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
                    queue.WakeReaders();
                    return true;
                }
            }
            public override bool TryComplete(Exception error)
            {
                lock (queue.items)
                {
                    if (queue.closed) return false;
                    queue.closed = true;
                    queue.error = error;
                    queue.WakeReaders();
                    return true;
                }
            }
        }
    }
}
#endif
