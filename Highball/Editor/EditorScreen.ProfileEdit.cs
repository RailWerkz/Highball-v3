using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Grade Profile made editable: every placed node on the track it follows is a handle (filled where it's held at its height);
/// dragging one up or down and letting go holds it at that height, as one change (the solver grades the track to it); a right click
/// on one lets it go.
public sealed partial class EditorScreen
{
    /// The node being dragged in the profile, and the height it's got to.
    private (TrackNode Node, double Height)? _profileDrag;

    private void ProfileHandles(ImDrawListPtr draw, ProfileTrace profile, float2 min, float2 max)
    {
        // (The profile's own mapping: as DrawProfile stretches heights to fill the box.)
        var samples = profile.Samples;
        var (pad, left) = (S(10f), S(64f));
        var (x0, x1, y0, y1) = (min.X + left, max.X - pad, min.Y + pad, max.Y - S(24f));
        var (a0, a1) = (samples[0].Along, samples[^1].Along);
        var low = Math.Min(samples.Min(s => s.Track), samples.Min(s => s.Ground));
        var high = Math.Max(samples.Max(s => s.Track), samples.Max(s => s.Ground));
        foreach (var line in profile.Beside)
            (low, high) = (Math.Min(low, line.Min(p => p.Height)), Math.Max(high, line.Max(p => p.Height)));
        var middle = (low + high) * 0.5;
        var span = Math.Max(high - low, 2.0) * 1.1;
        (low, high) = (middle - span * 0.5, middle + span * 0.5);
        float X(double a) => (float)(x0 + (a - a0) / Math.Max(a1 - a0, 1e-6) * (x1 - x0));
        float Y(double h) => (float)(y1 - (h - low) / (high - low) * (y1 - y0));
        double H(float y) => low + (y1 - y) / (y1 - y0) * (high - low);

        // (The placed nodes along it, each where it is.)
        var nodes = new List<(TrackNode Node, double Along)>();
        var along = 0.0;
        foreach (var (segment, forward) in profile.Path)
        {
            var (first, last) = forward ? (segment.From, segment.To) : (segment.To, segment.From);
            if (nodes.Count == 0 && !first.Made)
                nodes.Add((first, along));
            along += segment.Part.Length;
            if (!last.Made && (nodes.Count == 0 || nodes[^1].Node != last))
                nodes.Add((last, along));
        }

        var mouse = ImGui.GetIO().MousePos;
        if (_profileDrag is { } drag)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                _profileDrag = drag with { Height = H(Math.Clamp(mouse.Y, y0, y1)) };
            else
            {
                _profileDrag = null;
                if (_world.Track.Nodes.ContainsKey(drag.Node.Id) && !TrackNetwork.AtBuilding(drag.Node) && Math.Abs(drag.Height - _world.Track.NodeHeight(drag.Node)) > 0.005)
                {
                    BeginChange();
                    _world.Track.HoldNode(drag.Node, true, drag.Height);
                    EndChange();
                    Say($"Node {drag.Node.Id} held at {Units.Height(drag.Height)}");
                }
            }
        }

        var hovered = ImGui.IsWindowHovered();
        foreach (var (node, at) in nodes)
        {
            var x = X(at);
            if (x < x0 - 1f || x > x1 + 1f)
                continue;
            var height = _profileDrag is { } d && d.Node == node ? d.Height : _world.Track.NodeHeight(node);
            var p = new float2(x, Y(height));
            var near = hovered && _profileDrag is null && Math.Abs(mouse.X - p.X) < S(7f) && Math.Abs(mouse.Y - p.Y) < S(7f);
            var color = near || _profileDrag?.Node == node ? Accent : Rgba.White;
            if (node.Held)
                draw.AddCircleFilled(p, S(4.5f), color);
            draw.AddCircle(p, S(5.5f), color, 0, 1.5f);
            if (!near)
                continue;
            ImGui.SetTooltip($"Node {node.Id}: {Units.Height(height)}{(node.Held ? ", held" : "")}");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _profileDrag = (node, height);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && node.Held && _world.Terrain is { } terrain)
            {
                var (wx, wz) = terrain.Source.FromRoute((node.X, node.Z));
                BeginChange();
                _world.Track.HoldNode(node, false, _world.Track.TrackHeightNear((node.X, node.Z), node) ?? terrain.Source.GroundAt(wx, wz));
                EndChange();
                Say($"Node {node.Id} let go");
            }
        }

        if (_profileDrag is { } dragging)
            Canvas.Text(draw, Mono, S(12f), new float2(X(nodes.FirstOrDefault(n => n.Node == dragging.Node).Along) + S(8f), Y(dragging.Height) - S(16f)), Rgba.White,
                Units.Height(dragging.Height));
    }
}
