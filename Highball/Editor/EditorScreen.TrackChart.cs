using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The track chart under the Grade Profile: along the same track, the limit a passenger train and a freight train are held to going
/// the way it's drawn (left to right: the track's own limits, brought down by the line's speed ranges for that class and way), and
/// what's beside it: signals, mileposts (signs and anchors), detectors, locations and crossings, each a tick and a few letters.
public sealed partial class EditorScreen
{
    private const float ChartHeight = 92f;

    private sealed record Chart(List<(double From, double To, double? Passenger, double? Freight)> Speeds, List<(double Along, string Text, Rgba Color)> Marks);

    private (ProfileTrace? Of, int Lines, int Version, Chart? Chart) _chart;

    private static readonly Rgba PassengerColor = Rgba.Hex(0x3DC2F2), FreightColor = Rgba.Hex(0xF29B38);

    private Chart ChartOf(ProfileTrace profile)
    {
        if (_chart.Of == profile && _chart.Lines == _linesVersion && _chart.Version == _world.Track.ObjectsVersion && _chart.Chart is { } known)
            return known;
        var track = _world.Track;
        var c = CultureInfo.InvariantCulture;
        var pieces = new List<(TrackSegment Segment, bool Forward, double From, double Start, double End)>();
        var along = 0.0;
        foreach (var (segment, forward) in profile.Path)
        {
            pieces.Add((segment, forward, 0.0, along, along + segment.Part.Length));
            along += segment.Part.Length;
        }

        // (The limits: each segment's own, then the ranges for each class, the lowest where they overlap.)
        var breaks = pieces.SelectMany(p => (double[])[p.Start, p.End]).ToList();
        var passengerRanges = Lines.RangesAlong(pieces, true).ToList();
        var freightRanges = Lines.RangesAlong(pieces, false).ToList();
        breaks.AddRange(passengerRanges.SelectMany(r => (double[])[r.Start, r.End]));
        breaks.AddRange(freightRanges.SelectMany(r => (double[])[r.Start, r.End]));
        breaks = [.. breaks.Distinct().Order()];
        var speeds = new List<(double, double, double?, double?)>();
        for (var k = 0; k + 1 < breaks.Count; k++)
        {
            var middle = (breaks[k] + breaks[k + 1]) * 0.5;
            var own = pieces.FirstOrDefault(p => p.Start <= middle && middle < p.End).Segment?.SpeedLimit;
            double? Lowest(List<(double Start, double End, double Mph)> ranges)
            {
                var lowest = own;
                foreach (var r in ranges)
                    if (r.Start <= middle && middle < r.End && (lowest is not { } l || r.Mph < l))
                        lowest = r.Mph;
                return lowest;
            }

            speeds.Add((breaks[k], breaks[k + 1], Lowest(passengerRanges), Lowest(freightRanges)));
        }

        // (What's beside it.)
        var marks = new List<(double, string, Rgba)>();
        var nodes = new Dictionary<int, double>();
        foreach (var p in pieces)
        {
            var (first, last) = p.Forward ? (p.Segment.From, p.Segment.To) : (p.Segment.To, p.Segment.From);
            nodes.TryAdd(first.Id, p.Start);
            nodes.TryAdd(last.Id, p.End);
        }

        foreach (var signal in track.Signals.Values)
            if (nodes.TryGetValue(signal.Joint, out var at))
                marks.Add((at, signal.Kind == SignalKind.Controlled ? "CP" : "S", Rgba.Hex(0xE5484D)));
        _lineMileposts ??= new Mileposts(track);
        foreach (var p in pieces)
            foreach (var post in _lineMileposts.On(p.Segment))
                marks.Add((p.Start + (p.Forward ? post.T : 1.0 - post.T) * p.Segment.Part.Length, NumberText(post.Number), Rgba.White));
        foreach (var (at, number, _) in Lines.AnchorsAlong(pieces))
            marks.Add((at, "A" + number.ToString("0.###", c), PassengerColor));
        foreach (var d in Lines.Detectors)
            if (LineData.Along(pieces, (d.X, d.Z)) is { } at)
                marks.Add((at, "DD", Rgba.Hex(0xE5484D)));
        foreach (var l in Lines.Locations)
            if (LineData.Along(pieces, l.From) is { } at)
                marks.Add((at, l.Name, Rgba.Hex(0x8BD46A)));
        foreach (var o in track.Objects.Values)
            if (o.Kind == ObjectKind.Crossing && LineData.Along(pieces, (o.X, o.Z)) is { } at)
                marks.Add((at, "X", Rgba.Hex(0xF2D43D)));

        var chart = new Chart(speeds, marks);
        _chart = (profile, _linesVersion, track.ObjectsVersion, chart);
        return chart;
    }

