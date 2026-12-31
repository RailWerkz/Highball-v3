using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Highball.World;

namespace Highball.Tests;

/// Where track ends, on an empty route of its own: which ends are open, the rails closed there, the bed sloping down past the last tie to
/// where its sides do, every face wound the way it's lit, and the rail's section measured as track.frag has it. Opens nothing.
public static class TrackEnds
{
    public const string Name = "track-ends";

    private static readonly Tile Home = new(500, 216);

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            Drawn(run);
            Uniforms(run);
            Stones(run);
            Ties(run);
            Concrete(run);
            Switched(run);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Drawn(Run run)
    {
        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(Path.Combine(folder, "All"));
        File.WriteAllText(Path.Combine(folder, "Regions.xml"), "<Regions><Region Name=\"All\" Folder=\"All\" /></Regions>");
        File.WriteAllText(Path.Combine(folder, "All", "Region.xml"), "<Region><Outline><Ring>-9e6,-9e6 9e6,-9e6 9e6,9e6 -9e6,9e6 -9e6,-9e6</Ring></Outline></Region>");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        var (x, z) = ((Home.I + 0.5) * Tiles.Size, -(Home.J + 0.5) * Tiles.Size);
        static double Flat(double x, double z) => 100.0;
        network.Begin();
        var first = network.LayChain(Flat, [TrackPart.Straight((x, z), (x + 60.0, z + 25.0))], null, null, "Industry");
        network.End();
        run.Check(network.EndsAt(first[0].From) && network.EndsAt(first[^1].To), "a track on its own ends at both ends");
        network.Begin();
        var second = network.LayChain(Flat, [TrackPart.Straight((x + 60.0, z + 25.0), (x + 120.0, z + 50.0))], first[^1].To, null, "Industry");
        network.End();
        run.Check(!network.EndsAt(first[^1].To) && network.EndsAt(second[^1].To), "joined on to, it doesn't end there, but at the new track's end");

        Trackbed.Piece Of(TrackSegment s, bool ends) => new(s.Part, network.ProfileOf(s), Cant: TrackCant.Along(s),
            Ends: ends ? (network.EndsAt(s.From), network.EndsAt(s.To)) : default);
        var all = first.Concat(second).ToList();
        var built = TrackMesh.Build(Home, [.. all.Select(s => Of(s, true))], [], [], 0f);
        var bare = TrackMesh.Build(Home, [.. all.Select(s => Of(s, false))], [], [], 0f);
        run.Note($"NOTE  {built.Vertices.Length} corners, {built.Vertices.Length - bare.Vertices.Length} of them the two ends");
        run.Check(built.Vertices.All(v => float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Normal.X + v.Normal.Y + v.Normal.Z)), "every corner's a number");

        // (Every face wound as the rest of the track's are: its cross product the same way round to its normals as theirs.)
        var (against, slivers, faces) = (0, 0, 0);
        for (var i = 0; i < built.Indices.Length; i += 3)
        {
            var (a, b, c) = (built.Vertices[built.Indices[i]], built.Vertices[built.Indices[i + 1]], built.Vertices[built.Indices[i + 2]]);
            var (u, v) = (b.Position - a.Position, c.Position - a.Position);
            var face = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            if (MathF.Sqrt(face.X * face.X + face.Y * face.Y + face.Z * face.Z) < 1e-6f)
                slivers++;
            else if (face.X * a.Normal.X + face.Y * a.Normal.Y + face.Z * a.Normal.Z > 0f)
                against++;
            faces++;
        }

        run.Check(against == 0 || against == faces - slivers, $"every face is wound the same way to its normals ({against} of {faces - slivers} one way, {slivers} with no size)");

