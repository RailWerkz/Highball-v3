using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Highball.Track;

/// The ground as built, before any track shapes it: square tiles, one per route cell, of Samples x Samples heights (metres above sea
/// level) Spacing metres apart, rows north to south, row 0 the cell's north edge.
public interface ITerrainHeights
{
    int Samples { get; }
    float Spacing { get; }
    IReadOnlySet<CellId> Tiles { get; }

    /// A tile's heights, a new array each call (the caller may change it).
    float[] Load(CellId tile);
}

/// The tiles of a route folder's Terrain/I_J, as v2 built them: Tile.json (its samples and spacing, its lowest height) and
/// Heights.bin.gz (gzipped ushort decimetres above that lowest height, v2's Routes/RouteTile.cs).
public sealed class TerrainTiles : ITerrainHeights
{
    private readonly string _folder;
    private readonly HashSet<CellId> _tiles = [];

    public int Samples { get; }
    public float Spacing { get; }
    public IReadOnlySet<CellId> Tiles => _tiles;

    private sealed record TileInfo(int Samples, double Spacing, float MinHeight);

    public TerrainTiles(string routeFolder)
    {
        _folder = Path.Combine(routeFolder, "Terrain");
        if (Directory.Exists(_folder))
            foreach (var dir in Directory.GetDirectories(_folder))
                if (CellId.TryParse(Path.GetFileName(dir), out var id) && File.Exists(Path.Combine(dir, "Tile.json")))
                    _tiles.Add(id);
        if (_tiles.Count == 0)
            return;
        var first = Info(_tiles.First());
        (Samples, Spacing) = (first.Samples, (float)first.Spacing);
    }

    private TileInfo Info(CellId tile) =>
        JsonSerializer.Deserialize<TileInfo>(File.ReadAllText(Path.Combine(_folder, tile.ToString(), "Tile.json")))
        ?? throw new InvalidDataException($"Terrain tile {tile}: Tile.json is empty");

    public float[] Load(CellId tile)
    {
        var info = Info(tile);
        using var input = new GZipStream(File.OpenRead(Path.Combine(_folder, tile.ToString(), "Heights.bin.gz")), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        var packed = MemoryMarshal.Cast<byte, ushort>(output.GetBuffer().AsSpan(0, (int)output.Length));
        var heights = new float[info.Samples * info.Samples];
        for (var i = 0; i < heights.Length && i < packed.Length; i++)
            heights[i] = info.MinHeight + packed[i] / 10f;
        return heights;
    }
}
