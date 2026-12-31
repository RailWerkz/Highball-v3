using System.Numerics;

namespace Highball.World;

/// A derail (or a men at work sign) as it's drawn: the tile it's filed in, the object, where its model's origin is (the track's middle at its grade, the route's
/// metres) and how it's turned (its model's +z the way it faces, canted with the track).
public readonly record struct DerailPlacement(Tile Tile, RouteObject Object, double X, double Y, double Z, Quaternion Turn);

/// Derails (ObjectKind.Derail, Plans/Derails.md): each on one rail of a track, in the gap between two ties, its rail on the left of the way
/// it faces (its models' +x). A left hand one catches wheels coming the way it faces, a right hand one those coming against it; either puts
/// them off over its own rail. It moves with its track, and goes when that does.
public sealed partial class TrackNetwork
{
    public const string DerailLeft = "rw_prop_derail_left", DerailRight = "rw_prop_derail_right";

    /// What's added to a derail's model's name for it flopped over, off the rail.
    public const string DerailOff = "_off";

    /// How far a derail's looked for from its track (metres), how far it's looked for again when the track's laid again, and how near
    /// another it may be.
    private const double DerailOn = 1.0, DerailFollows = 3.0, DerailApart = 2.0;

    private readonly Dictionary<int, RouteObject> _derails = [];

    /// The derails read in, by id; and a number that goes up whenever one comes, goes or moves.
    public IReadOnlyDictionary<int, RouteObject> Derails => _derails;
    public int DerailsVersion { get; private set; }

    /// Whether a model's a derail's.
    public static bool IsDerail(string model) => model.StartsWith("rw_prop_derail_", StringComparison.OrdinalIgnoreCase);

