using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.IO;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Forms;
using WindEngine.App.Storage;
using WindEngine.Graphics.Direct3D9;
using WindEngine.Platforms.Windows.Legacy;
using Flipside.Client;
using Flipside.Game;
using Flipside.Network;

sealed class ClientWindow
{
    readonly WindowsLegacyHost window = new("Flipside | Windows.Legacy", FlipsideApp.Width, FlipsideApp.Height);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr key, IntPtr flags);

    void Mouse(int message, int x, int y) =>
        SendMessage(window.WindowHandle, message, message == 0x201 ? (IntPtr)1 : IntPtr.Zero, (IntPtr)((y << 16) | x));

    void Key(Keys code, bool down) =>
        SendMessage(window.WindowHandle, down ? 0x100 : 0x101, (IntPtr)(int)code,
            down ? (IntPtr)1 : (IntPtr)unchecked((int)0xc0000001));

    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    // Read the actual presentation chain before a DISCARD Present. Do not
    // capture the desktop, overlay a screenshot or upload a CPU-rendered frame.
    void ReadFrame(D3D9GraphicsDriver driver, string path)
    {
        var type = driver.GetType();
        driver.FlushDraws();
        type.GetMethod("ResolveMultisampleTarget", Instance).Invoke(driver, null);
        type.GetMethod("EndSceneIfNeeded", Instance).Invoke(driver, null);
        object device = type.GetField("device", Instance).GetValue(driver);
        object chain = type.GetField("presentationSwapChain", Instance).GetValue(driver);
        using var source = (IDisposable)chain.GetType().GetMethod("GetBackBuffer").Invoke(chain, new object[] { 0 });
        var create = source.GetType().GetMethod("CreateOffscreenPlain");
        var sig = create.GetParameters();
        int w = window.BackBufferWidth, h = window.BackBufferHeight;
        using var target = (IDisposable)create.Invoke(null, new object[] { device, w, h,
            Enum.ToObject(sig[3].ParameterType, 22), Enum.ToObject(sig[4].ParameterType, 2) });
        device.GetType().GetMethod("GetRenderTargetData").Invoke(device, new object[] { source, target });
        byte[] bgra = (byte[])type.GetMethod("ReadSurfaceBgra", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { target, w, h });
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var area = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try { Marshal.Copy(bgra, 0, area.Scan0, bgra.Length); }
        finally { bitmap.UnlockBits(area); }
        bitmap.Save(path, ImageFormat.Png);
        Console.WriteLine("D3D9 readback " + path);
    }

    void TypeText(string value)
    {
        foreach (char c in value) SendMessage(window.WindowHandle, 0x102, (IntPtr)c, (IntPtr)1);
    }

    void Click(int frames, int at, int x, int y)
    {
        if (frames == at) Mouse(0x200, x, y);
        if (frames == at + 3) Mouse(0x201, x, y);
        if (frames == at + 7) Mouse(0x202, x, y);
    }

    void RunClient(string root, string mode, string endpoint)
    {
        var storage = GameStorage.InDirectory(root);
        FlipsideApp app = null;
        object audio = null;
        Console.WriteLine(typeof(WindowsLegacyHost).Assembly.Location);
        if (mode == "manual")
        {
            window.Run(services => new FlipsideApp(services), storage);
            return;
        }
        var timer = Stopwatch.StartNew();
        bool online = mode == "host" || mode == "join";
        bool raceTest = mode == "race" || online;
        bool waiting = false, recorded = false;
        int checkedFrame = -1;
        var checkpoints = new System.Text.StringBuilder();
        string shared = Path.GetDirectoryName(root);
        var connection = typeof(FlipsideApp).GetField("connection", Instance);
        string previous = null;
        int frames = 0;
        var screen = typeof(FlipsideApp).GetField("screen", Instance);
        var session = typeof(FlipsideApp).GetField("race", Instance);
        int[] turns = {203,424,538,656,795,995,1111,1241,1403,1559,1561,1591,1704,1824,1965};
        int next = 0;
        Keys held = Keys.None;
        bool jumped = false, captured = false;
        window.Initialize += () =>
        {
            if (mode == "reload")
            {
                var records = (int[])typeof(FlipsideApp).GetField("bestFrames", Instance).GetValue(app);
                var save = storage.UserData.Read("flipside.bin");
                if (records[0] <= 0 || records[0] != BitConverter.ToInt32(save, 3)) throw new Exception("Save reload");
                Console.WriteLine("PASS fresh process loaded " + records[0]);
                captured = true;
                app.RequestExit();
                return;
            }
            // Lower only the test application's mixer gain. Leave the system volume alone.
            app.Audio.SoundVolume = 0.01;
            app.Audio.MusicVolume = 0.01;
        };
        window.BeforePresent += () =>
        {
            if (captured) return;
            if (timer.Elapsed.TotalSeconds > 210) throw new Exception("Window timed out");
            var driver = (D3D9GraphicsDriver)window.Context.GraphicsDriver;
            string name = (string)screen.GetValue(app);
            if (online && recorded && File.Exists(Path.Combine(shared, "release")))
            {
                captured = true;
                app.RequestExit();
                return;
            }
            if (previous != name)
            {
                Console.WriteLine("Frame {0} screen {1}", window.PresentedFrames, name);
                previous = name;
                frames = 0;
            }
            frames++;
            if (name == "title" || name == "mode" || name == "single")
            {
                int at = name == "title" ? 40 : 25;
                int x = name == "title" ? 275 : name == "mode" ? 159 : 103;
                int y = name == "title" ? 235 : name == "mode" ? 213 : 160;
                if (online && name == "mode") { x = 275; y = 300; }
                if (frames == at) ReadFrame(driver, Path.Combine(root, name + ".png"));
                if (raceTest)
                {
                    Click(frames, at, x, y);
                    if (frames > 800) throw new Exception("Stalled on " + name);
                }
                else if (name == "title" && frames == at) captured = true;
            }
            if (online && name == "online")
            {
                Click(frames, 24, 186, 152);
                if (frames == 43) { Key(Keys.ControlKey, true); Key(Keys.A, true); }
                if (frames == 48) { Key(Keys.A, false); Key(Keys.ControlKey, false); }
                if (frames == 55) TypeText(endpoint);
                Click(frames, 65, 110, 231);
                if (frames == 85) TypeText("net35race");
                if (frames == 96) ReadFrame(driver, Path.Combine(root, "lobby.png"));
                Click(frames, 104, mode == "host" ? 124 : 280, 343);
                var peer = (LockstepClient)connection.GetValue(app);
                if (!waiting && peer != null && peer.State == LockstepState.WaitingForOpponent)
                {
                    waiting = true;
                    File.WriteAllText(Path.Combine(root, "waiting"), "ready");
                }
                if (frames == 195) ReadFrame(driver, Path.Combine(root, "connection.png"));
                if (frames > 2200 || frames > 240 && peer == null) throw new Exception("Could not connect through lobby");
            }
            if (online && name == "race")
            {
                var peer = (LockstepClient)connection.GetValue(app);
                var current = (RaceSession)session.GetValue(app);
                if (peer == null || peer.State != LockstepState.Racing) throw new Exception("Lost online race");
                if (held == Keys.None && mode == "join") { held = Keys.Right; Key(held, true); }
                if (current.Frame >= 145 && current.Frame != checkedFrame && !recorded)
                {
                    checkedFrame = current.Frame;
                    checkpoints.AppendLine(checkedFrame + " " + current.Checksum().ToString("X8"));
                }
                if (current.Frame >= 175 && !recorded)
                {
                    recorded = true;
                    string value = current.Frame + " " + current.Checksum().ToString("X8");
                    Console.WriteLine("Online seat {0}, observed {1}", peer.LocalSeat, value);
                    ReadFrame(driver, Path.Combine(root, "online-race.png"));
                    File.WriteAllText(Path.Combine(root, "racing"), checkpoints.ToString());
                }
            }
            else if (name == "race")
            {
                int frame = ((RaceSession)session.GetValue(app)).Frame;
                if (held == Keys.None) { held = Keys.Right; Key(held, true); }
                if (!jumped && frame >= 121)
                {
                    Console.WriteLine("Jump {0}", frame);
                    Key(Keys.Up, true); Key(Keys.Up, false); jumped = true;
                }
                if (next < turns.Length && frame >= turns[next])
                {
                    Key(held, false);
                    held = held == Keys.Right ? Keys.Left : Keys.Right;
                    Key(held, true);
                    Console.WriteLine("Frame {0} key {1}", frame, held);
                    if (next++ == 2) ReadFrame(driver, Path.Combine(root, "race.png"));
                }
            }
            if (name == "complete" && frames == 24)
            {
                Key(held, false);
                ReadFrame(driver, Path.Combine(root, "complete.png"));
                var save = storage.UserData.Read("flipside.bin");
                if (save == null || save.Length != 63 || save[1] < 2 || BitConverter.ToInt32(save, 3) <= 0)
                    throw new Exception("Track record missing");
                Console.WriteLine("PASS track one, unlocked {0}, saved frames {1}", save[1], BitConverter.ToInt32(save, 3));
                captured = true;
            }
            if (name == "failed") throw new Exception("Race lost");
            if (captured) app.RequestExit();
        };
        window.Run(services =>
        {
            audio = services.Audio;
            return app = new FlipsideApp(services);
        }, storage);
        if (!captured || !app.IsDisposed) throw new Exception("Window test did not finish");
        if (mode == "reload") return;
        long completed = (long)audio.GetType().GetProperty("CompletedFrames", Instance).GetValue(audio, null);
        long nonSilent = (long)audio.GetType().GetProperty("NonSilentBlocks", Instance).GetValue(audio, null);
        Console.WriteLine("waveOut completed frames {0}, non-silent blocks {1}", completed, nonSilent);
        if (nonSilent < 3 || completed < 4096) throw new Exception("No game audio on device");
        Console.WriteLine("PASS D3D9 Present calls {0}, elapsed {1}", window.PresentedFrames, timer.Elapsed);
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("CLR {0}, {1} bit", Environment.Version, IntPtr.Size * 8);
            if (Environment.Version.Major != 2) return 2;
            var test = new ClientWindow();
            using (test.window)
            {
                string folder = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local-test-data");
                test.RunClient(folder, args.Length > 1 ? args[1] : "manual", args.Length > 2 ? args[2] : null);
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
