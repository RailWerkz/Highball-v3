using System.Globalization;
using System.Text;
using System.Xml.Linq;
using static Highball.World.JunctionGeometry;

namespace Highball.World;

/// The route's junctions (TrackJunction), kept with its track: streamed, saved and undone with it, a tile's junctions in their own
/// file. Placing one (Place, from a plan worked out on the track: PlanTurnout, PlanWye, PlanCrossover, PlanDiamond) splits the
/// straights its points go on and lays its legs; taking one away (TakeAway) takes its legs up and makes the straights at its points
/// one again. A junction goes, as part of the change, when a change leaves it not whole (Whole).
public sealed partial class TrackNetwork
{
    private readonly Dictionary<int, TrackJunction> _junctions = [];
    private readonly Dictionary<Tile, Dictionary<int, TrackJunction>> _tileJunctions = [];

    /// The junction each node is the points of; the junctions made of each segment (their legs, or crossing there).
    private readonly Dictionary<int, TrackJunction> _atPoints = [];
    private readonly Dictionary<int, List<TrackJunction>> _dependents = [];

    /// The shortest a straight's left either side of points split into it, metres; the widest two tracks can be apart for a crossover.
    private const double MinPiece = 1.0, MaxSpacing = 15.0;

    public IReadOnlyDictionary<int, TrackJunction> Junctions => _junctions;

    /// The junctions filed in each tile taken in.
    public IReadOnlyDictionary<Tile, Dictionary<int, TrackJunction>> TileJunctions => _tileJunctions;

    public TrackJunction? JunctionAt(TrackNode node) => _atPoints.GetValueOrDefault(node.Id);

    /// The junction that laid a segment, if one did (it isn't to be bent, split or crossed).
    public TrackJunction? JunctionOfLeg(TrackSegment segment) =>
        _dependents.TryGetValue(segment.Id, out var list) ? list.Find(j => j.Legs.Contains(segment.Id)) : null;

    public bool IsLeg(TrackSegment segment) => JunctionOfLeg(segment) is not null;

    /// Where a junction is: its first points' node (a turnout's files keep no place of their own, and its points can be moved), else
    /// where it's saved as (a diamond's crossing).
    public (double X, double Z) WhereIs(TrackJunction junction) =>
        junction.Points.Length > 0 && _nodes.TryGetValue(junction.Points[0], out var points) ? (points.X, points.Z) : junction.At;

    /// Whether a diamond crosses a segment (it's in a junction's Crossing).
    public bool IsCrossed(TrackSegment segment) =>
        _dependents.TryGetValue(segment.Id, out var list) && list.Exists(j => j.Crossing.Contains(segment.Id));

    /// Whether two segments already have a diamond where they cross.
    public bool Crossed(TrackSegment a, TrackSegment b) =>
        _dependents.TryGetValue(a.Id, out var list) && list.Exists(j => j.Crossing.Contains(a.Id) && j.Crossing.Contains(b.Id));

    /// Whether everything a junction's made of is in: its points (each with three segments), its legs and what it crosses.
    public bool Whole(TrackJunction junction) =>
        junction.Points.All(p => _nodes.TryGetValue(p, out var node) && node.Segments.Count == 3) &&
        junction.Legs.Concat(junction.Crossing).All(_segments.ContainsKey);

    /// Whether a junction can be laid again (another number or hand, slid along): it's whole, not a diamond, and every end of its legs
    /// that isn't points is still free. Never a building's own.
    public bool Relayable(TrackJunction junction) =>
        junction.Kind != JunctionKind.Diamond && Whole(junction) && !IsBuildings(junction) &&
        junction.Legs.Select(id => _segments[id]).SelectMany(s => (TrackNode[])[s.From, s.To])
            .All(n => n.Made || junction.Points.Contains(n.Id) || IsFreeEnd(n) || n.Segments.TrueForAll(s => junction.Legs.Contains(s.Id)));

    // --- Keeping them. ---

    private void AttachJunction(TrackJunction junction)
    {
        Bump();
        Changed.Touch(junction.Tile);
        _junctions[junction.Id] = junction;
        if (!_tileJunctions.TryGetValue(junction.Tile, out var inTile))
            _tileJunctions[junction.Tile] = inTile = [];
        inTile[junction.Id] = junction;
        foreach (var p in junction.Points)
            _atPoints[p] = junction;
        foreach (var s in junction.Legs.Concat(junction.Crossing))
        {
            if (!_dependents.TryGetValue(s, out var list))
                _dependents[s] = list = [];
            list.Add(junction);
        }

        MarkLegs(junction);
        TouchPoints(junction);
    }

    /// The tiles of the track at its points marked changed too: its low stand's lever's tie is laid in place of one of theirs.
    private void TouchPoints(TrackJunction junction)
    {
        foreach (var p in junction.Points)
            if (_nodes.TryGetValue(p, out var node))
                foreach (var segment in node.Segments)
                    if (segment.Tile != junction.Tile)
                        Changed.Touch(segment.Tile);
    }

    /// Its legs' marks (TrackSegment.Leg) set as they now are.
    private void MarkLegs(TrackJunction junction)
    {
        foreach (var id in junction.Legs)
            if (_segments.TryGetValue(id, out var leg))
                leg.Leg = IsLeg(leg);
    }

    private void DetachJunction(TrackJunction junction)
    {
        Bump();
        Changed.Touch(junction.Tile);
        if (_junctions.TryGetValue(junction.Id, out var known) && ReferenceEquals(known, junction))
            _junctions.Remove(junction.Id);
        if (_tileJunctions.TryGetValue(junction.Tile, out var inTile) && inTile.TryGetValue(junction.Id, out var there) && ReferenceEquals(there, junction))
            inTile.Remove(junction.Id);
        foreach (var p in junction.Points)
            if (_atPoints.TryGetValue(p, out var at) && ReferenceEquals(at, junction))
                _atPoints.Remove(p);
        foreach (var s in junction.Legs.Concat(junction.Crossing))
            if (_dependents.TryGetValue(s, out var list))
            {
                list.RemoveAll(j => ReferenceEquals(j, junction));
                if (list.Count == 0)
                    _dependents.Remove(s);
            }

        MarkLegs(junction);
        TouchPoints(junction);
    }

    public void AddJunction(TrackJunction junction)
    {
        AttachJunction(junction);
        _change?.AddedJunctions.Add(junction);
    }

    public void RemoveJunction(TrackJunction junction)
    {
        DetachJunction(junction);
        if (_change is { } change && change.AddedJunctions.RemoveAll(j => ReferenceEquals(j, junction)) == 0)
            change.RemovedJunctions.Add(junction);
    }

    /// A junction's record changed (what it's set to, its stand), as part of the change being made.
    public void Replace(TrackJunction junction, TrackJunction changed)
    {
        RemoveJunction(junction);
        AddJunction(changed);
    }

    /// Before a change is saved: every junction it touched (at a node whose segments changed, or made of a segment taken away) that it
    /// left not whole taken away too.
    private void CheckJunctions(TrackChange change)
    {
        var touched = new List<TrackJunction>();
        void At(TrackNode node)
        {
            if (_atPoints.TryGetValue(node.Id, out var junction))
                touched.Add(junction);
        }

        foreach (var segment in change.Added.Concat(change.Removed))
        {
            At(segment.From);
            At(segment.To);
        }

        foreach (var node in change.RemovedNodes)
            At(node);
        foreach (var segment in change.Removed)
            if (_dependents.TryGetValue(segment.Id, out var list))
                touched.AddRange(list);
        foreach (var junction in touched.Distinct().ToList())
            if (_junctions.TryGetValue(junction.Id, out var known) && ReferenceEquals(known, junction) && !Whole(junction))
                RemoveJunction(junction);
    }

