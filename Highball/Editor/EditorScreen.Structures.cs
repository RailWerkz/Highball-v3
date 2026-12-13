using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool. Its Bridges page: every bridge's ends and piers ringed (EditorScreen.BridgeEdit: picked and dragged as
/// there), the picked one's window (what it's built as, its tracks and spans; add a pier, take the picked one away, let it be found
/// again); and a drag along a track where there's no bridge makes one from where it was pressed to where it's let go, set by hand. Its
/// Tunnels page: EditorScreen.Tunnels.
public sealed partial class EditorScreen
{
    private enum StructuresPage { Bridges, Tunnels }

    private StructuresPage _structuresPage = StructuresPage.Bridges;

    /// A bridge being made by a drag along a track: the track's run (a bridge over all of it), where along it it was pressed, and where
    /// it's got to.
    private (TrackBridge Run, double From, double To)? _bridgeMaking;

    private void DrawStructuresWindow()
    {
        var width = S(320f);
        if (!BeginToolWindow("Bridges & Tunnels", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        foreach (var (page, name) in (ReadOnlySpan<(StructuresPage, string)>)[(StructuresPage.Bridges, "Bridges"), (StructuresPage.Tunnels, "Tunnels")])
        {
            if (page != StructuresPage.Bridges)
                ImGui.SameLine();
            if (Segment($"{name}##structurespage", _structuresPage == page, half, Accent) && _structuresPage != page)
            {
                _structuresPage = page;
                (_bridgePicked, _bridgeDragAt, _bridgeMaking) = (null, null, null);
                ClearTunnel();
            }
        }

        if (_world.Terrain is { } terrain)
        {
            if (_structuresPage == StructuresPage.Bridges)
                BridgeSection(terrain.Source, width);
            else
                TunnelSection(terrain.Source, width);
        }

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// Once a frame with the tool open: its page's input.
    private void StructuresInput(bool over)
    {
        if (_tool != Tool.Structures || !_world3D || _world.Terrain is not { } terrain)
        {
            _bridgeMaking = null;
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

        if (MakeBridgeInput(over, terrain.Source, origin, size))
            return;
        BridgeEditInput(over, terrain.Source, origin, size);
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

        ClearSelection();
        _bridgePicked = null;
        _bridgeMaking = (run, s, s);
        return true;
    }

    /// The Bridges page over the 3D view: the track (to drag a new bridge along), every bridge's rings, and a bridge being made from end to
    /// end.
    private void DrawStructures(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_structuresPage == StructuresPage.Tunnels)
        {
            DrawTunnels(draw, source, origin, size);
            return;
        }

        foreach (var segment in _visibleSegments)
            DrawPart(draw, source, segment.Part, origin, size, Accent.WithAlpha(0.6f), S(2f));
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

    /// Bridges & Tunnels: a truss span on two piers.
    private static void StructuresIcon(ImDrawListPtr list, float2 min, float2 max, Rgba color)
    {
        var (w, h) = (max.X - min.X, max.Y - min.Y);
        var line = S(1.5f);
        var (deck, top) = (min.Y + h * 0.62f, min.Y + h * 0.22f);
        var (l, r) = (min.X, max.X);
        list.AddLine(new float2(l, deck), new float2(r, deck), color, line);
        list.AddLine(new float2(l + w * 0.2f, top), new float2(r - w * 0.2f, top), color, line);
        list.AddLine(new float2(l, deck), new float2(l + w * 0.2f, top), color, line);
        list.AddLine(new float2(r, deck), new float2(r - w * 0.2f, top), color, line);
        for (var k = 0; k < 3; k++)
        {
            var (x0, x1) = (l + w * (0.2f + 0.2f * k), l + w * (0.4f + 0.2f * k));
            list.AddLine(k % 2 == 0 ? new float2(x0, top) : new float2(x0, deck), k % 2 == 0 ? new float2(x1, deck) : new float2(x1, top), color, line);
        }

        foreach (var x in (ReadOnlySpan<float>)[l + w * 0.12f, r - w * 0.12f])
            list.AddLine(new float2(x, deck), new float2(x, max.Y), color, line);
    }
}
