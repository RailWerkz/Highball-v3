using System.Globalization;
using Highball.World;
using RailWerkz.Core.Settings;
using static Highball.World.TrackNetwork;

namespace Highball.Editor;

/// More of the Problems' checks, a tile at a time with the rest (CheckTile):
/// - Track: cant above 6" (set by hand); cant stepping at a node (more than an inch from one segment to the next); a curve sharper
///   than its kind of track is laid to; two junctions' points closer than a turnout's length along the track; two pieces of track over each other
///   where no junction or diamond joins them.
/// - Lineside: a sign or pole nearer the track than 8 ft (its clearance); scenery off the ground (more than a metre above or below
///   it) with no track near (a bridge's).
/// - Bridges: two tracks over a bridge's outline more than half a metre apart in height side by side (its deck can't be level under both).
/// - Circuits and signals: a joint inside a turnout's fouling point; a circuit shorter than a car; a signal with no route on.
public sealed partial class EditorScreen
{
    private static readonly string[] MoreProblemChecks =
    [
        "Cant above 6 in", "Cant steps", "Curve too sharp for its track", "Junctions too close", "Overlapping track",
        "Too close to the track", "Off the ground", "Joint inside fouling point", "Circuit shorter than a car", "Signal with no route",
        "Tracks uneven on a bridge", "Fence across track",
    ];

    /// The sharpest each kind of track is checked against (degrees, arc definition); kinds not here aren't.
    private static double? MostDegreesFor(string trackType) => trackType switch
    {
        "Main" => 8.0,
        "Branch" => 12.0,
        "Siding" or "Controlled Yard" => 14.0,
        _ => null,
    };

    /// Points closer than this are too close (metres); a car's length (metres); how far a sign or pole stands clear (8 ft); how far
    /// off the ground is off it (metres).
    private const double JunctionsApart = 15.0, CarLength = 18.3, Clearance = 8.0 * 0.3048, OffGround = 1.0;

