using System;
using System.IO;

namespace WindEditor
{
    public static class Assets
    {
        public static byte[] Read(string name)
        {
#if WP7
            using (var stream = Microsoft.Xna.Framework.TitleContainer.OpenStream("fonts/" + name))
#else
            using (var stream = File.OpenRead(Path.Combine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fonts"), name)))
#endif
            {
                var data = new byte[checked((int)stream.Length)];
                for (int offset = 0; offset < data.Length;)
                {
                    int count = stream.Read(data, offset, data.Length - offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                return data;
            }
        }
    }
}
