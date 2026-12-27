using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Colouring the track by what it is (the viewport strip's Colour by, in 3D): its type, speed limit, grade, curvature, cant, circuit,
/// name or signal rules; with a legend card in the view's lower left naming the colours. Drawn over the track that's in sight with
/// any tool, from what's already read in; each segment's colour worked out as it's drawn, nothing kept.
public sealed partial class EditorScreen
{
    private enum TrackColouring { Off, Type, Speed, Grade, Curvature, Cant, Circuit, Name, Rules }

    private TrackColouring _colourBy;

    private static readonly string[] ColouringNames = ["Off", "Track type", "Speed limit", "Grade", "Curvature", "Cant", "Circuit", "Name", "Signal rules"];

    /// Graded colours, low to high (cool to hot), and the grey for none.
    private static readonly Rgba[] Bands =
        [Rgba.Hex(0x3D8BFD), Rgba.Hex(0x2EC4B6), Rgba.Hex(0x7BD34A), Rgba.Hex(0xF2D43D), Rgba.Hex(0xF59A3D), Rgba.Hex(0xE8463D)];

    private static readonly Rgba NoneColour = Rgba.Hex(0x7C808A);

    private static readonly (string Type, Rgba Colour)[] TypeColours =
    [
        ("Main", Rgba.Hex(0xE8463D)), ("Branch", Rgba.Hex(0xF59A3D)), ("Siding", Rgba.Hex(0xF2D43D)), ("Controlled Yard", Rgba.Hex(0x2EC4B6)),
        ("Yard", Rgba.Hex(0x3D8BFD)), ("Industry", Rgba.Hex(0xB36BF0)),
    ];

    /// The bands' upper limits, each colouring's (in mph, percent, metres of radius, inches).
    private static readonly double[] SpeedBands = [10, 25, 40, 60, 79];
    private static readonly double[] GradeBands = [0.5, 1.0, 1.5, 2.0, 3.0];
    private static readonly double[] CantBands = [0.5, 1.5, 2.5, 3.5, 4.5];

    /// Curvature by radius: tighter is hotter (so its bands run down).
    private static readonly double[] RadiusBands = [1750, 875, 580, 440, 290];

    /// A segment's colour as the track's coloured now, or null if it isn't.
    private Rgba? ColourOf(TrackSegment segment)
    {
        switch (_colourBy)
        {
            case TrackColouring.Type:
                foreach (var (type, colour) in TypeColours)
                    if (type == segment.TrackType)
                        return colour;
                return NoneColour;
            case TrackColouring.Speed:
                return segment.SpeedLimit is { } mph ? Band(mph, SpeedBands) : NoneColour;
            case TrackColouring.Grade:
            {
                var length = segment.Part.Length;
                if (length < 0.5)
                    return NoneColour;
                var profile = _world.Track.ProfileOf(segment);
                return Band(Math.Abs(profile.HeightAt(1.0) - profile.HeightAt(0.0)) / length * 100.0, GradeBands);
            }
            case TrackColouring.Curvature:
            {
                if (!segment.Part.Curve && !segment.Part.Spiral)
                    return NoneColour;
                var radius = segment.Part.Curve ? segment.Part.Radius : 1.0 / Math.Max(Math.Max(Math.Abs(segment.Part.K0), Math.Abs(segment.Part.K1)), 1e-9);
                var k = 0;
                while (k < RadiusBands.Length && radius < RadiusBands[k])
                    k++;
                return Bands[k];
            }
            case TrackColouring.Cant:
            {
                var cant = TrackCant.Of(segment);
                return cant <= 0.0 ? NoneColour : Band(cant, CantBands);
            }
            case TrackColouring.Circuit:
                return _world.Track.CircuitOf(segment) is { Dark: false } circuit ? CircuitColor(circuit) : NoneColour;
            case TrackColouring.Name:
                return segment.Name is { } name ? Hashed(name) : NoneColour;
            case TrackColouring.Rules:
                return segment.RuleSet is { } rules ? Hashed(rules) : NoneColour;
            default:
                return null;
        }
    }

    private static Rgba Band(double value, double[] limits)
    {
        var k = 0;
        while (k < limits.Length && value > limits[k])
            k++;
        return Bands[k];
    }

    /// A colour of its own for a name (the same name always the same colour), spread round the wheel.
    private static Rgba Hashed(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
            hash = (hash ^ ch) * 16777619u;
        var (r, g, b) = Hsv(hash % 1000u / 1000.0, 0.6, 0.95);
        return new Rgba((float)r, (float)g, (float)b, 1f);
    }

    /// The track in sight drawn in its colours, when it's coloured and the tool's own drawing doesn't show it (Track and Signalling
    /// colour their own line).
    private void DrawTrackColours(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_colourBy == TrackColouring.Off || _tool is Tool.Track or Tool.Signalling)
            return;
        foreach (var segment in _visibleSegments)
            if (ColourOf(segment) is { } colour)
                DrawPart(draw, source, segment.Part, origin, size, colour, S(3f));
    }

    /// The strip's Colour by choice.
    private void ColourByCombo()
    {
        ImGui.SetNextItemWidth(S(130f));
        if (!ImGui.BeginCombo("##colourby", ColouringNames[(int)_colourBy]))
            return;
        for (var k = 0; k < ColouringNames.Length; k++)
            if (ImGui.Selectable(ColouringNames[k], (int)_colourBy == k))
                _colourBy = (TrackColouring)k;
        ImGui.EndCombo();
    }

    /// The legend card in the view's lower left: each colour and what it means (not for circuits, names and rules: each its own).
    private void DrawColourLegend(ImDrawListPtr draw)
    {
        if (!_world3D || _colourBy is TrackColouring.Off or TrackColouring.Circuit or TrackColouring.Name or TrackColouring.Rules)
            return;
        var c = CultureInfo.InvariantCulture;
        var rows = new List<(Rgba, string)>();
        string Speed(double mph) => Units.Speed(mph / Units.MphPerMetrePerSecond);
        void Graded(double[] limits, Func<double, string> show, bool down = false)
        {
            for (var k = 0; k <= limits.Length; k++)
                rows.Add((Bands[k], k == 0 ? $"{(down ? "Over" : "Up to")} {show(limits[0])}"
                    : k == limits.Length ? $"{(down ? "Under" : "Over")} {show(limits[^1])}" : $"{show(limits[k - 1])} to {show(limits[k])}"));
        }

        switch (_colourBy)
        {
            case TrackColouring.Type:
                rows.AddRange(TypeColours.Select(t => (t.Colour, t.Type)));
                break;
            case TrackColouring.Speed:
                Graded(SpeedBands, Speed);
                rows.Add((NoneColour, "None set"));
                break;
            case TrackColouring.Grade:
                Graded(GradeBands, v => string.Create(c, $"{v:0.0} %"));
                break;
            case TrackColouring.Curvature:
                Graded(RadiusBands, v => $"{Units.Radius(v)} radius", true);
                rows.Add((NoneColour, "Straight"));
                break;
            case TrackColouring.Cant:
                Graded(CantBands, v => string.Create(c, $"{v:0.0} in"));
                rows.Add((NoneColour, "None"));
                break;
        }

        var (min, max) = _viewport;
        var line = ImGui.GetTextLineHeight();
        var (pad, swatch, gap) = (S(10f), S(12f), S(8f));
        var widest = rows.Max(r => ImGui.CalcTextSize(r.Item2).X);
        var title = ColouringNames[(int)_colourBy];
        var cardSize = new float2(pad * 2f + Math.Max(swatch + gap + widest, ImGui.CalcTextSize(title).X), pad * 2f + line * (rows.Count + 1) + S(4f) * rows.Count + S(4f));
        var at = new float2(min.X + S(12f), max.Y - S(_v4 ? 12f : 40f) - cardSize.Y);
        draw.PushClipRect(min, max, true);
        draw.AddRectFilled(at, at + cardSize, _v4 ? CardFill : Panel.WithAlpha(0.92f), _v4 ? CardRound : S(4f));
        draw.AddRect(at, at + cardSize, _v4 ? CardEdge : Edge, _v4 ? CardRound : S(4f), ImDrawFlags.None, 1f);
        var y = at.Y + pad;
        draw.AddText(new float2(at.X + pad, y), TextDim, title);
        y += line + S(6f);
        foreach (var (colour, text) in rows)
        {
            var top = y + (line - swatch) * 0.5f;
            draw.AddRectFilled(new float2(at.X + pad, top), new float2(at.X + pad + swatch, top + swatch), colour, S(2f));
            draw.AddText(new float2(at.X + pad + swatch + gap, y), Text, text);
            y += line + S(4f);
        }

        draw.PopClipRect();
    }
}
