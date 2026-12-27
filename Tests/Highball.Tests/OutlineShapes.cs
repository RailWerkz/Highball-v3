using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// Plate girder and truss bridges laid by outline, with no window: each shape laid out over flat ground 7 m under its deck, its steelwork
/// looked at to be inside its outline and at its sides, its type saved and read back; and written as an .obj to be looked at.
public static class OutlineShapes
{
    private const double Ground = 100.0, Deck = 107.0;

    public static int Check()
    {
        var run = new Run("outline-shapes");
        var folder = Path.Combine(Path.GetTempPath(), "highball-outline-shapes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var regions = Regions.Load(folder);
            var track = new TrackNetwork(folder, regions);
            var outlines = new OutlineNetwork(folder, regions);
            outlines.Open();
            foreach (var type in new[] { BridgeType.PlateGirder, BridgeType.ThroughTruss })
                foreach (var (name, corners, ends, sided) in Shapes())
                {
                    var look = new DeckLook(corners, ends, [.. corners.Select(_ => Deck)]) { Type = type };
                    outlines.Begin();
                    var outline = outlines.Add(look);
                    outlines.End();
                    var deck = OutlineDeck.Of(outline, track, [], []);
                    run.Check(deck.Sided == sided && deck.Type == (sided ? type : BridgeType.Girder), $"{type} {name}: {deck.Type}, piers {string.Join(" ", deck.Piers.Select(p => p.ToString("0.00", CultureInfo.InvariantCulture)))}");
                    var b = new MeshBuilder((0.0, 0.0));
                    BridgeMeshes.OutlineBridge(b, deck, _ => Ground);
                    var (at, indices) = Of(b);
                    if (sided)
                    {
                        var out_ = at.Where(p => p.Y > Deck - 0.55 && !deck.Contains((p.X, p.Z))).Select(p => Outline.Nearest(deck.Ring, (p.X, p.Z)).Distance).DefaultIfEmpty(0.0).Max();
                        run.Check(out_ < 0.05, $"{type} {name}: over its piers it reaches at most {out_:0.000} m past its outline");
                    }

                    run.Check(at.All(p => double.IsFinite(p.X + p.Y + p.Z)), $"{type} {name}: {indices.Length / 3} triangles");
                    Directory.CreateDirectory("Results/outline-shapes");
                    var text = new StringBuilder();
                    foreach (var p in at)
                        text.Append(CultureInfo.InvariantCulture, $"v {p.X:0.0000} {-p.Z:0.0000} {p.Y - Ground:0.0000}\n");
                    for (var k = 0; k < indices.Length; k += 3)
                        text.Append(CultureInfo.InvariantCulture, $"f {indices[k] + 1} {indices[k + 1] + 1} {indices[k + 2] + 1}\n");
                    File.WriteAllText($"Results/outline-shapes/{type}-{name}.obj", text.ToString());
                }

            Thread.Sleep(500);
            var saved = string.Concat(Directory.GetFiles(folder, "Tile_*.xml", SearchOption.AllDirectories).Select(File.ReadAllText));
            run.Check(saved.Split("Type=\"ThroughTruss\"").Length - 1 == Shapes().Count && saved.Split("Type=\"PlateGirder\"").Length - 1 == Shapes().Count, "their types saved");
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static List<(string Name, (double X, double Z)[] Corners, bool[] Ends, bool Sided)> Shapes() =>
    [
        ("square", [(10, 10), (50, 10), (50, 20), (10, 20)], [false, true, false, true], true),
        ("other-way-round", [(10, 20), (50, 20), (50, 10), (10, 10)], [false, true, false, true], true),
        ("slanted", [(10, 10), (60, 10), (70, 22), (20, 22)], [false, true, false, true], true),
        ("widening", [(10, 10), (60, 6), (60, 26), (10, 20)], [false, true, false, true], true),
        ("bent", [(10, 10), (40, 10), (75, 18), (73, 28), (38, 20), (10, 20)], [false, false, true, false, false, true], true),
        ("short", [(10, 10), (22, 10), (22, 20), (10, 20)], [false, true, false, true], true),
        ("triangle", [(10, 10), (40, 10), (10, 30)], [false, true, true], false),
    ];

    private static (double3[] At, uint[] Indices) Of(MeshBuilder b)
    {
        object Field(string name) => typeof(MeshBuilder).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(b)!;
        return ([.. ((IEnumerable)Field("_vertices")).Cast<TrackVertex>().Select(v => new double3(v.Position.X, v.Position.Y, v.Position.Z))], [.. (List<uint>)Field("_indices")]);
    }
}
