namespace RailWerkz.Vulkan;

/// Block compression for textures made at run time: BC1 (colour, 4 bits a pixel), BC4 (one channel, 4 bits) and BC5 (two channels,
/// 8 bits), each 4 x 4 pixels a block, and the mip chains to compress. Range fitting: each block's end points the bounds of its pixels
/// (pulled in a sixteenth, so the bulk of them land on the palette rather than its ends), each pixel the nearest of the palette.
/// Rows of blocks go out over every core.
public static class BlockCompress
{
    public enum Kind
    {
        /// sRGB colour (RGB of RGBA8), BC1.
        Color,
        /// A tangent-space normal map's x and y (R and G), BC5; z is rebuilt where it's read.
        Normal,
        /// Two data channels (R and G: ambient occlusion and roughness), BC5.
        TwoChannels,
        /// One data channel (R), BC4.
        OneChannel,
        /// Three data channels (R, G and B: a model's ambient occlusion, roughness and metalness), BC1, as they are (not sRGB).
        Data,
    }

    public static int BlockBytes(Kind kind) => kind is Kind.Color or Kind.OneChannel or Kind.Data ? 8 : 16;

    /// An RGBA8 image (any size) as its whole mip chain, compressed: every level's blocks one after another, and where each level starts
    /// (each level half the last each way, down to a pixel; a level a block doesn't fit repeats its edge).
    public static (byte[] Data, (int Offset, int Width, int Height)[] Levels) Chain(byte[] rgba, int width, int height, Kind kind)
    {
        var levels = new List<(int Offset, int Width, int Height)>();
        var pieces = new List<byte[]>();
        var offset = 0;
        var level = rgba;
        for (var (w, h) = (width, height); ; (w, h) = (Math.Max(w / 2, 1), Math.Max(h / 2, 1)))
        {
            var blocks = Compress(level, w, h, kind);
            levels.Add((offset, w, h));
            pieces.Add(blocks);
            offset += blocks.Length;
            if (w == 1 && h == 1)
                break;
            level = Half(level, w, h, kind);
        }

        var data = new byte[offset];
        for (var k = 0; k < pieces.Count; k++)
            pieces[k].CopyTo(data, levels[k].Offset);
        return (data, [.. levels]);
    }

    // --- Mips. ---

