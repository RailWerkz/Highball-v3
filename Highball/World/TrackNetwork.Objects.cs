using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Highball.World;

public enum ObjectKind { Light, Structure, Pole, SignalBridge, Crossing, Sign, Bridge, Tunnel, SignalHouse, Derail, WorkSign }

/// What a bridge is built as: a concrete deck on steel girders, or a Warren through truss with verticals (BridgeMeshes).
public enum BridgeType { Girder, ThroughTruss, PlateGirder }

/// What a tunnel's built as: bored through a hill (a horseshoe), or a box laid in a cut and covered (cut and cover).
public enum TunnelType { Bored, Box }

/// A thing placed on the route that isn't track: a light, a structure, a pole. Where it stands (the route's metres, x east, z south;
/// y the ground's height there), the way it faces (degrees clockwise from north), and its model (at its true size). A light or a pole
/// stands by the track, so far off it (Offset): when the track by it's laid again it's put back beside it, and when the track's
/// taken away it goes too. A structure (Offset nothing) stands where it was put. A signal bridge spans the tracks under it, its middle
/// where it stands (y the track's height there), across the way it faces (the way the tracks under it run), Span from end to end;
/// the signals on it say so (TrackSignal.Bridge). A grade crossing (Crossings) stands where its road's middle crosses the track,
/// facing the way its road runs: its road Width wide, running on Approach past the tracks each side (or, an Island, only its surface
/// over the tracks), its panels' Surface, what warns of it (its masts' parts, a Cantilever over its road and its parts), and its masts
/// on the left of each way in (Swap) rather than the right. A road sign (Sign) stands where it was put, facing the way it's set. A track
/// bridge's ends as set by hand (Bridge): one at X, Z, the other at End, both on the track it carries (TrackNetwork.BridgesOf), and what
/// it's built as. A tunnel (Tunnel): its portals, one at X, Z, the other at End, both on the track through it (TrackNetwork.TunnelsOf).
public sealed record RouteObject
{
    public int Id { get; init; }

    /// The tile it's filed under: the one it stands in.
    public Tile Tile { get; init; }

    public ObjectKind Kind { get; init; }
    public string Model { get; init; } = "";

    /// A structure's options, where it's a kind with any (ModelKinds: a vehicle's color, what it tows), those it has other than the kind's
    /// own: "Color:Blue Trailer:Box". None, none.
    public string Options { get; init; } = "";

