using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// View > Grade Profile: the selected track seen from the side. From the run or node selected on the Track tool's Edit page, its
/// track followed on either way (at each node straight on: through a turnout along its straight route, over a diamond) as far as
/// ProfileReach; drawn as its height along it (bold), the ground under the trackbed beneath it (shaded), and the track beside it
/// (within GradeSolver.Beside: faint), with its turnouts' points, its diamonds and its held nodes marked and the selected place
/// upright. Heights stretched to fill the graph; its cant in a strip under it (0 to 6 in: ramping along each spiral, steady round each
/// curve); a legend under that. Under the pointer: how far along, the track's height, its grade and its cant there.
public sealed partial class EditorScreen
{
    private bool _showProfile;

    /// How far either way from what's selected the profile follows the track (metres); how far apart it's read along it.
    private const double ProfileReach = 1500.0, ProfileStep = 2.0, BesideStep = 10.0;

    private sealed record ProfileTrace(List<(double Along, double Track, double Ground)> Samples, List<List<(double Along, double Height)>> Beside,
        List<(double Along, int Kind)> Marks, double Selected)
    {
        /// The cant along it (inches, whichever rail's raised), read where its heights are.
        public List<(double Along, double Cant)> Cants { get; init; } = [];

        /// The track it follows, in order, each with whether it's walked from its part's From.
        public List<(TrackSegment Segment, bool Forward)> Path { get; init; } = [];
    }

    /// The profile as traced (Trace), and what it was traced from: the segment, the track's version and its grading's.
    private ProfileTrace? _profile;
    private (int Segment, int Track, int Grade) _profileOf = (-1, -1, -1);

    private const int MarkPoints = 0, MarkDiamond = 1, MarkHeld = 2;

    private void DrawProfileWindow()
    {
        var width = S(760f);
        if (!BeginPanel("Grade Profile", ref width, ref _showProfile))
        {
            ImGui.End();
            return;
        }

        ProfileGraphs(width, S(280f), S(44f), S(ChartHeight));
        ProfileLegend(width);
        ImGui.End();
    }

