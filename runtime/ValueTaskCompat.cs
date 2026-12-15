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
#endif
