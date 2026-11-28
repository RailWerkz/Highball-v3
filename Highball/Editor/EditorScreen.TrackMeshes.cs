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
    private const string DefaultBallast = "LightDirt";

    /// The Wireframe window, and what it shows in wireframe.
    private bool _showWireframe, _wireTerrain, _wireTrack;

    /// A segment as a piece of track: its shape and its grade.
    private Trackbed.Piece PieceOf(TrackSegment segment) => new(segment.Part, _network.ProfileOf(segment));

    /// The turnouts in the network (a turnout, a wye, each end of a crossover), each as the tile it's built in and what to build; and,
    /// for the segments their own track lies over, the pieces with it clipped (its stretch, its inner rail, its reverse route's ballast
    /// let down, its reverse route at its straight's height: from each turnout that covers it).
    private (List<(Tile Tile, TurnoutPlan Plan)> Turnouts, Dictionary<int, Trackbed.Piece> Clipped) Turnouts()
    {
        var turnouts = new List<(Tile, TurnoutPlan)>();
        var covered = new Dictionary<int, (TrackSegment Segment, List<Trackbed.Clip> Clips, List<(double, double)> Ballast, List<Trackbed.TurnoutFollow> Follows)>();
        (TrackSegment Segment, List<Trackbed.Clip> Clips, List<(double, double)> Ballast, List<Trackbed.TurnoutFollow> Follows) Cover(TrackSegment segment) =>
            covered.TryGetValue(segment.Id, out var c) ? c : covered[segment.Id] = (segment, [], [], []);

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

        var clipped = new Dictionary<int, Trackbed.Piece>();
        foreach (var (id, (segment, clips, ballast, follows)) in covered)
            clipped[id] = PieceOf(segment) with
            {
                Clips = clips.Count > 0 ? [.. clips] : null, Ballast = ballast.Count > 0 ? [.. ballast] : null, Follows = follows.Count > 0 ? [.. follows] : null,
            };
        return (turnouts, clipped);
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

        var segments = _network.TileSegments;
        foreach (var tile in segments.Keys)
            if (_meshLooked.Add(tile))
                _meshDue.Add(tile);
        foreach (var tile in renderer.Track.Tiles.Where(t => !segments.ContainsKey(t)).ToList())
        {
            renderer.Track.Remove(tile);
            _meshLooked.Remove(tile);
        }

        if (_meshWork is not null || _meshDue.Count == 0)
            return;
        var (turnouts, clipped) = Turnouts();
        var batch = _meshDue.Select(tile => (Tile: tile,
            Pieces: segments.TryGetValue(tile, out var set) ? set.Select(s => clipped.TryGetValue(s.Id, out var c) ? c : PieceOf(s)).ToList() : [],
            Turnouts: turnouts.Where(t => t.Tile == tile).Select(t => t.Plan).ToList())).ToList();
        _meshDue.Clear();
        _meshWork = Task.Run(() =>
        {
            var ballast = TrackTextures.SeedOf("Ballast", DefaultBallast);
            return batch.Select(t => (t.Tile, TrackMesh.Build(t.Tile, t.Pieces, t.Turnouts, ballast))).ToList();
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
