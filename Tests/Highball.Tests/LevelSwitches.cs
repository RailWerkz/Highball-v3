using Highball.World;

namespace Highball.Tests;

/// The route's turnouts (read only): the cant on every way out of each, through all its own level track (as TurnoutMesh reaches) none,
/// and past it no steps. The game isn't started.
public static class LevelSwitches
{
    public const string Name = "level-switches";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var (seen, canted, bad) = (0, 0, 0);
        foreach (var junction in network.Junctions.Values.Where(j => j.Kind is JunctionKind.Turnout or JunctionKind.Crossover).OrderBy(j => j.Id))
            foreach (var id in junction.Points)
            {
                if (!network.Nodes.TryGetValue(id, out var points) || points.Segments.Count != 3)
                    continue;
                var leg = points.Segments.FirstOrDefault(s => junction.Legs.Contains(s.Id) && s.Part.Curve);
                if (leg is null)
                    continue;
                var way = TrackNetwork.Leaving(leg, points);
                var straight = points.Segments.Where(s => s != leg).MaxBy(s => TrackNetwork.Leaving(s, points) is var w ? w.X * way.X + w.Z * way.Z : 0.0)!;
                // (How far its long ties go: till the two routes' middles are 2.89 m apart.)
                double Out((double X, double Z) p) => TrackNetwork.Leaving(straight, points) is var w ? Math.Abs((p.X - points.X) * -w.Z + (p.Z - points.Z) * w.X) : 0.0;
                var legWalk = Walk(leg, points, 200.0);
                var parting = legWalk.FindIndex(p => Out(p.At) >= 2.5908 + 0.3);
                if (parting < 0)
                    continue;
                var u = legWalk[parting].Gone;
                var at = legWalk[parting].At;
                var along = TrackNetwork.Leaving(straight, points) is var d ? (at.X - points.X) * d.X + (at.Z - points.Z) * d.Z : 0.0;
                foreach (var (name, first, level) in new[] { ("straight on", straight, along), ("diverging", leg, u) })
                {
                    seen++;
                    var line = Walk(first, points, 300.0);
                    if (line.Any(p => p.Inches != 0.0))
                        canted++;
                    var most = line.Where(p => p.Gone < level - 0.6).Select(p => Math.Abs(p.Inches)).DefaultIfEmpty().Max();
                    var step = line.Zip(line.Skip(1)).Select(p => Math.Abs(p.First.Inches - p.Second.Inches)).DefaultIfEmpty().Max();
                    if (most < 0.02 && step < 0.1)
                        continue;
                    bad++;
                    run.Note($"      Junction {junction.Id} No. {junction.Number} {name}: {most:0.00} in within its {level:0.0} m, steepest {step:0.00} in over 0.5 m; " +
                             string.Join(" ", line.Where((_, k) => k % 20 == 0).Select(p => $"{p.Gone:0}:{p.Inches:0.0}")));
                }
            }

        run.Check(bad == 0, $"{seen} ways out of the route's turnouts, {canted} with cant near: {bad} canted where they're level, or stepped");
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// Along the track from a node, every half metre, as far as given (or where the track divides): how far, where, its cant.
    private static List<(double Gone, (double X, double Z) At, double Inches)> Walk(TrackSegment segment, TrackNode node, double far)
    {
        var found = new List<(double, (double, double), double)>();
        var gone = 0.0;
        while (gone < far)
        {
            var (length, forward) = (segment.Part.Length, segment.From == node);
            for (var d = found.Count == 0 ? 0.0 : 0.5 - (gone - Math.Floor(gone / 0.5) * 0.5); d < length; d += 0.5)
            {
                var t = forward ? d / length : 1.0 - d / length;
                found.Add((gone + d, segment.Part.At(t), TrackCant.At(segment, t) * (forward ? 1.0 : -1.0)));
            }

            gone += length;
            node = TrackNetwork.Other(segment, node);
            if (node.Segments.Count != 2)
                break;
            segment = TrackNetwork.Beyond(node, segment);
        }

        return found;
    }
}
