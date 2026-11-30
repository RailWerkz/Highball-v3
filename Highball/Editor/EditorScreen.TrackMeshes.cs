using Brutal.ImGuiApi;
using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The track drawn in 3D (World.TrackMesh), kept in step with it: a tile's built again whenever its track changes (and for every tile
/// of track read), in the background, one batch after another, and let go with its track. And the Wireframe window (View): which of
/// what's drawn shows its triangles' edges.
public sealed partial class EditorScreen
{
    /// The route tiles whose track is to be built again; those read already looked at; the batch being built.
    private readonly HashSet<Tile> _meshDue = [];
    private readonly HashSet<Tile> _meshLooked = [];
    private Task<List<(Tile Tile, BuiltTrack Built)>>? _meshWork;

    /// Which side of a turnout its stand's put on as it's laid: opposite the way its reverse route goes, or the same side; and whether
    /// it's laid controlled (a power machine) or manual (a hand throw).
    private bool _standOpposite = true, _layControlled;

    /// The ballast all track's laid on, for now.
    private const string DefaultBallast = "GravelStones";

    /// The network's version the renderer's lights and poles were last set from.
    private int _objectsShown = -1;

    /// The ground's version when the bridges waiting for it were last looked at again.
    private int _bridgesGround = -1;

    /// The Wireframe window, and what it shows in wireframe.
    private bool _showWireframe, _wireTerrain, _wireTrack;

    /// A segment as a piece of track: its shape and its grade, and the stretches of it bridges carry.
    private Trackbed.Piece PieceOf(TrackSegment segment) =>
        new(segment.Part, _network.ProfileOf(segment), Bridged: _terrain is { } terrain ? _network.BridgedOf(segment, LoadedGroundAt(terrain.Source)) : null);

    /// The bridges near a tile: those of the runs of the segments in it and the tiles round it, each once (BridgeMeshes builds those of
    /// them filed in it).
    private List<TrackBridge> BridgesNear(Tile tile, TerrainSource source)
    {
        var groundAt = LoadedGroundAt(source);
        var found = new List<TrackBridge>();
        var seen = new HashSet<(TrackSegment, double)>();
        foreach (var segment in _network.SegmentsNear(tile))
            foreach (var bridge in _network.BridgesOf(segment, groundAt))
                if (seen.Add(bridge.Key))
                    found.Add(bridge);
        return found;
    }

    /// The ground under the trackbed at a place in the route's metres where it's in; nothing (NaN) where it isn't yet (so what's worked
    /// out from it waits for it rather than taking a guess).
    private static Func<double, double, double> LoadedGroundAt(TerrainSource source) => (x, z) =>
    {
        var (wx, wz) = FromRoute(source, (x, z));
        return source.HasGround(wx, wz) ? source.GroundAt(wx, wz) : double.NaN;
    };

    /// The ground under the trackbed at a place in the route's metres.
    private static Func<double, double, double> GroundAtRoute(TerrainSource source) => (x, z) =>
    {
        var (wx, wz) = FromRoute(source, (x, z));
        return source.GroundAt(wx, wz);
    };

    /// What the turnouts and diamonds over a segment lay in place of its own track, gathered from each before its piece is made
    /// (Trackbed.Piece: its stretches clipped, its ballast let down, the straights and levels it keeps to).
    private sealed class Covered(TrackSegment segment)
    {
        public readonly TrackSegment Segment = segment;
        public readonly List<Trackbed.Clip> Clips = [];
        public readonly List<(double From, double To)> Ballast = [];
        public readonly List<Trackbed.TurnoutFollow> Follows = [];
        public readonly List<Trackbed.Level> Levels = [];

        public Trackbed.Piece Over(Trackbed.Piece piece) => piece with
        {
            Clips = Clips.Count > 0 ? [.. Clips] : null, Ballast = Ballast.Count > 0 ? [.. Ballast] : null, Follows = Follows.Count > 0 ? [.. Follows] : null,
            Levels = Levels.Count > 0 ? [.. Levels] : null,
        };
    }

