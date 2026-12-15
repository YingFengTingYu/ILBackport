using System;
using System.IO;

namespace ILBackport.Compression;

// One bounded dictionary-free frame per blob, as written by WindPack.
// Format and predefined entropy distributions: RFC 8878, sections 3 and 4.
// Input and output remain borrowed only during Unwrap. Reuse the scratch space.
[PhoneType("ZstdSharp", "ZstdSharp.Decompressor")]
public sealed class Decompressor : IDisposable
{
    readonly byte[] literals = new byte[131072];
    bool disposed;
    public void Dispose() => disposed = true;

    public int Unwrap(ReadOnlySpan<byte> input, Span<byte> output)
    {
        CheckOpen();
        var frame = new Frame(input);
        return frame.Decode(output, literals);
    }

    public Span<byte> Unwrap(ReadOnlySpan<byte> input, int maxDecompressedSize)
    {
        CheckOpen();
        var frame = new Frame(input);
        if (frame.Length < 0 || frame.Length > maxDecompressedSize) throw Invalid();
        var output = new byte[frame.Length];
        frame.Decode(output, literals);
        return output;
    }

    void CheckOpen()
    {
        if (disposed) throw new ObjectDisposedException(nameof(Decompressor));
    }

    static InvalidDataException Invalid() => new InvalidDataException("Invalid or incomplete Zstandard frame.");

    static int Log(int n)
    {
        int bits = 0;
        while (n > 1) { n >>= 1; bits++; }
        return bits;
    }

    ref struct Reader
    {
        readonly ReadOnlySpan<byte> source;
        public int Position;
        public Reader(ReadOnlySpan<byte> data) { source = data; Position = 0; }
        public int Left => source.Length - Position;
        public int Byte() => Left == 0 ? throw Invalid() : source[Position++];
        public int Little(int n)
        {
            int result = 0;
            for (int i = 0; i < n; i++) result |= Byte() << (8*i);
            return result;
        }
        public ReadOnlySpan<byte> Take(int count)
        {
            if ((uint)count > (uint)Left) throw Invalid();
            var result = source.Slice(Position, count);
            Position += count;
            return result;
        }
        public int Forward(ref int offset, int bits)
        {
            int at = Position + (offset >> 3), shift = offset & 7;
            int n = (bits + shift + 7) >> 3;
            if (source.Length - at < n) throw Invalid();
            int word = source[at];
            if (n > 1) word |= source[at+1] << 8;
            if (n > 2) word |= source[at+2] << 16;
            offset += bits;
            return (word >> shift) & ((1 << bits) - 1);
        }
    }

    ref struct Bits
    {
        readonly ReadOnlySpan<byte> data;
        public int Left;
        public Bits(ReadOnlySpan<byte> stream)
        {
            if (stream.Length == 0 || stream[stream.Length-1] == 0) throw Invalid();
            data = stream;
            Left = 8*(stream.Length-1) + Log(stream[stream.Length-1]);
        }
        public int Look(int n)
        {
            if (Left < n) return Look(Left) << (n - Left);
            if (n == 0) return 0;
            int start = Left - n, i = start >> 3;
            int word = data[i];
            if (i + 1 < data.Length) word |= data[i+1] << 8;
            if (n > 9)
            {
                if (i + 2 < data.Length) word |= data[i+2] << 16;
                if (i + 3 < data.Length) word |= data[i+3] << 24;
            }
            return (int)((uint)word >> (start & 7)) & ((1 << n) - 1);
        }
        public int Read(int n)
        {
            if ((uint)n > (uint)Left) throw Invalid();
            if (n > 24) return (Read(n - 16) << 16) | Read(16);
            int value = Look(n);
            Left -= n;
            return value;
        }
    }

    readonly struct Cell(int symbol, int count, int start)
    {
        public readonly int Symbol = symbol, Count = count, Start = start;
        public int Next(ref Bits bits) => Start + bits.Read(Count);
    }

