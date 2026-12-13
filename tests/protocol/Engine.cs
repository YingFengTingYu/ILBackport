using System;
using WindEngine;
using WindEngine.Display;

public static class EngineTest
{
    public static void Main()
    {
        var engine = typeof(MTRand).Assembly;
        if (Environment.Version.Major == 2) Console.Error.WriteLine("CLR " + Environment.Version + " loaded " + engine.GetTypes().Length + " engine types");
        WindEngine.Input.IInputSource source = new WindEngine.Input.PixelInput(2);
        if (source.MaximumTouchCount != 2 || source.GetGravity().HasValue ||
            source.SupportsOrderedInput || source.GetTouchState().Count != 0) throw new Exception("Input mismatch");
        source.DiscardPendingInput();
        var rng = new MTRand(4357u);
        uint digest = 0;
        for (int i = 0; i < 2700; i++)
        {
            var copy = rng;
            uint n = rng.Next();
            if (copy.Next() != n) throw new Exception("Aliased buffer");
            digest = unchecked((digest ^ n) * 16777619);
        }
        uint[] data = rng.CaptureState(out int index);
        var restored = new MTRand(23u);
        restored.RestoreState(data, index);
        for (int i = 0; i < 800; i++) if (rng.Next() != restored.Next()) throw new Exception("State mismatch");
        var view = Viewport.Create(800, 480, 550, 400, new ScreenScaleOptions(ScreenScaleMode.Fit));
        if (!view.TryPixelsToLogical(400, 240, out var p) || p.X != 275 || p.Y != 200 ||
            view.TryPixelsToLogical(45, 180, out _)) throw new Exception("Viewport mismatch");
        Console.WriteLine("MTRand " + digest.ToString("X8") + " and viewport OK");
    }
}
