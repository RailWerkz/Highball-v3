using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// What's laid over the viewport: the legend (View, top right, on a card like the 2D | 3D switch), the scale bar (bottom right), the
/// compass (View, along the top), and the ring and dot where the pointer's snapped to a track guide.
public sealed partial class EditorScreen
{
    private bool _showLegend = true, _showCompass = true;

    /// How many metres a pixel of the viewport spans (at the middle of the map, or at the ground under the middle of the 3D view), and
    /// which way the view faces (degrees clockwise from true north), as last worked out; and where on screen the pointer's snapped to
    /// a guide, if it is.
    private double? _metresPerPixel;
    private double _heading;
    private float2? _snapAt;
    private bool _snapIsEnd;

    /// The colours of what the pointer snaps to and picks: a track guide (the accent), a free end of track laid (green), a node to edit
    /// (blue); in Edit, a node that isn't to be edited: at a tile's edge (red), or a curve joint the editor worked out (yellow).
    private static readonly Rgba EndColor = Rgba.Hex(0x4CC38A), NodeColor = Rgba.Hex(0x5BB4F0), TileEdgeColor = Rgba.Hex(0xFF4040),
        CurveJointColor = Rgba.Hex(0xF5C542);

    /// The viewport's overlays, after the viewport's drawn.
    private void DrawOverlays(ImDrawListPtr draw)
    {
        var (min, max) = _viewport;
        if (max.X - min.X < 1f || max.Y - min.Y < 1f)
            return;
        draw.PushClipRect(min, max, true);
        DrawScaleBar(draw, min, max);
        if (_showCompass)
            DrawCompass(draw, min, max);
        if (_world3D)
            DrawTrack(draw);
        if (_world3D && _snapAt is { } at)
        {
            var color = _snapIsEnd ? EndColor : Accent;
            draw.AddCircle(at, S(9f), color, 0, S(2f));
            draw.AddCircleFilled(at, S(4f), color);
        }

        draw.PopClipRect();
        if (_showLegend)
            DrawLegend();
    }

    /// The legend: each kind of track as the guides (and OpenStreetMap's own map) draw it, and its name, on a card over the viewport's
    /// top-right corner.
    private void DrawLegend()
    {
        ImGui.SetNextWindowPos(new float2(_viewport.Max.X - S(12f), _viewport.Min.Y + S(12f)), ImGuiCond.Always, new float2(1f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Panel.Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Edge.Float4);
        ImGui.Begin("##legend", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs);
        var list = ImGui.GetWindowDrawList();
        var (sample, gap, height, width) = (S(36f), S(10f), S(22f), S(170f));
        for (var i = 0; i < TrackKinds.Length; i++)
        {
            var at = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new float2(width, height));
            var middle = at.Y + height * 0.5f;
            TrackSample(list, new float2(at.X, middle), new float2(at.X + sample, middle), TrackLooks[i]);
            list.AddText(new float2(at.X + sample + gap, middle - ImGui.CalcTextSize(TrackKinds[i]).Y * 0.5f), TextDim, TrackKinds[i]);
        }

        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(4);
    }

    /// The scale bar: a line with ends, a round distance long (feet or miles, metres or kilometres, as the Units setting has it), as
    /// near as it can be to ScaleBarLength pixels without passing it, with its length over it; in the viewport's bottom-right corner.
    private void DrawScaleBar(ImDrawListPtr draw, float2 min, float2 max)
    {
        const float ScaleBarLength = 160f;
        if (_metresPerPixel is not { } perPixel || perPixel <= 0.0 || double.IsNaN(perPixel))
            return;
        var imperial = RailWerkz.Core.Settings.Units.Imperial;
        var most = S(ScaleBarLength) * perPixel;
        (double Metres, string Label)? chosen = null;
        foreach (var (metres, label) in ScaleSteps(imperial))
            if (metres <= most)
                chosen = (metres, label);
        if (chosen is not { } step)
            return;

        var length = (float)(step.Metres / perPixel);
        var (right, y) = (max.X - S(18f), max.Y - S(20f));
        var left = right - length;
        var tick = S(6f);
        void Line(float2 a, float2 b, float thickness)
        {
            draw.AddLine(a + new float2(1f, 1f), b + new float2(1f, 1f), Rgba.Hex(0x000000, 0.55f), thickness);
            draw.AddLine(a, b, Rgba.White, thickness);
        }

        Line(new float2(left, y), new float2(right, y), S(2f));
        Line(new float2(left, y - tick), new float2(left, y + S(1f)), S(2f));
        Line(new float2(right, y - tick), new float2(right, y + S(1f)), S(2f));
        var size = Canvas.TextSize(Mono, S(12f), step.Label);
        var textAt = new float2((left + right - size.X) * 0.5f, y - tick - size.Y - S(2f));
        Canvas.Text(draw, Mono, S(12f), textAt + new float2(1f, 1f), Rgba.Hex(0x000000, 0.55f), step.Label);
        Canvas.Text(draw, Mono, S(12f), textAt, Rgba.White, step.Label);
    }

