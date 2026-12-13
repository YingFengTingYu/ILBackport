using System;
using System.IO;
using System.Collections.Generic;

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
                    picture.pixels = Decode(picture.path, length);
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
        readonly LinkedListNode<Picture> node;
        int[] pixels;
        public int[] Pixels => cache.Fetch(this);

        public Picture(Cache cache, string path, int width, int height)
        {
            this.cache = cache;
            this.path = path;
            Width = width;
            Height = height;
            node = new LinkedListNode<Picture>(this);
        }

        static int[] Decode(string path, int length)
        {
#if WP7
            using (var stream = Microsoft.Xna.Framework.TitleContainer.OpenStream(path))
#else
            using (var stream = File.OpenRead(path))
#endif
            using (var file = new BinaryReader(stream))
            {
                int[] values = new int[length];
                int index = 0;
                while (index < length)
                {
                    int count = file.ReadInt32(), color = file.ReadInt32();
                    if (count <= 0 || count > length - index) throw new IOException(path);
                    while (count-- != 0) values[index++] = color;
                }
                return values;
            }
        }
    }
}
