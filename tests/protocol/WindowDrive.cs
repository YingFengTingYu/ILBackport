using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// External Win32 sender. The only feedback from Flipside is the window trace.
// Never focus another window, move the cursor or send global keyboard input.
public static class WindowDrive
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr key, IntPtr flags);
    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint code, uint map);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    static void Key(Process game, int code, bool down)
    {
        IntPtr window = game.MainWindowHandle;
        uint flags = 1 | MapVirtualKey((uint)code, 0) << 16;
        if (code >= 37 && code <= 39) flags |= 1u << 24;
        if (!down) flags |= 0xc0000000u;
        if (GetWindowThreadProcessId(window, out var pid) == 0 || pid != game.Id ||
            !PostMessage(window, down ? 0x100u : 0x101u, (IntPtr)code, (IntPtr)unchecked((int)flags)))
            throw new Exception("Cannot send keys to Flipside");
    }

    static void Tap(Process game, int code)
    {
        Key(game, code, true);
        Key(game, code, false);
    }

    public static void Play(Process game, string events, bool reload)
    {
        // Alternate left and right on track 1. Jump just after the starting signal.
        int[] turns = {203,424,538,656,795,995,1111,1241,1403,1559,1561,1591,1704,1824,1965};
        int next = 0, held = 0;
        string previous = null;
        bool jumped = false, won = false;
        var time = Stopwatch.StartNew();
        while (!game.HasExited && time.Elapsed.TotalSeconds < 25)
        {
            game.Refresh();
            if (game.MainWindowHandle != IntPtr.Zero && File.Exists(events)) break;
            Thread.Sleep(20);
        }
        using var changed = EventWaitHandle.OpenExisting("ILBackport.Window." + game.Id);
        using var input = new StreamReader(new FileStream(events, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (!game.HasExited && time.Elapsed.TotalSeconds < 150)
        {
            string line = input.ReadLine();
            if (line == null) { changed.WaitOne(500); continue; }
            if (!line.StartsWith("state ")) continue;
            var parts = line.Split(' ');
            string screen = parts[1];
            int frame = int.Parse(parts[2]);
            if (screen != previous)
            {
                Console.WriteLine("{0} ms {1} frame={2}", time.ElapsedMilliseconds, screen, frame);
                previous = screen;
                if (screen != "race") Thread.Sleep(screen == "complete" ? 1200 : 450);
                if ((screen == "title" && won) || (screen == "single" && reload))
                {
                    if (!game.CloseMainWindow()) throw new Exception("WM_CLOSE failed");
                    return;
                }
                if (screen == "title" || screen == "mode" || screen == "single") Tap(game, 13);
                else if (screen == "race")
                {
                    held = 39;
                    Key(game, held, true);
                }
                else if (screen == "complete" && jumped && next == turns.Length)
                {
                    won = true;
                    Key(game, held, false);
                    Tap(game, 27);
                }
                else throw new Exception("Unexpected screen " + screen);
            }
            if (screen != "race") continue;
            if ((!jumped && frame > 121) || (next < turns.Length && frame > turns[next]))
                throw new Exception("Missed turn at frame " + frame + ". Keep Flipside focused and retry.");
            if (!jumped && frame >= 121)
            {
                Tap(game, 38);
                jumped = true;
            }
            if (next < turns.Length && frame >= turns[next])
            {
                Key(game, held, false);
                held = held == 39 ? 37 : 39;
                Key(game, held, true);
                next++;
            }
            if (frame > 2150) throw new Exception("Missed race input, see events.txt");
        }
        throw new Exception("Unexpected exit or timeout, last menu " + previous);
    }
}
