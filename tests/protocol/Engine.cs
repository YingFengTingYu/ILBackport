using System;
using System.IO;
using System.Reflection;
using WindEngine.Graphics.Imaging;
using WindEngine;
using WindEngine.Display;
using WindEngine.Graphics.Drawing;
using WindEngine.Graphics.Geometry;
using WindEngine.Graphics.Rendering;

public static class EngineTest
{
    static void Expect(ArrayGraphicsDriver driver, int x, int y, uint color)
    {
        uint value = (uint)driver.Pixels[y * driver.BackBufferWidth + x];
        if (value != color) throw new Exception("Pixel " + x + "," + y + " got " + value.ToString("X8") + " expected " + color.ToString("X8"));
    }

    static uint Draw()
    {
        using (var driver = new ArrayGraphicsDriver(32, 24))
        {
            var graphics = driver.Context.CreateGraphics();
            graphics.Clear(Color.Black);
            driver.BlitArgb(new int[] { 0, 0, 0, 0, -1, unchecked((int)0x8000ff00) }, 3,
                new Rect(1, 1, 2, 1), -1, 0);
            Expect(driver, 0, 0, 0xff008000);
            Expect(driver, 1, 0, 0xff000000);
            graphics.Clear(Color.Black);
            graphics.SetColor(new Color(255, 0, 0, 128));
            graphics.FillRect(1, 1, 4, 4);
            Expect(driver, 1, 1, 0xff800000);
            Expect(driver, 2, 3, 0xff800000);
            graphics.PushState();
            graphics.SetClipRect(7, 2, 5, 5);
            graphics.SetColor(new Color(0, 255, 0));
            graphics.FillRect(5, 0, 12, 12);
            graphics.PopState();
            Expect(driver, 6, 2, 0xff000000);
            Expect(driver, 7, 2, 0xff00ff00);
            Expect(driver, 12, 6, 0xff000000);
            using (var image = driver.CreateImage(2, 2))
            {
                driver.SetImageData(image, new int[] { -1, unchecked((int)0xff0000ff), unchecked((int)0xffff0000), -1 });
                graphics.DrawImage(image, 16, 0);
                Expect(driver, 17, 0, 0xffff0000);
                Expect(driver, 16, 1, 0xff0000ff);
                using (var crop = driver.CreateImage(image, 1, 0, 1, 1))
                {
                    graphics.DrawImage(crop, 20, 2, 4, 5);
                    Expect(driver, 21, 6, 0xffff0000);
                }
            }
            using (var target = driver.CreateRenderTarget(4, 4))
            {
                var scope = driver.Context.BorrowGraphics(target);
                try
                {
                    scope.Graphics.Clear(new Color(7, 13, 29));
                    scope.Graphics.SetColor(Color.White);
                    scope.Graphics.FillRect(1, 1, 2, 2);
                }
                finally { scope.Dispose(); }
                var read = new int[16];
                driver.GetImageData(target, read);
                if ((uint)read[0] != 0xff1d0d07 || read[5] != -1) throw new Exception("Target mismatch");
                graphics.DrawImage(target, 24, 15);
                Expect(driver, 24, 15, 0xff070d1d);
                Expect(driver, 25, 16, 0xffffffff);
            }
            var vertices = new[] {
                new TriVertex(2, 10), new TriVertex(8, 10), new TriVertex(2, 16),
                new TriVertex(9, 8), new TriVertex(23, 8), new TriVertex(9, 22)
            };
            graphics.DrawTrianglesTex(null, vertices, 2, new Color(0, 0, 255), DrawMode.Normal, 0, 0, false, new FRect(1, 9, 14, 14));
            Expect(driver, 3, 11, 0xff0000ff);
            Expect(driver, 12, 11, 0xff0000ff);
            Expect(driver, 15, 11, 0xff000000);
            driver.RenderDevice.DrawLine(0, 21, 31, 23, Color.White, 0, false);
            uint result = 2166136261;
            foreach (int pixel in driver.Pixels) result = unchecked((result ^ (uint)pixel) * 16777619);
            return result;
        }
    }
    static void Revoked(ReadOnlyMemory<byte> old)
    {
        try { byte value = old.Span[0]; throw new Exception("Stale byte " + value); }
        catch (ObjectDisposedException) { }
    }

