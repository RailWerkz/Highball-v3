using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using Highball.Editor;
using Highball.World;

namespace Highball.Tests;

/// The ground's paint as it's kept (GroundPaint: the strongest four materials), with no window: the real route's painted tiles read in from
/// however they were saved and looked at cell by cell against what's in the file (only read, never written); saved to a folder of its own and
/// read back; packed for the GPU and unpacked as the shader does; brushed on; and a bridge deck's paint, old and new.
public static class GroundPaints
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check()
    {
        var run = new Run("ground-paint");
        var folder = Directory.CreateTempSubdirectory("highball-ground-paint-").FullName;
        var read = typeof(TileEditStore).GetMethod("ReadGround", Any)!;
        var write = typeof(TileEditStore).GetMethod("WriteGrid", Any)!.MakeGenericMethod(typeof(GroundPaint));
        run.Check(GroundTextures.Materials.Length <= GroundPaint.Most && GroundTextures.Materials[GroundTextures.Dirt] == "Dirt" && GroundTextures.Materials[GroundTextures.Ballast] == "Ballast",
            $"{GroundTextures.Materials.Length} materials, room for {GroundPaint.Most}");
        try
        {
            foreach (var path in Directory.GetFiles(TileFiles.TilesFolder, "Ground.bin", SearchOption.AllDirectories))
            {
                var tile = Path.GetFileName(Path.GetDirectoryName(path)!);
                var (tag, raw) = Raw(path);
                var grid = new EditGrid<GroundPaint>(TileEdits.GroundCells);
                read.Invoke(null, [path, grid]);
                if (tag != "HBG3")
                {
                    var many = tag == "HBG1" ? 5 : 7;
                    var (cells, painted, over, wrong) = (0, 0, 0, 0);
                    foreach (var (block, bytes) in raw)
                    {
                        var now = (GroundPaint[])grid.BlockAt(block)!;
                        for (var k = 0; k < now.Length; k++)
                        {
                            var was = bytes.AsSpan(k * many, many).ToArray();
                            cells++;
                            var kinds = was.Count(b => b > 0);
                            painted += kinds > 0 ? 1 : 0;
                            over += kinds > 4 ? 1 : 0;
                            if (now[k].Total != was.Sum(b => b) || kinds <= 4 && Enumerable.Range(0, many).Any(m => now[k][m] != was[m]) || !Sound(now[k]))
                                wrong++;
                        }
                    }

                    run.Check(wrong == 0, $"{tile} ({tag}): {painted} painted cells of {cells} read as they were, {over} with more than four materials, {wrong} wrong");
                }

                var saved = Path.Combine(folder, tile + ".bin");
                write.Invoke(null, [saved, "HBG3"u8.ToArray(), TileEdits.GroundCells, grid.Snapshot()]);
                var again = new EditGrid<GroundPaint>(TileEdits.GroundCells);
                read.Invoke(null, [saved, again]);
                run.Check(Raw(saved).Tag == "HBG3" && grid.Differs(again) is null, $"{tile} saved and read back the same: {new FileInfo(path).Length / 1024.0:0.0} KB, now {new FileInfo(saved).Length / 1024.0:0.0} KB");
            }

            Packed(run);
            Brushed(run);
            Decks(run);
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static (string Tag, List<(int Block, byte[] Cells)>) Raw(string path)
    {
        using var z = new ZLibStream(File.OpenRead(path), CompressionMode.Decompress);
        using var r = new BinaryReader(z);
        var tag = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
        r.ReadInt32();
        var size = tag == "HBG1" ? 5 : tag == "HBG2" ? 7 : 8;
        return (tag, [.. Enumerable.Range(0, r.ReadInt32()).Select(_ => (r.ReadInt32(), r.ReadBytes(64 * 64 * size)))]);
    }

    /// No material in two slots, none named in an empty one, no more than a cell in all.
    private static bool Sound(GroundPaint p)
    {
        var held = Enumerable.Range(0, GroundPaint.Slots).Where(k => p.AmountIn(k) > 0).Select(k => p.MaterialIn(k)).ToArray();
        return held.Distinct().Count() == held.Length && p.Total <= 255 && Enumerable.Range(0, GroundPaint.Slots).All(k => p.AmountIn(k) > 0 || p.MaterialIn(k) == 0);
    }

    private static void Packed(Run run)
    {
        var (edits, rng, wrong) = (new TileEdits(new Tile(0, 0)), new Random(7), 0);
        for (var x = 0; x < TileEdits.GroundCells; x++)
        {
            ref var cell = ref edits.Ground.At(x, 5, null);
            for (var k = rng.Next(5); k > 0 && cell.Total < 255; k--)
                cell.Add(rng.Next(GroundPaint.Most), rng.Next(1, 256 - cell.Total));
            edits.Vegetation.At(x / 4, 1, null) = new VegetationPaint { Kind = (byte)(x / 4 % 6), Density = (byte)(x / 4) };
        }

        var words = new uint[TileEdits.GroundCells * TileEdits.Words];
        edits.Pack(5, 5, words);
        for (var x = 0; x < TileEdits.GroundCells; x++)
        {
            var (amounts, which, more, of) = (words[x * 3], words[x * 3 + 1], words[x * 3 + 2], new int[16]);
            for (var s = 0; s < 4; s++)
                of[which >> 4 * s & 0xF] += (int)(amounts >> 8 * s & 0xFF);
            var cell = edits.Ground.Get(x, 5);
            if (!Sound(cell) || Enumerable.Range(0, 16).Any(m => of[m] != cell[m]) || (more & 0xFF) != x / 4 % 6 || (more >> 8 & 0xFF) != (x / 4 & 0xFF))
                wrong++;
        }

        run.Check(wrong == 0, $"packed for the GPU, all {GroundPaint.Most} materials: {wrong} cells wrong");
    }

    private delegate void Brush(ref GroundPaint cell, int material, double w);

    private static void Brushed(Run run)
    {
        var editor = (EditorScreen)RuntimeHelpers.GetUninitializedObject(typeof(EditorScreen));
        typeof(EditorScreen).GetField("_dither", Any)!.SetValue(editor, new Random(3));
        var paint = typeof(EditorScreen).GetMethod("Paint", Any, [typeof(GroundPaint).MakeByRefType(), typeof(int), typeof(double)])!.CreateDelegate<Brush>(editor);
        var (rng, sound, full, fell) = (new Random(11), true, true, 0);
        for (var n = 0; n < 400; n++)
        {
            var cell = default(GroundPaint);
            for (var stroke = 0; stroke < 12; stroke++)
            {
                var (material, w, was) = (rng.Next(GroundTextures.Materials.Length), rng.NextDouble() * 0.3 + 0.002, cell.Total);
                for (var frame = rng.Next(1, 60); frame > 0; frame--)
                {
                    paint(ref cell, material, w);
                    sound &= Sound(cell);
                }

                fell = Math.Max(fell, was - cell.Total);
            }

            var last = rng.Next(GroundTextures.Materials.Length);
            for (var frame = 0; frame < 4000; frame++)
                paint(ref cell, last, 0.05);
            full &= cell[last] == 255;
            for (var frame = 0; frame < 4000; frame++)
                paint(ref cell, -1, 0.05);
            full &= cell.Total == 0 && cell.Equals(default(GroundPaint));
        }

        run.Check(sound, "brushed with any of them, one over another: never one twice, never more than a cell");
        run.Check(full, "held long enough it's all the one brushed, and erased it's none");
        run.Check(fell <= 12, $"brushing over it never bares it: {fell} of 255 at most, from the dither");
    }

    private static void Decks(Run run)
    {
        var old = new byte[6 * 5 * 7];
        var rng = new Random(5);
        for (var k = 0; k < 30; k++)
            (old[k * 7 + rng.Next(3)], old[k * 7 + 3 + rng.Next(4)]) = ((byte)rng.Next(100), (byte)rng.Next(150));
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, true))
            deflate.Write(old);
        var first = DeckPaint.Of($"-3 8 6 5 {Convert.ToBase64String(packed.ToArray())}");
        run.Check(first.Cells.Length == 30 && Enumerable.Range(0, 30 * 7).All(k => first.Cells[k / 7][k % 7] == old[k]), "a deck painted before reads as it was");
        first.Cells[4].Set(11, 77);
        var again = DeckPaint.Of(first.Text());
        run.Check(again.X0 == -3 && again.Z0 == 8 && again.Cells.SequenceEqual(first.Cells) && again.Cells[4][11] == 77, "and painted now, saved and read back the same");
    }
}
