#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace System.Threading
{
#if WP7
    public class SemaphoreFullException : SystemException { }
#endif
    public sealed class SemaphoreSlim : IDisposable
    {
        readonly LinkedList<TaskCompletionSource<bool>> queue = new LinkedList<TaskCompletionSource<bool>>();
        readonly int maximum;
        int available;
        bool disposed;
        public SemaphoreSlim(int initial) : this(initial, int.MaxValue) { }
        public SemaphoreSlim(int initial, int max)
        {
            if (max <= 0) throw new ArgumentOutOfRangeException(nameof(max));
            if (initial < 0 || initial > max) throw new ArgumentOutOfRangeException(nameof(initial));
            available = initial;
            maximum = max;
        }
        public int CurrentCount { get { lock (queue) return available; } }
        public Task WaitAsync() => WaitAsync(default);
        public Task WaitAsync(CancellationToken cancellation)
        {
            TaskCompletionSource<bool> waiter;
            LinkedListNode<TaskCompletionSource<bool>> entry;
            lock (queue)
            {
                if (disposed) throw new ObjectDisposedException(nameof(SemaphoreSlim));
                if (cancellation.IsCancellationRequested) return Task.FromCanceled(cancellation);
                if (available > 0) { available--; return Task.CompletedTask; }
                waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                entry = queue.AddLast(waiter);
            }
            if (cancellation.CanBeCanceled)
            {
                var registration = cancellation.Register(() =>
                {
                    lock (queue)
                    {
                        if (entry.List == null) return;
                        queue.Remove(entry);
                    }
                    waiter.TrySetCanceled(cancellation);
                });
                waiter.Task.Continue(() => registration.Unregister());
            }
            return waiter.Task;
        }
        public int Release()
        {
            TaskCompletionSource<bool> waiter;
            lock (queue)
            {
                if (disposed) throw new ObjectDisposedException(nameof(SemaphoreSlim));
                if (queue.Count == 0)
                {
                    if (available == maximum) throw new SemaphoreFullException();
                    return available++;
                }
                waiter = queue.First.Value;
                queue.RemoveFirst();
            }
            waiter.SetResult(true);
            return 0;
        }
        public void Dispose()
        {
            lock (queue) disposed = true;
        }
    }
}

namespace System.Threading.Tasks
{
    public class ParallelOptions
    {
        public CancellationToken CancellationToken { get; set; }
        int limit = -1;
        public int MaxDegreeOfParallelism
        {
            get => limit;
            set
            {
                if (value == 0 || value < -1) throw new ArgumentOutOfRangeException(nameof(value));
                limit = value;
            }
        }
    }

    public static class Parallel
    {
        public static Task ForEachAsync<T>(IEnumerable<T> items, ParallelOptions options,
            Func<T,CancellationToken,ValueTask> body)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (body == null) throw new ArgumentNullException(nameof(body));
            var external = options.CancellationToken;
            if (external.IsCancellationRequested) return Task.FromCanceled(external);
            int limit = options.MaxDegreeOfParallelism == -1 ? Environment.ProcessorCount : options.MaxDegreeOfParallelism;
            IEnumerator<T> source;
            try { source = items.GetEnumerator(); }
            catch (Exception e) { return Task.FromException(e); }
            var result = new TaskCompletionSource<bool>();
            var stop = new CancellationTokenSource();
            var registration = external.Register(stop.Cancel);
            object gate = new object();
            int started = 1, running = 1;
            bool exhausted = false;
            Exception failure = null;
            void Start() => ThreadPool.QueueUserWorkItem(_ => { Worker().Continue(Finish); });
            void Finish()
            {
                if (Interlocked.Decrement(ref running) != 0) return;
                try { source.Dispose(); }
                catch (Exception e) { if (failure == null) failure = e; }
                registration.Dispose();
                stop.Dispose();
                if (external.IsCancellationRequested) result.TrySetCanceled(external);
                else if (failure != null) result.TrySetException(failure);
                else result.SetResult(true);
            }
            async Task Worker()
            {
                bool launched = false;
                try
                {
                    while (true)
                    {
                        T current;
                        lock (gate)
                        {
                            if (exhausted || stop.IsCancellationRequested) break;
                            if (!source.MoveNext()) { exhausted = true; break; }
                            current = source.Current;
                            if (!launched && started < limit)
                            {
                                launched = true;
                                started++;
                                Interlocked.Increment(ref running);
                                Start();
                            }
                        }
                        await body(current, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e)
                {
                    lock (gate) { if (failure == null) failure = e; exhausted = true; }
                    try { stop.Cancel(); } catch (AggregateException) { /* retain the original fault */ }
                }
            }
            Start();
            return result.Task;
        }
    }
}
#endif
