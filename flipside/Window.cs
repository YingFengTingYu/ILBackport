using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace Flipside.Desktop
{
    sealed class Window : Form
    {
        readonly GameState game;
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly Timer pump = new Timer { Interval = 12 };
        TimeSpan previous;
        byte a, b;
        readonly string smoke;
        int painted, phase;
        internal int Result = 1;

        Window(string smoke)
        {
            this.smoke = smoke;
            if (smoke != null) { Opacity = 0; ShowInTaskbar = false; }
            Text = "Flipside";
            ClientSize = new Size(1100, 800);
            MinimumSize = new Size(400, 320);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.Black;
            DoubleBuffered = true;
            game = new GameState(smoke != null);
            game.Draw();
            pump.Tick += Pump;
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            previous = time.Elapsed;
            pump.Start();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { pump.Dispose(); game?.Dispose(); }
            base.Dispose(disposing);
        }
        void Pump(object sender, EventArgs e)
        {
            if (smoke != null) { VerifyWindow(); return; }
            TimeSpan now = time.Elapsed, elapsed = now - previous;
            previous = now;
            if (!ContainsFocus || WindowState == FormWindowState.Minimized) return;
            game.Update(elapsed);
            game.Draw();
            Invalidate();
        }
        Rectangle Area
        {
            get
            {
                float scale = Math.Min(ClientSize.Width / 550f, ClientSize.Height / 400f);
                int w = (int)(550 * scale), h = (int)(400 * scale);
                return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (game == null) return;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(game.Canvas, Area);
            painted++;
        }
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            a = b = 0;
            game?.Controls(0, 0);
            if (game != null && game.Racing && smoke == null) game.Escape();
        }
        void Pointer(MouseEventArgs e, bool click)
        {
            Rectangle r = Area;
            if (r.Width > 0 && r.Height > 0) game.Point((e.X - r.X) * 550 / r.Width, (e.Y - r.Y) * 400 / r.Height, click);
        }
        protected override void OnMouseMove(MouseEventArgs e) => Pointer(e, false);
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Pointer(e, true);
        }
        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Left or Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Escape or Keys.P) game.Escape();
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space && !game.Racing) game.Enter();
            else SetKey(e.KeyCode, true);
        }
        protected override void OnKeyUp(KeyEventArgs e) => SetKey(e.KeyCode, false);
        void SetKey(Keys k, bool down)
        {
            int bit = k switch { Keys.Left or Keys.A => 1, Keys.Right or Keys.D => 2, Keys.Up or Keys.W => 4, _ => 0 };
            if (k is Keys.A or Keys.D or Keys.W) b = (byte)(down ? b | bit : b & ~bit);
            else a = (byte)(down ? a | bit : a & ~bit);
            game.Controls(a, b);
        }

        void ClickAt(int x, int y)
        {
            var r = Area;
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, r.Left + x * r.Width / 550, r.Top + y * r.Height / 400, 0));
        }
        void Check(string name)
        {
            if (game.Screen != name) throw new InvalidOperationException("Expected " + name + ", got " + game.Screen);
            game.Capture(Path.Combine(smoke, name + ".png"));
            Refresh();
        }
        void VerifyWindow()
        {
            TimeSpan step = TimeSpan.FromTicks(400000);
            switch (phase++)
            {
                case 0:
                    if (Environment.Version.Major != 2) throw new InvalidOperationException("Expected CLR 2.");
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
                    game.Capture(Path.Combine(smoke, "split.png")); Refresh();
                    if (painted < 6) throw new InvalidOperationException("Window did not paint");
                    File.WriteAllText(Path.Combine(smoke, "window.txt"), string.Format("CLR {0} | paints {1} | solo 176 | split {2} | checksum {3:X8}", Environment.Version, painted, game.Frame, game.Checksum));
                    Result = 0; Close(); break;
            }
        }
        [STAThread]
        static int Main(string[] args)
        {
            string smoke = args.Length == 2 && args[0] == "--smoke" ? Path.GetFullPath(args[1]) : null;
            try
            {
                if (smoke != null) Directory.CreateDirectory(smoke);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                using (var window = new Window(smoke))
                {
                    Application.Run(window);
                    return smoke == null ? 0 : window.Result;
                }
            }
            catch (Exception e)
            {
                if (smoke != null) File.WriteAllText(Path.Combine(smoke, "error.txt"), e.ToString());
                else MessageBox.Show(e.ToString(), "Flipside");
                return 1;
            }
        }
    }
}
