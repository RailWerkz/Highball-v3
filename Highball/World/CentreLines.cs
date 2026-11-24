using Highball.Session.Route;
using Highball.Track;

namespace Highball.World;

/// The finished track's centre lines (track only: not roads, nor mapped track's marks on the ground), thinned to a point every few metres and filed by square, to draw round the camera.
public sealed class CentreLines
{
    public const double Square = 400.0;
    private const double Spacing = 6.0;

    /// Each square's runs of points (x, rail height, z), a run ending where its line leaves the square.
    private readonly Dictionary<(int, int), List<(double X, float Y, double Z)[]>> _squares = [];

    public static CentreLines Of(TrackPrint print, RouteState route)
    {
        // The lines track's built as: those its ways became, less any a road or a mapped track's mark became.
        var ways = route.AllWays.ToList();
        var others = print.WayLines(ways.Where(w => !w.Rail || TrackTags.IsGuide(w))).Values.SelectMany(l => l).ToHashSet();
        var track = print.WayLines(ways.Where(w => w.Rail && !TrackTags.IsGuide(w))).Values.SelectMany(l => l).Where(l => !others.Contains(l)).ToHashSet();

        var lines = new CentreLines();
        var run = new List<(double X, float Y, double Z)>();
        foreach (var line in print.Lines.Values)
        {
            if (line.Count < 2 || !track.Contains(line.Name))
                continue;
            run.Clear();
            (int, int)? square = null;
            var since = 0.0;
            for (var i = 0; i < line.Count; i++)
            {
                if (i > 0)
                    since += Math.Sqrt(Math.Pow(line.X[i] - line.X[i - 1], 2) + Math.Pow(line.Z[i] - line.Z[i - 1], 2));
                var here = ((int)Math.Floor(line.X[i] / Square), (int)Math.Floor(line.Z[i] / Square));
                var point = (line.X[i], line.Y[i], line.Z[i]);
                if (square is { } s && s != here)
                {
                    // (The point over the edge ends this square's run and starts the next, so the line's unbroken.)
                    run.Add(point);
                    lines.File(s, run);
                    run.Clear();
                    since = 0.0;
                }

                square = here;
                if (run.Count == 0 || since >= Spacing || i == line.Count - 1)
                {
                    run.Add(point);
                    since = 0.0;
                }
            }

            if (square is { } last)
                lines.File(last, run);
        }

        return lines;
    }

    private void File((int, int) square, List<(double X, float Y, double Z)> run)
    {
        if (run.Count < 2)
            return;
        if (!_squares.TryGetValue(square, out var runs))
            _squares[square] = runs = [];
        runs.Add([.. run]);
    }

    /// The runs in the squares within reach (metres) of a place.
    public IEnumerable<(double X, float Y, double Z)[]> Near(double x, double z, double reach)
    {
        var (i0, i1) = ((int)Math.Floor((x - reach) / Square), (int)Math.Floor((x + reach) / Square));
        var (j0, j1) = ((int)Math.Floor((z - reach) / Square), (int)Math.Floor((z + reach) / Square));
        for (var j = j0; j <= j1; j++)
        for (var i = i0; i <= i1; i++)
            if (_squares.TryGetValue((i, j), out var runs))
                foreach (var run in runs)
                    yield return run;
    }
}
