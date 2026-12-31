namespace Highball.World;

/// The mix of the ground's materials each kind of land wears of itself (Plans/GroundCover.md), each mostly one or two,
/// broken up with patches of others, some tens of metres across and some hundreds, drier country's leaning to dry grass and dirt. By
/// where it is on the route, so it's the same from any tile, however the world's origin's moved.
public static class GroundMix
{
    /// What land with no mix of its own wears (snow; the bare part of it), as terrain_ground.glsl draws it in the land cover's own colour.
    /// Not a material: past the last a GroundPaint could have.
    public const int LandsOwn = 15;

    private const int Grass = 0, Dirt = 1, Bare = 3, Sand = 4, Gravel = 5, ForestFloor = 7, DryGrass = 8, WeedyGrass = 9, TilledSoil = 10, Mud = 11;

    /// How big a side a farm's sections are (metres, east and north), made up inside what the land cover says is farmland, each split into
    /// fields its own way (FieldAt); and how far into a field the weeds along its edge come.
    private const double Section = 804.0, FieldEdge = 11.0;

    /// Which field a place (metres on the route) is in, a number of its own, and how far in from its edge: its section whole, or split in
    /// two or three one way, and in two the other, not always down the middle.
    private static (uint Field, double Edge) FieldAt(double x, double z)
    {
        var (sx, sz) = ((long)Math.Floor(x / Section), (long)Math.Floor(z / Section));
        var (fx, fz) = (x - sx * Section, z - sz * Section);
        var how = Vegetation.Hash(sx, sz, 221);
        double At(int salt) => (Vegetation.Hash(sx, sz, salt) & 0xFFFF) / 65536.0 * 0.24 - 0.12;
        var (columns, rows) = ((how & 7) switch { 0 => 1, < 5 => 2, _ => 3 }, (how >> 3 & 3) == 0 ? 1 : 2);
        if ((how >> 5 & 1) == 1)
            (columns, rows) = (rows, columns);
        static (int Part, double Edge) Split(double at, int parts, double shift)
        {
            var (part, edge) = (0, Math.Min(at, Section - at));
            for (var k = 1; k < parts; k++)
            {
                var line = ((double)k / parts + shift / parts) * Section;
                part += at >= line ? 1 : 0;
                edge = Math.Min(edge, Math.Abs(at - line));
            }

            return (part, edge);
        }

        // (A second split across falls differently each side of the first.)
        var (column, inColumn) = Split(fx, columns, At(222));
        var (row, inRow) = Split(fz, rows, At(223 + column));
        return (Vegetation.Hash(sx * 3 + column, sz * 3 + row, 230), Math.Min(inColumn, inRow));
    }

    /// How much of the land round a place is each kind (0 to 1): x woods, y towns, z grassland, w farmland; then x shrubland, y bare ground,
    /// z wetland.
    public readonly record struct Land(float4 Main, float4 Rough);

    /// How a place lies: how low it is and flat (0 to 1), how near water (0 to 1), and how much of the land out to some way round is water.
    public readonly record struct Lie(float Low, float Shore, float Water);

