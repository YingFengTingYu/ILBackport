#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7
using System;
using System.Threading;
using System.Threading.Tasks.Sources;

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public class StateMachineAttribute : Attribute
    {
        public Type StateMachineType { get; }
        public StateMachineAttribute(Type type) => StateMachineType = type;
    }
}

namespace System
{
    public static class Tuple
    {
        public static Tuple<T,U> Create<T,U>(T first, U second) => new Tuple<T,U>(first, second);
    }
    public class Tuple<T,U>
    {
        public T Item1 { get; }
        public U Item2 { get; }
        public Tuple(T first, U second) { Item1 = first; Item2 = second; }
        public override bool Equals(object obj) => obj is Tuple<T,U> other &&
            object.Equals(Item1, other.Item1) && object.Equals(Item2, other.Item2);
        public override int GetHashCode() => unchecked((Item1?.GetHashCode() ?? 0) * 33 ^ (Item2?.GetHashCode() ?? 0));
        public override string ToString() => "(" + Item1 + ", " + Item2 + ")";
    }
}

namespace System.Threading.Tasks.Sources
{
    public enum ValueTaskSourceStatus { Pending, Succeeded, Faulted, Canceled }
    [Flags] public enum ValueTaskSourceOnCompletedFlags { None = 0, UseSchedulingContext = 1, FlowExecutionContext = 2 }
    public interface IValueTaskSource
    {
        void GetResult(short token);
        ValueTaskSourceStatus GetStatus(short token);
        void OnCompleted(Action<object> continuation, object state, short token, ValueTaskSourceOnCompletedFlags flags);
    }
    public interface IValueTaskSource<T>
    {
        T GetResult(short token);
        ValueTaskSourceStatus GetStatus(short token);
        void OnCompleted(Action<object> continuation, object state, short token, ValueTaskSourceOnCompletedFlags flags);
    }
}

namespace System.Threading.Tasks
{
    public sealed class TaskFactory
    {
        public Task StartNew(Action<object> action, object state, CancellationToken token, TaskCreationOptions options, TaskScheduler scheduler)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (scheduler != TaskScheduler.Default) throw new NotSupportedException();
            var task = new TaskCompletionSource<int>(options);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (token.IsCancellationRequested) { task.TrySetCanceled(token); return; }
                try { action(state); task.SetResult(0); }
                catch (Exception e) { task.SetException(e); }
            });
            return task.Task;
        }
    }

    // Adapt each single-consumer source once. Its completion is published
    // through the existing CLR 2 task scheduler and continuation machinery.
    static class SourceTask
    {
        public static Task<T> Bind<T>(IValueTaskSource<T> source, short token) =>
            Observe(source.GetStatus(token), () => source.GetResult(token),
                notify => source.OnCompleted(notify, source, token, ValueTaskSourceOnCompletedFlags.None));
        public static Task Bind(IValueTaskSource source, short token) =>
            Observe(source.GetStatus(token), () => { source.GetResult(token); return 0; },
                notify => source.OnCompleted(notify, source, token, ValueTaskSourceOnCompletedFlags.None));

        static Task<T> Observe<T>(ValueTaskSourceStatus status, Func<T> read, Action<Action<object>> register)
        {
            var result = new TaskCompletionSource<T>();
            void Finish(object state)
            {
                try { result.TrySetResult(read()); }
                catch (OperationCanceledException e) { result.TrySetCanceled(ILBackport.Library.GetCancellationToken(e)); }
                catch (Exception error) { result.TrySetException(error); }
            }
            if (status == ValueTaskSourceStatus.Pending) register(Finish);
            else Finish(null);
            return result.Task;
        }
    }
}
#endif
