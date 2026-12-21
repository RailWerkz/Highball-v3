using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// A ground cell's paint: how much of it each of the ground's materials is (Content/Materials/Library/Ground's, GroundTextures.Materials'
/// order), 0 to 255. Added up they're how much of the cell is painted (no more than 255); the rest of it is the land cover's own mix.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct GroundPaint
{
    public byte Grass, Dirt, Cliff, Bare, Sand, Gravel, Ballast;

    public readonly int Total => Grass + Dirt + Cliff + Bare + Sand + Gravel + Ballast;

    /// Each material's share, in GroundTextures.Materials' order.
    public byte this[int material]
    {
        readonly get => material switch { 0 => Grass, 1 => Dirt, 2 => Cliff, 3 => Bare, 4 => Sand, 5 => Gravel, _ => Ballast };
        set
        {
            switch (material)
            {
                case 0: Grass = value; break;
                case 1: Dirt = value; break;
                case 2: Cliff = value; break;
                case 3: Bare = value; break;
                case 4: Sand = value; break;
                case 5: Gravel = value; break;
                default: Ballast = value; break;
            }
        }
    }
}

/// A ground cell's paint as Ground.bin first kept it ("HBG1"), before gravel and ballast: read in and made a GroundPaint.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct GroundPaintFirst
{
    public byte Grass, Dirt, Cliff, Bare, Sand;

    public readonly GroundPaint Now => new() { Grass = Grass, Dirt = Dirt, Cliff = Cliff, Bare = Bare, Sand = Sand };
}

/// A vegetation cell's paint: what grows there (0, what the land cover says, untouched; 1 on, one of TileEdits.VegetationKinds;
/// LandCover, what the land cover says, thinned or thickened) and how thickly (0 to 255; nothing grows at 0).
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct VegetationPaint
{
    public byte Kind, Density;
}

/// A height sample's edit: the height it's shaped to, and how much (Mask, 0 to 255): the ground is the downloaded height blended toward
/// Target by Mask / 255.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct HeightEdit
{
    public float Target;
    public byte Mask;
}

/// A grid of edits, held in blocks of Block by Block, only the blocks written to: a block not held is all zeros (nothing edited), so a
/// tile edited in one place holds one block. Rows north to south, x east.
public interface IEditGrid
{
    /// A block (an array of the grid's cells), or null if it isn't held.
    Array? BlockAt(int block);

    /// A block put back as it was (null: none).
    void SetBlock(int block, Array? cells);
}

public sealed class EditGrid<T> : IEditGrid where T : unmanaged
{
    public const int Block = 64;

    /// Cells a side, and blocks a side.
    public int Side { get; }
    public int Blocks { get; }

    private readonly T[]?[] _blocks;
    private int _held;

    public EditGrid(int side)
    {
        Side = side;
        Blocks = (side + Block - 1) / Block;
        _blocks = new T[]?[Blocks * Blocks];
    }

    /// Whether any block's held.
    public bool Any => _held > 0;

    /// A cell's edit (zeros where none, or off the grid).
    public T Get(int x, int z)
    {
        if ((uint)x >= (uint)Side || (uint)z >= (uint)Side)
            return default;
        var block = _blocks[z / Block * Blocks + x / Block];
        return block is null ? default : block[z % Block * Block + x % Block];
    }

    /// A cell to write to, its block made if it wasn't held (the stroke told first, so it can keep the block as it was).
    public ref T At(int x, int z, BrushStroke? stroke)
    {
        var index = z / Block * Blocks + x / Block;
        stroke?.Touch(this, index);
        if (_blocks[index] is not { } block)
        {
            _blocks[index] = block = new T[Block * Block];
            _held++;
        }

        return ref block[z % Block * Block + x % Block];
    }

    public Array? BlockAt(int block) => _blocks[block];

