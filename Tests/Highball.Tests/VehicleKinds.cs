using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// The vehicles and props with options (ModelKinds), with no window: every old model's name, placed, against the old model itself (each
/// corner of it, where it goes, which way it faces and where on which texture, within a millimetre); every choice of every option made;
/// every painted texture there; no part shown to place by itself; the traffic's own still what they were; and one saved and read back.
public static class VehicleKinds
{
    public const string Name = "vehicle-kinds";

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            using var buildings = new BuildingMeshes();
            // (Those whose old models are still there to compare with.)
            var old = ModelKinds.OldNames.Where(o => PlacedFiles.Find(o.Name) is not null).ToList();
            var same = 0;
            Parallel.ForEach(old, was =>
            {
                var placed = new RouteObject { Kind = ObjectKind.Structure, Model = was.Name, Heading = 37.0 };
                var now = ModelKinds.Now(placed);
                var w = TrackNetwork.WayOf(37.0);
                // (How far along its own length it's moved, and that it's moved no way across.)
                var (along, across) = (now.X * w.X + now.Z * w.Z, now.X * w.Z - now.Z * w.X);
                var problem = PlacedFiles.Find(was.Name) is not { } file ? "there's no old model"
                    : buildings.LooksOf(now.Whole) is not { Count: > 0 } looks ? "nothing's drawn"
                    : Math.Abs(across) > 1e-6 ? "moved sideways" : Unlike(ModelFile.ReadLooks(file), looks, along, now.Model == "rw_prop_rolloff_truck" ? Slid : [(0f, 0f)]);
                if (problem is null)
                    Interlocked.Increment(ref same);
                else
                    lock (run)
                        run.Fail($"{was.Name} as {now.Whole}: {problem}");
            });
            run.Check(same == old.Count, $"{same} of {old.Count} old names look as they did");

            var made = 0;
            foreach (var (id, options) in Ways().Distinct())
            {
                made++;
                var whole = ModelKinds.Of($"{id} {options}".Trim())!;
                if (whole.Parts.Any(p => PlacedFiles.Find(p.Model) is null) || buildings.LooksOf($"{id} {options}".Trim()) is not { Count: > 0 } looks)
                    run.Fail($"{id} {options}: a part's missing ({string.Join(", ", whole.Parts.Select(p => p.Model))})");
                else
                    foreach (var texture in looks.Select(l => l.Look.Name).Where(n => n.Contains('|')).Select(n => n.Split('|')[1]).Distinct())
                        if (!File.Exists(Path.Combine(PlacedFiles.Textures, texture)))
                            run.Fail($"{id} {options}: no texture {texture}");
            }

