using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Track circuits in the editor. With View > Track circuits on (or with the Signalling tool) every circuit's track is drawn
/// in a colour of its own, and every joint as a bar across the track. Joints are placed by hand on the Signalling tool's Circuits
/// page, or a circuit's split into blocks.
///
/// Place: a joint, faint, follows the pointer along the track, with how far it is each way to the next joint (or the end of the
/// track) beside it; Shift snaps it to the block length from the nearer joint. A click puts it there and selects it; a click on a
/// joint selects it. The joint selected has an arrow along the track: dragging it slides the joint. Delete takes the joint selected
/// off, the two circuits made one. Edit: a click on track selects its circuit, shown in the Inspector, where it can be split into
/// blocks about the block length long. Each is one change to undo.
public sealed partial class EditorScreen
{

    /// How long a block is (Shift's snap, and splitting a circuit into blocks), metres.
    private float _blockLength = 2414f;

    /// Whether every circuit's drawn (View > Track circuits).
    private bool _showCircuits;

    /// A segment of the circuit selected, if one is (the circuit's worked out from it each time); the joint selected, if one is.
    private TrackSegment? _selectedCircuit;
    private TrackNode? _selectedJoint;

    /// Where a joint would go this frame (the segment, the place, the way the track goes there, and how far to the next joint each
    /// way), if the pointer's on track or the joint selected is being slid; and the sliding: the way the arrow points, and where
    /// along it it was taken.
    private (TrackSegment Segment, (double X, double Z) At, (double X, double Z) Way, double Ahead, double Behind)? _jointGhost;
    private bool _jointSliding;
    private (double X, double Z) _jointWay;
    private double _jointGrab;

    private bool CircuitsShown => _showCircuits || _tool == Tool.Signalling;


    /// The circuit selected, if its segment's still there.
    private TrackCircuit? SelectedCircuit =>
        _selectedCircuit is { } segment && _world.Track.Segments.ContainsKey(segment.Id) ? _world.Track.CircuitOf(segment) : null;

    /// The joint selected, if it's still there and still a joint.
    private TrackNode? SelectedJoint =>
        _selectedJoint is { CircuitJoint: true } joint && _world.Track.Nodes.ContainsKey(joint.Id) && joint.Segments.Count > 0 ? joint : null;

    /// A circuit's colour: a hue of its own (spread round the wheel by the golden ratio, so circuits side by side seldom match).
    private static Rgba CircuitColor(TrackCircuit circuit)
    {
        var hue = (circuit.Key * 0.6180339887) % 1.0;
        var (r, g, b) = Hsv(hue, 0.65, 0.95);
        return new Rgba((float)r, (float)g, (float)b, 1f);
    }

    private static (double R, double G, double B) Hsv(double h, double s, double v)
    {
        var i = (int)(h * 6.0) % 6;
        var f = h * 6.0 - Math.Floor(h * 6.0);
        var (p, q, t) = (v * (1 - s), v * (1 - f * s), v * (1 - (1 - f) * s));
        return i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
    }

    /// A distance along the track: feet (metres) when it's short, miles (kilometres) when it's long.
    private static string Distance(double metres)
    {
        var c = CultureInfo.InvariantCulture;
        if (Units.Imperial)
            return metres < Units.MetresPerMile * 0.25 ? Units.Length(metres) : string.Create(c, $"{metres / Units.MetresPerMile:0.00} mi");
        return metres < 1000.0 ? Units.Length(metres) : string.Create(c, $"{metres / 1000.0:0.00} km");
    }

    /// The Circuits page: how long a block is.
    private void DrawCircuitsPage(float width)
    {
        Section("Blocks");
        Slider("##blocklength", "Length", ref _blockLength, 400f, 8000f, width, "", true, v => Distance(v));
    }