    /// The cells the blocks held cover (x0, z0, x1, z1, inclusive), or null if none are.
    public (int X0, int Z0, int X1, int Z1)? Bounds()
    {
        (int X0, int Z0, int X1, int Z1)? bounds = null;
        for (var k = 0; k < _blocks.Length; k++)
        {
            if (_blocks[k] is null)
                continue;
            var (x, z) = (k % Blocks * Block, k / Blocks * Block);
            var (x1, z1) = (Math.Min(x + Block, Side) - 1, Math.Min(z + Block, Side) - 1);
            bounds = bounds is { } b ? (Math.Min(b.X0, x), Math.Min(b.Z0, z), Math.Max(b.X1, x1), Math.Max(b.Z1, z1)) : (x, z, x1, z1);
        }

        return bounds;
    }

    /// The cells of the blocks that aren't as another grid's (x0, z0, x1, z1, inclusive; a block held in one and not the other is, if
    /// it's all zeros), or null if none differ.
    public (int X0, int Z0, int X1, int Z1)? Differs(EditGrid<T> other)
    {
        (int X0, int Z0, int X1, int Z1)? bounds = null;
        for (var k = 0; k < _blocks.Length; k++)
        {
            var a = MemoryMarshal.AsBytes(_blocks[k].AsSpan());
            var b = MemoryMarshal.AsBytes(other._blocks[k].AsSpan());
            if (a.Length == b.Length ? a.SequenceEqual(b) : (a.Length == 0 ? b : a).IndexOfAnyExcept((byte)0) < 0)
                continue;
            var (x, z) = (k % Blocks * Block, k / Blocks * Block);
            var (x1, z1) = (Math.Min(x + Block, Side) - 1, Math.Min(z + Block, Side) - 1);
            bounds = bounds is { } c ? (Math.Min(c.X0, x), Math.Min(c.Z0, z), Math.Max(c.X1, x1), Math.Max(c.Z1, z1)) : (x, z, x1, z1);
        }

        return bounds;
    }

    public void SetBlock(int block, Array? cells)
    {
        var was = _blocks[block] is not null;
        _blocks[block] = (T[]?)cells;
        _held += (cells is not null ? 1 : 0) - (was ? 1 : 0);
    }