        // (The rails: no edge with a face on one side only, but along the foot's underside, which is left off.)
        static int Part(TrackVertex v) => (int)(v.Material.X + 0.5f) % 32;
        int Open(BuiltTrack track)
        {
            (int, int, int) At(TrackVertex v) => ((int)MathF.Round(v.Position.X * 5000f), (int)MathF.Round(v.Position.Y * 5000f), (int)MathF.Round(v.Position.Z * 5000f));
            var edges = new Dictionary<((int, int, int), (int, int, int)), int>();
            for (var i = 0; i < track.Indices.Length; i += 3)
            {
                var corners = Enumerable.Range(0, 3).Select(k => track.Vertices[track.Indices[i + k]]).ToArray();
                if (Part(corners[0]) is not (3 or 4))
                    continue;
                for (var k = 0; k < 3; k++)
                {
                    var (p, q) = (At(corners[k]), At(corners[(k + 1) % 3]));
                    if (p == q)
                        continue;
                    var key = p.CompareTo(q) < 0 ? (p, q) : (q, p);
                    edges[key] = edges.GetValueOrDefault(key) + 1;
                }
            }

            var foot = track.Vertices.Where(v => Part(v) is 3 or 4).Min(v => v.Position.Y);
            return edges.Count(e => e.Value == 1 && !(e.Key.Item1.Item2 < (foot + 0.001f) * 5000f && e.Key.Item2.Item2 < (foot + 0.001f) * 5000f));
        }

        var (closed, open) = (Open(built), Open(bare));
        run.Check(open > 0 && closed == 0, $"the rails' ends are closed: {closed} open edges ({open} without them)");

        // (The bed: past the end by about what its sides are past its top's edge, coming down to the same height as they do.)
        var way = ((float)(60.0 / 65.0), (float)(25.0 / 65.0));
        float Along(TrackVertex v) => (float)(v.Position.X - Tiles.Size * 0.5) * way.Item1 + (float)(v.Position.Z + Tiles.Size * 0.5) * way.Item2;
        var length = (float)all.Sum(s => s.Part.Length);
        var bed = built.Vertices.Where(v => Part(v) == 0).ToList();
        var (back, on) = (-bed.Min(Along), bed.Max(Along) - length);
        var (low, lowBare) = (bed.Min(v => v.Position.Y), bare.Vertices.Where(v => Part(v) == 0).Min(v => v.Position.Y));
        run.Check(MathF.Abs(back - on) < 0.02f && on is > 1f and < 3f, $"the bed runs on {on:0.00} m past one end and {back:0.00} m past the other");
        run.Check(MathF.Abs(low - lowBare) < 0.002f, $"and comes down as low as its sides ({(low - lowBare) * 1000f:0} mm between them)");
        var over = bed.Where(v => Along(v) > length + 0.001f || Along(v) < -0.001f).Max(v => v.Position.Y) - bare.Vertices.Where(v => Part(v) == 0).Max(v => v.Position.Y);
        run.Check(over < 0.002f, "nowhere higher than the bed itself");