    static void Buffers()
    {
        using (var owner = new WindEngine.IO.NativeResidentBuffer(32))
        {
            var slice = owner.Memory.Slice(4, 16).Slice(3, 5);
            slice.Span[2] = 121;
            if (owner.GetSpan()[9] != 121) throw new Exception("Missing write back");
            ReadOnlyMemory<byte> borrowed = slice;
            using (var stream = new WindEngine.IO.ReadOnlyMemoryStream(borrowed))
            {
                stream.Position = 2;
                if (stream.Length != 5 || stream.ReadByte() != 121) throw new Exception("Offset");
                typeof(WindEngine.IO.NativeResidentBuffer).GetMethod("InvalidateContents",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(owner, null);
                owner.GetSpan()[9] = 17;
                Revoked(borrowed);
                try { stream.ReadByte(); throw new Exception("Stale stream"); }
                catch (ObjectDisposedException) { }
            }
            var current = owner.Memory.Slice(9, 1);
            if (current.Span[0] != 17) throw new Exception("Stale generation");
            ((IDisposable)owner).Dispose();
            Revoked(current);
        }
    }

    static void Camera()
    {
        var cache = new RenderConstantCache();
        float[] values = { -10, 1, 2, 3 };
        var parameters = new ReadOnlySpan<float>(values, 1, 3);
        if (!cache.Update(parameters) || cache.Update(parameters)) throw new Exception("Constant cache");
        values[0] = 10;
        if (cache.Update(parameters)) throw new Exception("Incorrect slice");
        values[3] = -1;
        if (!cache.Update(parameters)) throw new Exception("Missed constant change");
        cache.Invalidate();
        if (!cache.Update(parameters)) throw new Exception("Cache invalidation");
        var camera = PerspectiveCamera3D.LookAt(new System.Numerics.Vector3(2, 3, 6),
            System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitY, 1.2f, 2f, 0.5f, 100);
        var viewport = new Rect(10, 30, 400, 200);
        if (!camera.TryProject(System.Numerics.Vector3.Zero, viewport, out var p) ||
            Math.Abs(p.X - 210) > 0.001 || Math.Abs(p.Y - 130) > 0.001 ||
            !camera.TryUnproject(p, viewport, out var origin) || origin.Length() > 0.0001f ||
            !camera.TryGetScreenRay(new System.Numerics.Vector2(210, 130), viewport, out var ray) ||
            Math.Abs(ray.Direction.Z + 6f / 7) > 0.0001f) throw new Exception("Camera projection");
    }

    static int Audio(string path)
    {
        var mp3 = new WindEngine.Audio.Decoding.Mp3MusicDecoder();
        var data = System.IO.File.ReadAllBytes(path);
        using (var playback = mp3.Create(data, () => 1, 44100))
        {
            playback.Play(false);
            float[] samples = new float[16384];
            playback.MixInto(samples, samples.Length / 2);
            double energy = 0;
            for (int i = 0; i < samples.Length; i += 2)
            {
                if (samples[i] != samples[i + 1]) throw new Exception("Expected mono");
                energy += samples[i] * samples[i];
            }
            if (!(energy > 0.1) || playback.GetPositionSeconds() <= 0) throw new Exception("Silent MP3");
            return (int)Math.Round(energy * 100);
        }
    }

    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static Type EngineType(string name) => typeof(MTRand).Assembly.GetType("WindEngine." + name, true);
    static object Invoke(Type type, object target, string name, params object[] args) =>
        type.GetMethod(name, All).Invoke(target, args);
    static uint Text()
    {
        // Exercise the internal engine implementation on both CLR versions.
        var breaks = EngineType("Text.Unicode.UnicodeBreaks");
        var data = EngineType("Text.Unicode.UnicodeTextData");
        var dictionaryType = EngineType("Text.Unicode.DictionaryLineBreaks");
        var dictionary = dictionaryType.GetProperty("Standalone", All).GetValue(null, null);
        const string sample = "风e\u0301🚀👩\u200d💻🇨🇳";
        var starts = (int[])Invoke(breaks, null, "Starts", sample);
        if (starts.Length != 5 || starts[1] != 1 || starts[2] != 3 || starts[3] != 5 || starts[4] != 10)
            throw new Exception("Grapheme offsets");
        if ((string)Invoke(data, null, "Canonical", "e\u0301", true) != "é" ||
            (string)Invoke(data, null, "Canonical", "é", false) != "e\u0301" ||
            (int)Invoke(data, null, "Mirror", (int)'(') != (int)')') throw new Exception("Unicode tables");

        uint result = 2166136261;
        foreach (var input in new[] { "你好 world\r\n", "ภาษาไทยเป็นภาษา", "မြန်မာဘာသာ", sample })
        foreach (var name in new[] { "Opportunities", "WordBoundaries" })
        {
            var flags = (bool[])Invoke(dictionaryType, dictionary, name, input);
            if (flags.Length != input.Length + 1) throw new Exception("Word boundaries");
            foreach (bool flag in flags) result = unchecked((result ^ (flag ? 1u : 0u)) * 16777619);
        }

        var bidi = EngineType("Text.Bidi.BidiParagraph");
        int[] mixed = { 'A', ' ', 'א', 'ב', 'ג', ' ', '1', '2' };
        var paragraph = Invoke(bidi, null, "Resolve", mixed, -1);
        int[] order = (int[])bidi.GetProperty("VisualOrder", All).GetValue(paragraph, null);
        if (order.Length != mixed.Length || Array.IndexOf(order, 2) < Array.IndexOf(order, 4)) throw new Exception("Bidi order");
        foreach (int index in order) result = unchecked((result ^ (uint)index) * 16777619);

        var inputType = EngineType("Input.Utf16TextInput");
        var buffer = Activator.CreateInstance(inputType);
        if (Invoke(inputType, buffer, "Append", '\ud83d') != null || (string)Invoke(inputType, buffer, "Append", '\ude80') != "🚀")
            throw new Exception("UTF-16 surrogate handling");
        var editorType = EngineType("UI.TextEditing.TextEditorState");
        var editor = Activator.CreateInstance(editorType, true);
        string Read() => (string)editorType.GetProperty("Text", All).GetValue(editor, null);
        Invoke(editorType, editor, "Insert", sample);
        Invoke(editorType, editor, "Delete", -1, null);
        if (Read() != sample.Substring(0, 10) || !(bool)Invoke(editorType, editor, "Undo") || Read() != sample ||
            !(bool)Invoke(editorType, editor, "Redo") || Read() != sample.Substring(0, 10)) throw new Exception("Editor history");
        Invoke(editorType, editor, "SetPasswordChar", '*');
        var displayType = EngineType("UI.TextEditing.TextDisplay");
        var display = Activator.CreateInstance(displayType, true);
        Invoke(displayType, display, "Update", editor);
        if ((string)displayType.GetProperty("Text", All).GetValue(display, null) != "****" ||
            (bool)Invoke(displayType, display, "MaskGraphemesJoin")) throw new Exception("Password graphemes");
        return result;
    }

    static void Invalid(byte[] input)
    {
        if (ImagePixels.TryDecode(input, out int w, out int h, out int[] pixels, out string message) ||
            w != 0 || h != 0 || pixels != null || string.IsNullOrEmpty(message)) throw new Exception("Corrupt PNG accepted");
    }

    // Small stored-deflate fixtures cover layouts absent from the game assets.
    static void CheckRow(string encoded, params uint[] expected)
    {
        byte[] source = Convert.FromBase64String(encoded);
        if (!ImagePixels.TryDecode(source, out int width, out int height, out int[] pixels, out string error)
            || height != 1 || width != expected.Length) throw new Exception("PNG fixture dimensions " + error);
        for (int i = 0; i < width; i++)
            if ((uint)pixels[i] != expected[i]) throw new Exception("PNG fixture pixel " + i + " " + pixels[i].ToString("X8"));
    }

    static void PngLayouts()
    {
        // 1-bit gray with trailing padding, 4-bit gray with a transparent key.
        CheckRow("iVBORw0KGgoAAAANSUhEUgAAAAMAAAABAQAAAAAzmykZAAAADUlEQVR4AQECAP3/AKAAogChAYxszAAAAABJRU5ErkJggg==",
            0xffffffff, 0xff000000, 0xffffffff);
        CheckRow("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABBAAAAAAUuc1XAAAAAnRSTlMAA++anIIAAAANSURBVHgBAQIA/f8APwBBAEAuc2AaAAAAAElFTkSuQmCC",
            0x00333333, 0xffffffff);
        // 2-bit indexed with partial palette alpha.
        CheckRow("iVBORw0KGgoAAAANSUhEUgAAAAMAAAABAgMAAABmjvwnAAAACVBMVEUBAgMEBQYHCAklhVbwAAAAAnRSTlMAgJsrThgAAAANSURBVHgBAQIA/f8AGAAaABkvzLsPAAAAAElFTkSuQmCC",
            0x00010203, 0x80040506, 0xff070809);
        // RGB color key, followed by gray + alpha with the zlib header and trailer split across IDATs.
        CheckRow("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAABnRSTlMABwAIAAmrSTKdAAAAEklEQVR4AQEHAPj/AAcICQcICgCsADLqYb+mAAAAAElFTkSuQmCC",
            0x00070809, 0xff07080a);
        CheckRow("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAQAAABeK7cBAAAAAUlEQVR4duaE5gAAAAxJREFUAQEFAPr/ABEg/0ACV373ngAAAANJREFU5wFxa374bAAAAABJRU5ErkJggg==",
            0x20111111, 0x40ffffff);
    }

    static string Images(string root)
    {
        PngLayouts();
        string[] paths = Directory.GetFiles(root, "*.png", SearchOption.AllDirectories);
        Array.Sort(paths, StringComparer.Ordinal);
        bool cursorChecked = false;
        using var sha = System.Security.Cryptography.SHA256.Create();
        foreach (string path in paths)
        {
            byte[] png = File.ReadAllBytes(path);
            using var owner = new WindEngine.IO.NativeResidentBuffer(png.Length + 7);
            var slice = owner.Memory.Slice(3, png.Length);
            new Span<byte>(png).CopyTo(slice.Span);
            if (!ImagePixels.TryDecode(slice, out int width, out int height, out int[] pixels, out string error))
                throw new Exception(path + " " + error);
            var bytes = new byte[8 + pixels.Length * 4];
            System.Buffer.BlockCopy(BitConverter.GetBytes(width), 0, bytes, 0, 4);
            System.Buffer.BlockCopy(BitConverter.GetBytes(height), 0, bytes, 4, 4);
            System.Buffer.BlockCopy(pixels, 0, bytes, 8, bytes.Length - 8);
            sha.TransformBlock(bytes, 0, bytes.Length, bytes, 0);
            if (!cursorChecked && width < 64 && height < 64 && Array.Exists(pixels, value => value < 0))
            {
                using var driver = new ArrayGraphicsDriver(width, height);
                using var cursor = new SoftwareCursor(driver.Context);
                cursor.Set(new WindEngine.Input.CursorRequest(WindEngine.Input.MouseCursorType.Normal, slice, width, height, 0, 0));
                cursor.Draw(System.Numerics.Vector2.Zero);
                for (int i = 0; i < pixels.Length; i++)
                {
                    int c = pixels[i], alpha = (int)((uint)c >> 24);
                    int expected = alpha << 24 | ((c >> 16 & 255) * alpha / 255) << 16 |
                        ((c >> 8 & 255) * alpha / 255) << 8 | (c & 255) * alpha / 255;
                    if (driver.Pixels[i] != expected) throw new Exception("Cursor mismatch " + path + " at " + i);
                }
                if (Environment.Version.Major == 2)
                {
                    Invalid(new byte[0]);
                    Invalid(new byte[12]);
                    byte[] truncated = new byte[png.Length - 5];
                    Array.Copy(png, truncated, truncated.Length);
                    Invalid(truncated);
                    // Mutate the zlib checksum, leaving the PNG structure intact.
                    int last = -1;
                    for (int pos = 8; pos + 12 <= png.Length;)
                    {
                        int length = png[pos] << 24 | png[pos + 1] << 16 | png[pos + 2] << 8 | png[pos + 3];
                        if (length > 0 && png[pos + 4] == 'I' && png[pos + 5] == 'D' &&
                            png[pos + 6] == 'A' && png[pos + 7] == 'T') last = pos + length + 7;
                        pos += length + 12;
                    }
                    if (last < 0) throw new Exception("Missing PNG data");
                    png[last] ^= 1;
                    Invalid(png);
                    png[last] ^= 1;
                    png[29] ^= 1; // IHDR CRC
                    Invalid(png);
                }
                cursorChecked = true;
            }
        }
        if (!cursorChecked) throw new Exception("No suitable cursor fixture");
        sha.TransformFinalBlock(new byte[0], 0, 0);
        return paths.Length + " PNGs " + BitConverter.ToString(sha.Hash).Replace("-", "");
    }

    public static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception ex)
        {
            for (var error = ex; error != null; error = error.InnerException)
            {
                Console.Error.WriteLine(error.GetType().FullName);
                try { Console.Error.WriteLine(error.Message); } catch { }
                try { Console.Error.WriteLine(error.StackTrace); } catch { }
            }
            return 1;
        }
    }

    static void Run(string[] args)
    {
        uint text = Text();
        Buffers();
        Camera();
        var engine = typeof(MTRand).Assembly;
        if (Environment.Version.Major == 2) Console.Error.WriteLine("CLR " + Environment.Version + " loaded " + engine.GetTypes().Length + " engine types");
        WindEngine.Input.IInputSource source = new WindEngine.Input.PixelInput(2);
        if (source.MaximumTouchCount != 2 || source.GetGravity().HasValue ||
            source.SupportsOrderedInput || source.GetTouchState().Count != 0) throw new Exception("Input mismatch");
        source.DiscardPendingInput();
        var rng = new MTRand(4357u);
        uint digest = 0;
        for (int i = 0; i < 2700; i++)
        {
            var copy = rng;
            uint n = rng.Next();
            if (copy.Next() != n) throw new Exception("Aliased buffer");
            digest = unchecked((digest ^ n) * 16777619);
        }
        uint[] data = rng.CaptureState(out int index);
        var restored = new MTRand(23u);
        restored.RestoreState(data, index);
        for (int i = 0; i < 800; i++) if (rng.Next() != restored.Next()) throw new Exception("State mismatch");
        var view = Viewport.Create(800, 480, 550, 400, new ScreenScaleOptions(ScreenScaleMode.Fit));
        if (!view.TryPixelsToLogical(400, 240, out var p) || p.X != 275 || p.Y != 200 ||
            view.TryPixelsToLogical(45, 180, out _)) throw new Exception("Viewport mismatch");
        Console.WriteLine("Text " + text.ToString("X8") + ", MTRand " + digest.ToString("X8") + " and viewport OK, render " + Draw().ToString("X8") + ", buffer and camera OK, MP3 " + Audio(args[0]) + ", " + Images(args[1]));
    }
}