    private void DrawChart(ImDrawListPtr draw, ProfileTrace profile, float2 min, float2 max)
    {
        var chart = ChartOf(profile);
        var (pad, left) = (S(10f), S(64f));
        var (a0, a1) = (profile.Samples[0].Along, profile.Samples[^1].Along);
        var (x0, x1) = (min.X + left, max.X - pad);
        float X(double a) => (float)(x0 + (a - a0) / Math.Max(a1 - a0, 1e-6) * (x1 - x0));
        // (The speeds in the upper part, the marks in the lower.)
        var (y0, y1) = (min.Y + S(6f), min.Y + S(56f));
        var top = Math.Max(10.0, chart.Speeds.SelectMany(s => (double?[])[s.Passenger, s.Freight]).Max() ?? 10.0);
        float Y(double mph) => (float)(y1 - Math.Clamp(mph / top, 0.0, 1.0) * (y1 - y0));
        draw.AddText(new float2(min.X + S(6f), y0), TextFaint, Units.Speed(top / Units.MphPerMetrePerSecond));
        draw.AddText(new float2(min.X + S(6f), y1 - ImGui.GetTextLineHeight()), PassengerColor, "Pass"u8);
        draw.AddText(new float2(min.X + S(6f), y1), FreightColor, "Frt"u8);
        foreach (var (from, to, passenger, freight) in chart.Speeds)
        {
            if (passenger is { } p)
                draw.AddLine(new float2(X(from), Y(p) - 1.5f), new float2(X(to), Y(p) - 1.5f), PassengerColor, S(2f));
            if (freight is { } f)
                draw.AddLine(new float2(X(from), Y(f) + 1.5f), new float2(X(to), Y(f) + 1.5f), FreightColor, S(2f));
        }

        var (m0, m1) = (min.Y + S(60f), max.Y - S(4f));
        var lastRight = float.MinValue;
        foreach (var (at, text, color) in chart.Marks.OrderBy(m => m.Along))
        {
            var x = X(at);
            if (x < x0 || x > x1)
                continue;
            draw.AddLine(new float2(x, m0), new float2(x, m0 + S(8f)), color, 1.5f);
            var w = ImGui.CalcTextSize(text).X;
            // (Labels that would overlap the one before drop a line.)
            var y = x - w * 0.5f < lastRight ? m0 + S(8f) + ImGui.GetTextLineHeight() : m0 + S(8f);
            draw.AddText(new float2(Math.Clamp(x - w * 0.5f, x0, x1 - w), Math.Min(y, m1 - ImGui.GetTextLineHeight())), color, text);
            if (y == m0 + S(8f))
                lastRight = x + w * 0.5f + S(4f);
        }

        var mouse = ImGui.GetIO().MousePos;
        if (mouse.X < x0 || mouse.X > x1 || mouse.Y < min.Y || mouse.Y > y1)
            return;
        var a = a0 + (mouse.X - x0) / (x1 - x0) * (a1 - a0);
        if (chart.Speeds.FirstOrDefault(s => s.From <= a && a < s.To) is { } here && (here.Passenger is not null || here.Freight is not null))
            ImGui.SetTooltip($"Passenger {(here.Passenger is { } hp ? Units.Speed(hp / Units.MphPerMetrePerSecond) : "none")}, freight {(here.Freight is { } hf ? Units.Speed(hf / Units.MphPerMetrePerSecond) : "none")} (left to right)");
    }
}