    sealed class Table
    {
        public readonly int LogSize;
        public readonly Cell[] Cells;
        Table(int symbol) { Cells = new[] { new Cell(symbol, 0, 0) }; }
        internal Table(int log, int[] weights)
        {
            LogSize = log;
            int size = 1 << log, high = size - 1;
            int[] next = new int[weights.Length];
            var labels = new byte[size];
            for (int i = 0; i < weights.Length; i++)
            {
                int f = weights[i];
                if (f < 0) { labels[high--] = (byte)i; next[i] = 1; }
                else next[i] = f;
            }
            int step = (size >> 1) + (size >> 3) + 3, pos = 0;
            for (int i = 0; i < weights.Length; i++)
            for (int j = 0; j < weights[i]; j++)
            {
                labels[pos] = (byte)i;
                do { pos = (pos + step) & (size - 1); } while (pos > high);
            }
            if (pos != 0) throw Invalid();
            Cells = new Cell[size];
            for (int i = 0; i < size; i++)
            {
                int symbol = labels[i], n = next[symbol]++;
                int bits = log - Log(n);
                Cells[i] = new Cell(symbol, bits, (n << bits) - size);
            }
        }

        public static Table Read(ref Reader source, int mode, Table predefined, Table last, int symbols, int limit)
        {
            if (mode == 0) return predefined;
            if (mode == 1)
            {
                int symbol = source.Byte();
                if (symbol >= symbols) throw Invalid();
                return new Table(symbol);
            }
            if (mode == 3) return last ?? throw Invalid();
            int bit = 0, log = source.Forward(ref bit, 4) + 5;
            if (log > limit) throw Invalid();
            int left = 1 << log, index = 0;
            int[] probabilities = new int[symbols];
            while (left > 0)
            {
                if (index >= symbols) throw Invalid();
                int bits = Log(left + 1), threshold = 1 << bits;
                int cut = 2*threshold - 2 - left;
                int n = source.Forward(ref bit, bits);
                if (n >= cut && source.Forward(ref bit, 1) != 0) n += threshold - cut;
                probabilities[index++] = --n;
                left -= n < 0 ? 1 : n;
                if (n != 0) continue;
                int extra;
                do
                {
                    extra = source.Forward(ref bit, 2);
                    index += extra;
                    if (index >= symbols) throw Invalid();
                } while (extra == 3);
            }
            if (left != 0) throw Invalid();
            source.Take((bit + 7) / 8);
            return new Table(log, probabilities);
        }
    }
    static readonly Table DefaultLiterals = new Table(6, new[] {
        4,3,2,2,2,2,2,2,2,2,2,2,2,1,1,1, 2,2,2,2,2,2,2,2,2,3,2,1,1,1,1,1, -1,-1,-1,-1 });
    static readonly Table DefaultMatches = new Table(6, new[] {
        1,4,3,2,2,2,2,2,2,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,
        1,1,1,1,1,1,1,1,1,1,1,1,1,1,-1,-1, -1,-1,-1,-1,-1 });
    static readonly Table DefaultOffsets = new Table(5, new[] {
        1,1,1,1,1,1,2,2,2,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,-1,-1,-1,-1,-1 });

