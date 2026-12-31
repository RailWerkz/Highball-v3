using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using static Highball.World.TrackNetwork;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Junctions over the 3D view. On the Junctions page, the junction chosen is worked out where the pointer is and drawn there, a
/// ghost, until a click places it: a turnout at the free end nearest the pointer, or else on the straight nearest it, its reverse
/// route to the side the pointer's on, on a straight facing away from the camera (F turns it round); a wye at the free end nearest
/// the pointer; a crossover (or a double) from the straight or curve nearest the pointer to the one beside it the pointer's towards, its
/// middle by the pointer; a diamond where two tracks cross by the pointer, at the angle they cross.
///
/// Every junction's marked: its points as diamonds (the side each one's stand is on a dot), a diamond's crossing as a ring, and the
/// route it's set to drawn brighter. In Edit, a click on a junction's points or its track (or a node on it) selects it; its details are on the Edit page,
/// where its number and hand lay it again, its stand and route just change it; its arrow slides it along its track; Delete takes it
/// away, the track as it was before it. Each is one change to undo.
public sealed partial class EditorScreen
{
    /// The junctions worked out at the pointer this frame (a diamond with those going with it; DiamondGroup), whether they're too
    /// close to place (TrackNetwork.TooClose), and whether they're turned round (Junction.Flip).
    private List<JunctionPlan> _junctionPlans = [];
    private bool _tooClose;

    /// Why the turnout at the pointer can't go there, where it's the track's shape (a spiral, too sharp a curve): said on a click.
    private string? _junctionWhy;
    private bool _junctionFlipped;

    /// Laying a connection (turnouts on two crossing tracks, a curve between): whether it's what's chosen; the first track picked and
    /// the place on it, till the second's clicked; and the connection worked out to the pointer.
    private bool _connection;
    private (TrackSegment Segment, (double X, double Z) At)? _connectionFrom;
    private ConnectionPlan? _connectionPlan;

    /// Laying a turnout to a track (its branch To track): the place on the ladder's lead and the yard track's free end picked so far
    /// (either first), and the turnout worked out to the pointer.
    private (TrackSegment Segment, (double X, double Z) At)? _toTrackSpot;
    private TrackNode? _toTrackEnd;
    private ToTrackPlan? _toTrackPlan;

    /// Whether a turnout's being laid to a track.
    private bool ToTracking => _junction == JunctionKind.Turnout && !_connection && _turnoutToTrack;

    private TrackJunction? _selectedJunction;

    /// The selected turnout's spacing on the Edit page, and whether its slider's held.
    private float _editSpacing;
    private bool _spacingHeld;

    /// The junctions in tiles on screen this frame.
    private readonly List<TrackJunction> _visibleJunctions = [];

    /// The selected junction being slid along its track: the way, and how far, and where along it the arrow was taken.
    private bool _sliding;
    private (double X, double Z) _slideWay, _slideFrom;
    private double _slideBy, _slideGrab;

    /// How near the pointer has to be to track, on screen, to place a junction on it.
    private const float JunctionPickPixels = 40f;

    private static readonly Rgba JunctionColor = Rgba.Hex(0xF08C3A), SetColor = Rgba.Hex(0xFFD58A);

    private static Hand Opposite(Hand hand) => hand == Hand.Left ? Hand.Right : Hand.Left;

    /// How far beside the track a turnout placed brings its reverse route (nothing: Angled).
    private double LaySpacing => _turnoutParallel && !_turnoutToTrack ? _turnoutSpacing : 0.0;

    /// The height a node's laid at, at a place (the route's metres): the height of track already laid within TrackNetwork.NearTrack
    /// of it, so track beside track lies level with it; else the ground's, as it lies under the trackbed (the ground the track's own
    /// bed has raised or cut left out, so laying beside it doesn't take the bed's slopes).
    private Func<double, double, double> HeightAt(TerrainSource source) => (x, z) =>
    {
        if (_world.Track.TrackHeightNear((x, z)) is { } track)
            return track;
        var (wx, wz) = source.FromRoute((x, z));
        return source.GroundAt(wx, wz);
    };

