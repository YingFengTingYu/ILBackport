using System;
using static StbTrueTypeSharp.StbTrueType;

namespace ILBackport.Fonts
{
    // The caller owns the buffer and holds its generation lock. Retain
    // just the original array and its restricted byte window until Detach.
    public static class StbOutlines
    {
        public static bool Initialize(stbtt_fontinfo info, Span<byte> data, int faceOffset) =>
            stbtt_InitFont(info, Address.Bytes(data), faceOffset) != 0;

        public static void Detach(stbtt_fontinfo info) => info.data = default;

        public static int Box(stbtt_fontinfo info, int glyph, out int left, out int bottom, out int right, out int top)
        {
            var bounds = new int[4];
            var p = Address.Wrap(bounds, 4);
            int found = stbtt_GetGlyphBox(info, glyph, p, Address.Add(p, 4), Address.Add(p, 8), Address.Add(p, 12));
            left = bounds[0]; bottom = bounds[1]; right = bounds[2]; top = bounds[3];
            return found;
        }

        public static void Measure(stbtt_fontinfo info, int glyph, float scale, out int advance, out int bearing,
            out int left, out int top, out int right, out int bottom)
        {
            var metrics = new int[2];
            var p = Address.Wrap(metrics, 4);
            stbtt_GetGlyphHMetrics(info, glyph, p, Address.Add(p, 4));
            advance = metrics[0]; bearing = metrics[1];
            if (Box(info, glyph, out int x0, out int y0, out int x1, out int y1) == 0)
            {
                left = top = right = bottom = 0;
                return;
            }
            left = (int)Math.Floor(x0 * scale);
            top = (int)Math.Floor(-y1 * scale);
            right = (int)Math.Ceiling(x1 * scale);
            bottom = (int)Math.Ceiling(-y0 * scale);
        }

        public static void Rasterize(stbtt_fontinfo info, int glyph, int width, int height, int stride, float scale,
            int x, int y, Span<byte> pixels, stbtt_vertex[] shape, bool nonzero)
        {
            if (width < 0 || height < 0 || stride < width || (long)(height - 1) * stride + width > pixels.Length)
                throw new ArgumentException("Bitmap outside target.");
            Address vertices = default;
            int count;
            if (shape == null) count = stbtt_GetGlyphShape(info, glyph, ref vertices);
            else { vertices = Address.Wrap(shape, 14); count = shape.Length; }
            try
            {
                if (count <= 0) return;
                var target = new stbtt__bitmap { pixels = Address.Bytes(pixels), w = width, h = height, stride = stride };
                stbtt_Rasterize(Address.Single(target, 16), .35f, vertices, count, scale, scale, 0, 0,
                    x, y, 1, info.userdata, nonzero && shape == null);
            }
            finally { if (shape == null) stbtt_FreeShape(info, vertices); }
        }
    }
}
