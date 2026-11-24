using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using RailWerkz.Network;

namespace Highball.Track;

/// The track rebuilt round an edit, coming out as a full rebuild of the edited route would.
///
/// The ways round the edit (a window: every way through its squares, every way meeting those, and the whole of every chain they're
/// in) are built twice with TrackBuild's own code, as the route was and as it is. Where the two builds differ is what the edit changed:
/// the chunks round it are built again, and the ground under them. That's taken only once the window's shown to be enough: round
/// every chunk built again, and some way past, the window's build of the route as it was has to match the full build of it (the
/// TrackPrint kept, solved) at every point, hash for hash. Where it doesn't, the window's grown there and built again; if it grows
/// past MostSquares, null (the whole route has to be built). So nothing's held or eased: what's taken is what a full build makes,
/// and it doesn't matter in what order the route's edits came.
public sealed class LocalTrack
{
    /// The window's squares, metres.
    public const double Square = 250.0;
    /// The changed places' squares, metres.
    private const double Fine = 50.0;
    /// Round what changed, the chunks built again; round them, the ground taken from the window's build (Taken); round that, what has
    /// to match the full build (Checked); round that, the window.
    private const double ChunkReach = 150.0;
    private const double Taken = 50.0;
    private const double Checked = 200.0;
    private const double Context = 750.0;
    /// How far round a place that didn't match the window's grown the first time, twice as far each time after.
    private const double Grow = 750.0;
    private const int MostSquares = 2500;
    private const int MostRounds = 6;

    /// The window's build of the route as it is now: its lines and what the ground's shaped from, for what's built again.
    public required TrackBuild Build { get; init; }
    /// The chunks to build again (TrackMeshes' keys).
    public required IReadOnlySet<(int X, int Z)> Chunks { get; init; }
    public required double ChunkSize { get; init; }
    /// Lines gone, and made or changed, by name.
    public required IReadOnlyList<long> Gone { get; init; }
    public required IReadOnlyList<long> Changed { get; init; }
    /// What it did, for the log.
    public required string Summary { get; init; }

    private readonly TrackPrint _before;
    private readonly TrackPrint _after;
    private readonly ITerrainHeights _terrain;

    private LocalTrack(TrackPrint before, TrackPrint after, ITerrainHeights terrain) => (_before, _after, _terrain) = (before, after, terrain);

    /// The tiles any of the ground's taken from in.
    public IReadOnlySet<CellId> Tiles => _tiles ??= _terrain.Tiles.Where(t =>
    {
        var size = (_terrain.Samples - 1) * (double)_terrain.Spacing;
        return Chunks.Any(c => c.X * ChunkSize - Taken < (t.I + 1) * size && (c.X + 1) * ChunkSize + Taken > t.I * size &&
                               c.Z * ChunkSize - Taken < -t.J * size && (c.Z + 1) * ChunkSize + Taken > -(t.J + 1) * size);
    }).ToHashSet();

    private IReadOnlySet<CellId>? _tiles;

    /// The ground of each of Tiles, side by side, handed to shaped as the ground as built and the track's change to it (what the full
    /// build hands TrackBuild.ShapeGround's caller, less the one from the other): the window's where it's taken (Takes), as it was
    /// elsewhere (was: the change kept, or null where the track didn't shape the tile and it was as built, with the hand sculpting).
    public void ShapeGround(Func<CellId, float[]?> was, Action<CellId, float[], float[]> shaped)
    {
        var samples = _terrain.Samples;
        var (quads, spacing) = (samples - 1, (double)_terrain.Spacing);
        Build.ShapeGround((id, raw, track, ground) =>
        {
            var old = was(id);
            var change = new float[ground.Length];
            var (gx0, gz0) = (id.I * quads, -(id.J + 1) * quads);
            for (var sz = 0; sz < samples; sz++)
                for (var sx = 0; sx < samples; sx++)
                {
                    var k = sz * samples + sx;
                    change[k] = Takes((gx0 + sx) * spacing, (gz0 + sz) * spacing) ? ground[k] - raw[k] : old?[k] ?? ground[k] - track[k];
                }

            shaped(id, raw, change);
        }, Tiles);
    }

