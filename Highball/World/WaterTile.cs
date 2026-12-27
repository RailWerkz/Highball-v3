using RailWerkz.Core.IO;

namespace Highball.World;

/// What a piece of OpenStreetMap's water is: a lake (natural=water, reservoirs: one level), a river's area (riverbanks, water=river:
/// its levels the river lines' through it), or a waterway line widened to its width.
public enum WaterKind : byte { Lake, RiverArea, River, Canal, Stream, Ditch }

/// An area of water: its kind, its level (a lake's; NaN for a river's area) and its rings (outer and inner alike: inside is where an
/// odd number of them are round a point), each in metres from the tile's north-west corner (x east, z south), cut to the tile and a
/// margin round it.
public sealed record WaterArea(WaterKind Kind, float Level, (float X, float Z)[][] Rings);

/// A waterway: its kind, its width (metres), and its points every 8 m or so along it (metres from the tile's north-west corner) with the
/// water's level at each, falling downstream.
public sealed record WaterLine(WaterKind Kind, float Width, (float X, float Z, float Level)[] Points);

/// A tile's water from OpenStreetMap (Water.bin, fetched by the editor: WaterFetch), its levels baked in as it was fetched, so every
/// player and every tile sees the same. Where a tile has one, it's the water there (with the sea: the land cover's water at sea level);
/// where it hasn't, the land cover's water is.
public sealed record WaterTile(List<WaterArea> Areas, List<WaterLine> Lines)
{
    public const string FileName = "Water.bin";

    /// How far past the tile's edges its areas and lines are kept (metres), so what's worked out near an edge sees what's over it.
    public const float Margin = 160f;

    /// Water.bin, deflated: "HBW1", its areas (kind, level, rings of points), its lines (kind, width, points with levels).
    public static void Write(string path, WaterTile tile)
    {
        using var w = Files.CreateDeflated(path, "HBW1"u8);
        w.Write(tile.Areas.Count);
        foreach (var area in tile.Areas)
        {
            w.Write((byte)area.Kind);
            w.Write(area.Level);
            w.Write(area.Rings.Length);
            foreach (var ring in area.Rings)
            {
                w.Write(ring.Length);
                foreach (var (x, z) in ring)
                {
                    w.Write(x);
                    w.Write(z);
                }
            }
        }

        w.Write(tile.Lines.Count);
        foreach (var line in tile.Lines)
        {
            w.Write((byte)line.Kind);
            w.Write(line.Width);
            w.Write(line.Points.Length);
            foreach (var (x, z, level) in line.Points)
            {
                w.Write(x);
                w.Write(z);
                w.Write(level);
            }
        }
    }