    private void MoreChecks(Tile tile, List<Problem> found)
    {
        var track = _world.Track;
        var c = CultureInfo.InvariantCulture;
        FenceChecks(tile, found);
        if (track.TileSegments.TryGetValue(tile, out var inTile))
        {
            var segments = inTile.ToList();
            var circuits = new HashSet<int>();
            foreach (var segment in segments)
            {
                var middle = segment.Part.At(0.5);
                var one = new List<TrackSegment> { segment };
                if (segment.Part.Curve && segment.Cant is { } cant && cant > TrackCant.MaxCant + 0.01)
                    found.Add(new Problem(Severity.Warning, "Cant above 6 in", string.Create(c, $"Segment {segment.Id} is canted {cant:0.0}\""), middle, SelKind.Run, one));
                if (segment.Part.Curve && !segment.Leg && MostDegreesFor(segment.TrackType) is { } most && TrackGeometry.DegreesOf(segment.Part.Radius) > most + 0.05)
                    found.Add(new Problem(Severity.Warning, "Curve too sharp for its track",
                        string.Create(c, $"Segment {segment.Id} ({segment.TrackType}) is a {TrackGeometry.DegreesOf(segment.Part.Radius):0.0}° curve; {most:0}° at most"), middle, SelKind.Run, one));

                // (Its circuit, once: shorter than a car between joints.)
                var circuit = track.CircuitOf(segment);
                if (circuit.Joints.Count >= 2 && circuits.Add(circuit.Key) && circuit.Length < CarLength)
                    found.Add(new Problem(Severity.Warning, "Circuit shorter than a car",
                        $"The circuit through segment {segment.Id} is {Units.Length(circuit.Length)} long", middle, SelKind.Run, one));
            }

            // (Cant stepping where two segments meet: each node once, from its first segment's tile.)
            foreach (var node in segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct())
            {
                if (node.Segments.Count != 2 || !segments.Contains(node.Segments[0]))
                    continue;
                double CantAt(TrackSegment s) => Math.Abs(TrackCant.At(s, s.To == node ? 1.0 : 0.0));
                var (a, b) = (CantAt(node.Segments[0]), CantAt(node.Segments[1]));
                if (Math.Abs(a - b) > 1.0)
                    found.Add(new Problem(Severity.Warning, "Cant steps", string.Create(c, $"Node {node.Id}: cant steps from {a:0.0}\" to {b:0.0}\""), (node.X, node.Z), SelKind.Node, node));
            }

            // (Two pieces of track over each other: each pair once, where they share no node and no junction's near.)
            for (var i = 0; i < segments.Count; i++)
            {
                var a = segments[i];
                var (amin, amax) = Box(a.Part);
                for (var j = i + 1; j < segments.Count; j++)
                {
                    var b = segments[j];
                    var (bmin, bmax) = Box(b.Part);
                    if (amax.X < bmin.X || bmax.X < amin.X || amax.Z < bmin.Z || bmax.Z < amin.Z)
                        continue;
                    // (Joined, or joined through a few metres of track: a short piece between them.)
                    if (a.From == b.From || a.From == b.To || a.To == b.From || a.To == b.To || JoinedWithin(a, b, LinkedWithin))
                        continue;
                    var steps = Math.Max(1, (int)Math.Ceiling(a.Part.Length / 2.0));
                    for (var k = 0; k <= steps; k++)
                    {
                        var p = a.Part.At(k / (double)steps);
                        if (b.Part.DistanceTo(p) > 1.0)
                            continue;
                        if (track.SegmentsNear(p, 40.0).Any(s => s.Leg) || track.Junctions.Values.Any(jn => Math.Abs(jn.At.X - p.X) < 60.0 && Math.Abs(jn.At.Z - p.Z) < 60.0))
                            break;
                        found.Add(new Problem(Severity.Warning, "Overlapping track", $"Segments {a.Id} and {b.Id} lie over each other with nothing joining them", p,
                            SelKind.Run, new List<TrackSegment> { a }));
                        break;
                    }
                }
            }
        }

        foreach (var deck in _world.Decks.Values.Where(d => Tiles.Under(d.Corners[0]) == tile))
            for (var i = 0; i < deck.Tracks.Length; i++)
                if (deck.Tracks[i].Where(p => deck.Contains((p.X, p.Z))).Select(p => (At: (p.X, p.Z), Apart: Math.Abs(deck.TrackHeight(i, (p.X, p.Z), true) - p.Height)))
                    .DefaultIfEmpty().MaxBy(p => p.Apart) is { Apart: > 0.5 } worst)
                {
                    found.Add(new Problem(Severity.Warning, "Tracks uneven on a bridge", $"The tracks on bridge outline {deck.Id} are {Units.Length(worst.Apart)} apart in height",
                        worst.At, SelKind.None, null));
                    break;
                }

        if (track.TileJunctions.TryGetValue(tile, out var junctions))
            foreach (var junction in junctions.Values)
            {
                // (Only along the track from its points: turnouts side by side on tracks beside each other aren't too close.)
                var near = (List<TrackSegment>?)null;
                foreach (var other in track.Junctions.Values)
                    if (other.Id > junction.Id && Math.Abs(track.WhereIs(other).X - track.WhereIs(junction).X) < JunctionsApart && Math.Abs(track.WhereIs(other).Z - track.WhereIs(junction).Z) < JunctionsApart &&
                        (near ??= TrackWithin(track.WhereIs(junction), JunctionsApart)).Exists(s => s.Part.DistanceTo(track.WhereIs(other)) < 0.5))
                        found.Add(new Problem(Severity.Warning, "Junctions too close", $"Junctions {junction.Name ?? junction.Id.ToString(c)} and {other.Name ?? other.Id.ToString(c)} are under {Units.Length(JunctionsApart)} apart",
                            track.WhereIs(junction), SelKind.Junction, junction));

                // (A joint nearer its points than the fouling point: a train standing there would foul the other track.)
                if (FoulingPoint(junction) is not { } fouling)
                    continue;
                foreach (var node in track.SegmentsNear(track.WhereIs(junction), fouling).SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct())
                {
                    if (!node.CircuitJoint)
                        continue;
                    var d = Math.Sqrt((node.X - track.WhereIs(junction).X) * (node.X - track.WhereIs(junction).X) + (node.Z - track.WhereIs(junction).Z) * (node.Z - track.WhereIs(junction).Z));
                    if (d > 1.0 && d < fouling - 1.0)
                        found.Add(new Problem(Severity.Warning, "Joint inside fouling point",
                            $"Joint {node.Id} is {Units.Length(d)} from junction {junction.Name ?? junction.Id.ToString(c)}'s points; it fouls at {Units.Length(fouling)}", (node.X, node.Z), SelKind.Node, node));
                }
            }

        if (track.TileSignals.TryGetValue(tile, out var signals))
            foreach (var signal in signals.Values)
                if (track.Nodes.TryGetValue(signal.Joint, out var joint) && joint.CircuitJoint && track.RoutesOf(signal).Count == 0)
                    found.Add(new Problem(Severity.Warning, "Signal with no route", $"Signal {signal.Id} has no route on: it always shows stop", (joint.X, joint.Z), SelKind.Signal, signal));

        if (track.TileObjects.TryGetValue(tile, out var objects))
            foreach (var o in objects.Values)
            {
                if (o.Kind is ObjectKind.Sign or ObjectKind.Pole && track.SegmentsNear((o.X, o.Z), Clearance).MinBy(s => s.Part.DistanceTo((o.X, o.Z))) is { } near &&
                    near.Part.DistanceTo((o.X, o.Z)) < Clearance)
                    found.Add(new Problem(Severity.Warning, "Too close to the track", $"{o.Kind} {o.Id} stands {Units.Length(near.Part.DistanceTo((o.X, o.Z)))} from the track",
                        (o.X, o.Z), SelKind.Object, o));
                if (o.Kind is ObjectKind.Bridge or ObjectKind.Tunnel or ObjectKind.Crossing or ObjectKind.SignalBridge || _world.Terrain is not { } terrain)
                    continue;
                var (wx, wz) = terrain.Source.FromRoute((o.X, o.Z));
                var ground = terrain.Source.GroundAt(wx, wz);
                if (Math.Abs(o.Y - ground) > OffGround && track.SegmentsNear((o.X, o.Z), 15.0).Count == 0)
                    found.Add(new Problem(Severity.Warning, "Off the ground", $"{o.Kind} {o.Id} is {Units.Height(Math.Abs(o.Y - ground))} {(o.Y > ground ? "above" : "below")} the ground",
                        (o.X, o.Z), SelKind.Object, o));
            }
    }

