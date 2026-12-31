namespace Highball.World;

/// Where a tile's water lies and at what level, over 4 m cells, and its surface as triangles (Water draws it).
///
/// It's worked out over the tile and Margin cells of the tiles round it, every step of it reaching fewer cells than that, so what's at
/// an edge is worked out from the same ground and the same water on both sides of it, and two tiles' water meets exactly.
///
/// Where the water is: OpenStreetMap's (WaterTile) in a tile that has it, else the land cover's, but only where the ground bears it out.
/// The heights are hydro-flattened, so real water's ground is flat; what the satellite took for water (coal, slag, shadows, dark roofs)
/// isn't. Its level is the flat ground's own, a little over; where the ground under it isn't flat, that of the flat water it joins, or
/// the level baked for it as it was fetched.
public static class WaterSurface
{
    /// Cells a side of a tile (4 m each), and how many of the tiles' round it are worked out with it.
    private const int Cells = 512, Margin = 128, Wide = Cells + 2 * Margin;
    private const float Size = (float)(Tiles.Size / Cells);

    /// How far a level's carried (cells) from flat ground, then from baked levels; how many times it's evened out with the cells beside
    /// it; how far the water's let grow over ground flat with its own (the cover's edge is a pixel or two out), and over ground a little
    /// under it; and how far in from an edge with nothing to hold it in a baked level's let go. All of them together, and the skirt, less than Margin.
    private const int FromFlat = 40, FromBaked = 48, Evened = 16, GrowFlat = 6, GrowLow = 2, Leaks = 6;

    /// Water's level over its flat ground (metres), and a baked level's (WaterFetch: just over the ground) raised to the same.
    private const float Over = 0.3f, BakedOver = 0.2f;

    /// How much the ground may vary over the cells round one (metres) for it to be flat; what share of the cover's water near a cell
    /// must be flat for it to be water (coal yards and the like have a tenth at most, rivers and lakes a third and up), and how near.
    private const float Flat = 0.1f, FlatShare = 0.25f;
    private const int Near = 16;

    /// The furthest (metres) flat ground along a waterway's line may be from its baked level and be its surface.
    private const float Agrees = 0.3f;

    /// The sea's level, over the land cover's water at sea level; and the most the water may stand over low ground it grows over, or a
    /// waterway's line over the ground under it.
    private const float Sea = 0.2f, Deep = 1.5f;

    /// How far (cells) the water fades out past its edge: a lake or river, and a narrow waterway.
    private const int Skirt = 3;
    private const float NarrowSkirt = 1.75f;

    /// What a tile's water is worked out from: its water from OpenStreetMap (null: none fetched), its land cover and its heights every 8 m.
    public sealed record Source(WaterTile? Osm, byte[] Cover, float[] Coarse, int CoarseSide);

    /// Guessed: the land cover's; Known: in one of OpenStreetMap's lakes or river areas; Line: only along a waterway's line, whose width's
    /// mostly supposed; Narrow: a narrow one's.
    private enum Kind : byte { Dry, Guessed, Known, Line, Narrow, Sea }

    /// A tile's water as triangles (x, y, z from its north-west corner, and how far in from its edge each is, 0 out to 1 in): the tile
    /// and those round it (null where there's none), by rows north to south, west to east: the tile itself the fifth of the nine.
    public static float[] Build(Source?[] tiles)
    {
        var kind = new Kind[Wide * Wide];
        var baked = new float[Wide * Wide];
        var ground = new float[Wide * Wide];
        Array.Fill(baked, float.NaN);
        Array.Fill(ground, float.NaN);
        for (var k = 0; k < 9; k++)
            if (tiles[k] is { } tile)
                Take(tile, k % 3 - 1, k / 3 - 1, kind, baked, ground);
        if (Array.TrueForAll(kind, k => k == Kind.Dry))
            return [];

        var level = Levels(kind, baked, ground);
        Grow(kind, level, ground);
        return Triangles(kind, level);
    }

