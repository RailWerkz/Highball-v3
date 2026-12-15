using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackGeometry;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Route Statistics window (Window menu, docked bottom): the track read in counted up, by kind of track (length), its junctions
/// by frog, its signals, control points, crossings and objects, its sharpest curve and steepest grade. Counted again only when the
/// track, its grades or its objects change.
public sealed partial class EditorScreen
{
    private const string StatsWindow = "Route Statistics";
    private bool _showStats;
    private (int Track, int Grade, int Objects) _statsAt = (-1, -1, -1);
    private (string Label, string Value)[] _statsTrack = [], _statsRest = [];

    private void DrawRouteStats()
    {
        var track = _world.Track;
        if (_statsAt != (track.Version, track.GradeVersion, track.ObjectsVersion))
        {
            _statsAt = (track.Version, track.GradeVersion, track.ObjectsVersion);
            CountRoute();
        }

        var width = ImGui.GetContentRegionAvail().X;
        var half = (width - S(16f)) * 0.5f;
        ImGui.BeginChild("##statstrack", new float2(half, 0f));
        Heading("Track");
        Rows("##statstrackrows", _statsTrack, half);
        ImGui.EndChild();
        ImGui.SameLine(0f, S(16f));
        ImGui.BeginChild("##statsrest", new float2(half, 0f));
        Heading("Route");
        Rows("##statsrestrows", _statsRest, half);
        ImGui.EndChild();
    }

    private void CountRoute()
    {
        var track = _world.Track;
        var c = CultureInfo.InvariantCulture;
        var segments = track.Segments.Values;
        var byType = segments.GroupBy(s => s.TrackType).OrderByDescending(g => g.Sum(s => s.Part.Length))
            .Select(g => ($"{g.Key}", Units.Distance(g.Sum(s => s.Part.Length)))).ToList();
        byType.Insert(0, ("All track", Units.Distance(segments.Sum(s => s.Part.Length))));
        var curves = segments.Where(s => s.Part.Curve && !s.Leg).ToList();
        if (curves.Count > 0)
        {
            var sharpest = curves.MinBy(s => s.Part.Radius)!;
            byType.Add(("Curved", Units.Distance(curves.Sum(s => s.Part.Length))));
            byType.Add(("Sharpest curve", $"{CurveLabel(sharpest.Part.Radius)} (segment {sharpest.Id})"));
        }

        // (Steepest grade over a run: rise over its length, end to end.)
        var seen = new HashSet<TrackSegment>();
        var (steepest, steepRun) = (0.0, -1);
        foreach (var segment in segments)
        {
            if (seen.Contains(segment))
                continue;
            var (run, a, b) = RunOf(segment);
            seen.UnionWith(run);
            var length = run.Sum(s => s.Part.Length);
            if (length < 30.0)
                continue;
            var grade = Math.Abs(track.NodeHeight(b) - track.NodeHeight(a)) / length * 100.0;
            if (grade > steepest)
                (steepest, steepRun) = (grade, run[0].Id);
        }

        if (steepRun >= 0)
            byType.Add(("Steepest grade", string.Create(c, $"{steepest:0.00} % (segment {steepRun})")));
        _statsTrack = [.. byType];

        var junctions = track.Junctions.Values;
        var rest = new List<(string, string)>
        {
            ("Junctions", junctions.Count(j => j.Kind != JunctionKind.Diamond).ToString(c)),
        };
        rest.AddRange(junctions.Where(j => j.Kind != JunctionKind.Diamond && j.Number > 0).GroupBy(j => j.Number).OrderBy(g => g.Key)
            .Select(g => ($"  No. {g.Key}", g.Count().ToString(c))));
        rest.Add(("Diamonds", junctions.Count(j => j.Kind == JunctionKind.Diamond).ToString(c)));
        rest.Add(("Controlled switches", junctions.Count(j => j.Controlled).ToString(c)));
        rest.Add(("Signals", track.Signals.Count.ToString(c)));
        rest.Add(("Circuit joints", track.Nodes.Values.Count(n => n.CircuitJoint).ToString(c)));
        var objects = track.Objects.Values;
        rest.Add(("Crossings", objects.Count(o => o.Kind == ObjectKind.Crossing).ToString(c)));
        rest.Add(("Bridges", objects.Count(o => o.Kind == ObjectKind.Bridge).ToString(c)));
        rest.Add(("Tunnels", objects.Count(o => o.Kind == ObjectKind.Tunnel).ToString(c)));
        rest.Add(("Signs", objects.Count(o => o.Kind == ObjectKind.Sign).ToString(c)));
        rest.Add(("Other objects", objects.Count(o => o.Kind is not (ObjectKind.Crossing or ObjectKind.Bridge or ObjectKind.Tunnel or ObjectKind.Sign)).ToString(c)));
        _statsRest = [.. rest];
    }
}
