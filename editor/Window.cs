using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using WindEngine.Platforms.WinForms;
using WindEngine.Input;

namespace WindEditor
{
    sealed class Window : PixelWindow
    {
        readonly Editor editor;
        readonly bool smoke;
        bool passed, selecting;

        Window(bool smoke) : base(new Editor(Assets.Read))
        {
            this.smoke = smoke;
            if (smoke) { Opacity = 0; ShowInTaskbar = false; }
            editor = (Editor)Player;
            Text = "WindEngine   /   Text editor";
            ClientSize = new Size(editor.Width, editor.Height);
            MinimumSize = new Size(400, 260);
            StartPosition = FormStartPosition.CenterScreen;
            editor.Draw();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Area.TryMap(e.X, e.Y, out int x, out int y)) return;
            if (e.Button == MouseButtons.Left) selecting = editor.PointerDown(x, y, e.Clicks);
            if (e.Button == MouseButtons.Right) editor.ContextMenu(x, y);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (editor == null || !Area.TryMap(e.X, e.Y, out int x, out int y)) return;
            editor.Move(x, y, selecting);
            Cursor = editor.CursorType == MouseCursorType.Text ? Cursors.IBeam : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!selecting || e.Button != MouseButtons.Left) return;
            selecting = false;
            Area.TryMap(e.X, e.Y, out int x, out int y);
            editor.PointerUp(x, y);
        }

        protected override bool IsInputKey(Keys key) =>
            key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(key);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode is Keys.A or Keys.C or Keys.V or Keys.X or Keys.Z or Keys.Y ||
                e.KeyCode is Keys.Back or Keys.Delete or Keys.Enter or Keys.Home or Keys.End or
                    Keys.Left or Keys.Right or Keys.Up or Keys.Down)
                editor.Press((KeyCode)(int)e.KeyCode, e.Control, e.Shift);
            else return;
            e.SuppressKeyPress = true;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsControl(e.KeyChar)) { editor.Type(e.KeyChar); e.Handled = true; }
        }

        protected override void Advance(TimeSpan elapsed)
        {
            if (!smoke) { base.Advance(elapsed); return; }
            if (passed) return;
            if (Environment.Version.Major != 2) throw new InvalidOperationException("Expected CLR 2.");
            CheckFrame("initial");
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 56, 136, 0));
            OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, 180, 136, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 180, 136, 0));
            if (editor.Anchor != 0 || editor.Caret < 3) throw new InvalidOperationException("Drag selection failed.");
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 56, 136, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 56, 136, 0));
            if (editor.Caret != 0) throw new InvalidOperationException("Text hit test failed.");
            OnKeyPress(new KeyPressEventArgs('文'));
            OnKeyPress(new KeyPressEventArgs('Z'));
            OnKeyDown(new KeyEventArgs(Keys.Back));
            if (editor.Text != "文" + Editor.Sample) throw new InvalidOperationException("Keyboard input failed.");
            CheckFrame("edited");
            File.WriteAllText("window.txt", "CLR " + Environment.Version + " | D3D9 pixels verified before and after keyboard edit");
            passed = true;
            Close();
        }

        void CheckFrame(string name)
        {
            editor.Draw();
            int[] actual = ReadBack();
            if (actual.Length != editor.Pixels.Length) throw new InvalidOperationException("Unexpected backbuffer dimensions.");
            for (int i = 0; i < actual.Length; i++)
                if (((actual[i] ^ editor.Pixels[i]) & 0xffffff) != 0) throw new InvalidOperationException("D3D9 pixel mismatch at " + i);
            using (var image = new Bitmap(editor.Width, editor.Height, PixelFormat.Format32bppRgb))
            {
                var bits = image.LockBits(ClientRectangle, ImageLockMode.WriteOnly, image.PixelFormat);
                try { System.Runtime.InteropServices.Marshal.Copy(actual, 0, bits.Scan0, actual.Length); }
                finally { image.UnlockBits(bits); }
                image.Save(name + ".png", ImageFormat.Png);
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool smoke = args.Length == 1 && args[0] == "--smoke";
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                using (var window = new Window(smoke))
                {
                    Application.Run(window);
                    return smoke && !window.passed ? 1 : 0;
                }
            }
            catch (Exception error)
            {
                if (smoke) File.WriteAllText("WindEditor-error.txt", error.ToString());
                else MessageBox.Show(error.ToString(), "WindEngine");
                return 1;
            }
        }
    }
}
