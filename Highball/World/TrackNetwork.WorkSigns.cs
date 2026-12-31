using System.Numerics;

namespace Highball.World;

/// Men at work signs (ObjectKind.WorkSign, Plans/HighStandAndWorkSign.md): each on a tie in the middle of a track, its plate's front the way it
/// faces along it. It moves with its track, and goes when that does.
public sealed partial class TrackNetwork
{
    public const string WorkSign = "work_sign";

    private readonly Dictionary<int, RouteObject> _workSigns = [];

    /// The signs read in, by id; and a number that goes up whenever one comes, goes or moves.
    public IReadOnlyDictionary<int, RouteObject> WorkSigns => _workSigns;
    public int WorkSignsVersion { get; private set; }

    /// The track a sign's on: the segment, how far along it (a share), and whether it faces from its From to its To.
    public (TrackSegment Segment, double T, bool Forward)? WorkSignTrack(RouteObject sign)
    {
        var at = (sign.X, sign.Z);
        if (SegmentsNear(at, DerailOn).OrderBy(s => s.Id).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(at);
        var (way, faces) = (segment.Part.DirectionAt(t), WayOf(sign.Heading));
        return (segment, t, way.X * faces.X + way.Z * faces.Z >= 0.0);
    }

    /// A sign on the tie nearest a share of the way along a segment, facing from its From to its To (forward) or back. Why not, if it can't go
    /// there. (Not put down yet.)
    public (RouteObject? Sign, string? Why) PlanWorkSign(TrackSegment segment, double t, bool forward, bool startsDown = false, int not = 0)
    {
        var (place, why) = PlaceOnTies(segment, t, true, ObjectKind.WorkSign, not);
        if (place is not var (share, x, z))
            return (null, why);
        var way = segment.Part.DirectionAt(share);
        return (new RouteObject
        {
            Id = not, Kind = ObjectKind.WorkSign, Model = WorkSign, X = x, Y = ProfileOf(segment).HeightAt(share), Z = z,
            Heading = BearingOf(forward ? way : (-way.X, -way.Z)), StartsOff = startsDown, Tile = Tiles.Under((x, z)),
        }, null);
    }

    /// A sign put back on the track there now where the track under it was taken away; none if there's none it can be on.
    private RouteObject? WorkSignAgain(RouteObject sign)
    {
        var at = (sign.X, sign.Z);
        if (SegmentsNear(at, DerailFollows).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(at);
        var (way, faces) = (segment.Part.DirectionAt(t), WayOf(sign.Heading));
        return PlanWorkSign(segment, t, way.X * faces.X + way.Z * faces.Z >= 0.0, sign.StartsOff, sign.Id).Sign;
    }

    /// The signs filed in some tiles, each where it's drawn.
    public IEnumerable<DerailPlacement> WorkSignPlacements(IReadOnlyCollection<Tile> tiles)
    {
        if (_workSigns.Count == 0)
            yield break;
        foreach (var o in tiles.SelectMany(t => _tileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>()))
            if (o.Kind == ObjectKind.WorkSign)
                yield return PlaceOfSign(o);
    }

    /// Where a sign (or one planned) is drawn: its foot on the middle of its tie's top, on its track's slope and cant. (On the tie nearest it
    /// now: other ties, or more track laid on, space them otherwise.)
    public DerailPlacement PlaceOfSign(RouteObject o)
    {
        var cast = false;
        if (WorkSignTrack(o) is var (segment, t, _))
        {
            cast = TrackMesh.Cast(segment.TiesAre, segment.Look);
            var (x, z) = segment.Part.At(NearTie(segment, t, true) ?? t);
            o = o with { X = x, Z = z };
        }

        var placed = PlaceOf(o);
        var up = Vector3.Transform(Vector3.UnitY, placed.Turn) * TrackMesh.TieMiddle(cast);
        return placed with { X = placed.X + up.X, Y = placed.Y + up.Y, Z = placed.Z + up.Z };
    }
}
