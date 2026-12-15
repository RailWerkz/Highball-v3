using System.Globalization;
using System.Text;
using Highball.World;

namespace Highball.Tests;

/// The route's track read whole (read only, nothing saved), and what's behind three of the editor's Problems on all of it: cant steps
/// (each with the track either side and how far the nearest junction is), curves sharper than their kind of track, and curves faster
/// than they allow (each with why: no spiral, cant typed, a kind that's never canted, or sharper than 6" carries). Written to
/// Tests/Results/track-warnings/.
public static class TrackWarnings
{
    public const string Name = "track-warnings";

    public static int Check()
    {
        var run = new Run(Name);
        var c = CultureInfo.InvariantCulture;
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        run.Note($"{network.Segments.Count} segments, {network.Junctions.Count} junctions");

        string Kind(TrackSegment s) => s.Part.Spiral ? "spiral" : s.Part.Curve ? string.Create(c, $"curve {TrackGeometry.DegreesOf(s.Part.Radius):0.0}°") : "straight";
        string Of(TrackSegment s) => string.Create(c,
            $"#{s.Id} {Kind(s)} {s.TrackType}{(s.Leg ? " leg" : "")} {s.Part.Length:0}m lim {s.SpeedLimit?.ToString("0", c) ?? "-"} cant {(s.Cant is { } set ? set.ToString("0.0", c) + " set" : TrackCant.Of(s).ToString("0.0", c))}");

        // (How far along the track the nearest junction's points are from a node, within 400 m.)
        double? JunctionNear(TrackNode start)
        {
            var seen = new HashSet<TrackNode> { start };
            var queue = new PriorityQueue<TrackNode, double>();
            queue.Enqueue(start, 0.0);
            while (queue.TryDequeue(out var node, out var d))
            {
                if (node.Segments.Count > 2 || node.Segments.Any(s => s.Leg))
                    return d;
                if (d > 400.0)
                    return null;
                foreach (var s in node.Segments)
                {
                    var other = TrackNetwork.Other(s, node);
                    if (seen.Add(other))
                        queue.Enqueue(other, d + s.Part.Length);
                }
            }

            return null;
        }

        // --- Cant steps. ---
        var steps = new StringBuilder();
        var stepCount = 0;
        var stepKinds = new Dictionary<string, int>();
        foreach (var node in network.Nodes.Values)
        {
            if (node.Segments.Count != 2)
                continue;
            double CantAt(TrackSegment s) => Math.Abs(TrackCant.At(s, s.To == node ? 1.0 : 0.0));
            var (a, b) = (node.Segments[0], node.Segments[1]);
            var (ca, cb) = (CantAt(a), CantAt(b));
            if (Math.Abs(ca - cb) <= 1.0)
                continue;
            stepCount++;
            static string Short(TrackSegment s) => s.Leg ? "leg" : s.Part.Spiral ? "spiral" : s.Part.Curve ? "curve" : "straight";
            var pair = string.Join("-", new[] { Short(a), Short(b) }.Order());
            stepKinds[pair] = stepKinds.GetValueOrDefault(pair) + 1;
            var near = JunctionNear(node);
            steps.AppendLine(string.Create(c, $"node {node.Id} ({node.X:0},{node.Z:0}) {ca:0.0} -> {cb:0.0} junction {(near is { } d ? d.ToString("0", c) + "m" : "none")}"));
            steps.AppendLine($"    {Of(a)}");
            steps.AppendLine($"    {Of(b)}");
        }

        run.Note($"Cant steps: {stepCount}  ({string.Join(", ", stepKinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))})");
        File.WriteAllText(Path.Combine(run.Folder, "cant-steps.txt"), steps.ToString());

        // --- Curves too sharp for their track. ---
        static double? MostDegrees(string type) => type switch { "Main" => 8.0, "Branch" => 12.0, "Siding" or "Controlled Yard" => 14.0, _ => null };
        var sharp = new StringBuilder();
        var sharpCount = 0;
        var sharpTypes = new Dictionary<string, int>();
        foreach (var s in network.Segments.Values)
        {
            if (!s.Part.Curve || s.Leg || MostDegrees(s.TrackType) is not { } most || TrackGeometry.DegreesOf(s.Part.Radius) <= most + 0.05)
                continue;
            sharpCount++;
            var near = new[] { JunctionNear(s.From), JunctionNear(s.To) }.Where(d => d is not null).Select(d => d!.Value).DefaultIfEmpty(-1).Min();
            var key = $"{s.TrackType}{(near is >= 0 and < 100 ? " near a junction" : "")}";
            sharpTypes[key] = sharpTypes.GetValueOrDefault(key) + 1;
            sharp.AppendLine(string.Create(c, $"{Of(s)} name '{s.Name}' junction {(near >= 0 ? near.ToString("0", c) + "m" : "none")} at ({s.Part.At(0.5).X:0},{s.Part.At(0.5).Z:0})"));
        }

        run.Note($"Curves too sharp: {sharpCount}  ({string.Join(", ", sharpTypes.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))})");
        File.WriteAllText(Path.Combine(run.Folder, "too-sharp.txt"), sharp.ToString());

        // --- Curves faster than they allow, by why. ---
        var fast = new StringBuilder();
        var why = new Dictionary<string, int>();
        foreach (var s in network.Segments.Values)
        {
            if (!s.Part.Curve || s.SpeedLimit is not { } limit || TrackCant.BalanceSpeed(s.Part.Radius, TrackCant.Of(s) + TrackCant.Unbalance) is var most || limit <= most + 0.5)
                continue;
            var reason = s.Cant is not null ? "cant typed" : !TrackCant.Canted(s.TrackType) ? $"{s.TrackType}: never canted" : TrackCant.Of(s) <= 0.0 ? "no spiral" : "too sharp even at 6 in";
            why[reason] = why.GetValueOrDefault(reason) + 1;
            fast.AppendLine(string.Create(c, $"{reason}: {Of(s)} carries {most:0} at ({s.Part.At(0.5).X:0},{s.Part.At(0.5).Z:0})"));
        }

        run.Note($"Faster than the curve allows: {why.Values.Sum()}  ({string.Join(", ", why.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))})");
        File.WriteAllText(Path.Combine(run.Folder, "too-fast.txt"), fast.ToString());

        // --- Around each too-sharp curve and each piece shorter than 5 m: the run it's in, piece by piece, and the nodes between. ---
        var around = new StringBuilder();
        string Node(TrackNode n) => string.Create(c, $"node {n.Id} {n.Kind}{(n.CircuitJoint ? " joint" : "")} ({n.X:0.00},{n.Z:0.00}) meets {n.Segments.Count}");
        string Piece(TrackSegment s) => string.Create(c,
            $"{Of(s)} k0 {s.Part.K0 * 1000:0.###} k1 {s.Part.K1 * 1000:0.###} heading in {Math.Atan2(Dir(s, 0.0).Z, Dir(s, 0.0).X) * 180 / Math.PI:0.00} out {Math.Atan2(Dir(s, 1.0).Z, Dir(s, 1.0).X) * 180 / Math.PI:0.00}");
        static (double X, double Z) Dir(TrackSegment s, double t)
        {
            var (a, b) = (s.Part.At(Math.Max(0.0, t - 0.001)), s.Part.At(Math.Min(1.0, t + 0.001)));
            return (b.X - a.X, b.Z - a.Z);
        }

        var shown = new HashSet<TrackSegment>();
        foreach (var s in network.Segments.Values.Where(s => s.Part.Length < 5.0 || (s.Part.Curve && !s.Leg && MostDegrees(s.TrackType) is { } m && TrackGeometry.DegreesOf(s.Part.Radius) > m + 0.05)))
        {
            if (shown.Contains(s))
                continue;
            around.AppendLine($"== around {Of(s)}");
            // (Back three pieces, then on from there.)
            var (entry, walk) = (s.From, s);
            for (var k = 0; k < 3 && entry.Segments.Count == 2; k++)
            {
                walk = entry.Segments[0] == walk ? entry.Segments[1] : entry.Segments[0];
                entry = TrackNetwork.Other(walk, entry);
            }

            for (var k = 0; k < 9 && walk is not null; k++)
            {
                around.AppendLine($"   {Node(entry)}");
                around.AppendLine($"     {(walk == s ? ">" : " ")} {Piece(walk)}");
                shown.Add(walk);
                entry = TrackNetwork.Other(walk, entry);
                walk = entry.Segments.Count == 2 ? (entry.Segments[0] == walk ? entry.Segments[1] : entry.Segments[0]) : null;
            }

            around.AppendLine($"   {Node(entry)}");
        }

        File.WriteAllText(Path.Combine(run.Folder, "around.txt"), around.ToString());

        // (The newest track: what was laid last.)
        File.WriteAllLines(Path.Combine(run.Folder, "newest.txt"), network.Segments.Values.OrderByDescending(s => s.Id).Take(16)
            .Select(s => string.Create(c, $"{Of(s)} carries {TrackCant.BalanceSpeed(s.Part.Curve ? s.Part.Radius : double.PositiveInfinity, TrackCant.Of(s) + TrackCant.Unbalance):0} name '{s.Name}' nodes {s.From.Id} {s.From.Kind} - {s.To.Id} {s.To.Kind} at ({s.Part.At(0.5).X:0},{s.Part.At(0.5).Z:0})")));
        run.Write();
        return 0;
    }
}