    /// Whether a detail region's taken from the window's build (its middle is).
    public bool Takes(NetworkLines.DetailRegion r) => Takes((r.Gx0 + r.Gx1) * 0.5 * _terrain.Spacing, (r.Gz0 + r.Gz1) * 0.5 * _terrain.Spacing);

    /// Whether the ground at a place (world metres) is to be taken from the window's build.
    public bool Takes(double x, double z) => Near(Chunks, ChunkSize, x, z, Taken);

    /// Whether a place is within reach of a chunk built again.
    private static bool Near(IReadOnlySet<(int X, int Z)> chunks, double size, double x, double z, double reach)
    {
        var (x0, x1) = ((int)Math.Floor((x - reach) / size), (int)Math.Floor((x + reach) / size));
        var (z0, z1) = ((int)Math.Floor((z - reach) / size), (int)Math.Floor((z + reach) / size));
        for (var i = x0; i <= x1; i++)
            for (var k = z0; k <= z1; k++)
                if (chunks.Contains((i, k)))
                    return true;
        return false;
    }

    /// The print with this rebuild's changes made to it.
    public void Apply(TrackPrint solved)
    {
        foreach (var name in Gone)
            solved.Lines.Remove(name);
        foreach (var name in Changed)
        {
            var after = _after.Lines[name];
            if (!solved.Lines.TryGetValue(name, out var had) || had.Count != after.Count || !_before.Lines.TryGetValue(name, out var before) || before.Count != after.Count)
            {
                solved.Lines[name] = after;
                continue;
            }

            // (Only the points the edit changed: the window's others may be short of what's beyond it.)
            var (x, z, y, hash) = ((double[])had.X.Clone(), (double[])had.Z.Clone(), (float[])had.Y.Clone(), (ulong[])had.Hash.Clone());
            for (var p = 0; p < after.Count; p++)
                if (before.Hash[p] != after.Hash[p])
                    (x[p], z[p], y[p], hash[p]) = (after.X[p], after.Z[p], after.Y[p], after.Hash[p]);
            solved.Lines[name] = new TrackPrint.Line { Name = name, X = x, Z = z, Y = y, Hash = hash, Half = after.Half, Nodes = after.Nodes };
        }

        foreach (var text in _before.Things.Keys.Where(t => !_after.Things.ContainsKey(t)))
            solved.Things.Remove(text);
        foreach (var (text, thing) in _after.Things.Where(t => !_before.Things.ContainsKey(t.Key)))
            solved.Things[text] = thing;
    }

