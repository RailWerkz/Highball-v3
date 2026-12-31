using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Highball.World;

namespace Highball.Tests;

/// The land's own mix of ground materials, with no window: the real route's land cover (only read) made into splats as the terrain does,
/// timed, and written out (Results/ground-mix/{area}.bin) to be drawn from above by a script.
public static class GroundMixes
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check()
    {
        var run = new Run("ground-mix");
        Directory.CreateDirectory("Results/ground-mix");
        var read = typeof(TerrainSource).GetMethod("ReadCover", Any)!;
        var origin = new Tile(500, 216);
        var source = (TerrainSource)typeof(TerrainSource).GetConstructors(Any)[0].Invoke([origin, new Dictionary<Tile, TileFiles.TileEntry>()]);
        var splat = typeof(TerrainSource).GetMethod("Splat", Any)!.CreateDelegate<Func<Dictionary<Tile, TerrainSource.TileData>, Tile, uint[]>>(source);
        foreach (var (name, i0, j0, side) in new[] { ("east", 498, 214, 5), ("west", -957, -142, 5), ("farm", 467, 227, 3), ("wet", 514, 207, 3) })
        {
            var tiles = new Dictionary<Tile, TerrainSource.TileData>();
            for (var j = j0 - 1; j <= j0 + side; j++)
                for (var i = i0 - 1; i <= i0 + side; i++)
                    if (new Tile(i, j) is var route && Directory.Exists(TileFiles.FolderOf(route)) && new Tile(i - origin.I, j - origin.J) is var id)
                        tiles[id] = (TerrainSource.TileData)typeof(TerrainSource).GetMethod("ReadCoarse", Any)!.Invoke(source, [id, default(TileDetail), TileFiles.FolderOf(route)])!;
            var times = new List<double>();
            using var file = new BinaryWriter(File.Create($"Results/ground-mix/{name}.bin"));
            file.Write(side);
            for (var j = j0 + side - 1; j >= j0; j--)
                for (var i = i0; i < i0 + side; i++)
                {
                    var id = new Tile(i - origin.I, j - origin.J);
                    var clock = Stopwatch.StartNew();
                    var made = tiles.ContainsKey(id) ? splat(tiles, id) : [];
                    if (made.Length > 0)
                        times.Add(clock.Elapsed.TotalMilliseconds);
                    file.Write(made.Length);
                    file.Write(MemoryMarshal.AsBytes(made.AsSpan()));
                }

            run.Check(times.Count > 0, $"{name}: {times.Count} tiles, {times.Order().ElementAt(times.Count / 2):0.0} ms each");
        }

        // (The tile with the most track packed for the GPU.)
        var most = Directory.GetFiles(TileFiles.TilesFolder, "Trackbed.bin", SearchOption.AllDirectories).MaxBy(p => new FileInfo(p).Length)!;
        var at = Path.GetFileName(Path.GetDirectoryName(most)!)["Tile_".Length..].Split('_');
        var edits = TerrainSource.Edits.Find(new Tile(int.Parse(at[0]), int.Parse(at[1])))!;
        var words = new uint[TileEdits.GroundCells * TileEdits.GroundCells * TileEdits.Words];
        edits.Pack(0, TileEdits.GroundCells - 1, words);
        var packing = Stopwatch.StartNew();
        edits.Pack(0, TileEdits.GroundCells - 1, words);
        run.Note($"      {at[0]} {at[1]} packed whole in {packing.Elapsed.TotalMilliseconds:0} ms");
        File.WriteAllBytes("Results/ground-mix/pack.bin", MemoryMarshal.AsBytes(words.AsSpan()).ToArray());
        Grass(run, source, splat, read, origin);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The blades' fields grown over flat ground in a real tile: how thick over its woods, towns and grassland; and with each material painted
    /// all over it, and grass painted over that.
    private static void Grass(Run run, TerrainSource source, Func<Dictionary<Tile, TerrainSource.TileData>, Tile, uint[]> splat, MethodInfo read, Tile origin)
    {
        var grow = typeof(Vegetation).GetMethod("GrowField", Any)!;
        var key = grow.GetParameters()[0].ParameterType;
        const int Info = 65 * 65;
        var (tile, tiles) = (new Tile(0, 0), new Dictionary<Tile, TerrainSource.TileData>());
        var coarse = new float[(int)Math.Pow(source.Quads / TerrainSource.CoarseStride + 1, 2)];
        for (var j = -1; j <= 1; j++)
            for (var i = -1; i <= 1; i++)
                tiles[new Tile(i, j)] = new TerrainSource.TileData { Id = new Tile(i, j), Detail = default, Coarse = coarse, MinHeight = 0, MaxHeight = 0, Cover = (byte[]?)read.Invoke(null, [TileFiles.FolderOf(new Tile(origin.I + i, origin.J + j))]) };
        var data = tiles[tile];
        data.Splat = splat(tiles, tile);
        var times = new List<double>();
        uint[] Field(int x, int z, TileEdits? edits)
        {
            var clock = Stopwatch.StartNew();
            var made = (uint[])grow.Invoke(null, [Activator.CreateInstance(key, true, 0, x, z - 64), data, edits, origin, source.Quads])!;
            times.Add(clock.Elapsed.TotalMilliseconds);
            return made;
        }

        static double Thick(uint[] field) => Enumerable.Range(0, 4096).Average(k => field[Info + k * 3 + 1] & 0xFF) / 255.0;
        var of = new Dictionary<int, List<double>>();
        for (var z = 1; z < 64; z += 4)
            for (var x = 1; x < 64; x += 4)
                (of.TryGetValue(data.Cover![(z * 4 + 2) * 256 + x * 4 + 2], out var list) ? list : of[data.Cover[(z * 4 + 2) * 256 + x * 4 + 2]] = []).Add(Thick(Field(x, z, null)));
        run.Note("      how thick the grass grows: " + string.Join(", ", of.OrderByDescending(o => o.Value.Count).Select(o => $"class {o.Key} {o.Value.Average():0.00} ({o.Value.Count})")));
        run.Check(of[10].Average() < of[50].Average() && of[10].Average() < 0.2, "thin in the woods");
        var ground = Activator.CreateInstance(typeof(Vegetation).GetNestedType("Ground", Any)!, [data, null, source.Quads])!;
        var (plants, growth) = (ground.GetType().GetMethod("Plants")!, ground.GetType().GetMethod("Growth")!);
        var stood = new Dictionary<int, (int N, double Bush, double Tree, double BushWas, double TreeWas)>();
        var spent = Stopwatch.StartNew();
        for (var z = 4; z < 2048; z += 8)
            for (var x = 4; x < 2048; x += 8)
            {
                var (bush, tree) = ((float, float))plants.Invoke(ground, [x, z])!;
                var (_, bushWas, treeWas) = ((float, float, float))growth.Invoke(ground, [x, z])!;
                var c = data.Cover![z / 8 * 256 + x / 8];
                var t = stood.GetValueOrDefault(c);
                stood[c] = (t.N + 1, t.Bush + bush, t.Tree + tree, t.BushWas + bushWas, t.TreeWas + treeWas);
            }

        run.Note($"      plants an hectare, was then now ({spent.Elapsed.TotalMilliseconds:0} ms a whole tile): " + string.Join("; ", stood.OrderByDescending(s => s.Value.N).Select(s =>
            $"class {s.Key} bushes {s.Value.BushWas / s.Value.N * 1e4:0} {s.Value.Bush / s.Value.N * 1e4:0}, trees {s.Value.TreeWas / s.Value.N * 1e4:0} {s.Value.Tree / s.Value.N * 1e4:0}")));
        var painted = new List<string>();
        var bare = true;
        for (var m = 0; m < GroundTextures.Materials.Length; m++)
        {
            var edits = new TileEdits(tile);
            for (var z = 0; z < 128; z++)
                for (var x = 0; x < 128; x++)
                    edits.Ground.At(x, z, null).Set(m, 255);
            var on = Thick(Field(4, 4, edits));
            for (var z = 0; z < 32; z++)
                for (var x = 0; x < 32; x++)
                    edits.Vegetation.At(x, z, null) = new VegetationPaint { Kind = 1, Density = 255 };
            var over = Thick(Field(4, 4, edits));
            painted.Add($"{GroundTextures.Materials[m]} {on:0.00}/{over:0.00}");
            bare &= over > 0.5 && (GroundTextures.Materials[m] is not ("TilledSoil" or "Mud") || on == 0.0);
        }

        run.Check(bare, "painted (and with grass painted over): " + string.Join(", ", painted));
        run.Note($"      a field takes {times.Order().ElementAt(times.Count / 2):0.00} ms");
    }
}