    /// Once a frame on the Circuits page: the joint selected slid while its arrow's held; where a joint would go worked out; a click
    /// takes the arrow, puts a joint down or selects one (or, with Edit, a circuit); Delete takes the joint selected off.
    private void CircuitInput(bool over, TerrainSource source)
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

        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && SelectedJoint is { } doomed)
        {
            BeginChange();
            _world.Track.RemoveJoint(doomed, HeightAt(source));
            EndChange();
            _selectedJoint = null;
            Sfx.Back();
        }

        var joint = over ? NearestNode(io.MousePos, n => n.CircuitJoint) : null;
        var onArrow = JointArrow(source, origin, size) is { } arrow && DistanceToLine(io.MousePos, arrow.Middle, arrow.Tip) <= S(GizmoPickPixels);
        if (_signallingPlace && over && !_fly.Looking && joint is null && !onArrow)
            _jointGhost = GhostAt(io.MousePos, source, origin, size, io.KeyShift);

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || TakeJointArrow(io.MousePos, source, origin, size))
            return;
        ClearSelection();
        if (joint is not null)
        {
            _selectedJoint = joint;
            return;
        }

        if (_jointGhost is not { } ghost)
            return;
        BeginChange();
        _selectedJoint = _world.Track.PlaceJoint(ghost.Segment, ghost.At);
        EndChange();
    }

    /// A click on the selected joint's arrow takes it, to slide the joint; whether it did.
    private bool TakeJointArrow(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        if (SelectedJoint is not { } held || JointArrow(source, origin, size) is not { } arrow || DistanceToLine(mouse, arrow.Middle, arrow.Tip) > S(GizmoPickPixels))
            return false;
        (_jointSliding, _jointWay, _jointGrab) = (true, TrackNetwork.Forward(held), 0.0);
        if (Pick(mouse, origin, size, source) is { } grabbed)
        {
            var p = source.ToRoute(grabbed.X, grabbed.Z);
            _jointGrab = (p.X - held.X) * _jointWay.X + (p.Z - held.Z) * _jointWay.Z;
        }

        return true;
    }

    /// The joint selected being slid: as far along the track from it as the pointer is along its arrow, either way; let go, moved there.
    private void SlideJoint(TerrainSource source, float2 origin, float2 size)
    {
        if (SelectedJoint is not { } joint)
        {
            _jointSliding = false;
            return;
        }

        if (Pick(ImGui.GetIO().MousePos, origin, size, source) is { } ground)
        {
            var p = source.ToRoute(ground.X, ground.Z);
            var by = (p.X - joint.X) * _jointWay.X + (p.Z - joint.Z) * _jointWay.Z - _jointGrab;
            (double X, double Z) way = by >= 0.0 ? _jointWay : (-_jointWay.X, -_jointWay.Z);
            var leaving = joint.Segments.MaxBy(s => TrackNetwork.Leaving(s, joint) is var d ? d.X * way.X + d.Z * way.Z : 0.0)!;
            if (Math.Abs(by) > 0.01 && TrackNetwork.Along(leaving, leaving.From == joint ? 0.0 : 1.0, leaving.From == joint, Math.Abs(by)) is { } to)
            {
                var t = to.Segment.Part.NearestShare(to.At);
                _jointGhost = (to.Segment, to.At, to.Segment.Part.DirectionAt(t),
                    _world.Track.ToJoint(to.Segment, t, true, joint).Distance, _world.Track.ToJoint(to.Segment, t, false, joint).Distance);
            }
        }

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        _jointSliding = false;
        if (_jointGhost is not { } ghost)
            return;
        BeginChange();
        if (_world.Track.MoveJoint(joint, ghost.Segment, ghost.At, HeightAt(source)) is { } moved)
            _selectedJoint = moved;
        EndChange();
        _jointGhost = null;
    }

    /// The joint selected's arrow on screen, along the track: its middle and its tip.
    private (float2 Middle, float2 Tip)? JointArrow(TerrainSource source, float2 origin, float2 size) =>
        SelectedJoint is { } joint && Gizmo(source, (joint.X, joint.Z), TrackNetwork.Forward(joint), origin, size) is { } gizmo
            ? (gizmo.Middle, gizmo.Forward)
            : null;

    /// Where a joint would go for the pointer: on the track under it, and how far to the next joint each way; snapped (Shift) so the
    /// way to the nearer joint is a block length.
    private (TrackSegment, (double X, double Z), (double X, double Z), double, double)? GhostAt(float2 mouse, TerrainSource source, float2 origin,
        float2 size, bool snap)
    {
        if (_pointerGround is not { } ground || SegmentUnderPointer(mouse, source, origin, size) is not { } segment)
            return null;
        var t = segment.Part.NearestShare(source.ToRoute(ground.X, ground.Z));
        var (ahead, aheadJoint) = _world.Track.ToJoint(segment, t, true);
        var (behind, behindJoint) = _world.Track.ToJoint(segment, t, false);
        if (snap && (aheadJoint is not null || behindJoint is not null))
        {
            // (Towards the nearer joint, or away from it, until it's a block length off.)
            var towardAhead = aheadJoint is not null && (behindJoint is null || ahead <= behind);
            var shift = (towardAhead ? ahead : behind) - _blockLength;
            var forward = towardAhead == shift > 0.0;
            if (TrackNetwork.Along(segment, t, forward, Math.Abs(shift)) is { } snapped)
            {
                segment = snapped.Segment;
                t = segment.Part.NearestShare(snapped.At);
                (ahead, _) = _world.Track.ToJoint(segment, t, true);
                (behind, _) = _world.Track.ToJoint(segment, t, false);
            }
        }

        return (segment, segment.Part.At(t), segment.Part.DirectionAt(t), ahead, behind);
    }

    /// A joint's bar across the track at a place, the track going a way: dark-edged, in a colour.
    private void JointBar(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, (double X, double Z) way, Rgba color, float2 origin, float2 size)
    {
        if (Project(Ground(source, at), origin, size) is not { } centre ||
            Project(Ground(source, (at.X + way.X * 4.0, at.Z + way.Z * 4.0)), origin, size) is not { } ahead)
            return;
        var along = ahead - centre;
        var length = MathF.Sqrt(along.X * along.X + along.Y * along.Y);
        if (length < 1e-3f)
            return;
        var across = new float2(-along.Y, along.X) / length * S(8f);
        draw.AddLine(centre - across, centre + across, Rgba.Hex(0x101114, 0.85f), S(6f));
        draw.AddLine(centre - across, centre + across, color, S(3f));
    }

    /// Every joint on screen (the one selected in the accent, with its arrow), and where a joint would go (or the one selected is
    /// being slid to), faint, with how far it is each way to the next joint beside it, either side along the track.
    private void DrawJoints(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var selected = SelectedJoint;
        foreach (var node in _visibleNodes)
            if (node.CircuitJoint && node.Segments.Count > 0)
                JointBar(draw, source, (node.X, node.Z), TrackNetwork.Forward(node), node != selected ? Rgba.White : _jointSliding ? Accent.WithAlpha(0.4f) : Accent,
                    origin, size);

        if (_tool != Tool.Signalling)
            return;
        if (!_jointSliding && JointArrow(source, origin, size) is { } arrow)
            Arrow(draw, arrow.Middle, arrow.Tip, ForwardColor, DistanceToLine(ImGui.GetIO().MousePos, arrow.Middle, arrow.Tip) <= S(GizmoPickPixels));
        if (_jointGhost is not { } ghost)
            return;
        JointBar(draw, source, ghost.At, ghost.Way, Rgba.White.WithAlpha(0.6f), origin, size);
        if (Project(Ground(source, ghost.At), origin, size) is not { } centre ||
            Project(Ground(source, (ghost.At.X + ghost.Way.X * 4.0, ghost.At.Z + ghost.Way.Z * 4.0)), origin, size) is not { } ahead)
            return;
        var along = ahead - centre;
        along /= MathF.Max(MathF.Sqrt(along.X * along.X + along.Y * along.Y), 1e-3f);
        foreach (var (distance, side) in (ReadOnlySpan<(double, float)>)[(ghost.Ahead, 1f), (ghost.Behind, -1f)])
        {
            var text = Distance(distance);
            var width = ImGui.CalcTextSize(text).X;
            var at = centre + along * side * S(34f) - new float2(width * 0.5f, S(8f));
            Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
            Canvas.Text(draw, Mono, S(12f), at, Rgba.White, text);
        }
    }

    /// The joint selected, in the Inspector: the circuits it parts, how long each is, and where it is.
    private void InspectJoint(TrackNode joint, float width)
    {
        var circuits = joint.Segments.Select(_world.Track.CircuitOf).Distinct().ToList();
        Title("Circuit joint", circuits.Count > 1 ? $"Between {circuits.Count} circuits" : "End of a circuit");
        Heading("Details");
        Rows("##joint", [.. circuits.Select((circuit, k) => ($"Circuit {k + 1}", Distance(circuit.Length)))], width);
        Location((joint.X, joint.Z), joint.Y, width);
    }

    /// The circuit selected, in the Inspector: its length, what bounds it and what's in it; splitting it into blocks; where it is.
    private void InspectCircuit(TrackCircuit circuit, float width)
    {
        var c = CultureInfo.InvariantCulture;
        Title("Track circuit", Distance(circuit.Length));
        Heading("Details");
        var nodes = circuit.Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList();
        var junctions = nodes.Select(_world.Track.JunctionAt).OfType<TrackJunction>().Distinct().Count();
        Rows("##circuit",
        [
            ("Length", Distance(circuit.Length)), ("Joints", circuit.Joints.Count.ToString(c)), ("Free ends", nodes.Count(TrackNetwork.IsFreeEnd).ToString(c)),
            ("Junctions", junctions.ToString(c)), ("Track", string.Join(", ", circuit.Segments.Select(s => s.TrackType).Distinct())),
        ], width);

        // (Into as many equal blocks as the block length goes into it; off where it can't be: a junction in it, a branch, a ring.)
        if (_world.Track.Splittable(circuit))
        {
            Heading("Blocks");
            Slider("##inspectblocklength", "Length", ref _blockLength, 400f, 8000f, width, "", true, v => Distance(v));
            if (_world.Track.Blocks(circuit, _blockLength) is var blocks and > 0 && _world.Terrain is not null)
            {
                ImGui.Dummy(new float2(0f, S(2f)));
                if (ImGui.Button($"Split into {blocks} blocks of {Distance(circuit.Length / blocks)}##splitblocks", new float2(width, 0f)) &&
                    _selectedCircuit is { } segment)
                {
                    BeginChange();
                    _world.Track.SplitIntoBlocks(segment, _blockLength);
                    EndChange();
                }
            }
        }
        // (Automatic signals between the control points either side, blocks the length set above where a train can stop in that.)
        if (_selectedCircuit is { } on && _world.Terrain is { } terrain)
        {
            Heading("Signals");
            ImGui.Dummy(new float2(0f, S(2f)));
            if (ImGui.Button("Signal this stretch##signalstretch"u8, new float2(width, 0f)))
            {
                BeginChange();
                _world.Track.SignalStretch(on, _signalType, HeightAt(terrain.Source), _blockLength);
                EndChange();
            }
        }

        var middle = _selectedCircuit!;
        Location(middle.Part.At(0.5), (middle.From.Y + middle.To.Y) * 0.5, width);
    }
}