    sealed class Huffman
    {
        readonly Cell[] codes;
        readonly int depth;
        public Huffman(ref Reader source)
        {
            int header = source.Byte();
            int[] weights = new int[256];
            int count = 0;
            if (header >= 128)
            {
                int length = header - 127;
                while (count < length)
                {
                    int pair = source.Byte();
                    weights[count++] = pair >> 4;
                    if (count < length) weights[count++] = pair & 15;
                }
            }
            else
            {
                var compressed = new Reader(source.Take(header));
                var table = Table.Read(ref compressed, 2, null, null, 12, 6);
                var bits = new Bits(compressed.Take(compressed.Left));
                int first = bits.Read(table.LogSize), second = bits.Read(table.LogSize);
                while (true)
                {
                    if (count >= 254) throw Invalid();
                    var cell = table.Cells[first];
                    weights[count++] = cell.Symbol;
                    if (bits.Left < cell.Count)
                    {
                        weights[count++] = table.Cells[second].Symbol;
                        break;
                    }
                    first = second;
                    second = cell.Next(ref bits);
                }
            }
            int sum = 0;
            for (int i = 0; i < count; i++)
            {
                int weight = weights[i];
                if (weight > 11) throw Invalid();
                if (weight > 0) sum += 1 << (weight - 1);
            }
            depth = Log(sum) + 1;
            int remaining = (1 << depth) - sum;
            if (sum == 0 || depth > 11 || (remaining & (remaining - 1)) != 0) throw Invalid();
            weights[count++] = Log(remaining) + 1;
            codes = new Cell[1 << depth];
            int index = 0;
            for (int w = 1; w <= depth; w++)
            for (int i = 0; i < count; i++)
                if (weights[i] == w)
                    for (int n = 1 << (w - 1); n != 0; n--) codes[index++] = new Cell(i, depth + 1 - w, 0);
            if (index != codes.Length) throw Invalid();
        }

        public void Decode(ReadOnlySpan<byte> data, byte[] target, int offset, int count)
        {
            var bits = new Bits(data);
            for (int i = 0; i < count; i++)
            {
                var cell = codes[bits.Look(depth)];
                if (cell.Count > bits.Left) throw Invalid();
                bits.Left -= cell.Count;
                target[offset+i] = (byte)cell.Symbol;
            }
            if (bits.Left != 0) throw Invalid();
        }
    }

    static readonly int[] LiteralBase = { 16,18,20,22,24,28,32,40,48 };
    static readonly int[] LiteralBits = { 1,1,1,1,2,2,3,3,4 };
    static readonly int[] MatchBase = { 35,37,39,41,43,47,51,59,67,83,99 };
    static readonly int[] MatchBits = { 1,1,1,1,2,2,3,3,4,4,5 };