    /// The track a derail's on: the segment, how far along it (a share), and whether it catches wheels running from its From to its To.
    public (TrackSegment Segment, double T, bool Forward)? DerailTrack(RouteObject derail)
    {
        var at = (derail.X, derail.Z);
        if (SegmentsNear(at, DerailOn).OrderBy(s => s.Id).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(at);
        var (way, faces) = (segment.Part.DirectionAt(t), WayOf(derail.Heading));
        return (segment, t, way.X * faces.X + way.Z * faces.Z >= 0.0 == (derail.Model == DerailLeft));
    }

    /// A derail on a segment near a share of the way along it, in the nearest gap between two ties: on its left rail (as its part runs) or
    /// its right, catching wheels running from its From to its To (forward) or back. Why not, if it can't go there. (Not put down yet.)
    public (RouteObject? Derail, string? Why) PlanDerail(TrackSegment segment, double t, bool onLeft, bool forward, bool startsOff = false, int not = 0)
    {
        var (place, why) = PlaceOnTies(segment, t, false, ObjectKind.Derail, not);
        if (place is not var (share, x, z))
            return (null, why);
        var way = segment.Part.DirectionAt(share);
        if (!onLeft)
            way = (-way.X, -way.Z);
        return (new RouteObject
        {
            Id = not, Kind = ObjectKind.Derail, Model = onLeft == forward ? DerailLeft : DerailRight, X = x, Y = ProfileOf(segment).HeightAt(share), Z = z,
            Heading = BearingOf(way), StartsOff = startsOff, Tile = Tiles.Under((x, z)),
        }, null);
    }

    /// The place on a segment nearest a share of the way along it that's on the middle of a tie, or in a gap between two: as a share, and where
    /// that is. Why not, where nothing of the kind can go on the track there (not: the one being placed).
    private ((double T, double X, double Z)? Place, string? Why) PlaceOnTies(TrackSegment segment, double t, bool onTie, ObjectKind kind, int not)
    {
        if (JunctionOfLeg(segment) is not null)
            return (null, "it's in a turnout or crossing");
        if (segment.Paved != Paving.None)
            return (null, "the track's paved");
        if (MovingOf(segment) is not null)
            return (null, "the track moves");
        if (NearTie(segment, t, onTie) is not { } near)
            return (null, "the track's too short");
        t = near;

        var (x, z) = segment.Part.At(t);
        foreach (var o in ObjectsAround(Tiles.Under((x, z))))
            if (o.Kind == kind && o.Id != not && Math.Abs(o.X - x) + Math.Abs(o.Z - z) < DerailApart)
                return (null, "there's one there already");
            else if (o.Kind == ObjectKind.Crossing)
            {
                var road = WayOf(o.Heading);
                var (dx, dz) = (x - o.X, z - o.Z);
                if (Math.Abs(dx * road.Z - dz * road.X) < o.Width * 0.5 + Crossings.Shoulder && Math.Abs(dx * road.X + dz * road.Z) < o.Approach + 30.0)
                    return (null, "it's in a road crossing");
            }

        return ((t, x, z), null);
    }

    /// The share of the way along a segment of the tie nearest one, its middle, or of the nearest gap between two, as TrackMesh lays them; none
    /// where it's too short to have one.
    private double? NearTie(TrackSegment segment, double t, bool onTie)
    {
        var profile = ProfileOf(segment);
        var (start, spacing, ties) = TrackMesh.TiesAlong(profile, TrackMesh.Cast(segment.TiesAre, segment.Look));
        var (s0, s1) = (profile.S0 - start, profile.S1 - start);
        var half = onTie ? 0.5 : 0.0;
        var first = Math.Max((int)Math.Ceiling(Math.Min(s0, s1) / spacing - half - 1e-6), onTie ? 0 : 1);
        var last = Math.Min((int)Math.Floor(Math.Max(s0, s1) / spacing - half + 1e-6), ties - 1);
        if (first > last || Math.Abs(s1 - s0) < 1e-6)
            return null;
        var at = Math.Clamp((int)Math.Round((s0 + (s1 - s0) * t) / spacing - half), first, last) + half;
        return Math.Clamp((at * spacing - s0) / (s1 - s0), 0.0, 1.0);
    }

    /// A derail put back on the track there now where the track under it was taken away; none if there's none it can be on.
    private RouteObject? DerailAgain(RouteObject derail)
    {
        var at = (derail.X, derail.Z);
        if (SegmentsNear(at, DerailFollows).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(at);
        var (way, faces) = (segment.Part.DirectionAt(t), WayOf(derail.Heading));
        var onLeft = way.X * faces.X + way.Z * faces.Z >= 0.0;
        return PlanDerail(segment, t, onLeft, onLeft == (derail.Model == DerailLeft), derail.StartsOff, derail.Id).Derail;
    }

    /// The derails filed in some tiles, each where it's drawn.
    public IEnumerable<DerailPlacement> DerailPlacements(IReadOnlyCollection<Tile> tiles)
    {
        if (_derails.Count == 0)
            yield break;
        foreach (var o in tiles.SelectMany(t => _tileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>()))
            if (o.Kind == ObjectKind.Derail)
                yield return PlaceOf(o);
    }

    /// Where a derail (or one planned) is drawn: at its track's height there, on its slope and its cant.
    public DerailPlacement PlaceOf(RouteObject o)
    {
        var (fx, fz) = WayOf(o.Heading);
        if (DerailTrack(o) is not var (segment, t, _))
            return new DerailPlacement(o.Tile, o, o.X, o.Y, o.Z, Sim.TrainPoses.Basis(new Vector3((float)fx, 0f, (float)fz)));
        var profile = ProfileOf(segment);
        var length = Math.Max(segment.Part.Length, 1e-6);
        var (t0, t1) = (Math.Max(t - 1.0 / length, 0.0), Math.Min(t + 1.0 / length, 1.0));
        var rise = (profile.HeightAt(t1) - profile.HeightAt(t0)) / Math.Max((t1 - t0) * length, 1e-6);
        var sin = Math.Clamp(TrackCant.At(segment, t) * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0);
        var way = segment.Part.DirectionAt(t);
        var along = way.X * fx + way.Z * fz >= 0.0 ? 1.0 : -1.0;
        var forward = Vector3.Normalize(new Vector3((float)fx, (float)(rise * along), (float)fz));
        return new DerailPlacement(o.Tile, o, o.X, profile.HeightAt(t) + Math.Abs(sin) * TrackCant.RailCentres * 0.5, o.Z,
            Sim.TrainPoses.Basis(forward, (float)(Math.Asin(sin) * along)));
    }
}
