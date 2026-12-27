using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using static Highball.World.TrackNetwork;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Signalling tool: its window has Circuits (EditorScreen.Circuits) and Signals.
///
/// Edit (either page): a click selects what's under it, a signal's mast, a joint or the track's circuit; Delete takes a signal or joint
/// away; a joint's arrow slides it.
///
/// Signals, Place (Signal): a signal, faint, stands at the circuit joint nearest the pointer, on the side of the track the pointer's on,
/// governing travel across the joint towards the pointer (so the corner of the joint the pointer's in sets both); it's what the
/// joint calls for (TrackNetwork.SignalFor: Controlled at a control point, a head for each way on, of the type (a dwarf's kind) chosen on the
/// page), and a click puts it there: on a bridge if one stands over the joint (EditorScreen.Bridges), else on a mast of its own. Place
/// (Bridge): signal bridges. Edit (and Place, on a signal): a click on a signal selects it. The signal selected is in the Inspector:
/// its kind, side and each head's type (and how many; a dwarf's kind), on its mast or the bridge over it, turning it
/// round, and every route it can clear (worked out from the track), one of which can be lit on the track. Delete takes it away. Each
/// is one change to undo. Signals are drawn in the world (SignalMeshes); over it, only where one would go, faint, and the route of the
/// one selected. Where OpenStreetMap has a signal on laid track (a tile's Signals.bin), a marker shows it on the Signals page, an arrow
/// the way it's for; a click on one puts a joint there (or uses one within a few metres) and a signal governing each way it's for.
public sealed partial class EditorScreen
{
    private enum SignalPage { Circuits, Signals }
    private SignalPage _signalPage = SignalPage.Circuits;

    /// Whether the Signalling tool places (joints, signals) or edits what's there.
    private bool _signallingPlace = true;

    /// The type a signal placed has for its heads.
    private SignalType _signalType = SignalType.ColorLight;

    private TrackSignal? _selectedSignal;

    /// The signals worked as the game works them, on the track as it's laid (its switches as laid, no trains): what each shows in the
    /// world here, and in the Inspector.
    private Interlocking _interlocking = null!;

    /// The route of the signal selected lit on the track, if one is (its place among the signal's routes).
    private int _selectedRoute = -1;

    /// The signals in tiles on screen this frame.
    private readonly List<TrackSignal> _visibleSignals = [];

    /// An OpenStreetMap signal where it is in the route, and the way a train it's for runs.
    private sealed record OsmMarker(OsmSignal Signal, double X, double Z, (double X, double Z) Way);

    /// Each tile's OpenStreetMap signals (read once, let go with the tile), the terrain's held tiles' version they were last let go
    /// of at, and the marker under the pointer.
    private readonly Dictionary<Tile, List<OsmSignal>> _osmSignals = [];
    private int _osmSignalsOf = -1;
    private OsmMarker? _osmHovered;

    /// The OpenStreetMap signals shown (OsmMarkersShown), worked out once a frame (again if the track changes in it): the frame and
    /// the track's version they're for.
    private readonly List<OsmMarker> _osmShown = [];
    private (int Frame, int Track) _osmShownAt = (-1, -1);

    /// How far from the camera OpenStreetMap's signals are shown (metres); how far from one a joint already there is used (metres); how
    /// far from one the track it's put on can be (metres); how near a signal there has to be for it to be taken as there (metres).
    private const double OsmSignalReach = 2000.0, OsmJointNear = 6.0, OsmTrackNear = 10.0, OsmSignalThere = 20.0;

    /// The signal that would go down this frame (no id yet), if the pointer's by a joint.
    private TrackSignal? _signalGhost;

    /// How near the pointer has to be to a joint on screen to put a signal at it, pixels.
    private const float JointPickPixels = 32f;

    /// How tall a signal's mast is taken to be for picking it, metres.
    private const double MastHeight = 5.0;

    private static readonly Rgba AutomaticColor = Rgba.Hex(0x4CC38A), ControlledColor = Rgba.Hex(0xE5484D);

    /// The kinds of head as they're chosen (a dwarf's kind apart), and a dwarf's kinds.
    private static readonly (SignalType Type, string Name)[] SignalTypes =
    [
        (SignalType.ColorLight, "Color light"), (SignalType.Searchlight, "Searchlight"), (SignalType.Dwarf, "Dwarf"),
        (SignalType.PositionLight, "Position light"), (SignalType.ColorPositionLight, "Color position"),
    ];
    private static readonly (SignalType Type, string Name)[] DwarfKinds =
    [
        (SignalType.Dwarf, "1 head"), (SignalType.DwarfTwo, "2 heads"), (SignalType.DwarfThree, "3 lights"), (SignalType.DwarfTwoLunar, "2 heads + lunar"),
        (SignalType.DwarfFour, "3 lights + lunar"),
    ];