    /// The materials at a place (metres on the route) given the land round it, how it lies and how dry it is (0 humid to 1 arid), added to
    /// into (GroundPaint.Most long).
    public static void Add(Span<float> into, double x, double z, Land land, Lie lie, float dry)
    {
        var (woods, towns, grassland, farmland) = (land.Main.X, land.Main.Y, land.Main.Z, land.Main.W);
        var (shrubland, bare, wetland) = (land.Rough.X, land.Rough.Y, land.Rough.Z);
        var all = woods + towns + grassland + farmland + shrubland + bare + wetland;
        if (all <= 0.001f)
            return;
        // (Low ground holds its water: as if it were less dry.)
        dry *= 1f - 0.6f * lie.Low;
        // (Four unlike patterns, each of patches about 250 m across with others about 45 m in them.)
        Span<float> patch = stackalloc float[4];
        for (var k = 0; k < 4; k++)
            patch[k] = Vegetation.ValueNoise(x / 250.0, z / 250.0, 201 + k) * 0.45f + Vegetation.ValueNoise(x / 45.0, z / 45.0, 211 + k) * 0.55f;
        Span<float> mix = stackalloc float[GroundPaint.Most];
        Span<float> here = stackalloc float[GroundPaint.Most];

        if (woods > 0f)
        {
            // (Grass coming in toward the wood's edge and where it's thin.)
            var open = 1f - Vegetation.Smooth(0.45f, 0.9f, woods);
            mix[ForestFloor] = 1f;
            mix[Dirt] = 1.3f * Vegetation.Smooth(0.52f, 0.68f, patch[0]);
            var grassy = 1.6f * open + 0.7f * Vegetation.Smooth(0.6f, 0.75f, patch[1]);
            var weedy = Vegetation.Smooth(0.4f, 0.6f, patch[2]);
            mix[WeedyGrass] = grassy * weedy * (1f - 0.6f * dry);
            mix[Grass] = grassy * (1f - weedy);
            mix[DryGrass] = 1.3f * dry * Vegetation.Smooth(0.4f, 0.6f, patch[3]);
            Share(here, mix, woods);
        }

        if (towns > 0f)
        {
            mix[Grass] = 1f;
            mix[Dirt] = 1.5f * Vegetation.Smooth(0.54f, 0.7f, patch[0]) + 0.4f * dry;
            mix[WeedyGrass] = 1.3f * Vegetation.Smooth(0.56f, 0.72f, patch[1]) * (1f - 0.7f * dry);
            mix[Gravel] = 1.6f * Vegetation.Smooth(0.62f, 0.76f, patch[2]);
            mix[DryGrass] = 1.3f * dry * Vegetation.Smooth(0.45f, 0.65f, patch[3]);
            Share(here, mix, towns);
        }

        if (grassland > 0f)
        {
            mix[Grass] = 1f;
            mix[WeedyGrass] = 1.8f * Vegetation.Smooth(0.48f, 0.66f, patch[1]) * (1f - 0.7f * dry);
            mix[DryGrass] = (1.4f + dry) * Vegetation.Smooth(0.56f - 0.2f * dry, 0.74f - 0.2f * dry, patch[3]);
            mix[Dirt] = (0.9f + 0.6f * dry) * Vegetation.Smooth(0.66f - 0.1f * dry, 0.8f - 0.1f * dry, patch[0]);
            Share(here, mix, grassland);
        }

        if (farmland > 0f)
        {
            // (A field at a time: bare soil, stubble or a crop, weeds between them.)
            var (field, edge) = FieldAt(x, z);
            var crop = (field & 0xFFFF) / 65536f;
            mix[crop < 0.36f ? TilledSoil : crop < 0.6f ? DryGrass : Grass] = 1f;
            mix[Dirt] = 0.5f * Vegetation.Smooth(0.62f, 0.76f, patch[0]);
            mix[WeedyGrass] = 2.4f * (1f - Vegetation.Smooth((float)FieldEdge * 0.6f, (float)FieldEdge * 1.4f, (float)edge));
            Share(here, mix, farmland);
        }

        if (shrubland > 0f)
        {
            mix[WeedyGrass] = 1.1f * (1f - dry);
            mix[Grass] = 1.2f * Vegetation.Smooth(0.5f, 0.68f, patch[1]) * (1f - dry);
            mix[Bare] = 1.1f * dry;
            mix[DryGrass] = 0.2f + 1.7f * dry * Vegetation.Smooth(0.46f, 0.64f, patch[3]);
            mix[Dirt] = 1.3f * Vegetation.Smooth(0.56f, 0.72f, patch[0]);
            Share(here, mix, shrubland);
        }

        if (bare > 0f)
        {
            mix[Dirt] = 1f - 0.8f * dry;
            mix[Bare] = 1.2f * dry;
            mix[Gravel] = 1.4f * Vegetation.Smooth(0.54f, 0.7f, patch[2]);
            Share(here, mix, bare);
        }

        if (wetland > 0f)
        {
            mix[Mud] = 1f;
            mix[WeedyGrass] = 0.35f + 1.6f * Vegetation.Smooth(0.42f, 0.58f, patch[1]);
            Share(here, mix, wetland);
        }

        // Low, flat ground: greener, and mud where it's lowest.
        if (lie.Low > 0f)
        {
            var greener = here[DryGrass] * 0.6f * lie.Low;
            (here[DryGrass], here[Grass]) = (here[DryGrass] - greener, here[Grass] + greener);
            Toward(here, Mud, all, 0.85f * Vegetation.Smooth(0.7f, 1f, lie.Low) * Vegetation.Smooth(0.54f, 0.68f, patch[2]) * (1f - dry));
        }

        // Beside water: mud and weeds, or sand where the water's wide.
        if (lie.Shore > 0f)
        {
            var wide = Vegetation.Smooth(0.28f, 0.42f, lie.Water);
            Toward(here, Sand, all, 0.9f * lie.Shore * wide);
            Toward(here, Vegetation.Smooth(0.42f, 0.56f, patch[1]) > 0.5f ? WeedyGrass : Mud, all, 0.8f * lie.Shore * (1f - wide));
        }

        for (var k = 0; k < here.Length; k++)
            into[k] += here[k];
    }

    /// A mix taken so far (0 to 1) toward one material, as much in all as before.
    private static void Toward(Span<float> mix, int material, float all, float by)
    {
        foreach (ref var m in mix)
            m *= 1f - by;
        mix[material] += all * by;
    }

    /// A mix added, as much of it as given in all, and cleared.
    private static void Share(Span<float> into, Span<float> mix, float of)
    {
        var total = 0f;
        foreach (var m in mix)
            total += m;
        for (var k = 0; k < mix.Length; k++)
            into[k] += mix[k] / total * of;
        mix.Clear();
    }

