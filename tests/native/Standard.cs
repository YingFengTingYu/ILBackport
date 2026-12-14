using System;
using System.Threading;
using System.Threading.Tasks;

static class Standard
{
    ref struct View
    {
        readonly ReadOnlySpan<byte> data;
        internal View(ReadOnlySpan<byte> data) { this.data = data; }
        internal int First() => data[0];
    }

    static int Main()
    {
        try
        {
            if (new View(new byte[] { 7 }).First() != 7) return 2;
            var pending = new TaskCompletionSource<int>();
            using var stop = new CancellationTokenSource();
            int fired = 0;
            var removed = stop.Token.UnsafeRegister(_ => fired++, null);
            if (!removed.Unregister() || removed.Unregister()) return 3;
            var live = stop.Token.Register(() => fired++);
            Task blocking = ((Task)pending.Task).WaitAsync(stop.Token);
            Task<int> value = pending.Task.WaitAsync(stop.Token);
            stop.Cancel();
            if (fired != 1 || live.Unregister()) return 4;
            foreach (Task wait in new Task[] { blocking, value })
            {
                try { wait.GetAwaiter().GetResult(); return 5; }
                catch (OperationCanceledException e) { if (e.CancellationToken != stop.Token) return 6; }
            }
            if (pending.Task.IsCompleted) return 7;
            pending.SetResult(42);
            return pending.Task.WaitAsync(stop.Token).GetAwaiter().GetResult() == 42 ? 0 : 8;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 9; }
    }
}