    // --- Their files. ---

    /// A tile's junctions file read. Positions to the route's metres (x east, z south).
    private static List<TrackJunction> ReadJunctions(Tile tile, string file)
    {
        var c = CultureInfo.InvariantCulture;
        int[] Ids(XElement e, string name) =>
            ((string?)e.Attribute(name) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, c)).ToArray();
        var junctions = new List<TrackJunction>();
        foreach (var e in XDocument.Load(file).Root!.Elements("Junction"))
        {
            var at = ((string?)e.Attribute("At") ?? "0 0").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            junctions.Add(new TrackJunction
            {
                Id = (int)e.Attribute("Id")!,
                Kind = Enum.Parse<JunctionKind>((string)e.Attribute("Kind")!),
                Tile = tile,
                Points = Ids(e, "Points"),
                Legs = Ids(e, "Legs"),
                Number = (int?)e.Attribute("Number") ?? 0,
                Spacing = (double?)e.Attribute("Spacing") ?? 0.0,
                Hand = Enum.TryParse<Hand>((string?)e.Attribute("Hand"), out var hand) ? hand : Hand.Left,
                Stand = Enum.TryParse<Hand>((string?)e.Attribute("Stand"), out var stand) ? stand : Hand.Left,
                Controlled = (bool?)e.Attribute("Controlled") ?? false,
                HighStand = (bool?)e.Attribute("HighStand") ?? false,
                Name = (string?)e.Attribute("Name") is { Length: > 0 } name ? name : null,
                Set = (int?)e.Attribute("Set") ?? 0,
                Crossing = Ids(e, "Crossing"),
                At = (at[0], -at[1]),
                Angle = (double?)e.Attribute("Angle") ?? 0.0,
            });
        }