    /// The strongest four of them in a splat's two words (TerrainSource.TileData.Splat): how much of each, a byte each; then which they
    /// are, four bits each, how much of it's water, a byte, and how dry the land is, six bits over two for how much of it's towns, whose
    /// grass is lawns.
    public static (uint Amounts, uint More) Pack(Span<float> of, float water, float dry, float lawns)
    {
        static uint Byte(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        var (amounts, more) = (0u, Byte(water) << 16 | (Byte(dry) & 0xFCu | (uint)Math.Clamp((int)MathF.Round(lawns * 3f), 0, 3)) << 24);
        for (var slot = 0; slot < 4; slot++)
        {
            var most = 0;
            for (var k = 1; k < of.Length; k++)
                if (of[k] > of[most])
                    most = k;
            if (Byte(of[most]) == 0)
                break;
            amounts |= Byte(of[most]) << 8 * slot;
            more |= (uint)most << 4 * slot;
            of[most] = 0f;
        }

        return (amounts, more);
    }

    /// A material's own colour where the land wears it (linear), drawn toward the land cover's as terrain_ground.glsl does it (its PaintedTint
    /// and its tints): woods, how much of the land's under trees; dry, how dry it is.
    public static float3 Drawn(int material, float3 cover, float woods, float dry)
    {
        if (material is Grass or LandsOwn)
            return cover;
        var toward = MathF.Max((material == DryGrass ? 0.62f : 0.35f) * (1f - woods) + 0.72f * woods, 0.9f * dry);
        return Painted(material) * (1f - toward) + cover * toward;
    }

    /// A material's own colour painted (linear).
    public static float3 Painted(int material)
    {
        var tint = material switch
        {
            ForestFloor => new float3(0.85f), DryGrass => new float3(0.74f, 0.79f, 0.55f), WeedyGrass => new float3(1f, 1.75f, 2.6f), TilledSoil => new float3(0.72f, 0.95f, 1.6f),
            Mud => new float3(0.5f, 0.47f, 0.43f), _ => new float3(1f),
        };
        var own = GroundTextures.AverageOf(Math.Min(material, GroundTextures.Materials.Length - 1));
        return new float3(own.X * tint.X, own.Y * tint.Y, own.Z * tint.Z);
    }

    /// How thick grass grows on each material, of what the land grows (0 to 1), for the grass's blades.
    public static float Grows(int material) => material switch
    {
        Grass or WeedyGrass or LandsOwn => 1f,
        DryGrass => 0.8f,
        ForestFloor => 0.35f,
        Dirt => 0.25f,
        Bare => 0.15f,
        Gravel => 0.08f,
        _ => 0f,
    };

    /// How much of the bushes and of the trees a land grows stand on each material: none in a ploughed field, on ballast or in mud, few on gravel
    /// or sand; bushes thickest in weeds.
    public static (float Bush, float Tree) Stands(int material) => material switch
    {
        WeedyGrass => (1.7f, 1.1f),
        Grass => (0.75f, 1f),
        ForestFloor or LandsOwn => (1f, 1f),
        DryGrass => (0.8f, 0.7f),
        Dirt => (0.7f, 0.7f),
        Bare => (0.9f, 0.7f),
        Gravel or Sand => (0.15f, 0.1f),
        _ => (0f, 0f),
    };

    /// The gravel, dirt and weeds beside a track (metres from its middle) or a road or paved surface (metres past its pavement), 0 to 255 each:
    /// gravel under and between tracks and out past the ballast, dirt with it, then weeds before the land's own ground; by a road
    /// gravel along its edge, packed dirt past it, then weeds.
    public static (int Gravel, int Dirt, int Weeds) Beside(TrackbedSample bed)
    {
        static float Down(float from, float to, float v) => 1f - Vegetation.Smooth(from, to, v);
        float gravel, dirt, weeds;
        if (bed.On is 1 or 4 or 6 or 7)
        {
            var d = bed.Distance;
            gravel = d < 3.4f ? 1f : 0.45f * Down(3.6f, 6.4f, d);
            dirt = d < 3.4f ? 0f : 0.55f * Down(4.6f, 7.0f, d);
            weeds = 0.75f * Vegetation.Smooth(4.6f, 6.6f, d) * Down(8f, 13f, d);
        }
        else if (bed.On == 2)
        {
            var d = Trackbed.PastPavement(bed);
            gravel = 0.45f * Down(0.2f, 1.3f, d);
            dirt = 0.95f * Down(1.4f, 3.4f, d) - gravel;
            weeds = 0.65f * Vegetation.Smooth(1.8f, 3.2f, d) * Down(3.4f, 6f, d);
        }
        else
            return default;
        return ((int)(gravel * 255f), (int)(dirt * 255f), (int)(weeds * 255f));
    }

    /// How far from a track's middle, or as a road's distance goes (TrackbedSample), Beside reaches.
    public const float BesideReach = 13f;
}
