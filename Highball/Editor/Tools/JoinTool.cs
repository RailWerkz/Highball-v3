using System.Globalization;
using Brutal.ImGuiApi;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Joins two loose track ends: click one, then the other, and the track between them is laid, leaving each end the way its track
/// runs and curving as it curves there (JoinCurve).
public sealed class JoinTool : EditorTool
{
    public override string Name => "Join";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Join;
    public override ImGuiKey? Key => ImGuiKey._4;

    /// How far back along each track its heading and curvature are read from, metres.
    private const double Sample = 60.0;

    private TrackEnd? _a;

    public override void Exit(EditorContext editor) => _a = null;

    public override bool Cancel(EditorContext editor)
    {
        if (_a is null)
            return false;
        _a = null;
        return true;
    }

    public override void Update(EditorContext editor)
    {
        // (An end that's gone, undone or joined meanwhile, is let go.)
        if (_a is { } held && !editor.Ends.Contains(held))
            _a = null;
        var hover = editor.EndUnderPointer;
        editor.ShowEnds(_a, hover);

        List<RoutePoint>? curve = null;
        if (_a is { } a && hover is { } b && b.Node != a.Node && (curve = Curve(editor.Route, a, b)) is { } points)
        {
            var length = 0.0;
            for (var i = 1; i < points.Count; i++)
            {
                editor.Preview(points[i - 1], points[i]);
                length += Math.Sqrt(Math.Pow(points[i].East - points[i - 1].East, 2) + Math.Pow(points[i].North - points[i - 1].North, 2));
            }

            editor.Label(b.At, string.Create(CultureInfo.InvariantCulture, $"{length:0} m"));
        }

        if (!editor.PointerFree || !Keyboard.Clicked() || hover is not { } picked)
            return;
        if (_a is not { } from || from.Node == picked.Node)
        {
            _a = _a is null ? picked : null;
            return;
        }

        if (curve is not null)
            editor.Submit(AddWay.Through(editor.Route, curve, from, picked));
        _a = null;
    }

    /// The track from one end to the other, or null if it can't be worked out.
    private static List<RoutePoint>? Curve(RouteState route, TrackEnd a, TrackEnd b)
    {
        if (Pose(route, a) is not { } pa || Pose(route, b) is not { } pb)
            return null;
        // Into b, the curve runs against the way b's track runs out of it, and so curves the other way round.
        var into = pb with { Heading = pb.Heading + Math.PI, Curvature = -pb.Curvature };
        return JoinCurve.Solve(pa, into, true, 0.0, 10.0) is { } fit ? [.. fit.Points.Select(p => new RoutePoint(p.X, -p.Z))] : null;
    }

    /// Where an end is, which way its track runs out of it and how it's curving there, from its line's points back from the end
    /// (x east, z south).
    private static JoinCurve.Pose? Pose(RouteState route, TrackEnd end)
    {
        if (route.FindWay(end.Way) is not { } way || way.Nodes.Length < 2)
            return null;
        var points = Enumerable.Range(0, way.Nodes.Length)
            .Select(i => route.Projection.Forward(new GeoPoint(way.Lat[i], way.Lon[i])))
            .Select(p => (X: p.East, Z: -p.North)).ToList();
        if (way.Nodes[0] != end.Node)
            points.Reverse();
        var back = new List<(double X, double Z)> { points[0] };
        var along = 0.0;
        for (var i = 1; i < points.Count && along < Sample; i++)
        {
            along += Math.Sqrt(Math.Pow(points[i].X - points[i - 1].X, 2) + Math.Pow(points[i].Z - points[i - 1].Z, 2));
            back.Add(points[i]);
        }

        return JoinCurve.Estimate(back);
    }
}