    /// Head type (and a colour light's lights, or a dwarf's kind) as rows of choices; the type chosen, if one is. (A dwarf's a signal's
    /// only head.)
    private static SignalType? HeadChoice(string id, SignalType type, float width)
    {
        var third = new float2((width - S(16f)) / 3f, 0f);
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        SignalType? chosen = null;
        for (var k = 0; k < SignalTypes.Length; k++)
        {
            // (Three on the first row, the position lights two on the second.)
            if (k is > 0 and not 3)
                ImGui.SameLine();
            var on = SignalTypes[k].Type switch
            {
                SignalType.Dwarf => TrackSignal.IsDwarf(type),
                SignalType.ColorLight => type is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour,
                _ => type == SignalTypes[k].Type,
            };
            if (Segment($"{SignalTypes[k].Name}##{id}type", on, k < 3 ? third : half, Accent) && !on)
                chosen = SignalTypes[k].Type;
        }

        if (type is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour)
        {
            foreach (var (lights, kind) in (ReadOnlySpan<(string, SignalType)>)[("4 lights", SignalType.ColorLightFour), ("3 lights", SignalType.ColorLight),
                         ("2 lights", SignalType.ColorLightTwo)])
            {
                if (kind != SignalType.ColorLightFour)
                    ImGui.SameLine();
                if (Segment($"{lights}##{id}lights", type == kind, third, Accent) && type != kind)
                    chosen = kind;
            }

            return chosen;
        }

        if (!TrackSignal.IsDwarf(type))
            return chosen;
        // (Three on the first row, those with a lunar two on the second.)
        for (var k = 0; k < DwarfKinds.Length; k++)
        {
            if (k is > 0 and not 3)
                ImGui.SameLine();
            if (Segment($"{DwarfKinds[k].Name}##{id}dwarf", type == DwarfKinds[k].Type, k < 3 ? third : half, Accent) && type != DwarfKinds[k].Type)
                chosen = DwarfKinds[k].Type;
        }

        return chosen;
    }

    /// Whether the signal selected is still there as it was.
    private bool SignalKept() => _selectedSignal is { } s && _world.Track.Signals.TryGetValue(s.Id, out var known) && ReferenceEquals(known, s);

