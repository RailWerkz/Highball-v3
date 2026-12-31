using System.Reflection;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// Oil mats as they're laid (TrackMesh.LayMat), on straights, curves and canted ones: the cloth over every tie, plate, spike, anchor and the
/// rail's foot, clear of the wheels' flanges, over its bed; its bolts one set to each tie, on it, or on concrete ties to each
/// board between two, on that, and right down on the cloth; unbroken where one segment meets the next;
/// cut past a tie where the track's own ties stop; none on paved track; saved and read back; and its bolts and ties where
/// track.frag has them. Opens nothing.
public static class OilMats
{
    public const string Name = "oil-mats";
    private const float TieTop = 0.483f, RailCentre = 0.7548f;
    private static readonly Tile Home = new(500, 216);
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public static int Check()
    {
        var run = new Run(Name);
        ContentPath.AppName = "Highball";
        try
        {
            var folder = Path.Combine(run.Folder, "route");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            var fastenings = ModelFile.ReadParts(ContentPath.Get("Meshes/Track/fastenings.glb"));
            var ties = ModelFile.ReadParts(ContentPath.Get("Meshes/Track/ties.glb"));
            // (Everything that stands on a tie: its corners in the tie's own place, across, up from its top, along; the spikes as far up as one under
            // a mat stands, both rails'.)
            var under = new List<(string What, float3 P)>();
            foreach (var (name, shape) in ties)
                under.AddRange(shape.Positions.Select(p => (name, p)));
            foreach (var (name, shape) in fastenings.Where(f => f.Key.StartsWith("plate") || f.Key.StartsWith("spike") || f.Key.StartsWith("anchor")))
                foreach (var p in shape.Positions)
                    foreach (var side in new[] { -1f, 1f })
                        under.Add((name, new float3(side * (RailCentre + p.X), p.Y + (name.StartsWith("spike") ? 0.0035f : 0f), p.Z)));
            // (A concrete one's, as TrackMesh.Clips turns them: each side's half round.)
            var concrete = new List<(string What, float3 P)>();
            foreach (var (name, shape) in ModelFile.ReadParts(ContentPath.Get("Meshes/Track/concrete_tie.glb")))
                foreach (var p in shape.Positions)
                    if (name.StartsWith("tie"))
                        concrete.Add((name, p));
                    else
                        concrete.AddRange(new[] { -1f, 1f }.Select(turn => (name, new float3((p.X + RailCentre) * turn, p.Y, p.Z * turn))));
            foreach (var cast in new[] { false, true })
            foreach (var (what, radius, cant) in new[] { ("straight", 0.0, 0.0), ("R 150", 150.0, 0.0), ("R -150", -150.0, 0.0), ("R 600, 2 in of cant", 600.0, 2.0), ("R -600, 4 in of cant", -600.0, 4.0) })
                foreach (var mat in new[] { OilMat.Between, OilMat.Full })
                    Laid(run, folder, cast ? $"concrete, {what}" : what, radius, cant, mat, cast ? concrete : under, cast);
            Stops(run, folder);
            Shaders(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static int _routes;

    /// An empty route of its own.
    private static TrackNetwork New(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        return new TrackNetwork(folder, Regions.Load(folder));
    }

    private static bool IsMat(TrackVertex v) => (int)(v.Material.X + 0.5f) % 32 == 16;

    /// Two segments end to end, both with a mat.
    private static List<TrackSegment> Lay(TrackNetwork network, double radius)
    {
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        (double, double) At(double s) => radius == 0.0 ? (x + s * 0.96, z + s * 0.28) : (x + radius * Math.Sin(s / radius), z + radius * (1.0 - Math.Cos(s / radius)));
        TrackPart Part(double a, double b) => radius == 0.0 ? TrackPart.Straight(At(a), At(b)) : TrackPart.Through(At(a), At((a + b) / 2.0), At(b));
        network.Begin();
        var laid = network.LayChain((_, _) => 100.0, [Part(0.0, 21.3), Part(21.3, 40.0)], null, null, "Yard");
        network.End();
        return laid;
    }

    private static void Laid(Run run, string folder, string what, double radius, double cant, OilMat mat, List<(string What, float3 P)> under, bool cast)
    {
        var network = New(folder = Path.Combine(folder, $"{++_routes}"));
        var laid = Lay(network, radius);
        var tilt = cant * Math.Sign(radius);
        var pieces = laid.ConvertAll(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Cant: cant == 0.0 ? null : [(0.0, tilt), (1.0, tilt)], Look: new TrackMaterials(Mat: mat), Concrete: cast));
        var built = TrackMesh.Build(Home, pieces, [], [], 0.5f);
        var wrong = new List<string>();
        var (poke, clear, flange, faces) = (0, float.MaxValue, float.MinValue, new List<(float3 A, float3 B, float3 C)>());
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var (a, b, c) = (built.Vertices[built.Indices[i]], built.Vertices[built.Indices[i + 1]], built.Vertices[built.Indices[i + 2]]);
            if (IsMat(a) && a.Normal.Y > 0.3f)
                faces.Add((a.Position, b.Position, c.Position));
        }

        var plain = built.Ties.Sorted.ToList();
        var bolts = built.Joints.Sorted.Where(j => j.Shape is -6f or -7f).ToList();
        // (On concrete ties one more than there are gaps between a segment's: its start's, the last the next's to lay.)
        if (bolts.Count(b => b.Shape == -6f) != plain.Count || bolts.Count(b => b.Shape == -7f) != (mat == OilMat.Full ? plain.Count : 0))
            wrong.Add($"{bolts.Count} sets of bolts on {plain.Count} ties");
        static float Apart(float4 a, float4 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
        var on = cast ? built.Joints.Sorted.Where(j => j.Shape == (mat == OilMat.Full ? -9f : -8f)).ToList() : plain;
        if (on.Count != plain.Count || bolts.Any(b => on.Min(t => Apart(t.TopSeed, b.TopSeed)) > 0.002f))
            wrong.Add("bolts off what holds them");
        if (cast && on.Any(b => plain.Min(t => Apart(t.TopSeed, b.TopSeed)) is < 0.29f or > 0.32f))
            wrong.Add("boards not midway between ties");
        var tris = faces.Count / Math.Max(plain.Count, 1);
        var worst = "";
        // (The bolts' ends too: the cloth a millimetre or so either side of under each washer.)
        foreach (var tie in plain.Where((_, k) => k % 9 == 4).Concat(bolts.Where((_, k) => k % 7 == 3)))
        {
            var (top, along) = (new float3(tie.TopSeed.X, tie.TopSeed.Y, tie.TopSeed.Z), new float3(tie.Direction.X, 0f, tie.Direction.Y));
            var (sin, cos) = (tie.Stretch.Y, MathF.Sqrt(1f - tie.Stretch.Y * tie.Stretch.Y));
            var flat = new float3(along.Z, 0f, -along.X);
            var (across, up) = (flat * cos - new float3(0f, sin, 0f), new float3(0f, cos, 0f) + flat * sin);
            static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            float3 Own(float3 p) => new(Dot(p - top, across), Dot(p - top, up), Dot(p - top, along));
            var near = faces.Select(f => (A: Own(f.A), B: Own(f.B), C: Own(f.C))).Where(f => MathF.Abs(f.A.Z) < 0.6f).ToList();
            // (The cloth's height over a place on the tie: none where it isn't.)
            float? Over(float x, float z)
            {
                foreach (var (a, b, c) in near)
                {
                    var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                    if (MathF.Abs(d) < 1e-9f)
                        continue;
                    var (u, v) = (((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d, ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d);
                    if (u >= -2e-3f && v >= -2e-3f && u + v <= 1.002f)
                        return u * a.Y + v * b.Y + (1f - u - v) * c.Y;
                }

                return null;
            }

            if (tie.Shape < 0f)
            {
                foreach (var x in tie.Shape == -6f ? new[] { -0.52f, 0f, 0.52f } : [-1.2f, -1.0f, 1.0f, 1.2f])
                    if (Over(x, 0f) is not { } y || cant == 0.0 && MathF.Abs(y - 0.0095f) > 0.0015f)
                        wrong.Add($"the cloth's {Over(x, 0f) * 1000f:0.0} mm up at the bolt at {x}");
                continue;
            }

            foreach (var (name, p) in under)
                if (Over(p.X, p.Z) is { } y)
                {
                    if (y - p.Y < clear)
                        (clear, worst) = (y - p.Y, $"{name} at {p.X:0.000} {p.Y:0.000} {p.Z:0.000}");
                    if (y < p.Y)
                        poke++;
                }

            // (A worn flange's 1 1/2 in below the rail's top.)
            flange = MathF.Max(flange, near.Max(f => MathF.Max(f.A.Y, MathF.Max(f.B.Y, f.C.Y))));
        }

        if (poke > 0)
            wrong.Add($"{poke} corners through it, {worst}");
        if (flange > 0.016f + 0.1857f - 0.0381f - 0.02f)
            wrong.Add($"{flange:0.000} up, in the flanges' way");
        // (Both segments' cloth meets: every corner of one's end is one of the other's.)
        var joint = laid[0].Part.At(1.0);
        var (jx, jz) = ((float)(joint.X - Home.I * Tiles.Size), (float)(joint.Z + Home.J * Tiles.Size));
        var ends = built.Vertices.Where(v => IsMat(v) && v.Normal.Y > 0.3f && MathF.Abs((v.Position.X - jx) * (float)laid[0].Part.DirectionAt(1.0).X + (v.Position.Z - jz) * (float)laid[0].Part.DirectionAt(1.0).Z) < 0.002f).ToList();
        var alone = ends.Count(v => ends.Count(w => MathF.Abs(w.Position.X - v.Position.X) + MathF.Abs(w.Position.Y - v.Position.Y) + MathF.Abs(w.Position.Z - v.Position.Z) < 0.002f) < 2);
        if (ends.Count < 20 || alone > 0)
            wrong.Add($"{alone} of {ends.Count} corners don't meet where the segments do");
        if (built.Vertices.Any(v => !float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Normal.X + v.Normal.Y + v.Normal.Z)))
            wrong.Add("a corner that's no number");
        run.Check(wrong.Count == 0, $"{what}, {mat}: {tris} triangles a tie, {clear * 1000f:0.0} mm clear at the least ({worst}), {flange * 1000f:0} mm up at the most{(wrong.Count > 0 ? " WRONG: " + string.Join("; ", wrong) : "")}");
    }

    private static void Stops(Run run, string folder)
    {
        var network = New(folder = Path.Combine(folder, $"{++_routes}"));
        var laid = Lay(network, 0.0);
        var look = new TrackMaterials(Mat: OilMat.Full);
        Trackbed.Piece Of(TrackSegment s) => new(s.Part, network.ProfileOf(s), Look: look);
        BuiltTrack Build(Trackbed.Piece p) => TrackMesh.Build(Home, [p], [], [], 0.5f);
        run.Check(!Build(Of(laid[0]) with { RailsOnly = true, Paved = Paving.Concrete }).Vertices.Any(IsMat), "none on paved track");
        run.Check(!Build(Of(laid[0]) with { Look = null }).Vertices.Any(IsMat), "none where none's set");
        var cut = Build(Of(laid[0]) with { Clips = [new(0.4, 0.7, 0f)] });
        var (p, d) = (laid[0].Part.At(0.0), laid[0].Part.DirectionAt(0.0));
        double Along(double x, double z) => ((x + Home.I * Tiles.Size - p.X) * d.X + (z - Home.J * Tiles.Size - p.Z) * d.Z) / laid[0].Part.Length;
        var into = cut.Vertices.Where(IsMat).Count(v => Along(v.Position.X, v.Position.Z) is > 0.401 and < 0.699);
        var last = cut.Ties.Sorted.Select(t => Along(t.TopSeed.X, t.TopSeed.Z)).Where(t => t < 0.5).Max();
        var edge = cut.Vertices.Where(IsMat).Select(v => Along(v.Position.X, v.Position.Z)).Where(t => t < 0.5).Max();
        run.Check(into == 0 && (edge - last) * laid[0].Part.Length is > 0.12 and < 0.16, $"it stops where a turnout's ties start, {(edge - last) * laid[0].Part.Length * 1000.0:0} mm past the last tie's middle");

        network.Begin();
        foreach (var s in laid)
            network.SetRide(s, new SegmentRide(null, null, null, new TrackMaterials(Oil: Grime.Heavy, Mat: OilMat.Between)));
        network.End();
        network.Flush();
        var again = new TrackNetwork(folder, Regions.Load(folder));
        again.Open();
        again.ReadAll();
        run.Check(again.Segments.Values.Any(s => s.Look is { Mat: OilMat.Between, Oil: Grime.Heavy }), $"it's saved with its track and read back ({again.Segments.Count} segments, {string.Join(", ", again.Segments.Values.Select(s => $"{s.Look?.Mat} {s.Look?.Oil}"))})");
    }

    private static void Shaders(Run run)
    {
        var text = File.ReadAllText(ContentPath.Get("Shaders/track.frag"));
        float[] Game(string name) => (float[])typeof(TrackMesh).GetField(name, Any)!.GetValue(null)!;
        var bolts = Game("MatBolts").Concat(Game("MatBoltsOutside")).Where(x => x >= 0f).Order().ToArray();
        var line = text.Split('\n').First(l => l.StartsWith("const float MatBolts[4]"));
        var given = line[(line.LastIndexOf('(') + 1)..line.LastIndexOf(')')].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        run.Check(given.SequenceEqual(bolts) && text.Contains("const int Mat = 16;") && MaterialLibrary.PartUses[16] == "Track.Mat", "track.frag has its bolts and its part where the game does");
        run.Check(MaterialLibrary.Find("TrackMat") is not null && new[] { "1K", "2K", "4K" }.All(s => File.Exists(ContentPath.Get($"Materials/Library/Special/TrackMat/{s}/TrackMat_Normal.png"))), "its felt's there at 1K, 2K and 4K");
    }
}
