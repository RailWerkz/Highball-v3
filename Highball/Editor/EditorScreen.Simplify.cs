using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Simplify, in the Track tool's Join: Ctrl and a click picks pieces of track (or lets them go), Enter makes them one segment
/// (TrackNetwork.PlanSimplify), as one change to undo; Delete or Backspace lets them all go. What they'd be is drawn over them, with how
/// far the rails would move, or why they can't be.
public sealed partial class EditorScreen
{
    private readonly List<TrackSegment> _simplify = [];
    private (int Version, int Count, SimplifyPlan Plan)? _simplifyPlan;

    /// What's picked to join or make one let go.
    private void ClearJoin()
    {
        _joinEnds.Clear();
        _simplify.Clear();
        _simplifyPlan = null;
    }

    /// What the pieces picked would be made, with two or more picked.
    private SimplifyPlan? SimplifyNow()
    {
        if (_simplify.Select(s => RunOf(s).Segments[0]).Distinct().Count() < 2)
            return null;
        if (_simplifyPlan is not { } known || known.Version != _world.Track.Version || known.Count != _simplify.Count)
            _simplifyPlan = known = (_world.Track.Version, _simplify.Count, _world.Track.PlanSimplify(_simplify));
        return known.Plan;
    }

    /// Once a frame joining: whether the keys or the click were Simplify's.
    private bool SimplifyInput(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        _simplify.RemoveAll(s => !_world.Track.Segments.TryGetValue(s.Id, out var kept) || kept != s);
        if (!io.WantTextInput && _simplify.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
            {
                if (SimplifyNow() is not { Why: null } plan)
                    return true;
                Sfx.Select();
                BeginChange();
                _world.Track.Simplify(plan, HeightAt(source));
                EndChange();
                ClearJoin();
                return true;
            }

            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
            {
                Sfx.Back();
                ClearJoin();
                return true;
            }
        }

        if (Laying || !over || _fly.Looking || !io.KeyCtrl || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return false;
        var (min, max) = _viewport;
        if (SegmentUnderPointer(io.MousePos, source, min, max - min) is not { } segment)
            return true;
        var run = RunOf(segment).Segments;
        _joinEnds.Clear();
        _simplifyPlan = null;
        if (_simplify.Contains(segment))
            _simplify.RemoveAll(run.Contains);
        else
            _simplify.AddRange(run);
        return true;
    }

    /// What the pieces picked would be, over them.
    private void DrawSimplify(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (SimplifyNow() is not { } plan)
            return;
        var ok = plan.Why is null;
        foreach (var part in plan.Parts)
            DrawPart(draw, source, part, origin, size, ok ? Clear : Stop, S(3f));
        if (Project(Ground(source, _simplify[^1].Part.At(0.5)), origin, size) is not { } at)
            return;
        var text = plan.Why ?? (plan.Moved < 0.01 ? "" : $"Rails move {RailWerkz.Core.Settings.Units.Length(plan.Moved)}");
        at += new float2(S(16f), -S(22f));
        Canvas.Text(draw, Mono, S(12f), at + new float2(1f, 1f), Rgba.Hex(0x000000, 0.6f), text);
        Canvas.Text(draw, Mono, S(12f), at, ok ? Rgba.White : Stop, text);
    }
}
