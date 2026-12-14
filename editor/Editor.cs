using System;
using System.Collections.Generic;
using System.Globalization;
using WindEngine;
using WindEngine.App;
using WindEngine.App.Storage;
using WindEngine.Display;
using WindEngine.Fonts;
using WindEngine.Fonts.OpenType;
using WindEngine.Graphics.Drawing;
using WindEngine.Graphics.Rendering;
using WindEngine.Input;
using WindEngine.Text;
using WindEngine.Text.HitTesting;
using WindEngine.UI.Containers;
using WindEngine.UI.Controls;
using WindEngine.UI.Core;
using WindEngine.UI.Geometry;
using WindEngine.UI.Layout;

namespace WindEditor
{
    // The standalone host has an English menu and a session-only registry.
    // UiServices provides a local clipboard when no platform IME is installed.
    sealed class SessionSettings : IUiLanguage, IRegistry
    {
        public int Revision => 0;
        public string Culture => "en";
        public NumberFormatInfo NumberFormat => NumberFormatInfo.InvariantInfo;
        public IReadOnlyList<string> EngineTextCandidates { get; } = new[] { "en" };
        public string Translate(string key) => key;
        public string ResolveEditorMenuText(int index, IReadOnlyList<string> candidates) =>
            EditorMenuTranslations.LegacyFallback(index);
        public event Action Changed { add { } remove { } }

        readonly Dictionary<string, object> data = new Dictionary<string, object>();
        public void SetBool(string key, bool value) => data[key] = value;
        public void SetInt(string key, int value) => data[key] = value;
        public void SetDouble(string key, double value) => data[key] = value;
        public void SetString(string key, string value) => data[key] = value;
        object Read(string key) => data.TryGetValue(key, out object value) ? value : null;
        public bool? GetBool(string key) => Read(key) as bool?;
        public int? GetInt(string key) => Read(key) as int?;
        public double? GetDouble(string key) => Read(key) as double?;
        public string GetString(string key) => Read(key) as string;
        public bool Flush() => false;
    }

    // This assembly is compiled once against the current engine, then lowered.
    public sealed class Editor : IPixelApplication
    {
        public const string Sample = "WindEngine    Cafe\u0301    中文排版    \ud83d\ude03\nمرحبا بالعالم";
        readonly ArrayGraphicsDriver driver;
        readonly DrawingContext graphics;
        readonly UiRoot root;
        readonly CursorService cursor;
        public MouseCursorType CursorType { get; private set; }
        readonly UiTextInputNode input;
        readonly FontFace latin, arabic, han, emoji;
        readonly string language;
        readonly FontCache cache;
        readonly TrueTypeFont font, label;
        public int Width => 800;
        public int Height => 480;
        public int[] Pixels => driver.Pixels;
        public string Text => input.Text;
        public int Caret => input.CursorIndex;
        public int Anchor => input.SelectionStart;
        public long AtlasBytes => cache.Atlas.AtlasBytes;
        public int Changes { get; private set; }
        public const int X = 36, Y = 100, W = 728, H = 204;
        static readonly Color Mint = new Color(122, 235, 205);
        static readonly Color Slate = new Color(150, 173, 196);

        public Editor(Func<string, byte[]> load)
        {
            driver = new ArrayGraphicsDriver(Width, Height);
            graphics = driver.Context.CreateGraphics();
            cache = new FontCache(driver.Context);
            latin = new FontFace(load("Roboto-Variable.ttf"));
            arabic = new FontFace(load("NotoSansArabic-Regular.ttf"));
            var preferred = OpenTypeLanguages.Standalone.Resolve("zh-Hans");
            language = preferred.Tags;
            if (preferred.CjkFace != 2 || language != "ZHS " || OpenTypeLanguages.Standalone.Resolve("zh-yue").CjkFace != 4)
                throw new InvalidOperationException("Incorrect language table.");
            han = new FontFace(load("NotoSansCJK-Regular.ttc"), preferred.CjkFace);
            emoji = new FontFace(load("NotoColorEmoji.ttf"));
            if (latin.FindGlyph('中') != 0 || latin.FindGlyph('م') != 0 ||
                han.FindGlyph('中') == 0 || arabic.FindGlyph('م') == 0 || latin.FindGlyph('A') == 0)
                throw new InvalidOperationException("Invalid fallback fixture.");
            font = MakeFont(32);
            label = MakeFont(20);
            cursor = new CursorService(request => CursorType = request.Type);
            var settings = new SessionSettings();
            var panel = new UiPanelNode {
                RootServices = new UiServices(Viewport.Create(Width, Height, Width, Height), settings, settings, cursor)
            };
            input = panel.Add(new UiTextInputNode {
                Layout = UiLayoutSpec.Absolute(X, Y, W, H), Multiline = true, Font = font,
                Padding = new UiThickness(20, 16), FillColor = new Color(25, 40, 58),
                TextColor = Color.White, CursorColor = Mint, FocusColor = Mint,
                Placeholder = "Type here", Text = Sample });
            input.TextChanged += (_, __) => Changes++;
            root = new UiRoot(panel);
            root.UpdateViewport(Width, Height);
            root.InputRouter.SetFocus(input);
            input.SetCursorIndex(input.Text.Length);
            if (root.InputRouter.FocusedNode != input || input.Bounds.Width != W || input.Bounds.Height != H)
                throw new InvalidOperationException("Incorrect focus or layout.");
        }

