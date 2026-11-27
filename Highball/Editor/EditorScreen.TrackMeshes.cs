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

    /// The turnouts in the network, each as the tile it's built in and what to build; and, for the segments their own track lies
    /// over, the pieces with it clipped (its stretch, its inner rail, its reverse route's ballast let down).
    private (List<(Tile Tile, TurnoutPlan Plan)> Turnouts, Dictionary<int, Trackbed.Piece> Clipped) Turnouts()
    {
        var turnouts = new List<(Tile, TurnoutPlan)>();
        var clipped = new Dictionary<int, Trackbed.Piece>();
        foreach (var junction in _network.Junctions.Values)
        {
            if (_network.TurnoutRoutes(junction) is not var (points, normal, reverse))
                continue;

            // (Each segment turned to run away from the points, its grade with it.)
            List<(TrackSegment Segment, bool Turned, Trackbed.Piece Piece)> Route(List<TrackSegment> segments)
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

            var (normalRoute, reverseRoute) = (Route(normal), Route(reverse));
            var way = normalRoute[0].Piece.Part.DirectionAt(0.0);
            var hand = junction.Hand == Hand.Right ? 1 : -1;
            var straight = normalRoute[0].Piece;
            TurnoutPlan Plan(List<Trackbed.Piece> reversePieces) => new(junction.Tile, (points.X, points.Z), way, junction.Number, hand, junction.Stand,
                junction.Controlled, junction.Set, [.. normalRoute.Select(r => r.Piece)], reversePieces);
            var zone = TurnoutMesh.Zone(Plan([.. reverseRoute.Select(r => r.Piece)]));

            // (The reverse route at the straight's height through the turnout, eased back to its own by the end of its legs, or 20 m.)
            var legLength = reverseRoute.Sum(r => r.Piece.Part.Length);
            var own = Math.Max(zone.BallastReverse + 1.0, Math.Min(zone.BallastReverse + 20.0, legLength));
            Trackbed.TurnoutFollow FollowFrom(double start, double length, bool turned) =>
                new((points.X, points.Z), way, straight.Profile, straight.Part.Length, start, length, turned, zone.BallastReverse, own);
            var reversePieces = new List<Trackbed.Piece>();
            var reach = 0.0;
            foreach (var (_, _, piece) in reverseRoute)
            {
                reversePieces.Add(piece with { Follow = FollowFrom(reach, piece.Part.Length, false) });
                reach += piece.Part.Length;
            }

            turnouts.Add((junction.Tile, Plan(reversePieces)));

            // (Over the turnout's stretch of each route: its plain ties and inner rail left out, and its ballast as far as the turnout's
            // bed reaches; the reverse route's height the straight's.)
            void Clip(List<(TrackSegment Segment, bool Turned, Trackbed.Piece Piece)> route, double reach, double bed, float inner, bool follow)
            {
                var start = 0.0;
                foreach (var (segment, turned, piece) in route)
                {
                    var length = piece.Part.Length;
                    double Share(double d) => Math.Clamp((d - start) / length, 0.0, 1.0);
                    var (a, b, c) = (Share(0.0), Share(reach), Share(bed));
                    var own = PieceOf(segment) with { Follow = follow ? FollowFrom(start, length, turned) : null };
                    // (A part running back toward the points is clipped from its far end: what's past the turnout is at its start.)
                    clipped[segment.Id] = c > a
                        ? turned
                            ? own with { ClipFrom = 1.0 - b, ClipTo = 1.0 - a, InnerRail = -inner, BallastFrom = 1.0 - c, BallastTo = 1.0 - a }
                            : own with { ClipFrom = a, ClipTo = b, InnerRail = inner, BallastFrom = a, BallastTo = c }
                        : own;
                    start += length;
                }
            }

            Clip(normalRoute, zone.Normal, zone.BallastNormal, hand, false);
            Clip(reverseRoute, zone.Reverse, zone.BallastReverse, -hand, true);
        }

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
