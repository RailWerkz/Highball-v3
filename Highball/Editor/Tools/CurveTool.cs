using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Track;
using RailWerkz.UI;

namespace Highball.Editor.Tools;

/// Lays curved track on from where the track's got to (as v2's Track tool's Curve): a circular curve with an easement either side,
/// turning from the way the track runs, whose end lies towards the pointer. Carries on from Straight and Straight from it; at a free
/// start, the first piece is straight. A blue line runs on from the curve's end the way it leaves. Backspace stops.
public sealed class CurveTool : EditorTool
{
    public override string Name => "Curve";
    public override string Group => "Track";
    public override ToolIcon Icon => ToolIcon.Curve;
    public override ImGuiKey? Key => ImGuiKey._3;

    /// No curve tighter than this, metres.
    private const double Least = 150.0;

    /// How far the blue line runs on from the curve's end, metres.
    private const double GuideLength = 400.0;

    public override bool Cancel(EditorContext editor)
    {
        if (Laying.Current.Start is null)
            return false;
        Laying.Current.Clear();
        return true;
    }

    /// The piece the pointer here would add: its points, the way it runs out of its end, and its radius (infinite: straight).
    private static (List<RoutePoint> Points, double Heading, double Radius)? Piece(RoutePoint target)
    {
        var lay = Laying.Current;
        if (lay.Start is not { } s)
            return null;
        // (Worked as v2 did, x east and z south.)
        var (sx, sz) = (s.East, -s.North);
        var (cx, cz) = (target.East - sx, -target.North - sz);
        var reach = Math.Sqrt(cx * cx + cz * cz);
        if (reach < 1.0)
            return null;
        if (lay.Heading is not { } h)
            return ([s, target], Math.Atan2(target.East - s.East, target.North - s.North), double.PositiveInfinity);

        var d = (X: Math.Sin(h), Z: -Math.Cos(h));
        var along = cx * d.X + cz * d.Z;
        var side = d.X * cz - d.Z * cx;
        var half = Math.Atan2(side, along); // half the turn: a symmetric curve ends on the line at half its turn
        if (Math.Abs(half) < 0.25 * Math.PI / 180.0)
            return along < 1.0 ? null : ([s, new RoutePoint(s.East + Math.Sin(h) * along, s.North + Math.Cos(h) * along)], h, double.PositiveInfinity);

        half = Math.Clamp(half, -Math.PI * 0.49, Math.PI * 0.49);
        var turn = 2.0 * half;

        // The radius that puts the curve's end on the target (its tangent length grows with the radius), no tighter than the least.
        var want = reach / (2.0 * Math.Cos(half));
        var (lo, hi) = (1.0, 100000.0);
        for (var i = 0; i < 60; i++)
        {
            var mid = Math.Sqrt(lo * hi);
            if (AlignmentTrack.CurveAt(turn, mid, AlignmentTrack.DefaultEasing(mid)).Tangent < want)
                lo = mid;
            else
                hi = mid;
        }

        var radius = Math.Max(lo, Least);
        var curve = AlignmentTrack.CurveAt(turn, radius, AlignmentTrack.DefaultEasing(radius));
        var corner = (X: sx + d.X * curve.Tangent, Z: sz + d.Z * curve.Tangent);
        var (ox, oz) = (d.X * Math.Cos(turn) - d.Z * Math.Sin(turn), d.X * Math.Sin(turn) + d.Z * Math.Cos(turn));
        var end = (X: corner.X + ox * curve.Tangent, Z: corner.Z + oz * curve.Tangent);
        if (AlignmentTrack.Build((sx, sz), [new Corner(corner.X, corner.Z, radius, curve.Easing)], end) is not { } built)
            return null;
        var points = built.Points.Select(p => new RoutePoint(p.X, -p.Z)).ToList();
        points[0] = s;
        return (points, Math.Atan2(ox, -oz), radius);
    }

    public override void Update(EditorContext editor)
    {
        var lay = Laying.Current;
        lay.Forget(editor.Route);
        var snap = lay.Start is null ? editor.EndUnderPointer : null;
        editor.ShowEnds(snap ?? lay.From);

        var piece = editor.Pointer is { } p ? Piece(p) : null;
        if (piece is { } shown)
        {
            editor.Path(shown.Points);
            var end = shown.Points[^1];
            editor.Guide(end, new RoutePoint(end.East + Math.Sin(shown.Heading) * GuideLength, end.North + Math.Cos(shown.Heading) * GuideLength));
            var length = shown.Points.Zip(shown.Points.Skip(1), (a, b) => Math.Sqrt((b.East - a.East) * (b.East - a.East) + (b.North - a.North) * (b.North - a.North))).Sum();
            editor.Label(end, double.IsInfinity(shown.Radius)
                ? string.Create(CultureInfo.InvariantCulture, $"{length:0} m")
                : string.Create(CultureInfo.InvariantCulture, $"R {shown.Radius:0} m   {length:0} m"));
        }

        if (!editor.PointerFree || !Keyboard.Clicked() || editor.Pointer is not { } at)
            return;

        if (lay.Start is null)
        {
            lay.Begin(at, snap);
            return;
        }

        if (piece is { } laid)
        {
            var add = AddWay.Through(editor.Route, laid.Points, lay.From, null);
            if (editor.Submit(add))
                lay.Carry(add.Way, laid.Points);
        }
    }
}