    ref struct Frame
    {
        Reader frame;
        Huffman tree;
        Table ll, of, ml;
        int first, second, third;
        readonly int window;
        readonly bool checksum;
        public readonly int Length;

        public Frame(ReadOnlySpan<byte> input)
        {
            this = default;
            frame = new Reader(input);
            if ((uint)frame.Little(4) != 0xfd2fb528) throw Invalid();
            int descriptor = frame.Byte();
            if ((descriptor & 8) != 0) throw Invalid();
            bool single = (descriptor & 32) != 0;
            checksum = (descriptor & 4) != 0;
            if (!single)
            {
                int code = frame.Byte();
                if ((code >> 3) > 20) throw new NotSupportedException("Zstandard window exceeds supported size.");
                int size = 1024 << (code >> 3);
                window = size + (size >> 3) * (code & 7);
            }
            int dict = descriptor & 3;
            if (dict != 0 && frame.Little(1 << (dict - 1)) != 0)
                throw new NotSupportedException("A Zstandard dictionary is required.");
            int flag = descriptor >> 6;
            int bytes = flag == 0 && !single ? 0 : 1 << flag;
            Length = bytes == 0 ? -1 : frame.Little(Math.Min(4, bytes));
            if (bytes != 0 && Length < 0 || bytes == 8 && frame.Little(4) != 0) throw Invalid();
            if (bytes == 2) Length += 256;
            if (single) window = Length;
            first = 1; second = 4; third = 8;
        }

        public int Decode(Span<byte> output, byte[] literals)
        {
            if (Length > output.Length) throw Invalid();
            if (Length >= 0) output = output.Slice(0, Length);
            int written = 0, header;
            do
            {
                header = frame.Little(3);
                int size = header >> 3;
                int limit = Math.Min(window, 131072);
                if (size > limit) throw Invalid();
                switch ((header >> 1) & 3)
                {
                    case 0:
                        if (size > output.Length - written) throw Invalid();
                        frame.Take(size).CopyTo(output.Slice(written));
                        written += size;
                        break;
                    case 1:
                        if (size > output.Length - written) throw Invalid();
                        output.Slice(written, size).Fill((byte)frame.Byte());
                        written += size;
                        break;
                    case 2:
                        var block = new Reader(frame.Take(size));
                        int maximum = written + Math.Min(output.Length - written, limit);
                        written = Expand(ref block, literals, output.Slice(0, maximum), written);
                        break;
                    default: throw Invalid();
                }
            } while ((header & 1) == 0);
            if (Length >= 0 && Length != written) throw Invalid();
            if (checksum && (uint)frame.Little(4) != Hash(output.Slice(0, written))) throw Invalid();
            if (frame.Left != 0) throw Invalid();
            return written;
        }

        int Literals(ref Reader block, byte[] target)
        {
            int header = block.Byte(), type = header & 3, form = (header >> 2) & 3;
            if (type < 2)
            {
                int count = (form & 1) == 0 ? header >> 3 : (header >> 4) | (block.Little(form == 1 ? 1 : 2) << 4);
                if (count > target.Length) throw Invalid();
                if (type == 0) block.Take(count).CopyTo(target);
                else new Span<byte>(target, 0, count).Fill((byte)block.Byte());
                return count;
            }
            int bits = form <= 1 ? 10 : form == 2 ? 14 : 18;
            long sizes = ((uint)header >> 4) | ((long)(uint)block.Little(form <= 1 ? 2 : form+1) << 4);
            int length = (int)(sizes & ((1 << bits) - 1));
            if (length > target.Length) throw Invalid();
            var data = new Reader(block.Take((int)(sizes >> bits)));
            if (type == 2) tree = new Huffman(ref data);
            if (tree == null) throw Invalid();
            if (form == 0) tree.Decode(data.Take(data.Left), target, 0, length);
            else
            {
                int part = (length + 3) >> 2;
                if (length < 3*part) throw Invalid();
                int a = data.Little(2), b = data.Little(2), c = data.Little(2);
                tree.Decode(data.Take(a), target, 0, part);
                tree.Decode(data.Take(b), target, part, part);
                tree.Decode(data.Take(c), target, 2*part, part);
                tree.Decode(data.Take(data.Left), target, 3*part, length - 3*part);
            }
            return length;
        }

        int Distance(int value, bool noLiterals)
        {
            int distance;
            if (value > 3) distance = value - 3;
            else
            {
                if (noLiterals) value++;
                if (value == 1) return first;
                if (value == 2)
                {
                    distance = second; second = first; first = distance;
                    return distance;
                }
                distance = value == 3 ? third : first - 1;
            }
            third = second; second = first; first = distance;
            return distance;
        }

        int Expand(ref Reader block, byte[] literals, Span<byte> output, int pos)
        {
            int total = Literals(ref block, literals);
            int n = block.Byte(), cursor = 0;
            if (n == 255) n = 0x7f00 + block.Little(2);
            else if (n > 127) n = (n - 128)*256 + block.Byte();
            if (n > 0)
            {
                int modes = block.Byte();
                if ((modes & 3) != 0) throw Invalid();
                ll = Table.Read(ref block, modes >> 6, DefaultLiterals, ll, 36, 9);
                of = Table.Read(ref block, (modes >> 4) & 3, DefaultOffsets, of, 32, 8);
                ml = Table.Read(ref block, (modes >> 2) & 3, DefaultMatches, ml, 53, 9);
                var bits = new Bits(block.Take(block.Left));
                int l = bits.Read(ll.LogSize), o = bits.Read(of.LogSize), m = bits.Read(ml.LogSize);
                while (n-- > 0)
                {
                    Cell offset = of.Cells[o], match = ml.Cells[m], run = ll.Cells[l];
                    int oc = offset.Symbol, mc = match.Symbol, lc = run.Symbol;
                    if (oc > 30) throw Invalid();
                    int value = (1 << oc) + bits.Read(oc);
                    int copies = mc < 32 ? mc+3 : mc < 43 ? MatchBase[mc-32] + bits.Read(MatchBits[mc-32]) :
                        (1 << (mc-36)) + 3 + bits.Read(mc-36);
                    int plain = lc < 16 ? lc : lc < 25 ? LiteralBase[lc-16] + bits.Read(LiteralBits[lc-16]) :
                        (1 << (lc-19)) + bits.Read(lc-19);
                    if (plain > total - cursor || plain + copies > output.Length - pos) throw Invalid();
                    for (int i = 0; i < plain; i++) output[pos++] = literals[cursor++];
                    int distance = Distance(value, plain == 0);
                    if (distance <= 0 || distance > pos || distance > window) throw Invalid();
                    if (copies < 32)
                    {
                        for (int i = 0; i < copies; i++,pos++) output[pos] = output[pos-distance];
                    }
                    else
                    {
                        // Matches may repeat their own output. Grow a fully initialized prefix
                        // instead of copying unread bytes when the match overlaps its source.
                        int source = pos - distance;
                        while (copies > 0)
                        {
                            int count = Math.Min(pos - source, copies);
                            output.Slice(source, count).CopyTo(output.Slice(pos, count));
                            pos += count;
                            copies -= count;
                        }
                    }
                    if (n > 0)
                    {
                        l = run.Next(ref bits);
                        m = match.Next(ref bits);
                        o = offset.Next(ref bits);
                    }
                }
                if (bits.Left != 0) throw Invalid();
            }
            if (block.Left != 0 || total - cursor > output.Length - pos) throw Invalid();
            while (cursor < total) output[pos++] = literals[cursor++];
            return pos;
        }
    }

