#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

// Minimal task protocol for lowered async IL. This is not a replacement for the TPL.
namespace System.Threading.Tasks
{
    public enum TaskCreationOptions { None = 0, RunContinuationsAsynchronously = 64 }

    public class Task
    {
#if !WP7
        public static TaskFactory Factory { get; } = new TaskFactory();
#endif
        internal bool DispatchAsync;
        bool canceled;
        public bool IsCanceled { get { lock (gate) return canceled; } }
        public bool IsFaulted { get { lock (gate) return !canceled && error != null; } }
        public static Task FromCanceled(CancellationToken token) => FromCanceled<object>(token);
        public static Task<T> FromException<T>(Exception error)
        {
            if (error == null) throw new ArgumentNullException(nameof(error));
            var result = new Task<T>();
            result.Finish(error);
            return result;
        }
        public static Task FromException(Exception error) => FromException<object>(error);
        public static Task<T> FromCanceled<T>(CancellationToken token)
        {
            if (!token.IsCancellationRequested) throw new ArgumentOutOfRangeException("token");
            var result = new Task<T>();
            result.TryCancel(token);
            return result;
        }

        internal bool TryCancel(CancellationToken token) => TryFinish(new ILBackport.Canceled(token), null, true);

        // The token cancels only this wait. Detach the losing path even if
        // the underlying operation never finishes (e.g. a retired app loop).
        internal void Race(Task result, Action publish, CancellationToken token)
        {
            CancellationTokenRegistration registration = default;
            Action relay = () =>
            {
                registration.Unregister();
                result.TryFinish(error, error == null ? publish : null, canceled);
            };
            registration = token.Register(() =>
            {
                if (result.TryCancel(token)) lock (gate) waiters?.Remove(relay);
            });
            Continue(relay);
            if (result.IsCanceled) lock (gate) waiters?.Remove(relay);
        }

        public Task WaitAsync(CancellationToken token)
        {
            if (IsCompleted || !token.CanBeCanceled) return this;
            var result = new Task();
            Race(result, null, token);
            return result;
        }

        internal void Pipe(Task target, Action next)
        {
            Continue(() =>
            {
                if (error != null) target.TryFinish(error, null, canceled);
                else next();
            });
        }
        readonly object gate = new object();
        List<Action> waiters = new List<Action>();
        Exception error;
        public AggregateException Exception { get { lock (gate) return error == null || canceled ? null : new AggregateException(error); } }
        public static Task<T> Run<T>(Func<T> work)
        {
            if (work == null) throw new ArgumentNullException("work");
            var task = new Task<T>();
            ThreadPool.QueueUserWorkItem(_ => task.Complete(work));
            return task;
        }
        public bool Wait(int milliseconds)
        {
            if (milliseconds < -1) throw new ArgumentOutOfRangeException("milliseconds");
            lock (gate)
            {
                if (waiters != null && !Monitor.Wait(gate, milliseconds) && waiters != null) return false;
                if (error != null) throw new AggregateException(error);
                return true;
            }
        }
        internal void Continue(Action continuation)
        {
            lock (gate)
            {
                if (waiters != null) { waiters.Add(continuation); return; }
            }
            continuation();
        }
        public bool IsCompleted { get { lock (gate) return waiters == null; } }
        public bool IsCompletedSuccessfully { get { lock (gate) return waiters == null && error == null; } }
        public ConfiguredTaskAwaitable ConfigureAwait(bool capture) => new ConfiguredTaskAwaitable(this, capture);
        public TaskAwaiter GetAwaiter() => new TaskAwaiter(this);
        public static Task CompletedTask { get; } = FromResult(0);
        public static YieldAwaitable Yield() => default;
        public static Task<T> FromResult<T>(T value)
        {
            var result = new Task<T>();
            result.Resolve(value);
            return result;
        }

