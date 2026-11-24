using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Highball.Track;

/// The whole route's track built at once: the lines solved from the ways, their heights fitted to the ground under them, the
/// layouts at the junctions and the bridges found. The ground is shaped to carry it tile by tile after (ShapeGround).
public sealed class TrackBuild
{
    public NetworkLines Lines { get; }

    private readonly ITerrainHeights _terrain;
    private readonly Dictionary<CellId, byte[]> _sculpt;

    private TrackBuild(NetworkLines lines, ITerrainHeights terrain, Dictionary<CellId, byte[]> sculpt) =>
        (Lines, _terrain, _sculpt) = (lines, terrain, sculpt);

    /// stage: told the name of each stage as it's finished (for timing them).
    public static TrackBuild Run(RouteState route, ITerrainHeights terrain, Action<string>? stage = null)
    {
        var input = TrackInput.From(route, terrain);
        stage?.Invoke("input");
        return Run(input, route.AllTerrainEdits, terrain, stage);
    }

    /// The track of the ways in input alone (the whole route's, or those round an edit: LocalTrack), with the route's hand sculpting.
    public static TrackBuild Run(TrackInput input, IEnumerable<TerrainEdit> sculpting, ITerrainHeights terrain, Action<string>? stage = null)
    {
        var lines = NetworkLines.Build(input);
        stage?.Invoke("lines");
        var tiles = terrain.Tiles.Where(lines.HasPoints).ToArray();
        Parallel.For(0, tiles.Length, i => lines.SampleGround(tiles[i], terrain.Load(tiles[i]), terrain.Samples));
        stage?.Invoke("ground sampled");
        lines.FinishProfiles();
        stage?.Invoke("profiles");
        lines.FindLayouts(input.Nodes);
        lines.Bridges = BridgePlanner.Find(lines);
        stage?.Invoke("layouts and bridges");
        var sculpt = new Dictionary<CellId, byte[]>();
        foreach (var edit in sculpting)
            sculpt[edit.Tile] = edit.Data;
        return new TrackBuild(lines, terrain, sculpt);
    }

    /// Every tile the lines reach shaped to carry them, side by side; each tile is handed to shaped as the ground was built (raw), as
    /// the lines shape it, and with the hand sculpting on top (what's drawn). The mapped tracks' marks are draped over the last.
    /// only: just these tiles, lines or none.
    public void ShapeGround(Action<CellId, float[], float[], float[]> shaped, IReadOnlySet<CellId>? only = null)
    {
        var tiles = _terrain.Tiles.Where(t => only?.Contains(t) ?? Lines.LinesIn(t).Count > 0).ToArray();
        Parallel.For(0, tiles.Length, i =>
        {
            var id = tiles[i];
            var raw = _terrain.Load(id);
            var track = (float[])raw.Clone();
            Lines.Conform(id, track, _terrain.Samples);
            var ground = (float[])track.Clone();
            if (_sculpt.TryGetValue(id, out var data) && Sculpt(data, ground.Length) is { } offsets)
                for (var k = 0; k < ground.Length; k++)
                    ground[k] += offsets[k];
            Lines.DrapeMarks(id, ground, _terrain.Samples);
            shaped(id, raw, track, ground);
        });
    }

    /// The ground round the bridge ends shaped finer than the tiles' (NetworkLines.DetailRegions), side by side: each region's
    /// heights (CellQuads times its Sub, plus one, a side, from its Gx0, Gz0), the ground as built drawn between the tiles' samples and
    /// shaped to the lines (without the hand sculpting, which is added where it's drawn), handed to shaped. only: just the regions it takes.
    public void ShapeDetails(Action<NetworkLines.DetailRegion, float[], int> shaped, Func<NetworkLines.DetailRegion, bool>? only = null)
    {
        var quads = _terrain.Samples - 1;
        var tiles = _terrain.Tiles;
        var (minGx, maxGx) = (tiles.Min(t => t.I) * quads, (tiles.Max(t => t.I) + 1) * quads);
        var (minGz, maxGz) = (-(tiles.Max(t => t.J) + 1) * quads, -tiles.Min(t => t.J) * quads);
        var raw = new System.Collections.Concurrent.ConcurrentDictionary<CellId, Lazy<float[]>>();

        // The ground as built at a sample of the tiles' grid (gx east, gz south): from the tile it's in, or on an edge two tiles
        // share, the first built one of the tile to the west, to the north, to the north-west.
        float Raw(int gx, int gz)
        {
            gx = Math.Clamp(gx, minGx, maxGx);
            gz = Math.Clamp(gz, minGz, maxGz);
            var (i, k) = (NetworkLines.FloorDiv(gx, quads), NetworkLines.FloorDiv(gz, quads));
            var (sx, sz) = (gx - i * quads, gz - k * quads);
            CellId id;
            if (tiles.Contains(id = new CellId(i, -k - 1)))
            {
            }
            else if (sx == 0 && tiles.Contains(id = new CellId(i - 1, -k - 1)))
                sx = quads;
            else if (sz == 0 && tiles.Contains(id = new CellId(i, -k)))
                sz = quads;
            else if (sx == 0 && sz == 0 && tiles.Contains(id = new CellId(i - 1, -k)))
                (sx, sz) = (quads, quads);
            else
                return 0f;
            return raw.GetOrAdd(id, t => new Lazy<float[]>(() => _terrain.Load(t))).Value[sz * _terrain.Samples + sx];
        }

        Parallel.ForEach(Lines.DetailRegions.Where(r => only?.Invoke(r) ?? true), region =>
        {
            var sub = region.Sub;
            var n = NetworkLines.CellQuads * sub + 1;
            var heights = new float[n * n];
            for (var v = 0; v < n; v++)
                for (var u = 0; u < n; u++)
                {
                    var (gx, tx) = Math.DivRem(u, sub);
                    var (gz, tz) = Math.DivRem(v, sub);
                    var (fx, fz) = (tx / (float)sub, tz / (float)sub);
                    var (x, z) = (region.Gx0 + gx, region.Gz0 + gz);
                    var top = Raw(x, z) + (Raw(x + 1, z) - Raw(x, z)) * fx;
                    var bottom = Raw(x, z + 1) + (Raw(x + 1, z + 1) - Raw(x, z + 1)) * fx;
                    heights[v * n + u] = top + (bottom - top) * fz;
                }

            Lines.ConformFine(heights, n, region.Gx0 * (double)_terrain.Spacing, region.Gz0 * (double)_terrain.Spacing, _terrain.Spacing / sub);
            shaped(region, heights, n);
        });
    }

    /// A tile's hand sculpting: an offset per sample, gzipped floats (v2's Edits.bin.gz); null if it's not one a sample.
    private static float[]? Sculpt(byte[] data, int samples)
    {
        using var input = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        var offsets = MemoryMarshal.Cast<byte, float>(output.GetBuffer().AsSpan(0, (int)output.Length)).ToArray();
        return offsets.Length == samples ? offsets : null;
    }
}
