using System;
using System.IO;
using WindEditor;
using WindEngine.Input;

static class Probe
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Frame(Editor e, BinaryWriter output)
    {
        e.Update(TimeSpan.FromMilliseconds(16));
        e.Draw();
        Require(e.AtlasBytes > 0, "Missing atlas");
        int bright = 0, gold = 0;
        for (int y = Editor.Y + 4; y < Editor.Y + Editor.H - 4; y++)
        for (int x = Editor.X + 4; x < Editor.X + Editor.W - 4; x++)
        {
            int pixel = e.Pixels[y * e.Width + x];
            if ((pixel & 255) > 215) bright++;
            if ((pixel >> 16 & 255) > 210 && (pixel >> 8 & 255) > 140 && (pixel & 255) < 110) gold++;
        }
        Require(gold > 30, "Missing color glyph");
        Require(bright > 120, "Empty text box");
        Console.WriteLine("caret={0} anchor={1} ink={2} atlas={3} color={4}", e.Caret, e.Anchor, bright, e.AtlasBytes, gold);
        var bytes = new byte[e.Pixels.Length * 4];
        Buffer.BlockCopy(e.Pixels, 0, bytes, 0, bytes.Length);
        output.Write(bytes);
    }

    static void GrowAndTrim(Editor editor)
    {
        editor.Press(KeyCode.Escape);
        editor.Click(70, 124);
        long initial = editor.AtlasBytes;
        byte[] pixels = new byte[editor.Pixels.Length * 4];
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            for (int row = 0; row < 5; row++)
            {
                editor.Select(0, editor.Text.Length);
                for (int i = 0; i < 32; i++) editor.Type((char)(0x4e00 + 32 * row + i));
                Require(editor.Text.Length == 32, "CJK insertion");
                editor.Update(TimeSpan.FromMilliseconds(16));
                editor.Draw();
                Buffer.BlockCopy(editor.Pixels, 0, pixels, 0, pixels.Length);
                Console.WriteLine("CJK " + row + " " + BitConverter.ToString(sha.ComputeHash(pixels)));
            }
        }
        if (initial < 4 * 1024 * 1024) Require(editor.AtlasBytes > initial, "Atlas rows did not grow");
        editor.Fonts.AtlasBudgetBytes = 0;
        editor.Fonts.TrimAtlasCache();
        Require(editor.AtlasBytes == 0, "Atlas retirement");
        editor.Draw();
        Require(editor.AtlasBytes > 0, "Atlas reconstruction");
        byte[] repainted = new byte[pixels.Length];
        Buffer.BlockCopy(editor.Pixels, 0, repainted, 0, repainted.Length);
        // Retirement repacks the page even on .NET 10. Compare at the same
        // point in that sequence on each runtime, including the rebuilt frame.
        int changed = 0, max = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            int delta = Math.Abs(pixels[i] - repainted[i]);
            if (delta != 0) changed++;
            max = Math.Max(max, delta);
        }
        using (var sha = System.Security.Cryptography.SHA256.Create())
            Console.WriteLine("rebuilt changes={0} max={1} hash={2}", changed, max, BitConverter.ToString(sha.ComputeHash(repainted)));
    }

    // Run in a separate process so that checking every asset and keeping a
    // frame history cannot affect the resident-heap sample. Desktop only,
    // including desktop execution of the rebound assemblies.
    static void Heap(string stage)
    {
        long before = GC.GetTotalMemory(false);
        long live = GC.GetTotalMemory(true);
        Console.WriteLine("heap {0} before={1} retained={2}", stage, before, live);
    }

    static int SampleHeap()
    {
        Heap("start");
        using (var editor = Assets.Create())
        {
            Heap("open");
            editor.Update(TimeSpan.FromMilliseconds(16));
            editor.Draw();
            Console.WriteLine("atlas bytes={0}", editor.AtlasBytes);
            Heap("draw");
            editor.Type('文');
            editor.Draw();
            Heap("edit");
        }
        return 0;
    }

    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("CLR " + Environment.Version);
            if (args.Length == 1 && args[0] == "--heap") return SampleHeap();
            using (var editor = Assets.Create())
            using (var output = new BinaryWriter(File.Create(args[0])))
            {
                Require(editor.Text.Contains("中文") && editor.Text.Contains("مرحبا") && editor.Text.Contains("e\u0301"), "Sample text");
                Console.WriteLine("layout " + editor.Metrics());
                Frame(editor, output);
                editor.Select(0, 10);
                Frame(editor, output);
                editor.Type('中');
                Require(editor.Text == "中" + editor.Sample.Substring(10) && editor.Caret == 1, "Replace selection");
                Frame(editor, output);
                editor.Type('e');
                editor.Type('\u0301');
                Require(editor.Caret == 3, "Combining insertion");
                editor.Press(KeyCode.Back);
                Require(editor.Caret == 1 && editor.Text == "中" + editor.Sample.Substring(10), "Grapheme deletion");
                Require(editor.Undo() && editor.Caret == 3 && editor.Redo() && editor.Caret == 1, "Edit history");
                editor.Click(234, 400);
                Require(editor.Text.StartsWith("中ع") && editor.Changes >= 7, "On-screen input");
                Frame(editor, output);
                var pixels = (int[])editor.Pixels.Clone();
                editor.Select(0, 2);
                string saved = editor.Text;
                editor.Press((KeyCode)'X', true);
                Require(editor.Text == saved.Substring(2), "Cut selection");
                editor.Press((KeyCode)'V', true);
                Require(editor.Text == saved, "Paste selection");
                editor.ContextMenu(215, 164);
                Frame(editor, output);
                int changed = 0;
                for (int i = 0; i < pixels.Length; i++) if (pixels[i] != editor.Pixels[i]) changed++;
                Require(changed > 500, "Context menu not rendered");
                ResourceAudit.Check(editor);
                Console.WriteLine("Glyphs Latin/Arabic/CJK/Emoji " + editor.CheckFallbacks());
                GrowAndTrim(editor);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
