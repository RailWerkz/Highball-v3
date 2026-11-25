using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Track tool: its window, with what clicking in the viewport will lay (a straight or a curve) or do (join two ends).
public sealed partial class EditorScreen
{
    private enum TrackMode { Straight, Curve, Join }
    private TrackMode _trackMode = TrackMode.Straight;

    /// The Track window: Straight, Curve and Join across the top, in thirds.
    private void DrawTrackWindow()
    {
        var width = S(340f);
        ImGui.SetNextWindowPos(_viewport.Min + new float2(S(12f), S(56f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var shown = true;
        var open = ImGui.Begin("Track", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize);
        ImGui.PopStyleVar();
        if (!shown)
            _tool = Tool.Look;
        if (!open)
        {
            ImGui.End();
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (Segment("Straight", _trackMode == TrackMode.Straight, third, Accent))
            _trackMode = TrackMode.Straight;
        ImGui.SameLine();
        if (Segment("Curve", _trackMode == TrackMode.Curve, third, Accent))
            _trackMode = TrackMode.Curve;
        ImGui.SameLine();
        if (Segment("Join", _trackMode == TrackMode.Join, third, Accent))
            _trackMode = TrackMode.Join;
        ImGui.PopStyleVar(2);
        ImGui.End();
    }
}
