using Highball.Track;

namespace Highball.Editor.Tools;

/// A siding junction's lead, as laid on straight track: the switch's own lead curve at its size's radius from the points
/// out past the frog, a straight at the frog angle, and a reverse curve of the same radius bringing the siding in parallel
/// at exactly the spacing. On a curved line the same offset is taken across the line, so the siding follows it.
public static class SidingLead
{
    /// How far along the main line the lead takes (metres), for a size and spacing.
    public static double Length(int number, double spacing)
    {
        var (radius, angle, rise, straight) = Parts(number, spacing);
        return 2.0 * radius * Math.Sin(angle) + straight;
    }

    /// How far off the main line the siding is, x metres along it from the points.
    public static double Offset(int number, double spacing, double x)
    {
        var (radius, angle, rise, straight) = Parts(number, spacing);
        var arc = radius * Math.Sin(angle);
        var length = 2.0 * arc + straight;
        if (x <= 0.0)
            return 0.0;
        if (x >= length)
            return spacing;
        if (x <= arc)
            return radius - Math.Sqrt(radius * radius - x * x);
        if (x <= arc + straight)
            return rise + (x - arc) * Math.Tan(angle);
        var back = length - x;
        return spacing - (radius - Math.Sqrt(radius * radius - back * back));
    }

    /// The lead curve's radius, the angle it turns to (the frog's, where the spacing leaves room), how far over that takes
    /// it, and the straight between it and the reverse curve, along the line.
    private static (double Radius, double Angle, double Rise, double Straight) Parts(int number, double spacing)
    {
        double radius = Turnout.RadiusOf(number);
        var angle = Math.Asin(Math.Min(1.0, Turnout.FrogOf(number) / radius));
        var rise = radius * (1.0 - Math.Cos(angle));
        if (2.0 * rise > spacing)
        {
            // Too close for the lead curve to reach the frog angle and come back: an S of two curves, no straight.
            angle = Math.Acos(1.0 - spacing / (2.0 * radius));
            return (radius, angle, radius * (1.0 - Math.Cos(angle)), 0.0);
        }

        return (radius, angle, rise, (spacing - 2.0 * rise) / Math.Tan(angle));
    }
}