    /// Its model with its options after: what's drawn of it goes by this.
    public string Whole => Options.Length == 0 ? Model : $"{Model} {Options}";
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }
    public double Heading { get; init; }
    public double Offset { get; init; }

    /// A pole's spans of wire: the poles it's wired on to (their ids; a span's kept by one of its two poles only).
    public int[] Wires { get; init; } = [];

    /// The building that brought a pole with it (its id; 0: none, put up by itself): it goes where that goes (TrackNetwork.PolesOf).
    public int Building { get; init; }

    /// A signal bridge's length, from one end to the other (metres), and its legs: one at each end (0), or, an L, only the one at the
    /// end it says (+1 the end to the left of the way it faces, -1 the right).
    public double Span { get; init; }
    public int Leg { get; init; }

    /// A track bridge's other end (the route's metres; its first at X, Z), and its piers as set by hand: each a share of the way from its
    /// nearer end along its run to its further (none: a single span); null, set evenly (TrackNetwork.BridgeGroup).
    public double EndX { get; init; }
    public double EndZ { get; init; }
    public double[]? Piers { get; init; }

    /// What a track bridge is built as.
    public BridgeType Type { get; init; }

    /// A bridge span's tracks (none: as wide as what's laid on it) and how far apart (metres): it's built at least as wide as so many.
    public int Tracks { get; init; }
    public double Spacing { get; init; }

    /// What a track bridge is made of, where it's been set (material library names; none for its use's own: Bridge.Deck, Bridge.Piers,
    /// Bridge.Steel).
    public string? DeckMaterial { get; init; }
    public string? PierMaterial { get; init; }
    public string? SteelMaterial { get; init; }

    /// A tunnel's: what it's built as.
    public TunnelType Bore { get; init; }

    /// A box tunnel's headwall at each portal turned from square to the track (degrees; Skew at X, Z, EndSkew at End; TrackTunnel.SkewFrom).
    public double Skew { get; init; }
    public double EndSkew { get; init; }

    /// A grade crossing's road: its preset (RoadSection: how wide it is, its lanes and paint), how far it runs on past the tracks each
    /// side (metres), whether it's only its surface over the tracks (an island: no road on either side), what its road's made of
    /// (Crossings.RoadSurfaces), its panels (Crossings.Surfaces);
    /// its masts' parts (a crossbuck, a gate, and
    /// flashers facing as Crossings.FacingKinds say, "None" none: no parts, no masts); whether it has a cantilever over its road, and its
    /// parts (a crossbuck, the flashers on its pole and on its arm, each facing as Crossings.FacingKinds say); and whether its masts
    /// stand on the left of each way in.
    public double Width => RoadSection.Of(Preset).Width;
    public double Approach { get; init; }
    public bool Island { get; init; }
    public string RoadSurface { get; init; } = "";
    public RoadType Preset { get; init; } = RoadType.Collector;
    public string Surface { get; init; } = "";

    /// How worn its road is (Crossings.WearOf).
    public RoadCondition Condition { get; init; }

    /// Each of its tracks' own panels (Crossings.Surfaces), in the order its road comes to them, where they've been set apart; none, all as
    /// Surface says (Crossings.PadOf).
    public string[] Pads { get; init; } = [];
    public bool MastCrossbuck { get; init; }
    public bool MastGate { get; init; }
    public string Flashers { get; init; } = "";
    public bool Cantilever { get; init; }
    public bool CantileverCrossbuck { get; init; }
    public string PoleFlashers { get; init; } = "";
    public string ArmFlashers { get; init; } = "";
    public bool Swap { get; init; }

    /// How far each of a crossing's masts and cantilevers is moved from where it stands of itself (Crossings.DeviceAt), metres along
    /// its road (the way it runs) and to its left: two numbers for each, in the order Crossings.DeviceOf numbers them; none, none moved.
    public double[] Moves { get; init; } = [];

    /// A crossing's signal house or relay case (its model in Content/Meshes/Signals, Crossings.HouseKinds), standing of itself beside
    /// its first mast (Crossings: its fifth device, moved as the rest); none, none.
    public string House { get; init; } = "";

    /// Where a crossing's approach circuits start (CrossingCircuits), out along the tracks it crosses: each a place on the track (the
    /// route's metres, x then z), found on the track again however it's re-laid; none, each where it'd stand of itself.
    public double[] Circuits { get; init; } = [];

    /// A railway sign's text (SignMeshes: its lines, one under the next, as its model lays them): a milepost's prefix over its number, a
    /// station's or a track's name, a speed. None, none shown.
    public string Text { get; init; } = "";

    /// A derail's: flopped over off its rail as the route's opened (else on it). A men at work sign's: down (else up).
    public bool StartsOff { get; init; }

    public bool ByTrack => Offset > 0.0;
}

/// The route's objects, kept with its track: streamed, saved and undone with it, a tile's objects in their own file.
///
///   <Objects Region="Midwest" Tile="Tile_+0500_+0217" Version="1">
///     <Object Id="1" Kind="Pole" Model="pole_telecom" Position="1834512.204 31.250 512334.870" Heading="74.0" Offset="5.00" Wires="2" />
///     <Object Id="2" Kind="Structure" Model="jr_town_house_17" Position="…" Heading="180.0" />   (a building: BuildingMeshes', by name)
///     <Object Id="9" Kind="Structure" Model="rw_prop_semi" Options="Color:Blue Trailer:Box" Position="…" Heading="180.0" />   (one with options:
///                                                                             ModelKinds; those that aren't its usual ones)
///     <Object Id="5" Kind="Sign" Model="Stop Sign" Position="…" Heading="90.0" />   (a road sign: SignMeshes' pack, by name)
///     <Object Id="7" Kind="Sign" Model="Milepost" Position="…" Heading="74.0" Offset="3.50" Text="QA&#xA;349" />   (a railway sign by the
///                                                                             track: its text, a line to each line of it)
///     <Object Id="6" Kind="Bridge" Model="bridge" Position="…" Heading="0.0" End="1834600.000 512400.000" Piers="0.3300 0.6700" />
///         (DeckMaterial, PierMaterial, SteelMaterial: what it's made of, where set)
///                                                                             (a bridge's ends and piers, set by hand)
///     <Object Id="3" Kind="SignalBridge" Model="bridge" Position="…" Heading="74.0" Span="18.40" />
///     <Object Id="8" Kind="SignalHouse" Model="house_8x12" Position="…" Heading="74.0" />   (a signal house or relay case, or a house's
///                                                                             propane tank (propane_tank): its model in Content/Meshes/Signals,
///                                                                             its door facing the way it's set)
///     <Object Id="4" Kind="Crossing" Model="crossing" Position="…" Heading="12.0" Approach="30.48" Preset="Collector" Surface="Concrete" MastCrossbuck="true" MastGate="true" Flashers="Facing" Cantilever="false"
///             Circuits="1834100.000 512300.000 1835200.000 512900.000" />   (where its approach circuits start, set by hand)
///     <Object Id="10" Kind="Derail" Model="rw_prop_derail_left" Position="…" Heading="74.0" Off="true" />   (a derail on the rail to the left of
///                                                                             the way it faces; Off, flopped over to start with)
///     <Object Id="11" Kind="WorkSign" Model="work_sign" Position="…" Heading="74.0" />   (a men at work sign on a tie, its front the way
///                                                                             it faces; Off, down to start with)
///   </Objects>
public sealed partial class TrackNetwork
{
    private readonly Dictionary<int, RouteObject> _objects = [];
    private readonly Dictionary<Tile, Dictionary<int, RouteObject>> _tileObjects = [];

