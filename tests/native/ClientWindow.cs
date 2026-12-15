using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using WindEngine.App;
using WindEngine.App.Storage;
using WindEngine.Graphics.Direct3D9;
using WindEngine.Graphics.Rendering;
using WindEngine.Platforms.Windows.Legacy;
using Flipside.Client;
using Flipside.Game;

sealed class ClientWindow : Form, IGraphicsDriverHost
{
    readonly WindowInput input = new WindowInput();
    public IntPtr WindowHandle => Handle;
    public int BackBufferWidth => ClientSize.Width;
    public int BackBufferHeight => ClientSize.Height;
    public int DisplayWidth => Screen.FromControl(this).Bounds.Width;
    public int DisplayHeight => Screen.FromControl(this).Bounds.Height;
    public bool IsFullScreen => false;
    public bool CanToggleFullScreen => false;
    public bool VerticalSync => false;
    public bool IsRenderThread => !InvokeRequired;
    public void InvokeOnRenderThread(Action a) { if (InvokeRequired) Invoke(a); else a(); }
    public T InvokeOnRenderThread<T>(Func<T> a) => InvokeRequired ? (T)Invoke(a) : a();
    public void SetPreferredWindowSize(int w, int h) { ClientSize = new Size(w, h); }
    public void ToggleFullScreen() => throw new NotSupportedException();
    public void SetFullScreen(bool enabled) { if (enabled) throw new NotSupportedException(); }

    ClientWindow()
    {
        Text = "Flipside | offline CLR 2 test";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(550, 400);
        KeyDown += (_, e) => input.Key(e.KeyCode, true);
        KeyUp += (_, e) => input.Key(e.KeyCode, false);
        MouseMove += (_, e) => input.Pointer(e, MouseButtons);
        MouseDown += (_, e) => input.Pointer(e, MouseButtons | e.Button);
        MouseUp += (_, e) => input.Pointer(e, MouseButtons & ~e.Button);
    }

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
        int w = BackBufferWidth, h = BackBufferHeight;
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
    void Key(Keys code, bool down)
    {
        if (down) OnKeyDown(new KeyEventArgs(code)); else OnKeyUp(new KeyEventArgs(code));
    }
    void RunClient(string root, string mode)
    {
        var storage = GameStorage.InDirectory(root);
        using var driver = new D3D9GraphicsDriver(this);
        var services = new AppHostServices(driver, input, new UserDataRegistry(storage.UserData), request => { }) { Storage = storage };
        using var app = AppHostServices.Create(host => new FlipsideApp(host), services);
        Console.WriteLine("Initializing " + app.GetType().FullName);
        app.Initialize();
        if (mode == "manual")
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan last = TimeSpan.Zero;
            while (!app.ExitRequested)
            {
                System.Windows.Forms.Application.DoEvents();
                if (IsDisposed) break;
                var now = clock.Elapsed;
                if (app.Tick(now - last)) driver.Present();
                last = now;
                Thread.Sleep(1);
            }
            return;
        }
        if (mode == "reload")
        {
            var records = (int[])app.GetType().GetField("bestFrames", Instance).GetValue(app);
            var save = storage.UserData.Read("flipside.bin");
            if (records[0] <= 0 || records[0] != BitConverter.ToInt32(save, 3)) throw new Exception("Save reload");
            Console.WriteLine("PASS fresh process loaded " + records[0]);
            app.RequestExit();
            return;
        }
        bool raceTest = mode == "race";
        string previous = null;
        int frames = 0, presented = 0;
        var screen = app.GetType().GetField("screen", Instance);
        var session = app.GetType().GetField("race", Instance);
        int[] turns = {203,424,538,656,795,995,1111,1241,1403,1559,1561,1591,1704,1824,1965};
        int next = 0;
        Keys held = Keys.None;
        bool jumped = false, captured = false;
        for (int i = 0; i < 4200 && !IsDisposed && !app.ExitRequested; i++)
        {
            System.Windows.Forms.Application.DoEvents();
            if (IsDisposed) break;
            if (!app.Tick(TimeSpan.FromMilliseconds(40))) continue;
            string name = (string)screen.GetValue(app);
            if (previous != name)
            {
                Console.WriteLine("Frame {0} screen {1}", presented, name);
                previous = name;
                frames = 0;
            }
            frames++;
            if (name == "title" || name == "mode" || name == "single")
            {
                int at = name == "title" ? 40 : 25;
                int x = name == "title" ? 275 : name == "mode" ? 159 : 103;
                int y = name == "title" ? 235 : name == "mode" ? 213 : 160;
                if (frames == at) ReadFrame(driver, Path.Combine(root, name + ".png"));
                if (raceTest)
                {
                    if (frames == at) OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, x, y, 0));
                    if (frames == at + 1) OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
                    if (frames == at + 2) OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
                    if (frames > 800) throw new Exception("Stalled on " + name);
                }
                else if (name == "title" && frames == at) captured = true;
            }
            if (name == "race")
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
            driver.Present();
            presented++;
            if (captured) break;
            Thread.Sleep(1);
        }
        if (!captured) throw new Exception("Window test did not finish");
        Console.WriteLine("PASS D3D9 Present calls " + presented);
        app.RequestExit();
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("CLR {0}, {1} bit", Environment.Version, IntPtr.Size * 8);
            if (Environment.Version.Major != 2) return 2;
            using var window = new ClientWindow();
            window.Show();
            string folder = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local-test-data");
            window.RunClient(folder, args.Length > 1 ? args[1] : "manual");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