        internal static void Post(SynchronizationContext context, Action continuation)
        {
            if (context == null) ThreadPool.QueueUserWorkItem(_ => continuation());
            else context.Post(_ => continuation(), null);
        }
        internal void Subscribe(Action continuation, bool capture = true)
        {
            if (continuation == null) throw new ArgumentNullException(nameof(continuation));
            var context = capture ? SynchronizationContext.Current : null;
            lock (gate)
            {
                if (waiters != null)
                {
                    waiters.Add(() => Post(context, continuation));
                    return;
                }
            }
            Post(context, continuation);
        }
        internal void Finish(Exception exception, Action publish = null)
        {
            if (!TryFinish(exception, publish)) throw new InvalidOperationException("Task already completed.");
        }
        internal bool TryFinish(Exception exception, Action publish = null, bool cancel = false)
        {
            List<Action> ready;
            lock (gate)
            {
                ready = waiters;
                if (ready == null) return false;
                canceled = cancel;
                if (publish != null) publish();
                error = exception;
                waiters = null;
                Monitor.PulseAll(gate);
            }
            foreach (var callback in ready) callback();
            return true;
        }
        internal void Check()
        {
            lock (gate)
            {
                while (waiters != null) Monitor.Wait(gate);
                if (error != null) throw error;
            }
        }
    }
    public class Task<T> : Task
    {
        T value;
        public new Task<T> WaitAsync(CancellationToken token)
        {
            if (IsCompleted || !token.CanBeCanceled) return this;
            var result = new Task<T>();
            Race(result, () => result.value = value, token);
            return result;
        }
        internal bool TryResolve(T result) => TryFinish(null, () => value = result);
        internal void Complete(Func<T> work)
        {
            T result;
            try { result = work(); }
            catch (Exception error) { Finish(error); return; }
            Resolve(result);
        }
        public Task ContinueWith(Action<Task<T>> continuation, CancellationToken cancellation,
            TaskContinuationOptions options, TaskScheduler scheduler)
        {
            if (continuation == null) throw new ArgumentNullException(nameof(continuation));
            return ContinueWith(t => { continuation(t); return true; }, cancellation, options, scheduler);
        }
        public Task<R> ContinueWith<R>(Func<Task<T>,R> continuation, CancellationToken cancellation,
            TaskContinuationOptions options, TaskScheduler scheduler)
        {
            if (continuation == null) throw new ArgumentNullException("continuation");
            if (options != TaskContinuationOptions.ExecuteSynchronously || scheduler != TaskScheduler.Default)
                throw new NotSupportedException("Only synchronous continuations on the default scheduler are available.");
            var next = new Task<R>();
            if (cancellation.CanBeCanceled) throw new NotSupportedException("Cancellable ContinueWith");
            Action run = () => next.Complete(() => continuation(this));
            if (DispatchAsync) Continue(() => Post(null, run)); else Continue(run);
            return next;
        }
        internal void Resolve(T result) => Finish(null, () => value = result);
        public T Result { get { Check(); return value; } }
        public new ConfiguredTaskAwaitable<T> ConfigureAwait(bool capture) => new ConfiguredTaskAwaitable<T>(this, capture);
        public new TaskAwaiter<T> GetAwaiter() => new TaskAwaiter<T>(this);
    }
    public struct ValueTask
    {
        readonly Task task;
        public static ValueTask CompletedTask => default;
        public static ValueTask FromCanceled(CancellationToken token) => new ValueTask(Task.FromCanceled(token));
        public static ValueTask<T> FromCanceled<T>(CancellationToken token) => new ValueTask<T>(Task.FromCanceled<T>(token));
        public ValueTask(Task task) { this.task = task ?? throw new ArgumentNullException(); }
#if !WP7
        public ValueTask(Sources.IValueTaskSource source, short token) =>
            task = SourceTask.Bind(source ?? throw new ArgumentNullException(nameof(source)), token);
#endif
        public bool IsCompletedSuccessfully => task == null || task.IsCompletedSuccessfully;
        public Task AsTask() => task ?? Task.CompletedTask;
        public bool IsCompleted => task == null || task.IsCompleted;
        public ValueTaskAwaiter GetAwaiter() => new ValueTaskAwaiter(this);
        public ConfiguredValueTaskAwaitable ConfigureAwait(bool capture) => new ConfiguredValueTaskAwaitable(this, capture);
    }
    public struct ValueTask<T>
    {
        readonly Task<T> task;
        readonly T value;
        public ValueTask(T value) { this.value = value; task = null; }
        public ValueTask(Task<T> task) { value = default; this.task = task ?? throw new ArgumentNullException(); }
#if !WP7
        public ValueTask(Sources.IValueTaskSource<T> source, short token) =>
            task = SourceTask.Bind(source ?? throw new ArgumentNullException(nameof(source)), token);
#endif
        public bool IsCompletedSuccessfully => task == null || task.IsCompletedSuccessfully;
        public T Result => task == null ? value : task.Result;
        public bool IsCompleted => task == null || task.IsCompleted;
        public Task<T> AsTask() => task ?? Task.FromResult(value);
        public ValueTaskAwaiter<T> GetAwaiter() => new ValueTaskAwaiter<T>(this);
        public ConfiguredValueTaskAwaitable<T> ConfigureAwait(bool capture) => new ConfiguredValueTaskAwaitable<T>(this, capture);
    }
    public static class TaskExtensions
    {
        public static Task<T> Unwrap<T>(Task<Task<T>> outer)
        {
            if (outer == null) throw new ArgumentNullException("outer");
            var result = new Task<T>();
            outer.Pipe(result, () =>
            {
                var inner = outer.Result;
                if (inner == null) result.TryCancel(default);
                else inner.Pipe(result, () => result.TryResolve(inner.Result));
            });
            return result;
        }
        public static Task Unwrap(Task<Task> outer)
        {
            if (outer == null) throw new ArgumentNullException("outer");
            var result = new Task();
            outer.Pipe(result, () =>
            {
                var inner = outer.Result;
                if (inner == null) result.TryCancel(default);
                else inner.Pipe(result, () => result.TryFinish(null));
            });
            return result;
        }
    }

