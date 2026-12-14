using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

sealed class Pump : SynchronizationContext
{
    readonly Queue<Action> callbacks = new Queue<Action>();
    public override void Post(SendOrPostCallback callback, object arg) => callbacks.Enqueue(() => callback(arg));
    void Next() => callbacks.Dequeue()();
    static void Main()
    {
        if (!Probe.Forward()) throw new Exception("Virtual span dispatch or generic class constraint failed");
        if (Probe.Redirected() != 6 || Probe.Pick(9, 0, 4) != 9 || typeof(Probe).GetMethod("Excluded") != null)
            throw new Exception("Call redirection or member exclusion failed");
        if (Probe.Buffer(9) != 42) throw new Exception("Typed stack allocation failed");
        if (Probe.InlineChoice(false) != 19 || Probe.InlineChoice(true) != 23)
            throw new Exception("Inline array literal or branch target failed");
        if (Probe.Lowered(4) != 42) throw new Exception("Default method or inline copy failed");
        try { Probe.Lowered(6); throw new Exception("Missing bounds check"); }
        catch (IndexOutOfRangeException) { }
        var pump = new Pump();
        SetSynchronizationContext(pump);
        var a = new TaskCompletionSource<int>();
        var b = new TaskCompletionSource<int>();
        Task<int> sum = Probe.SumAsync(a.Task, b.Task);
        if (sum.IsCompleted) throw new Exception();
        a.SetResult(20);
        pump.Next();
        pump.Next();
        if (sum.IsCompleted) throw new Exception();
        b.SetResult(22);
        pump.Next();
        if (!sum.IsCompleted || sum.GetAwaiter().GetResult() != 42) throw new Exception();
        Task fault = Probe.FaultAsync();
        pump.Next();
        if (!fault.IsCompleted) throw new Exception();
        try { fault.GetAwaiter().GetResult(); throw new Exception(); }
        catch (FormatException ex) { if (ex.Message != "after yield") throw; }
        var data = new int[] { 1, 2, 3, 4 };
        if (Probe.Segment(data) != 42 || data[2] != 42 || data[3] != 4) throw new Exception();
        if (!(Probe.AsObject(data) is ArraySegment<int> raw) || raw.Offset != 1 || raw.Array != data)
            throw new Exception("Object boxing changed");
        var segment = Probe.Boxed(data);
        if (segment.Count != 2 || segment[1] != 42 || segment.IndexOf(42) != 1) throw new Exception("Segment read");
        segment[0] = 7;
        if (data[1] != 7) throw new Exception("Segment write");
        try { segment.Add(0); throw new Exception("Segment resize"); } catch (NotSupportedException) { }
        try { segment[2] = 9; throw new Exception("Segment bounds"); } catch (ArgumentOutOfRangeException) { }
        Console.WriteLine("PASS CLR " + Environment.Version + " async IL, queued resumes, exception, redirect, segment alias, bounds, inline arrays and default interface dispatch");
    }
}