    /// The track reached from a place on it (a junction's points) walking along it every way, no further than so far (metres): the
    /// segments through the place, and those joined on from them, while what's walked from the place to a segment's start is within it.
    private List<TrackSegment> TrackWithin((double X, double Z) at, double most)
    {
        var reached = new List<TrackSegment>();
        var walks = new Queue<(TrackNode Node, double Walked)>();
        foreach (var segment in _world.Track.SegmentsNear(at, 1.0))
        {
            if (segment.Part.DistanceTo(at) > 0.5 || reached.Contains(segment))
                continue;
            reached.Add(segment);
            var t = segment.Part.NearestShare(at);
            walks.Enqueue((segment.From, t * segment.Part.Length));
            walks.Enqueue((segment.To, (1.0 - t) * segment.Part.Length));
        }

        while (walks.Count > 0)
        {
            var (node, walked) = walks.Dequeue();
            if (walked >= most)
                continue;
            foreach (var next in node.Segments)
                if (!reached.Contains(next))
                {
                    reached.Add(next);
                    walks.Enqueue((Other(next, node), walked + next.Part.Length));
                }
        }

        return reached;
    }

    /// How much track between two pieces still has them joined, not over each other (metres).
    private const double LinkedWithin = 5.0;

    /// Whether one piece of track's reached from another walking along the track from its ends no further than so far (metres).
    private static bool JoinedWithin(TrackSegment a, TrackSegment b, double most)
    {
        var walks = new Queue<(TrackNode Node, TrackSegment From, double Walked)>();
        walks.Enqueue((a.From, a, 0.0));
        walks.Enqueue((a.To, a, 0.0));
        var seen = new HashSet<TrackSegment> { a };
        while (walks.Count > 0)
        {
            var (node, from, walked) = walks.Dequeue();
            foreach (var next in node.Segments)
            {
                if (next == b)
                    return true;
                if (next == from || !seen.Add(next) || walked + next.Part.Length > most)
                    continue;
                walks.Enqueue((Other(next, node), next, walked + next.Part.Length));
            }
        }

        return false;
    }

    private static ((double X, double Z) Min, (double X, double Z) Max) Box(TrackPart part)
    {
        var (minX, minZ, maxX, maxZ) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var k = 0; k <= 8; k++)
        {
            var p = part.At(k / 8.0);
            (minX, minZ, maxX, maxZ) = (Math.Min(minX, p.X), Math.Min(minZ, p.Z), Math.Max(maxX, p.X), Math.Max(maxZ, p.Z));
        }

        return ((minX - 1.0, minZ - 1.0), (maxX + 1.0, maxZ + 1.0));
    }
}