        TrueTypeFont MakeFont(int size) => new TrueTypeFont(size, 0, null, cache, _ => latin, new[] { arabic, han, emoji }, language: language);
        public void Update(TimeSpan elapsed)
        {
            root.Services.UpdateCount++;
            root.Update();
        }
        public void Type(char c) => root.KeyChar(new TextCharacter(c));
        public void Press(KeyCode key, bool control = false, bool shift = false)
        {
            var keys = root.Services.KeyDown;
            keys[(int)KeyCode.Control] = control;
            keys[(int)KeyCode.Shift] = shift;
            try { root.KeyDown(key); root.KeyUp(key); }
            finally { keys[(int)KeyCode.Control] = keys[(int)KeyCode.Shift] = false; }
        }
        public void Select(int from, int to) => input.SetSelection(from, to);
        public bool Undo() => input.Undo();
        public bool Redo() => input.Redo();

        static readonly string[] Keys = { "Aa", "中", "ع", "e\u0301", "Space", "<", ">", "Erase" };
        public void Click(int x, int y)
        {
            if (PointerDown(x, y, 1)) PointerUp(x, y);
        }

        public bool PointerDown(int x, int y, int clicks)
        {
            if (x >= X && x < X + W && y >= 376 && y < 438)
            {
                root.InputRouter.SetFocus(input);
                int i = (x - X) / 91;
                if (i == 7) Press(KeyCode.Back);
                else if (i == 6) Press(KeyCode.Right);
                else if (i == 5) Press(KeyCode.Left);
                else if (i == 4) Type(' ');
                else foreach (char c in Keys[i]) Type(c);
                return false;
            }
            root.MouseDown(x, y, 0, clicks);
            return true;
        }
        public void Move(int x, int y, bool selecting)
        {
            if (selecting) root.MouseDrag(x, y);
            else root.MouseMove(x, y);
        }
        public void PointerUp(int x, int y) => root.MouseUp(x, y, 0, 1);

        public void ContextMenu(int x, int y)
        {
            root.MouseDown(x, y, 1, 1);
            root.MouseUp(x, y, 1, 1);
        }

        public void Draw()
        {
            var g = graphics;
            g.Clear(new Color(12, 23, 37));
            root.Draw(g);
            g.SetColor(Mint);
            g.SetFont(font);
            g.DrawString("WindEngine", X, 63);
            g.SetFont(label);
            g.SetColor(Slate);
            g.DrawString("TEXT EDITOR", 640, 60);
            g.DrawString("Tap a key or type", X, 348);
            g.DrawString("Caret  " + Caret, 652, 348);
            for (int i = 0; i < Keys.Length; i++)
            {
                int x = X + 91 * i;
                g.SetColor(new Color(31, 52, 73));
                g.FillRect(x, 376, 86, 62);
                g.SetColor(i >= 5 ? Mint : Color.White);
                g.DrawString(Keys[i], x + 43 - (int)(label.MeasureTextWidth(Keys[i]) / 2), 414);
            }
        }

        public string Metrics()
        {
            var rtl = font.LayoutText("مرحبا");
            float start = rtl.GetCaretPosition(new TextCaret(0)).X;
            float end = rtl.GetCaretPosition(new TextCaret(5)).X;
            var block = font.LayoutText(Sample, 180f);
            if (start <= end || block.Lines.Count < 3) throw new InvalidOperationException("Bidi or wrapping failed.");
            return Units(start) + "/" + Units(end) + "/" + Units(font.MeasureTextWidth("e\u0301")) +
                "/" + Units(font.MeasureTextWidth("中文")) + "/" + block.Lines.Count + "/" + Units(block.Height);
        }
        static int Units(float value) => (int)Math.Round(value * 64);

        public void Dispose()
        {
            cursor.Dispose();
            label.Dispose(); font.Dispose(); cache.Dispose();
            emoji.Dispose(); han.Dispose(); arabic.Dispose(); latin.Dispose(); driver.Dispose();
        }
    }
}