    /// The track for after, from solved (the full build's print of before): null if anything but ways changed, or the window would
    /// have to grow too far. log: told each round.
    public static LocalTrack? Rebuild(TrackPrint solved, RouteState before, RouteState after, ITerrainHeights terrain, double chunkSize, Action<string>? log = null)
    {
        var clock = Stopwatch.StartNew();
        if (Edited(before, after) is not { } edited)
            return null;
        var (was, now) = (Index.Of(before), Index.Of(after));
        var tiles = new CachedTiles(terrain);

        // Where to start: the edited ways, and the lines they were.
        var places = new HashSet<(int, int)>();
        foreach (var way in edited)
            foreach (var key in Index.SquaresOf(way, before.Projection, Fine))
                places.Add(key);
        var lines = solved.WayLines(edited);
        foreach (var name in lines.Values.SelectMany(l => l))
            AddPoints(places, solved.Lines[name], null);

        var chunks = ChunksRound(places, chunkSize);
        var window = new HashSet<(int, int)>();
        // (Further than the edit's own places need at first: what it changes reaches past them, and a round to find that out costs
        // more than a window a little wider does.)
        Cover(window, chunks, chunkSize, Checked + Context + Grow);
        var grid = Grid.Of(solved);
        var grow = Grow;
        int? wrongBefore = null;

        for (var round = 1; round <= MostRounds; round++)
        {
            if (window.Count > MostSquares)
            {
                return Whole(solved, after, edited, tiles, chunkSize, clock, $"the window's grown to {window.Count} squares", log);
            }

            var (wasWays, nowWays) = (was.Ways(window), now.Ways(window));
            TrackBuild? old = null, built = null;
            // (Built side by side: each is its own NetworkLines, and the tiles are only read.)
            var buildClock = Stopwatch.StartNew();
            Parallel.Invoke(
                () => old = TrackBuild.Run(TrackInput.From(before, tiles, w => wasWays.Contains(w.Id)), before.AllTerrainEdits, tiles),
                () => built = TrackBuild.Run(TrackInput.From(after, tiles, w => nowWays.Contains(w.Id)), after.AllTerrainEdits, tiles));
            var (p0, p1) = (TrackPrint.Of(old!.Lines), TrackPrint.Of(built!.Lines));
            var buildMs = buildClock.ElapsedMilliseconds;

            // What the edit changed: every point the two builds differ at, every thing in one and not the other.
            places.Clear();
            var (gone, changed) = Diff(p0, p1, places);
            Relooked(places, edited, before.Projection);

            chunks = ChunksRound(places, chunkSize);
            string Said() => $"round {round}: window {window.Count} squares ({wasWays.Count}/{nowWays.Count} ways, {p1.Lines.Count} lines), " +
                             $"{gone.Count} lines gone, {changed.Count} made or changed, {chunks.Count} chunks; built {buildMs} ms";

            // The window has to reach well past all that's taken from it.
            var wanted = new HashSet<(int, int)>(window);
            Cover(wanted, chunks, chunkSize, Checked + Context);
            if (wanted.Count > window.Count)
            {
                log?.Invoke($"Local track: {Said()}; the window's to reach further");
                window = wanted;
                continue;
            }

            // And be enough there: its build of the route as it was is the full build's, round every chunk taken.
            var wrong = Mismatches(solved, grid, p0, chunks, chunkSize);
            if (wrong.Count > 0)
            {
                // (Growing the window only helps while it takes the differences down: where they stay, what's there depends on track
                // further off than a window goes, so the whole route's lines are built at once instead of round after round.)
                if (wrongBefore is { } last && wrong.Count > last * 2 / 3)
                    return Whole(solved, after, edited, tiles, chunkSize, clock, $"{Said()}; {wrong.Count} places still differ (from {last})", log);
                wrongBefore = wrong.Count;
                log?.Invoke($"Local track: {Said()}; {wrong.Count} places differ from the whole route's build, the window's grown round them");
                // (As far as it takes to reach somewhere it hasn't.)
                for (var had = window.Count; window.Count == had; grow *= 2.0)
                    foreach (var (x, z) in wrong)
                        Cover(window, x - grow, z - grow, x + grow, z + grow);
                continue;
            }

            var summary = $"{Said()}; {clock.ElapsedMilliseconds} ms";
            return new LocalTrack(p0, p1, tiles) { Build = built, Chunks = chunks, ChunkSize = chunkSize, Gone = gone, Changed = changed, Summary = summary };
        }

        return Whole(solved, after, edited, tiles, chunkSize, clock, $"still growing after {MostRounds} rounds", log);
    }

