using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool. Its Bridges page: every bridge's ends and piers ringed (EditorScreen.BridgeEdit: picked and dragged as
/// there), the picked one's window (what it's built as, its tracks and spans; add a pier, take the picked one away, let it be found
/// again); and a drag along a track where there's no bridge makes one from where it was pressed to where it's let go, set by hand. Its
/// Tunnels page: EditorScreen.Tunnels; its Retaining wall page: EditorScreen.Walls; its Bridge outline page: EditorScreen.Outlines.
public sealed partial class EditorScreen
{
    private enum StructuresPage { Bridges, Outlines, Spans, Walls, Tunnels }

    private StructuresPage _structuresPage = StructuresPage.Bridges;

    /// A bridge being made by a drag along a track: the track's run (a bridge over all of it), where along it it was pressed, and where
    /// it's got to.
    private (TrackBridge Run, double From, double To)? _bridgeMaking;

    /// Turns Bridges & Tunnels to a page (from its buttons or the Roads menu), letting go of what's picked or half made.
    private void SetStructuresPage(StructuresPage page)
    {
        if (_structuresPage == page)
            return;
        _structuresPage = page;
        (_bridgePicked, _bridgeDragAt, _bridgeMaking, _roadBridgePicked, _roadBridgeDragTo) = (null, null, null, null, null);
        (_spanStart, _spanPicked, _spanDragTo, _spanSpacingHeld) = (null, null, null, null);
        ClearWall();
        _wallPoints.Clear();
        ClearOutline();
        _outlineCorners.Clear();
        ClearTunnel();
    }

    /// Bridges and tunnels have no options band (what's picked shows in the Inspector, and Bridge or Tunnel is the Track menu's); a bridge
    /// span being placed has (DrawSpanWindow).
    private void DrawStructuresWindow() => DrawSpanWindow();

    /// Whether a bridge's or tunnel's part is moved by dragging it (the Move verb) or turned (Rotate): with Select, or placing, a click on
    /// one only picks it.
    private bool PartsMove => _selectMode && _selectVerb == Verb.Move;
    private bool PartsTurn => _selectMode && _selectVerb == Verb.Rotate;

    /// Whether this frame's click was taken by the tool (a part of a bridge or tunnel picked): not Select's then.
    private bool _structureClicked;

    /// Once a frame with the tool open: its page's input.
    private void StructuresInput(bool over)
    {
        _structureClicked = false;
        if (_tool != Tool.Structures || !_world3D || _world.Terrain is not { } terrain)
        {
            (_bridgeMaking, _spanStart, _spanDragTo) = (null, null, null);
            _wallPoints.Clear();
            _outlineCorners.Clear();
            if (_tool != Tool.Structures)
                ClearTunnel();
            return;
        }

        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        if (_structuresPage == StructuresPage.Tunnels)
        {
            TunnelInput(over, terrain.Source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Spans)
        {
            SpanInput(over, terrain.Source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Outlines)
        {
            OutlineInput(over, terrain.Source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Walls)
        {
            WallInput(over, terrain.Source, origin, size);
            return;
        }

        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (_bridgeMaking is null && _bridgeDragAt is null && RoadBridgeEditInput(over, terrain.Source, origin, size))
        {
            _structureClicked = clicked;
            return;
        }

        if (MakeBridgeInput(over, terrain.Source, origin, size))
        {
            _structureClicked = clicked;
            return;
        }

        _structureClicked = BridgeEditInput(over, terrain.Source, origin, size) && clicked;
    }

    /// A drag along a track off any bridge's rings: a bridge made from where it was pressed to where it's let go (if it's long enough), as
    /// one change to undo. Whether it took the input.
    private bool MakeBridgeInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (_bridgeMaking is { } making)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                    _bridgeMaking = making with { To = making.Run.Nearest(source.ToRoute(ground.X, ground.Z)).S };
                return true;
            }

            _bridgeMaking = null;
            var (from, to) = (Math.Min(making.From, making.To), Math.Max(making.From, making.To));
            if (to - from >= BridgeShortest)
            {
                var (a, _, height) = making.Run.Point(_world.Track, from);
                var (b, _, _) = making.Run.Point(_world.Track, to);
                BeginChange();
                _world.Track.PlaceObject(new RouteObject { Kind = ObjectKind.Bridge, Model = "bridge", X = a.X, Y = height, Z = a.Z, EndX = b.X, EndZ = b.Z });
                EndChange();
                _world.TrackbedDue(making.Run.Run.Select(r => r.Segment.Tile).Distinct());
                _bridgePicked = (making.Run.Run[0].Segment, (from + to) * 0.5, BridgePart.First);
            }

            return true;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        // (Not on a ring: those are picked and dragged.)
        var groups = BridgesInView(source);
        if (BridgeRings(source, groups, origin, size).Any(r => Distance(r.At, io.MousePos) < S(SpotPixels)))
            return false;
        if (SegmentUnderPointer(io.MousePos, source, origin, size) is not { } segment || Pick(io.MousePos, origin, size, source) is not { } pressed)
            return false;
        var pieces = _world.Track.RunPieces(segment);
        var run = new TrackBridge(pieces, 0.0, pieces.Max(r => Math.Max(r.S0, r.S1)));
        var s = run.Nearest(source.ToRoute(pressed.X, pressed.Z)).S;
        // (On a bridge already: that one picked.)
        if (groups.Find(g => g.Members.Exists(m => m.Run[0].Segment == pieces[0].Segment && s >= m.From && s <= m.To)) is { } on)
        {
            ClearSelection();
            _bridgePicked = (on.Along.Run[0].Segment, (on.From + on.To) * 0.5, BridgePart.First);
            return true;
        }

        // (Selecting, moving or turning, a drag along track makes nothing: the click's Select's.)
        if (_selectMode)
            return false;
        ClearSelection();
        _bridgePicked = null;
        _bridgeMaking = (run, s, s);
        return true;
    }

    /// The Bridges page over the 3D view: the track (to drag a new bridge along), the road bridges (DrawRoadBridges), every bridge's rings
    /// (the picked one's deck white), and a bridge being made from end to end.
    private void DrawStructures(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_structuresPage == StructuresPage.Tunnels)
        {
            DrawTunnels(draw, source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Spans)
        {
            foreach (var segment in _visibleSegments)
                DrawPart(draw, source, segment.Part, origin, size, Accent.WithAlpha(0.6f), S(2f));
            DrawSpans(draw, source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Outlines)
        {
            DrawOutlines(draw, source, origin, size);
            return;
        }

        if (_structuresPage == StructuresPage.Walls)
        {
            DrawWalls(draw, source, origin, size);
            return;
        }

        foreach (var segment in _visibleSegments)
            DrawPart(draw, source, segment.Part, origin, size, Accent.WithAlpha(0.6f), S(2f));
        DrawRoadBridges(draw, source, origin, size);
        DrawBridgeRings(draw, source, origin, size);
        if (_bridgeMaking is not { } making)
            return;
        float2? last = null;
        for (var k = 0; k <= 32; k++)
        {
            var (at, _, height) = making.Run.Point(_world.Track, making.From + (making.To - making.From) * k / 32.0);
            var ground = Ground(source, at);
            var p = Project((ground.X, height, ground.Z), origin, size);
            if (p is { } q && last is { } l)
                draw.AddLine(l, q, Rgba.White.WithAlpha(0.8f), S(3f));
            last = p;
        }
    }
}
