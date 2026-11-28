using Brutal.ImGuiApi;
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
/// one selected.
public sealed partial class EditorScreen
{
    private enum SignalPage { Circuits, Signals }
    private SignalPage _signalPage = SignalPage.Circuits;

    /// Whether the Signalling tool places (joints, signals) or edits what's there.
    private bool _signallingPlace = true;

    /// The type a signal placed has for its heads.
    private SignalType _signalType = SignalType.ColorLight;

    private TrackSignal? _selectedSignal;

    /// The route of the signal selected lit on the track, if one is (its place among the signal's routes).
    private int _selectedRoute = -1;

    /// The signals in tiles on screen this frame.
    private readonly List<TrackSignal> _visibleSignals = [];

    /// The signal that would go down this frame (no id yet), if the pointer's by a joint.
    private TrackSignal? _signalGhost;

    /// How near the pointer has to be to a joint on screen to put a signal at it, pixels.
    private const float JointPickPixels = 32f;

    /// How far beside the track a signal's mast stands (a dwarf), and how tall it's taken to be for picking it, metres.
    private const double MastOffset = 3.0, MastHeight = 5.0;

    /// Where a dwarf stands: on the ballast's shoulder just past the ties' ends (from the track's middle), its foot on the ballast there
    /// (over the formation: the crib's top, down the shoulder's slope of 1 in 2 past its flat).
    private const double DwarfOffset = 1.75;
    private static readonly double DwarfRise = TrackMesh.Crib - Math.Max(DwarfOffset - TrackMesh.Shoulder, 0.0) * 0.5;

    private static readonly Rgba AutomaticColor = Rgba.Hex(0x4CC38A), ControlledColor = Rgba.Hex(0xE5484D);

    /// The kinds of head as they're chosen (a dwarf's kind apart), and a dwarf's kinds.
    private static readonly (SignalType Type, string Name)[] SignalTypes =
        [(SignalType.ColorLight, "Color light"), (SignalType.Searchlight, "Searchlight"), (SignalType.Dwarf, "Dwarf")];
    private static readonly (SignalType Type, string Name)[] DwarfKinds =
        [(SignalType.Dwarf, "1 head"), (SignalType.DwarfTwo, "2 heads"), (SignalType.DwarfThree, "3 lights")];

    /// Head type (and a colour light's lights, or a dwarf's kind) as rows of choices; the type chosen, if one is. (A dwarf's a signal's
    /// only head.)
    private static SignalType? HeadChoice(string id, SignalType type, float width)
    {
        var third = new float2((width - S(16f)) / 3f, 0f);
        SignalType? chosen = null;
        for (var k = 0; k < SignalTypes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            var on = SignalTypes[k].Type switch
            {
                SignalType.Dwarf => TrackSignal.IsDwarf(type),
                SignalType.ColorLight => type is SignalType.ColorLight or SignalType.ColorLightTwo,
                _ => type == SignalTypes[k].Type,
            };
            if (Segment($"{SignalTypes[k].Name}##{id}type", on, third, Accent) && !on)
                chosen = SignalTypes[k].Type;
        }

        if (type is SignalType.ColorLight or SignalType.ColorLightTwo)
        {
            var half = new float2((width - S(8f)) * 0.5f, 0f);
            if (Segment($"3 lights##{id}lights", type == SignalType.ColorLight, half, Accent) && type != SignalType.ColorLight)
                chosen = SignalType.ColorLight;
            ImGui.SameLine();
            if (Segment($"2 lights##{id}lights", type == SignalType.ColorLightTwo, half, Accent) && type != SignalType.ColorLightTwo)
                chosen = SignalType.ColorLightTwo;
            return chosen;
        }

        if (!TrackSignal.IsDwarf(type))
            return chosen;
        for (var k = 0; k < DwarfKinds.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{DwarfKinds[k].Name}##{id}dwarf", type == DwarfKinds[k].Type, third, Accent) && type != DwarfKinds[k].Type)
                chosen = DwarfKinds[k].Type;
        }

        return chosen;
    }

    /// Whether the signal selected is still there as it was.
    private bool SignalKept() => _selectedSignal is { } s && _network.Signals.TryGetValue(s.Id, out var known) && ReferenceEquals(known, s);

