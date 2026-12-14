using System;
using System.Collections.Generic;
using System.IO;
using WindEngine.Fonts;
using WindEngine.Graphics.Drawing;
using WindEngine.Graphics.Rendering;
using WindEngine.Resources;
using WindEngine.Resources.Loaders;
using WindEngine.UI.Containers;
using WindEngine.UI.Core;

static class Strikes
{
    static int Test(string directory, BinaryWriter results)
    {
        int count = 0;
        using (var tiff = new FontFace(File.ReadAllBytes(Path.Combine(directory, "tiff.ttf"))))
        using (var png = new FontFace(File.ReadAllBytes(Path.Combine(directory, "png.ttf"))))
        {
            foreach (string test in File.ReadAllLines(Path.Combine(directory, "cases.txt")))
            {
                char c = test[0];
                var expected = png.GetMetrics(png.FindGlyph(c), 64).Bitmap;
                var actual = tiff.GetMetrics(tiff.FindGlyph(c), 64).Bitmap;
                if (test[1] == '!')
                {
                    if (actual.Exists || expected.Exists) throw new Exception("Invalid strike retained " + test);
                }
                else
                {
                    if (actual.Tiff == null || actual.Width != expected.Width || actual.Height != expected.Height)
                        throw new Exception("Bitmap dimensions " + test);
                    var a = actual.Tiff.Decode();
                    var b = new byte[checked(expected.Width * expected.Height * 4)];
                    expected.Paint(b, expected.Width, expected.Height, 0, false);
                    if (a.Length != b.Length) throw new Exception("Wrong size " + test);
                    for (int i = 0; i < a.Length; i++)
                        if (a[i] != b[i]) throw new Exception("Bitmap mismatch " + test);
                    results.Write(a);
                }
                count++;
            }
        }
        return count;
    }

    static void CheckOutlines(string fixtures, BinaryWriter output, BinaryWriter gradients)
    {
        using (var face = new FontFace(File.ReadAllBytes(Path.Combine(fixtures, "Cff2OverlapFixture.otf"))))
        {
            foreach (char c in "AB")
            {
                var glyph = face.GetMetrics(face.FindGlyph(c), 16);
                if (glyph.Width != 11 || glyph.Height != 12) throw new Exception("Default CFF2 bounds");
                var mask = new byte[glyph.Width * glyph.Height];
#if LEGACY
                face.Rasterize(ref glyph, mask, glyph.Width, 0);
#else
                face.Rasterize(glyph, mask, glyph.Width, 0);
#endif
                if (mask[2 * glyph.Width + 5] != 255) throw new Exception("CFF2 winding");
                output.Write(mask);
            }
        }
        // These fixture probes run on a desktop, including the rebound phone
        // assemblies. Mount the installed catalog explicitly as a phone host
        // would. The phone has no implicit desktop resource directory.
        using var resources = new ResourceManager(name => File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name)));
        resources.Register(new BinaryResourceLoader());
        resources.Register(new FontAssetLoader());
        resources.MountAssetCatalog("engine", "engine.catalog");
        using (var driver = new ArrayGraphicsDriver(160, 80))
        using (var catalog = new FontCatalog(driver.Context, resources))
        using (var cache = new FontCache(driver.Context))
        using (var face = new FontFace(File.ReadAllBytes(Path.Combine(fixtures, "Noto-COLRv1.ttf"))))
        using (var font = new TrueTypeFont(48, 0, new FontStyleDefinition { Font = "vector" }, cache, _ => face))
        {
            var g = driver.Context.CreateGraphics();
            g.Clear(Color.Black);
            g.SetColor(Color.White);
            g.SetFont(font);
            g.DrawString("\ud83d\ude03\ud83d\ude00", 8, 58);
            int color = 0;
            foreach (int pixel in driver.Pixels)
            {
                if ((pixel >> 16 & 255) > 180 && (pixel & 255) < 110) color++;
                gradients.Write(pixel);
            }
            if (color < 100) throw new Exception("COLR v1 paint missing");
        }
    }

    static int Main(string[] args)
    {
        try
        {
#if LEGACY
            try
            {
                using (var svg = new FontFace(File.ReadAllBytes(Path.Combine(args[3], "SvgFixture.ttf"))))
                    throw new Exception("SVG font was silently accepted");
            }
            catch (NotSupportedException error)
            {
                if (!error.Message.Contains("LoadSvg")) throw;
            }
            var panel = new UiPanelNode();
            var child = panel.Add(new UiPanelNode());
            IList<UiNode> list = panel.Children;
            var copy = new UiNode[2];
            list.CopyTo(copy, 1);
            if (!list.IsReadOnly || !list.Contains(child) || list.IndexOf(child) != 0 || copy[1] != child)
                throw new Exception("List read contract");
            try { list.Clear(); throw new Exception("Cleared a read-only list"); }
            catch (NotSupportedException) { }
            panel.ClearChildren();
            if (list.Count != 0) throw new Exception("Stale list");
#endif
            using (var output = new BinaryWriter(File.Create(args[0])))
            {
                int count = Test(args[1], output) + Test(args[2], output);
                using (var gradients = new BinaryWriter(File.Create(args[0] + ".colr")))
                    CheckOutlines(args[3], output, gradients);
                Console.WriteLine("PASS " + count + " sbix TIFF / PNG cases, CFF2 and COLR v1");
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
