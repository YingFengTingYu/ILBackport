using System;
using System.IO;
using ICSharpCode.SharpZipLib.Zip.Compression;
using StbImageSharp;

namespace ILBackport.Images;

// A narrowly scoped port for the RGBA requests issued by WindEngine. Each IDAT
// is fed to one zlib decoder. Keep two scanlines instead of a second full image.
[PhoneOperations("StbImageSharp", "StbImageSharp.ImageResult")]
[PhoneOperations("StbImageSharp", "StbImageSharp.StbImage")]
public sealed class Png
{
    const int MaxPixels = 16 * 1024 * 1024;
    const int MaxChunk = 64 * 1024 * 1024;
    const uint IHDR = 0x49484452, PLTE = 0x504c5445, IDAT = 0x49444154, IEND = 0x49454e44, TRNS = 0x74524e53;
    readonly Stream stream;
    readonly byte[] block = new byte[8192];
    readonly Inflater inflater = new Inflater();
    static readonly uint[] CrcTable = BuildTable();
    int width, height, depth, kind, channels, step, row, used;
    byte[] pixels, current, previous, palette, transparency;
    uint checksum;

    Png(Stream input) => stream = input ?? throw new ArgumentNullException(nameof(input));

    public static ImageResult FromMemory(byte[] input, ColorComponents requested)
    {
        using var stream = new MemoryStream(input, false);
        return FromStream(stream, requested);
    }

    public static ImageResult FromStream(Stream stream, ColorComponents requested)
    {
        if (requested != ColorComponents.RedGreenBlueAlpha)
            throw new NotSupportedException("The PNG port outputs RGBA pixels.");
        return new Png(stream).Read();
    }

