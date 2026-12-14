using System;
using System.Collections.Generic;
#if !WP7 && !PHONE_RESOURCES
using System.Drawing;
using System.Drawing.Imaging;
#endif
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Flipside.Game;

namespace Flipside.Desktop
{
#if !WP7 && !PHONE_RESOURCES
    sealed class Picture
    {
        public int Width, Height;
        public int[] Pixels;
        public Picture(byte[] png)
        {
            using (var stream = new MemoryStream(png, false))
            using (var image = new Bitmap(stream))
            {
                Width = image.Width; Height = image.Height;
                Pixels = new int[Width * Height];
                var b = image.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(b.Scan0, Pixels, 0, Pixels.Length); }
                finally { image.UnlockBits(b); }
            }
        }
    }

#endif
    sealed class Frame
    {
        public Picture Image;
        public float X, Y;
    }
    sealed class Item
    {
        public string Art, Action, Label, Key;
        public float X, Y, LabelX, LabelY, Scale, LabelScale, Sx, Sy;
        public int Over, Index;
        public Item(BinaryReader r)
        {
            Art = r.ReadString(); Action = r.ReadString(); Label = r.ReadString(); Key = r.ReadString();
            X = r.ReadSingle(); Y = r.ReadSingle(); LabelX = r.ReadSingle(); LabelY = r.ReadSingle();
            Over = (int)r.ReadSingle(); Index = (int)r.ReadSingle(); Scale = r.ReadSingle(); LabelScale = r.ReadSingle();
            Sx = r.ReadSingle() * Scale; Sy = r.ReadSingle() * Scale;
        }
    }
    sealed class Art : IDisposable
    {
        public const int Width = 550, Height = 400;
        public int[] Pixels => pixels;
        readonly WindEngine.Graphics.Rendering.ArrayGraphicsDriver driver =
            new WindEngine.Graphics.Rendering.ArrayGraphicsDriver(Width, Height);
        readonly int[] pixels;
        readonly Dictionary<string, Frame[]> sprites = new Dictionary<string, Frame[]>(StringComparer.Ordinal);
        public readonly Dictionary<string, Item[]> Menus = new Dictionary<string, Item[]>();
        readonly List<Frame> letters = new List<Frame>();
        int top, bottom = Height;

        public Art()
        {
            pixels = driver.Pixels;
#if PHONE_RESOURCES
            using (var r = new BinaryReader(File.OpenRead("Flipside.content")))
#elif WP7
            using (var r = new BinaryReader(Microsoft.Xna.Framework.TitleContainer.OpenStream("Flipside.content")))
#else
            using (var r = new BinaryReader(File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Flipside.content"))))
#endif
            {
#if WP7 || PHONE_RESOURCES
                if (r.ReadString() != "FLIP71/1") throw new IOException();
                var images = new Picture[r.ReadInt32()];
                var cache = new Picture.Cache();
                for (int i = 0; i < images.Length; i++) images[i] = new Picture(cache, r.ReadString(), r.ReadInt32(), r.ReadInt32());
#else
                if (r.ReadString() != "FLIP35/1") throw new IOException();
                var images = new Picture[r.ReadInt32()];
                for (int i = 0; i < images.Length; i++) images[i] = new Picture(r.ReadBytes(r.ReadInt32()));
#endif
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    string name = r.ReadString();
                    var frames = new Frame[r.ReadInt32()];
                    for (int j = 0; j < frames.Length; j++)
                        frames[j] = new Frame { Image = images[r.ReadInt32()], X = r.ReadSingle(), Y = r.ReadSingle() };
                    sprites.Add(name, frames);
                }
                n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    string name = r.ReadString();
                    var items = new Item[r.ReadInt32()];
                    for (int j = 0; j < items.Length; j++) items[j] = new Item(r);
                    Menus.Add(name, items);
                }
            }
        }
        public void Clear() { driver.RenderDevice.Clear(WindEngine.Graphics.Drawing.Color.Black); }
        public void Dispose() { driver.Dispose(); }
        public Frame Get(string key, int frame = 0)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (!sprites.TryGetValue(key, out var frames))
            {
                int d = key.LastIndexOf('-');
                if (d <= 0 || !int.TryParse(key.Substring(d + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
                   n <= 0 || !sprites.TryGetValue(key.Substring(0, d), out frames) || n > frames.Length) return null;
                frame = n - 1;
            }
            return frames.Length == 0 ? null : frames[frame % frames.Length];
        }

        // Straight-alpha compositing onto an opaque framebuffer. Blend modes match RaceDraw's command flags.
        static int Channel(int d, int s, int a, int mode, int white)
        {
            s += ((255 - s) * white + 127) / 255;
            if (mode == 1) return Math.Min(255, d + (s * a + 127) / 255);
            if (mode == 2) return d + ((255 - d) * s * a + 32512) / 65025;
            if (mode == 3 && d > s) return d;
            return (d * (255 - a) + s * a + 127) / 255;
        }
        void Pixel(int index, int color, int opacity, int mode, int white)
        {
            int alpha = ((int)((uint)color >> 24) * opacity + 127) / 255;
            if (alpha == 0) return;
            if (alpha == 255 && mode == 0 && white == 0) { pixels[index] = color; return; }
            int d = pixels[index];
            pixels[index] = (Channel((d >> 16) & 255, (color >> 16) & 255, alpha, mode, white) << 16)
                | (Channel((d >> 8) & 255, (color >> 8) & 255, alpha, mode, white) << 8)
                | Channel(d & 255, color & 255, alpha, mode, white);
        }
        public void Sprite(Frame f, float x, float y, float sx = 1, float sy = 1, float rotation = 0, int opacity = 255, int mode = 0, int white = 0)
        {
            if (f == null || sx == 0 || sy == 0 || opacity <= 0) return;
            Picture image = f.Image;
            var source = image.Pixels;
            int w = image.Width, h = image.Height;
            if (sx == 1 && sy == 1 && rotation == 0)
            {
                int left = (int)Math.Floor(x + f.X + 0.5f), upper = (int)Math.Floor(y + f.Y + 0.5f);
                int x0 = Math.Max(0, left), x1 = Math.Min(Width, left + w);
                if (x0 >= x1) return;
                if (mode == 0 && white == 0)
                {
                    int first = Math.Max(top, upper), endRow = Math.Min(bottom, upper + h);
                    if (first < endRow)
                        driver.BlitArgb(source, w, new WindEngine.Rect(0, first - upper, w, endRow - first),
                            left, first, Math.Min(opacity, 255));
                    return;
                }
                for (int row = Math.Max(top, upper), last = Math.Min(bottom, upper + h); row < last; row++)
                {
                    int dest = row * Width + x0, src = (row - upper) * w + x0 - left;
                    for (int i = 0; i < x1 - x0; i++) Pixel(dest + i, source[src + i], opacity, mode, white);
                }
                return;
            }
            float c = (float)Math.Cos(rotation), s = (float)Math.Sin(rotation);
            float cx = x + (f.X + w * .5f) * sx * c - (f.Y + h * .5f) * sy * s;
            float cy = y + (f.X + w * .5f) * sx * s + (f.Y + h * .5f) * sy * c;
            float rx = (Math.Abs(w * sx * c) + Math.Abs(h * sy * s)) * .5f, ry = (Math.Abs(w * sx * s) + Math.Abs(h * sy * c)) * .5f;
            int start = Math.Max(0, (int)Math.Floor(cx - rx)), end = Math.Min(Width, (int)Math.Ceiling(cx + rx));
            if (start >= end) return;
            float dx = c / sx, dy = -s / sy;
            for (int row = Math.Max(top, (int)Math.Floor(cy - ry)), last = Math.Min(bottom, (int)Math.Ceiling(cy + ry)); row < last; row++)
            {
                float u = (start + .5f - x) * dx + (row + .5f - y) * s / sx - f.X;
                float v = (start + .5f - x) * dy + (row + .5f - y) * c / sy - f.Y;
                for (int col = start; col < end; col++, u += dx, v += dy)
                    if (u >= 0 && v >= 0 && u < w && v < h) Pixel(row * Width + col, source[(int)v * w + (int)u], opacity, mode, white);
            }
        }
        void Line(RaceDraw cmd, int alpha, int mode)
        {
            float dx = cmd.EndX - cmd.X, dy = cmd.EndY - cmd.Y;
            int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy))));
            int size = Math.Max(1, (int)Math.Round(cmd.LineWidth));
            for (int i = 0; i <= n; i++)
            {
                int x = (int)(cmd.X + dx * i / n) - size / 2, y = (int)(cmd.Y + dy * i / n) + top - size / 2;
                for (int j = Math.Max(y, top); j < Math.Min(y + size, bottom); j++)
                    for (int k = Math.Max(0, x); k < Math.Min(x + size, Width); k++)
                        Pixel(j * Width + k, (int)(cmd.Rgb | 0xff000000), alpha, mode, 0);
            }
        }
        public void Pane(IList<RaceDraw> commands, int first, int last)
        {
            top = first; bottom = last;
            for (int i = 0; i < commands.Count; i++)
            {
                RaceDraw cmd = commands[i];
                int alpha = (int)(Math.Min(1, cmd.Opacity) * 255 + .5f);
                if (alpha <= 0) continue;
                int mode = cmd.Screen || cmd.LightRadius > 0 ? 2 : cmd.Additive ? 1 : cmd.Lighten ? 3 : 0;
                if (cmd.IsLine) Line(cmd, alpha, mode);
                else if (cmd.Text != null) Text(cmd.Text, cmd.X, cmd.Y + top, cmd.ScaleX, cmd.ScaleY, cmd.Sprite, cmd.TextLeft, cmd.Rotation, alpha, mode);
                else Sprite(Get(cmd.Sprite), cmd.X, cmd.Y + top, cmd.ScaleX, cmd.ScaleY, cmd.Rotation, alpha, mode, (int)(cmd.White * 255));
            }
            top = 0; bottom = Height;
        }
        public void Text(string text, float x, float y, float sx = 1, float sy = 1, string prefix = "Text_None_", bool left = false, float angle = 0, int alpha = 255, int mode = 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            letters.Clear();
            float width = 0, min = 10000, max = -10000;
            foreach (char ch in text)
            {
                string key = ch switch { '.' => "STOP", '-' => "HYPHEN", ':' => "COLON", '!' => "EXCLAMATION", '?' => "QUESTION", _ => char.ToUpperInvariant(ch).ToString() };
                Frame glyph = Get(prefix + ch) ?? Get(prefix + key) ?? Get(prefix + (int)ch);
                letters.Add(glyph);
                if (glyph == null) { width += 7; continue; }
                width += glyph.Image.Width;
                min = Math.Min(min, glyph.Y); max = Math.Max(max, glyph.Y + glyph.Image.Height);
            }
            float pen = left ? 0 : -width * .5f, baseline = -(min + max) * sy * .5f;
            float sin = (float)Math.Sin(angle), cos = (float)Math.Cos(angle);
            foreach (Frame glyph in letters)
            {
                if (glyph == null) { pen += 7; continue; }
                float off = (pen - glyph.X) * sx;
                Sprite(glyph, x + off * cos - baseline * sin, y + off * sin + baseline * cos, sx, sy, angle, alpha, mode);
                pen += glyph.Image.Width;
            }
        }
    }
}
