using System;

class Check
{
    static int Main()
    {
        if (Environment.Version.Major != 2 || Caller.Probe(1) != 1817 || Caller.Probe(0) != 1800) return 1;
        foreach (int offset in new[] { -1, 2 })
        {
            try { Caller.Probe(offset); return 2; }
            catch (IndexOutOfRangeException) { }
        }
        Console.WriteLine("PASS CLR " + Environment.Version + " aliased local, finally, array and both slice bounds");
        return 0;
    }
}