    /// The ways that differ between the two routes (as they were and as they are), or null if anything else does but the size of a
    /// switch at a point of one of those ways (as a switch laid with its track is).
    private static List<Way>? Edited(RouteState before, RouteState after)
    {
        if (before.Info.Zone != after.Info.Zone || before.Info.CellSize != after.Info.CellSize)
            return null;
        var edited = new List<Way>();
        var sized = new HashSet<long>();
        foreach (var key in before.Cells.Keys.Union(after.Cells.Keys))
        {
            var (a, b) = (before.Cells.GetValueOrDefault(key), after.Cells.GetValueOrDefault(key));
            if (ReferenceEquals(a, b))
                continue;
            if (!Rest(key, a).AsSpan().SequenceEqual(Rest(key, b)))
                return null;
            var (sa, sb) = (a?.SwitchSizes ?? new Dictionary<long, int>(), b?.SwitchSizes ?? new Dictionary<long, int>());
            foreach (var node in sa.Keys.Union(sb.Keys))
                if (sa.GetValueOrDefault(node) != sb.GetValueOrDefault(node))
                    sized.Add(node);
            var (wa, wb) = (a?.Ways ?? new Dictionary<long, Way>(), b?.Ways ?? new Dictionary<long, Way>());
            foreach (var (id, way) in wa)
                if (!wb.TryGetValue(id, out var other) || !Same(way, other))
                    edited.Add(way);
            foreach (var (id, way) in wb)
                if (!wa.TryGetValue(id, out var other) || !Same(way, other))
                    edited.Add(way);
        }

        // (A switch sized anywhere but on the edited track: the whole route's built.)
        var onEdited = edited.SelectMany(w => w.Nodes).ToHashSet();
        return sized.All(onEdited.Contains) ? edited : null;

        // (All but its ways and switch sizes; a cell that isn't there, as one with nothing in it.)
        static byte[] Rest(CellKey key, RouteCell? c) =>
            new RouteCell(key, [], c?.Nodes.Values ?? [], new Dictionary<long, int>(), c?.SwitchCurves ?? new Dictionary<long, float>(), c?.Shapes.Values ?? [], c?.Items ?? [], c?.TerrainEdits ?? []).Bytes;
    }

    private static bool Same(Way a, Way b)
    {
        if (ReferenceEquals(a, b))
            return true;
        var (wa, wb) = (new NetWriter().Reset(), new NetWriter().Reset());
        a.Write(wa);
        b.Write(wb);
        return wa.Span.SequenceEqual(wb.Span);
    }

    /// Where the ways whose look changed (TrackTags.Ballast, Rails, Mat) are, as changed places: a look changes no line, so nothing else
    /// would say their chunks are to be built again.
    private static void Relooked(HashSet<(int, int)> places, List<Way> edited, RouteProjection projection)
    {
        static string Look(Way w) => $"{w.Tags.GetValueOrDefault(TrackTags.Ballast)}|{w.Tags.GetValueOrDefault(TrackTags.RailSide)}|" +
                                     $"{w.Tags.GetValueOrDefault(TrackTags.RailTop)}|{w.Tags.GetValueOrDefault(TrackTags.Mat)}";
        foreach (var group in edited.GroupBy(w => w.Id))
            if (group.Select(Look).Distinct().Count() > 1 || group.Count() == 1 && Look(group.First()) != "|||")
                foreach (var way in group)
                    foreach (var key in Index.SquaresOf(way, projection, Fine))
                        places.Add(key);
    }

    private static (int, int) FineOf(double x, double z) => ((int)Math.Floor(x / Fine), (int)Math.Floor(z / Fine));

    /// A line's points (only those where it differs from other, if other's given) as changed places.
    /// The lines gone from one print to the other, and made or changed; every place they differ at (and every thing in one and not the
    /// other) added to places.
    private static (List<long> Gone, List<long> Changed) Diff(TrackPrint p0, TrackPrint p1, HashSet<(int, int)> places)
    {
        var (gone, changed) = (new List<long>(), new List<long>());
        foreach (var (name, a) in p0.Lines)
            if (!p1.Lines.ContainsKey(name))
            {
                gone.Add(name);
                AddPoints(places, a, null);
            }

        foreach (var (name, b) in p1.Lines)
        {
            if (!p0.Lines.TryGetValue(name, out var a) || a.Count != b.Count)
            {
                changed.Add(name);
                AddPoints(places, b, null);
                if (a is not null)
                    AddPoints(places, a, null);
                continue;
            }

            if (a.Hash.AsSpan().SequenceEqual(b.Hash))
                continue;
            changed.Add(name);
            AddPoints(places, a, b);
            AddPoints(places, b, a);
        }

        foreach (var thing in p0.Things.Values.Where(t => !p1.Things.ContainsKey(t.Text)).Concat(p1.Things.Values.Where(t => !p0.Things.ContainsKey(t.Text))))
            AddBox(places, thing.X0, thing.Z0, thing.X1, thing.Z1);
        return (gone, changed);
    }