    public static WaterTile Read(string path)
    {
        using var r = Files.OpenDeflated(path, "HBW1"u8);
        var areas = new List<WaterArea>();
        for (var n = r.ReadInt32(); n > 0; n--)
        {
            var (kind, level) = ((WaterKind)r.ReadByte(), r.ReadSingle());
            var rings = new (float, float)[r.ReadInt32()][];
            for (var k = 0; k < rings.Length; k++)
            {
                rings[k] = new (float, float)[r.ReadInt32()];
                for (var p = 0; p < rings[k].Length; p++)
                    rings[k][p] = (r.ReadSingle(), r.ReadSingle());
            }
            areas.Add(new WaterArea(kind, level, rings));
        }

        var lines = new List<WaterLine>();
        for (var n = r.ReadInt32(); n > 0; n--)
        {
            var (kind, width) = ((WaterKind)r.ReadByte(), r.ReadSingle());
            var points = new (float, float, float)[r.ReadInt32()];
            for (var p = 0; p < points.Length; p++)
                points[p] = (r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            lines.Add(new WaterLine(kind, width, points));
        }

        return new WaterTile(areas, lines);
    }

    /// A tile's Water.bin read, or null where it has none (or it won't read).
    public static WaterTile? Of(Tile routeTile)
    {
        var path = Path.Combine(TileFiles.FolderOf(routeTile), FileName);
        if (!File.Exists(path))
            return null;
        try
        {
            return Read(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Water {TileFiles.NameOf(routeTile)}: {e.Message}");
            return null;
        }
    }

    /// The water's level over a grid of cells a side across the tile, and margin cells more round it (rows north to south, the first the
    /// margin's): NaN where there's none. Lines first, each cell within half its width (at least minRadius cells) of one taking its level
    /// where it's nearest (the wider line's where two meet); then lakes, their level over all of them; then the river areas' cells left,
    /// each the level of the water nearest it through the area. Only cells whose middles are in the water are.
    public float[] Levels(int cells, int margin, float minRadius) => Levels(cells, margin, minRadius, out _);

    /// The narrowest waterway (metres) that spreads to its banks as a lake or river does: a narrower one keeps to about its own width.
    private const float Wide = 15f;

    /// The same, and which of the cells are a narrow waterway's alone (in no lake or river area).
    public float[] Levels(int cells, int margin, float minRadius, out bool[] narrow)
    {
        var side = cells + 2 * margin;
        var size = (float)(Tiles.Size / cells);
        var level = new float[side * side];
        var widest = new float[side * side];
        Array.Fill(level, float.NaN);
        float Centre(int i) => (i - margin + 0.5f) * size;

        foreach (var line in Lines)
        {
            var radius = MathF.Max(line.Width * 0.5f, minRadius * size);
            for (var k = 0; k + 1 < line.Points.Length; k++)
            {
                var (a, b) = (line.Points[k], line.Points[k + 1]);
                var (dx, dz) = (b.X - a.X, b.Z - a.Z);
                var length2 = dx * dx + dz * dz;
                var (i0, i1) = (Cell(MathF.Min(a.X, b.X) - radius), Cell(MathF.Max(a.X, b.X) + radius));
                var (j0, j1) = (Cell(MathF.Min(a.Z, b.Z) - radius), Cell(MathF.Max(a.Z, b.Z) + radius));
                for (var j = Math.Max(j0, 0); j <= Math.Min(j1, side - 1); j++)
                    for (var i = Math.Max(i0, 0); i <= Math.Min(i1, side - 1); i++)
                    {
                        var (px, pz) = (Centre(i), Centre(j));
                        var t = length2 > 0f ? Math.Clamp(((px - a.X) * dx + (pz - a.Z) * dz) / length2, 0f, 1f) : 0f;
                        var (ex, ez) = (a.X + dx * t - px, a.Z + dz * t - pz);
                        if (ex * ex + ez * ez > radius * radius)
                            continue;
                        var at = j * side + i;
                        if (!float.IsNaN(level[at]) && widest[at] > line.Width)
                            continue;
                        level[at] = a.Level + (b.Level - a.Level) * t;
                        widest[at] = line.Width;
                    }
            }
        }

        var thin = new bool[side * side];
        for (var at = 0; at < thin.Length; at++)
            thin[at] = !float.IsNaN(level[at]) && widest[at] < Wide;
        narrow = thin;

        var riverArea = new bool[side * side];
        foreach (var area in Areas)
            Fill(area, (at) =>
            {
                thin[at] = false;
                if (area.Kind == WaterKind.Lake)
                    level[at] = area.Level;
                else
                    riverArea[at] = true;
            });

        // (The river areas' cells without a level: each the level of the nearest with one, spreading through the area.)
        var queue = new Queue<int>();
        for (var at = 0; at < level.Length; at++)
            if (riverArea[at] && !float.IsNaN(level[at]))
                queue.Enqueue(at);
        while (queue.Count > 0)
        {
            var at = queue.Dequeue();
            var (x, z) = (at % side, at / side);
            foreach (var (dx, dz) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
            {
                var (nx, nz) = (x + dx, z + dz);
                if (nx < 0 || nz < 0 || nx >= side || nz >= side)
                    continue;
                var next = nz * side + nx;
                if (!riverArea[next] || !float.IsNaN(level[next]))
                    continue;
                level[next] = level[at];
                queue.Enqueue(next);
            }
        }

        return level;

        int Cell(float metres) => (int)MathF.Floor(metres / size) + margin;

        // (An area's cells: each row's crossings of its rings' edges, sorted, the cells between each pair in.)
        void Fill(WaterArea area, Action<int> cell)
        {
            var crossings = new List<float>();
            for (var j = 0; j < side; j++)
            {
                var z = Centre(j);
                crossings.Clear();
                foreach (var ring in area.Rings)
                    for (var k = 0; k < ring.Length; k++)
                    {
                        var (a, b) = (ring[k], ring[(k + 1) % ring.Length]);
                        if ((a.Z <= z) == (b.Z <= z))
                            continue;
                        crossings.Add(a.X + (z - a.Z) / (b.Z - a.Z) * (b.X - a.X));
                    }
                if (crossings.Count < 2)
                    continue;
                crossings.Sort();
                for (var c = 0; c + 1 < crossings.Count; c += 2)
                {
                    var from = Math.Max((int)MathF.Ceiling(crossings[c] / size - 0.5f) + margin, 0);
                    var to = Math.Min((int)MathF.Floor(crossings[c + 1] / size - 0.5f) + margin, side - 1);
                    for (var i = from; i <= to; i++)
                        cell(j * side + i);
                }
            }
        }
    }
}