    /// The junctions' own track: the turnouts (a turnout, a wye, each end of a crossover) and the diamond groups, each as the tile it's
    /// built in and what to build; and, for the segments their own track lies over, the pieces with it clipped (from each that covers
    /// it: its stretch, its inner rail, its ballast let down, a turnout's reverse route at its straight's height, a diamond's level).
    private (List<(Tile Tile, TurnoutPlan Plan)> Turnouts, List<(Tile Tile, DiamondPlan Plan)> Diamonds, Dictionary<int, Trackbed.Piece> Clipped) JunctionTrack()
    {
        var turnouts = new List<(Tile, TurnoutPlan)>();
        var covered = new Dictionary<int, Covered>();
        Covered Cover(TrackSegment segment) => covered.TryGetValue(segment.Id, out var c) ? c : covered[segment.Id] = new Covered(segment);

        foreach (var junction in _network.Junctions.Values)
        {
            var ends = _network.TurnoutEnds(junction);
            if (ends.Count == 0)
                continue;

            // (Each segment turned to run away from the points, its grade with it.)
            List<(TrackSegment Segment, bool Turned, Trackbed.Piece Piece)> Route(TrackNode points, List<TrackSegment> segments)
            {
                var route = new List<(TrackSegment, bool, Trackbed.Piece)>();
                var at = points;
                foreach (var segment in segments)
                {
                    var piece = PieceOf(segment);
                    var nearFrom = Squared(segment.Part.From, at) <= Squared(segment.Part.To, at);
                    route.Add((segment, !nearFrom, nearFrom ? piece : piece with
                    {
                        Part = segment.Part.Reversed(), Profile = piece.Profile with { S0 = piece.Profile.S1, S1 = piece.Profile.S0 },
                    }));
                    at = TrackNetwork.Other(segment, at);
                }

                return route;
            }

            // (A crossover's ends laid together where its tracks are close enough that each's ties and bed would reach the other's: each
            // to its middle, how far apart its tracks are given.)
            var routes = ends.Select(end => (end.Points, Normal: Route(end.Points, end.Normal), Reverse: Route(end.Points, end.Reverse), end.Hand)).ToList();
            var (beside, half) = (0.0, 0.0);
            if (junction.Kind == JunctionKind.Crossover && routes.Count == 2)
            {
                var (a, b) = (routes[0].Points, routes[1].Points);
                var d = routes[0].Normal[0].Piece.Part.DirectionAt(0.0);
                var (along, across) = ((b.X - a.X) * d.X + (b.Z - a.Z) * d.Z, Math.Abs((b.X - a.X) * -d.Z + (b.Z - a.Z) * d.X));
                if (across <= 4.0 * TrackMesh.Shoulder)
                    (beside, half) = (across, along * 0.5);
            }

            // (First each end's reverse route's following of its straight's height, on the segments as they lie (a crossover's track
            // gets one from each end); then each end built, its reverse route following every one there.)
            var built = new List<(TurnoutPlan Plain, TurnoutZone Zone)>();
            foreach (var (points, normalRoute, reverseRoute, endHand) in routes)
            {
                var way = normalRoute[0].Piece.Part.DirectionAt(0.0);
                (SegmentProfile, double)[] straight = [.. normalRoute.Select(r => (r.Piece.Profile, r.Piece.Part.Length))];
                var plain = new TurnoutPlan(junction.Number, endHand == Hand.Right ? 1 : -1, junction.Stand, junction.Controlled, junction.Set,
                    [.. normalRoute.Select(r => r.Piece)], [.. reverseRoute.Select(r => r.Piece)], beside, half);
                var zone = TurnoutMesh.Zone(plain);
                var legLength = reverseRoute.Sum(r => r.Piece.Part.Length);
                var own = Math.Max(zone.BallastReverse + 1.0, Math.Min(zone.BallastReverse + 20.0, legLength));
                built.Add((plain, zone));
                var reach = 0.0;
                foreach (var (segment, turned, piece) in reverseRoute)
                {
                    Cover(segment).Follows.Add(new Trackbed.TurnoutFollow((points.X, points.Z), way, straight, reach, piece.Part.Length,
                        turned, zone.BallastReverse, own));
                    reach += piece.Part.Length;
                }
            }

            for (var k = 0; k < routes.Count; k++)
            {
                var (_, normalRoute, reverseRoute, _) = routes[k];
                var (plain, zone) = built[k];
                var hand = plain.Hand;

                // (Its reverse route's pieces as they run from its points, following every straight their segments do.)
                var reversePieces = reverseRoute.Select(r => r.Piece with
                {
                    Follows = [.. Cover(r.Segment).Follows.Select(f => r.Turned ? f with { Turned = !f.Turned } : f)],
                }).ToList();
                turnouts.Add((junction.Tile, plain with { Reverse = reversePieces }));

                // (Over the turnout's stretch of each route: its plain ties and inner rail left out, and its ballast as far as the
                // turnout's bed reaches; a crossover end's ties and bed on to its middle.)
                void Clip(List<(TrackSegment Segment, bool Turned, Trackbed.Piece Piece)> route, double reach, double ties, double bed, float inner)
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

        var diamonds = Diamonds(Cover);
        var clipped = covered.ToDictionary(c => c.Key, c => c.Value.Over(PieceOf(c.Value.Segment)));
        return (turnouts, diamonds, clipped);
    }

    /// How far along each of its tracks either side of where it crosses a diamond's own track can reach (its rails and timbers, and its
    /// level easing back to the tracks' own grades).
    private const double DiamondReach = DiamondMesh.LevelEase + 30.0;

    /// The diamond groups: diamonds whose tracks share track close by, built as one (one track over another, several side by side over
    /// one); each group's tracks as routes through it, each kept to the group's level (its tracks' mean height where they cross), and
    /// what it lays over each segment marked on it.
    private List<(Tile Tile, DiamondPlan Plan)> Diamonds(Func<TrackSegment, Covered> cover)
    {
        var diamonds = _network.Junctions.Values.Where(j => j.Kind == JunctionKind.Diamond && j.Crossing.Length == 2 && j.Crossing.All(_network.Segments.ContainsKey))
            .ToList();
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

        var chains = diamonds.Select(d => (A: Along(_network.Segments[d.Crossing[0]], d.At), B: Along(_network.Segments[d.Crossing[1]], d.At))).ToList();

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

        var plans = new List<(Tile, DiamondPlan)>();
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

            var tracks = new List<List<(TrackSegment Segment, bool Turned, double Start)>>();
            foreach (var set in sets)
            {
                // (From the segment at one end (a node it shares with no other in the set), on from node to node.)
                bool Shared(TrackNode node, TrackSegment segment) => node.Segments.Exists(s => s != segment && set.Contains(s));
                var first = set.FirstOrDefault(s => !Shared(s.From, s) || !Shared(s.To, s)) ?? set.First();
                var at = Shared(first.From, first) ? first.To : first.From;
                var route = new List<(TrackSegment, bool, double)>();
                var (segment, start) = (first, 0.0);
                while (segment is not null && route.Count < set.Count)
                {
                    route.Add((segment, segment.From != at, start));
                    start += segment.Part.Length;
                    at = TrackNetwork.Other(segment, at);
                    var current = segment;
                    segment = at.Segments.FirstOrDefault(s => s != current && set.Contains(s) && !route.Exists(r => r.Item1 == s));
                }

                tracks.Add(route);
            }

            Trackbed.Piece Lying(TrackSegment segment, bool turned)
            {
                var piece = PieceOf(segment);
                return turned ? piece with { Part = segment.Part.Reversed(), Profile = piece.Profile with { S0 = piece.Profile.S1, S1 = piece.Profile.S0 } } : piece;
            }

            // (Where each crosses: which tracks, and how far along each.)
            int TrackOf(int id) => tracks.FindIndex(t => t.Exists(r => r.Segment.Id == id));
            double AlongTrack(int track, int id, (double X, double Z) at)
            {
                var (segment, turned, start) = tracks[track].First(r => r.Segment.Id == id);
                var share = segment.Part.ShareOf(at);
                return start + (turned ? 1.0 - share : share) * segment.Part.Length;
            }

            var located = group.Select(i => diamonds[i]).Select(d => (A: TrackOf(d.Crossing[0]), B: TrackOf(d.Crossing[1]), d))
                .Where(c => c.A >= 0 && c.B >= 0 && c.A != c.B)
                .Select(c => (c.A, c.B, SA: AlongTrack(c.A, c.d.Crossing[0], c.d.At), SB: AlongTrack(c.B, c.d.Crossing[1], c.d.At))).ToList();
            if (located.Count == 0)
                continue;

            // (The level: the tracks' mean height where they cross, as each is graded.)
            var own = tracks.Select(t => t.Select(r => Lying(r.Segment, r.Turned)).ToList()).ToList();
            double HeightOn(int track, double s)
            {
                foreach (var (r, piece) in tracks[track].Zip(own[track]))
                    if (s <= r.Start + piece.Part.Length || r == tracks[track][^1])
                        return piece.HeightAt(Math.Clamp((s - r.Start) / Math.Max(piece.Part.Length, 1e-9), 0.0, 1.0));
                return 0.0;
            }

            var level = located.Average(c => (HeightOn(c.A, c.SA) + HeightOn(c.B, c.SB)) * 0.5);
            var layout = DiamondMesh.Layout(new DiamondPlan(own, located));

            // (Each track kept to it, and what the group lays marked on each segment, as it lies.)
            var lying = new List<List<Trackbed.Piece>>();
            for (var t = 0; t < tracks.Count; t++)
            {
                var pieces = new List<Trackbed.Piece>();
                foreach (var ((segment, turned, start), piece) in tracks[t].Zip(own[t]))
                {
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

            plans.Add((diamonds[group[0]].Tile, new DiamondPlan(lying, located)));
        }

        return plans;
    }

    private static double Squared((double X, double Z) p, TrackNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);

    /// Once a frame in 3D: a batch built taken in; tiles of track read and not built yet marked, those let go dropped; and, with none
    /// being built, the tiles due started (their segments copied now, built in the background). What's drawn in wireframe passed on.
    private void UpdateTrackMeshes()
    {
        if (_renderer is not { } renderer)
            return;
        (renderer.WireTerrain, renderer.WireTrack) = (_wireTerrain, _wireTrack);
        if (_meshWork is { IsCompleted: true } work)
        {
            _meshWork = null;
            if (work.IsCompletedSuccessfully)
                foreach (var (tile, built) in work.Result)
                    renderer.Track.Set(tile, built);
            else
                RailWerkz.Core.Logging.Log.Warn($"Track meshes: {work.Exception?.GetBaseException()}");
        }

        // (The lights and poles drawn as the network has them, whenever it's changed.)
        if (_objectsShown != HashCode.Combine(_network.Version, _network.GradeVersion))
        {
            _objectsShown = HashCode.Combine(_network.Version, _network.GradeVersion);
            renderer.Objects.Set(_network.Objects.Values, _network.Spans());
            renderer.Signage.Set(_network.Objects.Values);
            renderer.Buildings.Set(_network.Objects.Values);
            renderer.Signals.Set(SignalPlacements(), BridgePlacements());
        }

        var segments = _network.TileSegments;
        foreach (var tile in segments.Keys)
            if (_meshLooked.Add(tile))
                _meshDue.Add(tile);
        foreach (var tile in renderer.Track.Tiles.Where(t => !segments.ContainsKey(t)).ToList())
        {
            renderer.Track.Remove(tile);
            renderer.Bridges.Remove(tile);
            _meshLooked.Remove(tile);
        }

        if (_meshWork is not null || _meshDue.Count == 0)
            return;
        var (turnouts, diamonds, clipped) = JunctionTrack();
        // (Each tile's bridges built again with its track, from those of the runs of its segments and the tiles round it; those found
        // before their ground was in, again once more of it is.)
        if (_terrain is { } terrain)
        {
            if (_bridgesGround != terrain.Source.GroundVersion)
            {
                _bridgesGround = terrain.Source.GroundVersion;
                var source = terrain.Source;
                if (_network.TakeBridgesWaiting(t => source.TilesHeld.ContainsKey(new Tile(t.I - source.Origin.I, t.J - source.Origin.J))) is { Count: > 0 } ready)
                    TrackbedDue(ready);
            }

            foreach (var tile in _meshDue)
                renderer.Bridges.Set(tile, BridgesNear(tile, terrain.Source), _network, GroundAtRoute(terrain.Source));
        }
        var batch = _meshDue.Select(tile => (Tile: tile,
            Pieces: segments.TryGetValue(tile, out var set) ? set.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : PieceOf(s)).ToList() : [],
            Turnouts: turnouts.Where(t => t.Tile == tile).Select(t => t.Plan).ToList(),
            Diamonds: diamonds.Where(d => d.Tile == tile).Select(d => d.Plan).ToList())).ToList();
        _meshDue.Clear();
        _meshWork = Task.Run(() =>
        {
            using var working = Workers.Pool("Track meshes").Begin();
            var ballast = TrackTextures.SeedOf("Ballast", DefaultBallast);
            return batch.Select(t => (t.Tile, TrackMesh.Build(t.Tile, t.Pieces, t.Turnouts, t.Diamonds, ballast))).ToList();
        });
    }

    /// The Wireframe window: the terrain's and the track's triangles' edges, each on or off.
    private void DrawWireframeWindow()
    {
        var width = S(260f);
        if (!BeginPanel("Wireframe", width, ref _showWireframe))
        {
            ImGui.End();
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        Toggle("##wireterrain", "Terrain", ref _wireTerrain, width);
        Toggle("##wiretrack", "Track", ref _wireTrack, width);
        ImGui.PopStyleVar();
        ImGui.End();
    }
}
