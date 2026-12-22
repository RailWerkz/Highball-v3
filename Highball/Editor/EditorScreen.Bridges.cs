using Brutal.ImGuiApi;
using Highball.World;
using static Highball.World.TrackNetwork;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Signal bridges, on the Signalling tool's Signals page (Place: Bridge): the signal kit's gantry, an L over two tracks. A click
/// on a track starts one across it there, square to it, the track under the gantry's first track's place; its leg goes out on the
/// pointer's side, its arm reaching over a second track the other; a second click puts it down (Delete or Backspace lets it go).
/// Every signal standing at a joint under it goes up onto it, the bridge turned so its front (where the heads hang) faces the way they
/// do, its catwalk behind. The Inspector turns one round. A signal put at
/// a joint under a bridge stands on it. Edit: a click on a bridge (its deck, or the ring at its middle) selects it (shown in the
/// Inspector); the ring at its arm's end, dragged, lets the arm out over more tracks, or back in, a bay of its truss at a time
/// (SignalGantry), the masts at joints it comes over going up onto it and those it leaves back down; Delete takes it away, and its
/// signals back down onto masts of their own. Each is one change to undo.
public sealed partial class EditorScreen
{
    /// Whether the Signals page puts down signals or bridges.
    private bool _placeBridges;

    /// Where a bridge being put down starts (on its track's middle) and the way that track runs; the bridge it'd be this frame, as it'd
    /// be put down (no id yet).
    private ((double X, double Z) At, (double X, double Z) Way)? _bridgeStart;
    private RouteObject? _bridgeGhost;

    /// The bridge selected as its arm's being dragged to, while it is.
    private RouteObject? _bridgeArm;

    /// A bridge's ends out from the track it's started on (its leg's, its arm's: the gantry's, its first track 2.286 m from its middle);
    /// how far along the track from a bridge a signal's joint can be and still stand on it (metres); how near the pointer has to be to a
    /// bridge on screen to pick it (pixels).
    private const double LegPast = BridgeLegPast, ArmPast = BridgeArmPast, BridgeReach = 6.0;
    private const float BridgePickPixels = 10f;

    /// The way across a bridge (from one end to the other), the tracks under it running a way (as SignalMeshes has it).
    private static (double X, double Z) AcrossOf((double X, double Z) way) => (way.Z, -way.X);

    /// Whether a bridge stands over a place: within BridgeReach of it along the track, between its ends.
    private static bool Covers(RouteObject bridge, (double X, double Z) at)
    {
        var way = WayOf(bridge.Heading);
        var across = AcrossOf(way);
        var (dx, dz) = (at.X - bridge.X, at.Z - bridge.Z);
        return Math.Abs(dx * way.X + dz * way.Z) <= BridgeReach && Math.Abs(dx * across.X + dz * across.Z) <= bridge.Span * 0.5;
    }

    /// The bridge over a place, the nearest if there's more than one, or none.
    private RouteObject? BridgeOver((double X, double Z) at) =>
        _world.Track.ObjectsAround(Tiles.Under(at)).Where(o => o.Kind == ObjectKind.SignalBridge && Covers(o, at))
            .OrderBy(o => (o.X - at.X) * (o.X - at.X) + (o.Z - at.Z) * (o.Z - at.Z)).FirstOrDefault();