    /// The part of a tile (so many tiles east and south of the one being made) within the margin taken in.
    private static void Take(Source tile, int east, int south, Kind[] kind, float[] baked, float[] ground)
    {
        var (x0, x1) = (Math.Max(east * Cells, -Margin), Math.Min((east + 1) * Cells, Cells + Margin));
        var (z0, z1) = (Math.Max(south * Cells, -Margin), Math.Min((south + 1) * Cells, Cells + Margin));
        var water = tile.Osm?.Over(Cells, 0.55f);
        var (side, coverSide) = (tile.CoarseSide, TerrainSource.CoverCells);
        var scale = (side - 1) / (float)Cells;
        for (var z = z0; z < z1; z++)
            for (var x = x0; x < x1; x++)
            {
                var (cx, cz) = (x - east * Cells, z - south * Cells);
                var at = (z + Margin) * Wide + x + Margin;
                var (fx, fz) = ((cx + 0.5f) * scale, (cz + 0.5f) * scale);
                var (ix, iz) = (Math.Min((int)fx, side - 2), Math.Min((int)fz, side - 2));
                var (tx, tz) = (fx - ix, fz - iz);
                var h = iz * side + ix;
                var top = tile.Coarse[h] + (tile.Coarse[h + 1] - tile.Coarse[h]) * tx;
                var bottom = tile.Coarse[h + side] + (tile.Coarse[h + side + 1] - tile.Coarse[h + side]) * tx;
                var g = ground[at] = top + (bottom - top) * tz;

                if (water is not null && water.Wet[cz * Cells + cx])
                {
                    baked[at] = water.Level[cz * Cells + cx];
                    kind[at] = water.Narrow[cz * Cells + cx] ? Kind.Narrow : water.Line[cz * Cells + cx] ? Kind.Line : Kind.Known;
                    // (Well over the ground there, it's underground, or the ground's been filled since: nothing holds it up.)
                    if (kind[at] != Kind.Known && baked[at] - g > Deep)
                        (kind[at], baked[at]) = (Kind.Dry, float.NaN);
                }
                else if (tile.Cover[cz * coverSide / Cells * coverSide + cx * coverSide / Cells] == TerrainSource.WaterClass)
                {
                    // (With OpenStreetMap's water in, the land cover's is only the sea's.)
                    if (g is >= -10f and <= 0.5f)
                        kind[at] = Kind.Sea;
                    else if (water is null)
                        kind[at] = Kind.Guessed;
                }
            }
    }

