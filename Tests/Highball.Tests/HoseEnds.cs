using System.Numerics;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Every model's air hoses as the game takes them out (VehicleMeshes.OwnHoses), every livery: where each end's was fixed, listed in
/// result.txt; whether both ends have one, on the right side, at a sensible height, the same on both, and by the coupler; and how much
/// of the model went. Only files read: the game isn't started.
public static class HoseEnds
{
    public const string Name = "hose-ends";

    public static int Check()
    {
        var run = new Run(Name);
        foreach (var v in VehicleLibrary.All)
            foreach (var group in v.Liveries.GroupBy(l => Of(v, l.Model)))
            {
                var (front, rear, frontWay, rearWay, gone) = group.Key;
                run.Note($"{v.Id} x{group.Count()}: front {Text(front, v)} out {Way(frontWay)}, rear {Text(rear, v)} out {Way(rearWay)}, {gone} triangles out");
                foreach (var (at, side, end) in new[] { (front, 1f, "front"), (rear, -1f, "rear") })
                {
                    if (at is not { } p)
                    {
                        run.Note($"    no hose on its {end}: the usual place");
                        continue;
                    }

                    var inFrom = v.Length * 0.5 - p.Z * side;
                    run.Check(p.X * side is > 0.1f and < 0.6f, $"{v.Id} {group.First().Id} {end}: on its side");
                    run.Check(p.Y is > 0.5f and < 1.1f, $"{v.Id} {group.First().Id} {end}: its height");
                    run.Check(inFrom is > 0.05 and < 0.9, $"{v.Id} {group.First().Id} {end}: by the coupler");
                }

                run.Check(gone < 2500, $"{v.Id} {group.First().Id}: only hoses out");
                run.Check((front is null) == (rear is null), $"{v.Id} {group.First().Id}: both ends alike");
            }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static (Vector3? Front, Vector3? Rear, Vector3? FrontWay, Vector3? RearWay, int Gone) Of(VehicleDef v, string model)
    {
        var origins = new Dictionary<string, Brutal.Numerics.float3>();
        var body = ModelFile.ReadNodes(model, n => n == "Body", origins, _ => false).GetValueOrDefault("Body");
        if (body is null)
            return default;
        body = [.. body.Where(l => !v.Hide.Contains(l.Look.Name))];
        var shapes = body.Select(l => l.Shape).ToArray();
        var before = shapes.Sum(s => s.Indices.Length / 3);
        var (front, rear, frontWay, rearWay) = VehicleMeshes.OwnHoses(shapes, [.. body.Select(l => l.Look.Name)], origins.GetValueOrDefault("Body"));
        return (Rounded(front), Rounded(rear), Rounded(frontWay), Rounded(rearWay), before - shapes.Sum(s => s.Indices.Length / 3));
    }

    private static Vector3? Rounded(Brutal.Numerics.float3? p) =>
        p is { } q ? new Vector3(MathF.Round(q.X, 2), MathF.Round(q.Y, 2), MathF.Round(q.Z, 2)) : null;

    private static string Way(Vector3? w) => w is { } q ? $"({q.X:0.00} {q.Y:0.00} {q.Z:0.00})" : "unknown";

    private static string Text(Vector3? p, VehicleDef v) => p is { } q ? $"({q.X:0.00} {q.Y:0.00}, {v.Length * 0.5 - MathF.Abs(q.Z):0.00} in)" : "none";
}
