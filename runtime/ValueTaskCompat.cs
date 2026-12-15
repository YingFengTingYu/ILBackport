#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Threading;
using System.Threading.Tasks;

namespace System.Runtime.CompilerServices
{
    public struct ConfiguredValueTaskAwaitable
    {
        readonly ConfiguredTaskAwaitable source;
        internal ConfiguredValueTaskAwaitable(ValueTask task, bool capture) { source = task.AsTask().ConfigureAwait(capture); }
        public ConfiguredValueTaskAwaiter GetAwaiter() => new ConfiguredValueTaskAwaiter(source.GetAwaiter());
        public struct ConfiguredValueTaskAwaiter : ICriticalNotifyCompletion
        {
            readonly ConfiguredTaskAwaitable.ConfiguredTaskAwaiter awaiter;
            internal ConfiguredValueTaskAwaiter(ConfiguredTaskAwaitable.ConfiguredTaskAwaiter awaiter) { this.awaiter = awaiter; }
            public bool IsCompleted => awaiter.IsCompleted;
            public void GetResult() => awaiter.GetResult();
            public void OnCompleted(Action callback) => awaiter.OnCompleted(callback);
            public void UnsafeOnCompleted(Action callback) => awaiter.UnsafeOnCompleted(callback);
        }
    }

    public struct AsyncValueTaskMethodBuilder
    {
        AsyncTaskMethodBuilder inner;
        public static AsyncValueTaskMethodBuilder Create() =>
            new AsyncValueTaskMethodBuilder { inner = AsyncTaskMethodBuilder.Create() };
        public ValueTask Task => new ValueTask(inner.Task);
        public void Start<S>(ref S state) where S : IAsyncStateMachine => inner.Start(ref state);
        public void SetStateMachine(IAsyncStateMachine state) => inner.SetStateMachine(state);
        public void SetResult() => inner.SetResult();
        public void SetException(Exception error) => inner.SetException(error);
        public void AwaitOnCompleted<A, S>(ref A awaiter, ref S state) where A : INotifyCompletion where S : IAsyncStateMachine =>
            inner.AwaitOnCompleted(ref awaiter, ref state);
        public void AwaitUnsafeOnCompleted<A, S>(ref A awaiter, ref S state) where A : ICriticalNotifyCompletion where S : IAsyncStateMachine =>
            inner.AwaitUnsafeOnCompleted(ref awaiter, ref state);
    }

    public struct ConfiguredValueTaskAwaitable<T>
    {
        readonly ConfiguredTaskAwaitable<T> source;
        internal ConfiguredValueTaskAwaitable(ValueTask<T> task, bool capture) { source = task.AsTask().ConfigureAwait(capture); }
        public ConfiguredValueTaskAwaiter GetAwaiter() => new ConfiguredValueTaskAwaiter(source.GetAwaiter());
        public struct ConfiguredValueTaskAwaiter : ICriticalNotifyCompletion
        {
            readonly ConfiguredTaskAwaitable<T>.ConfiguredTaskAwaiter awaiter;
            internal ConfiguredValueTaskAwaiter(ConfiguredTaskAwaitable<T>.ConfiguredTaskAwaiter awaiter) { this.awaiter = awaiter; }
            public bool IsCompleted => awaiter.IsCompleted;
            public T GetResult() => awaiter.GetResult();
            public void OnCompleted(Action callback) => awaiter.OnCompleted(callback);
            public void UnsafeOnCompleted(Action callback) => awaiter.UnsafeOnCompleted(callback);
        }
    }

    public struct AsyncValueTaskMethodBuilder<T>
    {
        AsyncTaskMethodBuilder<T> inner;
        public static AsyncValueTaskMethodBuilder<T> Create() =>
            new AsyncValueTaskMethodBuilder<T> { inner = AsyncTaskMethodBuilder<T>.Create() };
        public ValueTask<T> Task => new ValueTask<T>(inner.Task);
        public void Start<S>(ref S state) where S : IAsyncStateMachine => inner.Start(ref state);
        public void SetStateMachine(IAsyncStateMachine state) => inner.SetStateMachine(state);
        public void SetResult(T value) => inner.SetResult(value);
        public void SetException(Exception error) => inner.SetException(error);
        public void AwaitOnCompleted<A, S>(ref A awaiter, ref S state) where A : INotifyCompletion where S : IAsyncStateMachine =>
            inner.AwaitOnCompleted(ref awaiter, ref state);
        public void AwaitUnsafeOnCompleted<A, S>(ref A awaiter, ref S state) where A : ICriticalNotifyCompletion where S : IAsyncStateMachine =>
            inner.AwaitUnsafeOnCompleted(ref awaiter, ref state);
    }
}

namespace System.Buffers
{
    public interface IBufferWriter<T>
    {
        void Advance(int count);
        Memory<T> GetMemory(int sizeHint = 0);
        Span<T> GetSpan(int sizeHint = 0);
    }
}

namespace System.IO.Pipelines
{
    public struct FlushResult
    {
        public bool IsCanceled { get; }
        public bool IsCompleted { get; }
        public FlushResult(bool isCanceled, bool isCompleted) { IsCanceled = isCanceled; IsCompleted = isCompleted; }
    }

    // Contract for derived writers. No Pipe implementation or scheduler.
    public abstract class PipeWriter : Buffers.IBufferWriter<byte>
    {
        public abstract void Advance(int count);
        public abstract Memory<byte> GetMemory(int sizeHint = 0);
        public abstract Span<byte> GetSpan(int sizeHint = 0);
        public abstract void CancelPendingFlush();
        public abstract void Complete(Exception exception = null);
        public abstract ValueTask<FlushResult> FlushAsync(CancellationToken token = default);
        public virtual bool CanGetUnflushedBytes => false;
        public virtual long UnflushedBytes => throw new NotSupportedException();
    }
}
#endif