    /// The Signalling window: Place or Edit across the top, Circuits or Signals under it, then the page chosen.
    private void DrawSignallingWindow()
    {
        // (Editing's done on what's selected, in the Inspector; Signal, Joint and Signal bridge are the toolbar's and the menu's.)
        if (!_signallingPlace || _signalPage == SignalPage.Signals && _placeBridges)
            return;
        var width = S(340f);
        if (!BeginToolWindow("Signalling", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        if (_signalPage == SignalPage.Circuits)
            DrawCircuitsPage(width);
        else
            DrawSignalsPage(width);
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// The Signals page: whether signals or bridges are put down; for signals, the type (and a dwarf's kind) a signal placed
    /// has for its heads (a yard's, a siding's or an industry's is a dwarf whatever).
    private void DrawSignalsPage(float width)
    {
        if (_placeBridges)
            return;
        if (_placeHouses)
        {
            Section("Signal house");
            var model = _houseModel;
            if (KindRow("Model", "##placehouse", TrackNetwork.HouseModels, ref model, width))
                _houseModel = model;
            return;
        }

        Section("Head type");
        if (HeadChoice("signalhead", _signalType, width) is { } type)
            _signalType = type;
    }

    /// Once a frame in 3D with the Signalling tool: its page's input (circuits, or signals).
    private void SignallingInput(bool over)
    {
        _signalGhost = null;
        _bridgeGhost = null;
        if (_tool != Tool.Signalling || !_world3D || _world.Terrain is not { } terrain)
        {
            (_jointGhost, _jointSliding, _bridgeStart, _bridgeArm) = (null, false, null, null);
            return;
        }

        if (!_signallingPlace || _signalPage != SignalPage.Signals || !_placeBridges)
            _bridgeStart = null;
        if (_signallingPlace)
            _bridgeArm = null;
        if (!_signallingPlace)
            SignallingEdit(over, terrain.Source);
        else if (_signalPage == SignalPage.Circuits)
            CircuitInput(over, terrain.Source);
        else if (_placeBridges)
            BridgeInput(over, terrain.Source);
        else if (_placeHouses)
            HouseInput(over, terrain.Source);
        else
            SignalInput(over, terrain.Source);
    }

    /// Editing, once a frame: the joint selected slid while its arrow's held, a signal house selected moved or turned with its gizmo;
    /// Delete takes the signal, bridge, house or joint selected away; a click takes the joint's arrow, or selects what's under it: a
    /// signal's mast, a bridge, a house, a joint, or the track (its circuit).
    private void SignallingEdit(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        _jointGhost = null;
        if (_jointSliding)
        {
            SlideJoint(source, origin, size);
            return;
        }

        if (BridgeArmInput(over, source, origin, size) || SignalGizmoInput(over, source, origin, size))
            return;
        if (HouseEdited && (_gizmoHandle != GizmoHandle.None || over && !_fly.Looking) && GizmoInput(io.MousePos, source, origin, size))
            return;

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            BeginChange();
            if (SignalKept() && _selectedSignal is { } signal)
                _world.Track.RemoveSignal(signal);
            else if (ObjectKept() && _selectedObject is { Kind: ObjectKind.SignalBridge or ObjectKind.SignalHouse } doomedObject)
                _world.Track.DeleteObject(doomedObject);
            else if (SelectedJoint is { } joint)
                _world.Track.RemoveJoint(joint, HeightAt(source));
            EndChange();
            Sfx.Back();
            (_selectedSignal, _selectedJoint, _selectedObject) = (null, null, null);
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || TakeJointArrow(io.MousePos, source, origin, size))
            return;
        var mast = SignalUnderPointer(io.MousePos, source, origin, size);
        var bridge = mast is null ? BridgeUnderPointer(io.MousePos, source, origin, size) ?? HouseUnderPointer(io.MousePos, source, origin, size) : null;
        var node = mast is null && bridge is null ? NearestNode(io.MousePos, n => n.CircuitJoint) : null;
        var segment = mast is null && bridge is null && node is null ? SegmentUnderPointer(io.MousePos, source, origin, size) : null;
        ClearSelection();
        _selectedRoute = -1;
        (_selectedSignal, _selectedObject, _selectedJoint, _selectedCircuit) = (mast, bridge, node, segment);
    }

    /// Once a frame on the Signals page: where a signal would go worked out; a click selects a signal or puts one down; Delete takes
    /// the one selected away.
    private void SignalInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && SignalKept() && _selectedSignal is { } doomed)
        {
            BeginChange();
            _world.Track.RemoveSignal(doomed);
            EndChange();
            _selectedSignal = null;
            Sfx.Back();
        }

        _osmHovered = null;
        if (SignalGizmoInput(over, source, origin, size))
            return;
        if (!over || _fly.Looking)
            return;
        var hovered = SignalUnderPointer(io.MousePos, source, origin, size);
        if (hovered is null && OsmMarkerUnderPointer(io.MousePos, source, origin, size) is { } marker)
        {
            _osmHovered = marker;
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                ClearSelection();
                _selectedRoute = -1;
                PlaceFromOsm(marker);
            }

            return;
        }