    /// The round lengths the scale bar can be, shortest first: feet then miles, or metres then kilometres.
    private static IEnumerable<(double Metres, string Label)> ScaleSteps(bool imperial)
    {
        double[] rounds = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000];
        var c = CultureInfo.InvariantCulture;
        if (imperial)
        {
            foreach (var feet in rounds.Where(f => f <= 2000))
                yield return (feet * RailWerkz.Core.Settings.Units.MetresPerFoot, string.Create(c, $"{feet:0} ft"));
            foreach (var miles in rounds)
                yield return (miles * RailWerkz.Core.Settings.Units.MetresPerMile, string.Create(c, $"{miles:0} mi"));
        }
        else
        {
            foreach (var metres in rounds.Where(m => m <= 500))
                yield return (metres, string.Create(c, $"{metres:0} m"));
            foreach (var km in rounds)
                yield return (km * 1000.0, string.Create(c, $"{km:0} km"));
        }
    }

    /// The compass: a line along the viewport's top showing half the horizon round the way the view faces, its marks every 15
    /// degrees, the cardinal and in-between points named where they fall (fading towards the ends), and the heading in the middle.
    private void DrawCompass(ImDrawListPtr draw, float2 min, float2 max)
    {
        const float Span = 90f; // degrees either side of the middle
        var width = MathF.Min(S(420f), (max.X - min.X) * 0.5f);
        var (cx, y) = ((min.X + max.X) * 0.5f, min.Y + S(24f));
        var shadow = Rgba.Hex(0x000000, 0.45f);
        draw.AddLine(new float2(cx - width * 0.5f + 1f, y + 1f), new float2(cx + width * 0.5f + 1f, y + 1f), shadow, S(2f));
        draw.AddLine(new float2(cx - width * 0.5f, y), new float2(cx + width * 0.5f, y), Rgba.White.WithAlpha(0.55f), S(2f));

        string[] names = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        var first = (int)Math.Floor((_heading - Span) / 15.0);
        for (var k = first; k * 15.0 <= _heading + Span; k++)
        {
            var angle = k * 15.0;
            var off = (float)(angle - _heading);
            if (MathF.Abs(off) > Span)
                continue;
            var x = cx + off / Span * width * 0.5f;
            var fade = 1f - MathF.Pow(MathF.Abs(off) / Span, 2f);
            var bearing = ((k % 24) + 24) % 24;
            var named = bearing % 3 == 0;
            var tall = named ? (bearing % 6 == 0 ? S(9f) : S(6f)) : S(4f);
            draw.AddLine(new float2(x, y - tall), new float2(x, y), Rgba.White.WithAlpha(0.8f * fade), S(1.5f));
            if (!named)
                continue;
            var name = names[bearing / 3];
            var cardinal = bearing % 6 == 0;
            var size = Canvas.TextSize(Heavy, S(cardinal ? 13f : 11f), name);
            var textAt = new float2(x - size.X * 0.5f, y + S(5f));
            Canvas.Text(draw, Heavy, S(cardinal ? 13f : 11f), textAt + new float2(1f, 1f), shadow.WithAlpha(0.45f * fade), name);
            Canvas.Text(draw, Heavy, S(cardinal ? 13f : 11f), textAt, (cardinal ? Rgba.White : Rgba.White.WithAlpha(0.7f)).WithAlpha(fade), name);
        }

        // (Where the view faces: a mark over the middle, and its bearing under the names.)
        var marker = S(5f);
        draw.AddTriangleFilled(new float2(cx - marker, y - S(14f)), new float2(cx + marker, y - S(14f)), new float2(cx, y - S(14f) + marker * 1.4f), Accent);
        var heading = string.Create(CultureInfo.InvariantCulture, $"{((Math.Round(_heading) % 360) + 360) % 360:000}°");
        var headingSize = Canvas.TextSize(Mono, S(11f), heading);
        var headingAt = new float2(cx - headingSize.X * 0.5f, y + S(22f));
        Canvas.Text(draw, Mono, S(11f), headingAt + new float2(1f, 1f), shadow, heading);
        Canvas.Text(draw, Mono, S(11f), headingAt, Rgba.White.WithAlpha(0.85f), heading);
    }
}