    /// How much further than its offset a light or pole looks for its track again when the track by it's laid again, metres.
    private const double FollowReach = 10.0;

    public IReadOnlyDictionary<int, RouteObject> Objects => _objects;

    /// The objects filed in each tile taken in.
    public IReadOnlyDictionary<Tile, Dictionary<int, RouteObject>> TileObjects => _tileObjects;

    /// Goes up whenever a road sign comes or goes (or moves): what the roads' stop lines are painted by (RoadMeshes.StopSigned).
    public int SignsVersion { get; private set; }

    /// Goes up whenever any object comes or goes (or moves): what draws them is told by it. Only a grade crossing or a bridge changes the
    /// track's Version too (they shape the ground and lie on the track: ShapesGround); a pole, a light, a sign or a building doesn't, so
    /// moving one lays nothing else out again.
    public int ObjectsVersion { get; private set; }

    /// Whether an object shapes the ground or lies on the track: a grade crossing's road, a bridge's deck.
    public static bool ShapesGround(RouteObject routeObject) => routeObject.Kind is ObjectKind.Crossing or ObjectKind.Bridge or ObjectKind.Tunnel;

    private void ObjectChanged(RouteObject routeObject)
    {
        ObjectsVersion++;
        Changed.Touch(routeObject.Tile);
        if (ShapesGround(routeObject))
            Bump();
        if (routeObject.Kind == ObjectKind.SignalBridge)
            PadChanged(routeObject.Tile);
        if (routeObject.Kind == ObjectKind.Sign)
            SignsVersion++;
        if (routeObject.Kind == ObjectKind.Derail)
            DerailsVersion++;
        if (routeObject.Kind == ObjectKind.WorkSign)
            WorkSignsVersion++;
    }

    private void AttachObject(RouteObject routeObject)
    {
        ObjectChanged(routeObject);
        _objects[routeObject.Id] = routeObject;
        if (!_tileObjects.TryGetValue(routeObject.Tile, out var inTile))
            _tileObjects[routeObject.Tile] = inTile = [];
        inTile[routeObject.Id] = routeObject;
        if (routeObject.Kind == ObjectKind.Derail)
            _derails[routeObject.Id] = routeObject;
        if (routeObject.Kind == ObjectKind.WorkSign)
            _workSigns[routeObject.Id] = routeObject;
    }

    private void DetachObject(RouteObject routeObject)
    {
        ObjectChanged(routeObject);
        if (_objects.TryGetValue(routeObject.Id, out var known) && ReferenceEquals(known, routeObject))
            _objects.Remove(routeObject.Id);
        if (_derails.TryGetValue(routeObject.Id, out var derail) && ReferenceEquals(derail, routeObject))
            _derails.Remove(routeObject.Id);
        if (_workSigns.TryGetValue(routeObject.Id, out var sign) && ReferenceEquals(sign, routeObject))
            _workSigns.Remove(routeObject.Id);
        if (_tileObjects.TryGetValue(routeObject.Tile, out var inTile) && inTile.TryGetValue(routeObject.Id, out var there) && ReferenceEquals(there, routeObject))
            inTile.Remove(routeObject.Id);
    }

    public void AddObject(RouteObject routeObject)
    {
        AttachObject(routeObject);
        _change?.AddedObjects.Add(routeObject);
    }

    public void RemoveObject(RouteObject routeObject)
    {
        DetachObject(routeObject);
        if (_change is { } change && change.AddedObjects.RemoveAll(o => ReferenceEquals(o, routeObject)) == 0)
            change.RemovedObjects.Add(routeObject);
    }

    /// An object's record changed (moved, turned), as part of the change being made; a building's own track with it.
    public void Replace(RouteObject routeObject, RouteObject changed)
    {
        Follow(routeObject, changed);
        RemoveObject(routeObject);
        AddObject(changed);
    }

