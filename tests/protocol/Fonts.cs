using System;
using System.IO;
using WindEngine;
using WindEngine.Graphics.Rendering;
#if MODERN
using static StbTrueTypeSharp.StbTrueType;
#else
using WindEngine.Fonts.Legacy;
#endif

static class Fonts
{
    static readonly string[] Files = { "Roboto-Variable", "NotoSansArabic-Regular", "NotoSansBengali-Regular",
        "NotoSansDevanagari-Regular", "NotoSansMyanmar-Regular" };
    static readonly string[] Samples = { " AHjQWgfi09@%éÅñΩЖ", " ابلعيمن", " অকবতর", " अकषमन", " ကခငမရ" };
    static int count, drawn;
    static long coverage;
    static string current;

    static void Record(BinaryWriter writer, int id, int advance, int bearing, float scale,
        int left, int top, int width, int height, byte[] alpha)
    {
        if (id == 0) throw new Exception("Missing fixture glyph " + current);
        writer.Write(id); writer.Write(advance); writer.Write(bearing); writer.Write(scale);
        writer.Write(left); writer.Write(top); writer.Write(width); writer.Write(height);
        writer.Write(alpha);
        count++;
        if (alpha.Length > 0) drawn++;
        for (int i = 0; i < alpha.Length; i++) coverage += alpha[i];
    }

    static void CheckAtlas(BinaryWriter writer, ArrayGraphicsDriver driver, int w, int h, byte[] alpha)
    {
        Type type = typeof(ArrayGraphicsDriver).Assembly.GetType("WindEngine.Fonts.Atlas.GlyphAtlas", true);
        object atlas = Activator.CreateInstance(type, new object[] { driver.Context, new object(), w * 2, h * 2 });
        object Pack(int width, int height) => type.GetMethod("TryPack").Invoke(atlas, new object[] { width, height });
        using var image = (WindEngine.Graphics.Imaging.Image)type.GetProperty("Image").GetValue(atlas, null);
        if (Pack(2 * w + 1, h) != null || Pack(w, 2 * h + 1) != null ||
            !new Rect(0, 0, w, h).Equals(Pack(w, h)) || !new Rect(w, 0, w, h).Equals(Pack(w, h)) ||
            !new Rect(0, h, w * 2, h).Equals(Pack(w * 2, h)) || Pack(1, 1) != null)
            throw new Exception("Atlas placement, row wrapping or page bounds");
        var pixels = new int[alpha.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = alpha[i] << 24 | 0xffffff;
        driver.SetImageData(image, new Rect(w, 0, w, h), pixels);
        var read = new int[pixels.Length * 4];
        driver.GetImageData(image, read);
        for (int y = 0; y < 2 * h; y++)
        for (int x = 0; x < 2 * w; x++)
        {
            int value = read[y * 2 * w + x];
            if (value != (x >= w && y < h ? pixels[y * w + x - w] : 0)) throw new Exception("Atlas upload");
            writer.Write(value);
        }
    }

#if MODERN
    static unsafe void Test(BinaryWriter writer, ArrayGraphicsDriver driver, byte[] bytes, string chars)
    {
        fixed (byte* data = bytes)
        using (var face = new stbtt_fontinfo())
        {
            if (stbtt_InitFont(face, data, 0) == 0) throw new Exception("Bad fixture");
#else
    static void Test(BinaryWriter writer, ArrayGraphicsDriver driver, byte[] bytes, string chars)
    {
        using (var face = new TrueTypeRasterFont(bytes))
        {
#endif
            foreach (bool old in new[] { false, true })
            foreach (int size in new[] { 13, 36, 128 })
            {
                int x = -3, baseline = size + 5;
                int argb = unchecked((int)0xdfffac41);
                foreach (char c in chars)
                {
                    current = "U+" + ((int)c).ToString("X4") + " size " + size + " old " + old;
#if MODERN
                    face.useOldRasterizer = old;
                    int id = stbtt_FindGlyphIndex(face, c);
                    float scale = stbtt_ScaleForPixelHeight(face, size);
                    int left, top, right, bottom, advance, bearing;
                    stbtt_GetGlyphBitmapBox(face, id, scale, scale, &left, &top, &right, &bottom);
                    stbtt_GetGlyphHMetrics(face, id, &advance, &bearing);
                    int w = right - left, h = bottom - top;
                    var alpha = new byte[w * h];
                    if (alpha.Length > 0)
                    {
                        fixed (byte* dst = alpha) stbtt_MakeGlyphBitmap(face, dst, w, h, w, scale, scale, id);
                        var colors = new int[alpha.Length];
                        for (int i = 0; i < colors.Length; i++)
                            colors[i] = ((alpha[i] * 223 + 127) / 255 << 24) | (argb & 0xffffff);
                        driver.BlitArgb(colors, w, new Rect(0, 0, w, h), x + left, baseline + top);
                    }
                    if (c == 'A') CheckAtlas(writer, driver, w, h, alpha);
                    Record(writer, id, advance, bearing, scale, left, top, w, h, alpha);
                    x += (int)Math.Round(scale * advance);
#else
                    var glyph = face.Rasterize(c, size, old);
                    if (c == 'A') CheckAtlas(writer, driver, glyph.Width, glyph.Height, glyph.Alpha);
                    Record(writer, glyph.GlyphId, glyph.Advance, glyph.Bearing, glyph.Scale, glyph.Left, glyph.Top,
                        glyph.Width, glyph.Height, glyph.Alpha);
                    glyph.Draw(driver, x, baseline, argb);
                    x += (int)Math.Round(glyph.Scale * glyph.Advance);
#endif
                }
                var output = new byte[driver.Pixels.Length * 4];
                System.Buffer.BlockCopy(driver.Pixels, 0, output, 0, output.Length);
                writer.Write(output);
                Array.Clear(driver.Pixels, 0, driver.Pixels.Length);
            }
        }
    }

    static int Main(string[] args)
    {
        try
        {
            using (var writer = new BinaryWriter(File.Create(args[1])))
            using (var driver = new ArrayGraphicsDriver(1024, 160))
            {
                for (int i = 0; i < Files.Length; i++)
                {
                    byte[] bytes = File.ReadAllBytes(Path.Combine(args[0], Files[i] + ".ttf"));
                    Test(writer, driver, bytes, Samples[i]);
                }
            }
            if (coverage == 0 || drawn == 0) throw new Exception("Empty output");
            Console.WriteLine("CLR " + Environment.Version + " glyphs " + count + ", masks " + drawn + ", alpha sum " + coverage);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(current + " " + e);
            return 1;
        }
    }
}
