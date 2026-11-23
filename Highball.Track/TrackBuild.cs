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
        var lines = NetworkLines.Build(input);
        stage?.Invoke("lines");
        var tiles = terrain.Tiles.ToArray();
        Parallel.For(0, tiles.Length, i => lines.SampleGround(tiles[i], terrain.Load(tiles[i]), terrain.Samples));
        stage?.Invoke("ground sampled");
        lines.FinishProfiles();
        stage?.Invoke("profiles");
        lines.FindLayouts(input.Nodes);
        lines.Bridges = BridgePlanner.Find(lines);
        stage?.Invoke("layouts and bridges");
        var sculpt = new Dictionary<CellId, byte[]>();
        foreach (var edit in route.AllTerrainEdits)
            sculpt[edit.Tile] = edit.Data;
        return new TrackBuild(lines, terrain, sculpt);
    }

    /// Every tile the lines reach shaped to carry them, side by side; each tile is handed to shaped as the ground was built (raw), as
    /// the lines shape it, and with the hand sculpting on top (what's drawn). The mapped tracks' marks are draped over the last.
    public void ShapeGround(Action<CellId, float[], float[], float[]> shaped)
    {
        var tiles = _terrain.Tiles.Where(t => Lines.LinesIn(t).Count > 0).ToArray();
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