    /// An object put down, as part of the change being made (its id and tile given here). The object.
    public RouteObject PlaceObject(RouteObject routeObject)
    {
        var placed = routeObject with { Id = _nextObjectId++, Tile = Tiles.Under((routeObject.X, routeObject.Z)) };
        AddObject(placed);
        return placed;
    }

    /// An object taken away, as part of the change being made: a building's own track and poles, and a pole's spans with it (those kept by the poles round it), and a signal
    /// bridge's signals put on masts of their own.
    public void DeleteObject(RouteObject routeObject)
    {
        if (routeObject.Kind == ObjectKind.Structure)
        {
            TakeUpOwn(TrackOf(routeObject));
            foreach (var pole in PolesOf(routeObject))
                DeleteObject(pole);
        }

        RemoveObject(routeObject);
        if (routeObject.Kind == ObjectKind.SignalBridge)
            foreach (var signal in _signals.Values.Where(s => s.Bridge == routeObject.Id).ToList())
                Replace(signal, signal with { Bridge = 0 });
        if (routeObject.Kind != ObjectKind.Pole)
            return;
        foreach (var other in ObjectsAround(routeObject.Tile).Where(o => o.Wires.Contains(routeObject.Id)).ToList())
            Replace(other, other with { Wires = [.. other.Wires.Where(id => id != routeObject.Id)] });
    }

