using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// Which insulators a span's wired to (ObjectMeshes.SpanWires), read from the installed poles: no wire passing over either pole to its far
/// side whichever way each is turned, none crossing another, both sides wired along a line and round a square corner's middle pole; and a
/// pole by track that's been turned keeping its angle to it, slid along it or the track taken up and laid again. No route, no window.
public static class PoleSides
{
    public const string Name = "pole-sides";

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            foreach (var model in new[] { "pole_lattice", "pole_monopole", "pole_monopole_one_side", "pole_distribution", "pole_40kv", "pole_telegraph", "pole_telecom" })
                Turned(run, model);
            Slid(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static List<float3> Ties(string model)
    {
        var parts = ModelFile.ReadParts(ContentPath.Get($"Meshes/Utility/{model}.glb"));
        // (Each tie a 2 cm marker: the corners' own middles.)
        var ties = new List<List<float3>>();
        foreach (var p in parts["Wire"].Positions)
            if (ties.Find(t => Math.Abs(t[0].X - p.X) + Math.Abs(t[0].Y - p.Y) + Math.Abs(t[0].Z - p.Z) < 0.07) is { } known)
                known.Add(p);
            else
                ties.Add([p]);
        return [.. ties.Select(t => new float3((t.Min(p => p.X) + t.Max(p => p.X)) / 2f, (t.Min(p => p.Y) + t.Max(p => p.Y)) / 2f, (t.Min(p => p.Z) + t.Max(p => p.Z)) / 2f))];
    }

    private static RouteObject Pole(string model, double x, double z, double heading) => new() { Id = 1, Kind = ObjectKind.Pole, Model = model, X = x, Y = 0.0, Z = z, Heading = heading };

    private static void Turned(Run run, string model)
    {
        var ties = Ties(model);
        var oneSided = !ties.Any(t => t.X > 0.05f) || !ties.Any(t => t.X < -0.05f);
        var (over, crossed, doubled, none, spans) = (0, 0, 0, 0, 0);
        for (var bearing = 0.0; bearing < 360.0; bearing += 45.0)
            for (var ha = 0.0; ha < 360.0; ha += 15.0)
                for (var hb = 0.0; hb < 360.0; hb += 15.0)
                {
                    var way = TrackNetwork.WayOf(bearing);
                    var (a, b) = (Pole(model, 0.0, 0.0, ha), Pole(model, way.X * 120.0, way.Z * 120.0, hb));
                    var wires = ObjectMeshes.SpanWires(a, ties, b, ties, 0.0, 0.0).ToList();
                    spans++;
                    none += wires.Count == 0 ? 1 : 0;
                    doubled += wires.Select(w => w.From).Distinct().Count() < wires.Count || wires.Select(w => w.To).Distinct().Count() < wires.Count ? 1 : 0;
                    if (!oneSided)
                        over += wires.Any(w => Over(a, w.From, way) || Over(b, w.To, (-way.X, -way.Z))) ? 1 : 0;
                    crossed += wires.SelectMany((w, k) => wires.Skip(k + 1).Select(v => (w, v))).Any(p => Math.Abs(p.w.From.Y - p.v.From.Y) < 0.1 && Cross(p.w, p.v)) ? 1 : 0;
                }

        run.Check(over == 0 && none == 0 && doubled == 0, $"{model}: {spans} spans, {over} over a pole to its far side, {none} not wired, {doubled} two to an insulator");
        run.Check(crossed == 0, $"  {crossed} with wires crossing");
        // (Along the line both sides; the next pole square to it, one; a corner's middle pole at 45 degrees, both.)
        int Count(double ha, double hb) => ObjectMeshes.SpanWires(Pole(model, 0, 0, ha), ties, Pole(model, 120, 0, hb), ties, 0, 0).Count();
        run.Note($"NOTE  {model}: {ties.Count} ties; wires in line {Count(90, 90)}, one end at 45 {Count(90, 45)}, one end square {Count(90, 0)}, both square {Count(0, 0)}");
        if (model == "pole_monopole_one_side")
        {
            var two = Ties("pole_monopole");
            var turns = Enumerable.Range(0, 24).Select(k => k * 15.0).ToList();
            run.Check(turns.All(a => turns.All(b => Count(a, b) == 4)), "  its three wires and its top one, however turned");
            run.Check(turns.All(a => ObjectMeshes.SpanWires(Pole(model, 0, 0, a), ties, Pole("pole_monopole", 120, 0, 90), two, 0, 0).ToList() is { Count: 4 } w
                && w.Skip(1).Select(v => v.To.Z > 0.05f).Distinct().Count() == 1), "  to a two-sided one: all on the one side of it");
        }

        if (model is "pole_lattice" or "pole_monopole")
            run.Check(Count(90, 90) >= 6 && Count(90, 45) == Count(90, 90) && Count(90, 0) is 3 or 4 && Count(0, 0) is 3 or 4, "  both circuits along and at 45, one side square");
    }

    /// Whether a wire leaving a pole across its line starts on the side away from where it's going.
    private static bool Over(RouteObject pole, float3 tie, (double X, double Z) way)
    {
        var along = TrackNetwork.WayOf(pole.Heading);
        if (Math.Abs(along.X * way.X + along.Z * way.Z) > 0.643)
            return false;
        var (x, z) = (tie.X - pole.X, tie.Z - pole.Z);
        // (Off the pole's middle, and on the far side of it: its place across, against the way's.)
        var (across, out_) = (x * along.Z - z * along.X, way.X * along.Z - way.Z * along.X);
        return Math.Abs(across) > 0.05 && across * out_ < 0.0;
    }

    private static bool Cross((float3 From, float3 To) a, (float3 From, float3 To) b)
    {
        static double Side(float3 p, float3 q, float3 r) => (q.X - p.X) * (double)(r.Z - p.Z) - (q.Z - p.Z) * (double)(r.X - p.X);
        return Side(a.From, a.To, b.From) * Side(a.From, a.To, b.To) < -1e-3 && Side(b.From, b.To, a.From) * Side(b.From, b.To, a.To) < -1e-3;
    }

    private static void Slid(Run run)
    {
        var folder = Path.Combine(run.Folder, "net");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        Func<double, double, double> flat = (_, _) => 100.0;
        network.Begin();
        network.LayChain(flat, [TrackPart.Straight((100.0, -300.0), (500.0, -300.0))], null, null, "Main");
        network.End();
        static double Off(double a, double b) => Math.Abs(((a - b) % 360.0 + 540.0) % 360.0 - 180.0);
        foreach (var kind in new[] { ObjectKind.Pole, ObjectKind.Light })
        {
            network.Begin();
            var pole = network.PlaceObject(new RouteObject { Kind = kind, Model = kind == ObjectKind.Pole ? "pole_lattice" : "light_cobra", X = 300.0, Y = 100.0, Z = -312.0, Heading = 37.0, Offset = 12.0 });
            network.End();
            run.Check(pole.ByTrack && network.SlidAlong(pole, 25.0) is { } on && Off(on.Heading, 37.0) < 0.01 && Math.Abs(on.X - pole.X) > 24.0
                      && network.SlidAlong(pole, -25.0) is { } back && Off(back.Heading, 37.0) < 0.01, $"a turned {kind} by track slid either way keeps its angle");
            var segments = network.SegmentsNear((300.0, -300.0), 1.0).ToList();
            network.Begin();
            foreach (var s in segments)
                network.RemoveSegment(s);
            network.LayChain(flat, [TrackPart.Straight((100.0, -300.0), (500.0, -330.0))], null, null, "Main");
            network.End();
            var turn = TrackNetwork.BearingOf(TrackPart.Straight((100.0, -300.0), (500.0, -330.0)).DirectionAt(0.0)) - TrackNetwork.BearingOf(TrackPart.Straight((100.0, -300.0), (500.0, -300.0)).DirectionAt(0.0));
            var now = network.Objects[pole.Id];
            run.Check(Off(now.Heading, 37.0 + turn) < 0.05, $"the track laid again {turn:0.0} degrees round: the {kind} turned with it, to {now.Heading:0.0} from 37");
            network.Begin();
            network.DeleteObject(now);
            foreach (var s in network.SegmentsNear((300.0, -315.0), 5.0).ToList())
                network.RemoveSegment(s);
            network.LayChain(flat, [TrackPart.Straight((100.0, -300.0), (500.0, -300.0))], null, null, "Main");
            network.End();
        }
    }
}