            run.Check(made > 0, $"{made} ways to have them, all there");
            var parts = new[] { PlacedGroup.Vehicles, PlacedGroup.Props }.SelectMany(PlacedFiles.NamesIn).Where(n => n.EndsWith("_carrying") || n is "rw_prop_flatbed_road" or "rw_prop_chassis_20_road" or "rw_prop_chassis_53_black_road").ToList();
            run.Check(parts.Count == 0, $"no part listed to place: {string.Join(", ", parts)}");
            foreach (var name in new[] { PlacedGroup.Vehicles, PlacedGroup.Props }.SelectMany(PlacedFiles.NamesIn))
                if (!File.Exists(ContentPath.Get($"{PlacedFiles.Previews}/{ModelKinds.Of(name)?.Parts[0].Model ?? name}.png")))
                    run.Fail($"no picture of {name}");
            run.Note($"to place: {string.Join(", ", new[] { PlacedGroup.Vehicles, PlacedGroup.Props }.SelectMany(PlacedFiles.NamesIn).Where(n => ModelKinds.Find(n) is not null || PlacedFiles.GroupOf(n) == PlacedGroup.Vehicles))}");
            Traffic(run);
            Mix(run);
            Saved(run);
            Rails(run);
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The hi-rail truck with its rail wheels down, by a straight up a hill and by a curve: on the track's middle, at its rails'
    /// tops, along it whichever way it faced; its rail wheels up, or no track near, left where it was.
    private static void Rails(Run run)
    {
        const double X = 500.5 * Tiles.Size, Z = -216.5 * Tiles.Size;
        var network = SteelCenterTrack.Fresh(run, "rails");
        network.Begin();
        network.LayChain((x, _) => 100.0 + (x - X) * 0.01, [TrackPart.Straight((X, Z), (X + 200.0, Z))], null, null, "Yard");
        var bend = TrackPart.Through((X, Z + 200.0), (X + 100.0, Z + 210.0), (X + 200.0, Z + 200.0));
        network.LayChain((_, _) => 100.0, [bend], null, null, "Yard");
        network.End();
        RouteObject Truck(double x, double z, double heading, string options = "RailWheels:Down") =>
            new() { Kind = ObjectKind.Structure, Model = "rw_prop_hirail_truck", Options = options, X = x, Y = 100.0, Z = z, Heading = heading };
        foreach (var (faced, heading) in new[] { (70.0, 90.0), (300.0, 270.0) })
        {
            var on = network.OnRails(Truck(X + 100.0, Z + 3.0, faced));
            run.Check(Math.Abs(on.X - X - 100.0) < 0.01 && Math.Abs(on.Z - Z) < 0.001 && Math.Abs(on.Heading - heading) < 0.01 && Math.Abs(on.Y - 101.0 - Crossings.RailTop) < 0.05,
                $"on a straight, facing {faced}: at {on.X - X:0.000}, {on.Z - Z:0.000}, {on.Y:0.000} high, facing {on.Heading:0.0}");
        }

        var round = network.OnRails(Truck(X + 40.0, Z + 204.0, 90.0));
        var (way, along) = (bend.DirectionAt(bend.NearestShare((round.X, round.Z))), TrackNetwork.WayOf(round.Heading));
        run.Check(bend.DistanceTo((round.X, round.Z)) < 0.001 && Math.Abs(way.X * along.X + way.Z * along.Z) > 0.999999 && Math.Abs(round.Y - 100.0 - Crossings.RailTop) < 0.05, $"on a curve: on it, along it, {round.Y:0.000} high");
        foreach (var left in new[] { Truck(X + 100.0, Z + 3.0, 70.0, ""), Truck(X + 100.0, Z + 40.0, 70.0) })
            run.Check(network.OnRails(left) == left, $"\"{left.Options}\", {left.Z - Z:0} m off: left where it was");
    }

    /// Every kind with each choice of each option it has, all together.
    private static IEnumerable<(string Id, string Options)> Ways()
    {
        foreach (var id in new[] { PlacedGroup.Vehicles, PlacedGroup.Props }.SelectMany(ModelKinds.In).Select(k => k.Id))
        {
            var waiting = new Queue<string>([""]);
            var seen = new HashSet<string> { "" };
            while (waiting.TryDequeue(out var options))
            {
                yield return (id, options);
                foreach (var (option, _) in ModelKinds.Of($"{id} {options}".Trim())!.Chosen)
                    foreach (var choice in option.Choices)
                    {
                        var others = options.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(o => !o.StartsWith(option.Name + ":"));
                        var next = string.Join(' ', others.Append($"{option.Name}:{choice.Name}").Order(StringComparer.Ordinal));
                        // (Only options it has as it's now.)
                        var has = ModelKinds.Of($"{id} {next}")!.Chosen.Select(c => c.Option.Name).ToHashSet();
                        next = string.Join(' ', next.Split(' ').Where(o => has.Contains(o.Split(':')[0])));
                        if (seen.Add(next))
                            waiting.Enqueue(next);
                    }
            }
        }
    }

    /// A dumpster's paints are laid on by where it is, a tile to 3 m: up on the old trucks they'd slid by as far as it's moved (0, 1.1049,
    /// -1.4681), and are now as they are on it on the ground.
    private static readonly (float U, float V)[] Slid = [(0f, 0f), (1.4681f / 3f, 0f), (0f, 1.1049f / 3f), (1.4681f / 3f, 1.1049f / 3f)];

