using System;
using System.IO;
using System.Reflection;
using System.Collections;
using WindEngine.Audio.Decoding;

static class Media
{
    static string ReadDocument(string text)
    {
        Type type = typeof(Mp3MusicDecoder).Assembly.GetType("WindEngine.UI.Controls.UiMarkdownDocument", true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object doc = type.GetConstructor(flags, null, new[] { typeof(string) }, null).Invoke(new object[] { text });
        string plain = (string)type.GetProperty("PlainText", flags).GetValue(doc, null);
        var links = (IList)type.GetField("Links", flags).GetValue(doc);
        var paragraphs = (IList)type.GetField("Paragraphs", flags).GetValue(doc);
        var first = paragraphs[0];
        var heading = first.GetType().GetField("HeadingId", flags).GetValue(first);
        if (links.Count != 1 || paragraphs.Count < 3 || heading == null || !plain.Contains("左\t右"))
            throw new Exception("Markdown structure " + plain);
        return plain + "\n" + heading + "\n" + links[0] + "\n" + paragraphs.Count;
    }

    static void Audio(string root, string name, IMusicDecoder decoder, BinaryWriter output)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(root, name));
        using (var playback = decoder.Create(data, () => 1, 44100))
        {
            playback.Play(false);
            var samples = new float[4096];
            double energy = 0;
            for (int block = 0; block < 5; block++)
            {
                if (block == 4 && !playback.SetPositionSeconds(0)) throw new Exception("seek " + name);
                Array.Clear(samples, 0, samples.Length);
                playback.MixInto(samples, samples.Length / 2);
                foreach (float sample in samples)
                {
                    if (float.IsNaN(sample) || float.IsInfinity(sample)) throw new Exception("nonfinite");
                    energy += (double)sample * sample;
                    output.Write(sample);
                }
            }
            Console.WriteLine("{0} energy {1:F6}", name, energy);
            if (energy == 0) throw new Exception("silent " + name);
        }
    }
    static int Main(string[] args)
    {
        try
        {
            Console.WriteLine("Runtime {0}, {1} bits", Environment.Version, IntPtr.Size * 8);
            if (Environment.Version.Major != int.Parse(args[2])) return 2;
            string document = ReadDocument("# A Test 中文\n\n**强调** [示例](https://example.com) &amp; `code`\n\n" +
                "| L | R |\n| :--- | ---: |\n| 左 | 右 |\n\n- one\n- two\n\n> quote");
            Console.WriteLine(document);
            File.WriteAllBytes(args[1] + ".txt", System.Text.Encoding.UTF8.GetBytes(document));
            using (var writer = new BinaryWriter(File.Create(args[1])))
            {
                Audio(args[0], "mp3-mono-tone.mp3", new Mp3MusicDecoder(), writer);
                Audio(args[0], "ogg-endian.ogg", new VorbisMusicDecoder(), writer);
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
