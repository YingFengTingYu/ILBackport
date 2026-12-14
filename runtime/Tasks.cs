#if !NETSTANDARD2_0
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

// Minimal task protocol for lowered async IL. This is not a replacement for the TPL.
namespace System.Threading.Tasks
{
    public class Task
    {
        readonly object gate = new object();
        List<Action> waiters = new List<Action>();
        Exception error;
        public AggregateException Exception { get { lock (gate) return error == null ? null : new AggregateException(error); } }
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
            List<Action> ready;
            lock (gate)
            {
                ready = waiters;
                if (ready == null) throw new InvalidOperationException("Task already completed.");
                if (publish != null) publish();
                error = exception;
                waiters = null;
                Monitor.PulseAll(gate);
            }
            foreach (var callback in ready) callback();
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
        internal void Complete(Func<T> work)
        {
            T result;
            try { result = work(); }
            catch (Exception error) { Finish(error); return; }
            Resolve(result);
        }
        public Task<R> ContinueWith<R>(Func<Task<T>,R> continuation, CancellationToken cancellation,
            TaskContinuationOptions options, TaskScheduler scheduler)
        {
            if (continuation == null) throw new ArgumentNullException("continuation");
            if (options != TaskContinuationOptions.ExecuteSynchronously || scheduler != TaskScheduler.Default)
                throw new NotSupportedException("Only synchronous continuations on the default scheduler are available.");
            var next = new Task<R>();
            Continue(() => next.Complete(() => continuation(this)));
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
        public ValueTask(Task task) { this.task = task ?? throw new ArgumentNullException(); }
        public Task AsTask() => task ?? Task.CompletedTask;
        public bool IsCompleted => task == null || task.IsCompleted;
        public ValueTaskAwaiter GetAwaiter() => new ValueTaskAwaiter(this);
    }
    public struct ValueTask<T>
    {
        readonly Task<T> task;
        readonly T value;
        public ValueTask(T value) { this.value = value; task = null; }
        public ValueTask(Task<T> task) { value = default; this.task = task ?? throw new ArgumentNullException(); }
        public T Result => task == null ? value : task.Result;
        public bool IsCompleted => task == null || task.IsCompleted;
        public Task<T> AsTask() => task ?? Task.FromResult(value);
        public ValueTaskAwaiter<T> GetAwaiter() => new ValueTaskAwaiter<T>(this);
    }
    public class TaskCompletionSource<T>
    {
        public Task<T> Task { get; } = new Task<T>();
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
        public void SetException(Exception error) => Task.Finish(error);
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
        public void SetException(Exception error) => Task.Finish(error);
        public void AwaitOnCompleted<A, S>(ref A awaiter, ref S state) where A : INotifyCompletion where S : IAsyncStateMachine =>
            awaiter.OnCompleted(state.MoveNext);
        public void AwaitUnsafeOnCompleted<A, S>(ref A awaiter, ref S state) where A : ICriticalNotifyCompletion where S : IAsyncStateMachine =>
            awaiter.UnsafeOnCompleted(state.MoveNext);
    }
}
#endif