    /// What's unlike between an old model and what it is now, that moved so far along; null for nothing.
    private static string? Unlike(IEnumerable<(ModelFile.Shape Shape, ModelFile.Look Look)> old, IEnumerable<(ModelFile.Shape Shape, ModelFile.Look Look)> now, double along, (float U, float V)[] slides)
    {
        var (a, b) = (By(old, 0.0), By(now, along));
        if (!a.Keys.ToHashSet().SetEquals(b.Keys))
            return $"textures {string.Join(", ", a.Keys)}, now {string.Join(", ", b.Keys)}";
        foreach (var (material, was) in a)
        {
            var (is_, area, areaNow) = (b[material], Area(was), Area(b[material]));
            if (was.Count != is_.Count)
                return $"{material}: {was.Count / 3} triangles, now {is_.Count / 3}";
            if (Math.Abs(area - areaNow) > 1e-3 * Math.Max(1.0, area))
                return $"{material}: {area:0.000} m2, now {areaNow:0.000}";
            if (Missing(was, is_, slides) is { } gone)
                return $"{material}: a corner at {gone} gone";
            if (Missing(is_, was, [.. slides.Select(s => (-s.U, -s.V))]) is { } added)
                return $"{material}: a corner at {added} that wasn't there";
        }

        return null;
    }

    private readonly record struct Corner(float X, float Y, float Z, float Nx, float Ny, float Nz, float U, float V);

    private static Dictionary<string, List<Corner>> By(IEnumerable<(ModelFile.Shape Shape, ModelFile.Look Look)> looks, double along) =>
        looks.GroupBy(l => l.Look.Name).ToDictionary(g => g.Key, g => g.SelectMany(l => l.Shape.Indices.Select(i =>
        {
            var (p, n, t) = (l.Shape.Positions[i], l.Shape.Normals[i], l.Shape.Uvs[i]);
            return new Corner(p.X, p.Y, (float)(p.Z + along), n.X, n.Y, n.Z, t.X, t.Y);
        })).ToList());

    private static double Area(List<Corner> corners)
    {
        var sum = 0.0;
        for (var i = 0; i + 2 < corners.Count; i += 3)
        {
            System.Numerics.Vector3 At(int k) => new(corners[i + k].X, corners[i + k].Y, corners[i + k].Z);
            sum += System.Numerics.Vector3.Cross(At(1) - At(0), At(2) - At(0)).Length() * 0.5;
        }

        return sum;
    }

    /// A corner of one with none like it in the other (1 mm, its way within 0.02, its place on the texture within 0.0005).
    private static Corner? Missing(List<Corner> of, List<Corner> within, (float U, float V)[] slides)
    {
        const float Cell = 0.01f, Near = 0.001f;
        static (int, int, int) CellOf(float x, float y, float z) => ((int)MathF.Floor(x / Cell), (int)MathF.Floor(y / Cell), (int)MathF.Floor(z / Cell));
        var cells = within.Distinct().ToLookup(c => CellOf(c.X, c.Y, c.Z));
        foreach (var c in of.Distinct())
        {
            var (lo, hi) = (CellOf(c.X - Near, c.Y - Near, c.Z - Near), CellOf(c.X + Near, c.Y + Near, c.Z + Near));
            var found = false;
            for (var x = lo.Item1; x <= hi.Item1 && !found; x++)
                for (var y = lo.Item2; y <= hi.Item2 && !found; y++)
                    for (var z = lo.Item3; z <= hi.Item3 && !found; z++)
                        found = cells[(x, y, z)].Any(o => Math.Abs(o.X - c.X) < Near && Math.Abs(o.Y - c.Y) < Near && Math.Abs(o.Z - c.Z) < Near
                            && Math.Abs(o.Nx - c.Nx) < 0.02f && Math.Abs(o.Ny - c.Ny) < 0.02f && Math.Abs(o.Nz - c.Nz) < 0.02f
                            && slides.Any(s => Math.Abs(o.U - c.U - s.U) < 0.0005f && Math.Abs(o.V - c.V - s.V) < 0.0005f));
            if (!found)
                return c;
        }

        return null;
    }