    /// Where the window won't do: the whole route's lines built (exact by definition), and only what differs from before taken, so the
    /// ground and the chunks are still built again only round the edit.
    private static LocalTrack Whole(TrackPrint solved, RouteState after, List<Way> edited, ITerrainHeights tiles, double chunkSize, Stopwatch clock, string why, Action<string>? log)
    {
        var build = TrackBuild.Run(TrackInput.From(after, tiles, _ => true), after.AllTerrainEdits, tiles);
        var p1 = TrackPrint.Of(build.Lines);
        // (A copy to compare with: solved itself is what the changes are made to.)
        var before = new TrackPrint();
        foreach (var (name, line) in solved.Lines)
            before.Lines[name] = line;
        foreach (var (text, thing) in solved.Things)
            before.Things[text] = thing;
        var places = new HashSet<(int, int)>();
        var (gone, changed) = Diff(before, p1, places);
        Relooked(places, edited, after.Projection);
        var chunks = ChunksRound(places, chunkSize);
        var summary = $"{why}; the whole route's lines built, {gone.Count} lines gone, {changed.Count} made or changed, {chunks.Count} chunks; {clock.ElapsedMilliseconds} ms";
        log?.Invoke($"Local track: {summary}");
        return new LocalTrack(before, p1, tiles) { Build = build, Chunks = chunks, ChunkSize = chunkSize, Gone = gone, Changed = changed, Summary = summary };
    }

    private static void AddPoints(HashSet<(int, int)> places, TrackPrint.Line line, TrackPrint.Line? other)
    {
        for (var p = 0; p < line.Count; p++)
            if (other is null || other.Hash[p] != line.Hash[p])
                places.Add(FineOf(line.X[p], line.Z[p]));
    }

    private static void AddBox(HashSet<(int, int)> places, double x0, double z0, double x1, double z1)
    {
        for (var i = (int)Math.Floor(x0 / Fine); i <= (int)Math.Floor(x1 / Fine); i++)
            for (var k = (int)Math.Floor(z0 / Fine); k <= (int)Math.Floor(z1 / Fine); k++)
                places.Add((i, k));
    }

    /// The chunks within ChunkReach of any of the places.
    private static HashSet<(int X, int Z)> ChunksRound(HashSet<(int, int)> places, double size)
    {
        var chunks = new HashSet<(int, int)>();
        foreach (var (i, k) in places)
            for (var x = (int)Math.Floor((i * Fine - ChunkReach) / size); x <= (int)Math.Floor(((i + 1) * Fine + ChunkReach) / size); x++)
                for (var z = (int)Math.Floor((k * Fine - ChunkReach) / size); z <= (int)Math.Floor(((k + 1) * Fine + ChunkReach) / size); z++)
                    chunks.Add((x, z));
        return chunks;
    }

    /// The window's squares over every chunk and reach round it.
    private static void Cover(HashSet<(int, int)> window, IEnumerable<(int X, int Z)> chunks, double size, double reach)
    {
        foreach (var (x, z) in chunks)
            Cover(window, x * size - reach, z * size - reach, (x + 1) * size + reach, (z + 1) * size + reach);
    }

    private static void Cover(HashSet<(int, int)> window, double x0, double z0, double x1, double z1)
    {
        for (var i = (int)Math.Floor(x0 / Square); i <= (int)Math.Floor(x1 / Square); i++)
            for (var k = (int)Math.Floor(z0 / Square); k <= (int)Math.Floor(z1 / Square); k++)
                window.Add((i, k));
    }

