using System;
using System.Threading.Tasks;

public static class Probe
{
    public static async Task<int> SumAsync(Task<int> first, Task<int> second)
    {
        int sum = await first;
        await Task.Yield();
        return sum + await second;
    }

    public static async Task FaultAsync()
    {
        await Task.Yield();
        throw new FormatException("after yield");
    }

    public static int Segment(int[] values)
    {
        Span<int> view = values.AsSpan(1, 3).Slice(1, 1);
        view[0] = 42;
        try { return view[1]; }
        catch (IndexOutOfRangeException) { return values[2]; }
    }
}