    private static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(i =>
    {
        var c = i / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    })];

    private static byte ToSrgb(float linear)
    {
        var c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(c * 255f), 0, 255);
    }

    /// The next level down: each pixel the average of four (colour averaged as light, in linear; a normal's direction averaged and
    /// made whole again; data as it is).
    private static byte[] Half(byte[] rgba, int width, int height, Kind kind)
    {
        var (halfWidth, halfHeight) = (Math.Max(width / 2, 1), Math.Max(height / 2, 1));
        var result = new byte[halfWidth * halfHeight * 4];
        Parallel.For(0, halfHeight, y =>
        {
            for (var x = 0; x < halfWidth; x++)
            {
                int At(int dx, int dy) => (Math.Min(y * 2 + dy, height - 1) * width + Math.Min(x * 2 + dx, width - 1)) * 4;
                var (a, b, c, d) = (At(0, 0), At(1, 0), At(0, 1), At(1, 1));
                var o = (y * halfWidth + x) * 4;
                switch (kind)
                {
                    case Kind.Color:
                        for (var ch = 0; ch < 3; ch++)
                            result[o + ch] = ToSrgb((ToLinear[rgba[a + ch]] + ToLinear[rgba[b + ch]] + ToLinear[rgba[c + ch]] + ToLinear[rgba[d + ch]]) * 0.25f);
                        result[o + 3] = 255;
                        break;
                    case Kind.Normal:
                    {
                        float N(int i, int ch) => rgba[i + ch] / 127.5f - 1f;
                        var nx = N(a, 0) + N(b, 0) + N(c, 0) + N(d, 0);
                        var ny = N(a, 1) + N(b, 1) + N(c, 1) + N(d, 1);
                        var nz = 0f;
                        foreach (var i in (ReadOnlySpan<int>)[a, b, c, d])
                            nz += MathF.Sqrt(MathF.Max(0f, 1f - N(i, 0) * N(i, 0) - N(i, 1) * N(i, 1)));
                        var length = MathF.Max(MathF.Sqrt(nx * nx + ny * ny + nz * nz), 1e-6f);
                        result[o] = (byte)Math.Clamp((int)MathF.Round((nx / length * 0.5f + 0.5f) * 255f), 0, 255);
                        result[o + 1] = (byte)Math.Clamp((int)MathF.Round((ny / length * 0.5f + 0.5f) * 255f), 0, 255);
                        result[o + 2] = 255;
                        result[o + 3] = 255;
                        break;
                    }
                    default:
                        for (var ch = 0; ch < 4; ch++)
                            result[o + ch] = (byte)((rgba[a + ch] + rgba[b + ch] + rgba[c + ch] + rgba[d + ch] + 2) / 4);
                        break;
                }
            }
        });
        return result;
    }

    // --- Blocks. ---

    private static byte[] Compress(byte[] rgba, int width, int height, Kind kind)
    {
        var (across, down) = ((width + 3) / 4, (height + 3) / 4);
        var bytes = BlockBytes(kind);
        var output = new byte[across * down * bytes];
        Parallel.For(0, down, by =>
        {
            Span<byte> block = stackalloc byte[64];
            for (var bx = 0; bx < across; bx++)
            {
                // (The block's pixels, edges repeated where a level's smaller than a block or doesn't fill its last.)
                for (var py = 0; py < 4; py++)
                    for (var px = 0; px < 4; px++)
                    {
                        var (x, y) = (Math.Min(bx * 4 + px, width - 1), Math.Min(by * 4 + py, height - 1));
                        var i = (y * width + x) * 4;
                        var o = (py * 4 + px) * 4;
                        (block[o], block[o + 1], block[o + 2], block[o + 3]) = (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
                    }

                var target = output.AsSpan((by * across + bx) * bytes, bytes);
                switch (kind)
                {
                    case Kind.Color or Kind.Data:
                        Bc1(block, target);
                        break;
                    case Kind.OneChannel:
                        Bc4(block, 0, target);
                        break;
                    default:
                        Bc4(block, 0, target[..8]);
                        Bc4(block, 1, target[8..]);
                        break;
                }
            }
        });
        return output;
    }

    private static ushort To565(int r, int g, int b) => (ushort)(((r * 31 + 127) / 255) << 11 | ((g * 63 + 127) / 255) << 5 | ((b * 31 + 127) / 255));

    private static (int R, int G, int B) From565(ushort c)
    {
        var (r, g, b) = (c >> 11 & 31, c >> 5 & 63, c & 31);
        return ((r << 3) | (r >> 2), (g << 2) | (g >> 4), (b << 3) | (b >> 2));
    }

    /// One BC1 block (four-colour mode) from 16 RGBA pixels.
    private static void Bc1(ReadOnlySpan<byte> px, Span<byte> output)
    {
        int r0 = 255, g0 = 255, b0 = 255, r1 = 0, g1 = 0, b1 = 0;
        for (var i = 0; i < 16; i++)
        {
            var (r, g, b) = (px[i * 4], px[i * 4 + 1], px[i * 4 + 2]);
            (r0, g0, b0) = (Math.Min(r0, r), Math.Min(g0, g), Math.Min(b0, b));
            (r1, g1, b1) = (Math.Max(r1, r), Math.Max(g1, g), Math.Max(b1, b));
        }

        // (Pulled in a sixteenth of the range at each end.)
        var (ir, ig, ib) = ((r1 - r0) >> 4, (g1 - g0) >> 4, (b1 - b0) >> 4);
        var max = To565(Math.Min(r1 - ir, 255), Math.Min(g1 - ig, 255), Math.Min(b1 - ib, 255));
        var min = To565(Math.Max(r0 + ir, 0), Math.Max(g0 + ig, 0), Math.Max(b0 + ib, 0));
        uint indices = 0;
        // (One colour: both ends it, every pixel the first.)
        if (max != min)
        {
            if (max < min)
                (max, min) = (min, max);
            var (a, b2) = (From565(max), From565(min));
            Span<int> palette = stackalloc int[12];
            (palette[0], palette[1], palette[2]) = (a.R, a.G, a.B);
            (palette[3], palette[4], palette[5]) = (b2.R, b2.G, b2.B);
            (palette[6], palette[7], palette[8]) = ((2 * a.R + b2.R) / 3, (2 * a.G + b2.G) / 3, (2 * a.B + b2.B) / 3);
            (palette[9], palette[10], palette[11]) = ((a.R + 2 * b2.R) / 3, (a.G + 2 * b2.G) / 3, (a.B + 2 * b2.B) / 3);
            for (var i = 0; i < 16; i++)
            {
                var (r, g, b) = (px[i * 4], px[i * 4 + 1], px[i * 4 + 2]);
                var (best, bestDistance) = (0, int.MaxValue);
                for (var k = 0; k < 4; k++)
                {
                    var (dr, dg, db) = (r - palette[k * 3], g - palette[k * 3 + 1], b - palette[k * 3 + 2]);
                    var distance = dr * dr * 2 + dg * dg * 4 + db * db;
                    if (distance < bestDistance)
                        (best, bestDistance) = (k, distance);
                }

                indices |= (uint)best << (i * 2);
            }
        }

        output[0] = (byte)max;
        output[1] = (byte)(max >> 8);
        output[2] = (byte)min;
        output[3] = (byte)(min >> 8);
        output[4] = (byte)indices;
        output[5] = (byte)(indices >> 8);
        output[6] = (byte)(indices >> 16);
        output[7] = (byte)(indices >> 24);
    }

    /// One BC4 block (eight-value mode) from one channel of 16 RGBA pixels.
    private static void Bc4(ReadOnlySpan<byte> px, int channel, Span<byte> output)
    {
        int lo = 255, hi = 0;
        for (var i = 0; i < 16; i++)
            (lo, hi) = (Math.Min(lo, px[i * 4 + channel]), Math.Max(hi, px[i * 4 + channel]));
        output[0] = (byte)hi;
        output[1] = (byte)lo;
        ulong indices = 0;
        if (hi > lo)
        {
            // Palette: index 0 is hi, 1 is lo, 2 to 7 between them from hi towards lo.
            for (var i = 0; i < 16; i++)
            {
                var v = px[i * 4 + channel];
                var t = (int)MathF.Round((hi - v) * 7f / (hi - lo)); // 0 at hi, 7 at lo
                var index = t switch { 0 => 0, 7 => 1, _ => t + 1 };
                indices |= (ulong)index << (i * 3);
            }
        }

        for (var k = 0; k < 6; k++)
            output[2 + k] = (byte)(indices >> (k * 8));
    }
}
