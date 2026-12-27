using System.Globalization;
using Brutal.ImGuiApi;

namespace RailWerkz.UI;

/// Small pictures drawn as SVG paths (M, L, H, V, C, A and Z, small letters from where the last left off), turned to lines once and kept.
public static class Strokes
{
    private static readonly Dictionary<string, (float2[] Points, bool Closed)[]> Known = [];

    public static (float2[] Points, bool Closed)[] Of(string path) =>
        Known.TryGetValue(path, out var known) ? known : Known[path] = Flatten(path);

    /// A path's strokes as points.
    private static (float2[] Points, bool Closed)[] Flatten(string path)
    {
        var strokes = new List<(float2[], bool)>();
        var points = new List<float2>();
        var (at, k, command) = (new float2(0f, 0f), 0, ' ');

        float Number()
        {
            while (path[k] is ' ' or ',')
                k++;
            var from = k++;
            while (k < path.Length && (char.IsAsciiDigit(path[k]) || path[k] == '.'))
                k++;
            return float.Parse(path.AsSpan(from, k - from), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        float2 Point(bool relative)
        {
            var (x, y) = (Number(), Number());
            return relative ? at + new float2(x, y) : new float2(x, y);
        }

        void To(float2 p) => points.Add(at = p);

        void End(bool closed)
        {
            // (Back where it started: the closing line does that.)
            if (closed && points.Count > 2 && (points[^1] - points[0]) is var gap && MathF.Abs(gap.X) + MathF.Abs(gap.Y) < 0.01f)
                points.RemoveAt(points.Count - 1);
            if (points.Count > 1)
                strokes.Add(([.. points], closed));
            points.Clear();
        }

        while (true)
        {
            while (k < path.Length && path[k] is ' ' or ',')
                k++;
            if (k >= path.Length)
                break;
            if (char.IsAsciiLetter(path[k]))
                command = path[k++];
            var relative = char.IsAsciiLetterLower(command);
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    End(false);
                    To(Point(relative));
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    To(Point(relative));
                    break;
                case 'H':
                    To(new float2(Number() + (relative ? at.X : 0f), at.Y));
                    break;
                case 'V':
                    To(new float2(at.X, Number() + (relative ? at.Y : 0f)));
                    break;
                case 'C':
                {
                    var (a, b, c, d) = (at, Point(relative), Point(relative), Point(relative));
                    for (var n = 1; n <= 12; n++)
                    {
                        var (t, u) = (n / 12f, 1f - n / 12f);
                        To(a * (u * u * u) + b * (3f * u * u * t) + c * (3f * u * t * t) + d * (t * t * t));
                    }

                    break;
                }

                case 'A':
                {
                    var (r, _, _, large, sweep) = (Number(), Number(), Number(), Number() > 0f, Number() > 0f);
                    Arc(Point(relative), r, large, sweep);
                    break;
                }

                case 'Z':
                {
                    var start = points.Count > 0 ? points[0] : at;
                    End(true);
                    at = start;
                    break;
                }
            }
        }

        End(false);
        return [.. strokes];

        // (Round ones only.)
        void Arc(float2 to, float r, bool large, bool sweep)
        {
            var from = at;
            var half = (to - from) * 0.5f;
            var reach = half.X * half.X + half.Y * half.Y;
            var out_ = MathF.Sqrt(MathF.Max(0f, r * r - reach) / MathF.Max(reach, 1e-6f)) * (large == sweep ? -1f : 1f);
            var centre = from + half + new float2(-half.Y, half.X) * out_;
            var (start, end) = (MathF.Atan2(from.Y - centre.Y, from.X - centre.X), MathF.Atan2(to.Y - centre.Y, to.X - centre.X));
            var turn = end - start;
            if (sweep && turn <= 0f)
                turn += MathF.Tau;
            else if (!sweep && turn >= 0f)
                turn -= MathF.Tau;
            var steps = Math.Max(4, (int)(MathF.Abs(turn) * 5f));
            for (var n = 1; n <= steps; n++)
            {
                var angle = start + turn * n / steps;
                To(centre + new float2(MathF.Cos(angle), MathF.Sin(angle)) * MathF.Max(r, MathF.Sqrt(reach)));
            }
        }
    }

    /// A path on a square of 24 drawn in a square so big, its top left at a point.
    public static void Draw(ImDrawListPtr draw, string path, float2 at, float size, Rgba colour)
    {
        var unit = size / 24f;
        foreach (var (points, closed) in Of(path))
        {
            var placed = new float2[points.Length];
            for (var i = 0; i < points.Length; i++)
                placed[i] = at + points[i] * unit;
            draw.AddPolyline(placed, colour, closed ? ImDrawFlags.Closed : ImDrawFlags.None, MathF.Max(1.2f, unit * 2f));
        }
    }
}