    /// Once a frame on the Signals page putting down bridges: the bridge being put down worked out (as it'd stand: turned as the signals
    /// under it would have it), a click starting or finishing it.
    private void BridgeInput(bool over, TerrainSource source)
    {
        _bridgeGhost = null;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) && _bridgeStart is not null)
        {
            _bridgeStart = null;
            Sfx.Back();
        }

        if (!over || _fly.Looking || _pointerGround is not { } ground)
            return;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        var p = source.ToRoute(ground.X, ground.Z);
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (_bridgeStart is not { } start)
        {
            if (!clicked || SegmentUnderPointer(io.MousePos, source, origin, size) is not { } segment)
                return;
            var t = segment.Part.NearestShare(p);
            _bridgeStart = (segment.Part.At(t), segment.Part.DirectionAt(t));
            ClearSelection();
            return;
        }

        var across = AcrossOf(start.Way);
        var reach = (p.X - start.At.X) * across.X + (p.Z - start.At.Z) * across.Z;
        // (Its leg's end LegPast out on the pointer's side, its arm's ArmPast the other.)
        var leg = reach >= 0.0 ? 1 : -1;
        var (from, to) = leg > 0 ? (-ArmPast, LegPast) : (-LegPast, ArmPast);

        var middle = (from + to) * 0.5;
        var bridge = new RouteObject
        {
            Kind = ObjectKind.SignalBridge, Model = "bridge", X = start.At.X + across.X * middle, Y = HeightAt(source)(start.At.X, start.At.Z),
            Z = start.At.Z + across.Z * middle, Heading = BearingOf(start.Way), Span = to - from, Leg = leg,
        };
        var under = _world.Track.Signals.Values.Where(s => s.Bridge == 0 && _world.Track.Nodes.TryGetValue(s.Joint, out var joint) && Covers(bridge, (joint.X, joint.Z))).ToList();
        // (Its front, where the heads hang, the way the signals under it face: toward the trains coming, against the way they govern; its
        // catwalk behind.)
        if (under.Count > 0 && _world.Track.MastOf(under[0]) is { } first && first.Way.X * WayOf(bridge.Heading).X + first.Way.Z * WayOf(bridge.Heading).Z > 0.0)
            bridge = TurnedRound(bridge);
        _bridgeGhost = bridge;
        if (!clicked)
            return;

        BeginChange();
        var placed = _world.Track.PlaceObject(bridge);
        foreach (var signal in under)
            _world.Track.Replace(signal, signal with { Bridge = placed.Id });
        EndChange();
        _bridgeStart = null;
        _bridgeGhost = null;
        ClearSelection();
        _selectedObject = placed;
    }

    /// A bridge turned round where it stands: its catwalk on its other side (its one leg, an L's, kept at the same end).
    private static RouteObject TurnedRound(RouteObject bridge) => bridge with { Heading = (bridge.Heading + 180.0) % 360.0, Leg = -bridge.Leg };

    /// Once a frame editing, with a bridge selected: the ring at its arm's end dragged, its arm let out or in to the bay nearest the
    /// pointer; let go, the bridge set so, as one change to undo. Whether it took the input.
    private bool BridgeArmInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (!ObjectKept() || _selectedObject is not { Kind: ObjectKind.SignalBridge } bridge)
        {
            _bridgeArm = null;
            return false;
        }

        if (_bridgeArm is null)
        {
            if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) ||
                Project(ArmEnd(source, bridge), origin, size) is not { } ring || Distance(ring, io.MousePos) >= S(SpotPixels))
                return false;
            _bridgeArm = bridge;
            return true;
        }

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var nearest = float.MaxValue;
            for (var bays = 0; bays <= SignalGantry.MostBays; bays++)
            {
                var let = LetOut(bridge, bays);
                if (Project(ArmEnd(source, let), origin, size) is { } at && Distance(at, io.MousePos) is var away && away < nearest)
                    (_bridgeArm, nearest) = (let, away);
            }

            return true;
        }

        var set = _bridgeArm;
        _bridgeArm = null;
        if (set.Span == bridge.Span)
            return true;
        BeginChange();
        _world.Track.Replace(bridge, set);
        foreach (var signal in _world.Track.Signals.Values.ToList())
        {
            if (signal.Dwarf || signal.Bridge != 0 && signal.Bridge != bridge.Id || !_world.Track.Nodes.TryGetValue(signal.Joint, out var joint))
                continue;
            var (was, now) = (Covers(bridge, (joint.X, joint.Z)), Covers(set, (joint.X, joint.Z)));
            if (was != now && (signal.Bridge != 0) != now)
                _world.Track.Replace(signal, signal with { Bridge = now ? bridge.Id : 0 });
        }

        EndChange();
        _selectedObject = set;
        return true;
    }

    /// A bridge with its arm let out by so many bays, its leg where it was.
    private static RouteObject LetOut(RouteObject bridge, int bays)
    {
        if (bays == SignalGantry.BaysOf(bridge.Span))
            return bridge;
        var across = AcrossOf(WayOf(bridge.Heading));
        var span = SignalGantry.SpanOf(bays);
        var out_ = ArmSide(bridge) * (span - bridge.Span) * 0.5;
        var (x, z) = (bridge.X + across.X * out_, bridge.Z + across.Z * out_);
        return bridge with { X = x, Z = z, Span = span, Tile = Tiles.Under((x, z)) };
    }

    /// Which end of a bridge its arm's is, away from its leg (+1 or -1), and where that is at its deck, in the world.
    private static double ArmSide(RouteObject bridge) => bridge.Leg < 0 ? 1.0 : -1.0;

    private static (double X, double Y, double Z) ArmEnd(TerrainSource source, RouteObject bridge) =>
        OnBridgeAt(source, bridge, ArmSide(bridge) * bridge.Span * 0.5, 0.0, SignalMeshes.DeckHeight);

    /// A place on a bridge in the world: so far along it from its middle (toward its +1 end), so far out from its middle toward its front
    /// (its catwalk's behind), so high over the track it stands on.
    private static (double X, double Y, double Z) OnBridgeAt(TerrainSource source, RouteObject bridge, double along, double outward, double up)
    {
        var front = WayOf(bridge.Heading);
        var across = AcrossOf(front);
        var (x, z) = source.FromRoute((bridge.X + across.X * along + front.X * outward, bridge.Z + across.Z * along + front.Z * outward));
        return (x, bridge.Y + up, z);
    }

    /// A bridge's two ends at its deck, in the world.
    private static ((double X, double Y, double Z) A, (double X, double Y, double Z) B) BridgeEnds(TerrainSource source, RouteObject bridge) =>
        (OnBridgeAt(source, bridge, -bridge.Span * 0.5, 0.0, SignalMeshes.DeckHeight), OnBridgeAt(source, bridge, bridge.Span * 0.5, 0.0, SignalMeshes.DeckHeight));

    /// The bridge under the pointer: the line along its deck within reach on screen.
    private RouteObject? BridgeUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        RouteObject? best = null;
        var nearest = S(BridgePickPixels);
        foreach (var bridge in _visibleObjects.Where(o => o.Kind == ObjectKind.SignalBridge))
        {
            var (a, b) = BridgeEnds(source, bridge);
            if (Project(a, origin, size) is not { } pa || Project(b, origin, size) is not { } pb)
                continue;
            var distance = DistanceToLine(mouse, pa, pb);
            if (distance < nearest)
                (best, nearest) = (bridge, distance);
        }

        return best;
    }

    /// A bridge's outline, as SignalMeshes builds it (the gantry): its truss (top and bottom, front and back, its ends), and its leg from
    /// the ground to the truss's top.
    private void BridgeOutline(ImDrawListPtr draw, TerrainSource source, RouteObject bridge, Rgba color, float width, float2 origin, float2 size)
    {
        var half = bridge.Span * 0.5;
        void Line(double a0, double o0, double u0, double a1, double o1, double u1)
        {
            if (Project(OnBridgeAt(source, bridge, a0, o0, u0), origin, size) is { } p && Project(OnBridgeAt(source, bridge, a1, o1, u1), origin, size) is { } q)
                draw.AddLine(p, q, color, width);
        }

        var (bottom, top) = (SignalMeshes.TrussBottom, SignalMeshes.DeckHeight);
        foreach (var o in (ReadOnlySpan<double>)[-SignalMeshes.GantryBack, SignalMeshes.GantryFront])
        {
            Line(-half, o, bottom, half, o, bottom);
            Line(-half, o, top, half, o, top);
            Line(-half, o, bottom, -half, o, top);
            Line(half, o, bottom, half, o, top);
        }

        // (Its leg, as far in from its end as the gantry's is.)
        var legEnd = bridge.Leg < 0 ? -half : half;
        var at = legEnd - Math.Sign(legEnd) * (SignalMeshes.GantryLength - SignalMeshes.GantryLeg);
        foreach (var o in (ReadOnlySpan<double>)[-SignalMeshes.GantryBack, SignalMeshes.GantryFront])
            Line(at, o, 0.0, at, o, top);
    }

    /// The bridges over the world (with the Signalling tool): the one selected along its deck in the accent; editing, a ring at each
    /// one's middle; the one being put down, faint, outlined where it'd stand, and where it started.
    private void DrawBridges(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (ObjectKept() && _selectedObject is { Kind: ObjectKind.SignalBridge } selected)
        {
            var (a, b) = BridgeEnds(source, selected);
            if (Project(a, origin, size) is { } pa && Project(b, origin, size) is { } pb)
            {
                draw.AddLine(pa, pb, Rgba.Hex(0x101114, 0.6f), S(6f));
                draw.AddLine(pa, pb, Accent, S(3f));
            }

            // (Editing, the ring at its arm's end to drag; and, dragged, the bridge as it'd be.)
            if (_bridgeArm is { } arm)
                BridgeOutline(draw, source, arm, Rgba.White.WithAlpha(0.75f), S(1.5f), origin, size);
            if (_tool == Tool.Signalling && !_signallingPlace && Project(ArmEnd(source, _bridgeArm ?? selected), origin, size) is { } end)
                RingDot(draw, end, _bridgeArm is not null);
        }

        // (Editing, a ring at the middle of each bridge's deck to pick it by.)
        if (_tool == Tool.Signalling && !_signallingPlace)
            foreach (var bridge in _visibleObjects.Where(o => o.Kind == ObjectKind.SignalBridge))
                if (Project(OnBridgeAt(source, bridge, 0.0, 0.0, SignalMeshes.DeckHeight), origin, size) is { } middle)
                {
                    RingDot(draw, middle, ReferenceEquals(bridge, _selectedObject) && ObjectKept());
                }

        if (_tool != Tool.Signalling || !_placeBridges)
            return;
        if (_bridgeStart is { } start && Project(Ground(source, start.At), origin, size) is { } foot)
            draw.AddCircleFilled(foot, S(4f), Rgba.White);
        if (_bridgeGhost is { } ghost)
            BridgeOutline(draw, source, ghost, Rgba.White.WithAlpha(0.75f), S(1.5f), origin, size);
    }
}
