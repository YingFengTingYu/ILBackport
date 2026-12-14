using System;
using System.Collections.Generic;
using System.IO;
using Flipside.Game;
using WindEngine.App;
#if WP7
using System.IO.IsolatedStorage;
#else
using MediaPlayer = System.Windows.Media.MediaPlayer;
#endif

namespace Flipside.Desktop
{
    sealed class GameState : IPixelApplication
    {
        readonly Art art = new Art();
        readonly FrameScheduler clock = new FrameScheduler(25, 5);
        readonly bool silent;
        readonly Dictionary<string, MediaPlayer> effects = new Dictionary<string, MediaPlayer>();
#if !WP7
        readonly string saveFile;
        readonly bool muted;
        internal RaceView PlayerView => session.View(0);
        internal int Track => session.Track;
        internal int RaceScore => score;
        internal int BestTime(int track) => times[track - 1];
#endif
        readonly int[] times = new int[15];
        MediaPlayer music;
        string screen = "title", hover = "", song;
        bool split, smooth = true, musicOn = true, soundOn = true;
        int tick, score, total, p1, p2;
        RaceSession session;
        byte first, second, edges1, edges2;
        public int Width => Art.Width;
        public int Height => Art.Height;
        public int[] Pixels => art.Pixels;
        public bool Racing => screen == "race";
        public string Screen => screen;
        public int Frame => session.Frame;
        public int Views => session.PlayerViews;
        public uint Checksum => session.Checksum();

#if WP7
        public GameState(bool silent)
#else
        public GameState(bool silent, string isolatedSave = null)
#endif
        {
            this.silent = silent;
#if !WP7
            saveFile = isolatedSave ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Flipside35\\records.txt");
            muted = silent || isolatedSave != null;
#endif
            TrackContent.LoadInstalled();
#if WP7
            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            if (store.FileExists("records.bin"))
            using (var file = store.OpenFile("records.bin", FileMode.Open, FileAccess.Read))
            using (var reader = new BinaryReader(file))
                if (file.Length == times.Length * 4)
                    for (int i = 0; i < times.Length; i++) times[i] = reader.ReadInt32();
#else
            if (!silent && File.Exists(saveFile))
            {
                string[] values = File.ReadAllLines(saveFile);
                for (int i = 0; i < Math.Min(times.Length, values.Length); i++) int.TryParse(values[i], out times[i]);
            }
#endif
            Start(0);
        }
        public void Dispose()
        {
            if (music != null) music.Close();
            foreach (var e in effects.Values) e.Close();
            session.Dispose();
            art.Dispose();
        }
        MediaPlayer OpenSound(string path)
        {
#if WP7
            return new MediaPlayer(path);
#else
            var player = new MediaPlayer { IsMuted = muted };
            player.Open(new Uri(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "audio\\" + path + ".wav")));
            return player;
#endif
        }
        void Song(string name)
        {
            if (name == song) return;
            song = name;
            if (music != null) music.Close();
            music = OpenSound("music\\" + song);
#if WP7
            music.Loop();
#else
            music.MediaEnded += delegate { music.Position = TimeSpan.Zero; if (musicOn) music.Play(); };
            music.Volume = .45;
#endif
            if (musicOn) music.Play();
        }
        void Effect(string name)
        {
            if (!soundOn) return;
            if (!effects.TryGetValue(name, out var player)) effects.Add(name, player = OpenSound("sfx\\" + name));
#if WP7
            player.Stop();
#else
            player.Position = TimeSpan.Zero;
#endif
            player.Play();
        }
        void Show(string name)
        {
            screen = name; hover = ""; tick = 0;
            Controls(0, 0);
            edges1 = edges2 = 0;
        }
        public void Start(int level)
        {
            if (level < 0 || level > 15) throw new ArgumentOutOfRangeException(nameof(level));
            if (session != null) session.Dispose();
            session = new RaceSession(level, level != 0 && split, 1, level == 0, 3);
            session.SmoothMotion = smooth;
            clock.Reset();
            Song(level == 0 ? "menu" : "game");
            Show(level == 0 ? "title" : "race");
        }
        public void Controls(byte a, byte b)
        {
            edges1 |= (byte)(a & ~first & 4); edges2 |= (byte)(b & ~second & 4);
            first = a; second = b;
        }
        public void Enter()
        {
            string action = screen switch
            {
                "title" => "play",
                "mode" => "single",
                "single" or "double" => "level:1",
                "paused" => "resume",
                "failed" => "restart",
                "complete" => "next",
                "p1win" or "p2win" => "levels",
                "race" => "pause",
                _ => "back"
            };
            Act(action);
        }
        public void Escape()
        {
            if (Racing) Act("pause");
            else if (screen == "paused") Act("resume");
            else if (session.Track != 0) Act("end");
            else if (screen != "title") Act("back");
        }
        void Act(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            if (action != "sound") Effect("beep1");
            switch (action)
            {
                case "play": Show("mode"); break;
                case "single": case "double": split = action == "double"; total = p1 = p2 = 0; Show(action); break;
                case "back": Show(screen == "single" || screen == "double" ? "mode" : "title"); break;
                case "help": case "credits": case "scores": Show(action); break;
                case "pause": Show("paused"); break;
                case "resume": Show("race"); clock.Reset(); break;
                case "end": Start(0); break;
                case "levels": Start(0); Show(split ? "double" : "single"); break;
                case "next": Start(session.Track == 15 ? 0 : session.Track + 1); break;
                case "restart": Start(session.Track); break;
                case "music": musicOn = !musicOn; if (music != null) { if (musicOn) music.Play(); else music.Pause(); } break;
                case "sound": soundOn = !soundOn; Effect("beep1"); break;
                case "smooth": case "settings": smooth = !smooth; session.SmoothMotion = smooth; break;
                default:
                    if (action.StartsWith("level:", StringComparison.Ordinal)) Start(int.Parse(action.Substring(6)));
                    else throw new InvalidOperationException(action);
                    break;
            }
        }
        void Advance(TimeSpan elapsed)
        {
            tick++;
            if (session.Track == 0)
            {
                if (session.Finished || session.Frame > 1800)
                {
                    session.Dispose();
                    session = new RaceSession(0, false, 1, true, 3) { SmoothMotion = smooth };
                }
                session.Tick(0, 0);
                session.DrainAudio(Ignore);
                return;
            }
            if (!Racing) return;
            byte a = (byte)(first | edges1), b = (byte)(second | edges2);
            edges1 = edges2 = 0;
            session.Tick(split ? a : (byte)(a | b), split ? b : (byte)0);
            session.DrainAudio(Effect);
            if (!session.Finished) return;
            Song("menu");
            if (split)
            {
                if (session.Winner == 0) p1++; else p2++;
                Show(session.Winner == 0 ? "p1win" : "p2win");
                return;
            }
            score = session.LevelScore; total += score;
            int index = session.Track - 1, frames = session.View(0).TimeFrames;
            if (session.PlayerWon && frames > 0 && (times[index] == 0 || frames < times[index]))
            {
                times[index] = frames;
                if (!silent)
                {
#if WP7
                    using (var store = IsolatedStorageFile.GetUserStoreForApplication())
                    using (var writer = new BinaryWriter(store.CreateFile("records.bin")))
                        foreach (int time in times) writer.Write(time);
#else
                    Directory.CreateDirectory(Path.GetDirectoryName(saveFile));
                    File.WriteAllLines(saveFile, Array.ConvertAll(times, t => t.ToString()));
#endif
                }
            }
            Show(session.PlayerWon ? "complete" : "failed");
        }
        static void Ignore(string cue) { }
        public void Update(TimeSpan elapsed) => clock.Advance(elapsed, Advance);
        bool Visible(Item item)
        {
            if (item.Key == "transition" || item.Action is "online" or "submit" or "project-repository") return false;
            if (item.Action == "settings" && screen == "paused") return false;
            if (item.Art == "#1403") return false;
            if (screen == "scores" && (item.Art == "#1120" || item.Action.StartsWith("score-") || item.Key.StartsWith("board-"))) return false;
            return true;
        }
        public void Point(int x, int y, bool click)
        {
            hover = "";
            foreach (var i in art.Menus[screen])
            {
                if (i.Action.Length == 0 || !Visible(i)) continue;
                var f = art.Get(i.Art, i.Index);
                if (f == null) continue;
                float left = i.X + f.X * i.Sx, upper = i.Y + f.Y * i.Sy;
                if (x >= left && x < left + f.Image.Width * i.Sx && y >= upper && y < upper + f.Image.Height * i.Sy)
                    hover = i.Action;
            }
            if (click) Act(hover);
        }
        static string TimeText(int frames) => string.Format("{0}:{1:00}.{2:00}", frames / 1500, frames / 25 % 60, frames % 25 * 4);
        void Menu()
        {
            foreach (var item in art.Menus[screen])
            {
                if (!Visible(item)) continue;
                bool active = hover != "" && hover == item.Action;
                int index = active ? item.Over : item.Index;
                if (item.Key == "help-motion") index = tick;
                if ((item.Action == "music" && !musicOn) || (item.Action == "sound" && !soundOn)) index += 10;
                var f = art.Get(item.Art, index);
                art.Sprite(f, item.X, item.Y, item.Sx, item.Sy);
                string label = item.Label;
                float size = item.LabelScale * item.Scale;
                if (item.Action == "settings" || item.Action == "smooth")
                {
                    label = smooth ? "Smooth: On" : "Smooth: Off";
                    size = .85f;
                }
                switch (item.Key)
                {
                    case "player1Score": label = p1.ToString(); break;
                    case "player2Score": label = p2.ToString(); break;
                    case "levelScore": label = score.ToString(); break;
                    case "totalScore": label = total.ToString(); break;
                }
                if (item.Key.StartsWith("score:"))
                {
                    int t = times[int.Parse(item.Key.Substring(6)) - 1];
                    if (t > 0) { label = TimeText(t); size = .58f; }
                }
                art.Text(label, item.X + item.LabelX, item.Y + item.LabelY, size, size);
            }
            if (screen == "scores")
            {
                for (int i = 0; i < times.Length; i++)
                    art.Text((i + 1).ToString("00") + "   " + (times[i] == 0 ? "--:--.--" : TimeText(times[i])),
                        126 + 149 * (i / 5), 127 + 34 * (i % 5), .71f, .71f);
            }
        }
        public void Draw()
        {
            art.Clear();
            float t = smooth && (Racing || session.Track == 0) ? (float)clock.Interpolation : 1;
            bool dual = session.PlayerViews == 2;
            for (int p = 0; p < session.PlayerViews; p++)
            {
                var data = session.DrawLayers(p, t, 550, dual ? 200 : 400);
                art.Pane(data.Item1, p == 0 ? 0 : 201, dual && p == 0 ? 199 : 400);
            }
            Menu();

        }
    }
}
