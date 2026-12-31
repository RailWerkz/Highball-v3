using RailWerkz.Vulkan;

namespace Highball.World;

/// Pictures of standing grass for the ground past the blades (grass_far.glsl): a patch of each kind, as thick as it grows well, drawn from
/// so far off that nothing narrows, at three heights of the eye over it. Each repeats without a seam. A picture is the patch as it covers the flat
/// ground behind it: across, WideMetres; the other way, DeepMetres of ground, a blade's top as far behind its foot as the eye sees past it.
///
/// No colours: how bright each spot is over the picture's average, so drawn over ground it changes how it's lit from spot to spot and not
/// its colour, nor how bright it is all told. Red: in sun from straight up; green: in low sun, which lights only the tips; blue: under the
/// sky alone. They're worked out as grass_blade.frag lights a blade; the shapes are grass_blades.comp's. Fewer and wider
/// blades, as they are that far off.
public static class GrassPictures
{
    /// How many pixels a side, and how many times that drawn at.
    public const int Size = 256;
    private const int Super = 2;

    /// The eye's heights, as how steeply it looks down on the grass (the tangent: 5, 20 and 60 degrees), and what each picture covers
    /// (metres). grass_far.glsl has them the same.
    public static readonly float[] Slopes = [0.0875f, 0.364f, 1.732f];
    public static readonly float[] DeepMetres = [48f, 12f, 8f];
    public const float WideMetres = 8f;

    /// What's kept for the average (of 1), so the brightest spots fit.
    public const float Average = 0.2f;

    /// A kind of grass (grass_blades.comp's KindShape and KindMore, grass_blade.vert's KindDeep): how tall it stands, a blade's width, how many
    /// blades, how far it leans, how much its height varies, its tufts' radius (0: none), its clumps' size and how much light it stops.
    private readonly record struct Kind(float Tall, float Width, float Blades, float Lean, float Varies, float Tuft, float Clump, float Deep);

    /// The kinds, in Vegetation's GrassKind's order: a meadow's, a lawn's, tall grass, a wetland's, bunchgrass.
    private static readonly Kind[] Kinds =
    [
        new(0.30f, 0.0085f, 1.00f, 0.30f, 0.80f, 0f, 0.70f, 2.20f), new(0.075f, 0.0055f, 1.60f, 0.18f, 0.40f, 0f, 0.50f, 1.30f),
        new(0.62f, 0.0070f, 0.65f, 0.45f, 0.70f, 0f, 0.90f, 2.60f), new(0.55f, 0.0100f, 0.80f, 0.12f, 0.60f, 0f, 0.80f, 2.20f),
        new(0.42f, 0.0060f, 1.30f, 0.55f, 0.60f, 0.17f, 0.95f, 2.00f),
    ];

    /// How many pictures there are: each kind's, one for each slope.
    public static int Count => Kinds.Length * Slopes.Length;

    // (Ultra's blades to a square metre where it's thick, each standing for Stands of them, and how thick the grass is.)
    private const float Blades = 1920f, Stands = 4f, Thick = 0.7f;

    /// Every picture's block-compressed mip chain, one after another, as Texture2D.FromBlockLayers takes them. Any thread.
    public static (byte[] Data, (int Offset, int Width, int Height)[] Levels) Bake()
    {
        var made = new (byte[] Data, (int Offset, int Width, int Height)[] Levels)[Count];
        Parallel.For(0, made.Length, k => made[k] = BlockCompress.Chain(Draw(k), Size, Size, BlockCompress.Kind.Data));
        return ([.. made.SelectMany(m => m.Data)], made[0].Levels);
    }

