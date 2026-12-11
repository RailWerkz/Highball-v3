using System.Globalization;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// The signal bridge's gantries, their arms let out (SignalGantry) to every length: as long as they should be, their legs and arms' ends
/// as the kit has them; each written out as a model (.obj) to look at. The game isn't started.
public static class Gantry
{
    public const string Name = "gantry";

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var three in (ReadOnlySpan<bool>)[false, true])
        {
            var parts = ModelFile.ReadParts(ContentPath.Get($"Meshes/Signals/gantry_{(three ? 3 : 2)}h.glb"));
            var whole = Everything(parts.Select(p => p.Value));
            for (var bays = 0; bays <= SignalGantry.MostBays; bays++)
            {
                var let = parts.Select(p => (p.Key, Shape: SignalGantry.Lengthened(p.Value, bays, p.Key.Contains("grate"), three))).ToList();
                var now = Everything(let.Select(p => p.Shape));
                var by = (float)(bays * SignalGantry.Bay);
                var name = $"{(three ? 3 : 2)} heads, {bays} bays";
                run.Check(Math.Abs(now.Min(p => p.X) - (whole.Min(p => p.X) - by)) < 1e-3 && Math.Abs(now.Max(p => p.X) - whole.Max(p => p.X)) < 1e-3,
                    $"{name}: {now.Max(p => p.X) - now.Min(p => p.X):0.00} m");
                var places = now.Select(p => Key(p.X, p.Y, p.Z)).ToHashSet();
                run.Check(whole.Where(p => p.X > 5.1f).All(p => places.Contains(Key(p.X, p.Y, p.Z))), $"{name}: its leg as it was");
                run.Check(whole.Where(p => p.X < 0.4f).All(p => places.Contains(Key(p.X - by, p.Y, p.Z))), $"{name}: its arm's end as it was");
                run.Check(SignalGantry.BaysOf(SignalGantry.SpanOf(bays)) == bays, $"{name}: kept by its span");
                Write(Path.Combine(run.Folder, $"gantry_{(three ? 3 : 2)}h_{bays}.obj"), let);
            }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static (int, int, int) Key(float x, float y, float z) => ((int)MathF.Round(x * 500f), (int)MathF.Round(y * 500f), (int)MathF.Round(z * 500f));

    private static List<(float X, float Y, float Z)> Everything(IEnumerable<ModelFile.Shape> shapes) =>
        [.. shapes.SelectMany(s => s.Positions).Select(p => (p.X, p.Y, p.Z))];

    private static void Write(string path, List<(string Key, ModelFile.Shape Shape)> parts)
    {
        var c = CultureInfo.InvariantCulture;
        using var w = new StreamWriter(path);
        var first = 1;
        foreach (var (key, shape) in parts)
        {
            w.WriteLine($"usemtl {key.Split('|')[^1]}");
            foreach (var p in shape.Positions)
                w.WriteLine(string.Create(c, $"v {p.X} {p.Y} {p.Z}"));
            foreach (var t in shape.Uvs)
                w.WriteLine(string.Create(c, $"vt {t.X} {1f - t.Y}"));
            for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
                w.WriteLine("f " + string.Join(' ', new[] { 0, 1, 2 }.Select(j => shape.Indices[k + j] + first).Select(v => $"{v}/{v}")));
            first += shape.Positions.Length;
        }
    }
}
