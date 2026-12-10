using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// Segment Audit and Track type Auto, on a copy of the route's track (never the route's own: its track's put in the editor's place for
/// as long as the copy's changed, with no frame drawn); then the audit's window in the editor (never applied), and OpenStreetMap's signals.
public sealed class AuditTest : ITest
{
    public string Name => "audit";
    public TimeSpan Longest => TimeSpan.FromMinutes(8);

    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new EditorScreen());
        yield return Step.Until(() => Game.Instance.Top is EditorScreen, 10, "the editor");
        var editor = (EditorScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld>(editor, "_world");
        yield return Step.For(1.0);
        if (!Peek.Field<bool>(editor, "_world3D"))
            typeof(EditorScreen).GetMethod("SetWorld3D", Any)!.Invoke(editor, [true]);
        yield return Step.Until(() => world.Terrain is not null, 240, "the editor's 3D view");
        OnCopy(run, editor, world);

        Input.Front();
        var mouse = ImGui.GetIO();
        Peek.Set(editor, "_showAudit", true);
        yield return Step.For(4.0);
        run.Shot("audit");
        Peek.Set(editor, "_showAudit", false);

        // --- OpenStreetMap's signals: over the first on a tile with track. ---
        var source = world.Terrain!.Source;
        foreach (var field in (string[])["_tool"])
        {
            var f = typeof(EditorScreen).GetField(field, Any)!;
            f.SetValue(editor, Enum.Parse(f.FieldType, "Signalling"));
        }
        Peek.Set(editor, "_signallingPlace", true);
        var page = typeof(EditorScreen).GetField("_signalPage", Any)!;
        page.SetValue(editor, Enum.Parse(page.FieldType, "Signals"));
        var camera = Peek.Field<Camera>(editor, "_camera");
        var spots = world.Track.TileSegments.Where(t => t.Value.Count > 0)
            .SelectMany(t => TileFiles.ReadSignals(t.Key).Select(s => (X: t.Key.I * Tiles.Size + s.X, Z: -t.Key.J * Tiles.Size - s.Y)))
            .OrderBy(p => world.Track.SegmentsNear((p.X, p.Z), 50.0).Count == 0).ToList();
        run.Check(spots.Count > 0, $"{spots.Count} OpenStreetMap signals on tiles with track");
        var target = source.FromRoute((spots[0].X, spots[0].Z));
        camera.Pitch = -1.0f;
        (camera.X, camera.Y, camera.Z) = (target.X, 700.0, target.Z);
        yield return Step.Until(() => world.Ready, 240, "the route round it to be read in");
        yield return Step.For(5.0);
        var forward = camera.Forward;
        var ground = source.HeightAt(target.X, target.Z);
        (camera.X, camera.Y, camera.Z) = (target.X - forward.X * 120.0, ground - forward.Y * 120.0, target.Z - forward.Z * 120.0);
        Peek.Field<FlyCamera>(editor, "_fly").Stop();
        yield return Step.For(4.0);
        var shown = (System.Collections.ICollection)typeof(EditorScreen).GetMethod("OsmMarkersShown", Any)!.Invoke(editor, [source])!;
        run.Check(shown.Count > 0, $"{shown.Count} of them shown from there");
        run.Shot("osm-signals");
        run.Pass("Audit");
    }

    private static void OnCopy(Run run, EditorScreen editor, RouteWorld world)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"highball-audit-{Environment.ProcessId}");
        foreach (var file in Directory.EnumerateFiles(TileFiles.RouteFolder, "*.xml", SearchOption.AllDirectories))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(TileFiles.RouteFolder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, true);
        }

        TrackNetwork Read()
        {
            var network = new TrackNetwork(folder, world.Regions);
            network.Open();
            network.ReadAll();
            return network;
        }

        static Dictionary<int, (string, double?, string?, string?)> Facts(TrackNetwork t) =>
            t.Segments.Values.ToDictionary(s => s.Id, s => (s.TrackType, s.SpeedLimit, s.Name, s.RuleSet));
        static string Heads(TrackNetwork t) => string.Join(" ", t.Signals.Values.OrderBy(s => s.Id).Select(s => $"{s.Id}:{string.Join("+", s.Heads)}"));

        var own = world.Track;
        var backing = typeof(RouteWorld).GetField("<Track>k__BackingField", Any)!;
        var track = Read();
        object? Call(string name, params object?[] args) => typeof(EditorScreen).GetMethod(name, Any)!.Invoke(editor, args);
        backing.SetValue(world, track);
        try
        {
            var before = Facts(track);
            var heads = Heads(track);
            var circuits = track.Segments.Values.Select(track.CircuitOf).Distinct().Count(c => !c.Dark);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var fills = ((System.Collections.IEnumerable)Call("FillsFor", track.Segments.Values)!).Cast<object>().ToList();
            run.Note($"      Worked out in {watch.ElapsedMilliseconds} ms");
            T Of<T>(object f, string name) => (T)f.GetType().GetProperty(name)!.GetValue(f)!;
            int Count(Func<object, bool> which) => fills.Count(which);
            run.Note($"      {fills.Count} rows: {Count(f => Of<string?>(f, "Type") is not null)} types, {Count(f => Of<double?>(f, "Speed") is not null)} speeds, {Count(f => Of<string?>(f, "Name") is not null)} names, " +
                     $"{Count(f => Of<bool>(f, "Flag"))} flagged, {Count(f => Of<bool>(f, "Override"))} unlike the map, no speed {Count(f => Of<bool>(f, "NoSpeed"))}, no name {Count(f => Of<bool>(f, "NoName"))}");
            foreach (var g in fills.Where(f => Of<string?>(f, "Type") is not null).GroupBy(f => $"{Of<string?>(f, "Type")}{(Of<bool>(f, "Flag") ? " flagged" : "")}"))
                run.Note($"      to {g.Key}: {g.Count()}");
            foreach (var g in fills.Where(f => Of<double?>(f, "Speed") is not null && !Of<bool>(f, "Override")).GroupBy(f =>
                     $"{Of<string?>(f, "Type") ?? Of<List<TrackSegment>>(f, "Run")[0].TrackType}{(track.IsLeg(Of<List<TrackSegment>>(f, "Run")[0]) ? " switch" : "")} {Of<double?>(f, "Speed")} mph").OrderBy(g => g.Key))
                run.Note($"      {g.Key}: {g.Count()}");
            foreach (var f in fills.Where(f => Of<bool>(f, "Override")))
                run.Note($"      Set {Of<List<TrackSegment>>(f, "Run")[0].SpeedLimit}, map {Of<double?>(f, "Speed")}");

            track.Begin();
            foreach (var f in fills.Where(f => Of<bool>(f, "Ticked")))
                Call("Fill", f);
            var change = track.End()!;
            var after = Facts(track);
            run.Check(before.All(b => after[b.Key] is var a && (b.Value.Item2 is null || b.Value.Item2 == a.SpeedLimitOf()) && (b.Value.Item3 is null || b.Value.Item3 == a.Item3) &&
                                      (b.Value.Item4 is null || b.Value.Item4 == a.Item4)), "Nothing set already was changed");
            run.Check(track.Segments.Count == before.Count, $"{before.Count} segments still; circuits {circuits} now {track.Segments.Values.Select(track.CircuitOf).Distinct().Count(c => !c.Dark)}");
            run.Note($"      Signals whose heads changed: {heads.Split(' ').Except(Heads(track).Split(' ')).Count()} of {track.Signals.Count}: {string.Join("; ", heads.Split(' ').Except(Heads(track).Split(' ')))} now {string.Join("; ", Heads(track).Split(' ').Except(heads.Split(' ')))}");
            run.Note($"      Still no speed: {after.Values.Count(a => a.Item2 is null)}; no name, not yard: {after.Values.Count(a => a.Item3 is null && a.Item1 != "Yard")} segments");
            track.Undo(change);
            run.Check(Facts(track).All(a => a.Value == before[a.Key]) && Heads(track) == heads, "Undo puts it all back, signals too");
            track.Redo(change);
            run.Check(Facts(track).All(a => a.Value == after[a.Key]), "Redo");

            var source = world.Terrain!.Source;
            Func<double, double, double> flat = (_, _) => 200.0;
            // --- Laid with Auto, over a mapped yard track with nothing on it. ---
            var laid = 0;
            foreach (var kind in (byte[])[3, 0])
            {
                (double X, double Z)? a = null, b = null;
                foreach (var tile in track.TileSegments.Keys)
                {
                    foreach (var way in TileFiles.ReadWays(Path.Combine(TileFiles.FolderOf(tile), "Track.bin")).Where(w => w.Kind == kind && w.Rail?.Operator is not null))
                        for (var k = 0; k + 3 < way.Points.Length && a is null; k += 2)
                        {
                            var p = (X: tile.I * Tiles.Size + way.Points[k], Z: -tile.J * Tiles.Size - way.Points[k + 1]);
                            var q = (X: tile.I * Tiles.Size + way.Points[k + 2], Z: -tile.J * Tiles.Size - way.Points[k + 3]);
                            if (Math.Abs(p.X - q.X) + Math.Abs(p.Z - q.Z) > 25.0 && track.SegmentsNear(((p.X + q.X) / 2, (p.Z + q.Z) / 2), 3.0).Count == 0 && Tiles.Under(p) == tile && Tiles.Under(q) == tile)
                                (a, b) = (p, q);
                        }
                    if (a is not null)
                        break;
                }

                if (a is not { } from || b is not { } to)
                    continue;
                var ids = track.Segments.Keys.ToHashSet();
                var part = TrackPart.Straight(from, to);
                track.Begin();
                Call("LayChain", source, new List<TrackPart> { part }, null, null, (string)Call("LayType", (IEnumerable<TrackPart>)[part])!, null, null, null, true, null);
                track.End();
                foreach (var s in track.Segments.Values.Where(s => !ids.Contains(s.Id)))
                {
                    laid++;
                    run.Check(s.TrackType == (kind == 3 ? "Yard" : "Main") && (kind != 3 || s.SpeedLimit is not null), $"Laid over a mapped {(kind == 3 ? "yard" : "main")}: {s.TrackType}, {s.SpeedLimit} mph, {s.Name ?? "no name"}, {s.RuleSet}");
                }
            }

            run.Check(laid > 0, "Track laid with Auto");

            // --- A turnout placed with Auto on a named main. ---
            foreach (var s in track.Segments.Values.Where(s => s.TrackType == "Main" && s.Name is not null && s.Part.IsStraight && s.Part.Length > 120.0).ToList())
            {
                var plan = track.PlanTurnout(s, s.Part.At(0.5), s.Part.DirectionAt(0.5), 15, Hand.Right, Hand.Right, 0.0);
                if (plan is null)
                    continue;
                var ids = track.Segments.Keys.ToHashSet();
                track.Begin();
                Call("PlaceFilled", (Action)(() => track.Place(plan, flat)));
                track.End();
                var leg = track.Segments.Values.First(x => !ids.Contains(x.Id) && track.IsLeg(x));
                run.Check(leg.SpeedLimit == 30.0 && leg.Name == s.Name && leg.TrackType != "Yard", $"A No. 15 placed: its leg {leg.SpeedLimit} mph, {leg.Name}, {leg.TrackType}");
                break;
            }
        }
        finally
        {
            backing.SetValue(world, own);
            Peek.Set(editor, "_selectedRun", null!);
        }

        track.Flush();
        var read = Read();
        var was = Facts(track);
        foreach (var (id, f) in Facts(read))
            if (!was.TryGetValue(id, out var w) || w != f)
                run.Note($"      {id}: {f}, was {(was.TryGetValue(id, out var x) ? x.ToString() : "none")}");
        run.Check(Facts(read).Count == track.Segments.Count && Facts(read).All(a => a.Value == Facts(track)[a.Key]), "Read back as saved");
        Directory.Delete(folder, true);
    }
}

internal static class FactsOf
{
    public static double? SpeedLimitOf(this (string, double?, string?, string?) facts) => facts.Item2;
}