    // Zstandard frame checksum is the low word of XXH64 with seed 0.
    const ulong P1 = 11400714785074694791UL, P2 = 14029467366897019727UL, P3 = 1609587929392839161UL;
    const ulong P4 = 9650029242287828579UL, P5 = 2870177450012600261UL;
    static ulong Rotate(ulong x, int n) => x << n | x >> (64-n);
    static ulong Round(ulong x, ulong y) => Rotate(x + y*P2, 31)*P1;
    static ulong Merge(ulong h, ulong x) => (h ^ Round(0, x))*P1 + P4;
    static ulong Word(ref Reader r) => (uint)r.Little(4) | ((ulong)(uint)r.Little(4) << 32);
    static uint Hash(ReadOnlySpan<byte> bytes)
    {
        var r = new Reader(bytes);
        ulong h = P5;
        if (r.Left >= 32)
        {
            ulong a = unchecked(P1+P2), b = P2, c = 0, d = unchecked(0UL-P1);
            while (r.Left >= 32)
            {
                a = Round(a, Word(ref r)); b = Round(b, Word(ref r));
                c = Round(c, Word(ref r)); d = Round(d, Word(ref r));
            }
            h = Rotate(a,1)+Rotate(b,7)+Rotate(c,12)+Rotate(d,18);
            h = Merge(Merge(Merge(Merge(h,a),b),c),d);
        }
        h += (uint)bytes.Length;
        while (r.Left >= 8) h = Rotate(h ^ Round(0, Word(ref r)), 27)*P1 + P4;
        if (r.Left >= 4) h = Rotate(h ^ (uint)r.Little(4)*P1, 23)*P2 + P3;
        while (r.Left > 0) h = Rotate(h ^ (uint)r.Byte()*P5, 11)*P1;
        h = (h ^ (h >> 33))*P2;
        h = (h ^ (h >> 29))*P3;
        return (uint)(h ^ (h >> 32));
    }
}
