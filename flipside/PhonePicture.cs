using System;
using System.IO;
using System.Collections.Generic;
using WindEngine.Graphics.Imaging;

namespace Flipside.Desktop
{
    sealed class Picture
    {
        public sealed class Cache
        {
            const int Limit = 18 * 1024 * 1024 / 4;
            readonly LinkedList<Picture> active = new LinkedList<Picture>();
            int used;
            public int[] Fetch(Picture picture)
            {
                if (picture.pixels == null)
                {
                    int length = checked(picture.Width * picture.Height);
                    while (used + length > Limit && active.Count != 0)
                    {
                        Picture old = active.First.Value;
                        active.RemoveFirst();
                        used -= old.pixels.Length;
                        old.pixels = null;
                    }
                    picture.pixels = picture.Decode();
                    used += length;
                }
                else active.Remove(picture.node);
                active.AddLast(picture.node);
                return picture.pixels;
            }
        }

        public readonly int Width, Height;
        readonly Cache cache;
        readonly string path;
        readonly int byteCount;
        readonly LinkedListNode<Picture> node;
        int[] pixels;
        public int[] Pixels => cache.Fetch(this);

        public Picture(Cache cache, string path, int width, int height, int byteCount)
        {
            this.cache = cache;
            this.path = path;
            this.byteCount = byteCount;
            Width = width;
            Height = height;
            node = new LinkedListNode<Picture>(this);
        }

        int[] Decode()
        {
#if WP7
            using (var stream = Microsoft.Xna.Framework.TitleContainer.OpenStream(path))
#else
            using (var stream = File.OpenRead(path))
#endif
            using (var file = new BinaryReader(stream))
            {
                byte[] png = file.ReadBytes(byteCount);
                if (png.Length != byteCount) throw new EndOfStreamException();
                if (!ImagePixels.TryDecode(png, out int w, out int h, out int[] pixels, out string error))
                    throw new IOException(path + " " + error);
                if (w != Width || h != Height) throw new IOException(path);
                return pixels;
            }
        }
    }
}