    /// Where the window's build of the route as it was (built) differs from the full build's (solved), within Checked of the chunks:
    /// a point either has that the other hasn't, or hashes differently, or a thing in one and not the other.
    private static List<(double X, double Z)> Mismatches(TrackPrint solved, Grid grid, TrackPrint built, IReadOnlySet<(int X, int Z)> chunks, double size)
    {
        var wrong = new HashSet<(int, int)>();
        bool In(double x, double z) => Near(chunks, size, x, z, Checked);
        void Wrong(double x, double z) => wrong.Add(FineOf(x, z));

        foreach (var line in built.Lines.Values)
        {
            solved.Lines.TryGetValue(line.Name, out var full);
            for (var p = 0; p < line.Count; p++)
                if (In(line.X[p], line.Z[p]) && (full is null || full.Count != line.Count || full.Hash[p] != line.Hash[p]))
                    Wrong(line.X[p], line.Z[p]);
        }

        foreach (var (name, run) in grid.Runs(chunks, size, Checked))
        {
            var full = solved.Lines[name];
            built.Lines.TryGetValue(name, out var line);
            for (var p = run * Grid.Run; p < Math.Min(full.Count, (run + 1) * Grid.Run); p++)
                if (In(full.X[p], full.Z[p]) && (line is null || line.Count != full.Count || line.Hash[p] != full.Hash[p]))
                    Wrong(full.X[p], full.Z[p]);
        }

        bool Touches(TrackCanon.Thing t) => Near(chunks, size, (t.X0 + t.X1) * 0.5, (t.Z0 + t.Z1) * 0.5, Checked + Math.Max(t.X1 - t.X0, t.Z1 - t.Z0));
        foreach (var thing in built.Things.Values.Where(t => !solved.Things.ContainsKey(t.Text) && Touches(t)))
            Wrong((thing.X0 + thing.X1) * 0.5, (thing.Z0 + thing.Z1) * 0.5);
        foreach (var thing in solved.Things.Values.Where(t => !built.Things.ContainsKey(t.Text) && Touches(t)))
            Wrong((thing.X0 + thing.X1) * 0.5, (thing.Z0 + thing.Z1) * 0.5);

        return [.. wrong.Select(f => ((f.Item1 + 0.5) * Fine, (f.Item2 + 0.5) * Fine))];
    }

    /// The full build's lines filed by square, Run points at a time, to find what's near a place without looking at every point.
    private sealed class Grid
    {
        public const int Run = 32;
        private readonly Dictionary<(int, int), List<(long Name, int Run)>> _squares = [];

        public static Grid Of(TrackPrint print)
        {
            var grid = new Grid();
            foreach (var line in print.Lines.Values)
                for (var r = 0; r * Run < line.Count; r++)
                {
                    var (x0, z0, x1, z1) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
                    for (var p = r * Run; p < Math.Min(line.Count, (r + 1) * Run); p++)
                        (x0, z0, x1, z1) = (Math.Min(x0, line.X[p]), Math.Min(z0, line.Z[p]), Math.Max(x1, line.X[p]), Math.Max(z1, line.Z[p]));
                    for (var i = (int)Math.Floor(x0 / Square); i <= (int)Math.Floor(x1 / Square); i++)
                        for (var k = (int)Math.Floor(z0 / Square); k <= (int)Math.Floor(z1 / Square); k++)
                            (grid._squares.TryGetValue((i, k), out var list) ? list : grid._squares[(i, k)] = []).Add((line.Name, r));
                }

            return grid;
        }

        /// Every run with a square within reach of the chunks, once.
        public IEnumerable<(long Name, int Run)> Runs(IReadOnlySet<(int X, int Z)> chunks, double size, double reach)
        {
            var squares = new HashSet<(int, int)>();
            Cover(squares, chunks, size, reach);
            var seen = new HashSet<(long, int)>();
            foreach (var square in squares)
                if (_squares.TryGetValue(square, out var runs))
                    foreach (var run in runs)
                        if (seen.Add(run))
                            yield return run;
        }
    }

    /// A route's ways by square and by node, to pick a window's from.
    private sealed class Index
    {
        private static readonly ConditionalWeakTable<RouteState, Index> Made = new();
        private static readonly ConditionalWeakTable<Way, (int, int)[]> Squares = new();

        private readonly Dictionary<(int, int), List<Way>> _bySquare = [];
        private readonly Dictionary<long, List<Way>> _byNode = [];
        /// Chains are formed among the mapped tracks' marks and among everything else apart (NetworkLines.Solve): how many times each
        /// node's used and the ways ending at it, in each.
        private readonly Dictionary<(bool Guide, long Node), int> _uses = [];
        private readonly Dictionary<(bool Guide, long Node), List<Way>> _ends = [];
        private readonly Dictionary<long, Way> _ways = [];

