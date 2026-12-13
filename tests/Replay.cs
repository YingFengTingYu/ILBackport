using System;
using System.Globalization;
using System.Threading;
using System.IO;
using Flipside.Game;
using Flipside.Game.Racing;

class Replay
{
    static int Main(string[] args)
    {
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Console.Error.WriteLine("Replay CLR {0}, Game {1}", Environment.Version, typeof(RaceSession).Assembly.ImageRuntimeVersion);
            int frames = args.Length > 0 ? int.Parse(args[0]) : 180;
            int last = args.Length > 1 ? int.Parse(args[1]) : 15;
            int first = args.Length > 2 ? int.Parse(args[2]) : 0;
            bool finish = args.Length > 3;
            TrackContent.LoadInstalled();
            Console.WriteLine(((Fix)0.123456789).ToString());
            Console.WriteLine((Fix.FromRaw((Int128)1 << 100) / (Fix)12345).ToString());
            for (int i = first; i <= last; i++)
            {
                var inputs = finish ? File.ReadAllBytes(Path.Combine(args[3], i == 1 ? "track1-dual.inputs" : "track" + i.ToString("D2") + "-dual.inputs")) : null;
                if (finish) frames = inputs.Length / 2;
                bool split = finish || i != 0 && (i % 2) == 0;
                using (var game = new RaceSession(i, split, finish ? 37u : 7351u, i == 0, 3))
                {
                    game.SmoothMotion = true;
                    for (int f = 1; f <= frames; f++)
                    {
                        if (finish) game.Tick(inputs[2 * f - 2], inputs[2 * f - 1]);
                        else game.Tick((byte)(f % 37 == 0 ? 6 : 2), (byte)(f % 53 == 0 ? 5 : 2));
                        if (f == 1 || f % 15 == 0 || f == frames)
                        {
                            for (int p = 0; p < game.PlayerViews; p++)
                            {
                                var draw = game.DrawLayers(p, 0.5f, 550, null);
                                if (draw.Item1.Count < 1) throw new Exception("No scene");
                                Console.WriteLine("draw {0} {1} {2} {3} {4} {5}", i, f, p, draw.Item1.Count, draw.Item2, draw.Item3);
                            }
                        }
                        Console.WriteLine("{0} {1} {2:X8}", i, f, game.Checksum());
                        if (game.Finished) break;
                    }
                    if (finish && (!game.Finished || game.Frame != frames)) throw new Exception("Wrong finish time");
                    if (finish && i == 1 && (game.Checksum() != 0x239D3D68u || game.Winner != 0 || game.LevelScore != 1331 || game.Frame != 2660))
                        throw new Exception("Track 1 differs from Flipside ReplayChecks");
                    if (game.Finished) Console.WriteLine("Winner {0} at {1}, score {2}, checksum {3:X8}", game.Winner, game.Frame, game.LevelScore, game.Checksum());
                }
                Console.Error.WriteLine("Track " + i + " passed");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
