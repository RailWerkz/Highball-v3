using System.Text.Json;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The route's track as the dispatch board's drawn from it (read only): its segments, junctions, signals and mileposts, and what the
/// board makes of them, written to Tests/Results/board-data/data.json.
public static class BoardData
{
    public const string Name = "board-data";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var layout = BoardLayout.Build(network);
        var data = new
        {
            segments = network.Segments.Values.Select(s => new { id = s.Id, type = s.TrackType, name = s.Name ?? "", length = s.Part.Length, from = s.From.Id, to = s.To.Id, leg = network.IsLeg(s),
                speed = s.SpeedLimit, rules = s.RuleSet, board = layout.CircuitOf.ContainsKey(s.Id), circuit = network.CircuitOf(s).Key,
                pts = Enumerable.Range(0, 5).Select(k => s.Part.At(k / 4.0)).Select(p => new[] { p.X, p.Z }) }),
            nodes = network.Nodes.Values.Select(n => new { id = n.Id, x = n.X, z = n.Z, joint = n.CircuitJoint, degree = n.Segments.Count }),
            junctions = network.Junctions.Values.Select(j => new { id = j.Id, kind = j.Kind.ToString(), points = j.Points, legs = j.Legs, crossing = j.Crossing, controlled = j.Controlled, name = j.Name ?? "" }),
            signals = network.Signals.Values.Select(g => new { id = g.Id, joint = g.Joint, facing = g.Facing, kind = g.Kind.ToString(), onto = network.FacingSegment(g)?.Id ?? -1 }),
            signs = network.Objects.Values.Where(o => o.Kind == ObjectKind.Sign).Select(o => new { model = o.Model, text = o.Text, x = o.X, z = o.Z }),
            osm = network.Segments.Values.SelectMany(s => new[] { s.From, s.To }).Select(n => Tiles.Under((n.X, n.Z))).Distinct()
                .Select(t => (Tile: t, File: Path.Combine(TileFiles.FolderOf(t), "Track.bin"))).Where(t => File.Exists(t.File))
                .SelectMany(t => TileFiles.ReadWays(t.File).Select(w => new { kind = w.Kind, name = w.Rail?.Name ?? "", track = w.Rail?.TrackRef ?? "",
                    pts = Enumerable.Range(0, w.Points.Length / 2).Select(k => new[] { t.Tile.I * Tiles.Size + w.Points[2 * k], -t.Tile.J * Tiles.Size - w.Points[2 * k + 1] }) })),
            pages = layout.Pages(network).Select(g => new { g.Name, items = g.Items.Select(i => new { kind = i.Kind.ToString(), i.X0, i.Y0, i.X1, i.Y1, i.Segments, i.Junction, i.Route, i.Signal, i.Flip, i.Text }) }),
            lines = layout.Lines.Select(l => new { l.Name, l.Start, l.Length }),
        };
        File.WriteAllText(Path.Combine(run.Folder, "data.json"), JsonSerializer.Serialize(data));
        // (Redrafted: what's moved, typed, thrown away and put on by hand kept; nothing done, the same again.)
        var fresh = layout.Pages(network)[0];
        static string Told(BoardItem i) => $"{i.Kind} {i.X0:0.##} {i.Y0:0.##} {i.X1:0.##} {i.Y1:0.##} {i.Text} {i.Signal} {i.Junction}";
        var again = BoardPages.Redrafted(fresh, fresh);
        run.Check(again.Items.Select(Told).SequenceEqual(fresh.Items.Select(Told)), "A page with nothing done to it drafts again the same");
        var temp = Path.Combine(Path.GetTempPath(), "highball-board-" + Guid.NewGuid().ToString("N"));
        BoardPages.Save(temp, [fresh]);
        var read = BoardPages.Load(temp)[0];
        Directory.Delete(temp, true);
        var items = read.Items.ToList();
        var label = items.FindIndex(i => i.Style == BoardLabelStyle.ControlPoint && i.Kind == BoardItemKind.Label);
        items[label] = items[label] with { Text = "PLYMOUTH", X0 = items[label].X0 + 3f };
        var signal = items.Find(i => i.Kind == BoardItemKind.Signal)!;
        var bar = items.Find(i => i.Kind == BoardItemKind.Track && i.Junction < 0)!;
        items.Remove(signal);
        items.Remove(bar);
        items.Add(new BoardItem { Kind = BoardItemKind.Label, Text = "BY HAND" });
        again = BoardPages.Redrafted(read with { Items = items }, fresh);
        run.Check(again.Items.Exists(i => i.Text == "PLYMOUTH" && Math.Abs(i.X0 - fresh.Items.First(f => f.Key == i.Key).X0 - 3f) < 0.02f), "A label moved and typed is kept, saved and read back");
        run.Check(!again.Items.Exists(i => i.Signal >= 0 && i.Signal == signal.Signal) && !again.Items.Exists(i => i.Segments.SequenceEqual(bar.Segments) && i.Junction < 0), "What's thrown away stays off");
        run.Check(again.Items.Count(i => i.Text == "BY HAND") == 1 && again.Items.Count == fresh.Items.Count - 1, $"What's put on by hand stays on ({again.Items.Count} of {fresh.Items.Count})");
        run.Pass($"{network.Segments.Count} segments, {network.Signals.Count} signals, {network.Junctions.Count} junctions");
        run.Write();
        return 0;
    }
}
