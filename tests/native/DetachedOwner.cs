using System;

sealed class Owner : IDisposable
{
    public void Dispose() { throw new Exception("Unreachable owner"); }
}

public sealed class Loop : IDisposable
{
    internal Owner Host { get; private set; }
    internal void Attach(Owner host) { Host = host; }
    private bool closed;

    public void Dispose()
    {
        if (Host != null) Host.Dispose();
        else closed = true;
        Host = null;
    }

    static Exception Preserve(Exception original, Action cleanup) { cleanup(); return original; }

    void Invoke(Action work)
    {
        try { work(); }
        catch (Exception ex) when (Host != null) { throw Preserve(ex, Host.Dispose); }
    }

#if RETAIN
    public void Start() { Host = new Owner(); }
#elif ESCAPE
    public object Leak() { return Host; }
#endif

    static void Fail() { throw new InvalidOperationException(); }

    public static int Main()
    {
        if (typeof(Loop).Assembly.GetType("Owner") != null) return 1;
        var loop = new Loop();
        try { loop.Invoke(Fail); return 2; }
        catch (InvalidOperationException) { }
        loop.Dispose();
        return loop.closed ? 0 : 3;
    }
}
