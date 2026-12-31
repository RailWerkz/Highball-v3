using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// The wires a building brings with it (BuildingMeshes.WiresIn, ObjectMeshes): the radio mast's nine guys read from its model, three each at
/// 62, 124 and 186 ft; hung on a mast turned about, each from its own end to its other, hardly sagging, as thick as it's named. Takes the
/// model file. Run: building-wires <rw_radio_mast.glb>
public static class BuildingWires
{
    public const string Name = "building-wires";

    public static int Check(string path)
    {
        var failed = 0;
        void Say(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
            failed += ok ? 0 : 1;
        }

        static double Far(float3 a, float3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

        var wires = BuildingMeshes.WiresIn(path);
        Say(wires.Count == 9, $"nine guys ({wires.Count})");
        Say(wires.GroupBy(w => MathF.Round(w.Thick * 1000f)).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())).SequenceEqual([(5f, 3), (6f, 3), (8f, 3)]), "three each of 5, 6 and 8 mm");
        Say(wires.All(w => w.From.Y > 17f && w.To.Y < 2f && Math.Abs(Math.Sqrt(w.To.X * w.To.X + w.To.Z * w.To.Z) - 160.0 * 0.3048) < 1.5), "each from the mast down to an anchor 160 ft out");

        var mast = new RouteObject { Kind = ObjectKind.Structure, Model = "rw_radio_mast", X = 1000.0, Y = 200.0, Z = -500.0, Heading = 90.0 };
        // (Facing east: its front, +z, east of it; its right, +x, south... as BuildingMeshes places it.)
        var along = TrackNetwork.WayOf(mast.Heading);
        Say(Far(ObjectMeshes.On(mast, new float3(0f, 0f, 10f), 1000.0, -500.0), new float3((float)along.X * 10f, 200f, (float)along.Z * 10f)) < 0.001, "its front the way it's headed");
        foreach (var wire in wires)
        {
            var (from, to) = (ObjectMeshes.On(mast, wire.From, 1000.0, -500.0), ObjectMeshes.On(mast, wire.To, 1000.0, -500.0));
            List<TrackVertex> vertices = [];
            List<uint> indices = [];
            ObjectMeshes.Hang(from, to, wire.Thick * 0.5f, 0.004f, vertices, indices);
            var middle = vertices[vertices.Count / 2].Position;
            Say(Far(vertices[0].Position, from) < 0.001 && Far(vertices[^1].Position, to) < 0.001 && Math.Abs(Far(from, to) - Far(wire.From, wire.To)) < 0.01
                && vertices.All(v => Math.Abs(v.Material.Y - wire.Thick * 0.5f) < 1e-6f) && Far(middle, (from + to) * 0.5f) < Far(from, to) * 0.06 && indices.Count == (vertices.Count / 2 - 1) * 6,
                $"a {wire.Thick * 1000f:0} mm guy, {Far(from, to):0.0} m, end to end");
        }

        return failed;
    }
}
