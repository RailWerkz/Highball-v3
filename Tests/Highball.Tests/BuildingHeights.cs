using System.Diagnostics;
using Highball.World;

namespace Highball.Tests;

/// The height under a click on a building (BuildingMeshes.Hit), with no window: rays at the warehouse's drive-in door's sill, the building
/// turned several ways, each meeting it at the sill's own height; and one over the roof meeting nothing.
public static class BuildingHeights
{
    public const string Name = "building-heights";

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            // (The sill's middle in the model's own axes: Tools/Buildings/warehouse.py's drive-in door, its top 16 mm under the floor.)
            var (across, height, along) = (21.95, 1.496, 65.65);
            var shapes = ModelFile.ReadLooks(PlacedFiles.Find("rw_warehouse_closed")!).Select(l => l.Item1).ToList();
            foreach (var heading in (ReadOnlySpan<double>)[0.0, 37.0, 180.0, 301.5])
            {
                var building = new RouteObject { Kind = ObjectKind.Structure, Model = "rw_warehouse_closed", X = 412300.0, Y = 187.4, Z = -98700.0, Heading = heading };
                var w = TrackNetwork.WayOf(heading);
                (double X, double Y, double Z) At(double x, double y, double z) => (building.X + x * w.Z + z * w.X, building.Y + y, building.Z - x * w.X + z * w.Z);
                var (sill, eye) = (At(across, height, along), At(across + 9.0, 14.0, along + 25.0));
                var way = (X: (sill.X - eye.X) * 0.02, Y: (sill.Y - eye.Y) * 0.02, Z: (sill.Z - eye.Z) * 0.02);
                var clock = Stopwatch.StartNew();
                var hit = BuildingMeshes.Hit(shapes, building, eye, way);
                var took = clock.Elapsed.TotalMilliseconds;
                var got = eye.Y + way.Y * (hit ?? 0.0) - building.Y;
                run.Check(hit is not null && Math.Abs(got - height) < 0.01, $"Heading {heading}: the sill at {got:0.000} m over the building's foot, {height} expected; {took:0.0} ms");
                run.Check(BuildingMeshes.Hit(shapes, building, At(across, 30.0, along), (w.X, 0.0, w.Z)) is null, $"Heading {heading}: a ray over the roof meets nothing");
            }
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