        public static Index Of(RouteState route) => Made.GetValue(route, r => new Index(r));

        private Index(RouteState route)
        {
            foreach (var way in route.AllWays)
            {
                if (way.Nodes.Length < 2 || way.Lat.Length != way.Nodes.Length || way.Lon.Length != way.Nodes.Length)
                    continue;
                _ways[way.Id] = way;
                foreach (var square in Squares.GetValue(way, w => SquaresOf(w, route.Projection, Square)))
                    (_bySquare.TryGetValue(square, out var list) ? list : _bySquare[square] = []).Add(way);
                var guide = way.Rail && TrackTags.IsGuide(way);
                foreach (var node in way.Nodes)
                {
                    (_byNode.TryGetValue(node, out var list) ? list : _byNode[node] = []).Add(way);
                    _uses[(guide, node)] = _uses.GetValueOrDefault((guide, node)) + 1;
                }

                foreach (var node in (long[])[way.Nodes[0], way.Nodes[^1]])
                    (_ends.TryGetValue((guide, node), out var list) ? list : _ends[(guide, node)] = []).Add(way);
            }
        }

        /// The squares (size metres) a way's points and the stretches between them pass through.
        public static (int, int)[] SquaresOf(Way way, RouteProjection projection, double size)
        {
            var squares = new HashSet<(int, int)>();
            (double X, double Z)? last = null;
            for (var i = 0; i < Math.Min(way.Lat.Length, way.Lon.Length); i++)
            {
                var p = projection.Forward(new GeoPoint(way.Lat[i], way.Lon[i]));
                var (x, z) = (p.East, -p.North);
                if (last is { } q)
                {
                    var steps = (int)Math.Ceiling(Math.Sqrt((x - q.X) * (x - q.X) + (z - q.Z) * (z - q.Z)) / (size * 0.5));
                    for (var s = 1; s < steps; s++)
                        squares.Add(((int)Math.Floor((q.X + (x - q.X) * s / steps) / size), (int)Math.Floor((q.Z + (z - q.Z) * s / steps) / size)));
                }

                squares.Add(((int)Math.Floor(x / size), (int)Math.Floor(z / size)));
                last = (x, z);
            }

            return [.. squares];
        }

        /// The window's ways: through its squares, meeting those at a node, and the rest of every chain any of them is in.
        public HashSet<long> Ways(HashSet<(int, int)> window)
        {
            var taken = new HashSet<long>();
            var open = new Queue<Way>();
            void Take(Way way)
            {
                if (taken.Add(way.Id))
                    open.Enqueue(way);
            }

            var through = new List<Way>();
            foreach (var square in window)
                if (_bySquare.TryGetValue(square, out var list))
                    through.AddRange(list);
            foreach (var way in through)
                foreach (var node in way.Nodes)
                    foreach (var meeting in _byNode[node])
                        Take(meeting);

            while (open.TryDequeue(out var way))
            {
                var guide = way.Rail && TrackTags.IsGuide(way);
                // (Two lines ending at a node can be one line in the build: one chain, where nothing else uses the node, or joined after
                // through a switch, where track laid by hand carries on; either way its name comes from all of it, so all of it is taken.)
                foreach (var node in (long[])[way.Nodes[0], way.Nodes[^1]])
                    if (_ends.TryGetValue((guide, node), out var ends) && ends.Count == 2)
                        Take(ends[0] == way ? ends[1] : ends[0]);
            }

            return taken;
        }
    }

    /// The terrain's tiles each read once, for both of a rebuild's builds and the ground it shapes after.
    private sealed class CachedTiles(ITerrainHeights terrain) : ITerrainHeights
    {
        private readonly ConcurrentDictionary<CellId, Lazy<float[]>> _tiles = new();

        public int Samples => terrain.Samples;
        public float Spacing => terrain.Spacing;
        public IReadOnlySet<CellId> Tiles => terrain.Tiles;

        public float[] Load(CellId tile) => (float[])_tiles.GetOrAdd(tile, t => new Lazy<float[]>(() => terrain.Load(t))).Value.Clone();
    }
}