        if (_signallingPlace && hovered is null && NearestNode(io.MousePos, n => n.CircuitJoint, JointPickPixels) is { } joint && _pointerGround is { } ground &&
            joint.Segments.Count > 0)
        {
            // (Governing travel across the joint towards the pointer, on the side of the track it's on: one of four corners round it.)
            var p = source.ToRoute(ground.X, ground.Z);
            var (dx, dz) = (p.X - joint.X, p.Z - joint.Z);
            var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? d.X * dx + d.Z * dz : 0.0)!;
            var left = JunctionGeometry.LeftOf(Leaving(onto, joint));
            var side = (p.X - joint.X) * left.X + (p.Z - joint.Z) * left.Z >= 0.0 ? Hand.Left : Hand.Right;
            _signalGhost = _world.Track.SignalFor(joint, onto, side, _signalType, shareMast: false) with { Bridge = BridgeOver((joint.X, joint.Z))?.Id ?? 0 };
        }

        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        ClearSelection();
        _selectedRoute = -1;
        if (hovered is not null)
        {
            _selectedSignal = hovered;
            return;
        }

        if (_signalGhost is not { } ghost)
            return;

        // (One there already governing that way is selected instead.)
        var way = WayOf(ghost.Facing);
        var at = _world.Track.Nodes[ghost.Joint];
        if (_world.Track.SignalsAt(at).FirstOrDefault(s => WayOf(s.Facing) is var w && w.X * way.X + w.Z * way.Z > 0.0) is { } there)
        {
            _selectedSignal = there;
            return;
        }

        BeginChange();
        if (_world.Track.FacingSegment(ghost) is { } governed)
        {
            var placed = _world.Track.PlaceSignal(at, governed, ghost.Side, _signalType, shareMast: false);
            if (ghost.Bridge != 0)
                _world.Track.Replace(placed, placed = placed with { Bridge = ghost.Bridge });
            _selectedSignal = placed;
        }

        EndChange();
    }

    // --- OpenStreetMap's signals. ---

    /// The OpenStreetMap signals to show: on tiles with laid track within OsmSignalReach of the camera, but where a signal's already
    /// governing the way one's for (both ways, for one for both).
    private List<OsmMarker> OsmMarkersShown(TerrainSource source)
    {
        var now = (ImGui.GetFrameCount(), _world.Track.Version);
        if (_osmShownAt == now)
            return _osmShown;
        _osmShownAt = now;
        _osmShown.Clear();
        if (_osmSignalsOf != source.TilesVersion)
        {
            _osmSignalsOf = source.TilesVersion;
            foreach (var gone in _osmSignals.Keys.Where(t => !source.TilesHeld.ContainsKey(new Tile(t.I - source.Origin.I, t.J - source.Origin.J))).ToList())
                _osmSignals.Remove(gone);
        }

        var camera = source.ToRoute(_camera.X, _camera.Z);
        foreach (var (tile, segments) in _world.Track.TileSegments)
        {
            var (cx, cz) = ((tile.I + 0.5) * Tiles.Size, -(tile.J + 0.5) * Tiles.Size);
            if (segments.Count == 0 || Math.Max(Math.Abs(cx - camera.X), Math.Abs(cz - camera.Z)) > OsmSignalReach + Tiles.Size * 0.5)
                continue;
            if (!_osmSignals.TryGetValue(tile, out var signals))
            {
                try
                {
                    signals = TileFiles.ReadSignals(tile);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
                {
                    RailWerkz.Core.Logging.Log.Warn($"{TileFiles.SignalsFile}: {TileFiles.NameOf(tile)}: {e.Message}");
                    signals = [];
                }

                _osmSignals[tile] = signals;
            }

            foreach (var signal in signals)
            {
                var marker = new OsmMarker(signal, tile.I * Tiles.Size + signal.X, -tile.J * Tiles.Size - signal.Y, (signal.DX, -signal.DY));
                if (!OsmGoverned(marker, marker.Way) || signal.Both && !OsmGoverned(marker, (-marker.Way.X, -marker.Way.Z)))
                    _osmShown.Add(marker);
            }
        }

        return _osmShown;
    }

    /// Whether a signal on screen near an OpenStreetMap signal's marker already governs a way it's for.
    private bool OsmGoverned(OsmMarker marker, (double X, double Z) way)
    {
        foreach (var s in _visibleSignals)
            if (_world.Track.Nodes.TryGetValue(s.Joint, out var j) && Math.Abs(j.X - marker.X) < OsmSignalThere && Math.Abs(j.Z - marker.Z) < OsmSignalThere
                && WayOf(s.Facing) is var w && w.X * way.X + w.Z * way.Z > 0.5)
                return true;
        return false;
    }

    /// The OpenStreetMap signal's marker under the pointer, if one is near enough on screen.
    private OsmMarker? OsmMarkerUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        OsmMarker? best = null;
        var nearest = S(EndPickPixels);
        foreach (var marker in OsmMarkersShown(source))
            if (Project(Lifted(source, (marker.X, marker.Z), 0.3), origin, size) is { } at && float2.Distance(at, mouse) is var d && d < nearest)
                (best, nearest) = (marker, d);
        return best;
    }

    /// Signals put down where OpenStreetMap has one, as one change: a joint on the track nearest it (one within OsmJointNear kept), and
    /// a signal of the head type chosen governing each way it's for that none does yet, on the side it's tagged (the right, untagged);
    /// the last selected.
    private void PlaceFromOsm(OsmMarker marker)
    {
        var at = (marker.X, marker.Z);
        if (_world.Track.SegmentsNear(at, OsmTrackNear).MinBy(s => s.Part.DistanceTo(at)) is not { } on)
            return;
        var point = on.Part.At(on.Part.NearestShare(at));
        BeginChange();
        var joint = ((TrackNode[])[on.From, on.To]).Where(n => n.CircuitJoint && Math.Sqrt((n.X - point.X) * (n.X - point.X) + (n.Z - point.Z) * (n.Z - point.Z)) < OsmJointNear)
            .FirstOrDefault() ?? _world.Track.PlaceJoint(on, point);
        if (joint is not null)
        {
            // (On the side OpenStreetMap has it, else the track's field side: FieldSide.)
            Hand? tagged = marker.Signal.Position switch { "left" => Hand.Left, "right" => Hand.Right, _ => null };
            var ways = marker.Signal.Both ? (ReadOnlySpan<(double X, double Z)>)[marker.Way, (-marker.Way.X, -marker.Way.Z)] : [marker.Way];
            foreach (var way in ways)
            {
                var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? d.X * way.X + d.Z * way.Z : double.MinValue);
                if (onto is null || _world.Track.SignalsAt(joint).Any(s => _world.Track.FacingSegment(s) == onto))
                    continue;
                _selectedSignal = _world.Track.PlaceSignal(joint, onto, tagged ?? _world.Track.FieldSide(joint, onto), _signalType);
            }
        }

        EndChange();
    }

    /// How high over the ground a signal's foot is (on a bridge, the catwalk; a mast's, the ground).
    private static double FootLift(bool onBridge) => onBridge ? SignalMeshes.Floor : 0.0;

    /// The signal under the pointer: its mast's foot or head within reach on screen.
    private TrackSignal? SignalUnderPointer(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        TrackSignal? best = null;
        var nearest = S(EndPickPixels);
        foreach (var signal in _visibleSignals)
        {
            if (_world.Track.MastOf(signal) is not { } mast || Project(Lifted(source, mast.At, FootLift(mast.OnBridge)), origin, size) is not { } foot)
                continue;
            var top = Project(Lifted(source, mast.At, FootLift(mast.OnBridge) + MastHeight), origin, size) ?? foot;
            var distance = DistanceToLine(mouse, foot, top);
            if (distance < nearest)
                (best, nearest) = (signal, distance);
        }

        return best;
    }

    /// A place in the route's metres in the world, so high over the ground.
    private static (double X, double Y, double Z) Lifted(TerrainSource source, (double X, double Z) p, double height)
    {
        var (x, y, z) = Ground(source, p);
        return (x, y + height, z);
    }

    /// The route of the signal selected lit; editing, a ring at each signal's foot to pick it by (the one selected in the accent); where
    /// one would go, faint (a mast with its heads); the bridges.
    private void DrawSignals(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var selected = SignalKept() ? _selectedSignal : null;
        if (selected is not null && _selectedRoute >= 0 && _world.Track.RoutesOf(selected) is var routes && _selectedRoute < routes.Count)
            foreach (var segment in routes[_selectedRoute].Path)
                DrawPart(draw, source, segment.Part, origin, size, Rgba.White, S(5f));

        if (_tool == Tool.Signalling && !_signallingPlace)
            foreach (var signal in _visibleSignals)
                if (_world.Track.MastOf(signal) is { } mast && Project(Lifted(source, mast.At, FootLift(mast.OnBridge) + (mast.OnBridge ? 0.0 : 0.3)), origin, size) is { } foot)
                {
                    RingDot(draw, foot, ReferenceEquals(signal, selected));
                }

        // (OpenStreetMap's signals on the Signals page: a marker, an arrow each way it's for; the one under the pointer ringed.)
        if (_tool == Tool.Signalling && _signallingPlace && _signalPage == SignalPage.Signals && !_placeBridges && !_placeHouses)
            foreach (var marker in OsmMarkersShown(source))
            {
                if (Project(Lifted(source, (marker.X, marker.Z), 0.3), origin, size) is not { } dot)
                    continue;
                var lit = _osmHovered is { } hover && hover.Signal.Id == marker.Signal.Id;
                var mark = Rgba.Hex(0xD65CFF);
                foreach (var sign in marker.Signal.Both ? (ReadOnlySpan<double>)[1.0, -1.0] : [1.0])
                    if (Project(Lifted(source, (marker.X + marker.Way.X * 8.0 * sign, marker.Z + marker.Way.Z * 8.0 * sign), 0.3), origin, size) is { } tip)
                        Arrow(draw, dot, tip, mark, lit);
                draw.AddQuadFilled(dot + new float2(0f, -S(6f)), dot + new float2(S(6f), 0f), dot + new float2(0f, S(6f)), dot + new float2(-S(6f), 0f), Rgba.Hex(0x101114, 0.85f));
                draw.AddQuadFilled(dot + new float2(0f, -S(4f)), dot + new float2(S(4f), 0f), dot + new float2(0f, S(4f)), dot + new float2(-S(4f), 0f), mark);
                if (lit)
                    draw.AddCircle(dot, S(10f), Rgba.White, 0, S(2f));
            }

        if (_tool == Tool.Signalling && _signalPage == SignalPage.Signals && _signalGhost is { } ghost && _world.Track.MastOf(ghost) is { } at)
            Mast(draw, source, at.At, at.Way, ghost.Heads, Rgba.White, false, 0.6f, origin, size);
        if (_tool == Tool.Signalling)
            DrawSignalGizmo(draw, source, origin, size);
        DrawBridges(draw, source, origin, size);
        DrawHouses(draw, source, origin, size);
    }



    /// A signal's mast: a post (a dwarf's short) with its heads down from the top (a colour light's a rounded box of lamps, a
    /// searchlight's one lamp in a ring, a dwarf's a low box), and an arrow at its foot along the track the way it governs.
    private void Mast(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, (double X, double Z) way, SignalType[] heads, Rgba lamp,
        bool selected, float alpha, float2 origin, float2 size)
    {
        var height = heads.All(TrackSignal.IsDwarf) ? 1.0 : MastHeight;
        if (Project(Ground(source, at), origin, size) is not { } foot || Project(Lifted(source, at, height), origin, size) is not { } top)
            return;
        var dark = Rgba.Hex(0x101114, 0.85f * alpha);
        draw.AddLine(foot, top, dark, S(5f));
        draw.AddLine(foot, top, Rgba.Hex(0xB4B6BA, alpha), S(2.5f));
        var lit = lamp.WithAlpha(alpha);
        for (var k = 0; k < heads.Length; k++)
        {
            var head = top + new float2(0f, S(13f) * k);
            switch (heads[k])
            {
                case SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour:
                    draw.AddRectFilled(head - new float2(S(4.5f), S(6f)), head + new float2(S(4.5f), S(6f)), dark, S(2f));
                    draw.AddCircleFilled(head - new float2(0f, S(2.5f)), S(2f), lit);
                    draw.AddCircleFilled(head + new float2(0f, S(2.5f)), S(2f), lit.WithAlpha(0.45f * alpha));
                    break;
                case SignalType.Searchlight:
                    draw.AddCircleFilled(head, S(6f), dark);
                    draw.AddCircle(head, S(5f), Rgba.Hex(0xB4B6BA, alpha), 0, S(1f));
                    draw.AddCircleFilled(head, S(3f), lit);
                    break;
                default:
                    draw.AddRectFilled(head - new float2(S(6f), S(4f)), head + new float2(S(6f), S(4f)), dark, S(1.5f));
                    draw.AddCircleFilled(head, S(2f), lit);
                    break;
            }
        }

        if (selected)
            draw.AddRect(top - new float2(S(9f), S(10f)), top + new float2(S(9f), S(13f) * (heads.Length - 1) + S(10f)), Rgba.White, S(3f), ImDrawFlags.None, S(2f));
        if (Project(Ground(source, (at.X + way.X * 6.0, at.Z + way.Z * 6.0)), origin, size) is { } tip)
            Arrow(draw, foot, tip, Rgba.Hex(0xB4B6BA, alpha), false);
    }

    /// How the AI dispatcher uses a controlled signal's route (RouteRule): its use, and the symbols it's for (space between them; a
    /// symbol's start takes all it starts: Q1 for Q1xx), only them or them first.
    private void RouteRuleOf(TrackSignal signal, SignalRoute route, float width, Action<TrackSignal> change)
    {
        var key = RouteRule.KeyOf(route);
        var rule = signal.RuleOf(route) ?? new RouteRule(key, RouteUse.Normal, [], false);
        void Set(RouteRule to) => change(signal with
        {
            Rules = [.. signal.Rules.Where(r => r.To != key), .. to.Use != RouteUse.Normal || to.Symbols.Length > 0 ? [to] : Array.Empty<RouteRule>()],
        });

        var gap = S(4f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(6f)));
        Heading("AI use");
        var quarter = new float2((width - gap * 3f) / 4f, 0f);
        foreach (var (use, name) in (ReadOnlySpan<(RouteUse, string)>)[(RouteUse.Normal, "Normal"), (RouteUse.Preferred, "Preferred"), (RouteUse.LastResort, "Last resort"), (RouteUse.Never, "Never")])
        {
            if (use != RouteUse.Normal)
                ImGui.SameLine();
            if (Segment($"{name}##routeuse", rule.Use == use, quarter, Accent) && rule.Use != use)
                Set(rule with { Use = use });
        }

        Heading("Symbols");
        if (TextBox($"routesymbols{signal.Id}.{key}", string.Join(' ', rule.Symbols), width, 256) is { } typed)
            Set(rule with { Symbols = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries) });
        if (rule.Symbols.Length > 0)
        {
            var half = new float2((width - gap) * 0.5f, 0f);
            if (Segment("Only these##routeonly", rule.Only, half, Accent) && !rule.Only)
                Set(rule with { Only = true });
            ImGui.SameLine();
            if (Segment("These first##routeonly", !rule.Only, half, Accent) && rule.Only)
                Set(rule with { Only = false });
        }

        ImGui.PopStyleVar(2);
    }

    /// The signal selected, in the Inspector: what it is; what it shows on the track as it's laid (its aspect, the rule and its rule set,
    /// and why it's at stop where it is); its kind, type, heads, side and aspects, and turning it round; its routes, any of which lights
    /// on the track when clicked; where it is.
    private void InspectSignal(TrackSignal signal, float width)
    {
        if (_v4)
        {
            SignalProperties(signal, width, Change);
            SignalRoutes(signal, width, Change);
            return;
        }

        Title($"Signal {signal.Id}", $"{signal.Kind} · {signal.Heads.Length} {(signal.Heads.Length == 1 ? "head" : "heads")}");
        var shown = _interlocking.Shown(signal);
        Heading("Shows");
        var showsRows = new List<(string, string)>
        {
            ("Aspect", shown.Aspect is { } aspect ? $"{aspect.Name} ({aspect.Rule})" : "Stop"),
            ("Lamps", shown.Display is { } display ? string.Join(' ', display.Lamps) + (display.Orbit is { } orbit ? $" · {orbit}" : "") : "Red"),
            ("Rules", shown.Rules.Name),
        };
        if (shown.Route is { } lined && Interlocking.RouteSpeed(lined) is var speed && double.IsFinite(speed))
            showsRows.Add(("Route", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Diverging, {RailWerkz.Core.Settings.Units.Speed(speed / RailWerkz.Core.Settings.Units.MphPerMetrePerSecond)}")));
        if (shown.Why.Length > 0)
            showsRows.Add(("At stop", shown.Why));
        // (What its routes call for that its heads can't show: set by hand, or styled, short of them.)
        foreach (var missing in _interlocking.CantShow(signal))
            showsRows.Add(("Can't show", missing));
        Rows("##signalshows", [.. showsRows], width);

        var gap = S(4f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(6f)));
        var half = new float2((width - gap) * 0.5f, 0f);
        void Change(TrackSignal changed)
        {
            BeginChange();
            _world.Track.Replace(signal, changed);
            EndChange();
            _selectedSignal = changed;
        }

        Heading("Kind");
        foreach (var kind in (ReadOnlySpan<SignalKind>)[SignalKind.Automatic, SignalKind.Controlled])
        {
            if (kind == SignalKind.Controlled)
                ImGui.SameLine();
            if (Segment($"{kind}##inspectkind", signal.Kind == kind, half, Accent) && signal.Kind != kind)
                Change(signal with { Kind = kind });
        }

        // (How many heads, then each one's type, top first.)
        // (A dwarf's one head, and a colour position light's; a mast's, as many as it's given. Made a dwarf or a colour position light, a
        // signal's heads are that one head; a dwarf made anything else, its one head that.)
        // (Auto: as many as its routes need, worked out again as the track round it changes; a number, set by hand and kept.)
        if (!signal.Dwarf && !signal.Heads.Contains(SignalType.ColorPositionLight))
        {
            Heading("Heads");
            var quarter = new float2((width - gap * 3f) / 4f, 0f);
            if (Segment("Auto##inspectheads", !signal.HeadsSet, quarter, Accent) && signal.HeadsSet)
                Change(signal with { HeadsSet = false });
            for (var n = 1; n <= 3; n++)
            {
                ImGui.SameLine();
                if (Segment($"{n}##inspectheads", signal.HeadsSet && signal.Heads.Length == n, quarter, Accent) && !(signal.HeadsSet && signal.Heads.Length == n))
                    Change(signal with { HeadsSet = true, Heads = [.. Enumerable.Range(0, n).Select(k => k < signal.Heads.Length ? signal.Heads[k] : signal.Heads[^1])] });
            }
        }

        for (var h = 0; h < signal.Heads.Length; h++)
        {
            Heading(signal.Heads.Length == 1 ? "Head" : h == 0 ? "Top head" : h == signal.Heads.Length - 1 ? "Bottom head" : "Middle head");
            if (HeadChoice($"inspecthead{h}", signal.Heads[h], width) is { } type)
            {
                var heads = signal.Heads.ToArray();
                heads[h] = type;
                // (Styled by hand: its count kept as it is from now on, Auto no longer changing it.)
                Change(signal with { HeadsSet = true, Heads = TrackSignal.IsDwarf(type) ? [type] : signal.Dwarf ? [type] : TrackSignal.MastOf(heads) });
            }
        }

        // (On its own mast, or the bridge over its joint, if there's one.)
        var over = _world.Track.Nodes.TryGetValue(signal.Joint, out var at) ? BridgeOver((at.X, at.Z)) : null;
        Heading("Mount");
        if (Segment("Mast##inspectmount", signal.Bridge == 0, half, Accent) && signal.Bridge != 0)
            Change(signal with { Bridge = 0 });
        ImGui.SameLine();
        ImGui.BeginDisabled(over is null && signal.Bridge == 0);
        if (Segment("Bridge##inspectmount", signal.Bridge != 0, half, Accent) && signal.Bridge == 0 && over is not null)
            Change(signal with { Bridge = over.Id });
        ImGui.EndDisabled();

        Heading("Side");
        foreach (var side in (ReadOnlySpan<Hand>)[Hand.Left, Hand.Right])
        {
            if (side == Hand.Right)
                ImGui.SameLine();
            if (Segment($"{side}##inspectside", signal.Side == side, half, Accent) && signal.Side != side)
                Change(signal with { Side = side });
        }

        // (Three-aspect, or four: a four-aspect signal's Clear needs the next signal not at Approach.)
        Heading("Aspects");
        foreach (var aspects in (ReadOnlySpan<int>)[3, 4])
        {
            if (aspects == 4)
                ImGui.SameLine();
            if (Segment($"{aspects}-aspect##inspectaspects", signal.Aspects == aspects, half, Accent) && signal.Aspects != aspects)
                Change(signal with { Aspects = aspects });
        }

        // (A radio's antenna on its mast's cap: set by hand, else one of TrackSignal.AntennaHeads heads or more has one.)
        if (!signal.Dwarf)
        {
            ImGui.Dummy(new float2(0f, S(2f)));
            var antenna = signal.HasAntenna;
            if (ImGui.Checkbox("Radio antenna##inspectantenna", ref antenna))
                Change(signal with { Antenna = antenna });
        }

        // (Turned round: governing the other way across its joint, if track leaves that way.)
        ImGui.Dummy(new float2(0f, S(2f)));
        var behind = _world.Track.Nodes.TryGetValue(signal.Joint, out var joint)
            ? joint.Segments.Where(s => s != _world.Track.FacingSegment(signal)).MaxBy(s => Leaving(s, joint) is var d ? -(d.X * WayOf(signal.Facing).X + d.Z * WayOf(signal.Facing).Z) : 0.0)
            : null;
        ImGui.BeginDisabled(behind is null);
        if (Press("Turn round##turnsignal", new float2(width, 0f)) && behind is not null && joint is not null)
            Change(signal with { Facing = BearingOf(Leaving(behind, joint)) });
        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);

        SignalRoutes(signal, width, Change);
    }

    /// Every route a signal can clear: where to, how far, its circuits and the junctions it sets; then where it is.
    private void SignalRoutes(TrackSignal signal, float width, Action<TrackSignal> change)
    {
        Heading("Routes");
        var routes = _world.Track.RoutesOf(signal);
        for (var k = 0; k < routes.Count; k++)
        {
            var route = routes[k];
            var to = route.Next is { } next ? $"Signal {next.Id}" : "End of track";
            var circuits = route.Path.Select(_world.Track.CircuitOf).Distinct().Count();
            var sets = route.Switches.Count == 0 ? "no junctions"
                : string.Join(", ", route.Switches.Select(s => $"{NameOf(s.Junction)} {RouteNames(s.Junction.Kind)[Math.Min(s.Set, RouteNames(s.Junction.Kind).Length - 1)].ToLowerInvariant()}"));
            if (ImGui.Selectable($"To {to} · {Distance(route.Length)}##route{k}", _selectedRoute == k))
                _selectedRoute = _selectedRoute == k ? -1 : k;
            ImGui.TextColored(TextDim.Float4, $"   {circuits} {(circuits == 1 ? "circuit" : "circuits")} · {sets}");
            if (_selectedRoute == k && signal.Kind == SignalKind.Controlled)
                RouteRuleOf(signal, route, width, change);
        }

        if (_world.Track.Nodes.TryGetValue(signal.Joint, out var joint))
            Location((joint.X, joint.Z), joint.Y, width);
    }
}
