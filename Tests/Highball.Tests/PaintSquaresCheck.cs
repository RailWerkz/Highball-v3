using System.Runtime.InteropServices;
using Highball.World;

namespace Highball.Tests;

/// The painted ground as it's kept on the GPU (PaintSquares), with no window: a route's tiles' own paint sorted into squares and put in a
/// pretend buffer, painted over, let go, cut down and put back, and every cell looked up as cover.glsl does, against the tile packed whole.
/// Nothing's saved.
public static class PaintSquaresCheck
{
    public const string Name = "paint-squares";
    private const int Cells = TileEdits.GroundCells, Row = Cells * TileEdits.Words;

    public static int Check()
    {
        var run = new Run(Name);
        var ids = Directory.GetDirectories(TileFiles.TilesFolder).Where(d => TileFiles.EditFiles.Any(f => File.Exists(Path.Combine(d, f))))
            .Select(d => Path.GetFileName(d)["Tile_".Length..].Split('_')).Select(p => new Tile(int.Parse(p[0]), int.Parse(p[1]))).ToList();
        var slots = 0;
        Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount / 3, 1) }, () => new uint[Row * Cells], (id, _, whole) =>
        {
            if (TerrainSource.Edits.Find(id) is { } edits)
            {
                edits.Pack(0, Cells - 1, whole);
                Interlocked.Add(ref slots, PaintSquares.Sort(whole).Squares.Length + 1);
            }

            return whole;
        }, _ => { });
        run.Check(slots > 0, $"{ids.Count} tiles with edits: {ids.Count * Row * (long)Cells * 4 / 1048576} MB whole, {slots * PaintSquares.SlotBytes / 1048576} MB in {slots} squares");

        var (store, buffer, random) = (new PaintSquares(), Array.Empty<uint>(), new Random(5));
        var held = new Dictionary<Tile, uint[]>();
        var waiting = new List<Action>();
        void Flush()
        {
            if (buffer.Length < store.Capacity * PaintSquares.SlotWords)
                Array.Resize(ref buffer, store.Capacity * PaintSquares.SlotWords);
            foreach (var w in store.Writes)
                CollectionsMarshal.AsSpan(store.Data).Slice(w.From, w.Count).CopyTo(buffer.AsSpan((int)w.To));
            store.Written();
        }

        int Wrong()
        {
            var wrong = 0;
            Parallel.ForEach(held, tile =>
            {
                var table = (store.TableOf(tile.Key) - 1) * (long)PaintSquares.SlotWords;
                for (var z = 0; z < Cells; z++)
                    for (var x = 0; x < Cells; x++)
                    {
                        var slot = buffer[table + z / 64 * 16 + x / 64];
                        var at = (slot - 1L) * PaintSquares.SlotWords + (z % 64 * 64 + x % 64) * 3;
                        var whole = (z * Cells + x) * 3;
                        var (a, m, v) = slot == 0 ? (0u, 0u, 0u) : (buffer[at], buffer[at + 1], buffer[at + 2]);
                        if (a != tile.Value[whole] || v != tile.Value[whole + 2] || a != 0 && m != tile.Value[whole + 1])
                            Interlocked.Increment(ref wrong);
                    }
            });
            return wrong;
        }

        void Hold(Tile id)
        {
            var whole = new uint[Row * Cells];
            TerrainSource.Edits.Find(id)!.Pack(0, Cells - 1, whole);
            store.Put(id, PaintSquares.Sort(whole));
            held[id] = whole;
            Flush();
        }

        void Paint(Tile id)
        {
            var (x0, z0, wide, tall) = (random.Next(Cells - 90), random.Next(Cells - 90), random.Next(1, 90), random.Next(1, 90));
            var whole = held[id];
            for (var z = z0; z < z0 + tall; z++)
                for (var x = x0; x < x0 + wide; x++)
                    whole[(z * Cells + x) * 3] = whole[(z * Cells + x) * 3 + 2] = random.Next(4) == 0 ? 0u : (uint)random.Next();
            store.PutRows(id, z0, whole.AsSpan(z0 * Row, tall * Row));
            Flush();
        }

        var some = ids.Where(id => TerrainSource.Edits.Find(id) is { AnyEdits: true }).Take(16).ToList();
        some.ForEach(Hold);
        run.Check(Wrong() == 0, $"{some.Count} tiles put: {Wrong()} cells not as packed whole");
        for (var k = 0; k < 200; k++)
            Paint(some[random.Next(some.Count)]);
        run.Check(Wrong() == 0, $"200 strokes painted over them: {Wrong()} cells wrong");

        // (Let go with their slots given back late, as the frames reading them finish; some given back only after it's cut down.)
        foreach (var id in some.Take(13))
        {
            waiting.Add(store.Drop(id));
            held.Remove(id);
        }

        waiting.Take(6).ToList().ForEach(give => give());
        var before = store.Capacity;
        var roomy = store.Roomy;
        var old = buffer;
        var moves = store.Compact();
        buffer = new uint[store.Capacity * PaintSquares.SlotWords];
        foreach (var (from, to) in moves)
            old.AsSpan(from * PaintSquares.SlotWords, PaintSquares.SlotWords).CopyTo(buffer.AsSpan(to * PaintSquares.SlotWords));
        Flush();
        waiting.Skip(6).ToList().ForEach(give => give());
        run.Check(roomy && store.Capacity < before && Wrong() == 0, $"13 let go: room for {before} cut to {store.Capacity}, {Wrong()} cells wrong");

        some.Take(8).ToList().ForEach(Hold);
        for (var k = 0; k < 100; k++)
            Paint(held.Keys.ElementAt(random.Next(held.Count)));
        run.Check(Wrong() == 0, $"8 put back and 100 strokes more: {Wrong()} cells wrong");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
