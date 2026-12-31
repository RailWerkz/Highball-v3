
namespace Highball.World;

/// The track drawn (World.TrackMesh), kept in step with it: a tile's built again whenever its track changes (and for every tile of track
/// read), in the background, one batch after another, and let go with its track; with it its bridges, and the lights, poles, signs,
/// buildings and signals as the network has them.
public sealed partial class RouteWorld
{
    /// The route tiles whose track is to be built again; those read already looked at; the batch being built.
    private readonly HashSet<Tile> _meshDue = [];

    /// The tiles whose bridges alone are due built again (what they're made of changed: nothing else of the tile).
    private readonly HashSet<Tile> _bridgeMeshDue = [];

    /// A tile's bridges built again, and nothing else of it (what one's made of changed).
    public void BridgesDue(IEnumerable<Tile> tiles) => _bridgeMeshDue.UnionWith(tiles);
    private readonly HashSet<Tile> _meshLooked = [];

    /// The tiles the network's changes have touched since the track meshes last looked for tiles read and let go (Track.Changed).
    private readonly HashSet<Tile> _meshTileWatch;
    private Task<BuiltBatch>? _meshWork;

    /// The network's objects' version the renderer's lights, poles, signs and buildings were last set from; and its version, its
    /// grading's and its objects' the signals were (a signal's mast stands by its track); the tiles the network's changes have touched
    /// since the signals were (Track.Changed: those round them set again).
    private int _objectsShown = -1, _signalsShown = -1, _showsLooked = -1;

    /// What each signal showed when it was last looked at (by its id).
    private readonly Dictionary<int, SignalShow> _signalShows = [];
    private readonly HashSet<Tile> _signalWatch;

    /// The tiles the network's changes have touched since the lights, poles, signs and buildings were last set (those round them set
    /// again: a span of wire's kept by one of its poles, the other maybe in the tile beside it).
    private readonly HashSet<Tile> _objectWatch;

    /// Each turnout end's points and stand as last worked out, by its junction and end: those near the tiles built again replaced
    /// (JunctionTrack), the rest kept.
    private readonly Dictionary<(int Junction, int End), SwitchPlan> _switchPlans = [];

    /// The tile under the camera, last frame: tiles due are taken nearest it first.
    private Tile _centre;

    /// How many tiles round the camera's the world is seen (Update): as far as the view reaches, and a tile more.
    private int _reach = int.MaxValue;

    /// Whether a tile's within sight of the camera. What's drawn of a tile (its track, bridges, crossings) is built only once it is:
    /// a tile read for a train far off (its track run on, its circuits) isn't built, nor are the tiles round it read in to build it, till
    /// the camera's near it. Otherwise, the camera gone far from the trains, each tile read for them is built, which reads the tiles
    /// round it, which are let go as the camera moves (none near it), read again for the trains, built again...
    private bool InSight(Tile tile) => Math.Max(Math.Abs(tile.I - _centre.I), Math.Abs(tile.J - _centre.J)) <= _reach;

    /// How long a frame the main thread spends readying tiles due, for each kind (milliseconds): the rest wait for the frames after,
    /// so flying into new track never stops the view.
    private const double DueBudget = 4.0;