    /// The objects filed in a tile and the eight round it.
    public IEnumerable<RouteObject> ObjectsAround(Tile tile)
    {
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_tileObjects.TryGetValue(new Tile(tile.I + di, tile.J + dj), out var inTile))
                    foreach (var o in inTile.Values)
                        yield return o;
    }

    /// Whether two poles can be wired together: poles (of any models), not the same one, not wired already.
    public bool CanWire(RouteObject a, RouteObject b) => a.Kind == ObjectKind.Pole && b.Kind == ObjectKind.Pole && a.Id != b.Id && !Wired(a, b);

    /// Whether two poles have a span between them.
    public static bool Wired(RouteObject a, RouteObject b) => a.Wires.Contains(b.Id) || b.Wires.Contains(a.Id);

    /// A span strung from one pole to another, as part of the change being made (kept by the first). The first pole as it is now.
    public RouteObject Wire(RouteObject keeper, RouteObject to)
    {
        var now = keeper with { Wires = [.. keeper.Wires, to.Id] };
        Replace(keeper, now);
        return now;
    }

    /// The span between two poles taken down, as part of the change being made.
    public void Unwire(RouteObject a, RouteObject b)
    {
        if (a.Wires.Contains(b.Id))
            Replace(a, a with { Wires = [.. a.Wires.Where(id => id != b.Id)] });
        if (b.Wires.Contains(a.Id))
            Replace(b, b with { Wires = [.. b.Wires.Where(id => id != a.Id)] });
    }

    /// The spans the poles filed in some tiles keep, to poles taken in: the pole that keeps each, the other.
    public IEnumerable<(RouteObject From, RouteObject To)> Spans(IEnumerable<Tile> tiles)
    {
        foreach (var tile in tiles)
            if (_tileObjects.TryGetValue(tile, out var filed))
                foreach (var o in filed.Values)
                    foreach (var id in o.Wires)
                        if (_objects.TryGetValue(id, out var to))
                            yield return (o, to);
    }

    /// The way a light, pole or sign by a track faces, standing to one side of it, the track going a way there: a pole along the track
    /// (its wires running with it), a light towards it (its arm reaching over); a sign towards it or along it, as its model says
    /// (SignMeshes.FacesTrack), along it the way of the two nearer the way it faces now (heading).
    public static double FacingBy(ObjectKind kind, string model, double heading, (double X, double Z) way, bool left)
    {
        if (kind == ObjectKind.Pole)
            return BearingOf(way);
        if (kind == ObjectKind.Sign && !SignMeshes.FacesTrack(model))
        {
            var bearing = BearingOf(way);
            var off = Math.Abs(((heading - bearing) % 360.0 + 540.0) % 360.0 - 180.0);
            return off <= 90.0 ? bearing : (bearing + 180.0) % 360.0;
        }

        var (x, z) = JunctionGeometry.LeftOf(way);
        return left ? BearingOf((-x, -z)) : BearingOf((x, z));
    }

    /// Which way a light or pole faces once the track by it goes another way (either way along it): turned as much as the track, so it
    /// keeps whatever angle to it it was set at.
    private static double TurnedWith(double heading, (double X, double Z) was, (double X, double Z) way)
    {
        if (was.X * way.X + was.Z * way.Z < 0.0)
            way = (-way.X, -way.Z);
        return ((heading + BearingOf(way) - BearingOf(was)) % 360.0 + 360.0) % 360.0;
    }

    /// The track a light or pole stands beside: the nearest segment (within its offset and FollowReach), how far along it, the way it
    /// goes there, and whether the object's on its left. Null for one that's free, or that's lost its track.
    public (TrackSegment Segment, double T, (double X, double Z) Way, bool Left)? TrackBeside(RouteObject routeObject)
    {
        if (!routeObject.ByTrack)
            return null;
        var at = (routeObject.X, routeObject.Z);
        if (SegmentsNear(at, routeObject.Offset + FollowReach).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(at);
        var (foot, way) = (segment.Part.At(t), segment.Part.DirectionAt(t));
        var left = JunctionGeometry.LeftOf(way);
        return (segment, t, way, (at.X - foot.X) * left.X + (at.Z - foot.Z) * left.Z >= 0.0);
    }

    /// A light or pole slid so far along the track it stands beside (plus: the way the track goes there; minus: back), round its curves
    /// and through its junctions' straight on: on the same side, as far off, at the same angle to it. Null if it's free, or the track ends
    /// first.
    public RouteObject? SlidAlong(RouteObject routeObject, double distance)
    {
        if (TrackBeside(routeObject) is not { } beside || Along(beside.Segment, beside.T, distance >= 0.0, Math.Abs(distance)) is not { } place)
            return null;
        (double X, double Z) travel = distance >= 0.0 ? beside.Way : (-beside.Way.X, -beside.Way.Z);
        var way = place.Segment.Part.DirectionAt(place.Segment.Part.NearestShare(place.At));
        if (way.X * travel.X + way.Z * travel.Z < 0.0)
            way = (-way.X, -way.Z);
        var onLeft = distance >= 0.0 ? beside.Left : !beside.Left;
        var side = JunctionGeometry.LeftOf(way);
        var k = onLeft ? routeObject.Offset : -routeObject.Offset;
        var (x, z) = (place.At.X + side.X * k, place.At.Z + side.Z * k);
        var heading = routeObject.Kind is ObjectKind.Pole or ObjectKind.Light
            ? TurnedWith(routeObject.Heading, travel, way)
            : FacingBy(routeObject.Kind, routeObject.Model, routeObject.Heading, way, onLeft);
        return routeObject with { X = x, Z = z, Heading = heading, Tile = Tiles.Under((x, z)) };
    }

    /// Before a change is saved: every light or pole by track it took away put back beside the track there now (the nearest within
    /// its offset and FollowReach; its side kept, facing as it should), or taken away too if there's none.
    private void FollowTrack(TrackChange change)
    {
        var moved = new HashSet<RouteObject>(ReferenceEqualityComparer.Instance);
        foreach (var gone in change.Removed)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    if (!_tileObjects.TryGetValue(new Tile(gone.Tile.I + di, gone.Tile.J + dj), out var inTile))
                        continue;
                    foreach (var routeObject in inTile.Values)
                        if (routeObject.ByTrack && gone.Part.DistanceTo((routeObject.X, routeObject.Z)) < routeObject.Offset + FollowReach
                            || routeObject.Kind is ObjectKind.Derail or ObjectKind.WorkSign && gone.Part.DistanceTo((routeObject.X, routeObject.Z)) < DerailOn)
                            moved.Add(routeObject);
                }

        // (Each as it is by now: a pole taken away before it may have changed the spans of those after.)
        foreach (var listed in moved.Cast<RouteObject>().ToList())
        {
            if (!_objects.TryGetValue(listed.Id, out var routeObject))
                continue;
            if (routeObject.Kind is ObjectKind.Derail or ObjectKind.WorkSign)
            {
                if ((routeObject.Kind == ObjectKind.Derail ? DerailAgain(routeObject) : WorkSignAgain(routeObject)) is not { } again)
                    DeleteObject(routeObject);
                else if (again.Model != routeObject.Model || Math.Abs(again.X - routeObject.X) + Math.Abs(again.Z - routeObject.Z) > 0.01
                         || Math.Abs(again.Heading - routeObject.Heading) > 0.05)
                    Replace(routeObject, again);
                continue;
            }

            var at = (routeObject.X, routeObject.Z);
            if (SegmentsNear(at, routeObject.Offset + FollowReach).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            {
                DeleteObject(routeObject);
                continue;
            }

            var t = segment.Part.NearestShare(at);
            var (foot, way) = (segment.Part.At(t), segment.Part.DirectionAt(t));
            var left = JunctionGeometry.LeftOf(way);
            var onLeft = (at.X - foot.X) * left.X + (at.Z - foot.Z) * left.Z >= 0.0;
            var k = onLeft ? routeObject.Offset : -routeObject.Offset;
            var (x, z) = (foot.X + left.X * k, foot.Z + left.Z * k);
            var heading = FacingBy(routeObject.Kind, routeObject.Model, routeObject.Heading, way, onLeft);
            // (A light or pole at the angle to the track it had: by the track that was nearest it, if that's gone.)
            if (routeObject.Kind is ObjectKind.Pole or ObjectKind.Light)
                heading = change.Removed.MinBy(s => s.Part.DistanceTo(at)) is { } old && (change.Added.Contains(segment) || old.Part.DistanceTo(at) < segment.Part.DistanceTo(at))
                    ? TurnedWith(routeObject.Heading, old.Part.DirectionAt(old.Part.NearestShare(at)), way)
                    : routeObject.Heading;
            if (Math.Abs(x - routeObject.X) + Math.Abs(z - routeObject.Z) > 0.01 || Math.Abs(heading - routeObject.Heading) > 0.05)
                Replace(routeObject, routeObject with { X = x, Z = z, Heading = heading, Tile = Tiles.Under((x, z)) });
        }
    }

    // --- Their files. ---

    /// A tile's objects file read. Positions to the route's metres (x east, z south).
    private static List<RouteObject> ReadObjects(Tile tile, string file)
    {
        var c = CultureInfo.InvariantCulture;
        var objects = new List<RouteObject>();
        foreach (var e in XDocument.Load(file).Root!.Elements("Object"))
        {
            var p = ((string)e.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            var (mast, cantilever) = CrossingPartsOf(e);
            var end = ((string?)e.Attribute("End"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            objects.Add(ModelKinds.Now(new RouteObject
            {
                Id = (int)e.Attribute("Id")!,
                Tile = tile,
                Kind = Enum.Parse<ObjectKind>((string)e.Attribute("Kind")!),
                Model = (string?)e.Attribute("Model") ?? "",
                Options = (string?)e.Attribute("Options") ?? "",
                X = p[0], Y = p[1], Z = -p[2],
                Heading = (double?)e.Attribute("Heading") ?? 0.0,
                Offset = (double?)e.Attribute("Offset") ?? 0.0,
                Wires = ((string?)e.Attribute("Wires") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, c)).ToArray(),
                Building = (int?)e.Attribute("Building") ?? 0,
                Span = (double?)e.Attribute("Span") ?? 0.0,
                Leg = (int?)e.Attribute("Leg") ?? 0,
                EndX = end?[0] ?? 0.0,
                EndZ = end is null ? 0.0 : -end[1],
                Piers = (string?)e.Attribute("Piers") is { } piers ? [.. piers.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c))] : null,
                Type = Enum.TryParse<BridgeType>((string?)e.Attribute("Type"), out var type) ? type : BridgeType.Girder,
                Tracks = (int?)e.Attribute("Tracks") ?? 0,
                Spacing = (double?)e.Attribute("Spacing") ?? 0.0,
                DeckMaterial = (string?)e.Attribute("DeckMaterial"), PierMaterial = (string?)e.Attribute("PierMaterial"),
                SteelMaterial = (string?)e.Attribute("SteelMaterial"),
                Bore = Enum.TryParse<TunnelType>((string?)e.Attribute("Bore"), out var bore) ? bore : TunnelType.Bored,
                Skew = (string?)e.Attribute("Skew") is { } skew ? double.Parse(skew.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], c) : 0.0,
                EndSkew = (string?)e.Attribute("Skew") is { } endSkew && endSkew.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } both
                    ? double.Parse(both[1], c) : 0.0,
                Approach = (double?)e.Attribute("Approach") ?? 0.0,
                Island = (bool?)e.Attribute("Island") ?? false,
                RoadSurface = (string?)e.Attribute("Road") ?? "",
                Preset = Enum.TryParse<RoadType>((string?)e.Attribute("Preset"), out var preset) ? preset
                    : RoadSection.CrossableNear((double?)e.Attribute("Width") ?? 7.3),
                Surface = (string?)e.Attribute("Surface") ?? "",
                Condition = Enum.TryParse<RoadCondition>((string?)e.Attribute("Condition"), out var condition) ? condition : RoadCondition.Usual,
                Pads = ((string?)e.Attribute("Pads") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
                MastCrossbuck = mast.Crossbuck,
                MastGate = mast.Gate,
                Flashers = mast.Flashers,
                Cantilever = cantilever.On,
                CantileverCrossbuck = cantilever.Crossbuck,
                PoleFlashers = cantilever.Pole,
                ArmFlashers = cantilever.Arm,
                Swap = (bool?)e.Attribute("Swap") ?? false,
                House = (string?)e.Attribute("House") ?? "",
                Moves = ((string?)e.Attribute("Moves") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray(),
                Text = (string?)e.Attribute("Text") ?? "",
                StartsOff = (bool?)e.Attribute("Off") ?? false,
                Circuits = [.. ((string?)e.Attribute("Circuits") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((v, k) => k % 2 == 1 ? -double.Parse(v, c) : double.Parse(v, c))],
            }));
        }

        return objects;
    }

    /// A crossing's masts' and cantilever's parts as saved; or, saved before they were chosen part by part, from what it had then: its
    /// Masts (None, Crossbuck, Flashers, FlashersGate, Gate) and its Cantilever's flashers (None, Both, Facing, Away); or, before that,
    /// what warned of it (Warning: Gates, Flashers, or Cantilever, the cantilever with gated masts).
    private static ((bool Crossbuck, bool Gate, string Flashers) Mast, (bool On, bool Crossbuck, string Pole, string Arm) Cantilever) CrossingPartsOf(XElement e)
    {
        var warning = (string?)e.Attribute("Warning");
        var flashers = (string?)e.Attribute("Flashers") ?? "Facing";
        (bool, bool, string) mast;
        if (e.Attribute("MastCrossbuck") is { } crossbuck)
            mast = ((bool)crossbuck, (bool?)e.Attribute("MastGate") ?? false, flashers);
        else
        {
            var masts = (string?)e.Attribute("Masts") ?? (warning == "Flashers" ? "Flashers" : "FlashersGate");
            mast = (masts != "None", masts is "FlashersGate" or "Gate", masts is "Flashers" or "FlashersGate" ? flashers : "None");
        }

        var said = (string?)e.Attribute("Cantilever") ?? (warning == "Cantilever" ? "Both" : "None");
        (bool, bool, string, string) cantilever = bool.TryParse(said, out var on)
            ? (on, (bool?)e.Attribute("CantileverCrossbuck") ?? true, (string?)e.Attribute("PoleFlashers") ?? "Both", (string?)e.Attribute("ArmFlashers") ?? "Both")
            : (said is "Both" or "Facing" or "Away", true, said is "None" ? "Both" : said, said is "None" ? "Both" : said);
        return (mast, cantilever);
    }

    /// A tile's objects files written again with the objects filed in it, in the background: its bridges in its Bridges file, its tunnels
    /// in its Tunnels file, the rest in its Objects file (each not where it has none and never had). A bridge read from an Objects file
    /// (saved before bridges had their own) goes to the Bridges file then.
    private void SaveObjects(Tile tile)
    {
        if (_unreadable.Contains(tile))
            return;
        var all = _tileObjects.TryGetValue(tile, out var inTile) ? inTile.Values.OrderBy(o => o.Id).ToList() : [];
        SaveObjects(tile, [.. all.Where(o => o.Kind is not (ObjectKind.Bridge or ObjectKind.Tunnel))], "Objects", ObjectFolderName, _objectFiles);
        SaveObjects(tile, [.. all.Where(o => o.Kind == ObjectKind.Bridge)], "Bridges", BridgeFolderName, _bridgeFiles);
        SaveObjects(tile, [.. all.Where(o => o.Kind == ObjectKind.Tunnel)], "Tunnels", TunnelFolderName, _tunnelFiles);
    }

    private void SaveObjects(Tile tile, List<RouteObject> objects, string root, string folder, Dictionary<Tile, string> files)
    {
        if (objects.Count == 0 && !files.ContainsKey(tile))
            return;
        var c = CultureInfo.InvariantCulture;
        // (Its text made as it's written, in the background: the objects are records, never changed in place.)
        var region = RegionOf(tile);
        string Text()
        {
            var text = new StringBuilder();
            text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<{root} Region=\"{System.Security.SecurityElement.Escape(region)}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"1\">\r\n");
            foreach (var o in objects)
            {
                text.Append(c, $"  <Object Id=\"{o.Id}\" Kind=\"{o.Kind}\" Model=\"{System.Security.SecurityElement.Escape(o.Model)}\"");
                if (o.Options.Length > 0)
                    text.Append($" Options=\"{System.Security.SecurityElement.Escape(o.Options)}\"");
                text.Append(c, $" Position=\"{o.X:0.000} {o.Y:0.000} {-o.Z:0.000}\"");
                text.Append(c, $" Heading=\"{o.Heading:0.0####}\"");
                if (o.ByTrack)
                    text.Append(c, $" Offset=\"{o.Offset:0.00}\"");
                if (o.Span > 0.0)
                    text.Append(c, $" Span=\"{o.Span:0.00}\"");
                if (o.Leg != 0)
                    text.Append(c, $" Leg=\"{o.Leg}\"");
                if (o.StartsOff)
                    text.Append(" Off=\"true\"");
                if (o.Wires.Length > 0)
                    text.Append(c, $" Wires=\"{string.Join(' ', o.Wires)}\"");
                if (o.Building != 0)
                    text.Append(c, $" Building=\"{o.Building}\"");
                if (o.Text.Length > 0)
                    text.Append($" Text=\"{System.Security.SecurityElement.Escape(o.Text).Replace("\n", "&#xA;")}\"");
                if (o.Kind is ObjectKind.Bridge or ObjectKind.Tunnel)
                    text.Append(c, $" End=\"{o.EndX:0.000} {-o.EndZ:0.000}\"");
                if (o.Kind == ObjectKind.Bridge)
                {
                    if (o.Piers is { } piers)
                        text.Append(c, $" Piers=\"{string.Join(' ', piers.Select(p => p.ToString("0.0000", c)))}\"");
                    if (o.Type != BridgeType.Girder)
                        text.Append($" Type=\"{o.Type}\"");
                    if (o.Tracks > 0)
                        text.Append(c, $" Tracks=\"{o.Tracks}\" Spacing=\"{o.Spacing:0.000}\"");
                    foreach (var (attribute, value) in (ReadOnlySpan<(string, string?)>)[("DeckMaterial", o.DeckMaterial), ("PierMaterial", o.PierMaterial),
                        ("SteelMaterial", o.SteelMaterial)])
                        if (value is not null)
                            text.Append($" {attribute}=\"{System.Security.SecurityElement.Escape(value)}\"");
                }
                if (o.Kind == ObjectKind.Tunnel && o.Bore != TunnelType.Bored)
                    text.Append($" Bore=\"{o.Bore}\"");
                if (o.Kind == ObjectKind.Tunnel && (o.Skew != 0.0 || o.EndSkew != 0.0))
                    text.Append(c, $" Skew=\"{o.Skew:0.00} {o.EndSkew:0.00}\"");
                if (o.Kind == ObjectKind.Crossing)
                {
                    text.Append(c, $" Approach=\"{o.Approach:0.00}\"");
                    if (o.Island)
                        text.Append(" Island=\"true\"");
                    text.Append($" Preset=\"{o.Preset}\"");
                    if (o.RoadSurface is not ("" or "Asphalt"))
                        text.Append($" Road=\"{System.Security.SecurityElement.Escape(o.RoadSurface)}\"");
                    text.Append($" Surface=\"{System.Security.SecurityElement.Escape(o.Surface)}\"");
                    if (o.Condition != RoadCondition.Usual)
                        text.Append($" Condition=\"{o.Condition}\"");
                    if (o.Pads.Length > 0)
                        text.Append($" Pads=\"{System.Security.SecurityElement.Escape(string.Join(' ', o.Pads))}\"");
                    text.Append($" MastCrossbuck=\"{(o.MastCrossbuck ? "true" : "false")}\" MastGate=\"{(o.MastGate ? "true" : "false")}\"");
                    text.Append($" Flashers=\"{System.Security.SecurityElement.Escape(o.Flashers)}\" Cantilever=\"{(o.Cantilever ? "true" : "false")}\"");
                    if (o.Cantilever)
                    {
                        text.Append($" CantileverCrossbuck=\"{(o.CantileverCrossbuck ? "true" : "false")}\"");
                        text.Append($" PoleFlashers=\"{System.Security.SecurityElement.Escape(o.PoleFlashers)}\" ArmFlashers=\"{System.Security.SecurityElement.Escape(o.ArmFlashers)}\"");
                    }
                    if (o.Swap)
                        text.Append(" Swap=\"true\"");
                    if (o.House.Length > 0)
                        text.Append($" House=\"{System.Security.SecurityElement.Escape(o.House)}\"");
                    if (o.Moves.Any(m => m != 0.0))
                        text.Append(c, $" Moves=\"{string.Join(' ', o.Moves.Select(m => m.ToString("0.00", c)))}\"");
                    if (o.Circuits.Length >= 2)
                        text.Append(c, $" Circuits=\"{string.Join(' ', o.Circuits.Select((v, k) => (k % 2 == 1 ? -v : v).ToString("0.000", c)))}\"");
                }
                text.Append(" />\r\n");
            }

            text.Append($"</{root}>\r\n");
            return text.ToString();
        }

        var file = FileOf(tile, folder);
        files[tile] = file;
        _loadedTiles.Add(tile);
        _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
        Write(file, Text, tile);
    }
}