    /// Those traffic drives, each with the facts it had.
    private static void Traffic(Run run)
    {
        (string Id, double Mass, double Length, double Width, double Height, double Hitch, double FrontAxle, double TrailerMass, double TrailerHitch, double Axle)[] had =
        [
            ("rw_prop_box_truck_white", 4536, 6.904, 2.44, 3.09, 0, 2.576, 0, 0, 0),
            ("rw_prop_rolloff_truck_green", 12247, 10.081, 2.59, 3.25, 0, 3.838, 0, 0, 0),
            ("rw_prop_rolloff_truck_yellow_empty_black", 14742, 10.081, 2.59, 3.25, 0, 3.838, 0, 0, 0),
            ("rw_prop_rolloff_truck_scrap", 23814, 10.081, 2.59, 3.37, 0, 3.838, 0, 0, 0),
            ("rw_prop_semi", 7711, 7.347, 2.59, 3.95, -2.139, 2.287, 0, 0, 0),
            ("rw_prop_semi_blue+rw_prop_box_trailer_road", 7711, 7.347 / 2 + 2.139 + 7.163 + 16.154 / 2, 2.59, 4.11, -2.139, 2.287, 20412, 7.163, -4.407),
            ("rw_prop_semi_white+rw_prop_flatbed_coils_road", 7711, 7.347 / 2 + 2.139 + 6.401 + 14.630 / 2, 2.59, 3.95, -2.139, 2.287, 25991, 6.401, -5.365),
            ("rw_prop_semi+rw_prop_grain_trailer_road", 7711, 7.347 / 2 + 2.139 + 5.575 + 12.167 / 2, 2.59, 3.95, -2.139, 2.287, 28576, 5.575, -4.839),
            ("rw_prop_semi Color:Blue Trailer:Tanker", 7711, 7.347 / 2 + 2.139 + 5.867 + 13.564 / 2, 2.59, 3.95, -2.139, 2.287, 28576, 5.867, -5.328),
            ("rw_prop_delivery_truck Company:UPS", 7257, 8.444, 2.44, 3.05, 0, 3.133, 0, 0, 0),
            ("rw_prop_mail_van", 1590, 4.458, 1.91, 2.15, 0, 1.384, 0, 0, 0),
            ("rw_prop_muscle_sedan Color:Red", 2075, 5.154, 1.91, 1.46, 0, 1.596, 0, 0, 0),
        ];
        foreach (var h in had)
        {
            var d = RoadVehicleDef.Find(h.Id);
            run.Check(d is { Parts: { } its } && its.Concat(d.Trailer?.Parts ?? []).All(p => PlacedFiles.Find(p.Model) is not null) && new[] { d.Mass - h.Mass, d.Length - h.Length, d.Width - h.Width, d.Height - h.Height, d.Hitch - h.Hitch, d.FrontAxle - h.FrontAxle,
                (d.Trailer?.Mass ?? 0) - h.TrailerMass, (d.Trailer?.Hitch ?? 0) - h.TrailerHitch, (d.Trailer?.Axle ?? 0) - h.Axle }.All(x => Math.Abs(x) < 1e-6), $"traffic's {h.Id}: {d}");
        }
    }

