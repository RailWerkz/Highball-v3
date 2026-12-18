using Highball.World;

namespace Highball.Tests;

/// Turnouts on curves, worked out (JunctionGeometry.TurnoutLegOn), on curves of 250 to 1200 m both ways round, each hand, numbers 8 to
/// 15: each leg's parts joined end to end and in line; the turnout's curve leaving in line with the track and parting from it by its
/// frog's angle; an angled one's end Clearance out from the curve; one brought alongside ending so far beside the curve, going round
/// with it. Toward the inside of a curve sharper than the turnout's own, none (PlanTurnout's check).
public static class CurvedTurnouts
{
    public const string Name = "curved-turnouts";

    public static int Check()
    {
        var run = new Run(Name);
        var (worst, tried, failed) = ("", 0, 0);
        foreach (var radius in (double[])[250.0, 400.0, 600.0, 1200.0])
            foreach (var curveHand in (Hand[])[Hand.Left, Hand.Right])
                foreach (var hand in (Hand[])[Hand.Left, Hand.Right])
                    foreach (var number in (int[])[8, 10, 15])
                        foreach (var spacing in (double[])[0.0, 4.5, 12.0])
                        {
                            // (The track: a curve through the origin going east, its centre to the curve's hand.)
                            var d = (X: 1.0, Z: 0.0);
                            var side = JunctionGeometry.SideOf(d, curveHand);
                            var centre = (X: side.X * radius, Z: side.Z * radius);
                            var track = TrackGeometry.ArcTo((0.0, 0.0), d, Turn(centre, radius, d, side, 0.3));
                            var bend = JunctionGeometry.BendToward(track, (0.0, 0.0), d, hand);
                            if (bend > 0.0 && 1.0 / bend < JunctionGeometry.RadiusOf(number))
                                continue;
                            tried++;
                            var what = $"R {radius} curving {curveHand}, No. {number} to the {hand}, spacing {spacing}";
                            var leg = JunctionGeometry.TurnoutLegOn((0.0, 0.0), d, number, hand, spacing, bend);
                            var why = Wrong(leg, centre, radius, bend, d, number, spacing);
                            if (why is null)
                                continue;
                            failed++;
                            worst = $"{what}: {why}";
                            run.Note($"      {worst}");
                        }

        run.Check(failed == 0, $"{tried} turnouts on curves: each leg joined in line, parting by its frog's angle, ending as it should"
            + (failed > 0 ? $" ({failed} wrong)" : ""));
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// Where a curve round a centre takes a place on it going a way, turning so far (radians).
    private static (double X, double Z) Turn((double X, double Z) centre, double radius, (double X, double Z) d, (double X, double Z) side, double angle) =>
        (d.X * radius * Math.Sin(angle) + side.X * radius * (1.0 - Math.Cos(angle)), d.Z * radius * Math.Sin(angle) + side.Z * radius * (1.0 - Math.Cos(angle)));

    private static string? Wrong(List<TrackPart>? leg, (double X, double Z) centre, double radius, double bend, (double X, double Z) d, int number, double spacing)
    {
        if (leg is null or { Count: 0 })
            return "none worked out";
        var first = leg[0].DirectionAt(0.0);
        if (Distance(leg[0].From, (0.0, 0.0)) > 1e-6 || Math.Abs(first.X * d.X + first.Z * d.Z - 1.0) > 1e-6)
            return "doesn't leave the points in line with the track";
        for (var k = 1; k < leg.Count; k++)
        {
            var (a, b) = (leg[k - 1].DirectionAt(1.0), leg[k].DirectionAt(0.0));
            if (Distance(leg[k - 1].To, leg[k].From) > 1e-4 || Math.Abs(a.X * b.X + a.Z * b.Z - 1.0) > 1e-6)
                return $"parts {k - 1} and {k} not joined in line";
        }

        // (How far out from the curve, toward the turnout's side, and the angle to the curve going round there.)
        double Out((double X, double Z) p) => (bend > 0.0 ? 1.0 : -1.0) * (radius - Distance(p, centre));
        double Off((double X, double Z) p, (double X, double Z) w)
        {
            var (rx, rz) = ((p.X - centre.X) / Distance(p, centre), (p.Z - centre.Z) / Distance(p, centre));
            return Math.Asin(Math.Clamp(Math.Abs(w.X * rx + w.Z * rz), 0.0, 1.0));
        }

        var frog = JunctionGeometry.FrogAngle(number);
        var end = leg[^1].To;
        var way = leg[^1].DirectionAt(1.0);
        if (spacing <= 0.0)
        {
            var parting = Off(leg[0].To, leg[0].DirectionAt(1.0));
            if (Math.Abs(parting - frog) > 0.002)
                return $"parts from the track at {parting * 180 / Math.PI:0.00} deg, not its frog's {frog * 180 / Math.PI:0.00}";
            return Out(end) < JunctionGeometry.Clearance - 0.05 ? $"ends {Out(end):0.00} m out, not {JunctionGeometry.Clearance}" : null;
        }

        if (Math.Abs(Out(end) - spacing) > 0.01)
            return $"ends {Out(end):0.000} m beside the curve, not {spacing}";
        return Off(end, way) > 0.001 ? $"ends at {Off(end, way) * 180 / Math.PI:0.000} deg to the curve, not going round with it" : null;
    }

    private static double Distance((double X, double Z) a, (double X, double Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
}
