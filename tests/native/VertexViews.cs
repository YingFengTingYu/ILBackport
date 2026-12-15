using System;
using System.Runtime.InteropServices;
using WindEngine.Graphics.Geometry;
using WindEngine.Graphics.Rendering;

public static class VertexViews
{
    public static string Run()
    {
        var cache = new RenderConstantCache();
        var vertices = new TriVertex[2];
        vertices[0] = new TriVertex(1f, -2f, 0.25f, 0.75f, 0xff003322);
        var typed = new Span<TriVertex>(vertices);
        var bytes = MemoryMarshal.AsBytes(typed);
        if (bytes.Length != 40 || !cache.UpdateBytes(bytes) || cache.UpdateBytes(bytes))
            throw new Exception("vertex cache");
        bytes[19] = 0xab;
        if (vertices[0].Color != 0xab003322 || !cache.UpdateBytes(bytes) || cache.UpdateBytes(bytes))
            throw new Exception("cache invalidation");
        var data = new byte[42];
        var target = new Span<byte>(data, 1, 40);
        var projected = MemoryMarshal.Cast<byte, TriVertex>(target);
        projected[0] = typed[0];
        projected[1].X = -4f;
        projected[0].Color ^= 0x80;
        ref float u = ref projected[1].U;
        data[32] = 0x40;
        u += projected[0].V;
        if (projected[1].U != 2.75f || data[17] != 0xa2 || data[32] != 0x40 ||
            data[0] != 0 || data[41] != 0) throw new Exception("vertex alias");
        projected.CopyTo(typed);
        if (!cache.UpdateBytes(bytes) || cache.UpdateBytes(target) || vertices[1].X != -4f)
            throw new Exception("vertex copy");
        return BitConverter.ToString(bytes.ToArray());
    }
}