    /// The height an object's laid at moved to a place, as HeightAt: not its own track's, for a building with some.
    private double HeightFor(RouteObject o, TerrainSource source, (double X, double Z) at)
    {
        var (wx, wz) = source.FromRoute(at);
        return _world.Track.TrackHeightNear(at, building: o.Kind == ObjectKind.Structure ? o.Id : 0) ?? source.GroundAt(wx, wz);
    }

    /// The way the camera faces over the ground (with the way up the screen, so looking straight down still has one).
    private (double X, double Z) Facing()
    {
        var (f, u) = (_camera.Forward, _camera.Up);
        var (x, z) = ((double)f.X + u.X, (double)f.Z + u.Z);
        var length = Math.Sqrt(x * x + z * z);
        return length < 1e-6 ? (1.0, 0.0) : (x / length, z / length);
    }

    /// Whether the selected junction is still there as it was (undone, redone or taken away, it isn't).
    private bool JunctionKept() =>
        _selectedJunction is { } j && _world.Track.Junctions.TryGetValue(j.Id, out var known) && ReferenceEquals(known, j);

    // --- Placing. ---

    /// Once a frame on the Junctions page: the junctions worked out at the pointer; F turns them round; a click places them, as one
    /// change (not if they're too close).
    private void JunctionInput(bool over, TerrainSource source)
    {
        if (_connection)
        {
            ConnectionInput(over, source);
            return;
        }

        (_connectionFrom, _connectionPlan) = (null, null);
        if (ToTracking)
        {
            ToTrackInput(over, source);
            return;
        }

        (_toTrackSpot, _toTrackEnd, _toTrackPlan) = (null, null, null);
        var io = ImGui.GetIO();
        if (!io.WantTextInput && Bindings.Pressed("Junction.Flip"))
            _junctionFlipped = !_junctionFlipped;
        _junctionWhy = null;
        var plan = over && !_fly.Looking ? PlanAtPointer(source) : null;
        _junctionPlans = plan is null ? [] : plan.Kind == JunctionKind.Diamond ? _world.Track.DiamondGroup(plan) : [plan];
        _tooClose = plan is { Kind: JunctionKind.Diamond } && _world.Track.TooClose(_junctionPlans);
        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        if (_junctionPlans.Count == 0)
        {
            if (_junctionWhy is { } why)
                Say($"Turnout not placed: {why}", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        if (_tooClose)
        {
            Say("Diamond not placed: too close to another junction", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }
        BeginChange();
        PlaceFilled(() =>
        {
            foreach (var each in _junctionPlans)
                _world.Track.Place(each with { Controlled = _layControlled }, HeightAt(source));
        });
        EndChange();
        _junctionPlans = [];
    }

    /// Once a frame laying a connection: a click on a straight picks its first track; the connection from there to the straight at the
    /// pointer worked out as it moves (its turnouts' numbers as fit), and placed with a second click, as one change; Escape, Delete or
    /// Backspace lets go of the first.
    private void ConnectionInput(bool over, TerrainSource source)
    {
        if (!ImGui.GetIO().WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ImGui.IsKeyPressed(ImGuiKey.Delete, false) ||
                ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) && _connectionFrom is not null)
        {
            _connectionFrom = null;
            Sfx.Back();
        }

        if (_connectionFrom is { } held && !_world.Track.Segments.ContainsKey(held.Segment.Id))
            _connectionFrom = null;
        var at = over && !_fly.Looking ? StraightAtPointer(source) : null;
        _connectionPlan = _connectionFrom is { } first && at is { } second && second.Segment != first.Segment
            ? _world.Track.PlanConnection(first.Segment, first.At, second.Segment, second.At, _standOpposite, _layControlled)
            : null;
        (_junctionPlans, _tooClose) = (_connectionPlan is { } plan ? [plan.First, plan.Second] : [], false);
        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || at is null)
            return;
        if (_connectionFrom is null)
        {
            _connectionFrom = at;
            return;
        }

        if (_connectionPlan is not { } laid)
            return;
        BeginChange();
        PlaceFilled(() => _world.Track.PlaceConnection(laid, HeightAt(source)));
        EndChange();
        (_junctionPlans, _connectionFrom, _connectionPlan) = ([], null, null);
    }

    /// Once a frame laying a turnout to a track: a click on a straight picks the place on the ladder's lead, a click by a free end picks
    /// the yard track's, either first; with one picked, the turnout from that place to that end is worked out to the pointer (the
    /// number that fits the yard track's angle best, its curve meeting the end in line with its track), and placed with the other click,
    /// as one change. Escape, Delete or Backspace lets go of what's picked.
    private void ToTrackInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ImGui.IsKeyPressed(ImGuiKey.Delete, false) ||
                ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) && (_toTrackSpot is not null || _toTrackEnd is not null))
        {
            (_toTrackSpot, _toTrackEnd) = (null, null);
            Sfx.Back();
        }

        if (_toTrackSpot is { } held && !_world.Track.Segments.ContainsKey(held.Segment.Id))
            _toTrackSpot = null;
        if (_toTrackEnd is { } kept && (!_world.Track.Nodes.ContainsKey(kept.Id) || !TakesTrack(kept)))
            _toTrackEnd = null;

        // (What the pointer would pick: a free end, if the end isn't picked yet and one's near; else the straight under it.)
        TrackNode? end = null;
        (TrackSegment Segment, (double X, double Z) At)? spot = null;
        if (over && !_fly.Looking)
        {
            if (_toTrackEnd is null)
                end = NearestNode(io.MousePos, TakesTrack);
            if (end is null && _toTrackSpot is null)
                spot = StraightAtPointer(source, curves: true);
        }

        _toTrackPlan = (_toTrackSpot ?? spot) is { } lead && (_toTrackEnd ?? end) is { } yard
            ? _world.Track.PlanToTrack(lead.Segment, lead.At, yard, _standOpposite, _layControlled)
            : null;
        (_junctionPlans, _tooClose) = (_toTrackPlan is { } plan ? [plan.Turnout] : [], false);
        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || (end is null && spot is null))
            return;
        if (_toTrackPlan is { } laid && (_toTrackSpot is not null || _toTrackEnd is not null))
        {
            BeginChange();
            PlaceFilled(() => _world.Track.PlaceToTrack(laid, HeightAt(source)));
            EndChange();
            (_junctionPlans, _toTrackSpot, _toTrackEnd, _toTrackPlan) = ([], null, null, null);
            return;
        }

        if (end is not null)
            _toTrackEnd = end;
        else
            _toTrackSpot = spot;
    }

    /// The straight nearest the pointer (or with curves, the track), and the place on it there.
    private (TrackSegment Segment, (double X, double Z) At)? StraightAtPointer(TerrainSource source, bool curves = false)
    {
        if (_pointerGround is not { } ground)
            return null;
        var p = source.ToRoute(ground.X, ground.Z);
        return NearestStraight(p, PickReach(ground), null, curves) is { } segment ? (segment, segment.Part.At(segment.Part.ShareOf(p))) : null;
    }

    /// How far from the pointer a junction's picked (metres on the ground there): so many pixels.
    private double PickReach((double X, double Y, double Z) ground) =>
        S(JunctionPickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / (_viewport.Max - _viewport.Min).Y;

    /// The junction chosen, worked out where the pointer is, if it goes there.
    private JunctionPlan? PlanAtPointer(TerrainSource source)
    {
        if (_pointerGround is not { } ground)
            return null;
        var p = source.ToRoute(ground.X, ground.Z);
        var reach = PickReach(ground);
        var facing = Facing();
        if (_junctionFlipped)
            facing = (-facing.X, -facing.Z);

        switch (_junction)
        {
            case JunctionKind.Turnout:
            {
                // (The side of the way it goes the pointer's on.)
                Hand Side((double X, double Z) at, (double X, double Z) way)
                {
                    var left = JunctionGeometry.LeftOf(way);
                    return (p.X - at.X) * left.X + (p.Z - at.Z) * left.Z >= 0 ? Hand.Left : Hand.Right;
                }

                if (NearestNode(ImGui.GetIO().MousePos, TakesTrack) is { } free)
                {
                    var (at, way) = EndOf(free);
                    var side = Side(at, way);
                    return _world.Track.PlanTurnoutAt(free, _turnoutNumber, side, _standOpposite ? Opposite(side) : side, LaySpacing);
                }

                if (NearestStraight(p, reach, null, curves: true) is not { } segment)
                    return null;
                var foot = segment.Part.At(segment.Part.ShareOf(p));
                var d = TrackNetwork.WayOn(segment.Part, foot, facing);
                var hand = Side(foot, d);
                _junctionWhy = TrackNetwork.TurnoutOnCurve(segment, _turnoutNumber, p, d, hand);
                return _world.Track.PlanTurnout(segment, p, d, _turnoutNumber, hand, _standOpposite ? Opposite(hand) : hand, LaySpacing);
            }
            case JunctionKind.Wye:
                return NearestNode(ImGui.GetIO().MousePos, TakesTrack) is { } end ? _world.Track.PlanWye(end, _turnoutNumber, Hand.Right) : null;
            case JunctionKind.Crossover:
            {
                // (The straight or curve nearest the pointer, and the one of the same kind beside it the pointer's towards.)
                if (NearestStraight(p, Math.Max(reach, 8.0), null, curves: true) is not { Part.Spiral: false } first)
                    return null;
                var foot = first.Part.At(first.Part.ShareOf(p));
                TrackSegment? second = null;
                var nearest = double.MaxValue;
                foreach (var other in _visibleSegments)
                {
                    if (other == first || other.Part.Spiral || other.Part.Curve != first.Part.Curve || !_world.Track.TakesSwitch(other) ||
                        other.Part.ShareOf(foot) is <= 0.0 or >= 1.0)
                        continue;
                    var across = other.Part.At(other.Part.ShareOf(foot));
                    var (vx, vz) = (across.X - foot.X, across.Z - foot.Z);
                    var spacing = Math.Sqrt(vx * vx + vz * vz);
                    if (spacing < 1.0 || spacing >= nearest || (p.X - foot.X) * vx + (p.Z - foot.Z) * vz <= 0.0)
                        continue;
                    var (a, b) = (TrackNetwork.WayOn(first.Part, foot, facing), TrackNetwork.WayOn(other.Part, across, facing));
                    if (Math.Abs(a.X * b.Z - a.Z * b.X) <= 0.002)
                        (second, nearest) = (other, spacing);
                }

                if (second is null)
                    return null;
                return _world.Track.PlanCrossover(first, second, p, facing, _turnoutNumber, null, _standOpposite);
            }
            case JunctionKind.Diamond:
            {
                var near = _visibleSegments.Where(s => _world.Track.TakesSwitch(s) && s.Part.DistanceTo(p) < reach * 2.0).ToList();
                JunctionPlan? best = null;
                var bestDistance = reach * reach;
                for (var i = 0; i < near.Count; i++)
                    for (var k = i + 1; k < near.Count; k++)
                    {
                        if (_world.Track.PlanDiamond(near[i], near[k], p) is not { } plan)
                            continue;
                        var distance = (plan.At.X - p.X) * (plan.At.X - p.X) + (plan.At.Z - p.Z) * (plan.At.Z - p.Z);
                        if (distance < bestDistance)
                            (best, bestDistance) = (plan, distance);
                    }

                return best;
            }
        }

        return null;
    }

    /// The visible straight nearest a place (within so far of it, between its ends) that isn't a junction's own, but for one; or, with
    /// curves, the nearest track of any shape (a turnout's points go on curves too: PlanTurnout says where they can't).
    private TrackSegment? NearestStraight((double X, double Z) p, double reach, TrackSegment? but, bool curves = false)
    {
        TrackSegment? best = null;
        var nearest = reach;
        foreach (var segment in _visibleSegments)
        {
            if (segment == but || !curves && !segment.Part.IsStraight || !_world.Track.TakesSwitch(segment) || segment.Part.ShareOf(p) is <= 0.0 or >= 1.0)
                continue;
            var off = segment.Part.IsStraight ? OffLine(segment.Part, p) : segment.Part.DistanceTo(p);
            if (off < nearest)
                (best, nearest) = (segment, off);
        }

        return best;
    }

    // --- Editing. ---

    /// The junction whose marks (its points, where it crosses) are under the pointer, if one's within reach on screen.
    private TrackJunction? JunctionUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        TrackJunction? best = null;
        var bestDistance = S(EndPickPixels) * S(EndPickPixels);
        foreach (var junction in _visibleJunctions)
            foreach (var at in MarksOf(junction, source, origin, size))
            {
                var d = at - mouse;
                var distance = d.X * d.X + d.Y * d.Y;
                if (distance < bestDistance)
                    (best, bestDistance) = (junction, distance);
            }

        return best;
    }

    /// Where a junction's marks are on screen: its points, and where it crosses.
    private IEnumerable<float2> MarksOf(TrackJunction junction, TerrainSource source, float2 origin, float2 size)
    {
        foreach (var id in junction.Points)
            if (_world.Track.Nodes.TryGetValue(id, out var node) && ScreenOf(node) is { } at)
                yield return at;
        if (junction.Crossing.Length > 0 && Project(Ground(source, junction.At), origin, size) is { } crossing)
            yield return crossing;
    }

    /// Whether a junction slides along its track (a turnout on a straight, a crossover, laid as it can be again).
    private bool Slides(TrackJunction junction) =>
        junction.Kind is JunctionKind.Turnout or JunctionKind.Crossover && !_world.Track.AtEnd(junction) &&
        _world.Track.Relayable(junction);

    /// The selected junction's arrow on screen: its middle and its tip, if it slides.
    private (float2 Middle, float2 Tip)? JunctionArrow(TerrainSource source, float2 origin, float2 size)
    {
        if (_selectedJunction is not { } junction || !Slides(junction) || _world.Track.FrameOf(junction) is not { } frame)
            return null;
        var by = _sliding ? _slideBy : 0.0;
        var at = (frame.At.X + frame.Way.X * by, frame.At.Z + frame.Way.Z * by);
        return Gizmo(source, at, frame.Way, origin, size) is { } gizmo ? (gizmo.Middle, gizmo.Forward) : null;
    }

    /// A click on the selected junction's arrow takes it, to slide the junction; true if it did.
    private bool TakeJunctionArrow(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (JunctionArrow(source, origin, size) is not { } arrow || DistanceToLine(mouse, arrow.Middle, arrow.Tip) > S(GizmoPickPixels) ||
            _world.Track.FrameOf(_selectedJunction!) is not { } frame)
            return false;
        (_sliding, _slideWay, _slideFrom, _slideBy, _slideGrab) = (true, frame.Way, frame.At, 0.0, 0.0);
        if (Pick(mouse, origin, size, source) is { } grabbed)
        {
            var p = source.ToRoute(grabbed.X, grabbed.Z);
            _slideGrab = (p.X - frame.At.X) * frame.Way.X + (p.Z - frame.At.Z) * frame.Way.Z;
        }

        return true;
    }

    /// While sliding: how far along follows the pointer; let go, the junction's laid again there.
    private void SlideJunction(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var by = _slideBy;
            _sliding = false;
            if (_selectedJunction is { } junction && Math.Abs(by) > 0.01)
                Relay(source, junction, junction.Number, junction.Hand, junction.Spacing, by);
            return;
        }

        if (Pick(mouse, origin, size, source) is { } ground)
        {
            var p = source.ToRoute(ground.X, ground.Z);
            _slideBy = (p.X - _slideFrom.X) * _slideWay.X + (p.Z - _slideFrom.Z) * _slideWay.Z - _slideGrab;
        }
    }

    /// The selected junction laid again with a number, hand and spacing, slid along so far, as one change (none if it won't go there).
    private void Relay(TerrainSource source, TrackJunction junction, int number, Hand hand, double spacing, double slide)
    {
        BeginChange();
        if (_world.Track.Rebuild(junction, number, hand, spacing, slide, HeightAt(source)) is { } relaid)
        {
            FillLaid(LegsOf(relaid));
            EndChange();
            _selectedJunction = relaid;
        }
        else
            _world.Track.Abandon();
    }

    /// The selected junction's record changed (its stand, its route), as one change.
    private void ChangeJunction(TrackJunction junction, TrackJunction changed)
    {
        BeginChange();
        _world.Track.Replace(junction, changed);
        EndChange();
        _selectedJunction = changed;
    }

    /// The selected junction taken away, as one change.
    private void DeleteSelectedJunction(TerrainSource source)
    {
        if (_selectedJunction is not { } junction)
            return;
        if (_world.Track.IsBuildings(junction))
        {
            Say("Switch not deleted: it goes with its building", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        BeginChange();
        _world.Track.TakeAway(junction, HeightAt(source));
        EndChange();
        _selectedJunction = null;
    }

    // --- Drawing. ---

    /// Every junction on screen: the route it's set to brighter, its points as diamonds (its stand a dot to that side), a crossing as
    /// a ring; the selected one ringed. On the Junctions page, the one at the pointer, a ghost; in Edit, the selected one slid.
    private void DrawJunctions(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        foreach (var junction in _visibleJunctions)
        {
            var selected = ReferenceEquals(junction, _selectedJunction);
            var routes = _world.Track.RoutesOf(junction);
            if (junction.Set < routes.Count)
                foreach (var part in routes[junction.Set])
                    DrawPart(draw, source, part, origin, size, selected ? Rgba.White : SetColor, S(4f));

            foreach (var (points, way) in _world.Track.FacingOf(junction))
            {
                var side = JunctionGeometry.SideOf(way, junction.Stand);
                if (Project(Ground(source, (points.X + side.X * 3.0, points.Z + side.Z * 3.0)), origin, size) is { } stand)
                    draw.AddCircleFilled(stand, S(3f), JunctionColor);
            }

            foreach (var id in junction.Points)
                if (_world.Track.Nodes.TryGetValue(id, out var node) && ScreenOf(node) is { } at)
                    PointsMark(draw, at, selected);
            if (junction.Crossing.Length > 0 && Project(Ground(source, junction.At), origin, size) is { } crossing)
            {
                draw.AddCircle(crossing, S(7f), Rgba.Hex(0x101114, 0.85f), 0, S(4f));
                draw.AddCircle(crossing, S(7f), selected ? Rgba.White : NodeColor, 0, S(2f));
            }
        }

        if (_tool == Tool.Track && _trackPage == TrackPage.Junctions)
            foreach (var plan in _junctionPlans)
                DrawGhost(draw, source, plan, origin, size);
        if (_connectionPlan is { } connection)
            DrawPart(draw, source, connection.Middle, origin, size, Rgba.White.WithAlpha(0.7f), S(3f));
        if (_connectionFrom is { } from && Project(Ground(source, from.At), origin, size) is { } picked)
            PointsMark(draw, picked, true);
        if (_toTrackPlan is { } toTrack)
            foreach (var part in toTrack.Closure)
                DrawPart(draw, source, part, origin, size, Rgba.White.WithAlpha(0.7f), S(3f));
        if (_toTrackSpot is { } spot && Project(Ground(source, spot.At), origin, size) is { } spotAt)
            PointsMark(draw, spotAt, true);
        if (_toTrackEnd is { } end && ScreenOf(end) is { } endAt)
        {
            draw.AddCircle(endAt, S(7f), Rgba.Hex(0x101114, 0.85f), 0, S(4f));
            draw.AddCircle(endAt, S(7f), Rgba.White, 0, S(2f));
        }

        if (_tool == Tool.Track && _trackPage == TrackPage.Edit && JunctionArrow(source, origin, size) is { } arrow)
        {
            if (_sliding && _selectedJunction is { } slid)
                foreach (var route in _world.Track.RoutesOf(slid))
                    foreach (var part in route)
                        DrawPart(draw, source, Moved(part, (_slideWay.X * _slideBy, _slideWay.Z * _slideBy)), origin, size, Rgba.White.WithAlpha(0.55f), S(2f));
            var lit = _sliding || DistanceToLine(ImGui.GetIO().MousePos, arrow.Middle, arrow.Tip) <= S(GizmoPickPixels);
            if (_sliding)
            {
                var along = arrow.Tip - arrow.Middle;
                draw.AddLine(arrow.Middle - along * 8f, arrow.Middle + along * 8f, ForwardColor.WithAlpha(0.35f), S(1.5f));
            }

            Arrow(draw, arrow.Middle, arrow.Tip, ForwardColor, lit);
            draw.AddCircleFilled(arrow.Middle, S(5f), JunctionColor);
        }
    }

    /// A junction's points: a diamond with a dark edge, ringed when selected.
    private static void PointsMark(ImDrawListPtr draw, float2 at, bool selected)
    {
        var (r, edge) = (S(6f), S(1.5f));
        draw.AddQuadFilled(at + new float2(0f, -r - edge), at + new float2(r + edge, 0f), at + new float2(0f, r + edge), at + new float2(-r - edge, 0f), Rgba.Hex(0x101114, 0.85f));
        draw.AddQuadFilled(at + new float2(0f, -r), at + new float2(r, 0f), at + new float2(0f, r), at + new float2(-r, 0f), JunctionColor);
        if (selected)
            draw.AddCircle(at, S(11f), Rgba.White, 0, S(2f));
    }

    /// A junction worked out, not placed: what it'd lay, faint, its points, and where it'd cross (red, too close to place).
    private void DrawGhost(ImDrawListPtr draw, TerrainSource source, JunctionPlan plan, float2 origin, float2 size)
    {
        foreach (var (parts, _, _, _) in plan.Chains)
            foreach (var part in parts)
                DrawPart(draw, source, part, origin, size, Rgba.White.WithAlpha(0.7f), S(3f));
        foreach (var (_, at) in plan.Splits)
            if (Project(Ground(source, at), origin, size) is { } p)
                PointsMark(draw, p, false);
        if (plan.End is { } end && ScreenOf(end) is { } e)
            PointsMark(draw, e, false);
        if (plan.Crossing is not null && Project(Ground(source, plan.At), origin, size) is { } crossing)
            draw.AddCircle(crossing, S(7f), _tooClose ? TileEdgeColor : Rgba.White, 0, S(2f));
    }

    /// A part moved so far.
    private static TrackPart Moved(TrackPart part, (double X, double Z) by) => part with
    {
        From = (part.From.X + by.X, part.From.Z + by.Z),
        To = (part.To.X + by.X, part.To.Z + by.Z),
        Centre = (part.Centre.X + by.X, part.Centre.Z + by.Z),
    };

    // --- Controls. ---

    /// A junction's controls, in the Inspector: its number and hand (which lay it again, where it can be), its branch, its stand and
    /// the route it's set to.
    private void DrawJunctionControls(TrackJunction? junction, float width)
    {
        var source = _world.Terrain?.Source;
        var relayable = junction is not null && source is not null && _world.Track.Relayable(junction);
        var gap = S(4f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, S(Flat ? 4f : 8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(Flat ? 2f : 6f)));

        Heading("Number");
        ImGui.BeginDisabled(!relayable);
        var numbers = JunctionGeometry.Numbers;
        var each = new float2((width - gap * (numbers.Length - 1)) / numbers.Length, 0f);
        for (var k = 0; k < numbers.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{numbers[k]}##junctionnumber", junction?.Number == numbers[k], each, Accent) && relayable && numbers[k] != junction!.Number)
                Relay(source!, junction, numbers[k], junction.Hand, junction.Spacing, 0.0);
        }

        ImGui.EndDisabled();

        var half = new float2((width - gap) * 0.5f, 0f);
        Heading("Hand");
        ImGui.BeginDisabled(!relayable || junction!.Kind is not (JunctionKind.Turnout or JunctionKind.Crossover));
        foreach (var hand in (ReadOnlySpan<Hand>)[Hand.Left, Hand.Right])
        {
            if (hand == Hand.Right)
                ImGui.SameLine();
            if (Segment($"{hand}##junctionhand", junction?.Hand == hand && junction.Kind is JunctionKind.Turnout or JunctionKind.Crossover, half, Accent) &&
                relayable && hand != junction!.Hand)
                Relay(source!, junction, junction.Number, hand, junction.Spacing, 0.0);
        }

        ImGui.EndDisabled();

        // (A turnout's branch: angled, or alongside so far.)
        // (Its spacing follows the turnout but while the slider's held; let go, it's laid again there.)
        var turnout = relayable && junction!.Kind == JunctionKind.Turnout;
        if (!_spacingHeld)
            _editSpacing = (float)(junction is { Spacing: > 0.0 } ? junction.Spacing : _turnoutSpacing);
        var parallel = BranchRows("##junction", Heading, turnout, turnout && junction!.Spacing > 0.0, ref _editSpacing, width);
        (_spacingHeld, var released) = (ImGui.IsItemActive(), ImGui.IsItemDeactivated());
        var wanted = parallel ? _editSpacing : 0.0;
        if (turnout && (parallel != junction!.Spacing > 0.0 || released) && Math.Abs(wanted - junction.Spacing) > 1e-4)
            Relay(source!, junction, junction.Number, junction.Hand, wanted, 0.0);

        Heading("Stand");
        var standing = junction is not null && junction.Kind != JunctionKind.Diamond;
        ImGui.BeginDisabled(!standing);
        foreach (var hand in (ReadOnlySpan<Hand>)[Hand.Left, Hand.Right])
        {
            if (hand == Hand.Right)
                ImGui.SameLine();
            if (Segment($"{hand}##junctionstand", standing && junction!.Stand == hand, half, Accent) && standing && hand != junction!.Stand)
                ChangeJunction(junction, junction with { Stand = hand });
        }

        ImGui.EndDisabled();

        // (What throws its points: a hand throw on the spot, or a power machine from afar.)
        Heading("Switch");
        ImGui.BeginDisabled(!standing);
        foreach (var controlled in (ReadOnlySpan<bool>)[false, true])
        {
            if (controlled)
                ImGui.SameLine();
            if (Segment(controlled ? "Controlled##junctionswitch" : "Manual##junctionswitch", standing && junction!.Controlled == controlled, half, Accent) &&
                standing && controlled != junction!.Controlled)
                ChangeJunction(junction, junction with { Controlled = controlled });
        }

        ImGui.EndDisabled();

        // (Which hand throw a manual one has.)
        Heading("Stand height");
        var manual = standing && !junction!.Controlled;
        ImGui.BeginDisabled(!manual);
        foreach (var high in (ReadOnlySpan<bool>)[false, true])
        {
            if (high)
                ImGui.SameLine();
            if (Segment(high ? "High##junctionheight" : "Low##junctionheight", manual && junction!.HighStand == high, half, Accent) && manual && high != junction!.HighStand)
                ChangeJunction(junction, junction with { HighStand = high });
        }

        ImGui.EndDisabled();

        Heading("Direction");
        string[] routes = junction?.Kind switch
        {
            JunctionKind.Wye => ["Left", "Right"],
            _ => ["Normal", "Reverse"],
        };
        var settable = junction is not null && junction.Routes > 0;
        ImGui.BeginDisabled(!settable);
        var share = new float2((width - gap * (routes.Length - 1)) / routes.Length, 0f);
        for (var k = 0; k < routes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{routes[k]}##junctionset", settable && junction!.Set == k, share, Accent) && settable && k != junction!.Set)
                ChangeJunction(junction, junction with { Set = k });
        }

        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
    }
}