        // (track.frag's RailTopMiddle: the shine's down the middle of the running surface.)
        var heads = built.Vertices.Where(v => Part(v) == 4).ToList();
        var top = heads.Max(v => v.Position.Y);
        var crown = heads.Where(v => v.Position.Y > top - 1e-3f).ToList();
        var middle = (crown.Min(v => v.Uv.Y) + crown.Max(v => v.Uv.Y)) * 0.5f;
        var shader = File.ReadLines(Path.Combine(Root(), "Content", "Shaders", "track.frag")).First(l => l.StartsWith("const float RailTopMiddle"));
        var given = float.Parse(shader.Split('=')[1].Trim(' ', ';'), System.Globalization.CultureInfo.InvariantCulture);
        run.Check(MathF.Abs(middle - given) < 0.0005f, $"the rail's top's middle is {middle:0.0000} m round it, {given:0.0000} in track.frag");
    }

    /// The shadows' uniforms as big as shadows.glsl has them (as spirv-dis gives them, set by hand here when they change).
    private static void Uniforms(Run run)
    {
        var type = typeof(SunShadows).GetNestedTypes(System.Reflection.BindingFlags.NonPublic).First(t => t.Name == "Uniforms");
        var size = (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(type).Invoke(null, null)!;
        run.Note($"NOTE  SunShadows.Uniforms: {size} bytes");
    }

    /// The loose stones' shapes: every face outward (counter-clockwise seen from outside), and their shader's numbers the game's own.
    private static void Stones(Run run)
    {
        var any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var (vertices, indices) = ((TrackVertex[], uint[]))typeof(TrackMesh).GetMethod("Stones", any)!.Invoke(null, [96])!;
        float Game(string name) => (float)typeof(TrackMesh).GetField(name, any)!.GetValue(null)!;
        var inward = 0;
        for (var i = 0; i < indices.Length; i += 3)
        {
            var (a, n) = (vertices[indices[i]].Position, vertices[indices[i]].Normal);
            if (a.X * n.X + a.Y * n.Y + a.Z * n.Z <= 0f)
                inward++;
        }

        run.Check(vertices.Length == 96 * 60 && inward == 0, $"96 stones, {inward} faces inward");
        var shader = File.ReadAllText(Path.Combine(Root(), "Content", "Shaders", "stones.glsl"));
        float Of(string name) => float.Parse(shader.Split($"const float {name} = ")[1].Split(';')[0], System.Globalization.CultureInfo.InvariantCulture);
        run.Check(MathF.Abs(Of("BedCrib") - Game("Crib")) < 1e-3f && MathF.Abs(Of("BedShoulder") - Game("Shoulder")) < 1e-3f && MathF.Abs(Of("BedTieHalf") - Game("TieLength") * 0.5f) < 1e-3f
            && MathF.Abs(Of("BedTieTop") - Game("BallastUnder") - Game("TieDepth")) < 1e-3f && Math.Abs(Of("BedCant") - TrackCant.RailCentres * 0.5) < 1e-3, "they lie on the bed the track's built with");
    }

    /// The worn wood ties: which each is, the same each time it's built and none for concrete; and each model's shape: closed on its
    /// top's middle, never through its plates' seats, its faces all outward.
    private static void Ties(Run run)
    {
        var piece = TrackPart.Straight((Home.I * Tiles.Size + 100.0, -Home.J * Tiles.Size - 100.0), (Home.I * Tiles.Size + 900.0, -Home.J * Tiles.Size - 400.0));
        var folder = Path.Combine(run.Folder, "route");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var laid = network.LayChain((_, _) => 100.0, [piece], null, null, "Industry");
        network.End();
        TieInstance[] Built() => TrackMesh.Build(Home, [.. laid.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Cant: TrackCant.Along(s)))], [], [], 0f).Ties.Sorted;
        var (ties, again) = (Built(), Built());
        var counts = Enumerable.Range(0, 10).Select(k => ties.Count(t => t.Shape == k)).ToArray();
        run.Check(ties.Length > 1000 && counts[0] == 0 && counts[9] == 0 && counts.Skip(1).Take(8).All(c => c > 0), $"{ties.Length} ties, of each shape {string.Join(" ", counts.Skip(1).Take(8))}");
        run.Check(ties.Zip(again).All(p => p.First.Shape == p.Second.Shape && p.First.TopSeed.W == p.Second.TopSeed.W), "the same ones built again");
        BuiltTrack Railed(bool jointed) => TrackMesh.Build(Home, [.. laid.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Cant: TrackCant.Along(s), Jointed: jointed))], [], [], 0f);
        var (welded, jointed) = (Railed(false).Joints.Sorted.Length, Railed(true).Joints.Sorted.Length);
        var expected = 2.0 * laid.Sum(s => s.Part.Length) / Highball.Sim.TrackIrregularity.RailLength;
        run.Check(welded == 0 && Math.Abs(jointed - expected) <= 2 * laid.Count + 1, $"{jointed} joints on jointed rail ({expected:0} rails' worth), {welded} on welded");
        var anchored = ties.Count(t => t.Anchored > 0.5f);
        run.Check(Math.Abs(anchored * 2 - ties.Length) <= laid.Count + 1, $"every other tie has anchors ({anchored} of {ties.Length})");
        var concrete = MaterialLibrary.Materials.First(m => m.Kind == "Concrete");
        run.Check(MaterialLibrary.Picked(null, "Track.Ties", 0.3f) is { Kind: "Wood" } && MaterialLibrary.Picked(concrete.Name, "Track.Ties", 0.3f)?.Kind == "Concrete", "concrete ones known from wood");

        string Of(string name) => Path.Combine(Root(), "Content", "Meshes", "Track", name);
        var (vertices, indices, ranges) = TrackMesh.Assemblies(Of("tie.glb"), Of("ties.glb"), ModelFile.ReadParts(Of("fastenings.glb")), ModelFile.ReadParts(Of("concrete_tie.glb")));
        var (inward, seats) = (0, 0);
        for (var r = 6; r < ranges.Length; r++)
            for (var i = ranges[r].First; i < ranges[r].First + ranges[r].Count; i += 3)
            {
                var (a, b, c) = (vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]);
                var (u, v) = (b.Position - a.Position, c.Position - a.Position);
                var n = a.Normal + b.Normal + c.Normal;
                if ((u.Y * v.Z - u.Z * v.Y) * n.X + (u.Z * v.X - u.X * v.Z) * n.Y + (u.X * v.Y - u.Y * v.X) * n.Z < -1e-9f)
                    inward++;
                foreach (var p in (ReadOnlySpan<TrackVertex>)[a, b, c])
                    if ((int)(p.Material.X + 0.5f) == 1 && MathF.Abs(MathF.Abs(p.Position.X) - 0.7548f) < 0.17f && p.Position.Y > (r >= 54 ? 0.0112f : 0.0032f))
                        seats++;
            }

        run.Check(ranges.Length == 60 && ranges.All(r => r.Count > 0) && inward == 0, $"their models: {string.Join(" ", ranges.Skip(6).Select(r => r.Count / 3))} triangles, {inward} faces inward");
        run.Check(seats == 0, $"none comes up through its plates ({seats} corners)");
        var reach = File.ReadLines(Path.Combine(Root(), "Content", "Shaders", "track.frag")).First(l => l.StartsWith("const float TieReach"));
        run.Check(float.Parse(reach.Split('=')[1].Trim(' ', ';'), System.Globalization.CultureInfo.InvariantCulture) == TrackMeshes.TieReach, "painted on the ballast from where they stop being drawn");
    }

    private static (TrackNetwork Network, List<TrackSegment> Laid) Row(Run run, string type, params TrackPart[] parts)
    {
        var folder = Path.Combine(run.Folder, "route");
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Begin();
        var laid = network.LayChain((_, _) => 100.0, [.. parts], null, null, type);
        network.End();
        return (network, laid);
    }

    /// Concrete ties: spaced as they're to be, clear of the wood ones laid on from them, all the one shape, their bed dipped between the
    /// rails below their tops and level where it meets the next; the dip and the numbers the shaders have the game's own.
    private static void Concrete(Run run)
    {
        var (x, z) = (Home.I * Tiles.Size + 200.0, -Home.J * Tiles.Size - 300.0);
        var (network, laid) = Row(run, "Industry", TrackPart.Straight((x, z), (x + 77.3, z)), TrackPart.Straight((x + 77.3, z), (x + 141.9, z)), TrackPart.Straight((x + 141.9, z), (x + 200.0, z)));
        var pieces = laid.Select(s => new Trackbed.Piece(s.Part, network.ProfileOf(s), Cant: TrackCant.Along(s), Concrete: s.Part.At(0.5).X is var at && at > x + 77.3 && at < x + 141.9)).ToList();
        var built = TrackMesh.Build(Home, pieces, [], [], 0f);
        var along = built.Ties.Sorted.OrderBy(t => t.TopSeed.X).ToArray();
        var cast = along.Where(t => t.Shape == 9f).ToArray();
        var gaps = cast.Zip(cast.Skip(1)).Select(p => p.Second.TopSeed.X - p.First.TopSeed.X).ToArray();
        run.Check(cast.Length == 106 && gaps.All(g => g is > 0.60f and < 0.62f), $"{cast.Length} concrete ties on 64.6 m, {gaps.Average():0.000} m apart");
        var tight = along.Zip(along.Skip(1)).Where(p => (p.First.Shape == 9f) != (p.Second.Shape == 9f)).Select(p => p.Second.TopSeed.X - p.First.TopSeed.X).ToArray();
        run.Check(tight.Length == 2 && tight.Min() > 0.26f, $"clear of the wood ones either end ({string.Join(", ", tight.Select(t => t.ToString("0.00")))} m between middles)");
        run.Check(cast.All(t => t.Anchored == 0f && t.Looks.X > 0f), "no anchors on them, and concrete's look");

        var top = cast[0].TopSeed.Y;
        float Middle(double from, double to) => built.Vertices.Where(v => (int)(v.Material.X + 0.5f) % 32 == 0 && MathF.Abs(v.Uv.Y) < 0.3f && v.Position.X > from - Home.I * Tiles.Size && v.Position.X < to - Home.I * Tiles.Size)
            .Select(v => v.Position.Y - top).DefaultIfEmpty(float.NaN).Average();
        var (inside, joined) = (Middle(x + 77.5, x + 141.7), Middle(x + 77.25, x + 77.35));
        run.Check(inside is > -0.063f and < -0.055f && MathF.Abs(joined + 0.025f) < 0.001f, $"the bed's {inside * -1000f:0} mm under their seats in its middle, {joined * -1000f:0} mm where it meets the next");
        run.Check(built.Vertices.All(v => float.IsFinite(v.Position.Y + v.Normal.Y)), "every corner's a number");

        var stones = File.ReadAllText(Path.Combine(Root(), "Content", "Shaders", "stones.glsl"));
        var frag = File.ReadAllText(Path.Combine(Root(), "Content", "Shaders", "track.frag"));
        var ties = File.ReadAllText(Path.Combine(Root(), "Content", "Shaders", "ties.glsl"));
        static float In(string shader, string name) => float.Parse(shader.Split($"const float {name} = ")[1].Split(';')[0], System.Globalization.CultureInfo.InvariantCulture);
        run.Check(In(stones, "CastShape") == 9f && In(frag, "CastShape") == 9f && In(ties, "CastShape") == 9f && In(frag, "CastSpacing") == 0.61f && In(frag, "CastBed") == 8f, "the shaders know them by the same numbers");
    }

    /// Rail and ties changed as the editor's Inspector does: the tile's marked to be built again, there and back.
    private static void Switched(Run run)
    {
        var (x, z) = (Home.I * Tiles.Size + 200.0, -Home.J * Tiles.Size - 700.0);
        var (network, laid) = Row(run, "Yard", TrackPart.Straight((x, z), (x + 90.0, z)));
        bool Rebuilt(SegmentRide ride)
        {
            network.Begin();
            network.SetRide(laid[0], ride);
            return network.End()?.GroundTiles().Contains(laid[0].Tile) == true;
        }

        static bool IsCast(TrackSegment s) => (bool)typeof(TrackMesh).GetMethod("Cast", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [s.TiesAre, s.Look])!;
        run.Check(laid[0].RailIs == RailKind.Jointed, "yard track's jointed to start with");
        run.Check(Rebuilt(new SegmentRide(null, RailKind.Welded, null, null)) && laid[0].RailIs == RailKind.Welded, "made welded, its tile's built again");
        run.Check(Rebuilt(new SegmentRide(null, RailKind.Jointed, null, null)) && laid[0].RailIs == RailKind.Jointed, "made jointed, built again");
        run.Check(Rebuilt(new SegmentRide(null, RailKind.Jointed, TieKind.Concrete, null)) && IsCast(laid[0]), "given concrete ties, built again with them");
        run.Check(Rebuilt(new SegmentRide(null, RailKind.Jointed, TieKind.Wood, null)) && !IsCast(laid[0]), "and wood ones again");
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Content", "Shaders", "track.frag")))
            at = at.Parent;
        return at?.FullName ?? Directory.GetCurrentDirectory();
    }
}
