using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Flipside.Desktop
{
    // Opt-in observer for the real WinForms loop. No input delivery or simulation steps here.
    sealed class WindowTrace : IDisposable
    {
        readonly StreamWriter log;
        readonly EventWaitHandle changed;
        readonly Stopwatch watch = Stopwatch.StartNew();
        int lastFrame = -1, lastLap, image;
        string lastScreen;
        public readonly string Folder, SaveFile;

        public WindowTrace(string root)
        {
            SaveFile = Path.Combine(root, @"profile\records.txt");
            Folder = Path.Combine(root, File.Exists(SaveFile) ? "reload" : "race");
            Directory.CreateDirectory(Folder);
            log = new StreamWriter(new FileStream(Path.Combine(Folder, "events.txt"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            using (var current = Process.GetCurrentProcess())
                changed = new EventWaitHandle(false, EventResetMode.AutoReset, "ILBackport.Window." + current.Id);
            log.WriteLine("CLR {0} pointer={1} save={2}", Environment.Version, IntPtr.Size, SaveFile);
        }

        public void Key(GameState game, Keys key, bool down)
        {
            log.WriteLine("key {0} {1} {2} {3} {4}", game.Screen, game.Frame, down ? "down" : "up", key, watch.ElapsedMilliseconds);
        }

        public void Observe(Window window, GameState game, Action<string> capture)
        {
            string screen = game.Screen;
            int frame = game.Frame;
            if (lastScreen == screen && lastFrame == frame) return;
            var view = game.PlayerView;
            string shot = null;
            if (lastScreen != screen) shot = screen;
            else if (game.Racing && view.Lap != lastLap) shot = "lap-" + view.Lap;
            else if (game.Racing && lastFrame < 320 && frame >= 320) shot = "driving";
            if (shot != null)
            {
                string name = (++image).ToString("00") + "-" + shot;
                capture(name);
                log.WriteLine("image {0} track={1} frame={2} lap={3} rank={4} time={5} score={6} record1={7} presents={8} ms={9}",
                    name, game.Track, frame, view.Lap, view.Rank, view.TimeFrames, game.RaceScore,
                    game.BestTime(1), window.PresentedFrames, watch.ElapsedMilliseconds);
            }
            lastScreen = screen;
            lastFrame = frame;
            lastLap = view.Lap;
            log.WriteLine("state {0} {1} {2}", screen, frame, watch.ElapsedMilliseconds);
            changed.Set();
        }

        public void Dispose()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (!assembly.GlobalAssemblyCache && !string.IsNullOrEmpty(assembly.Location))
                    log.WriteLine("loaded {0} | {1} | {2}", assembly.GetName().Name, assembly.ImageRuntimeVersion, assembly.Location);
            log.WriteLine("closed {0}", watch.ElapsedMilliseconds);
            changed.Close();
            log.Dispose();
        }
    }
}