    public class TaskCompletionSource<T>
    {
        public Task<T> Task { get; } = new Task<T>();
        public TaskCompletionSource() { }
        public TaskCompletionSource(TaskCreationOptions options)
        {
            if (options != TaskCreationOptions.None && options != TaskCreationOptions.RunContinuationsAsynchronously)
                throw new NotSupportedException("Task creation options");
            Task.DispatchAsync = options == TaskCreationOptions.RunContinuationsAsynchronously;
        }
        public bool TrySetResult(T value) => Task.TryResolve(value);
        public bool TrySetException(Exception error) => Task.TryFinish(error ?? throw new ArgumentNullException("error"));
        public bool TrySetCanceled(CancellationToken token) => Task.TryCancel(token);
        public bool TrySetCanceled() => Task.TryCancel(default);
        public void SetResult(T value) => Task.Resolve(value);
        public void SetException(Exception error) => Task.Finish(error ?? throw new ArgumentNullException(nameof(error)));
    }
}
namespace System.Runtime.CompilerServices
{
    public interface IAsyncStateMachine
    {
        void MoveNext();
        void SetStateMachine(IAsyncStateMachine stateMachine);
    }
    public interface INotifyCompletion { void OnCompleted(Action action); }
    public interface ICriticalNotifyCompletion : INotifyCompletion { void UnsafeOnCompleted(Action action); }
    public struct ValueTaskAwaiter : ICriticalNotifyCompletion
    {
        readonly ValueTask task;
        internal ValueTaskAwaiter(ValueTask task) { this.task = task; }
        public bool IsCompleted => task.IsCompleted;
        public void GetResult() => task.AsTask().Check();
        public void OnCompleted(Action action) => task.AsTask().Subscribe(action);
        public void UnsafeOnCompleted(Action action) => OnCompleted(action);
    }
    public struct ValueTaskAwaiter<T> : ICriticalNotifyCompletion
    {
        readonly ValueTask<T> task;
        internal ValueTaskAwaiter(ValueTask<T> task) { this.task = task; }
        public bool IsCompleted => task.IsCompleted;
        public T GetResult() => task.Result;
        public void OnCompleted(Action action) => task.AsTask().Subscribe(action);
        public void UnsafeOnCompleted(Action action) => OnCompleted(action);
    }
    public struct YieldAwaitable
    {
        public YieldAwaiter GetAwaiter() => default;
        public struct YieldAwaiter : ICriticalNotifyCompletion
        {
            public bool IsCompleted => false;
            public void GetResult() { }
            public void OnCompleted(Action action) => Task.Post(SynchronizationContext.Current, action);
            public void UnsafeOnCompleted(Action action) => OnCompleted(action);
        }
    }
    public struct ConfiguredTaskAwaitable
    {
        readonly Task task;
        readonly bool capture;
        internal ConfiguredTaskAwaitable(Task task, bool capture) { this.task = task; this.capture = capture; }
        public ConfiguredTaskAwaiter GetAwaiter() => new ConfiguredTaskAwaiter(task, capture);
        public struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
        {
            readonly Task task;
            readonly bool capture;
            internal ConfiguredTaskAwaiter(Task task, bool capture) { this.task = task; this.capture = capture; }
            public bool IsCompleted => task.IsCompleted;
            public void GetResult() => task.Check();
            public void OnCompleted(Action action) => task.Subscribe(action, capture);
            public void UnsafeOnCompleted(Action action) => OnCompleted(action);
        }
    }
    public struct ConfiguredTaskAwaitable<T>
    {
        readonly Task<T> task;
        readonly bool capture;
        internal ConfiguredTaskAwaitable(Task<T> task, bool capture) { this.task = task; this.capture = capture; }
        public ConfiguredTaskAwaiter GetAwaiter() => new ConfiguredTaskAwaiter(task, capture);
        public struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
        {
            readonly Task<T> task;
            readonly bool capture;
            internal ConfiguredTaskAwaiter(Task<T> task, bool capture) { this.task = task; this.capture = capture; }
            public bool IsCompleted => task.IsCompleted;
            public T GetResult() => task.Result;
            public void OnCompleted(Action action) => task.Subscribe(action, capture);
            public void UnsafeOnCompleted(Action action) => OnCompleted(action);
        }
    }
    public struct TaskAwaiter : ICriticalNotifyCompletion
    {
        readonly Task task;
        internal TaskAwaiter(Task task) { this.task = task; }
        public bool IsCompleted => task.IsCompleted;
        public void GetResult() => task.Check();
        public void OnCompleted(Action action) => task.Subscribe(action);
        public void UnsafeOnCompleted(Action action) => OnCompleted(action);
    }
    public struct TaskAwaiter<T> : ICriticalNotifyCompletion
    {
        readonly Task<T> task;
        internal TaskAwaiter(Task<T> task) { this.task = task; }
        public bool IsCompleted => task.IsCompleted;
        public T GetResult() => task.Result;
        public void OnCompleted(Action action) => task.Subscribe(action);
        public void UnsafeOnCompleted(Action action) => OnCompleted(action);
    }
    public struct AsyncTaskMethodBuilder<T>
    {
        public Task<T> Task { get; private set; }
        public static AsyncTaskMethodBuilder<T> Create() => new AsyncTaskMethodBuilder<T> { Task = new Task<T>() };
        public void Start<S>(ref S state) where S : IAsyncStateMachine => state.MoveNext();
        // The reference-valued task is created before Start. All boxed copies publish to that task.
        public void SetStateMachine(IAsyncStateMachine state) { }
        public void SetResult(T value) => Task.Resolve(value);
        public void SetException(Exception error) => Task.TryFinish(error, null, error is OperationCanceledException);
        public void AwaitOnCompleted<A, S>(ref A awaiter, ref S state) where A : INotifyCompletion where S : IAsyncStateMachine =>
            awaiter.OnCompleted(state.MoveNext);
        public void AwaitUnsafeOnCompleted<A, S>(ref A awaiter, ref S state) where A : ICriticalNotifyCompletion where S : IAsyncStateMachine =>
            awaiter.UnsafeOnCompleted(state.MoveNext);
    }
    public struct AsyncTaskMethodBuilder
    {
        public Task Task { get; private set; }
        public static AsyncTaskMethodBuilder Create() => new AsyncTaskMethodBuilder { Task = new Task() };
        public void Start<S>(ref S state) where S : IAsyncStateMachine => state.MoveNext();
        public void SetStateMachine(IAsyncStateMachine state) { }
        public void SetResult() => Task.Finish(null);
        public void SetException(Exception error) => Task.TryFinish(error, null, error is OperationCanceledException);
        public void AwaitOnCompleted<A, S>(ref A awaiter, ref S state) where A : INotifyCompletion where S : IAsyncStateMachine =>
            awaiter.OnCompleted(state.MoveNext);
        public void AwaitUnsafeOnCompleted<A, S>(ref A awaiter, ref S state) where A : ICriticalNotifyCompletion where S : IAsyncStateMachine =>
            awaiter.UnsafeOnCompleted(state.MoveNext);
    }
}
#endif