    /// The blocks held that aren't all zeros, copied (to be written while the grid goes on being edited); those that are let go.
    public List<(int Block, T[] Cells)> Snapshot()
    {
        var held = new List<(int, T[])>();
        for (var k = 0; k < _blocks.Length; k++)
        {
            if (_blocks[k] is not { } block)
                continue;
            if (MemoryMarshal.AsBytes(block.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
            {
                SetBlock(k, null);
                continue;
            }

            held.Add((k, (T[])block.Clone()));
        }

        return held;
    }

    /// Blocks written: cells a side, how many, then each one's index and cells.
    public static void Write(BinaryWriter w, int side, List<(int Block, T[] Cells)> blocks)
    {
        w.Write(side);
        w.Write(blocks.Count);
        foreach (var (block, cells) in blocks)
        {
            w.Write(block);
            w.Write(MemoryMarshal.AsBytes(cells.AsSpan()));
        }
    }

    /// Blocks read in, as Write wrote them.
    public void Read(BinaryReader r)
    {
        if (r.ReadInt32() != Side)
            throw new InvalidDataException($"not {Side} cells a side");
        var count = r.ReadInt32();
        for (var k = 0; k < count; k++)
        {
            var index = r.ReadInt32();
            if ((uint)index >= (uint)_blocks.Length)
                throw new InvalidDataException($"block {index} off the grid");
            var cells = new T[Block * Block];
            r.ReadExactly(cells.AsSpan());
            SetBlock(index, cells);
        }
    }
}

/// What a brush stroke changed, to undo and redo: each block it touched as it was before, and as it was after (kept once it's done).
public sealed class BrushStroke
{
    private readonly Dictionary<(IEditGrid Grid, int Block), (TileEdits Tile, Array? Before, Array? After)> _blocks = [];
    private TileEdits? _touching;

    /// The tile whose grids are about to be written to (so a block touched is kept with its tile).
    public void On(TileEdits tile) => _touching = tile;

    /// A block about to be written to, kept as it was the first time.
    public void Touch(IEditGrid grid, int block)
    {
        if (_touching is { } tile && !_blocks.ContainsKey((grid, block)))
            _blocks[(grid, block)] = (tile, grid.BlockAt(block) is { } cells ? (Array)cells.Clone() : null, null);
    }

    public bool Empty => _blocks.Count == 0;

    /// The tiles it touched.
    public IEnumerable<TileEdits> Tiles => _blocks.Values.Select(b => b.Tile).Distinct();

    /// The stroke done: each block it touched kept as it is now.
    public void Finish()
    {
        foreach (var key in _blocks.Keys.ToList())
        {
            var (tile, before, _) = _blocks[key];
            _blocks[key] = (tile, before, key.Grid.BlockAt(key.Block) is { } cells ? (Array)cells.Clone() : null);
        }
    }

    /// The blocks put back as they were before it (or after it, to redo), copied so the stroke keeps its own; each grid and block
    /// changed, with its tile.
    public List<(TileEdits Tile, IEditGrid Grid, int Block)> Put(bool after)
    {
        var changed = new List<(TileEdits, IEditGrid, int)>();
        foreach (var ((grid, block), (tile, before, done)) in _blocks)
        {
            grid.SetBlock(block, (after ? done : before)?.Clone() as Array);
            changed.Add((tile, grid, block));
        }

        return changed;
    }
}

/// A route tile's edits, made in the editor over what was downloaded: its ground painted (Ground, a cell every 2 m), its vegetation
/// (Vegetation, every 8 m, as the land cover is) and its heights shaped (Heights, a sample every metre, whatever its tile's detail;
/// its edge samples kept by both tiles that share them); and the ground shaped under the track (Trackbed, every metre, worked out from
/// the track whenever it changes, never edited by hand). Kept in the tile's own folder (Tiles/Tile_{column}_{row}), beside what was
/// downloaded: Ground.bin ("HBG2"; "HBG1", before gravel and ballast, read too), Vegetation.bin ("HBV1"), HeightEdits.bin ("HBE1") and Trackbed.bin ("HBT1") (TileFiles.EditFiles),
/// each deflated, only the blocks edited; a grid with nothing in it has no file. Downloading the tile again keeps them.
public sealed class TileEdits(Tile tile)
{
    public const int GroundCells = 1024, VegetationCells = 256, HeightSamples = 2049;

    /// Metres a side of a ground cell, a vegetation cell.
    public const double GroundCell = Tiles.Size / GroundCells, VegetationCell = Tiles.Size / VegetationCells;

    /// What can be painted to grow (stand-ins), a kind each from 1, and None (painted, it thins whatever grows to nothing); LandCover
    /// where what the land cover says grows has been made thinner or thicker (painted lightly at a stroke's edge).
    public static readonly string[] VegetationKinds = ["Grass", "Brush", "Deciduous trees", "Conifers", "None"];
    public static readonly byte NoVegetation = (byte)VegetationKinds.Length;
    public const byte LandCover = 255;

    /// The route tile.
    public Tile Tile { get; } = tile;

    public EditGrid<GroundPaint> Ground { get; } = new(GroundCells);
    public EditGrid<VegetationPaint> Vegetation { get; } = new(VegetationCells);
    public EditGrid<HeightEdit> Heights { get; } = new(HeightSamples);

    /// The trackbed: replaced whole each time it's worked out again.
    public EditGrid<TrackbedSample> Trackbed { get; set; } = new(HeightSamples);

    /// Whether it has any edits: what the terrain's cover gives a slot on the GPU (its paint, and where its heights are shaped, for the
    /// editor's heatmap of them).
    public bool AnyEdits => Ground.Any || Vegetation.Any || Heights.Any || Trackbed.Any;

    /// Goes up whenever its paint changes; the ground-cell rows changed since they were last taken.
    public int PaintVersion { get; private set; }
    private (int Z0, int Z1)? _paintRows;

    /// The ground-cell rows painted since the vegetation last asked (TakePlantRows), apart from the cover's.
    private (int Z0, int Z1)? _plantRows;

    /// Ground-cell rows z0 to z1 (inclusive) painted.
    public void Painted(int z0, int z1)
    {
        PaintVersion++;
        _paintRows = _paintRows is { } was ? (Math.Min(was.Z0, z0), Math.Max(was.Z1, z1)) : (z0, z1);
        _plantRows = _plantRows is { } plants ? (Math.Min(plants.Z0, z0), Math.Max(plants.Z1, z1)) : (z0, z1);
    }

    /// The rows painted since the vegetation last asked (none: null), for it to grow them again.
    public (int Z0, int Z1)? TakePlantRows()
    {
        var rows = _plantRows;
        _plantRows = null;
        return rows;
    }

    /// The rows painted since last asked (none: null).
    public (int Z0, int Z1)? TakePaintRows()
    {
        var rows = _paintRows;
        _paintRows = null;
        return rows;
    }

    /// Ground-cell rows z0 to z1 (inclusive) packed for the GPU, three words a cell (Words): grass, dirt, cliff and bare in the first, a
    /// byte each; sand, the vegetation's kind, its density, and how much its heights are shaped (the most of the four samples in it) in
    /// the second; gravel and ballast in the third.
    /// The trackbed's formation adds dirt to as much of a cell as isn't painted.
    /// How much of a ground cell the trackbed's dirt covers (0 to 255): its samples across the cell (its corners, edges and middle,
    /// the middle counting most), so its edge runs smoothly from cell to cell along a track, not in steps as one sample a cell gave.
    private int TrackDirt(int x, int z)
    {
        var (sum, weights) = (0, 0);
        for (var dz = 0; dz <= 2; dz++)
            for (var dx = 0; dx <= 2; dx++)
            {
                var w = (dx == 1 ? 2 : 1) * (dz == 1 ? 2 : 1);
                weights += w;
                if (Trackbed.Get(x * 2 + dx, z * 2 + dz) is { On: > 0 } bed)
                    sum += World.Trackbed.DirtOf(bed) * w;
            }

        return sum / weights;
    }

    public void Pack(int z0, int z1, Span<uint> into)
    {
        const int Ratio = GroundCells / VegetationCells;
        var at = 0;
        for (var z = z0; z <= z1; z++)
            for (var x = 0; x < GroundCells; x++)
            {
                var g = Ground.Get(x, z);
                if (Trackbed.Any && TrackDirt(x, z) is > 0 and var dirt)
                    g.Dirt = (byte)(g.Dirt + dirt * (255 - g.Total) / 255);
                var v = Vegetation.Get(x / Ratio, z / Ratio);
                var shaped = Heights.Any
                    ? Math.Max(Math.Max(Heights.Get(x * 2, z * 2).Mask, Heights.Get(x * 2 + 1, z * 2).Mask),
                        Math.Max(Heights.Get(x * 2, z * 2 + 1).Mask, Heights.Get(x * 2 + 1, z * 2 + 1).Mask))
                    : 0;
                into[at++] = g.Grass | (uint)g.Dirt << 8 | (uint)g.Cliff << 16 | (uint)g.Bare << 24;
                into[at++] = g.Sand | (uint)v.Kind << 8 | (uint)v.Density << 16 | (uint)shaped << 24;
                into[at++] = g.Gravel | (uint)g.Ballast << 8;
            }
    }

    /// How many words a ground cell's packed in (Pack).
    public const int Words = 3;
}

/// The route's tiles' edits (TileEdits): read from their tiles' folders the first time a tile's asked for (on whichever thread), made
/// when one's first edited, written back in the background after each change.
public sealed class TileEditStore
{
    private readonly ConcurrentDictionary<Tile, TileEdits?> _tiles = new();
    private Task _saving = Task.CompletedTask;

    /// Goes up whenever any tile's paint changes.
    public int PaintVersion { get; private set; }

    public void PaintChanged() => PaintVersion++;

    private static string FolderOf(Tile tile) => TileFiles.FolderOf(tile);

    /// A tile's edits forgotten (its tile deleted).
    public void Forget(Tile tile) => _tiles.TryRemove(tile, out _);

    /// A route tile's edits, or null if it has none.
    public TileEdits? Find(Tile tile) => _tiles.GetOrAdd(tile, Read);

    /// A route tile's edits, made if it had none (main thread).
    public TileEdits Open(Tile tile)
    {
        if (Find(tile) is { } edits)
            return edits;
        edits = new TileEdits(tile);
        _tiles[tile] = edits;
        return edits;
    }

    private TileEdits? Read(Tile tile)
    {
        var folder = FolderOf(tile);
        if (!TileFiles.EditFiles.Any(f => File.Exists(Path.Combine(folder, f))))
            return null;
        var edits = new TileEdits(tile);
        try
        {
            ReadGround(Path.Combine(folder, "Ground.bin"), edits.Ground);
            ReadGrid(Path.Combine(folder, "Vegetation.bin"), "HBV1"u8, edits.Vegetation);
            ReadGrid(Path.Combine(folder, "HeightEdits.bin"), "HBE1"u8, edits.Heights);
            ReadGrid(Path.Combine(folder, "Trackbed.bin"), "HBT1"u8, edits.Trackbed);
        }
        catch (Exception e)
        {
            Log.Warn($"Edits: {TileFiles.NameOf(tile)} unreadable ({e.Message})");
        }

        return edits;
    }

    /// The ground's paint read in: as it's kept now ("HBG2"), or as it was first kept ("HBG1", made over as it's now kept).
    private static void ReadGround(string path, EditGrid<GroundPaint> grid)
    {
        if (!File.Exists(path))
            return;
        var tag = new byte[4];
        using (var peek = new System.IO.Compression.ZLibStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress))
            peek.ReadExactly(tag);
        if (tag.AsSpan().SequenceEqual("HBG2"u8))
        {
            ReadGrid(path, "HBG2"u8, grid);
            return;
        }

        var first = new EditGrid<GroundPaintFirst>(grid.Side);
        ReadGrid(path, "HBG1"u8, first);
        for (var k = 0; k < first.Blocks * first.Blocks; k++)
            if (first.BlockAt(k) is GroundPaintFirst[] cells)
                grid.SetBlock(k, Array.ConvertAll(cells, c => c.Now));
    }

    private static void ReadGrid<T>(string path, ReadOnlySpan<byte> tag, EditGrid<T> grid) where T : unmanaged
    {
        if (!File.Exists(path))
            return;
        using var r = Files.OpenDeflated(path, tag);
        grid.Read(r);
    }

    /// A tile's edits written (main thread: copied now, written in the background, one save after another): each grid with anything
    /// in it to its file, those with nothing taken away.
    public void Save(TileEdits edits)
    {
        var (ground, vegetation, heights, trackbed) = (edits.Ground.Snapshot(), edits.Vegetation.Snapshot(), edits.Heights.Snapshot(), edits.Trackbed.Snapshot());
        var folder = FolderOf(edits.Tile);
        _saving = _saving.ContinueWith(_ =>
        {
            try
            {
                if (!Directory.Exists(folder))
                    return;
                WriteGrid(Path.Combine(folder, "Ground.bin"), "HBG2"u8.ToArray(), TileEdits.GroundCells, ground);
                WriteGrid(Path.Combine(folder, "Vegetation.bin"), "HBV1"u8.ToArray(), TileEdits.VegetationCells, vegetation);
                WriteGrid(Path.Combine(folder, "HeightEdits.bin"), "HBE1"u8.ToArray(), TileEdits.HeightSamples, heights);
                WriteGrid(Path.Combine(folder, "Trackbed.bin"), "HBT1"u8.ToArray(), TileEdits.HeightSamples, trackbed);
            }
            catch (Exception e)
            {
                Log.Warn($"Edits: {TileFiles.NameOf(edits.Tile)} not saved ({e.Message})");
            }
        }, TaskScheduler.Default);
    }

    private static void WriteGrid<T>(string path, byte[] tag, int side, List<(int Block, T[] Cells)> blocks) where T : unmanaged
    {
        if (blocks.Count == 0)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }

        Files.Replace(path, stream =>
        {
            using var w = Files.WriteDeflated(stream, tag);
            EditGrid<T>.Write(w, side, blocks);
        });
    }

    /// Every save started written.
    public void Flush() => _saving.Wait();

    /// Every tile's edits let go of, once they're written (another route's to be read).
    public void Clear()
    {
        Flush();
        _tiles.Clear();
    }
}
