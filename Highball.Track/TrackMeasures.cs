namespace Highball.Track;

/// How far the track may be laid off its mapped line, and how sharply it bends: what the fitting passes hold it to.
public static class TrackMeasures
{
    /// The sharpest bend track is laid to, metres of radius.
    public const float MinRadius = 60f;

    /// The furthest anything may lay the track from its mapped line: the data is the truth, within what a mapper's clicks
    /// are out by.
    public const double MaxStray = 1.5;
    /// The same for a switch's diverging route, which has to cut the corner of however sharply it was drawn.
    public const double MaxSwitchStray = 3.0;

    private const float BendWindow = 4f;

    /// How far a place is from the line's mapped shape around one of its points.
    public static double OffMapped(NetworkLine line, double x, double z, int point)
    {
        const int reach = 12;
        var (mx, mz) = (line.MappedX, line.MappedZ);
        if (mx.Length < 2)
            return 0.0;
        var best = double.MaxValue;
        for (var i = Math.Max(0, point - reach); i < Math.Min(mx.Length - 1, point + reach); i++)
        {
            var (dx, dz) = (mx[i + 1] - mx[i], mz[i + 1] - mz[i]);
            var t = Math.Clamp(((x - mx[i]) * dx + (z - mz[i]) * dz) / Math.Max(dx * dx + dz * dz, 1e-9), 0.0, 1.0);
            var (ex, ez) = (mx[i] + dx * t - x, mz[i] + dz * t - z);
            best = Math.Min(best, ex * ex + ez * ez);
        }

        return Math.Sqrt(best);
    }

    /// The radius the line bends at a point, measured over 8 m.
    public static float RadiusAt(NetworkLine line, int p)
    {
        (double X, double Z) At(float s)
        {
            var i = Array.BinarySearch(line.S, s);
            if (i >= 0)
                return (line.X[i], line.Z[i]);
            i = Math.Clamp(~i, 1, line.Count - 1);
            var t = (s - line.S[i - 1]) / MathF.Max(line.S[i] - line.S[i - 1], 1e-4f);
            return (line.X[i - 1] + (line.X[i] - line.X[i - 1]) * t, line.Z[i - 1] + (line.Z[i] - line.Z[i - 1]) * t);
        }

        var s = line.S[p];
        if (s < BendWindow || s > line.S[^1] - BendWindow)
            return float.MaxValue;
        var (a, b, c) = (At(s - BendWindow), (X: line.X[p], Z: line.Z[p]), At(s + BendWindow));
        var (ux, uz, vx, vz) = (b.X - a.X, b.Z - a.Z, c.X - b.X, c.Z - b.Z);
        var turn = Math.Abs(Math.Atan2(ux * vz - uz * vx, ux * vx + uz * vz));
        return turn > 1e-6 ? (float)(BendWindow / turn) : float.MaxValue;
    }
}