    /// The route's traffic as it was written (a line for each model), and as it is now: each vehicle as often as before.
    private static void Mix(Run run)
    {
        var folder = Path.Combine(Path.GetTempPath(), "HighballVehicleKinds", "mix");
        Directory.CreateDirectory(folder);
        var lines = new List<string> { "Model=\"Sedan\" Share=\"35\"", "Model=\"Suv\" Share=\"30\"", "Model=\"Pickup\" Share=\"20\"", "Model=\"rw_prop_box_truck_yellow\" Share=\"3\"", "Model=\"rw_prop_box_truck_white\" Share=\"3\"" };
        foreach (var color in new[] { "", "_white", "_blue" })
        {
            lines.Add($"Model=\"rw_prop_semi{color}\" Trailer=\"rw_prop_box_trailer_road\" Share=\"2\"");
            lines.Add($"Model=\"rw_prop_semi{color}\" Trailer=\"rw_prop_flatbed_coils_road\" Share=\"1\"");
        }

        foreach (var color in new[] { "", "_green", "_yellow" })
        {
            lines.Add($"Model=\"rw_prop_rolloff_truck{color}\" Share=\"0.5\"");
            lines.AddRange(new[] { "", "_black", "_green", "_yellow" }.Select(d => $"Model=\"rw_prop_rolloff_truck{color}_scrap{d}\" Share=\"0.125\""));
        }

        // (Added since: the delivery truck, a third of its share each company; a semi's grain trailer and tanker, each a third a color; the mail van; the muscle sedan, a
        // quarter of its share each color.)
        lines.AddRange(new[] { "FedEx", "UPS", "Amazon" }.Select(c => string.Create(CultureInfo.InvariantCulture, $"Model=\"rw_prop_delivery_truck\" Company=\"{c}\" Share=\"{4.0 / 3.0:R}\"")));
        lines.Add("Model=\"rw_prop_mail_van\" Share=\"3\"");
        lines.AddRange(new[] { "White", "Black", "Red", "Grey" }.Select(c => $"Model=\"rw_prop_muscle_sedan\" Color=\"{c}\" Share=\"1\""));
        foreach (var color in new[] { "Red", "White", "Blue" })
            lines.AddRange(new[] { "Grain", "Tanker" }.Select(t => string.Create(CultureInfo.InvariantCulture, $"Model=\"rw_prop_semi\" Color=\"{color}\" Trailer=\"{t}\" Share=\"{1.0 / 3.0:R}\"")));

        File.WriteAllText(Path.Combine(folder, "AITraffic.xml"), $"<AITraffic>{string.Concat(lines.Select(l => $"<Vehicle {l}/>"))}</AITraffic>");
        static string Drawn(RoadVehicleDef d) => d.Parts is null ? d.Id.Split('/')[1] : string.Join(" + ", d.Parts.Concat(d.Trailer?.Parts ?? []).Select(p => $"{p.Model} {string.Join(',', p.Paints.Values)}"));
        static Dictionary<string, double> Shares(AiTraffic mix) => mix.Vehicles.GroupBy(v => Drawn(v.Of[0])).ToDictionary(g => g.Key, g => g.Sum(v => v.Share));
        var (was, now) = (AiTraffic.Load(folder), AiTraffic.Load(ContentPath.Get("Route/NorthAmerica")));
        var (a, b) = (Shares(was), Shares(now));
        run.Check(was.Vehicles.Count == lines.Count, $"{was.Vehicles.Count} of {lines.Count} old lines read");
        run.Check(a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var share) && Math.Abs(share - p.Value) < 1e-9), $"{b.Count} ways vehicles come, each as often as before ({a.Count})"
            + string.Concat(a.Where(p => !b.TryGetValue(p.Key, out var s) || Math.Abs(s - p.Value) > 1e-9).Select(p => $"; {p.Key} {p.Value}, now {b.GetValueOrDefault(p.Key)}")));
        run.Check(now.Vehicles.All(v => v.Of.All(d => RoadVehicleDef.Find(d.Id) is not null)), "each found again by its id");
        var random = new Random(1);
        var picks = Enumerable.Range(0, 100000).Select(_ => Drawn(now.Pick(random))).GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count() / 100000.0);
        var whole = a.Values.Sum();
        run.Check(a.All(p => Math.Abs(picks.GetValueOrDefault(p.Key) - p.Value / whole) < 0.006), "100,000 picked: each within 0.6% of its share");
    }

    /// Old names in a tile's file read, saved and read again: the same, and the new text.
    private static void Saved(Run run)
    {
        const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var folder = Path.Combine(Path.GetTempPath(), "HighballVehicleKinds");
        Directory.CreateDirectory(folder);
        var (from, to) = (Path.Combine(folder, "old.xml"), Path.Combine(folder, "new.xml"));
        File.WriteAllText(from, "<Objects>" + string.Concat(ModelKinds.OldNames.Select((o, k) =>
            string.Create(CultureInfo.InvariantCulture, $"<Object Id=\"{k + 1}\" Kind=\"Structure\" Model=\"{o.Name}\" Position=\"{100 + k * 30}.000 10.000 50.000\" Heading=\"90.0\"/>"))) + "</Objects>");
        var read = typeof(TrackNetwork).GetMethod("ReadObjects", Any)!;
        List<RouteObject> Read(string file) => (List<RouteObject>)read.Invoke(null, [new Tile(0, 0), file])!;
        var first = Read(from);
        File.WriteAllText(to, "<Objects>" + string.Concat(first.Select(o => new XElement("Object", new XAttribute("Id", o.Id), new XAttribute("Kind", o.Kind), new XAttribute("Model", o.Model),
            new XAttribute("Options", o.Options), new XAttribute("Position", string.Create(CultureInfo.InvariantCulture, $"{o.X:0.000} {o.Y:0.000} {-o.Z:0.000}")), new XAttribute("Heading", "90.0")).ToString())) + "</Objects>");
        var again = Read(to);
        run.Check(first.Zip(again).All(p => p.First.Whole == p.Second.Whole && Math.Abs(p.First.X - p.Second.X) < 0.001 && Math.Abs(p.First.Z - p.Second.Z) < 0.001), "read back where and as they were: a rig's moved along only once");
        run.Check(first.All(o => ModelKinds.Find(o.Model) is not null), "every old name read as its kind");
    }
}