    /// One picture (RGBA8; k: its kind's three together).
    public static byte[] Draw(int k)
    {
        var kind = Kinds[k / Slopes.Length];
        const int side = Size * Super;
        var (slope, deep) = (Slopes[k % Slopes.Length], DeepMetres[k % Slopes.Length]);
        var (acrossPixels, deepPixels) = (side / WideMetres, side / deep);
        var top = new float[side * side];
        var along = new float[side * side];
        var tone = new float[side * side];
        Array.Fill(along, -1f);
        Array.Fill(tone, 1f);

        // (The clumps' middles, one anywhere in each cell, a whole number of cells each way so they repeat.)
        var (cellsX, cellsZ) = ((int)MathF.Round(WideMetres / kind.Clump), (int)MathF.Round(deep / kind.Clump));
        var (cellX, cellZ) = (WideMetres / cellsX, deep / cellsZ);
        var random = new Vegetation.Random32((uint)(977 + k));
        var clumps = new (float X, float Z, float Tall, float Shade, float Tuft)[cellsX * cellsZ];
        for (var j = 0; j < cellsZ; j++)
            for (var i = 0; i < cellsX; i++)
                clumps[j * cellsX + i] = ((i + random.Next()) * cellX, (j + random.Next()) * cellZ, 0.8f + 0.4f * random.Next(), 0.93f + 0.14f * random.Next(),
                    kind.Tuft * (0.7f + 0.6f * random.Next()));

        var count = (int)(WideMetres * deep * Blades * kind.Blades * Thick / Stands);
        for (var b = 0; b < count; b++)
        {
            var (x, z) = (random.Next() * WideMetres, random.Next() * deep);
            var (ci, cj) = ((int)(x / cellX), (int)(z / cellZ));
            var (nearest, clump, outX, outZ) = (float.MaxValue, default((float X, float Z, float Tall, float Shade, float Tuft)), 0f, 0f);
            for (var oj = -1; oj <= 1; oj++)
                for (var oi = -1; oi <= 1; oi++)
                {
                    var c = clumps[(cj + oj + cellsZ) % cellsZ * cellsX + (ci + oi + cellsX) % cellsX];
                    var (dx, dz) = (x - c.X, z - c.Z);
                    dx -= MathF.Round(dx / WideMetres) * WideMetres;
                    dz -= MathF.Round(dz / deep) * deep;
                    if (dx * dx + dz * dz is var d && d < nearest)
                        (nearest, clump, outX, outZ) = (d, c, dx, dz);
                }

            var from = MathF.Sqrt(nearest);
            if (kind.Tuft > 0f && from > clump.Tuft)
                continue;
            var clumpTall = clump.Tall * (1.1f - 0.2f * MathF.Min(from / kind.Clump, 1f));
            var height = kind.Tall * (1f - 0.5f * kind.Varies + kind.Varies * random.Next()) * clumpTall;
            var spin = random.Next() * MathF.Tau;
            var (wayX, wayZ) = (outX / MathF.Max(from, 1e-3f) * 0.55f + MathF.Cos(spin) * 0.45f, outZ / MathF.Max(from, 1e-3f) * 0.55f + MathF.Sin(spin) * 0.45f);
            var way = MathF.Max(MathF.Sqrt(wayX * wayX + wayZ * wayZ), 1e-3f);
            var over = kind.Lean * (0.4f + 1.2f * random.Next());
            var (leanX, leanZ) = (wayX / way * over, wayZ / way * over);
            var width = kind.Width * Stands * (0.75f + 0.5f * random.Next());
            var shade = clump.Shade * (0.88f + 0.24f * random.Next());
            var rises = MathF.Sqrt(1f - over * over);

            // (Up its curve in steps under a pixel: grass_blade.vert's bladePoint.)
            var steps = 2 + (int)(1.5f * MathF.Max(height / slope * deepPixels * 1.2f, height * acrossPixels));
            for (var s = 0; s <= steps; s++)
            {
                var t = s / (float)steps;
                var u = 1f - t;
                var (bend, end) = (2f * u * t, t * t);
                var y = height * (bend * 0.55f + end * rises);
                var px = x + height * leanX * (bend * 0.2f + end);
                var pz = z + height * leanZ * (bend * 0.2f + end);
                var half = 0.5f * width * (1f - MathF.Pow(t, 1.8f));
                var row = (int)MathF.Floor((pz + y / slope) * deepPixels);
                row = (row % side + side) % side;
                var (first, last) = ((int)MathF.Round((px - half) * acrossPixels), (int)MathF.Round((px + half) * acrossPixels));
                for (var i = first; i < last; i++)
                {
                    // (Of all that's on one line of sight, the nearest the eye is what stands highest there.)
                    var at = row * side + (i % side + side) % side;
                    if (y <= top[at])
                        continue;
                    (top[at], along[at], tone[at]) = (y, t, shade);
                }
            }
        }

        // (Lit as grass_blade.frag has it: its foot's darker, the light come down through what stands over it. The ground between as dark as
        // terrain_ground.glsl has it under blades.)
        var lit = new float[Size * Size * 3];
        var sum = new double[3];
        for (var j = 0; j < side; j++)
            for (var i = 0; i < side; i++)
            {
                var at = j * side + i;
                var a = MathF.Max(along[at], 0f);
                var own = along[at] < 0f ? 0.6f : tone[at] * (0.75f + 0.45f * a * a * (3f - 2f * a));
                // (Between tufts the ground's in the open.)
                var under = along[at] < 0f && kind.Tuft > 0f ? 0f : kind.Deep * Thick * Math.Clamp(1f - top[at] / kind.Tall, 0f, 1f);
                var to = (j / Super * Size + i / Super) * 3;
                Span<float> light = [own * Through(under), own * Through(under * 4f), own * MathF.Exp(-under * 0.35f)];
                for (var c = 0; c < 3; c++)
                {
                    lit[to + c] += light[c];
                    sum[c] += light[c];
                }
            }

        var pixels = new byte[Size * Size * 4];
        for (var i = 0; i < Size * Size; i++)
        {
            for (var c = 0; c < 3; c++)
                pixels[i * 4 + c] = (byte)Math.Clamp(lit[i * 3 + c] * Size * Size / sum[c] * Average * 255.0 + 0.5, 0.0, 255.0);
            pixels[i * 4 + 3] = 255;
        }

        return pixels;
    }

    /// The sun left after so much grass (grass_blade.frag's sunThrough, its tint left out).
    private static float Through(float path)
    {
        var straight = MathF.Exp(-path);
        return straight + 0.97f * 0.4f * MathF.Max(MathF.Exp(-path * 0.35f) - straight, 0f);
    }
}
