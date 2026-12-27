using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// What's laid over the viewport: the legend (View: the track's top right, the roads' middle right, on cards like the 2D | 3D switch),
/// the scale bar (bottom right), the compass (View, along the top), and the ring and dot where the pointer's snapped to a track guide.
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
        DrawScaleBar(draw, max);
        if (_showCompass)
            Screens.Compass.Draw(draw, _v4 ? new float2(min.X, UnderTop - Margin) : min, max, _heading);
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

    /// The legend (View): each kind of track as the guides (and OpenStreetMap's own map) draw it, on a card over the viewport's top-right
    /// corner; each kind of road as the map draws it, on one at the middle of its right side; in Lights / Utility, the utility guides'
    /// colours, on one over its bottom-right corner.
    private void DrawLegend()
    {
        if (_v4)
        {
            // (Only what the subject that's up is about, in the top corner.)
            var corner = new float2(_viewport.Max.X - Margin, UnderTop);
            if (_tool == Tool.Tiles)
            {
                LegendCard("##legend", corner, new float2(1f, 0f), TrackKinds, (list, from, to, i) => TrackSample(list, from, to, TrackLooks[i]));
                LegendCard("##roadlegend", corner + new float2(0f, S(Flat ? 18f : 22f) * TrackKinds.Length + S(16f) + CardGap), new float2(1f, 0f), RoadKinds,
                    (list, from, to, i) => RoadSample(list, from, to, RoadLooks[i]));
            }
            else if (_v5 && OnLineside)
                LegendCard("##utilitylegend", corner, new float2(1f, 0f), UtilityKinds, (list, from, to, i) => UtilitySample(list, from, to, i));
            else if (_v5 && _workspace != Workspace.Roads || _workspace is Workspace.Track or Workspace.Signals)
                LegendCard("##legend", corner, new float2(1f, 0f), TrackKinds, (list, from, to, i) => TrackSample(list, from, to, TrackLooks[i]));
            else if (_workspace == Workspace.Roads)
                LegendCard("##roadlegend", corner, new float2(1f, 0f), RoadKinds, (list, from, to, i) => RoadSample(list, from, to, RoadLooks[i]));
            else if (OnLineside)
                LegendCard("##utilitylegend", corner, new float2(1f, 0f), UtilityKinds, (list, from, to, i) => UtilitySample(list, from, to, i));
            return;
        }

        var right = _viewport.Max.X - S(12f);
        LegendCard("##legend", new float2(right, _viewport.Min.Y + _bandHeight + S(12f)), new float2(1f, 0f), TrackKinds,
            (list, from, to, i) => TrackSample(list, from, to, TrackLooks[i]));
        LegendCard("##roadlegend", new float2(right, (_viewport.Min.Y + _viewport.Max.Y) * 0.5f), new float2(1f, 0.5f), RoadKinds,
            (list, from, to, i) => RoadSample(list, from, to, RoadLooks[i]));
        if (OnLineside)
            LegendCard("##utilitylegend", new float2(right, _viewport.Max.Y - S(48f)), new float2(1f, 1f), UtilityKinds,
                (list, from, to, i) => UtilitySample(list, from, to, i));
    }

    /// The utility guides' kinds, and their colours (guide.frag's UtilityColours): transmission, 40 kV, distribution, telephone, lamps.
    private static readonly string[] UtilityKinds = ["Transmission", "40 kV", "Distribution", "Telephone", "Lamps"];
    private static readonly Rgba[] UtilityColours =
        [Rgba.Hex(0xEB4233), Rgba.Hex(0xB35CF2), Rgba.Hex(0xFFB81F), Rgba.Hex(0x33CCE6), Rgba.Hex(0xFFFFE6)];

    /// A utility guide's sample: its line dashed (none for lamps), its marker in the middle, rimmed dark.
    private static void UtilitySample(ImDrawListPtr list, float2 from, float2 to, int kind)
    {
        var colour = UtilityColours[kind];
        var dash = S(5f);
        if (kind < 4)
            for (var x = from.X; x < to.X; x += dash * 2f)
                list.AddLine(new float2(x, from.Y), new float2(MathF.Min(x + dash, to.X), from.Y), colour, S(2f));
        var (middle, half) = ((from + to) * 0.5f, S(5f));
        list.AddRectFilled(middle - new float2(half), middle + new float2(half), Rgba.Hex(0x141414));
        list.AddRectFilled(middle - new float2(half - S(1.5f)), middle + new float2(half - S(1.5f)), colour);
    }

    /// A legend's card, like the 2D | 3D switch's, at a point of the viewport (pivot: which of its corners or sides is there): a sample of
    /// each kind and its name, a row each.
    private static void LegendCard(string id, float2 at, float2 pivot, string[] kinds, Action<ImDrawListPtr, float2, float2, int> sample)
    {
        ImGui.SetNextWindowPos(at, ImGuiCond.Always, pivot);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, LegacyEditor ? S(6f) : CardRound);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, (LegacyEditor ? Panel : CardFill).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, (LegacyEditor ? Edge : CardEdge).Float4);
        PopOut.KeepNextIn();
        ImGui.Begin(id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                        ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs);
        var list = ImGui.GetWindowDrawList();
        var (length, gap, height, width) = Flat
            ? (S(30f), S(10f), S(18f), S(40f) + kinds.Max(k => ImGui.CalcTextSize(k).X))
            : (S(36f), S(10f), S(22f), S(170f));
        for (var i = 0; i < kinds.Length; i++)
        {
            var row = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new float2(width, height));
            var middle = row.Y + height * 0.5f;
            sample(list, new float2(row.X, middle), new float2(row.X + length, middle), i);
            list.AddText(new float2(row.X + length + gap, middle - ImGui.CalcTextSize(kinds[i]).Y * 0.5f), TextDim, kinds[i]);
        }

        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(4);
    }

    /// The scale bar: a line with ends, a round distance long (feet or miles, metres or kilometres, as the Units setting has it), as
    /// near as it can be to ScaleBarLength pixels without passing it, with its length over it; in the viewport's bottom-right corner.
    private void DrawScaleBar(ImDrawListPtr draw, float2 max)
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
        var size = Canvas.TextSize(Figures, WordSize(12f), step.Label);
        var textAt = new float2((left + right - size.X) * 0.5f, y - tick - size.Y - S(2f));
        Canvas.Text(draw, Figures, WordSize(12f), textAt + new float2(1f, 1f), Rgba.Hex(0x000000, 0.55f), step.Label);
        Canvas.Text(draw, Figures, WordSize(12f), textAt, Rgba.White, step.Label);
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
}