    static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint c = i;
            for (int b = 0; b < 8; b++)
                c = (c >> 1) ^ ((c & 1) == 0 ? 0 : 0xedb88320u);
            table[i] = c;
        }
        return table;
    }

    void Fill(int count, bool crc)
    {
        for (int n = 0; n < count;)
        {
            int read = stream.Read(block, n, count - n);
            if (read <= 0) throw new EndOfStreamException();
            n += read;
        }
        if (crc)
            for (int i = 0; i < count; i++)
                checksum = CrcTable[(checksum ^ block[i]) & 255] ^ (checksum >> 8);
    }

    uint Word(int i) => (uint)(block[i] << 24 | block[i + 1] << 16 | block[i + 2] << 8 | block[i + 3]);

    ImageResult Read()
    {
        Fill(8, false);
        if (Word(0) != 0x89504e47 || Word(4) != 0x0d0a1a0a)
            throw new InvalidDataException("Expected PNG signature.");
        bool started = false, ended = false;
        while (true)
        {
            Fill(4, false);
            uint size = Word(0);
            if (size > MaxChunk) throw new InvalidDataException("PNG chunk too large.");
            int count = (int)size;
            checksum = uint.MaxValue;
            Fill(4, true);
            uint tag = Word(0);
            if (width == 0 && tag != IHDR) throw new InvalidDataException("Missing IHDR.");
            if (started && tag != IDAT) ended = true;
            switch (tag)
            {
                case IHDR:
                    if (width != 0 || count != 13) throw new InvalidDataException("Invalid IHDR.");
                    Header();
                    break;
                case PLTE:
                    if (started || palette != null || transparency != null || count == 0 || count > 768 ||
                        count % 3 != 0 || kind == 0 || kind == 4 || kind == 3 && count / 3 > 1 << depth)
                        throw new InvalidDataException("Invalid PLTE.");
                    Fill(count, true);
                    palette = new byte[count];
                    Array.Copy(block, palette, count);
                    break;
                case TRNS:
                    if (started || transparency != null || !(kind == 0 && count == 2 || kind == 2 && count == 6 ||
                        kind == 3 && palette != null && count > 0 && count <= palette.Length / 3))
                        throw new InvalidDataException("Invalid tRNS.");
                    Fill(count, true);
                    transparency = new byte[count];
                    Array.Copy(block, transparency, count);
                    break;
                case IDAT:
                    if (ended || kind == 3 && palette == null) throw new InvalidDataException("Invalid IDAT order.");
                    started = true;
                    while (count > 0)
                    {
                        int n = Math.Min(count, block.Length);
                        Fill(n, false);
                        Decode(n);
                        count -= n;
                    }
                    break;
                case IEND:
                    if (count != 0 || !started || !inflater.IsFinished || row != height || used != 0)
                        throw new InvalidDataException("Incomplete PNG.");
                    break;
                default:
                    if ((tag & 0x20000000) == 0) throw new NotSupportedException("Unknown critical PNG chunk.");
                    while (count > 0)
                    {
                        int n = Math.Min(count, block.Length);
                        Fill(n, true);
                        count -= n;
                    }
                    break;
            }
            Fill(4, false);
            // Match the source decoder on files with stale IDAT checksums
            // (including Flipside's transparent placeholder). The zlib decoder
            // verifies the Adler-32 of the complete decompressed byte stream.
            if (tag != IDAT && Word(0) != ~checksum) throw new InvalidDataException("PNG CRC mismatch.");
            if (tag == IEND)
                return new ImageResult
                {
                    Width = width, Height = height, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha,
                    SourceComp = (ColorComponents)((kind == 3 ? 3 : channels) + (transparency == null ? 0 : 1))
                };
        }
    }

    public static bool Dimensions(Stream stream, out int width, out int height)
    {
        var image = new Png(stream);
        image.Fill(8, false);
        if (image.Word(0) != 0x89504e47 || image.Word(4) != 0x0d0a1a0a)
            throw new NotSupportedException("Only PNG encoded glyph images are available.");
        image.Fill(4, false);
        if (image.Word(0) != 13) throw new InvalidDataException("Invalid IHDR size.");
        image.checksum = uint.MaxValue;
        image.Fill(4, true);
        if (image.Word(0) != IHDR) throw new InvalidDataException("Missing IHDR.");
        image.Header(false);
        image.Fill(4, false);
        if (image.Word(0) != ~image.checksum) throw new InvalidDataException("Invalid IHDR checksum.");
        width = image.width;
        height = image.height;
        return true;
    }

    // TIFF Deflate is zlib-wrapped. Never allow a short or oversized decode
    // to be treated as a valid strip, even if the caller's buffer filled.
    public static void Inflate(ReadOnlyMemory<byte> source, byte[] output) => DecodeBlock(source.ToArray(), output, false);

    // Span arguments are bounded views of the original pinned arrays, including
    // any offset. These callers require an exact decode and verify the result.
    public static int stbi_zlib_decode_buffer(Span<byte> dest, int size, Span<byte> input, int count)
        => DecodeWindow(dest, size, input, count, false);
    public static int stbi_zlib_decode_noheader_buffer(Span<byte> dest, int size, Span<byte> input, int count)
        => DecodeWindow(dest, size, input, count, true);

    static int DecodeWindow(Span<byte> dest, int size, Span<byte> input, int count, bool raw)
    {
        var target = dest.Slice(0, size);
        var output = new byte[size];
        DecodeBlock(input.Slice(0, count).ToArray(), output, raw);
        output.AsSpan().CopyTo(target);
        return size;
    }

    static void DecodeBlock(byte[] source, byte[] output, bool raw)
    {
        var zlib = new Inflater(raw);
        zlib.SetInput(source);
        int count = 0;
        try
        {
            while (!zlib.IsFinished)
            {
                if (count == output.Length)
                {
                    if (zlib.Inflate(new byte[1], 0, 1) != 0) throw new InvalidDataException("Oversized Deflate block.");
                    break;
                }
                int n = zlib.Inflate(output, count, output.Length - count);
                if (n == 0) break;
                count += n;
            }
        }
        catch (ICSharpCode.SharpZipLib.SharpZipBaseException)
        {
            throw new InvalidDataException("Invalid Deflate block.");
        }
        if (!zlib.IsFinished || count != output.Length) throw new InvalidDataException("Incomplete Deflate block.");
    }

    void Header(bool allocate = true)
    {
        Fill(13, true);
        width = (int)Word(0);
        height = (int)Word(4);
        if (width <= 0 || height <= 0 || width > MaxPixels / height)
            throw new InvalidDataException("Invalid PNG dimensions.");
        depth = block[8];
        kind = block[9];
        channels = kind switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || !(depth == 8 || channels == 1 && depth is 1 or 2 or 4) ||
            block[10] != 0 || block[11] != 0 || block[12] != 0)
            throw new NotSupportedException("Only non-interlaced PNGs with up to eight bits per channel are supported.");
        if (!allocate) return;
        step = (channels * depth + 7) / 8;
        current = new byte[1 + (width * channels * depth + 7) / 8];
        previous = new byte[current.Length];
        pixels = new byte[width * height * 4];
    }

    void Decode(int count)
    {
        if (inflater.IsFinished) throw new InvalidDataException("Trailing IDAT data.");
        inflater.SetInput(block, 0, count);
        while (true)
        {
            int n = inflater.Inflate(current, used, current.Length - used);
            if (n > 0)
            {
                if (row >= height) throw new InvalidDataException("Excess PNG data.");
                used += n;
                if (used == current.Length)
                {
                    Unfilter();
                    Expand();
                    byte[] swap = current;
                    current = previous;
                    previous = swap;
                    row++;
                    used = 0;
                }
                continue;
            }
            if (inflater.IsFinished)
            {
                if (inflater.RemainingInput != 0) throw new InvalidDataException("Trailing compressed data.");
                return;
            }
            if (!inflater.IsNeedingInput || inflater.IsNeedingDictionary)
                throw new InvalidDataException("Invalid PNG deflate stream.");
            return;
        }
    }

    void Unfilter()
    {
        int filter = current[0];
        if (filter > 4) throw new InvalidDataException("Invalid PNG filter.");
        if (filter == 0) return;
        for (int i = 1; i < current.Length; i++)
        {
            int a = i > step ? current[i - step] : 0, b = previous[i];
            int predictor = filter switch
            {
                1 => a, 2 => b, 3 => (a + b) >> 1,
                _ => Paeth(a, b, i > step ? previous[i - step] : 0)
            };
            current[i] = unchecked((byte)(current[i] + predictor));
        }
    }

    static int Paeth(int a, int b, int c)
    {
        int da = Math.Abs(b - c), db = Math.Abs(a - c), dc = Math.Abs(a + b - 2 * c);
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }

    int Key(int i) => transparency[i] * 256 + transparency[i + 1];

    void Expand()
    {
        int target = row * width * 4;
        if (kind == 6)
        {
            Buffer.BlockCopy(current, 1, pixels, target, width * 4);
            return;
        }
        int mask = (1 << depth) - 1;
        for (int x = 0; x < width; x++, target += 4)
        {
            int src = 1 + x * channels;
            int r, g, b, a = 255;
            if (kind == 2)
            {
                r = current[src]; g = current[src + 1]; b = current[src + 2];
                if (transparency != null && r == Key(0) && g == Key(2) && b == Key(4)) a = 0;
            }
            else if (kind == 4)
            {
                r = g = b = current[src];
                a = current[src + 1];
            }
            else
            {
                int bit = x * depth;
                int value = current[1 + (bit >> 3)] >> (8 - depth - (bit & 7)) & mask;
                if (kind == 3)
                {
                    int p = value * 3;
                    if (p >= palette.Length) throw new InvalidDataException("Invalid palette index.");
                    r = palette[p]; g = palette[p + 1]; b = palette[p + 2];
                    if (transparency != null && value < transparency.Length) a = transparency[value];
                }
                else
                {
                    r = g = b = value * 255 / mask;
                    if (transparency != null && value == Key(0)) a = 0;
                }
            }
            pixels[target] = (byte)r;
            pixels[target + 1] = (byte)g;
            pixels[target + 2] = (byte)b;
            pixels[target + 3] = (byte)a;
        }
    }
}

[PhoneType("StbImageSharp", "StbImageSharp.ImageInfo")]
public struct ImageInfo
{
    public int Width, Height;
    public static ImageInfo? FromStream(Stream stream) =>
        Png.Dimensions(stream, out int width, out int height) ? new ImageInfo { Width = width, Height = height } : null;
}
