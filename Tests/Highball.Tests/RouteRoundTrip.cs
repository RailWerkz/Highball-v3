using System.Collections;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// The editor's safety net (Plans/EditorTrack.md, A0). Works on a copy of the route (everything but its Tiles folder, in the temp
/// folder), never the route itself:
///  1. Reads the copy's track (segments, nodes, junctions, signals, objects) and takes down everything about it.
///  2. Saves every tile back as the editor saves them, saves again, and checks the second save changed no byte (saving is stable).
///  3. Reads the saved copy afresh and checks it's the same track as was first read (nothing lost or changed by saving).
///  4. Makes changes through the network's own edit calls (a speed, a name, a rule set, a node moved, a joint), undoes them and checks
///     the files are back byte for byte; redoes and undoes again, same.
/// Run before and after every change to the editor's selection, inspector or tools, so none of them can quietly change route data.
public static class RouteRoundTrip
{
    public const string Name = "route-roundtrip";

    public static int Check()
    {
        var run = new Run(Name);
        var source = Path.GetFullPath(TileFiles.RouteFolder);
        var copy = Path.Combine(Path.GetTempPath(), "HighballRoundTrip");
        try
        {
            if (Directory.Exists(copy))
                Directory.Delete(copy, true);
            CopyRoute(source, copy);
            run.Note($"Route copied to {copy}");

            // 1. Read.
            var first = Open(copy);
            var before = Describe(first);
            run.Note($"Read {first.Segments.Count} segments, {first.Nodes.Count} nodes, {first.Junctions.Count} junctions, {first.Signals.Count} signals, {first.Objects.Count} objects");
            var original = Hashes(copy);

            // 2. Save everything, then again: the second must change nothing.
            SaveAll(first);
            var saved = Hashes(copy);
            var rewritten = Changed(original, saved);
            run.Note($"First save rewrote {rewritten.Count} of {original.Count} files (old formats written the current way; not a fault on its own)");
            foreach (var file in rewritten.Take(20))
                run.Note($"      {Path.GetRelativePath(copy, file)}");
            SaveAll(first);
            var again = Hashes(copy);
            var unstable = Changed(saved, again);
            foreach (var file in unstable.Take(20))
                run.Note($"      unstable: {Path.GetRelativePath(copy, file)}");
            run.Check(unstable.Count == 0, $"Saving twice gives the same files ({unstable.Count} differ)");

            // 3. Read the saved copy afresh: the same track.
            var reread = Open(copy);
            var after = Describe(reread);
            var lost = Differences(before, after, out var lines);
            foreach (var line in lines.Take(40))
                run.Note($"      {line}");
            run.Check(lost == 0, $"Read back after saving, the track is the same ({lost} differences)");

            // 4. Edits undone put the files back.
            EditAndUndo(run, reread, copy, again);
        }
        catch (Exception e)
        {
            run.Fail($"Threw: {e}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(copy))
                    Directory.Delete(copy, true);
            }
            catch (IOException)
            {
            }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static TrackNetwork Open(string folder)
    {
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        return network;
    }

    /// Every file of the route but its terrain tiles.
    private static void CopyRoute(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.StartsWith("Tiles" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// Every tile the network knows, saved as an edit saves them (TrackNetwork.SaveTiles), and waited for.
    private static void SaveAll(TrackNetwork network)
    {
        var tiles = network.Segments.Values.Select(s => s.Tile)
            .Concat(network.Junctions.Values.Select(j => j.Tile))
            .Concat(network.Signals.Values.Select(s => s.Tile))
            .Concat(network.Objects.Values.Select(o => o.Tile))
            .Distinct().ToList();
        typeof(TrackNetwork).GetMethod("SaveTiles", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(network, [tiles]);
        network.Flush();
    }

    private static Dictionary<string, string> Hashes(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), StringComparer.OrdinalIgnoreCase);

    private static List<string> Changed(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(f => !a.TryGetValue(f, out var x) || !b.TryGetValue(f, out var y) || x != y)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    // --- Describing the track: every item's every public value, by kind and id. ---

    private static SortedDictionary<string, string> Describe(TrackNetwork network)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, s) in network.Segments)
            all[$"segment {id}"] = Values(s);
        foreach (var (id, n) in network.Nodes)
            all[$"node {id}"] = Values(n);
        foreach (var (id, j) in network.Junctions)
            all[$"junction {id}"] = Values(j);
        foreach (var (id, s) in network.Signals)
            all[$"signal {id}"] = Values(s);
        foreach (var (id, o) in network.Objects)
            all[$"object {id}"] = Values(o);
        return all;
    }

    /// An item's public fields and properties of plain kinds (numbers rounded to what's saved), and the ids of the items it points to.
    private static string Values(object item)
    {
        var text = new StringBuilder();
        var type = item.GetType();
        var members = type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => (p.Name, Get: (Func<object?>)(() => p.GetValue(item))))
            .Concat(type.GetFields(BindingFlags.Instance | BindingFlags.Public).Select(f => (f.Name, Get: (Func<object?>)(() => f.GetValue(item)))))
            .OrderBy(m => m.Name, StringComparer.Ordinal);
        foreach (var (name, get) in members)
        {
            object? value;
            try
            {
                value = get();
            }
            catch (Exception)
            {
                continue;
            }

            if (Plain(value, out var shown))
                text.Append(name).Append('=').Append(shown).Append(' ');
        }

        return text.ToString();
    }

    private static bool Plain(object? value, out string shown)
    {
        var c = CultureInfo.InvariantCulture;
        shown = "";
        switch (value)
        {
            case null:
                shown = "null";
                return true;
            case string s:
                shown = $"\"{s}\"";
                return true;
            case double d:
                shown = d.ToString("0.000", c);
                return true;
            case float f:
                shown = f.ToString("0.000", c);
                return true;
            case bool or int or long or Enum or Tile:
                shown = Convert.ToString(value, c) ?? "";
                return true;
            case TrackNode n:
                shown = $"node {n.Id}";
                return true;
            case TrackSegment s:
                shown = $"segment {s.Id}";
                return true;
            case ITuple t:
                var parts = new List<string>();
                for (var i = 0; i < t.Length; i++)
                    if (Plain(t[i], out var p))
                        parts.Add(p);
                    else
                        return false;
                shown = $"({string.Join(", ", parts)})";
                return true;
            case IEnumerable e when value is not string:
                var items = new List<string>();
                foreach (var x in e)
                    if (Plain(x, out var p))
                        items.Add(p);
                    else
                        return false;
                shown = $"[{string.Join(", ", items)}]";
                return true;
            default:
                return false;
        }
    }

    private static int Differences(SortedDictionary<string, string> a, SortedDictionary<string, string> b, out List<string> lines)
    {
        lines = [];
        foreach (var key in a.Keys.Union(b.Keys))
        {
            a.TryGetValue(key, out var x);
            b.TryGetValue(key, out var y);
            if (x == y)
                continue;
            lines.Add(x is null ? $"{key}: new" : y is null ? $"{key}: lost" : $"{key}:\n         was {x}\n         now {y}");
        }

        return lines.Count;
    }

    // --- Edits undone. ---

    private static void EditAndUndo(Run run, TrackNetwork network, string folder, Dictionary<string, string> start)
    {
        var start2 = Hashes(folder);
        run.Check(Changed(start, start2).Count == 0, "Reading the route changes no file");

        // (A plain node away from junctions, whose segments are plain track.)
        var segment = network.Segments.Values.OrderBy(s => s.Id).First(s => s.From.Segments.Count == 2 && s.To.Segments.Count == 2);
        var node = segment.To;
        network.Begin();
        network.SetSpeedLimit(segment, (segment.SpeedLimit ?? 40.0) + 5.0);
        network.SetName(segment, (segment.Name ?? "") + " (test)");
        network.SetRuleSet(segment, segment.RuleSet is null ? "Test" : null);
        network.MoveNode(node, node.X + 0.5, node.Y, node.Z + 0.25);
        var change = network.End();
        network.Flush();
        if (!run.Check(change is not null, $"An edit on segment {segment.Id} and node {node.Id} is a change"))
            return;
        run.Check(Changed(start, Hashes(folder)).Count > 0, "The edit was saved");

        network.Undo(change!);
        network.Flush();
        var undone = Changed(start, Hashes(folder));
        foreach (var file in undone.Take(10))
            run.Note($"      differs: {Path.GetRelativePath(folder, file)}");
        run.Check(undone.Count == 0, $"Undone, every file is as it was ({undone.Count} differ)");

        network.Redo(change!);
        network.Flush();
        network.Undo(change!);
        network.Flush();
        var twice = Changed(start, Hashes(folder));
        run.Check(twice.Count == 0, $"Redone and undone again, every file is as it was ({twice.Count} differ)");
    }
}