    /// The profile itself: its heights, its cant and its chart, one under another, each so tall.
    private void ProfileGraphs(float width, float tall, float cant, float chartTall)
    {
        var start = _selectedRun is { Count: > 0 } run ? run[run.Count / 2] : _selected is { Segments.Count: > 0 } node ? node.Segments[0] : null;
        if (start is not null && _world.Track.Segments.ContainsKey(start.Id) && _world.Terrain is { } terrain)
        {
            var key = (start.Id, _world.Track.Version, _world.Track.GradeVersion);
            if (_profileOf != key)
                (_profile, _profileOf) = (Trace(start, terrain.Source), key);
        }
        else
            (_profile, _profileOf) = (null, (-1, -1, -1));

        var size = new float2(width, tall);
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var max = min + size;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, Sunken);
        draw.AddRect(min, max, Stroke);
        if (_profile is { Samples.Count: > 1 } profile)
        {
            DrawProfile(draw, profile, min, max);
            ProfileHandles(draw, profile, min, max);
        }
        var strip = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new float2(width, cant));
        draw.AddRectFilled(strip, strip + new float2(width, cant), Sunken);
        draw.AddRect(strip, strip + new float2(width, cant), Stroke);
        if (_profile is { Samples.Count: > 1 } traced)
            DrawCant(draw, traced, strip, strip + new float2(width, cant));
        var chart = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new float2(width, chartTall));
        draw.AddRectFilled(chart, chart + new float2(width, chartTall), Sunken);
        draw.AddRect(chart, chart + new float2(width, chartTall), Stroke);
        if (_profile is { Samples.Count: > 1 } charted)
            DrawChart(draw, charted, chart, chart + new float2(width, chartTall));
    }

    /// A row under the graph saying what each thing on it is.
    private void ProfileLegend(float width)
    {
        var height = ImGui.GetTextLineHeight();
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new float2(width, height));
        var draw = ImGui.GetWindowDrawList();
        var x = min.X;
        var middle = min.Y + height * 0.5f;
        void Entry(string label, Action<float2> swatch)
        {
            swatch(new float2(x + S(9f), middle));
            draw.AddText(new float2(x + S(22f), min.Y), TextDim, label);
            x += S(22f) + ImGui.CalcTextSize(label).X + S(16f);
        }

        Entry("Track", p => draw.AddLine(p - new float2(S(8f), 0f), p + new float2(S(8f), 0f), Accent, S(2.5f)));
        Entry("Track beside", p => draw.AddLine(p - new float2(S(8f), 0f), p + new float2(S(8f), 0f), TextDim.WithAlpha(0.45f), S(1.5f)));
        Entry("Cant", p => draw.AddRectFilled(p - new float2(S(8f), S(5f)), p + new float2(S(8f), S(5f)), CantColor));
        Entry("Ground", p => draw.AddRectFilled(p - new float2(S(8f), S(5f)), p + new float2(S(8f), S(5f)), Rgba.Hex(0x8A6A3F, 0.35f)));
        Entry("Selected", p => draw.AddLine(p - new float2(0f, S(7f)), p + new float2(0f, S(7f)), Accent.WithAlpha(0.5f), S(1f)));
        Entry("Turnout points", p => DrawMark(draw, p + new float2(0f, S(2f)), MarkPoints));
        Entry("Diamond", p => DrawMark(draw, p, MarkDiamond));
        Entry("Held node", p => DrawMark(draw, p, MarkHeld));
    }

    /// A mark on the profile: a turnout's points, a diamond, a held node.
    private static void DrawMark(ImDrawListPtr draw, float2 p, int kind)
    {
        switch (kind)
        {
            case MarkPoints:
                draw.AddTriangleFilled(p + new float2(0f, -S(7f)), p + new float2(-S(5f), S(2f)), p + new float2(S(5f), S(2f)), Text);
                break;
            case MarkDiamond:
                draw.AddLine(p + new float2(-S(5f), -S(5f)), p + new float2(S(5f), S(5f)), Text, S(2f));
                draw.AddLine(p + new float2(-S(5f), S(5f)), p + new float2(S(5f), -S(5f)), Text, S(2f));
                break;
            default:
                draw.AddQuadFilled(p + new float2(0f, -S(6f)), p + new float2(S(6f), 0f), p + new float2(0f, S(6f)), p + new float2(-S(6f), 0f), Rgba.White);
                break;
        }
    }

    /// The track from a segment followed on either way, read along it.
    private ProfileTrace Trace(TrackSegment start, TerrainSource source)
    {
        // (Each way from the segment's middle: the segments in order, each with whether it's walked from its part's From.)
        var path = new List<(TrackSegment Segment, bool Forward)>();
        var back = Follow(start, start.From, ProfileReach);
        back.Reverse();
        path.AddRange(back.Select(p => (p.Segment, !p.Forward)));
        var forwardPart = TrackNetwork.Squared(start.Part.From, start.From) <= TrackNetwork.Squared(start.Part.From, start.To);
        path.Add((start, forwardPart));
        path.AddRange(Follow(start, start.To, ProfileReach));

        var samples = new List<(double, double, double)>();
        var cants = new List<(double, double)>();
        var beside = new Dictionary<int, List<(double, double)>>();
        var marks = new List<(double, int)>();
        var on = path.Select(p => p.Segment).ToHashSet();
        var along = 0.0;
        var selected = 0.0;
        var nextBeside = 0.0;
        for (var i = 0; i < path.Count; i++)
        {
            var (segment, forward) = path[i];
            var profile = _world.Track.ProfileOf(segment);
            var length = segment.Part.Length;
            if (segment == start)
                selected = along + length * 0.5;
            var pieces = Math.Max(1, (int)Math.Ceiling(length / ProfileStep));
            for (var k = i == 0 ? 0 : 1; k <= pieces; k++)
            {
                var t = forward ? (double)k / pieces : 1.0 - (double)k / pieces;
                var at = segment.Part.At(t);
                var (wx, wz) = source.FromRoute(at);
                var s = along + length * k / pieces;
                samples.Add((s, profile.HeightAt(t), source.GroundAt(wx, wz)));
                cants.Add((s, Math.Abs(TrackCant.At(segment, t))));
                if (s < nextBeside)
                    continue;
                nextBeside = s + BesideStep;
                foreach (var other in _world.Track.SegmentsNear(at, GradeSolver.Beside))
                {
                    if (on.Contains(other) || other.Part.DistanceTo(at) > GradeSolver.Beside)
                        continue;
                    if (!beside.TryGetValue(other.Id, out var line))
                        beside[other.Id] = line = [];
                    line.Add((s, _world.Track.ProfileOf(other).HeightAt(other.Part.ShareOf(at))));
                }
            }

            // (What's at the node it ends at.)
            var end = forward == (TrackNetwork.Squared(segment.Part.From, segment.From) <= TrackNetwork.Squared(segment.Part.From, segment.To)) ? segment.To : segment.From;
            along += length;
            if (end.Held)
                marks.Add((along, MarkHeld));
            if (end.Segments.Count >= 3)
                marks.Add((along, MarkPoints));
        }

        // (Its diamonds: where a crossing segment's on the path.)
        var starts = new Dictionary<TrackSegment, double>();
        var walked = 0.0;
        foreach (var (segment, forward) in path)
        {
            starts[segment] = walked;
            walked += segment.Part.Length;
        }

        foreach (var junction in _world.Track.Junctions.Values)
            if (junction.Kind == JunctionKind.Diamond)
                foreach (var id in junction.Crossing)
                    if (_world.Track.Segments.TryGetValue(id, out var crossing) && starts.TryGetValue(crossing, out var from))
                    {
                        var forward = path.First(p => p.Segment == crossing).Forward;
                        var t = crossing.Part.ShareOf(junction.At);
                        marks.Add((from + (forward ? t : 1.0 - t) * crossing.Part.Length, MarkDiamond));
                    }

        return new ProfileTrace(samples, [.. beside.Values.Where(l => l.Count > 1)], marks, selected) { Cants = cants, Path = path };
    }

    /// The track on from a segment through one of its nodes, so far: at each node the segment most nearly straight on, till there's
    /// none, it comes back on itself, or it's gone far enough. Each with whether it's walked from its part's From.
    private List<(TrackSegment Segment, bool Forward)> Follow(TrackSegment from, TrackNode node, double reach)
    {
        var path = new List<(TrackSegment, bool)>();
        var seen = new HashSet<TrackSegment> { from };
        var (segment, at, gone) = (from, node, 0.0);
        while (gone < reach)
        {
            var leaving = TrackNetwork.Leaving(segment, at);
            TrackSegment? next = null;
            var best = 0.5;
            foreach (var other in at.Segments)
            {
                if (other == segment)
                    continue;
                var way = TrackNetwork.Leaving(other, at);
                var against = -(way.X * leaving.X + way.Z * leaving.Z);
                if (against > best)
                    (best, next) = (against, other);
            }

            if (next is null || !seen.Add(next))
                break;
            var forward = TrackNetwork.Squared(next.Part.From, at) <= TrackNetwork.Squared(next.Part.To, at);
            path.Add((next, forward));
            gone += next.Part.Length;
            (segment, at) = (next, next.From == at ? next.To : next.From);
        }

        return path;
    }

    /// The profile drawn into its box: heights stretched to fill it (at least a couple of metres from top to bottom).
    private void DrawProfile(ImDrawListPtr draw, ProfileTrace profile, float2 min, float2 max)
    {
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

        // Heights up the side, distances along the foot.
        for (var k = 0; k <= 4; k++)
        {
            var h = low + (high - low) * k / 4.0;
            draw.AddLine(new float2(x0, Y(h)), new float2(x1, Y(h)), Stroke);
            var label = Units.Height(h);
            draw.AddText(new float2(x0 - ImGui.CalcTextSize(label).X - S(6f), Y(h) - ImGui.CalcTextSize(label).Y * 0.5f), TextFaint, label);
        }

        for (var k = 0; k <= 6; k++)
        {
            var a = a0 + (a1 - a0) * k / 6.0;
            var label = Units.Length(a - profile.Selected);
            var w = ImGui.CalcTextSize(label).X;
            draw.AddText(new float2(Math.Clamp(X(a) - w * 0.5f, x0, x1 - w), y1 + S(4f)), TextFaint, label);
        }

        // The ground, shaded beneath; the track beside, faint; the track, bold.
        for (var i = 0; i + 1 < samples.Count; i++)
        {
            var (p, q) = (samples[i], samples[i + 1]);
            draw.AddQuadFilled(new float2(X(p.Along), Y(p.Ground)), new float2(X(q.Along), Y(q.Ground)), new float2(X(q.Along), y1), new float2(X(p.Along), y1),
                Rgba.Hex(0x8A6A3F, 0.35f));
        }

        foreach (var line in profile.Beside)
        {
            var points = line.Select(p => new float2(X(p.Along), Y(p.Height))).ToArray();
            draw.AddPolyline(points, TextDim.WithAlpha(0.45f), ImDrawFlags.None, S(1.5f));
        }

        draw.AddPolyline(samples.Select(s => new float2(X(s.Along), Y(s.Track))).ToArray(), Accent, ImDrawFlags.None, S(2.5f));

        foreach (var (a, kind) in profile.Marks)
        {
            var x = X(a);
            var h = Interpolated(samples, a);
            DrawMark(draw, new float2(x, Y(h)), kind);
        }

        var selected = X(profile.Selected);
        draw.AddLine(new float2(selected, y0), new float2(selected, y1), Accent.WithAlpha(0.5f), S(1f));

        // Under the pointer: how far along, the height, the grade.
        var mouse = ImGui.GetIO().MousePos;
        if (mouse.X < x0 || mouse.X > x1 || mouse.Y < min.Y || mouse.Y > max.Y)
            return;
        var along = a0 + (mouse.X - x0) / (x1 - x0) * (a1 - a0);
        var height = Interpolated(samples, along);
        var grade = (Interpolated(samples, along + 5.0) - Interpolated(samples, along - 5.0)) / 10.0;
        draw.AddLine(new float2(mouse.X, y0), new float2(mouse.X, y1), TextDim.WithAlpha(0.6f), S(1f));
        draw.AddCircleFilled(new float2(mouse.X, Y(height)), S(3.5f), Accent);
        var text = string.Create(CultureInfo.InvariantCulture, $"{Units.Length(along - profile.Selected)}   {Units.Height(height)}   {grade * 100.0:+0.00;-0.00}%");
        var size = ImGui.CalcTextSize(text);
        var at = new float2(Math.Min(mouse.X + S(8f), x1 - size.X), y0);
        draw.AddRectFilled(at - new float2(S(4f), S(2f)), at + size + new float2(S(4f), S(2f)), Surface);
        draw.AddText(at, Text, text);
    }

    private static readonly Rgba CantColor = Rgba.Hex(0xE5A445, 0.55f);

    /// The cant strip under the graph: the cant along the track, 0 at its foot and 6 in at its top, lined up with the graph above it;
    /// under the pointer, the cant there.
    private static void DrawCant(ImDrawListPtr draw, ProfileTrace profile, float2 min, float2 max)
    {
        var cants = profile.Cants;
        if (cants.Count < 2)
            return;
        var (pad, left) = (S(10f), S(64f));
        var (x0, x1, y0, y1) = (min.X + left, max.X - pad, min.Y + S(4f), max.Y - S(4f));
        var (a0, a1) = (profile.Samples[0].Along, profile.Samples[^1].Along);
        float X(double a) => (float)(x0 + (a - a0) / Math.Max(a1 - a0, 1e-6) * (x1 - x0));
        float Y(double c) => (float)(y1 - Math.Clamp(c / TrackCant.MaxCant, 0.0, 1.0) * (y1 - y0));
        draw.AddText(new float2(min.X + S(6f), y0), TextFaint, "6 in"u8);
        draw.AddText(new float2(min.X + S(6f), y1 - ImGui.GetTextLineHeight()), TextFaint, "0"u8);
        for (var i = 0; i + 1 < cants.Count; i++)
        {
            var (p, q) = (cants[i], cants[i + 1]);
            if (p.Cant <= 0.0 && q.Cant <= 0.0)
                continue;
            draw.AddQuadFilled(new float2(X(p.Along), Y(p.Cant)), new float2(X(q.Along), Y(q.Cant)), new float2(X(q.Along), y1), new float2(X(p.Along), y1), CantColor);
        }

        var mouse = ImGui.GetIO().MousePos;
        if (mouse.X < x0 || mouse.X > x1 || mouse.Y < min.Y || mouse.Y > max.Y)
            return;
        var along = a0 + (mouse.X - x0) / (x1 - x0) * (a1 - a0);
        var k = Math.Clamp(cants.FindIndex(c => c.Along >= along), 0, cants.Count - 1);
        var text = string.Create(CultureInfo.InvariantCulture, $"{cants[k].Cant:0.##} in");
        draw.AddLine(new float2(mouse.X, y0), new float2(mouse.X, y1), TextDim.WithAlpha(0.6f), S(1f));
        draw.AddText(new float2(Math.Min(mouse.X + S(8f), x1 - ImGui.CalcTextSize(text).X), y0), Text, text);
    }

    /// The track's height so far along the profile.
    private static double Interpolated(List<(double Along, double Track, double Ground)> samples, double along)
    {
        if (along <= samples[0].Along)
            return samples[0].Track;
        if (along >= samples[^1].Along)
            return samples[^1].Track;
        var (lo, hi) = (0, samples.Count - 1);
        while (hi - lo > 1)
        {
            var m = (lo + hi) / 2;
            if (samples[m].Along <= along)
                lo = m;
            else
                hi = m;
        }

        var (p, q) = (samples[lo], samples[hi]);
        return p.Track + (q.Track - p.Track) * (along - p.Along) / Math.Max(q.Along - p.Along, 1e-9);
    }
}
