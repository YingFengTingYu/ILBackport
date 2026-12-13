using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

static class PhoneAssets
{
    public static void Icons(string root, string output)
    {
        Directory.CreateDirectory(Path.Combine(output, "sprites"));
        using var background = new Bitmap(Path.Combine(root, "background.png"));
        using var foreground = new Bitmap(Path.Combine(root, "foreground.png"));
        foreach (int side in new[] { 62, 173 })
        {
            using var image = new Bitmap(side, side);
            using var graphics = Graphics.FromImage(image);
            graphics.DrawImage(background, 0, 0, side, side);
            graphics.DrawImage(foreground, 0, 0, side, side);
            image.Save(Path.Combine(output, side == 62 ? "Icon.png" : "Background.png"), ImageFormat.Png);
        }
    }

    public static void Write(BinaryWriter metadata, string dir, string path, int id)
    {
        using var image = new Bitmap(path);
        int[] pixels = new int[image.Width * image.Height];
        var bits = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length); }
        finally { image.UnlockBits(bits); }
        string name = $"sprites/{id:D4}.bin";
        metadata.Write(name);
        metadata.Write(image.Width);
        metadata.Write(image.Height);
        using var file = new BinaryWriter(File.Create(Path.Combine(dir, name)));
        // Pair each run length with a straight-alpha ARGB value.
        for (int i = 0; i < pixels.Length;)
        {
            int start = i++;
            while (i < pixels.Length && pixels[i] == pixels[start]) i++;
            file.Write(i - start);
            file.Write(pixels[start]);
        }
    }
}