    /// The Signalling window: Place or Edit across the top, Circuits or Signals under it, then the page chosen.
    private void DrawSignallingWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Signalling", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Place##signalling", _signallingPlace, half, Accent))
            _signallingPlace = true;
        ImGui.SameLine();
        if (Segment("Edit##signalling", !_signallingPlace, half, Accent))
            _signallingPlace = false;
        if (!_signallingPlace)
        {
            ImGui.PopStyleVar(2);
            ImGui.End();
            return;
        }
        Section("Object");
        if (Segment("Circuits", _signalPage == SignalPage.Circuits, half, Accent))
            _signalPage = SignalPage.Circuits;
        ImGui.SameLine();
        if (Segment("Signals", _signalPage == SignalPage.Signals, half, Accent))
            _signalPage = SignalPage.Signals;

        if (_signalPage == SignalPage.Circuits)
            DrawCircuitsPage(width);
        else
            DrawSignalsPage(width);
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Signals page: whether signals or bridges are put down; for signals, the type (and a dwarf's kind) a signal placed
    /// has for its heads (a yard's, a siding's or an industry's is a dwarf whatever).
    private void DrawSignalsPage(float width)
    {
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        Section("Place");
        if (Segment("Signal##signalplace", !_placeBridges, half, Accent))
            _placeBridges = false;
        ImGui.SameLine();
        if (Segment("Bridge##signalplace", _placeBridges, half, Accent))
            _placeBridges = true;
        if (_placeBridges)
            return;
        Section("Head type");
        if (HeadChoice("signalhead", _signalType, width) is { } type)
            _signalType = type;
    }

    /// Once a frame in 3D with the Signalling tool: its page's input (circuits, or signals).
    private void SignallingInput(bool over)
    {
        _signalGhost = null;
        _bridgeGhost = null;
        if (_tool != Tool.Signalling || !_world3D || _terrain is not { } terrain)
        {
            (_jointGhost, _jointSliding, _bridgeStart) = (null, false, null);
            return;
        }

        if (!_signallingPlace || _signalPage != SignalPage.Signals || !_placeBridges)
            _bridgeStart = null;
        if (!_signallingPlace)
            SignallingEdit(over, terrain.Source);
        else if (_signalPage == SignalPage.Circuits)
            CircuitInput(over, terrain.Source);
        else if (_placeBridges)
            BridgeInput(over, terrain.Source);
        else
            SignalInput(over, terrain.Source);
    }

    /// Editing, once a frame: the joint selected slid while its arrow's held; Delete takes the signal, bridge or joint selected away; a
    /// click takes the joint's arrow, or selects what's under it: a signal's mast, a bridge, a joint, or the track (its circuit).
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

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            BeginChange();
            if (SignalKept() && _selectedSignal is { } signal)
                _network.RemoveSignal(signal);
            else if (ObjectKept() && _selectedObject is { Kind: ObjectKind.SignalBridge } doomedBridge)
                _network.DeleteObject(doomedBridge);
            else if (SelectedJoint is { } joint)
                _network.RemoveJoint(joint, HeightAt(source));
            EndChange();
            (_selectedSignal, _selectedJoint, _selectedObject) = (null, null, null);
        }

        if (!over || _looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || TakeJointArrow(io.MousePos, source, origin, size))
            return;
        var mast = SignalUnderPointer(io.MousePos, source, origin, size);
        var bridge = mast is null ? BridgeUnderPointer(io.MousePos, source, origin, size) : null;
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
            _network.RemoveSignal(doomed);
            EndChange();
            _selectedSignal = null;
        }

        if (!over || _looking)
            return;
        var hovered = SignalUnderPointer(io.MousePos, source, origin, size);
        if (_signallingPlace && hovered is null && NearestNode(io.MousePos, n => n.CircuitJoint, JointPickPixels) is { } joint && _pointerGround is { } ground &&
            joint.Segments.Count > 0)
        {
            // (Governing travel across the joint towards the pointer, on the side of the track it's on: one of four corners round it.)
            var p = ToRoute(source, ground.X, ground.Z);
            var (dx, dz) = (p.X - joint.X, p.Z - joint.Z);
            var onto = joint.Segments.MaxBy(s => Leaving(s, joint) is var d ? d.X * dx + d.Z * dz : 0.0)!;
            var left = JunctionGeometry.LeftOf(Leaving(onto, joint));
            var side = (p.X - joint.X) * left.X + (p.Z - joint.Z) * left.Z >= 0.0 ? Hand.Left : Hand.Right;
            _signalGhost = _network.SignalFor(joint, onto, side, _signalType) with { Bridge = BridgeOver((joint.X, joint.Z))?.Id ?? 0 };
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
        var at = _network.Nodes[ghost.Joint];
        if (_network.SignalsAt(at).FirstOrDefault(s => WayOf(s.Facing) is var w && w.X * way.X + w.Z * way.Z > 0.0) is { } there)
        {
            _selectedSignal = there;
            return;
        }

        BeginChange();
        if (_network.FacingSegment(ghost) is { } governed)
        {
            var placed = _network.PlaceSignal(at, governed, ghost.Side, _signalType);
            if (ghost.Bridge != 0)
                _network.Replace(placed, placed = placed with { Bridge = ghost.Bridge });
            _selectedSignal = placed;
        }

        EndChange();
    }

    /// Where a signal stands (the route's metres), the way it governs, its foot's height (a mast's, the track's by it; on a bridge, the
    /// bridge's deck) and whether it's on a bridge, if its joint's in.
    private ((double X, double Z) At, (double X, double Z) Way, double Y, bool OnBridge)? MastOf(TrackSignal signal)
    {
        if (!_network.Nodes.TryGetValue(signal.Joint, out var joint))
            return null;
        var way = _network.FacingSegment(signal) is { } onto ? Leaving(onto, joint) : WayOf(signal.Facing);
        if (signal.Bridge != 0 && _network.Objects.TryGetValue(signal.Bridge, out var bridge))
        {
            // (On the gantry over its track, at its catwalk.)
            return (OnBridge(bridge, (joint.X, joint.Z)), way, bridge.Y + SignalMeshes.Floor, true);
        }
        // (A dwarf stands nearer the track than a mast, in the ballast.)
        var side = JunctionGeometry.SideOf(way, signal.Side);
        var (offset, rise) = signal.Dwarf ? (DwarfOffset, DwarfRise) : (MastOffset, 0.0);
        return ((joint.X + side.X * offset, joint.Z + side.Z * offset), way, joint.Y + rise, false);
    }

    /// Every signal as it's drawn (SignalMeshes): where it stands, its heads facing the trains coming to it (against the way it
    /// governs), lit stop if it's Controlled, clear if Automatic.
    private IEnumerable<SignalPlacement> SignalPlacements()
    {
        foreach (var signal in _network.Signals.Values)
            if (MastOf(signal) is { } at)
                yield return new SignalPlacement(Tiles.Under(at.At), at.At.X, at.Y, at.At.Z, -at.Way.X, -at.Way.Z, string.Join(' ', signal.Heads),
                    at.OnBridge, signal.Kind == SignalKind.Automatic);
    }

    /// Every signal bridge as it's drawn (SignalMeshes), as tall as the most heads a signal on it has need.
    private IEnumerable<BridgePlacement> BridgePlacements()
    {
        var heads = _network.Signals.Values.Where(s => s.Bridge != 0).GroupBy(s => s.Bridge).ToDictionary(g => g.Key, g => g.Max(s => s.Heads.Length));
        return _network.Objects.Values.Where(o => o.Kind == ObjectKind.SignalBridge)
            .Select(o => new BridgePlacement(o.Tile, o.X, o.Y, o.Z, o.Heading, o.Leg, heads.GetValueOrDefault(o.Id, 1)));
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
            if (MastOf(signal) is not { } mast || Project(Lifted(source, mast.At, FootLift(mast.OnBridge)), origin, size) is not { } foot)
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
        if (selected is not null && _selectedRoute >= 0 && _network.RoutesOf(selected) is var routes && _selectedRoute < routes.Count)
            foreach (var segment in routes[_selectedRoute].Path)
                DrawPart(draw, source, segment.Part, origin, size, Rgba.White, S(5f));

        if (_tool == Tool.Signalling && !_signallingPlace)
            foreach (var signal in _visibleSignals)
                if (MastOf(signal) is { } mast && Project(Lifted(source, mast.At, FootLift(mast.OnBridge) + (mast.OnBridge ? 0.0 : 0.3)), origin, size) is { } foot)
                {
                    var color = ReferenceEquals(signal, selected) ? Accent : Rgba.Hex(0xD8DADF);
                    draw.AddCircle(foot, S(9f), Rgba.Hex(0x101114, 0.6f), 0, S(4f));
                    draw.AddCircle(foot, S(9f), color, 0, S(2f));
                    draw.AddCircleFilled(foot, S(3f), color);
                }

        if (_tool == Tool.Signalling && _signalPage == SignalPage.Signals && _signalGhost is { } ghost && MastOf(ghost) is { } at)
            Mast(draw, source, at.At, at.Way, ghost.Heads, Rgba.White, false, 0.6f, origin, size);
        DrawBridges(draw, source, origin, size);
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
                case SignalType.ColorLight or SignalType.ColorLightTwo:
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

    /// The signal selected, in the Inspector: what it is; its kind, type, heads and side, and turning it round; its routes, any of
    /// which lights on the track when clicked; where it is.
    private void InspectSignal(TrackSignal signal, float width)
    {
        Title($"Signal {signal.Id}", $"{signal.Kind} · {signal.Heads.Length} {(signal.Heads.Length == 1 ? "head" : "heads")}");

        var gap = S(4f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0f, S(6f)));
        var half = new float2((width - gap) * 0.5f, 0f);
        var third = new float2((width - gap * 2f) / 3f, 0f);
        void Change(TrackSignal changed)
        {
            BeginChange();
            _network.Replace(signal, changed);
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
        // (A dwarf's one head; a mast's, as many as it's given. Made a dwarf, a signal's heads are that one dwarf; a dwarf made anything
        // else, its one head that.)
        if (!signal.Dwarf)
        {
            Heading("Heads");
            for (var n = 1; n <= 3; n++)
            {
                if (n > 1)
                    ImGui.SameLine();
                if (Segment($"{n}##inspectheads", signal.Heads.Length == n, third, Accent) && signal.Heads.Length != n)
                    Change(signal with { Heads = [.. Enumerable.Range(0, n).Select(k => k < signal.Heads.Length ? signal.Heads[k] : signal.Heads[^1])] });
            }
        }

        for (var h = 0; h < signal.Heads.Length; h++)
        {
            Heading(signal.Heads.Length == 1 ? "Head" : h == 0 ? "Top head" : h == signal.Heads.Length - 1 ? "Bottom head" : "Middle head");
            if (HeadChoice($"inspecthead{h}", signal.Heads[h], width) is { } type)
            {
                var heads = signal.Heads.ToArray();
                heads[h] = type;
                Change(signal with { Heads = TrackSignal.IsDwarf(type) ? [type] : signal.Dwarf ? [type] : heads });
            }
        }

        // (On its own mast, or the bridge over its joint, if there's one.)
        var over = _network.Nodes.TryGetValue(signal.Joint, out var at) ? BridgeOver((at.X, at.Z)) : null;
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

        // (Turned round: governing the other way across its joint, if track leaves that way.)
        ImGui.Dummy(new float2(0f, S(2f)));
        var behind = _network.Nodes.TryGetValue(signal.Joint, out var joint)
            ? joint.Segments.Where(s => s != _network.FacingSegment(signal)).MaxBy(s => Leaving(s, joint) is var d ? -(d.X * WayOf(signal.Facing).X + d.Z * WayOf(signal.Facing).Z) : 0.0)
            : null;
        ImGui.BeginDisabled(behind is null);
        if (ImGui.Button("Turn round##turnsignal", new float2(width, 0f)) && behind is not null && joint is not null)
            Change(signal with { Facing = BearingOf(Leaving(behind, joint)) });
        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);

        // (Every route it can clear: where to, how far, its circuits and the junctions it sets.)
        Heading("Routes");
        var routes = _network.RoutesOf(signal);
        for (var k = 0; k < routes.Count; k++)
        {
            var route = routes[k];
            var to = route.Next is { } next ? $"Signal {next.Id}" : "End of track";
            var circuits = route.Path.Select(_network.CircuitOf).Distinct().Count();
            var sets = route.Switches.Count == 0 ? "no junctions"
                : string.Join(", ", route.Switches.Select(s => $"{NameOf(s.Junction)} {RouteNames(s.Junction.Kind)[Math.Min(s.Set, RouteNames(s.Junction.Kind).Length - 1)].ToLowerInvariant()}"));
            if (ImGui.Selectable($"To {to} · {Distance(route.Length)}##route{k}", _selectedRoute == k))
                _selectedRoute = _selectedRoute == k ? -1 : k;
            ImGui.TextColored(TextDim.Float4, $"   {circuits} {(circuits == 1 ? "circuit" : "circuits")} · {sets}");
        }

        if (joint is not null)
            Location((joint.X, joint.Z), joint.Y, width);
    }
}
