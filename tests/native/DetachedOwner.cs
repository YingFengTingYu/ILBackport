using System;

sealed class Owner : IDisposable
{
    public int Calls { get; private set; }
    public void Dispose() { Calls++; }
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

    static void Fail() { throw new InvalidOperationException(); }

    public static int Main()
    {
        if (typeof(Loop).Assembly.GetType("Owner") == null) return 1;
        var loop = new Loop();
        try { loop.Invoke(Fail); return 2; }
        catch (InvalidOperationException) { }
        loop.Dispose();
        if (!loop.closed) return 3;
        var active = new Loop();
        var host = new Owner();
        active.Attach(host);
        active.Dispose();
        if (active.Host != null || host.Calls != 1) return 4;
        var failing = new Loop();
        failing.Attach(host);
        try { failing.Invoke(Fail); return 5; }
        catch (InvalidOperationException) { }
        return host.Calls == 2 ? 0 : 6;
    }
}
