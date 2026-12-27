using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The occupancy preview (Lines > Signalling): while it's on, a click on track in the view occupies its circuit or frees it again,
/// and a click by a turnout's points throws it to its next route; the editor's own interlocking works the signals from that, so every
/// signal in the view shows what it would. Nothing of it is saved: Clear, or closing the Lines window, puts it all back.
public sealed partial class EditorScreen
{
    private bool _previewing;
    private Railway _previewRailway = null!;
    private readonly HashSet<int> _previewOccupied = [];
    private readonly HashSet<int> _previewThrown = [];

    /// How near a turnout's points a click throws it (metres).
    private const double ThrowReach = 12.0;

    private void PreviewRows()
    {
        if (Segment("Occupancy preview##occpreview", _previewing, new float2(S(150f), 0f), Accent))
        {
            if (_previewing)
                ClearPreview();
            _previewing = !_previewing;
        }

        ImGui.SameLine(0f, S(4f));
        ImGui.BeginDisabled(_previewOccupied.Count == 0 && _previewThrown.Count == 0);
        if (Press("Clear##occclear"))
            ClearPreview();
        ImGui.EndDisabled();
    }

    /// Every circuit occupied in the preview freed and every turnout thrown put back.
    private void ClearPreview()
    {
        foreach (var id in _previewOccupied)
            _interlocking.Block(id, -1, false);
        foreach (var id in _previewThrown)
            if (_world.Track.Junctions.TryGetValue(id, out var junction))
                _previewRailway.Throw(junction, junction.Set);
        _previewOccupied.Clear();
        _previewThrown.Clear();
        _interlocking.Step(Interlocking.LookEvery, []);
    }

    private void OccupancyInput(bool over)
    {
        if (_previewing && !_showLines && !_v4)
        {
            ClearPreview();
            _previewing = false;
        }

        if (!_previewing || _linePick != LinePick.None || !over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) ||
            _world.Terrain is not { } terrain || _pointerGround is not { } ground)
            return;
        var source = terrain.Source;
        var at = source.ToRoute(ground.X, ground.Z);

        // (By a turnout's points: thrown to its next route.)
        var junction = _world.Track.Junctions.Values.Where(j => j.Kind != JunctionKind.Diamond)
            .Select(j => (Junction: j, Where: _world.Track.WhereIs(j)))
            .Select(j => (j.Junction, Far: Math.Sqrt((j.Where.X - at.X) * (j.Where.X - at.X) + (j.Where.Z - at.Z) * (j.Where.Z - at.Z))))
            .Where(j => j.Far < ThrowReach).OrderBy(j => j.Far).Select(j => j.Junction).FirstOrDefault();
        if (junction is not null)
        {
            var routes = Math.Max(_world.Track.RoutesOf(junction).Count, 1);
            var set = (_previewRailway.SetOf(junction) + 1) % routes;
            _previewRailway.Throw(junction, set);
            if (set == junction.Set)
                _previewThrown.Remove(junction.Id);
            else
                _previewThrown.Add(junction.Id);
            _interlocking.Step(Interlocking.LookEvery, []);
            Say($"Junction {junction.Name ?? junction.Id.ToString()} thrown to route {set + 1} (preview)");
            return;
        }

        var (min, max) = _viewport;
        if (SegmentUnderPointer(ImGui.GetIO().MousePos, source, min, max - min) is not { } segment)
            return;
        var circuit = _world.Track.CircuitOf(segment);
        var occupy = !_previewOccupied.Contains(circuit.Key);
        if (_interlocking.Block(segment.Id, -1, occupy) is { } why)
        {
            Say($"Not occupied: {why}", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        if (occupy)
            _previewOccupied.Add(circuit.Key);
        else
            _previewOccupied.Remove(circuit.Key);
        _interlocking.Step(Interlocking.LookEvery, []);
    }

    /// The circuits occupied in the preview, red along their track.
    private void DrawOccupancy(ImDrawListPtr draw)
    {
        if (!_previewing || _previewOccupied.Count == 0 || !_world3D || _world.Terrain is not { } terrain)
            return;
        var source = terrain.Source;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        var red = Rgba.Hex(0xE5484D);
        draw.PushClipRect(min, max, true);
        foreach (var key in _previewOccupied)
        {
            if (!_world.Track.Segments.TryGetValue(key, out var first))
                continue;
            foreach (var segment in _world.Track.CircuitOf(first).Segments)
            {
                var steps = Math.Clamp((int)(segment.Part.Length / 10.0), 1, 64);
                float2? last = null;
                for (var k = 0; k <= steps; k++)
                {
                    var p = Project(Ground(source, segment.Part.At(k / (double)steps)), origin, size);
                    if (p is { } q && last is { } l)
                        draw.AddLine(l, q, red, S(4f));
                    last = p;
                }
            }
        }

        draw.PopClipRect();
    }
}