    /// A kind of work's tiles due, as many of the nearest the camera as its budget takes (from how long a tile took it last: at least
    /// one), taken out of those due.
    private List<Tile> TakeNearest(HashSet<Tile> due, ref double perTile, bool inSight = false)
    {
        var most = Math.Clamp((int)(DueBudget / Math.Max(perTile, 0.05)), 1, 64);
        var centre = _centre;
        var taken = due.Where(t => !inSight || InSight(t)).OrderBy(t => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J))).Take(most).ToList();
        due.ExceptWith(taken);
        return taken;
    }

    /// How long a tile took to ready (milliseconds), kept as it goes: up at once to a batch that took longer, down only an eighth of the
    /// way to one that took less, so a run of light tiles (a little plain track) doesn't let the next batch take so many that the heavy
    /// ones among them (a yard's junctions, a bridge) stop the frame.
    private static void Took(ref double perTile, System.Diagnostics.Stopwatch clock, int tiles)
    {
        if (tiles <= 0)
            return;
        var took = clock.Elapsed.TotalMilliseconds / tiles;
        perTile = took > perTile ? took : perTile + (took - perTile) / 8.0;
    }

    /// Tiles due readied one at a time, nearest the camera first, till the frame's budget's spent (at least one), those readied taken out
    /// of those due: for work that's each tile alone (a tile's bridges, its crossings), so one heavy tile is never in a frame with many.
    private void ReadyNearest(HashSet<Tile> due, Action<Tile> ready)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var centre = _centre;
        foreach (var tile in due.Where(InSight).OrderBy(t => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J))).ToList())
        {
            if (clock.Elapsed.TotalMilliseconds >= DueBudget)
                break;
            due.Remove(tile);
            ready(tile);
        }
    }

    private double _meshPerTile = 5.0, _trackbedPerTile = 5.0;

    /// The tiles round some (so many tiles out from each).
    private static HashSet<Tile> Round(IEnumerable<Tile> tiles, int reach)
    {
        var round = new HashSet<Tile>();
        foreach (var tile in tiles)
            for (var dj = -reach; dj <= reach; dj++)
                for (var di = -reach; di <= reach; di++)
                    round.Add(new Tile(tile.I + di, tile.J + dj));
        return round;
    }

    /// A segment as a piece of track: its shape and its grade, and the stretches of it bridges carry.
    private Trackbed.Piece PieceOf(TrackSegment segment)
    {
        // (A drawbridge's: all of it over the ground, its model carrying it.)
        var moving = Track.MovingOf(segment)?.Model;
        var bridged = moving is { Turntable: false } ? [(0.0, 1.0)] : Terrain is { } terrain ? Track.BridgedOf(segment, terrain.Source.LoadedGroundAtRoute()) : null;
        return new(segment.Part, Track.ProfileOf(segment), Bridged: bridged, Cant: TrackCant.Along(segment), Tunnels: Track.TunnelsOf(segment), Look: segment.Look,
            Decked: moving is null ? Track.DeckedOf(segment, bridged) : null, RailsOnly: segment.Building != 0 && !segment.Bedded || segment.Paved != Paving.None,
            Paved: segment.Paved, Beyond: segment.Paved != Paving.None ? Track.BeyondOf(segment) : default, Near: Track.NearPaved(segment), Railless: moving is not null,
            Ends: moving is not null ? default : (Track.EndsAt(segment.From), Track.EndsAt(segment.To)), Jointed: segment.RailIs == RailKind.Jointed,
            Concrete: TrackMesh.Cast(segment.TiesAre, segment.Look));
    }

    /// Whether a run of track can be paved: none of it a junction's, a diamond's or a building's, or with a switch's own rails laid over it, or on
    /// a bridge or in a tunnel. (Worked out once for the run as the track is, not every frame it's asked.)
    public bool CanPave(List<TrackSegment> run)
    {
        var key = (run[0].Id, run.Count, Track.Version, Track.GradeVersion);
        if (_canPave is { } known && known.Key == key)
            return known.Can;
        var can = !run.Exists(s => Track.IsFixed(s) || Track.IsCrossed(s)) && Terrain is not null;
        if (can)
        {
            var clipped = JunctionTrack(GatherJunctions(Round(run.Select(s => s.Tile).Distinct(), 1))).Clipped;
            can = !run.Exists(s => clipped.TryGetValue(s.Id, out var piece) && (piece.Clips ?? []).Any(c => c.Rail != 0f && c.To - c.From > 1e-6) ||
                PieceOf(s) is var own && (own.Bridged is { Length: > 0 } || own.Tunnels is { Length: > 0 }));
        }

        _canPave = (key, can);
        return can;
    }

    private ((int, int, int, int) Key, bool Can)? _canPave;

    /// The bridges near a tile: those of the runs of the segments in it and the tiles round it, each once (BridgeMeshes builds those of
    /// them filed in it).
    private List<TrackBridge> BridgesNear(Tile tile, TerrainSource source)
    {
        Track.SegmentsNear(tile);
        return Track.BridgesRound(tile, source.LoadedGroundAtRoute());
    }

    /// The tiles whose roads have changed since the bridges were last looked at; the tiles they're to be looked at again in.
    private readonly HashSet<Tile> _bridgeRoadWatch, _bridgeLook = [];

    /// How many tiles at once have their ground read at its full detail only to find the gaps under their track.
    private const int GapTilesAtOnce = 4;

    /// The tiles whose roads' bridges over gaps are to be found again (their roads changed, or their ground's come in since), so many a
    /// frame; what each's were last found as (one number: none, nothing kept); and those whose roads' ground wasn't all in then, to be
    /// looked at again as it comes in.
    private const int RoadGapTilesAtOnce = 8;
    private readonly HashSet<Tile> _roadGapsDue = [], _roadGapsWaiting = [];
    private readonly Dictionary<Tile, int> _roadGapsFound = [];

    /// Once a frame: the bridges looked for again where the ground's come in or been shaped or the roads have changed since, the tiles
    /// where they've changed built again; and, editing, the gaps found saved.
    private void LookAtBridges(TerrainSource source)
    {
        var groundAt = source.LoadedGroundAtRoute();
        var state = HashCode.Combine(source.GroundVersion, source.FullVersion);
        var groundCame = Track.GroundState != state;
        if (groundCame)
        {
            Track.GroundState = state;
            _bridgeLook.UnionWith(Track.RecheckGaps(groundAt));
            source.FullAsked = [.. Track.GapTilesWaiting(GapTilesAtOnce).Select(t => new Tile(t.I - source.Origin.I, t.J - source.Origin.J))];
        }

        _bridgeLook.UnionWith(Round(_bridgeRoadWatch, 1));
        _roadGapsDue.UnionWith(Round(_bridgeRoadWatch, 1));
        _bridgeRoadWatch.Clear();
        RoadGaps(groundAt, groundCame);
        foreach (var tile in _bridgeLook)
            if (Track.TileSegments.ContainsKey(tile))
                Track.BridgesRound(tile, groundAt);
        _bridgeLook.Clear();
        TrackbedDue(Track.TakeBridgesChanged());
        if (Editing)
            Track.SaveGaps();
        OpenMouths(source);
    }

    /// The roads' bridges over gaps found again in the tiles due (RoadGapsTilesAtOnce a frame; those waiting on their ground too where it's
    /// come in since, groundCame), and the tiles where they've changed built again, and their ground shaped again.
    private void RoadGaps(Func<double, double, double> groundAt, bool groundCame)
    {
        if (groundCame)
            _roadGapsDue.UnionWith(_roadGapsWaiting);
        foreach (var tile in _roadGapsDue.Take(RoadGapTilesAtOnce).ToList())
        {
            _roadGapsDue.Remove(tile);
            if (!Roads.TileSegments.TryGetValue(tile, out var pieces))
            {
                if (_roadGapsFound.Remove(tile))
                    TrackbedDue([tile]);
                _roadGapsWaiting.Remove(tile);
                continue;
            }

            // (Its roads' ground not all in: looked at again as it comes in.)
            if (pieces.Any(p => Enumerable.Range(0, 5).Any(k => p.Part.At(k / 4.0) is var at && double.IsNaN(groundAt(at.X, at.Z)))))
                _roadGapsWaiting.Add(tile);
            else
                _roadGapsWaiting.Remove(tile);
            var found = new HashCode();
            foreach (var deck in RoadBridges.RoadDecksIn(tile, groundAt).Where(d => d.Object is null))
            {
                found.Add(deck.Points.Count);
                found.Add(deck.Points[0]);
                found.Add(deck.Points[^1]);
            }

            var now = found.ToHashCode();
            if (_roadGapsFound.TryGetValue(tile, out var was) ? was != now : now != new HashCode().ToHashCode())
                TrackbedDue([tile]);
            _roadGapsFound[tile] = now;
        }
    }

    /// What the tunnels' mouths were last worked out from (OpenMouths).
    private (int, int, int, int, int) _mouthsOf = (-1, -1, -1, -1, -1);

    /// The tunnels' mouths round the route held given to the terrain (TerrainSource.SetMouths: its coarser patches keep them open), once
    /// anything they're worked out from has changed: the track, its grades, its objects, the tunnels found, the tiles held.
    private void OpenMouths(TerrainSource source)
    {
        var now = (Track.Version, Track.GradeVersion, Track.ObjectsVersion, Track.TunnelsVersion, source.TilesHeld.Count);
        if (now == _mouthsOf)
            return;
        _mouthsOf = now;
        var tunnels = new Dictionary<int, TrackTunnel>();
        foreach (var local in source.TilesHeld.Keys)
        {
            var tile = source.Route(local);
            if (Track.TileSegments.ContainsKey(tile))
                foreach (var tunnel in Track.TunnelsNear(tile))
                    tunnels.TryAdd(tunnel.Object.Id, tunnel);
        }

        var mouths = new List<TerrainSource.Mouth>();
        var insides = new List<TerrainSource.Inside>();
        var walls = new List<TerrainSource.Wall>();
        foreach (var tunnel in tunnels.Values)
        {
            var steps = Math.Max(1, (int)Math.Ceiling((tunnel.Along.To - tunnel.Along.From) / InsideStep));
            var points = new (double X, double Z)[steps + 1];
            var levels = new float[steps + 1];
            for (var k = 0; k <= steps; k++)
            {
                var (at, way, height) = tunnel.Along.Point(Track, tunnel.Along.From + (tunnel.Along.To - tunnel.Along.From) * k / steps);
                var left = JunctionGeometry.LeftOf(way);
                points[k] = source.FromRoute((at.X + left.X * tunnel.Middle, at.Z + left.Z * tunnel.Middle));
                levels[k] = (float)height;
            }

            insides.Add(new TerrainSource.Inside(points, levels, tunnel.BoreHalf, tunnel.Crown));
            foreach (var (s, outward) in (ReadOnlySpan<(double, double)>)[(tunnel.Along.From, -1.0), (tunnel.Along.To, 1.0)])
            {
                var (at, way, height) = tunnel.Along.Point(Track, s);
                var left = JunctionGeometry.LeftOf(way);
                var (x, z) = source.FromRoute((at.X + left.X * tunnel.Middle, at.Z + left.Z * tunnel.Middle));
                // (Its headwall's line, turned, as the way out and to its left take it: so far along for each metre across.)
                var skew = outward > 0.0 ? tunnel.SkewTo : tunnel.SkewFrom;
                var (lineX, lineZ) = (left.X + way.X * skew, left.Z + way.Z * skew);
                var (outX, outZ) = (way.X * outward, way.Z * outward);
                var lineAcross = -lineX * outZ + lineZ * outX;
                mouths.Add(new TerrainSource.Mouth(x, z, outX, outZ, tunnel.BoreHalf, (float)height,
                    Math.Abs(lineAcross) > 1e-9 ? (lineX * outX + lineZ * outZ) / lineAcross : 0.0));
                if (tunnel.Box)
                    foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
                        walls.Add(WallOf(Track, tunnel, s, outward, side, source.FromRoute));
            }
        }

        source.SetMouths([.. mouths]);
        source.SetInsides([.. insides]);
        source.SetWalls([.. walls]);
    }

    /// A box tunnel's wing wall out from a portal (at s along it, outward the way out of it) on a side of it (1, its left), given to the
    /// terrain: as BridgeMeshes lays it, a point every metre out to its end, past the track's end straight on; slid along the track as its
    /// portal's turned (TrackTunnel.PortalAt, so far across as its inner face is).
    public static TerrainSource.Wall WallOf(TrackNetwork track, TrackTunnel tunnel, double s, double outward, double side,
        Func<(double X, double Z), (double X, double Z)> toSamples)
    {
        var along = tunnel.Along;
        var length = along.Run.Max(r => Math.Max(r.S0, r.S1));
        var reach = Trackbed.WingAlong * tunnel.Head;
        var steps = Math.Max(1, (int)Math.Ceiling(reach));
        var (points, across, outs, tops) = (new (double X, double Z)[steps + 1], new (double X, double Z)[steps + 1], new float[steps + 1], new float[steps + 1]);
        for (var k = 0; k <= steps; k++)
        {
            var past = reach * k / steps;
            var wing = Trackbed.WingAt(past, tunnel.BoreHalf, tunnel.Head)!.Value;
            var station = s + tunnel.PortalAt(outward > 0.0, tunnel.Middle + side * wing.Out) - (outward > 0.0 ? along.To : along.From) + outward * past;
            var (at, way, height) = along.Point(track, Math.Clamp(station, 0.0, length));
            var left = JunctionGeometry.LeftOf(way);
            var beyond = station < 0.0 ? station : station > length ? station - length : 0.0;
            points[k] = toSamples((at.X + left.X * tunnel.Middle + way.X * beyond, at.Z + left.Z * tunnel.Middle + way.Z * beyond));
            across[k] = (left.X * side, left.Z * side);
            (outs[k], tops[k]) = ((float)wing.Out, (float)(height + wing.Top));
        }

        return new TerrainSource.Wall(points, across, outs, tops);
    }

    /// How far apart along a tunnel the points of its inside given to the terrain are (metres).
    private const double InsideStep = 4.0;

    /// What the turnouts and diamonds over a segment lay in place of its own track, gathered from each before its piece is made
    /// (Trackbed.Piece: its stretches clipped, its ballast let down, the straights and levels it keeps to), over its own piece.
    private sealed class Covered(Trackbed.Piece piece)
    {
        public readonly List<Trackbed.Clip> Clips = [];
        public readonly List<(double From, double To)> Ballast = [];
        public readonly List<Trackbed.TurnoutFollow> Follows = [];
        public readonly List<Trackbed.Level> Levels = [];

        public Trackbed.Piece Over() => piece with
        {
            Clips = Clips.Count > 0 ? [.. Clips] : null, Ballast = Ballast.Count > 0 ? [.. Ballast] : null, Follows = Follows.Count > 0 ? [.. Follows] : null,
            Levels = Levels.Count > 0 ? [.. Levels] : null,
        };
    }

    /// A segment of a route as it runs on from a turnout's points or along a diamond group's track: its id, whether it's turned to run
    /// on (its part reversed), and its piece so turned.
    private readonly record struct Lying(int Segment, bool Turned, Trackbed.Piece Piece);

    /// A turnout end as gathered: where its points are, each route as it runs from them, its hand; and the track before them, as it runs
    /// from them, where its last tie can be left out for the turnout's own (null where not: too short, paved, or a moving bridge's).
    private sealed record GatheredEnd((double X, double Z) Points, List<Lying> Normal, List<Lying> Reverse, Hand Hand, Lying? Before);

    /// A diamond group as gathered: its diamonds, and its tracks, each its segments laid end to end (each lying as it runs on, where
    /// along the track it starts, and its part as the network has it, to find a place on it).
    private sealed record GatheredDiamonds(List<TrackJunction> Diamonds, List<List<(Lying Lying, double Start, TrackPart Part)>> Tracks);

    /// What the junctions' own track is worked out from (JunctionTrack), read from the network on the main thread (GatherJunctions):
    /// each turnout's junction and ends, the diamond groups, and every segment's own piece they reach, by its id.
    private sealed record JunctionsGathered(List<(TrackJunction Junction, List<GatheredEnd> Ends)> Turnouts, List<GatheredDiamonds> Diamonds,
        Dictionary<int, Trackbed.Piece> Pieces);

    /// The junctions in the tiles given, as their own track's worked out from (JunctionTrack): each turnout's ends, each route turned to
    /// run away from its points, its grade with it; the diamond groups (diamonds whose tracks share track close by, built as one: one
    /// track over another, several side by side over one), each track as the segments along it within reach either way of where it's
    /// crossed, through plain joints, laid end to end; and the pieces of every segment they reach. Read from the network as it is now,
    /// on the main thread (working out a segment's grade can read in the tile past it, and its junctions with it).
    private JunctionsGathered GatherJunctions(HashSet<Tile> near)
    {
        var pieces = new Dictionary<int, Trackbed.Piece>();
        Trackbed.Piece Piece(TrackSegment segment) => pieces.TryGetValue(segment.Id, out var piece) ? piece : pieces[segment.Id] = PieceOf(segment);
        Lying Turned(TrackSegment segment, bool turned)
        {
            var piece = Piece(segment);
            return new Lying(segment.Id, turned, turned ? piece with
            {
                Part = segment.Part.Reversed(), Profile = piece.Profile with { S0 = piece.Profile.S1, S1 = piece.Profile.S0 },
                Cant = piece.Cant is { } cant ? [.. cant.Reverse().Select(p => (1.0 - p.T, -p.Inches))] : null,
            } : piece);
        }

        var junctions = near.SelectMany(tile => Track.TileJunctions.TryGetValue(tile, out var inTile) ? inTile.Values : Enumerable.Empty<TrackJunction>()).ToList();
        var turnouts = new List<(TrackJunction, List<GatheredEnd>)>();
        foreach (var junction in junctions)
        {
            var ends = Track.TurnoutEnds(junction);
            if (ends.Count == 0)
                continue;

            List<Lying> Route(TrackNode points, List<TrackSegment> segments)
            {
                var route = new List<Lying>();
                var at = points;
                foreach (var segment in segments)
                {
                    route.Add(Turned(segment, TrackNetwork.Squared(segment.Part.From, at) > TrackNetwork.Squared(segment.Part.To, at)));
                    at = TrackNetwork.Other(segment, at);
                }

                return route;
            }

            Lying? Before(TrackNode points, TrackSegment normal, TrackSegment reverse) =>
                points.Segments.Find(s => s != normal && s != reverse) is { Paved: Paving.None } before && before.Part.Length > TrackMesh.TieSpacing && Track.MovingOf(before) is null
                    ? Turned(before, TrackNetwork.Squared(before.Part.From, points) > TrackNetwork.Squared(before.Part.To, points)) : null;

            turnouts.Add((junction, [.. ends.Select(end => new GatheredEnd((end.Points.X, end.Points.Z), Route(end.Points, end.Normal), Route(end.Points, end.Reverse), end.Hand, Before(end.Points, end.Normal[0], end.Reverse[0])))]));
        }

        var diamonds = junctions.Where(j => j.Kind == JunctionKind.Diamond && j.Crossing.Length == 2 && j.Crossing.All(Track.Segments.ContainsKey)).ToList();
        return new JunctionsGathered(turnouts, GatherDiamonds(diamonds, Turned), pieces);
    }

    /// The diamond groups of some diamonds (GatherJunctions).
    private List<GatheredDiamonds> GatherDiamonds(List<TrackJunction> diamonds, Func<TrackSegment, bool, Lying> turned)
    {
        if (diamonds.Count == 0)
            return [];

        // (Each crossing track as the segments along it within reach either way of where it's crossed, through plain joints.)
        List<TrackSegment> Along(TrackSegment segment, (double X, double Z) at)
        {
            var chain = new List<TrackSegment> { segment };
            var share = segment.Part.ShareOf(at);
            foreach (var (start, reach) in (ReadOnlySpan<(TrackNode, double)>)[(segment.From, share * segment.Part.Length), (segment.To, (1.0 - share) * segment.Part.Length)])
            {
                var (node, from, far) = (start, segment, reach);
                while (far < DiamondReach && node.Segments.Count == 2)
                {
                    var next = node.Segments[0] == from ? node.Segments[1] : node.Segments[0];
                    if (chain.Contains(next))
                        break;
                    if (start == segment.From)
                        chain.Insert(0, next);
                    else
                        chain.Add(next);
                    (node, from, far) = (TrackNetwork.Other(next, node), next, far + next.Part.Length);
                }
            }

            return chain;
        }

        var chains = diamonds.Select(d => (A: Along(Track.Segments[d.Crossing[0]], d.At), B: Along(Track.Segments[d.Crossing[1]], d.At))).ToList();

        // (Diamonds whose tracks share a segment, close by, in one group.)
        var root = Enumerable.Range(0, diamonds.Count).ToArray();
        int Root(int i) => root[i] == i ? i : root[i] = Root(root[i]);
        for (var i = 0; i < diamonds.Count; i++)
            for (var k = i + 1; k < diamonds.Count; k++)
            {
                var (p, q) = (diamonds[i].At, diamonds[k].At);
                if ((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z) < DiamondReach * DiamondReach &&
                    chains[i].A.Concat(chains[i].B).Intersect(chains[k].A.Concat(chains[k].B)).Any())
                    root[Root(i)] = Root(k);
            }

        var groups = new List<GatheredDiamonds>();
        foreach (var group in Enumerable.Range(0, diamonds.Count).GroupBy(Root).Select(g => g.ToList()))
        {
            // (Its tracks: the crossing tracks sharing segments merged, each laid out end to end, each segment turned to run on.)
            var sets = new List<HashSet<TrackSegment>>();
            foreach (var chain in group.SelectMany(i => (List<TrackSegment>[])[chains[i].A, chains[i].B]))
            {
                var joined = sets.Where(s => s.Overlaps(chain)).ToList();
                var set = new HashSet<TrackSegment>(chain);
                foreach (var other in joined)
                {
                    set.UnionWith(other);
                    sets.Remove(other);
                }

                sets.Add(set);
            }

            var tracks = new List<List<(Lying, double, TrackPart)>>();
            foreach (var set in sets)
            {
                // (From the segment at one end (a node it shares with no other in the set), on from node to node.)
                bool Shared(TrackNode node, TrackSegment segment) => node.Segments.Exists(s => s != segment && set.Contains(s));
                var first = set.FirstOrDefault(s => !Shared(s.From, s) || !Shared(s.To, s)) ?? set.First();
                var at = Shared(first.From, first) ? first.To : first.From;
                var route = new List<TrackSegment>();
                var track = new List<(Lying, double, TrackPart)>();
                var (segment, start) = (first, 0.0);
                while (segment is not null && route.Count < set.Count)
                {
                    route.Add(segment);
                    track.Add((turned(segment, segment.From != at), start, segment.Part));
                    start += segment.Part.Length;
                    at = TrackNetwork.Other(segment, at);
                    var current = segment;
                    segment = at.Segments.FirstOrDefault(s => s != current && set.Contains(s) && !route.Contains(s));
                }

                tracks.Add(track);
            }

            groups.Add(new GatheredDiamonds([.. group.Select(i => diamonds[i])], tracks));
        }

        return groups;
    }

    /// The junctions' own track, worked out from what was gathered (GatherJunctions; anywhere, touching nothing else): the turnouts (a
    /// turnout, a wye, each end of a crossover) and the diamond groups, each as the tile it's built in and what to build; and, for the
    /// segments their own track lies over, the pieces with it clipped (from each that covers it: its stretch, its inner rail, its ballast
    /// let down, a turnout's reverse route at its straight's height, a diamond's level). A junction's track reaches far less than a tile,
    /// so what's worked out for a tile is whole when the junctions a tile out round it are gathered; for a junction itself, when those a
    /// tile out round it are.
    private static (List<(Tile Tile, TurnoutPlan Plan, SwitchPlan Switch)> Turnouts, List<(Tile Tile, DiamondPlan Plan)> Diamonds, Dictionary<int, Trackbed.Piece> Clipped)
        JunctionTrack(JunctionsGathered gathered)
    {
        var turnouts = new List<(Tile, TurnoutPlan, SwitchPlan)>();
        var before = new List<Lying?>();
        var covered = new Dictionary<int, Covered>();
        Covered Cover(int segment) => covered.TryGetValue(segment, out var c) ? c : covered[segment] = new Covered(gathered.Pieces[segment]);

        foreach (var (junction, routes) in gathered.Turnouts)
        {
            // (A crossover's ends laid together where its tracks are close enough that each's ties and bed would reach the other's: each
            // to its middle, how far apart its tracks are given.)
            var (beside, half) = (0.0, 0.0);
            var halves = (First: 0.0, Second: 0.0);
            if (junction.Kind == JunctionKind.Crossover && routes.Count == 2)
            {
                var (a, b) = (routes[0].Points, routes[1].Points);
                var part = routes[0].Normal[0].Piece.Part;
                var d = part.DirectionAt(0.0);
                var (along, across) = ((b.X - a.X) * d.X + (b.Z - a.Z) * d.Z, Math.Abs((b.X - a.X) * -d.Z + (b.Z - a.Z) * d.X));

                // (On curves: round them, and out from their centre.)
                if (part.Curve)
                {
                    var c = part.Centre;
                    var (ra, rb) = (Math.Sqrt((a.X - c.X) * (a.X - c.X) + (a.Z - c.Z) * (a.Z - c.Z)), Math.Sqrt((b.X - c.X) * (b.X - c.X) + (b.Z - c.Z) * (b.Z - c.Z)));
                    var turn = Math.Abs(Math.IEEERemainder(Math.Atan2(b.Z - c.Z, b.X - c.X) - Math.Atan2(a.Z - c.Z, a.X - c.X), Math.Tau));
                    (along, across) = (turn * ra, Math.Abs(rb - ra));
                    if (across <= 4.0 * TrackMesh.Shoulder)
                        halves = (turn * ra * 0.5, turn * rb * 0.5);
                }

                if (across <= 4.0 * TrackMesh.Shoulder)
                    (beside, half) = (across, along * 0.5);
                if (halves.First == 0.0)
                    halves = (half, half);
            }

            // (First each end's reverse route's following of its straight's height, on the segments as they lie (a crossover's track
            // gets one from each end); then each end built, its reverse route following every one there.)
            var built = new List<(TurnoutPlan Plain, TurnoutZone Zone)>();
            var end = 0;
            foreach (var (points, normalRoute, reverseRoute, endHand, _) in routes)
            {
                // (Each end's own way to the middle: on curves the outer's is the longer.)
                half = end++ == 0 ? halves.First : halves.Second;
                var way = normalRoute[0].Piece.Part.DirectionAt(0.0);
                (SegmentProfile, double)[] straight = [.. normalRoute.Select(r => (r.Piece.Profile, r.Piece.Part.Length))];
                var plain = new TurnoutPlan(junction.Number, endHand == Hand.Right ? 1 : -1, junction.Stand, junction.Controlled,
                    [.. normalRoute.Select(r => r.Piece)], [.. reverseRoute.Select(r => r.Piece)], beside, half) { High = junction.HighStand };
                var zone = TurnoutMesh.Zone(plain);
                var legLength = reverseRoute.Sum(r => r.Piece.Part.Length);
                var own = Math.Max(zone.BallastReverse + 1.0, Math.Min(zone.BallastReverse + 20.0, legLength));
                built.Add((plain, zone));
                var reach = 0.0;
                foreach (var (segment, turned, piece) in reverseRoute)
                {
                    Cover(segment).Follows.Add(new Trackbed.TurnoutFollow(points, way, straight, reach, piece.Part.Length,
                        turned, zone.BallastReverse, own));
                    reach += piece.Part.Length;
                }
            }

            // (A crossover's ends laid together: each told how far short of the middle the other takes its track's own ties and bed away
            // (its turnout's reach past the middle), so its long ties and wide bed take over exactly there, whatever the two tracks' shapes.)
            if (built.Count == 2 && built[0].Plain.Beside > 0.0)
            {
                double Past(int k, double reach) => Math.Max(0.0, Math.Max(reach, built[k].Plain.Half) - built[k].Plain.Half);
                built = [.. built.Select((b, k) => (b.Plain with { OtherTies = Past(1 - k, built[1 - k].Zone.Normal), OtherBed = Past(1 - k, built[1 - k].Zone.BallastNormal) },
                    b.Zone))];
            }

            for (var k = 0; k < routes.Count; k++)
            {
                var (_, normalRoute, reverseRoute, _, toe) = routes[k];
                var (plain, zone) = built[k];
                var hand = plain.Hand;
                half = plain.Half;

                // (Its reverse route's pieces as they run from its points, following every straight their segments do.)
                var reversePieces = reverseRoute.Select(r => r.Piece with
                {
                    Follows = [.. Cover(r.Segment).Follows.Select(f => r.Turned ? f with { Turned = !f.Turned } : f)],
                }).ToList();
                var plan = plain with { Reverse = reversePieces };
                turnouts.Add((junction.Tile, plan, new SwitchPlan(junction.Id, k, plan)));
                before.Add(toe);

                // (Over the turnout's stretch of each route: its plain ties and inner rail left out, and its ballast as far as the
                // turnout's bed reaches; a crossover end's ties and bed on to its middle.)
                void Clip(List<Lying> route, double reach, double ties, double bed, float inner)
                {
                    var start = 0.0;
                    foreach (var (segment, turned, piece) in route)
                    {
                        var length = piece.Part.Length;
                        double Share(double d) => Math.Clamp((d - start) / length, 0.0, 1.0);
                        (double, double) Lying(double from, double to) => turned ? (1.0 - to, 1.0 - from) : (from, to);
                        var cover = Cover(segment);
                        var (a, b, t, c) = (Share(0.0), Share(reach), Share(ties), Share(bed));
                        if (b > a)
                        {
                            var (from, to) = Lying(a, b);
                            cover.Clips.Add(new Trackbed.Clip(from, to, turned ? -inner : inner));
                        }

                        if (t > b)
                        {
                            var (from, to) = Lying(a, t);
                            cover.Clips.Add(new Trackbed.Clip(from, to));
                        }

                        if (c > a)
                            cover.Ballast.Add(Lying(a, c));
                        start += length;
                    }
                }

                var reverseHalf = half > 0.0 ? TurnoutMesh.ReverseAlong(plain, half) : 0.0;
                Clip(normalRoute, zone.Normal, half, Math.Max(zone.BallastNormal, half), hand);
                Clip(reverseRoute, zone.Reverse, reverseHalf, Math.Max(zone.BallastReverse, reverseHalf), -hand);
            }
        }

        // (Two turnouts facing each other on one straight, near enough that their own track would overlap on it: it shared between them.)
        var ends = new Dictionary<(long, long), int>();
        static (long, long) Key((double X, double Z) p) => ((long)Math.Round(p.X * 10.0), (long)Math.Round(p.Z * 10.0));
        static (double X, double Z) EndOf(List<Trackbed.Piece> route) => route[^1].Part.At(1.0);
        for (var k = 0; k < turnouts.Count; k++)
            if (turnouts[k].Item2 is { Normal.Count: > 0, Beside: 0.0 } plan)
                ends.TryAdd(Key(plan.Normal[0].Part.At(0.0)), k);
        for (var k = 0; k < turnouts.Count; k++)
        {
            var (tile, plan, change) = turnouts[k];
            if (plan is not { Normal.Count: > 0, Beside: 0.0, Facing: null } || !ends.TryGetValue(Key(EndOf(plan.Normal)), out var j) || j <= k)
                continue;
            var (otherTile, other, otherChange) = turnouts[j];
            if (other.Facing is not null || Key(EndOf(other.Normal)) != Key(plan.Normal[0].Part.At(0.0)))
                continue;
            if (TurnoutMesh.Facing(plan, other, plan.Normal.Sum(p => p.Part.Length)) is var (mine, theirs))
            {
                turnouts[k] = (tile, plan with { Facing = mine }, change);
                turnouts[j] = (otherTile, other with { Facing = theirs }, otherChange);
            }
        }

        var diamonds = Diamonds(gathered.Diamonds, Cover);

        // (A low stand's lever comes down on the tie before the points: that one the turnout's too, laid long, the plain track's there left
        // out; but where another junction's own track is over it.)
        for (var k = 0; k < turnouts.Count; k++)
        {
            var (tile, plan, change) = turnouts[k];
            if (plan.Throws != StandKind.Low || before[k] is not var (segment, turned, piece))
                continue;
            var share = TrackMesh.TieSpacing / piece.Part.Length;
            var (from, to) = turned ? (1.0 - share, 1.0) : (0.0, share);
            var cover = Cover(segment);
            if (cover.Clips.Exists(c => c.To > from && c.From < to))
                continue;
            cover.Clips.Add(new Trackbed.Clip(from, to));
            turnouts[k] = (tile, plan with { TieBefore = true }, change);
        }

        var clipped = covered.ToDictionary(c => c.Key, c => c.Value.Over());
        return (turnouts, diamonds, clipped);
    }

    /// How far along each of its tracks either side of where it crosses a diamond's own track can reach (its rails and timbers, and its
    /// level easing back to the tracks' own grades).
    private const double DiamondReach = DiamondMesh.LevelEase + 30.0;

    /// Each diamond group built as one (JunctionTrack): its tracks each kept to the group's level (its tracks' mean height where they
    /// cross), and what it lays over each segment marked on it.
    private static List<(Tile Tile, DiamondPlan Plan)> Diamonds(List<GatheredDiamonds> groups, Func<int, Covered> cover)
    {
        var plans = new List<(Tile, DiamondPlan)>();
        foreach (var (diamonds, tracks) in groups)
        {
            // (Where each crosses: which tracks, and how far along each.)
            int TrackOf(int id) => tracks.FindIndex(t => t.Exists(r => r.Lying.Segment == id));
            double AlongTrack(int track, int id, (double X, double Z) at)
            {
                var (lying, start, part) = tracks[track].First(r => r.Lying.Segment == id);
                var share = part.ShareOf(at);
                return start + (lying.Turned ? 1.0 - share : share) * part.Length;
            }

            var located = diamonds.Select(d => (A: TrackOf(d.Crossing[0]), B: TrackOf(d.Crossing[1]), d))
                .Where(c => c.A >= 0 && c.B >= 0 && c.A != c.B)
                .Select(c => (c.A, c.B, SA: AlongTrack(c.A, c.d.Crossing[0], c.d.At), SB: AlongTrack(c.B, c.d.Crossing[1], c.d.At))).ToList();
            if (located.Count == 0)
                continue;

            // (The level: the tracks' mean height where they cross, as each is graded.)
            var own = tracks.Select(t => t.Select(r => r.Lying.Piece).ToList()).ToList();
            double HeightOn(int track, double s)
            {
                var along = tracks[track];
                for (var k = 0; k < along.Count; k++)
                {
                    var piece = own[track][k];
                    if (s <= along[k].Start + piece.Part.Length || k == along.Count - 1)
                        return piece.HeightAt(Math.Clamp((s - along[k].Start) / Math.Max(piece.Part.Length, 1e-9), 0.0, 1.0));
                }

                return 0.0;
            }

            var level = located.Average(c => (HeightOn(c.A, c.SA) + HeightOn(c.B, c.SB)) * 0.5);
            var layout = DiamondMesh.Layout(new DiamondPlan(own, located));

            // (Each track kept to it, and what the group lays marked on each segment, as it lies.)
            var lying = new List<List<Trackbed.Piece>>();
            for (var t = 0; t < tracks.Count; t++)
            {
                var pieces = new List<Trackbed.Piece>();
                foreach (var ((segment, turned, _), start, _) in tracks[t])
                {
                    var piece = own[t][pieces.Count];
                    var length = piece.Part.Length;
                    var covering = cover(segment);
                    (double, double) Share(double from, double to)
                    {
                        var (a, b) = (Math.Clamp((from - start) / length, 0.0, 1.0), Math.Clamp((to - start) / length, 0.0, 1.0));
                        return turned ? (1.0 - b, 1.0 - a) : (a, b);
                    }

                    var levels = layout.Level.Where(l => l.Track == t && l.To > start - DiamondMesh.LevelEase && l.From < start + length + DiamondMesh.LevelEase)
                        .Select(l => new Trackbed.Level(l.From - start, l.To - start, level, DiamondMesh.LevelEase)).ToList();
                    pieces.Add(piece with { Levels = levels.Count > 0 ? [.. levels] : null });
                    foreach (var l in levels)
                        covering.Levels.Add(turned ? l with { From = length - l.To, To = length - l.From } : l);
                    foreach (var (_, from, to) in layout.Rails.Where(r => r.Track == t))
                        if (Share(from, to) is var (a, b) && b > a)
                            covering.Clips.AddRange([new Trackbed.Clip(a, b, 1f), new Trackbed.Clip(a, b, -1f)]);
                    foreach (var (_, from, to) in layout.Ties.Where(r => r.Track == t))
                        if (Share(from, to) is var (a, b) && b > a)
                            covering.Clips.Add(new Trackbed.Clip(a, b));
                }

                lying.Add(pieces);
            }

            plans.Add((diamonds[0].Tile, new DiamondPlan(lying, located)));
        }

        return plans;
    }

    /// A batch of tiles' track built: each tile's, and its junctions' turnout ends (by the tile each's in), with the tiles round those
    /// built whose turnouts' points and stands are replaced by them.
    private sealed record BuiltBatch(List<(Tile Tile, BuiltTrack Built)> Tiles, List<(Tile Tile, SwitchPlan Switch)> Switches, HashSet<Tile> Redone);

    /// Once a frame: a batch built taken in (its tiles' track, and the turnouts' moving parts round them); tiles of track read and not
    /// built yet marked, those let go dropped; and, with none being built, the tiles due started: what their track and its junctions are
    /// built from read from the network now (GatherJunctions, each segment's piece), the junctions' own track worked out and the tiles
    /// built in the background.
    private void UpdateTrackMeshes(TerrainSource source)
    {
        if (Renderer is not { } renderer)
            return;
        if (_meshWork is { IsCompleted: true } work)
        {
            using var timed = MainSteps.TrackMeshesTakingIn.Begin();
            _meshWork = null;
            if (work.IsCompletedSuccessfully)
            {
                var (tiles, switches, redone) = work.Result;
                // (Not for a tile let go while it was built: nothing would ever take it away.)
                foreach (var (tile, built) in tiles)
                    if (_meshLooked.Contains(tile))
                        renderer.Track.Set(tile, built);
                // (The turnouts' points and stands round the tiles built replaced; those of junctions taken away let go.)
                foreach (var key in _switchPlans.Keys.Where(k => !Track.Junctions.TryGetValue(k.Junction, out var j) || redone.Contains(j.Tile)).ToList())
                    _switchPlans.Remove(key);
                foreach (var (tile, plan) in switches)
                    if (redone.Contains(tile))
                        _switchPlans[(plan.Junction, plan.End)] = plan;
                renderer.Switches.Set(_switchPlans.Values, SetOf);
            }
            else
                RailWerkz.Core.Logging.Log.Warn($"Track meshes: {work.Exception?.GetBaseException()}");
        }

        using (MainSteps.ObjectsTakingIn.Begin())
        {
            renderer.Objects.TakeIn();
            renderer.Signage.TakeIn();
            renderer.Parts.TakeIn();
            renderer.Buildings.TakeIn();
            renderer.MovingBridges.TakeIn();
            renderer.Derails.TakeIn();
            renderer.WorkSigns.TakeIn();
            renderer.Signals.TakeIn();
            renderer.Crossings.TakeIn();
            renderer.Switches.TakeIn();
        }

        // (The lights, poles, signs and buildings drawn as the network has them, whenever its objects have changed; the signals and
        // bridges' kit whenever its track, its grading or its objects have: each tile only where what's in it has. Each tile's read now,
        // and built in the background.)
        using (MainSteps.Objects.Begin())
        {
            if (_objectsShown != Track.ObjectsVersion)
            {
                _objectsShown = Track.ObjectsVersion;
                var only = Round(_objectWatch, 1);
                _objectWatch.Clear();
                var objects = only.SelectMany(t => Track.TileObjects.TryGetValue(t, out var filed) ? filed.Values : Enumerable.Empty<RouteObject>()).ToList();
                renderer.Objects.Set(objects, Track.Spans(only), only);
                renderer.Signage.Set(objects, only);
                renderer.Buildings.Set(objects, only);
                renderer.MovingBridges.Set(objects, only);
                SetPits(objects, only);
            }

            if (_signalsShown != HashCode.Combine(Track.Version, Track.GradeVersion, Track.ObjectsVersion))
            {
                // (Those standing in the tiles round the changes set again: from the signals and bridges filed a tile further out, a
                // mast standing just over its joint's tile's edge.)
                _signalsShown = HashCode.Combine(Track.Version, Track.GradeVersion, Track.ObjectsVersion);
                var only = Round(_signalWatch, 1);
                var filed = Round(_signalWatch, 2);
                _signalWatch.Clear();
                renderer.Signals.Set(Track.SignalPlacements(filed, ShowOf), Track.BridgePlacements(filed), Track.HousePlacements(filed), only);
                renderer.Derails.Set(Track.DerailPlacements(only), only);
                renderer.WorkSigns.Set(Track.WorkSignPlacements(only), only);
            }

            // (What the signals show looked at again whenever it might have changed: each tile where a signal filed in it shows other than
            // it did set again, as above.)
            if (ShowsVersion?.Invoke() is { } shows && shows != _showsLooked && ShowOf is { } showOf)
            {
                _showsLooked = shows;
                var changed = new HashSet<Tile>();
                foreach (var (tile, filed) in Track.TileSignals)
                    foreach (var signal in filed.Values)
                    {
                        var now = showOf(signal);
                        if (!_signalShows.TryGetValue(signal.Id, out var was) || was != now)
                        {
                            _signalShows[signal.Id] = now;
                            changed.Add(tile);
                        }
                    }

                if (changed.Count > 0)
                {
                    var twoOut = Round(changed, 2);
                    renderer.Signals.Set(Track.SignalPlacements(twoOut, ShowOf), Track.BridgePlacements(twoOut), Track.HousePlacements(twoOut), Round(changed, 1));
                }
            }
        }

        // (Tiles of track read built, and those let go let go: each touches its tile, Track.Changed.)
        var segments = Track.TileSegments;
        foreach (var tile in _meshTileWatch)
            if (segments.ContainsKey(tile))
            {
                if (_meshLooked.Add(tile))
                    _meshDue.Add(tile);
            }
            else if (_meshLooked.Remove(tile))
            {
                renderer.Track.Remove(tile);
                renderer.Bridges.Remove(tile);
            }

        _meshTileWatch.Clear();

        // (Those whose bridges alone are due: but those due whole, built with them below.)
        if (_bridgeMeshDue.Count > 0)
        {
            _bridgeMeshDue.ExceptWith(_meshDue);
            using (MainSteps.Bridges.Begin())
                ReadyNearest(_bridgeMeshDue, tile =>
                    renderer.Bridges.Set(tile, BridgesNear(tile, source), Track, source.GroundAtRoute(), RoadBridges.RoadDecksIn(tile, source.LoadedGroundAtRoute())));
        }

        if (_meshWork is not null || _meshDue.Count == 0)
            return;
        // (The junctions two tiles round those due gathered: whole for the segments a tile round them, and for the junctions a tile round
        // them, whose points and stands are replaced.)
        // (The nearest within the budget, this batch; the rest in the batches after.)
        var meshClock = System.Diagnostics.Stopwatch.StartNew();
        var due = TakeNearest(_meshDue, ref _meshPerTile, inSight: true);
        if (due.Count == 0)
            return;
        JunctionsGathered gathered;
        HashSet<Tile> redoing;
        using (MainSteps.Junctions.Begin())
            (gathered, redoing) = (GatherJunctions(Round(due, 2)), Round(due, 1));
        // (Each tile's bridges built again with its track, from those of the runs of its segments and the tiles round it: due with the
        // bridges alone, readied a tile at a time from next frame, not all of this batch's in this one.)
        _bridgeMeshDue.UnionWith(due);
        using var copying = MainSteps.TrackMeshesGettingReady.Begin();
        var batch = due.Select(tile => (Tile: tile,
            Pieces: segments.TryGetValue(tile, out var set) ? set.Select(s => (s.Id, Piece: gathered.Pieces.TryGetValue(s.Id, out var p) ? p : PieceOf(s))).ToList() : [])).ToList();
        Took(ref _meshPerTile, meshClock, due.Count);
        _meshWork = Task.Run(() =>
        {
            using var working = Workers.Pool("Track meshes").Begin();
            var (turnouts, diamonds, clipped) = JunctionTrack(gathered);
            var ballast = 0.5f;
            var tiles = batch.AsParallel().WithDegreeOfParallelism(Math.Max(1, Environment.ProcessorCount / 2)).Select(t => (t.Tile, TrackMesh.Build(t.Tile, [.. t.Pieces.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : s.Piece)],
                [.. turnouts.Where(x => x.Tile == t.Tile).Select(x => x.Plan)], [.. diamonds.Where(d => d.Tile == t.Tile).Select(d => d.Plan)], ballast))).ToList();
            return new BuiltBatch(tiles, [.. turnouts.Select(x => (x.Tile, x.Switch))], redoing);
        });
    }
}