        return junctions;
    }

    /// A tile's junctions file written again with the junctions filed in it, in the background (not where it has none and never had).
    private void SaveJunctions(Tile tile)
    {
        var junctions = _tileJunctions.TryGetValue(tile, out var inTile) ? inTile.Values.OrderBy(j => j.Id).ToList() : [];
        if (_unreadable.Contains(tile) || (junctions.Count == 0 && !_junctionFiles.ContainsKey(tile)))
            return;
        var c = CultureInfo.InvariantCulture;
        static string Ids(int[] ids) => string.Join(' ', ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        // (Its text made as it's written, in the background: the junctions are records, never changed in place.)
        var region = RegionOf(tile);
        string Text()
        {
            var text = new StringBuilder();
            text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<Junctions Region=\"{System.Security.SecurityElement.Escape(region)}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"1\">\r\n");
            foreach (var j in junctions)
            {
                text.Append(c, $"  <Junction Id=\"{j.Id}\" Kind=\"{j.Kind}\"");
                if (j.Points.Length > 0)
                    text.Append(c, $" Points=\"{Ids(j.Points)}\" Legs=\"{Ids(j.Legs)}\" Number=\"{j.Number}\"");
                if (j.Kind is JunctionKind.Turnout or JunctionKind.Crossover)
                    text.Append(c, $" Hand=\"{j.Hand}\"");
                if (j.Spacing > 0.0)
                    text.Append(c, $" Spacing=\"{j.Spacing:0.000}\"");
                if (j.Kind != JunctionKind.Diamond)
                    text.Append(c, $" Stand=\"{j.Stand}\"");
                if (j.Controlled)
                    text.Append(" Controlled=\"true\"");
                if (j.HighStand)
                    text.Append(" HighStand=\"true\"");
                if (j.Name is { Length: > 0 } name)
                    text.Append($" Name=\"{System.Security.SecurityElement.Escape(name)}\"");
                if (j.Set != 0)
                    text.Append(c, $" Set=\"{j.Set}\"");
                if (j.Crossing.Length > 0)
                    text.Append(c, $" Crossing=\"{Ids(j.Crossing)}\" At=\"{j.At.X:0.000} {-j.At.Z:0.000}\" Angle=\"{j.Angle:0.00}\"");
                text.Append(" />\r\n");
            }

            text.Append("</Junctions>\r\n");
            return text.ToString();
        }

        var file = FileOf(tile, JunctionFolderName);
        _junctionFiles[tile] = file;
        _loadedTiles.Add(tile);
        _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
        Write(file, Text, tile);
    }

    // --- Working them out. ---

    /// How far a place is from a straight's line.
    public static double OffLine(TrackPart straight, (double X, double Z) at)
    {
        var foot = straight.At(straight.ShareOf(at));
        return Math.Sqrt((at.X - foot.X) * (at.X - foot.X) + (at.Z - foot.Z) * (at.Z - foot.Z));
    }

    /// A straight's way (a unit vector): whichever of its two ways is nearer one given.
    public static (double X, double Z) WayAlong(TrackPart straight, (double X, double Z) way)
    {
        var length = Math.Max(straight.Length, 1e-9);
        var (ux, uz) = ((straight.To.X - straight.From.X) / length, (straight.To.Z - straight.From.Z) / length);
        return ux * way.X + uz * way.Z >= 0 ? (ux, uz) : (-ux, -uz);
    }

    /// Whether a place on a straight leaves enough of it either side to split there.
    private static bool Fits(TrackSegment segment, (double X, double Z) at)
    {
        var (share, length) = (segment.Part.ShareOf(at), segment.Part.Length);
        return share * length >= MinPiece && (1.0 - share) * length >= MinPiece;
    }

    /// A turnout on a straight or a curve: its points where the track's nearest a place, facing a way along it (whichever is nearer the
    /// way given), its reverse route to a hand. Null on a junction's own track, on a spiral, toward the inside of a curve sharper than the
    /// turnout's own (TurnoutOnCurve says why), or too near the track's ends.
    public JunctionPlan? PlanTurnout(TrackSegment segment, (double X, double Z) near, (double X, double Z) way, int number, Hand hand, Hand stand,
        double spacing)
    {
        if (TurnoutOnCurve(segment, number, near, way, hand) is not null || !TakesSwitch(segment))
            return null;
        var at = segment.Part.At(segment.Part.ShareOf(near));
        if (!Fits(segment, at))
            return null;
        var d = WayOn(segment.Part, at, way);
        var leg = TurnoutLegOn(at, d, number, hand, spacing, BendToward(segment.Part, at, d, hand));
        return leg is null ? null : TurnoutOn(segment, at, leg, number, hand, stand, spacing);
    }

    /// Why a turnout can't have its points on a track there, if it can't for its shape: a spiral, or toward the inside of a curve
    /// sharper than the turnout's own.
    public static string? TurnoutOnCurve(TrackSegment segment, int number, (double X, double Z) near, (double X, double Z) way, Hand hand)
    {
        if (segment.Part.Spiral)
            return "a turnout can't go on a spiral";
        var at = segment.Part.At(segment.Part.ShareOf(near));
        var d = WayOn(segment.Part, at, way);
        return BendToward(segment.Part, at, d, hand) is > 0.0 and var bend && 1.0 / bend < RadiusOf(number)
            ? $"the curve's sharper than a No. {number} turnout's own on its inside"
            : null;
    }

    /// A track's way at a place on it (a unit vector): whichever of its two ways is nearer one given.
    public static (double X, double Z) WayOn(TrackPart part, (double X, double Z) at, (double X, double Z) way)
    {
        if (part.IsStraight)
            return WayAlong(part, way);
        var d = part.DirectionAt(part.ShareOf(at));
        return d.X * way.X + d.Z * way.Z >= 0.0 ? d : (-d.X, -d.Z);
    }

    /// A turnout with its points on a straight at a place, its leg given.
    private static JunctionPlan TurnoutOn(TrackSegment segment, (double X, double Z) at, List<TrackPart> leg, int number, Hand hand, Hand stand,
        double spacing = 0.0) =>
        new(JunctionKind.Turnout, number, hand, stand, segment.TrackType, [(segment, at)], null, [(leg, Inner(leg), 0, -1)], null, default, 0.0, spacing);

    /// A turnout at a free end: its reverse route curving off to a hand, and straight on as far as that reaches along, both laid. Null
    /// if it isn't a free end.
    public JunctionPlan? PlanTurnoutAt(TrackNode end, int number, Hand hand, Hand stand, double spacing)
    {
        if (!TakesTrack(end) || _atPoints.ContainsKey(end.Id))
            return null;
        var (at, way) = EndOf(end);
        var leg = TurnoutLeg(at, way, number, hand, spacing);
        var reach = (leg[^1].To.X - at.X) * way.X + (leg[^1].To.Z - at.Z) * way.Z;
        var on = TrackPart.Straight(at, (at.X + way.X * reach, at.Z + way.Z * reach));
        return new JunctionPlan(JunctionKind.Turnout, number, hand, stand, end.Segments[0].TrackType, [], end,
            [(leg, Inner(leg), 0, -1), ([on], new[] { false }, 0, -1)], null, default, 0.0, spacing);
    }

    /// Whether a turnout's at what was a free end (it laid the track straight on too).
    public bool AtEnd(TrackJunction junction) =>
        junction.Kind == JunctionKind.Turnout && junction.Points.Length == 1 && _nodes.TryGetValue(junction.Points[0], out var points) &&
        points.Segments.Count(s => junction.Legs.Contains(s.Id)) > 1;

    /// Each of a junction's points and the way the track divides there (the way its legs leave it).
    public List<(TrackNode Points, (double X, double Z) Way)> FacingOf(TrackJunction junction)
    {
        var facing = new List<(TrackNode, (double X, double Z))>();
        if (!Whole(junction))
            return facing;
        var legs = junction.Legs.ToHashSet();
        foreach (var id in junction.Points)
        {
            var node = _nodes[id];
            var leg = node.Segments.Where(s => legs.Contains(s.Id)).OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).FirstOrDefault();
            if (leg is not null)
                facing.Add((node, Leaving(leg, node)));
        }

        return facing;
    }

    /// A wye at a free end: both routes curving off from it, on out of the track. Null if it isn't a free end.
    public JunctionPlan? PlanWye(TrackNode end, int number, Hand stand)
    {
        if (!TakesTrack(end) || _atPoints.ContainsKey(end.Id))
            return null;
        var (at, way) = EndOf(end);
        return new JunctionPlan(JunctionKind.Wye, number, Hand.Left, stand, end.Segments[0].TrackType, [], end,
            [(WyeLeg(at, way, number, Hand.Left), new[] { true, false }, 0, -1), (WyeLeg(at, way, number, Hand.Right), new[] { true, false }, 0, -1)],
            null, default, 0.0);
    }

    /// A crossover from one track to another side by side with it (two straights, or two curves round one centre), its middle where
    /// the first's nearest a place, going a way along it (whichever is nearer the way given). Null if they aren't side by side (in
    /// line, and close enough), are too close for its number, or it doesn't fit on them. Its stands on the side it turns off to (between its
    /// tracks), or opposite, unless given.
    public JunctionPlan? PlanCrossover(TrackSegment first, TrackSegment second, (double X, double Z) near, (double X, double Z) way, int number, Hand? given,
        bool standOpposite = false)
    {
        if (first == second || first.Part.Spiral || second.Part.Spiral || first.Part.Curve != second.Part.Curve || !TakesSwitch(first) || !TakesSwitch(second))
            return null;
        if (first.Part.Curve)
            return PlanCurvedCrossover(first, second, near, way, number, given, standOpposite);
        var d = WayAlong(first.Part, way);
        var e = WayAlong(second.Part, d);
        if (Math.Abs(d.X * e.Z - d.Z * e.X) > 0.002)
            return null;
        var centre = first.Part.At(first.Part.ShareOf(near));
        var across = second.Part.At(second.Part.ShareOf(centre));
        var (vx, vz) = (across.X - centre.X, across.Z - centre.Z);
        var spacing = Math.Sqrt(vx * vx + vz * vz);
        if (spacing < 1.0 || spacing > MaxSpacing)
            return null;
        var side = (X: vx / spacing, Z: vz / spacing);
        if (Crossover(centre, d, side, spacing, number) is not { } shape)
            return null;
        var half = shape.Along * 0.5;
        (double X, double Z) Step((double X, double Z) p, double k) => (p.X + d.X * k, p.Z + d.Z * k);
        var (p1, p2) = (Step(centre, -half), Step(across, half));
        if (!Fits(first, p1) || !Fits(second, p2))
            return null;
        var left = LeftOf(d);
        var hand = side.X * left.X + side.Z * left.Z >= 0 ? Hand.Left : Hand.Right;
        var stand = given ?? (!standOpposite ? hand : hand == Hand.Left ? Hand.Right : Hand.Left);
        var inner = new[] { true, true, false };
        var one = Crossover(p1, d, side, spacing, number)!.Value.Parts;
        return new JunctionPlan(JunctionKind.Crossover, number, hand, stand, first.TrackType, [(first, p1), (second, p2)], null,
            [(one, inner, 0, 1)], null, default, 0.0);
    }

    /// A crossover between two curves side by side (round one centre): a curved turnout's reverse route brought alongside the second
    /// (TurnoutLegOn: out along its curve, on round with the track, back in along the other turnout's curve), its points half its
    /// length back from the middle, so it ends on the second going round with it.
    private JunctionPlan? PlanCurvedCrossover(TrackSegment first, TrackSegment second, (double X, double Z) near, (double X, double Z) way, int number,
        Hand? given, bool standOpposite)
    {
        var (a, b) = (first.Part, second.Part);
        var share = a.ShareOf(near);
        if (share is <= 0.0 or >= 1.0)
            return null;
        var centre = a.At(share);
        var across = b.At(b.ShareOf(centre));
        var (vx, vz) = (across.X - centre.X, across.Z - centre.Z);
        var spacing = Math.Sqrt(vx * vx + vz * vz);
        var (radius, angle) = (RadiusOf(number), FrogAngle(number));
        if (spacing < Math.Max(1.0, 2.0 * radius * (1.0 - Math.Cos(angle))) || spacing > MaxSpacing)
            return null;
        var d = WayOn(a, centre, way);
        var left = LeftOf(d);
        var hand = vx * left.X + vz * left.Z >= 0 ? Hand.Left : Hand.Right;

        // (Laid from the middle first, to find how far along the first it reaches; then from half that back.)
        List<TrackPart>? Leg((double X, double Z) points, (double X, double Z) w) =>
            TurnoutLegOn(points, w, number, hand, spacing, BendToward(a, points, w, hand));
        if (Leg(centre, d) is not { } trial)
            return null;
        var forward = a.DirectionAt(share) is var t && t.X * d.X + t.Z * d.Z >= 0.0 ? 1.0 : -1.0;
        var reach = (a.ShareOf(trial[^1].To) - share) * forward;
        if (reach <= 0.0)
            return null;
        var p1 = a.At(share - forward * reach * 0.5);
        if (!Fits(first, p1) || Leg(p1, WayOn(a, p1, d)) is not { } one)
            return null;

        // (It ends on the second, going round with it.)
        var end = one[^1].To;
        var p2 = b.At(b.ShareOf(end));
        var (ex, ez) = (end.X - p2.X, end.Z - p2.Z);
        var (u, w) = (one[^1].DirectionAt(1.0), b.DirectionAt(b.ShareOf(end)));
        if (ex * ex + ez * ez > 0.05 * 0.05 || Math.Abs(u.X * w.Z - u.Z * w.X) > 0.002 || !Fits(second, p2))
            return null;
        var stand = given ?? (!standOpposite ? hand : hand == Hand.Left ? Hand.Right : Hand.Left);
        return new JunctionPlan(JunctionKind.Crossover, number, hand, stand, first.TrackType, [(first, p1), (second, p2)], null,
            [(one, Inner(one), 0, 1)], null, default, 0.0);
    }

    /// A connection from one straight to another crossing it (JunctionGeometry.Connection): a turnout on each, its points no further
    /// from where they cross than a place on it is, the curve between as wide as that allows; of every pair of numbers the turnouts
    /// could be, the one that brings both points nearest those places (the larger numbers, of two as near). Each stand opposite the way
    /// its turnout turns off, or on that side. Null if they're too near in line or no pair fits, or its points wouldn't be on straights
    /// that aren't a junction's own, clear of their ends.
    public ConnectionPlan? PlanConnection(TrackSegment first, (double X, double Z) nearFirst, TrackSegment second, (double X, double Z) nearSecond,
        bool standOpposite, bool controlled)
    {
        if (first == second || !first.Part.IsStraight || !second.Part.IsStraight || !TakesSwitch(first) || !TakesSwitch(second))
            return null;
        static (double X, double Z) Unit((double X, double Z) from, (double X, double Z) to)
        {
            var (x, z) = (to.X - from.X, to.Z - from.Z);
            var l = Math.Sqrt(x * x + z * z);
            return l < 1e-9 ? (0.0, 0.0) : (x / l, z / l);
        }

        static double Apart((double X, double Z) u, (double X, double Z) v) => Math.Sqrt((u.X - v.X) * (u.X - v.X) + (u.Z - v.Z) * (u.Z - v.Z));
        var (a, b) = (Unit(first.Part.From, first.Part.To), Unit(second.Part.From, second.Part.To));
        var cross = a.X * b.Z - a.Z * b.X;
        if (Math.Abs(cross) < 0.05)
            return null;
        var (fx, fz) = (second.Part.From.X - first.Part.From.X, second.Part.From.Z - first.Part.From.Z);
        var t = (fx * b.Z - fz * b.X) / cross;
        var meet = (X: first.Part.From.X + a.X * t, Z: first.Part.From.Z + a.Z * t);
        var (p, q) = (first.Part.At(first.Part.ShareOf(nearFirst)), second.Part.At(second.Part.ShareOf(nearSecond)));
        var (towardFirst, towardSecond, reachFirst, reachSecond) = (Unit(p, meet), Unit(q, meet), Apart(p, meet), Apart(q, meet));
        ((double X, double Z) From, TrackPart FirstLeg, TrackPart Middle, (double X, double Z) To, TrackPart SecondLeg, Hand Hand)? best = null;
        var (numberFirst, numberSecond, nearest) = (0, 0, double.MaxValue);
        foreach (var m in Numbers)
            foreach (var n in Numbers)
            {
                if (JunctionGeometry.Connection(meet, towardFirst, reachFirst, m, towardSecond, reachSecond, n) is not { } fitted)
                    continue;
                var off = reachFirst - Apart(fitted.First, meet) + reachSecond - Apart(fitted.Second, meet);
                if (off < nearest - 0.01 || off < nearest + 0.01 && m + n > numberFirst + numberSecond)
                    (best, numberFirst, numberSecond, nearest) = (fitted, m, n, off);
            }

        if (best is not var (from, firstLeg, middle, to, secondLeg, hand))
            return null;

        // (Its points on the straights through where they fall, in line with the ones given.)
        TrackSegment? On((double X, double Z) at, (double X, double Z) way)
        {
            if (SegmentThrough(at) is not { Part.IsStraight: true } s || !TakesSwitch(s) || !Fits(s, at))
                return null;
            var u = Unit(s.Part.From, s.Part.To);
            return Math.Abs(u.X * way.Z - u.Z * way.X) < 0.002 ? s : null;
        }

        if (On(from, a) is not { } atFirst || On(to, b) is not { } atSecond)
            return null;
        var other = hand == Hand.Left ? Hand.Right : Hand.Left;
        Hand Stand(Hand turns) => standOpposite ? (turns == Hand.Left ? Hand.Right : Hand.Left) : turns;
        return new ConnectionPlan(TurnoutOn(atFirst, from, [firstLeg], numberFirst, hand, Stand(hand)) with { Controlled = controlled },
            TurnoutOn(atSecond, to, [secondLeg], numberSecond, other, Stand(other)) with { Controlled = controlled }, middle);
    }

    /// Where a turnout's leg ends: along it from its points, through every joint it was laid in (a tile's edge splits it).
    private TrackNode LegEnd(TrackJunction junction)
    {
        var legs = junction.Legs.ToHashSet();
        var at = _nodes[junction.Points[0]];
        var segment = _segments[junction.Legs[0]];
        while (true)
        {
            at = Other(segment, at);
            var next = at.Segments.FirstOrDefault(s => s != segment && legs.Contains(s.Id));
            if (next is null)
                return at;
            segment = next;
        }
    }

    /// A turnout on a straight (a ladder's lead) brought to another track's free end (a yard track's: JunctionGeometry.ToTrack): its
    /// points where the straight's nearest a place, facing along it the way the yard track runs from its end (as trains run into the
    /// yard), turning off to the side the end's on, the yard track heading away from the lead on that side. Of the numbers it could
    /// be, the one whose frog's angle is nearest the yard track's (the least curve after it; of two as near, the wider curve). Its stand
    /// opposite the way it turns off, or on that side. Where none fits there, its points slid along the straight to the nearest place
    /// one does (within SlideReach either way). Null on a junction's own track, where the end isn't free (or is the straight's own),
    /// where the yard track doesn't head away from the lead, or where no number fits anywhere within reach.
    public ToTrackPlan? PlanToTrack(TrackSegment lead, (double X, double Z) near, TrackNode end, bool standOpposite, bool controlled)
    {
        if (lead.Part.Spiral || !TakesSwitch(lead) || !_nodes.ContainsKey(end.Id) || !TakesTrack(end) || _atPoints.ContainsKey(end.Id) || end.Segments[0] == lead)
            return null;
        var clicked = lead.Part.ShareOf(near);
        var length = Math.Max(lead.Part.Length, 1e-9);
        for (var k = 0; k <= SlideReach / SlideStep * 2.0; k++)
        {
            // (0, then a step either way, then two, ...: along the track, round it where it curves.)
            var slide = (k + 1) / 2 * SlideStep * (k % 2 == 1 ? 1.0 : -1.0);
            var share = clicked + slide / length;
            if (share <= 0.0 || share >= 1.0)
                continue;
            var at = lead.Part.At(share);
            if (share <= 0.0 || share >= 1.0 || !Fits(lead, at))
                continue;
            if (PlanToTrackAt(lead, at, end, standOpposite, controlled) is { } plan)
                return plan;
        }

        return null;
    }

    /// How far either way a turnout to a track's points are slid along the lead to find a place one fits, and in what steps (metres).
    private const double SlideReach = 80.0, SlideStep = 2.0;

    /// A turnout on a straight brought to a track's free end with its points just there (PlanToTrack): null where no number fits.
    private ToTrackPlan? PlanToTrackAt(TrackSegment lead, (double X, double Z) at, TrackNode end, bool standOpposite, bool controlled)
    {
        var (to, out_) = EndOf(end);
        var into = (X: -out_.X, Z: -out_.Z);
        var d = WayOn(lead.Part, at, into);
        var left = LeftOf(d);
        var hand = (to.X - at.X) * left.X + (to.Z - at.Z) * left.Z >= 0.0 ? Hand.Left : Hand.Right;
        var bend = BendToward(lead.Part, at, d, hand);
        var side = JunctionGeometry.SideOf(d, hand);
        if (into.X * side.X + into.Z * side.Z <= 0.0)
            return null;
        var yard = Math.Acos(Math.Clamp(into.X * d.X + into.Z * d.Z, -1.0, 1.0));
        ((TrackPart Leg, List<TrackPart> Closure, double Radius) Fit, int Number)? best = null;
        foreach (var number in Numbers)
        {
            if (bend > 0.0 && 1.0 / bend < RadiusOf(number) || JunctionGeometry.ToTrack(at, d, number, hand, to, into, bend) is not { } fit)
                continue;
            if (best is not { } held)
            {
                best = (fit, number);
                continue;
            }

            var (off, heldOff) = (Math.Abs(yard - FrogAngle(number)), Math.Abs(yard - FrogAngle(held.Number)));
            if (off < heldOff - 1e-6 || off < heldOff + 1e-6 && fit.Radius > held.Fit.Radius)
                best = (fit, number);
        }

        if (best is not { } chosen)
            return null;
        var stand = standOpposite ? (hand == Hand.Left ? Hand.Right : Hand.Left) : hand;
        return new ToTrackPlan(TurnoutOn(lead, at, [chosen.Fit.Leg], chosen.Number, hand, stand) with { Controlled = controlled }, chosen.Fit.Closure, end,
            chosen.Fit.Radius);
    }

    /// A turnout brought to a track's free end placed, as part of the change being made: the turnout, and the track from its leg's end
    /// to the free end laid as plain track, joined to it.
    public void PlaceToTrack(ToTrackPlan plan, Func<double, double, double> heightAt)
    {
        var from = LegEnd(Place(plan.Turnout, heightAt));
        LayChain(heightAt, plan.Closure, from, plan.End, plan.Turnout.TrackType);
    }

    /// A connection worked out placed, as part of the change being made: its two turnouts, and the curve between their legs' ends laid
    /// as plain track.
    public void PlaceConnection(ConnectionPlan plan, Func<double, double, double> heightAt)
    {
        var first = LegEnd(Place(plan.First, heightAt));
        var second = LegEnd(Place(plan.Second, heightAt));
        LayChain(heightAt, [plan.Middle], first, second, plan.First.TrackType);
    }

    /// A diamond where two segments (straight or curved) cross with no node between them: where they cross nearest a place. Null if
    /// they don't, or already have one, or one's a junction's.
    public JunctionPlan? PlanDiamond(TrackSegment a, TrackSegment b, (double X, double Z) near)
    {
        if (a == b || a.From == b.From || a.From == b.To || a.To == b.From || a.To == b.To || !TakesSwitch(a) || !TakesSwitch(b) || Crossed(a, b))
            return null;
        var crossings = Crossings(a.Part, b.Part);
        if (crossings.Count == 0)
            return null;
        var (at, angle) = crossings.MinBy(c => (c.At.X - near.X) * (c.At.X - near.X) + (c.At.Z - near.Z) * (c.At.Z - near.Z));
        return new JunctionPlan(JunctionKind.Diamond, 0, Hand.Left, Hand.Left, a.TrackType, [], null, [], (a, b), at, angle);
    }

    /// The diamonds going with one: every other crossing along the tracks it crosses that's near enough for their ties to meet, or
    /// nearly (one track over several side by side), found from crossing to crossing; the one given first.
    public List<JunctionPlan> DiamondGroup(JunctionPlan diamond)
    {
        static double Apart((double X, double Z) a, (double X, double Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
        var group = new List<JunctionPlan> { diamond };
        for (var k = 0; k < group.Count; k++)
        {
            var (at, reach) = (group[k].At, CrossingReach(group[k].Angle));
            var near = SegmentsNear(at, reach + CrossingReach(5.0) + TieLength);
            foreach (var along in (ReadOnlySpan<TrackSegment>)[group[k].Crossing!.Value.A, group[k].Crossing!.Value.B])
                foreach (var other in near)
                    if (PlanDiamond(along, other, at) is { } next && !group.Exists(p => Apart(p.At, next.At) < 0.01) &&
                        Apart(next.At, at) < reach + CrossingReach(next.Angle) + TieLength)
                        group.Add(next);
        }

        return group;
    }

    /// Whether any of some diamonds crosses a track too near another on it (or one already there) for their rails' crossing pieces
    /// to both be built.
    public bool TooClose(List<JunctionPlan> diamonds)
    {
        var crossings = diamonds.Select(d => (A: d.Crossing!.Value.A.Id, B: d.Crossing.Value.B.Id, d.At, d.Angle)).ToList();
        var there = new HashSet<TrackJunction>();
        foreach (var (a, b, _, _) in crossings.ToList())
            foreach (var id in (ReadOnlySpan<int>)[a, b])
                if (_dependents.TryGetValue(id, out var list))
                    foreach (var j in list)
                        if (j.Crossing.Length == 2 && there.Add(j))
                            crossings.Add((j.Crossing[0], j.Crossing[1], j.At, j.Angle));

        for (var i = 0; i < crossings.Count; i++)
            for (var k = i + 1; k < crossings.Count; k++)
            {
                var (p, q) = (crossings[i], crossings[k]);
                if (p.A != q.A && p.A != q.B && p.B != q.A && p.B != q.B)
                    continue;
                var apart = Math.Sqrt((p.At.X - q.At.X) * (p.At.X - q.At.X) + (p.At.Z - q.At.Z) * (p.At.Z - q.At.Z));
                if (apart < FrogReach(p.Angle) + FrogReach(q.Angle))
                    return true;
            }

        return false;
    }

    /// The segments passing within so far of a place.
    public List<TrackSegment> SegmentsNear((double X, double Z) at, double reach)
    {
        var tile = Tiles.Under(at);
        var near = new List<TrackSegment>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_tileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var segments))
                    near.AddRange(segments.Where(s => s.Part.DistanceTo(at) < reach));
        return near;
    }

    // --- Placing and taking away. ---

    /// A junction worked out placed, as part of the change being made: the straights split at its points, its legs laid (new nodes at
    /// the height given), and its record kept (a new id, or one given when it's laid again, set as given).
    public TrackJunction Place(JunctionPlan plan, Func<double, double, double> heightAt, int? id = null, int set = 0)
    {
        var points = new List<TrackNode>();
        // (Two points on one straight: the second's on whichever half of it the first left it on.)
        var halves = new Dictionary<TrackSegment, (TrackSegment First, TrackSegment Second)>();
        foreach (var (segment, at) in plan.Splits)
        {
            var s = segment;
            while (halves.TryGetValue(s, out var h))
                s = h.First.Part.ShareOf(at) < 1.0 ? h.First : h.Second;
            var (node, first, second) = Split(s, at);
            halves[s] = (first, second);
            points.Add(node);
        }

        if (plan.End is { } end)
            points.Add(end);
        // (A leg out to a new free end leaves at the grade of the track its points are on: its end's height that track's, carried on at
        // its grade, not the ground's, which off the track's formation is lower, and would have the leg run down to it.)
        var legs = new List<TrackSegment>();
        foreach (var (parts, inner, from, to) in plan.Chains)
        {
            var node = points[from];
            var (way, height) = (parts[0].DirectionAt(0.0), heightAt);
            if (to < 0 && LeavingGrade(node, way) is { } g)
                height = (x, z) => node.Y + g * ((x - node.X) * way.X + (z - node.Z) * way.Z);
            legs.AddRange(LayChain(height, parts, node, to >= 0 ? points[to] : null, plan.TrackType, inner));
        }

        var (crossing, crossAt, angle) = (Array.Empty<int>(), plan.At, plan.Angle);
        if (plan.Crossing is { } pair)
            crossing = [pair.A.Id, pair.B.Id];

        var junction = new TrackJunction
        {
            Id = id ?? _nextJunctionId++,
            Kind = plan.Kind,
            Tile = Tiles.Under(points.Count > 0 ? (points[0].X, points[0].Z) : crossAt),
            Points = [.. points.Select(n => n.Id)],
            Legs = [.. legs.Select(s => s.Id)],
            Number = plan.Number,
            Spacing = plan.Spacing,
            Hand = plan.Hand,
            Stand = plan.Stand,
            Controlled = plan.Controlled,
            HighStand = plan.HighStand,
            Set = plan.Kind == JunctionKind.Diamond ? 0 : Math.Clamp(set, 0, 1),
            Crossing = crossing,
            At = crossAt,
            Angle = angle,
        };
        AddJunction(junction);
        return junction;
    }

    /// The grade of the track through a node going a way (rise a metre, from its grade there): of its segment leaving that way, or
    /// (none does: a free end) of the one it has, carried on through. Null if it has no segment.
    private double? LeavingGrade(TrackNode node, (double X, double Z) way)
    {
        if (node.Segments.Count == 0)
            return null;
        var best = node.Segments.MaxBy(s =>
        {
            var (x, z) = Leaving(s, node);
            return x * way.X + z * way.Z;
        })!;
        var (bx, bz) = Leaving(best, node);
        // (Rise a metre leaving the node along a segment, from its grade a metre out.)
        double RiseAway(TrackSegment segment)
        {
            var profile = ProfileOf(segment);
            var length = Math.Max(segment.Part.Length, 1e-6);
            var atFrom = (segment.Part.From.X - node.X) * (segment.Part.From.X - node.X) + (segment.Part.From.Z - node.Z) * (segment.Part.From.Z - node.Z) <
                         (segment.Part.To.X - node.X) * (segment.Part.To.X - node.X) + (segment.Part.To.Z - node.Z) * (segment.Part.To.Z - node.Z);
            var step = Math.Min(1.0, length) / length;
            return atFrom ? (profile.HeightAt(step) - profile.HeightAt(0.0)) / (step * length) : (profile.HeightAt(1.0 - step) - profile.HeightAt(1.0)) / (step * length);
        }

        return bx * way.X + bz * way.Z > 0.0 ? RiseAway(best) : -RiseAway(best);
    }

    /// A junction taken away, as part of the change being made: the track it laid taken up (and the free ends of it, and any joints
    /// on it), and the track at its points made one again where it carries straight on.
    public void TakeAway(TrackJunction junction, Func<double, double, double> heightAt)
    {
        RemoveJunction(junction);
        var legs = junction.Legs.Where(_segments.ContainsKey).Select(id => _segments[id]).ToList();
        var ends = legs.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(n => !junction.Points.Contains(n.Id)).ToList();
        TakeUp(legs, ends);
        foreach (var p in junction.Points)
            if (_nodes.TryGetValue(p, out var node))
                Merge(node, heightAt);
    }

    /// A junction laid again, as part of the change being made: taken away, then placed with a frog number, a hand and (a turnout) how
    /// far beside the track its reverse route's brought, slid along its track, its id and what it's set to kept. The new one, or null
    /// where it won't go (or can't be laid again: Relayable), when the change is to be given up.
    public TrackJunction? Rebuild(TrackJunction junction, int number, Hand hand, double spacing, double slide, Func<double, double, double> heightAt)
    {
        if (!Relayable(junction) || FrameOf(junction) is not { } frame)
            return null;
        var atEnd = AtEnd(junction);
        var end = junction.Kind == JunctionKind.Wye || atEnd ? _nodes[junction.Points[0]] : null;

        var free = () => end is not null && _nodes.ContainsKey(end.Id) && TakesTrack(end);
        TakeAway(junction, heightAt);
        var at = (X: frame.At.X + frame.Way.X * slide, Z: frame.At.Z + frame.Way.Z * slide);
        var across = (frame.Side.X * frame.Spacing, frame.Side.Z * frame.Spacing);
        var beside = (X: at.X + across.Item1, Z: at.Z + across.Item2);

        // (A crossover on curves slides round them: its middle turned about their centre, the second beside it out from there.)
        if (junction.Kind == JunctionKind.Crossover && SegmentThrough(frame.At) is null && CurveThrough(frame.At) is { } round)
        {
            var c = round.Part.Centre;
            var (rx, rz) = (frame.At.X - c.X, frame.At.Z - c.Z);
            var r = Math.Max(Math.Sqrt(rx * rx + rz * rz), 1e-9);
            var turn = slide / r * (rx * frame.Way.Z - rz * frame.Way.X >= 0.0 ? 1.0 : -1.0);
            var (cos, sin) = (Math.Cos(turn), Math.Sin(turn));
            var (ox, oz) = ((rx * cos - rz * sin) / r, (rx * sin + rz * cos) / r);
            var outward = frame.Side.X * rx + frame.Side.Z * rz >= 0.0 ? 1.0 : -1.0;
            at = (c.X + ox * r, c.Z + oz * r);
            beside = (at.X + ox * outward * frame.Spacing, at.Z + oz * outward * frame.Spacing);
        }

        var (first, second) = (SegmentThrough(at), SegmentThrough(beside));
        if (junction.Kind == JunctionKind.Crossover)
            (first, second) = (first ?? CurveThrough(at), second ?? CurveThrough(beside));
        var plan = junction.Kind switch
        {
            JunctionKind.Turnout when atEnd => free() ? PlanTurnoutAt(end!, number, hand, junction.Stand, spacing) : null,
            JunctionKind.Turnout => (first ?? CurveThrough(at)) is { } on ? PlanTurnout(on, at, frame.Way, number, hand, junction.Stand, spacing) : null,
            JunctionKind.Wye => free() ? PlanWye(end!, number, junction.Stand) : null,
            _ when first is null || second is null => null,
            // (The other hand: from the second track to the first.)
            _ when hand == junction.Hand => PlanCrossover(first!, second!, at, frame.Way, number, junction.Stand),
            _ => PlanCrossover(second!, first!, beside, frame.Way, number, junction.Stand),
        };
        if (plan is null || Place(plan with { Controlled = junction.Controlled, HighStand = junction.HighStand }, heightAt, junction.Id, junction.Set) is not { } placed)
            return null;
        // (Its name kept.)
        if (junction.Name is null)
            return placed;
        var named = placed with { Name = junction.Name };
        Replace(placed, named);
        return named;
    }

    /// Where a junction is and the way it faces: a turnout's (a wye's) points and the way its legs leave them; a crossover's middle on
    /// its first track, the way it goes there, the side its second track's on and how far. Null if it isn't whole (or is a diamond).
    public ((double X, double Z) At, (double X, double Z) Way, (double X, double Z) Side, double Spacing)? FrameOf(TrackJunction junction)
    {
        if (junction.Points.Length == 0 || junction.Legs.Length == 0 || !Whole(junction))
            return null;
        var p = _nodes[junction.Points[0]];
        var way = Leaving(_segments[junction.Legs[0]], p);
        if (junction.Points.Length < 2)
            return ((p.X, p.Z), way, LeftOf(way), 0.0);
        var q = _nodes[junction.Points[1]];

        // (On curves: its middle half way round the first between its points, the way it goes and the side the second's on there.)
        if (p.Segments.FirstOrDefault(s => !junction.Legs.Contains(s.Id)) is { Part: { Curve: true } curve })
        {
            var c = curve.Centre;
            var (rp, rq) = (Math.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Z - c.Z) * (p.Z - c.Z)), Math.Sqrt((q.X - c.X) * (q.X - c.X) + (q.Z - c.Z) * (q.Z - c.Z)));
            var (ap, aq) = (Math.Atan2(p.Z - c.Z, p.X - c.X), Math.Atan2(q.Z - c.Z, q.X - c.X));
            var turn = Math.IEEERemainder(aq - ap, Math.Tau);
            var m = ap + turn * 0.5;
            var (ox, oz) = (Math.Cos(m), Math.Sin(m));
            var tangent = (X: -oz, Z: ox);
            if (tangent.X * way.X + tangent.Z * way.Z < 0.0)
                tangent = (oz, -ox);
            var outward = rq >= rp ? 1.0 : -1.0;
            return ((c.X + ox * rp, c.Z + oz * rp), tangent, (ox * outward, oz * outward), Math.Abs(rq - rp));
        }

        var (vx, vz) = (q.X - p.X, q.Z - p.Z);
        var along = vx * way.X + vz * way.Z;
        var (lx, lz) = (vx - way.X * along, vz - way.Z * along);
        var spacing = Math.Max(Math.Sqrt(lx * lx + lz * lz), 1e-9);
        return ((p.X + way.X * along * 0.5, p.Z + way.Z * along * 0.5), way, (lx / spacing, lz / spacing), spacing);
    }

    /// The curve (not a spiral) nearest a place, within a couple of metres of it (a turnout's points slid along one), that isn't a
    /// junction's own, if one is.
    private TrackSegment? CurveThrough((double X, double Z) at) =>
        SegmentsNear(at, 2.0).Where(s => s.Part.Curve && TakesSwitch(s) && s.Part.ShareOf(at) is > 0.0 and < 1.0)
            .MinBy(s => s.Part.DistanceTo(at)) is { } curve && curve.Part.DistanceTo(at) <= 2.0 ? curve : null;

    /// The straight through a place (within a few centimetres of it, between its ends) that isn't a junction's own, if one is.
    public TrackSegment? SegmentThrough((double X, double Z) at)
    {
        var tile = Tiles.Under(at);
        TrackSegment? best = null;
        var nearest = 0.05;
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                if (!_tileSegments.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var segments))
                    continue;
                foreach (var segment in segments)
                {
                    if (!segment.Part.IsStraight || !TakesSwitch(segment) || segment.Part.ShareOf(at) is <= 0.0 or >= 1.0)
                        continue;
                    var off = OffLine(segment.Part, at);
                    if (off < nearest)
                        (best, nearest) = (segment, off);
                }
            }

        return best;
    }

    /// A segment split in two at a place on it (the editor's Split): a new placed node there, as Split; or null, with why, where it
    /// can't be: a junction's leg (its geometry is the junction's), or too near either end.
    public (TrackNode? Node, string? Why) SplitHere(TrackSegment segment, (double X, double Z) at)
    {
        if (IsLeg(segment))
            return (null, "it's a junction's leg");
        if (segment.Building != 0)
            return (null, "it's a building's own track");
        var t = Math.Clamp(segment.Part.ShareOf(at), 0.0, 1.0);
        if (t * segment.Part.Length < MinSplit || (1.0 - t) * segment.Part.Length < MinSplit)
            return (null, "too near its end");
        return (Split(segment, segment.Part.At(t)).Node, null);
    }

    /// The nearest to a segment's end it's split (metres).
    private const double MinSplit = 0.5;

    /// A segment split in two at a place on it: a new placed node there (at the height between its ends), and its two halves.
    /// A junction made of it (a leg, or a segment it crosses) is made of the halves after: both legs, in order, or the one it crosses.
    private (TrackNode Node, TrackSegment First, TrackSegment Second) Split(TrackSegment segment, (double X, double Z) at)
    {
        var t = Math.Clamp(segment.Part.ShareOf(at), 0.0, 1.0);
        // (Its height the track's as it's graded there: not between the segment's ends', which, where they're made (a tile's edge, a
        // curve's joint), are what the ground was when it was laid, and would set the new node, and the grade through it, wrong.)
        var height = ProfileOf(segment).HeightAt(t);
        RemoveSegment(segment);
        var p = segment.Part.At(t);
        var node = NewNode(p.X, height, p.Z);
        TrackSegment Half(TrackNode from, TrackNode to, TrackPart part)
        {
            var half = new TrackSegment
            {
                Id = _nextSegmentId++, From = from, To = to, Part = part, TrackType = segment.TrackType, Tile = Tiles.Under(part.At(0.5)),
                SpeedLimit = segment.SpeedLimit, Name = segment.Name, RuleSet = segment.RuleSet, Number = segment.Number,
                Cant = segment.Cant, Rail = segment.Rail, Ties = segment.Ties, Look = segment.Look, Building = segment.Building, Paved = segment.Paved, Bedded = segment.Bedded,
            };
            AddSegment(half);
            return half;
        }

        var (first, second) = (Half(segment.From, node, segment.Part.Between(0.0, t)), Half(node, segment.To, segment.Part.Between(t, 1.0)));
        if (_dependents.TryGetValue(segment.Id, out var dependents))
            foreach (var junction in dependents.ToList())
            {
                int[] Relink(int[] ids, bool both) =>
                [
                    .. ids.SelectMany(id => id != segment.Id ? [id]
                        : both ? [first.Id, second.Id]
                        : (int[])[first.Part.ShareOf(junction.At) is >= 0.0 and <= 1.0 ? first.Id : second.Id]),
                ];
                Replace(junction, junction with { Legs = Relink(junction.Legs, true), Crossing = Relink(junction.Crossing, false) });
            }

        return (node, first, second);
    }

    /// Where a junction's points (or a joint) were: the two pieces of track either side of a placed node made one again, where they
    /// carry straight on into each other (two straights in line, or two pieces of one curve: TrackGeometry.Merged), they're the same
    /// kind of track with the same speed limit, the node's no joint, and they're legs of the same junctions or of none. A junction made of them (its legs, or a
    /// diamond's crossing) is told of the piece it's made of now.
    private void Merge(TrackNode node, Func<double, double, double> heightAt)
    {
        if (node.Made || node.CircuitJoint || node.Segments.Count != 2 || _atPoints.ContainsKey(node.Id))
            return;
        var (a, b) = (node.Segments[0], node.Segments[1]);
        var (from, to) = (Other(a, node), Other(b, node));
        if (a.Building != 0 || b.Building != 0 || a.TrackType != b.TrackType || a.SpeedLimit != b.SpeedLimit || a.Name != b.Name || a.Number != b.Number || a.RuleSet != b.RuleSet || a.Paved != b.Paved || from == to)
            return;
        var dependents = (_dependents.GetValueOrDefault(a.Id) ?? []).Concat(_dependents.GetValueOrDefault(b.Id) ?? []).Distinct().ToList();
        if (dependents.Any(j => j.Legs.Contains(a.Id) != j.Legs.Contains(b.Id)))
            return;
        var merged = TrackGeometry.Merged([a.To == node ? a.Part : a.Part.Reversed(), b.From == node ? b.Part : b.Part.Reversed()]);
        if (merged.Count != 1)
            return;

        TakeUp([a, b]);
        RemoveNode(node);
        var laid = LayChain(heightAt, merged, from, to, a.TrackType, speedLimit: a.SpeedLimit, name: a.Name, ruleSet: a.RuleSet, number: a.Number);
        foreach (var segment in laid)
            SetPaved(segment, a.Paved);
        foreach (var junction in dependents)
        {
            // (Legs in the order laid from its points: the pieces in the order they were.)
            var ids = laid.Select(s => s.Id).ToArray();
            int[] Legs(int[] legs)
            {
                var (ia, ib) = (Array.IndexOf(legs, a.Id), Array.IndexOf(legs, b.Id));
                if (ia < 0)
                    return legs;
                var order = ia < ib ? ids : [.. ids.Reverse()];
                return [.. legs.Take(Math.Min(ia, ib)), .. order, .. legs.Skip(Math.Max(ia, ib) + 1)];
            }

            int[] Crossing(int[] crossing) =>
                [.. crossing.Select(id => id != a.Id && id != b.Id ? id : laid.MinBy(s => s.Part.DistanceTo(junction.At))!.Id)];
            Replace(junction, junction with { Legs = Legs(junction.Legs), Crossing = Crossing(junction.Crossing) });
        }
    }

    // --- Its routes. ---

    /// How far a turnout's routes are followed from its points, at least, for its own track (TurnoutEnds), metres: past where a #20's
    /// routes part.
    private const double Onwards = 80.0;

    /// The turnouts a junction's track is laid as, each its points, its normal route and its reverse route (segments leading away from
    /// its points) and the side its reverse route goes off to: a turnout's one; a wye's one, its first leg the normal route and its
    /// second going off to its right; a crossover's two, one at each of its points, the straight it's on (on toward the other) its
    /// normal route and the crossover track from it its reverse route. None for a diamond, or one not whole.
    public List<(TrackNode Points, List<TrackSegment> Normal, List<TrackSegment> Reverse, Hand Hand)> TurnoutEnds(TrackJunction junction)
    {
        var ends = new List<(TrackNode, List<TrackSegment>, List<TrackSegment>, Hand)>();
        if (junction.Kind is not (JunctionKind.Turnout or JunctionKind.Wye or JunctionKind.Crossover) || junction.Legs.Length == 0 || !Whole(junction))
            return ends;
        var legs = junction.Legs.ToHashSet();

        // (A leg from points: its segments on to where the legs end.)
        List<TrackSegment> Leg(TrackNode points, TrackSegment segment)
        {
            var route = new List<TrackSegment>();
            var at = points;
            while (true)
            {
                route.Add(segment);
                at = Other(segment, at);
                var next = at.Segments.FirstOrDefault(s => s != segment && legs.Contains(s.Id));
                if (next is null)
                    return route;
                segment = next;
            }
        }

        // (A route run on past where its legs end, along the track beyond (through plain joints, not junctions), as far as a turnout's
        // own track could reach: a connection's turnout's leg is only its curve, the curve between it and the other's laid as track.)
        List<TrackSegment> Onward(TrackNode points, List<TrackSegment> route)
        {
            var at = points;
            foreach (var segment in route)
                at = Other(segment, at);
            var length = route.Sum(s => s.Part.Length);
            while (length < Onwards && at.Segments.Count == 2 && !_atPoints.ContainsKey(at.Id))
            {
                var next = at.Segments[0] == route[^1] ? at.Segments[1] : at.Segments[0];
                if (route.Contains(next))
                    break;
                route.Add(next);
                length += next.Part.Length;
                at = Other(next, at);
            }

            return route;
        }

        // (The track on from points that isn't a leg, nearest a way.)
        TrackSegment? On(TrackNode points, (double X, double Z) way) => points.Segments.Where(s => !legs.Contains(s.Id)).MaxBy(s =>
        {
            var (x, z) = Leaving(s, points);
            return x * way.X + z * way.Z;
        });

        switch (junction.Kind)
        {
            case JunctionKind.Turnout:
            {
                var points = _nodes[junction.Points[0]];
                var reverse = Leg(points, _segments[junction.Legs[0]]);
                // (At an end, straight on's a leg too: the second.)
                var on = points.Segments.FirstOrDefault(s => legs.Contains(s.Id) && s.Id != junction.Legs[0]) ?? On(points, Leaving(reverse[0], points));
                if (on is not null)
                    ends.Add((points, Onward(points, [on]), Onward(points, reverse), junction.Hand));
                break;
            }
            case JunctionKind.Wye:
            {
                var points = _nodes[junction.Points[0]];
                var starts = points.Segments.Where(s => legs.Contains(s.Id)).OrderBy(s => Array.IndexOf(junction.Legs, s.Id)).ToList();
                if (starts.Count == 2)
                    ends.Add((points, Leg(points, starts[0]), Leg(points, starts[1]), Hand.Right));
                break;
            }
            case JunctionKind.Crossover:
                // (Both ends turn off to the same side, looking from each toward the other.)
                foreach (var id in junction.Points)
                {
                    var points = _nodes[id];
                    var start = points.Segments.FirstOrDefault(s => legs.Contains(s.Id));
                    if (start is null)
                        continue;
                    if (On(points, Leaving(start, points)) is { } on)
                        ends.Add((points, [on], Leg(points, start), junction.Hand));
                }

                break;
        }

        return ends;
    }

    /// The way through a junction for each route it can be set to, as parts leading away from its points: straight on (as far along
    /// the track as its legs reach), then each route its legs make. None for a diamond, or one that isn't whole.
    public List<List<TrackPart>> RoutesOf(TrackJunction junction)
    {
        var routes = new List<List<TrackPart>>();
        if (junction.Kind == JunctionKind.Diamond || FrameOf(junction) is not { } frame)
            return routes;
        var legs = junction.Legs.ToHashSet();
        var points = junction.Points.Select(id => _nodes[id]).ToList();

        // (A leg from its points, through the joints and tile edges along it.)
        List<TrackPart> Leg(TrackNode at, TrackSegment segment)
        {
            var parts = new List<TrackPart>();
            while (true)
            {
                parts.Add(segment.From == at ? segment.Part : segment.Part.Reversed());
                at = Other(segment, at);
                var next = at.Segments.FirstOrDefault(s => s != segment && legs.Contains(s.Id));
                if (next is null)
                    return parts;
                segment = next;
            }
        }

        List<TrackPart> LegFrom(TrackNode at) => Leg(at, at.Segments.First(s => legs.Contains(s.Id)));

        // (Straight on from points a way, so far: the track there that leaves that way, not back (on a curve it can be a few degrees off).)
        List<TrackPart> On(TrackNode at, (double X, double Z) way, double length)
        {
            foreach (var segment in at.Segments)
            {
                if (legs.Contains(segment.Id))
                    continue;
                var (x, z) = Leaving(segment, at);
                if (x * way.X + z * way.Z < 0.5)
                    continue;
                var part = segment.From == at ? segment.Part : segment.Part.Reversed();
                return [part.Between(0.0, Math.Min(1.0, length / Math.Max(part.Length, 1e-9)))];
            }

            return [];
        }

        var back = (-frame.Way.X, -frame.Way.Z);
        switch (junction.Kind)
        {
            case JunctionKind.Turnout:
            {
                // (At an end, straight on's a leg too: the second.)
                var leg = Leg(points[0], _segments[junction.Legs[0]]);
                var on = points[0].Segments.FirstOrDefault(s => legs.Contains(s.Id) && s.Id != junction.Legs[0]);
                routes.Add(on is not null ? Leg(points[0], on) : On(points[0], frame.Way, leg.Sum(p => p.Length)));
                routes.Add(leg);
                break;
            }
            case JunctionKind.Wye:
                foreach (var start in points[0].Segments.Where(s => legs.Contains(s.Id)).OrderBy(s => Array.IndexOf(junction.Legs, s.Id)))
                    routes.Add(Leg(points[0], start));
                break;
            case JunctionKind.Crossover:
            {
                var along = (points[1].X - points[0].X) * frame.Way.X + (points[1].Z - points[0].Z) * frame.Way.Z;
                routes.Add([.. On(points[0], frame.Way, along), .. On(points[1], back, along)]);
                routes.Add(LegFrom(points[0]));
                break;
            }
        }

        return routes;
    }
}
