using Brutal;
using Highball.Sim;

namespace Highball.World;

/// Where trains have cleared the snow off the track round the camera, for drawing it swept (weather.glsl's track): a square of cells
/// (SunShadows.SweptCells a side, CellSize metres each) round the camera, each how cleared the track in it is. Made again from what
/// the trains have cleared (RailCondition: only the segments they've run on, and only those near) every half second or once the camera's
/// moved a good way; nothing kept for the rest of the map.
public sealed class SweptMap
{
    /// How big a cell is (metres).
    public const double CellSize = 2.0;

    /// How often it's made again (seconds), and how far the camera moves before it's made at once (metres).
    private const double Every = 0.5;
    private const double Strays = 64.0;

    /// What the trains have cleared, and the route's segments by id; none: no snow cleared drawn.
    public RailCondition? Condition { get; set; }
    public Func<int, TrackSegment?>? SegmentOf { get; set; }

    private readonly byte[] _cells = new byte[SunShadows.SweptCells * SunShadows.SweptCells];
    private (double X, double Z) _corner;
    private (double X, double Z)? _madeAt;
    private double _madeWhen = double.NegativeInfinity;
    private bool _empty = true;

    /// Its cells if they're new since last asked (else null), and where it lies relative to the camera (SunShadows.UseSwept's area; its
    /// cells a side nought when there's nothing swept).
    public (byte[]? Cells, float4 Area) Update(TerrainSource source, Camera camera, double now, CrossingMeshes? crossings = null)
    {
        byte[]? changed = null;
        var strayed = _madeAt is not var (mx, mz) || Math.Abs(camera.X - mx) > Strays || Math.Abs(camera.Z - mz) > Strays;
        if (strayed || now - _madeWhen >= Every)
        {
            changed = Make(source, camera, crossings) ? _cells : null;
            _madeWhen = now;
        }

        var side = SunShadows.SweptCells;
        return (changed, _empty ? default : new float4((float)(_corner.X - camera.X), (float)CellSize, (float)(_corner.Z - camera.Z), side));
    }

    /// Fills the cells round the camera from the cleared spans near it, and the track under crossings' roads (kept plowed: swept); whether
    /// there's anything new to copy up.
    private bool Make(TerrainSource source, Camera camera, CrossingMeshes? crossings)
    {
        var side = SunShadows.SweptCells;
        var half = side * CellSize * 0.5;
        var wasEmpty = _empty;
        _corner = (Math.Floor((camera.X - half) / CellSize) * CellSize, Math.Floor((camera.Z - half) / CellSize) * CellSize);
        _madeAt = (camera.X, camera.Z);
        Array.Clear(_cells);
        _empty = true;
        if (Condition is not { } condition || SegmentOf is not { } segmentOf)
            return !wasEmpty;

        var (routeX, routeZ) = source.ToRoute(camera.X, camera.Z);
        foreach (var (id, lo, hi) in condition.ClearedSpans)
        {
            if (segmentOf(id) is not { } segment)
                continue;
            var part = segment.Part;
            var length = Math.Max(part.Length, 1e-6);
            // (Skip spans whose ends and middle are all well off the square.)
            var reach = half + length * 0.5 + 10.0;
            var (cx, cz) = part.At(0.5);
            if (Math.Abs(cx - routeX) > reach || Math.Abs(cz - routeZ) > reach)
                continue;
            var share = condition.ClearedShare(segment, (lo + hi) * 0.5);
            if (share <= 0.0)
                continue;
            var value = (byte)Math.Clamp(share * 255.0, 0.0, 255.0);
            for (var along = Math.Max(lo, 0.0); along <= Math.Min(hi, length); along += CellSize * 0.5)
            {
                var (wx, wz) = source.FromRoute(part.At(along / length));
                var i = (int)Math.Floor((wx - _corner.X) / CellSize);
                var j = (int)Math.Floor((wz - _corner.Z) / CellSize);
                Mark(i, j, value);
            }
        }

        if (crossings is not null)
            foreach (var layout in crossings.Layouts)
            {
                if (Math.Abs(layout.At.X - routeX) > half + 20.0 || Math.Abs(layout.At.Z - routeZ) > half + 20.0)
                    continue;
                foreach (var track in layout.Tracks)
                {
                    var reach = (layout.HalfWidth + Crossings.Shoulder) / Crossings.Sine(layout.Way, track.Way);
                    for (var u = -reach; u <= reach; u += CellSize * 0.5)
                    {
                        var (wx, wz) = source.FromRoute((track.At.X + track.Way.X * u, track.At.Z + track.Way.Z * u));
                        Mark((int)Math.Floor((wx - _corner.X) / CellSize), (int)Math.Floor((wz - _corner.Z) / CellSize), 255);
                    }
                }
            }

        return !_empty || !wasEmpty;
    }

    /// The cell the track's in and those round it swept so much: the rails, the four-foot and the ballast's shoulders.
    private void Mark(int i, int j, byte value)
    {
        var side = SunShadows.SweptCells;
        for (var dj = -1; dj <= 1; dj++)
        for (var di = -1; di <= 1; di++)
        {
            var (x, y) = (i + di, j + dj);
            if (x < 0 || y < 0 || x >= side || y >= side)
                continue;
            ref var cell = ref _cells[y * side + x];
            if (value > cell)
                cell = value;
            _empty = false;
        }
    }
}