    /// Every wet cell's level (NaN where it's dry); what was guessed to be water and isn't made dry.
    private static float[] Levels(Kind[] kind, float[] baked, float[] ground)
    {
        var level = new float[Wide * Wide];
        Array.Fill(level, float.NaN);

        // (The flat ground under it.)
        var flat = new bool[Wide * Wide];
        for (var z = 2; z < Wide - 2; z++)
            for (var x = 2; x < Wide - 2; x++)
            {
                var at = z * Wide + x;
                if (kind[at] is not (Kind.Guessed or Kind.Known or Kind.Line))
                    continue;
                var (low, high) = (float.MaxValue, float.MinValue);
                for (var dz = -2; dz <= 2; dz++)
                    for (var dx = -2; dx <= 2; dx++)
                        if (ground[at + dz * Wide + dx] is var g && !float.IsNaN(g))
                            (low, high) = (MathF.Min(low, g), MathF.Max(high, g));
                // (Along a line, flat ground off its own level is the land beside it.)
                flat[at] = high - low <= Flat && (kind[at] != Kind.Line || MathF.Abs(ground[at] + Over - baked[at] - BakedOver) <= Agrees);
            }

        // (What's guessed, kept only where enough of what's guessed near it is flat: counted over a square, by running sums.)
        var guessed = new int[(Wide + 1) * (Wide + 1)];
        var flats = new int[(Wide + 1) * (Wide + 1)];
        for (var z = 0; z < Wide; z++)
            for (var (x, a, b) = (0, 0, 0); x < Wide; x++)
            {
                var at = z * Wide + x;
                a += kind[at] == Kind.Guessed ? 1 : 0;
                b += kind[at] == Kind.Guessed && flat[at] ? 1 : 0;
                guessed[(z + 1) * (Wide + 1) + x + 1] = guessed[z * (Wide + 1) + x + 1] + a;
                flats[(z + 1) * (Wide + 1) + x + 1] = flats[z * (Wide + 1) + x + 1] + b;
            }
        for (var z = 0; z < Wide; z++)
            for (var x = 0; x < Wide; x++)
            {
                var at = z * Wide + x;
                if (kind[at] != Kind.Guessed)
                    continue;
                var (x0, x1, z0, z1) = (Math.Max(x - Near, 0), Math.Min(x + Near + 1, Wide), Math.Max(z - Near, 0), Math.Min(z + Near + 1, Wide));
                int Sum(int[] s) => s[z1 * (Wide + 1) + x1] - s[z0 * (Wide + 1) + x1] - s[z1 * (Wide + 1) + x0] + s[z0 * (Wide + 1) + x0];
                if (Sum(flats) < FlatShare * Sum(guessed))
                    flat[at] = false;
            }

        var queue = new Queue<int>();
        var steps = new int[Wide * Wide];
        for (var at = 0; at < level.Length; at++)
            if (flat[at])
            {
                level[at] = ground[at] + Over;
                queue.Enqueue(at);
            }
        Carry(FromFlat, null);

        // (Then the levels baked for it, where no flat ground's near, carried on to what has none.)
        for (var at = 0; at < level.Length; at++)
        {
            if (kind[at] == Kind.Sea)
                level[at] = Sea;
            else if (float.IsNaN(level[at]) && !float.IsNaN(baked[at]))
            {
                level[at] = baked[at] + (kind[at] == Kind.Narrow ? 0f : BakedOver);
                steps[at] = 0;
                if (kind[at] is Kind.Known or Kind.Line)
                    queue.Enqueue(at);
            }
        }
        var given = new bool[Wide * Wide];
        for (var at = 0; at < level.Length; at++)
            given[at] = !flat[at] && !float.IsNaN(level[at]) && kind[at] == Kind.Known && steps[at] == 0;
        Carry(FromBaked, given);

        // (Where a baked level stands well over the dry ground at its edge, nothing holds it in: a river mapped where it's underground.)
        var leaking = new List<int>();
        for (var z = 1; z < Wide - 1; z++)
            for (var x = 1; x < Wide - 1; x++)
            {
                var at = z * Wide + x;
                bool Low(int beside) => kind[beside] == Kind.Dry && ground[beside] < level[at] - Deep;
                if (given[at] && (Low(at - 1) || Low(at + 1) || Low(at - Wide) || Low(at + Wide)))
                    leaking.Add(at);
            }
        foreach (var at in leaking)
            for (var z = Math.Max(at / Wide - Leaks, 0); z <= Math.Min(at / Wide + Leaks, Wide - 1); z++)
                for (var x = Math.Max(at % Wide - Leaks, 0); x <= Math.Min(at % Wide + Leaks, Wide - 1); x++)
                    if (given[z * Wide + x])
                        level[z * Wide + x] = float.NaN;
        for (var at = 0; at < level.Length; at++)
            if (float.IsNaN(level[at]))
                kind[at] = Kind.Dry;

        // (Evened out with the wet cells beside each, never across dry ground, so levels meeting run into each other over some way
        // rather than step; and to 2 cm, so what's flat is made in long runs.)
        var next = (float[])level.Clone();
        for (var pass = 0; pass < Evened; pass++)
        {
            for (var z = 1; z < Wide - 1; z++)
                for (var x = 1; x < Wide - 1; x++)
                {
                    var at = z * Wide + x;
                    var own = level[at];
                    if (float.IsNaN(own))
                        continue;
                    var (sum, count) = (own, 1);
                    if (level[at - 1] is var w && !float.IsNaN(w)) (sum, count) = (sum + w, count + 1);
                    if (level[at + 1] is var e && !float.IsNaN(e)) (sum, count) = (sum + e, count + 1);
                    if (level[at - Wide] is var n && !float.IsNaN(n)) (sum, count) = (sum + n, count + 1);
                    if (level[at + Wide] is var s && !float.IsNaN(s)) (sum, count) = (sum + s, count + 1);
                    next[at] = sum / count;
                }
            (level, next) = (next, level);
        }
        for (var at = 0; at < level.Length; at++)
            level[at] = MathF.Round(level[at] * 50f) / 50f;
        return level;

        // (Levels carried on from the cells queued through the lakes' and rivers' cells without one, at most so many cells;
        // each marked, if they're to be.)
        void Carry(int reach, bool[]? mark)
        {
            while (queue.Count > 0)
            {
                var at = queue.Dequeue();
                if (steps[at] >= reach)
                    continue;
                var (x, z) = (at % Wide, at / Wide);
                foreach (var (dx, dz) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
                {
                    var (nx, nz) = (x + dx, z + dz);
                    if (nx < 0 || nz < 0 || nx >= Wide || nz >= Wide)
                        continue;
                    var to = nz * Wide + nx;
                    if (kind[to] is not (Kind.Guessed or Kind.Known) || !float.IsNaN(level[to]))
                        continue;
                    (level[to], steps[to]) = (level[at], steps[at] + 1);
                    if (mark is not null)
                        mark[to] = true;
                    queue.Enqueue(to);
                }
            }
        }
    }

    /// The water grown to its banks: over ground flat with what's under it (the rest of a flattened surface its outline or the cover fell
    /// short of), and a cell or two over ground a little under its level, so the ground hides its edge. A ring of cells at a time, every
    /// other ring's corners too, so it grows round, not in diamonds.
    private static void Grow(Kind[] kind, float[] level, float[] ground)
    {
        var edge = new List<int>();
        for (var at = 0; at < level.Length; at++)
            if (kind[at] != Kind.Dry)
                edge.Add(at);
        for (var ring = 0; ring < GrowFlat; ring++)
        {
            var grown = new List<int>();
            foreach (var at in edge)
            {
                var narrow = kind[at] == Kind.Narrow;
                if (narrow && ring > 0)
                    continue;
                var (x, z) = (at % Wide, at / Wide);
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx != 0 && dz != 0 && ring % 2 == 0 || (uint)(x + dx) >= Wide || (uint)(z + dz) >= Wide)
                            continue;
                        var to = (z + dz) * Wide + x + dx;
                        if (kind[to] != Kind.Dry || float.IsNaN(ground[to]))
                            continue;
                        var depth = level[at] - ground[to];
                        if (!(ring < GrowLow && depth is > 0.05f and < Deep || !narrow && MathF.Abs(depth - Over) < 0.05f))
                            continue;
                        (kind[to], level[to]) = (kind[at], level[at]);
                        grown.Add(to);
                    }
            }
            edge = grown;
        }
    }

    /// The tile's own cells as triangles: each corner the mean of the wet cells' levels round it (or the nearest one's, in the skirt), so
    /// it slopes smoothly down; runs of cells all at one level made two triangles; the skirt round it, fading to nothing.
    private static float[] Triangles(Kind[] kind, float[] level)
    {
        const int Side = Cells + 1;
        var weight = new float[Side * Side];
        var corner = new float[Side * Side];
        var shown = new bool[Cells * Cells];
        for (var z = 0; z < Side; z++)
            for (var x = 0; x < Side; x++)
            {
                var at = (z + Margin) * Wide + x + Margin;
                var (sum, count) = (0f, 0);
                foreach (var cell in (ReadOnlySpan<int>)[at - Wide - 1, at - Wide, at - 1, at])
                    if (kind[cell] != Kind.Dry)
                        (sum, count) = (sum + level[cell], count + 1);
                if (count == 4)
                {
                    (weight[z * Side + x], corner[z * Side + x]) = (1f, sum / 4f);
                    continue;
                }

                // (Near its edge: 1 within half a cell of the nearest wet cell's middle, falling to none.)
                var (most, nearest, from) = (0f, float.MaxValue, float.NaN);
                for (var dz = -Skirt - 1; dz <= Skirt; dz++)
                    for (var dx = -Skirt - 1; dx <= Skirt; dx++)
                    {
                        var cell = at + dz * Wide + dx;
                        if (kind[cell] == Kind.Dry)
                            continue;
                        var d = MathF.Sqrt((dx + 0.5f) * (dx + 0.5f) + (dz + 0.5f) * (dz + 0.5f));
                        most = MathF.Max(most, Math.Clamp(1f - (d - 0.75f) / ((kind[cell] == Kind.Narrow ? NarrowSkirt : Skirt) - 0.75f), 0f, 1f));
                        if (d < nearest)
                            (nearest, from) = (d, level[cell]);
                    }
                (weight[z * Side + x], corner[z * Side + x]) = (most, count > 0 ? sum / count : from);
            }

        // (A cell's drawn where any of its corners show.)
        for (var z = 0; z < Cells; z++)
            for (var x = 0; x < Cells; x++)
            {
                var at = z * Side + x;
                shown[z * Cells + x] = weight[at] > 0f || weight[at + 1] > 0f || weight[at + Side] > 0f || weight[at + Side + 1] > 0f;
                if (!shown[z * Cells + x])
                    continue;
                // (A corner past the skirt's end, with no water near it: at the level of one that has.)
                var known = weight[at] > 0f ? corner[at] : weight[at + 1] > 0f ? corner[at + 1] : weight[at + Side] > 0f ? corner[at + Side] : corner[at + Side + 1];
                foreach (var c in (ReadOnlySpan<int>)[at, at + 1, at + Side, at + Side + 1])
                    if (float.IsNaN(corner[c]))
                        corner[c] = known;
            }

        var vertices = new List<float>();
        void Corner(int x, int z) => vertices.AddRange([x * Size, corner[z * Side + x], z * Size, weight[z * Side + x]]);
        bool Even(int x, int z, float own) =>
            weight[z * Side + x] >= 1f && weight[(z + 1) * Side + x] >= 1f && corner[z * Side + x] == own && corner[(z + 1) * Side + x] == own;
        for (var z = 0; z < Cells; z++)
            for (var x = 0; x < Cells;)
            {
                if (!shown[z * Cells + x])
                {
                    x++;
                    continue;
                }

                var end = x + 1;
                if (corner[z * Side + x] is var own && Even(x, z, own) && Even(end, z, own))
                    while (end < Cells && Even(end + 1, z, own))
                        end++;
                Corner(x, z); Corner(end, z); Corner(end, z + 1);
                Corner(x, z); Corner(end, z + 1); Corner(x, z + 1);
                x = end;
            }
        return [.. vertices];
    }
}
