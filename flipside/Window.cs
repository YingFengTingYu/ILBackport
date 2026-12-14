using System;
using WindEngine.Platforms.WinForms;
using System.IO;
using System.Windows.Forms;

namespace Flipside.Desktop
{
    sealed class Window : PixelWindow
    {
        readonly GameState game;
        readonly string smoke;
        readonly WindowTrace trace;
        int phase;
        internal int Result = 1;

        Window(string smoke, WindowTrace trace) : base(new GameState(smoke != null, trace?.SaveFile))
        {
            this.smoke = smoke;
            this.trace = trace;
            if (smoke != null) { Opacity = 0; ShowInTaskbar = false; }
            Text = "Flipside";
            ClientSize = new System.Drawing.Size(1100, 800);
            MinimumSize = new System.Drawing.Size(400, 320);
            StartPosition = FormStartPosition.CenterScreen;
            game = (GameState)Player;
            game.Draw();
        }
        protected override void Advance(TimeSpan elapsed)
        {
            if (smoke != null) VerifyWindow();
            else
            {
                base.Advance(elapsed);
                if (trace != null && ContainsFocus) trace.Observe(this, game, CaptureFrame);
            }
        }
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            game?.Controls(0, 0);
            if (game != null && game.Racing && smoke == null) game.Escape();
        }
        void Pointer(bool click)
        {
            var r = Area;
            var point = Input.GetMouseState().Position;
            if (r.TryMap(point.X, point.Y, out int x, out int y)) game.Point(x, y, click);
            else game.Point(-1, -1, false);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Pointer(false); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) Pointer(true);
        }
        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Left or Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            trace?.Key(game, e.KeyCode, true);
            if (e.KeyCode == Keys.F11) ToggleFullScreen();
            else if (e.KeyCode is Keys.Escape or Keys.P) game.Escape();
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space && !game.Racing) game.Enter();
            else UpdateControls();
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            trace?.Key(game, e.KeyCode, false);
            UpdateControls();
        }
        void UpdateControls()
        {
            var keyboard = Input.GetKeyboardState();
            int Flag(Keys key, int bit) => keyboard.IsKeyUp((WindEngine.Input.KeyCode)key) ? 0 : bit;
            game.Controls((byte)(Flag(Keys.Left, 1) | Flag(Keys.Right, 2) | Flag(Keys.Up, 4)),
                (byte)(Flag(Keys.A, 1) | Flag(Keys.D, 2) | Flag(Keys.W, 4)));
        }

        void ClickAt(int x, int y)
        {
            var r = Area;
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, r.X + x * r.Width / 550, r.Y + y * r.Height / 400, 0));
        }
        void Check(string name)
        {
            if (game.Screen != name) throw new InvalidOperationException("Expected " + name + ", got " + game.Screen);
            CaptureFrame(name);
        }
        void CaptureFrame(string name)
        {
            if (smoke != null) game.Draw();
            int[] actual = ReadBack();
            var area = Area;
            for (int y = 0; y < game.Height; y++)
            for (int x = 0; x < game.Width; x++)
            {
                int sx = area.X + (2 * x + 1) * area.Width / (2 * game.Width);
                int sy = area.Y + (2 * y + 1) * area.Height / (2 * game.Height);
                if (((actual[sy * ClientSize.Width + sx] ^ game.Pixels[y * game.Width + x]) & 0xffffff) != 0)
                    throw new InvalidOperationException("D3D9 mismatch at " + x + ", " + y);
            }
            using (var frame = new System.Drawing.Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                var data = frame.LockBits(ClientRectangle, System.Drawing.Imaging.ImageLockMode.WriteOnly, frame.PixelFormat);
                try { System.Runtime.InteropServices.Marshal.Copy(actual, 0, data.Scan0, actual.Length); }
                finally { frame.UnlockBits(data); }
                frame.Save(Path.Combine(smoke ?? trace.Folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        void VerifyWindow()
        {
            TimeSpan step = TimeSpan.FromTicks(400000);
            switch (phase++)
            {
                case 0:
                    if (Environment.Version.Major != 2) throw new InvalidOperationException("Expected CLR 2.");
                    WindEngine.Graphics.Rendering.IGraphicsDriverHost host = this;
                    if (!host.IsRenderThread || host.WindowHandle == IntPtr.Zero || host.InvokeOnRenderThread(() => host.BackBufferWidth) != 1100)
                        throw new InvalidOperationException("Render host mismatch");
                    host.SetPreferredWindowSize(800, 480);
                    int[] fitted = ReadBack();
                    if (Area.X != 70 || Area.Width != 660 || (fitted[240 * 800 + 25] & 0xffffff) != 0 ||
                        Area.TryMap(45, 240, out _, out _)) throw new InvalidOperationException("Expected black bars");
                    host.SetPreferredWindowSize(1100, 800);
                    for (int i = 0; i < 35; i++) game.Update(step);
                    Check("title"); ClickAt(275, 235); Check("mode"); break;
                case 1:
                    ClickAt(159, 213); Check("single"); ClickAt(103, 160);
                    OnKeyDown(new KeyEventArgs(Keys.Right));
                    for (int i = 0; i < 175; i++) game.Update(step);
                    OnKeyUp(new KeyEventArgs(Keys.Right));
                    if (game.Frame != 175 || game.Views != 1) throw new InvalidOperationException("Solo advance failed");
                    Check("race"); OnKeyDown(new KeyEventArgs(Keys.P)); Check("paused");
                    game.Update(step);
                    if (game.Frame != 175) throw new InvalidOperationException("Pause failed");
                    ClickAt(275, 186); game.Update(step);
                    if (game.Frame != 176) throw new InvalidOperationException("Resume failed");
                    game.Escape(); ClickAt(275, 226); break;
                case 2:
                    game.Enter(); ClickAt(390, 213); Check("double"); ClickAt(189, 160);
                    OnKeyDown(new KeyEventArgs(Keys.Right)); OnKeyDown(new KeyEventArgs(Keys.D));
                    for (int i = 0; i < 155; i++) game.Update(step);
                    if (game.Frame != 155 || game.Views != 2 || game.Screen != "race") throw new InvalidOperationException("Split advance failed");
                    CaptureFrame("split");
                    if (PresentedFrames < 6) throw new InvalidOperationException("Window did not paint");
                    File.WriteAllText(Path.Combine(smoke, "window.txt"), string.Format("CLR {0} | D3D9 readback | paints {1} | solo 176 | split {2} | checksum {3:X8}", Environment.Version, PresentedFrames, game.Frame, game.Checksum));
                    Result = 0; Close(); break;
            }
        }
        [STAThread]
        static int Main(string[] args)
        {
            string smoke = args.Length == 2 && args[0] == "--smoke" ? Path.GetFullPath(args[1]) : null;
            string trial = args.Length == 2 && args[0] == "--window-test" ? Path.GetFullPath(args[1]) : null;
            if (args.Length != 0 && smoke == null && trial == null) return 2;
            try
            {
                if (smoke != null) Directory.CreateDirectory(smoke);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                using (var trace = trial == null ? null : new WindowTrace(trial))
                using (var window = new Window(smoke, trace))
                {
                    Application.Run(window);
                    return smoke == null ? 0 : window.Result;
                }
            }
            catch (Exception e)
            {
                if (smoke != null || trial != null) File.WriteAllText(Path.Combine(smoke ?? trial, "error.txt"), e.ToString());
                else MessageBox.Show(e.ToString(), "Flipside");
                return 1;
            }
        }
    }
}
