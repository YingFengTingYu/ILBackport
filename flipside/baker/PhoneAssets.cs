using System.Drawing;
using System.Drawing.Imaging;
using System.Buffers.Binary;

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
        var png = File.ReadAllBytes(path);
        if (png.Length < 33 || !png.AsSpan(1, 3).SequenceEqual("PNG"u8) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw new InvalidDataException(path);
        string name = $"sprites/{id:D4}.png";
        metadata.Write(name);
        metadata.Write(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        metadata.Write(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        metadata.Write(png.Length);
        File.WriteAllBytes(Path.Combine(dir, name), png);
    }
}
