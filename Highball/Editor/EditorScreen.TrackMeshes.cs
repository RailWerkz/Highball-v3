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
    private Task<List<(Tile Tile, (TrackVertex[] Vertices, uint[] Indices, float Low, float High) Built)>>? _meshWork;

    /// The ballast all track's laid on, for now.
    private const string DefaultBallast = "LightDirt";

    /// The Wireframe window, and what it shows in wireframe.
    private bool _showWireframe, _wireTerrain, _wireTrack;

    /// A segment as a piece of track: its shape, and the heights at its part's two ends (matched to its nodes by where they are, whichever
    /// way round it was made).
    private static Trackbed.Piece PieceOf(TrackSegment segment)
    {
        var (a, b) = (segment.From, segment.To);
        static double Squared((double X, double Z) p, TrackNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);
        return Squared(segment.Part.From, a) <= Squared(segment.Part.From, b)
            ? new Trackbed.Piece(segment.Part, a.Y, b.Y)
            : new Trackbed.Piece(segment.Part, b.Y, a.Y);
    }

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
        var batch = _meshDue.Select(tile => (tile, segments.TryGetValue(tile, out var set) ? set.Select(PieceOf).ToList() : [])).ToList();
        _meshDue.Clear();
        _meshWork = Task.Run(() =>
        {
            var ballast = TrackTextures.SeedOf("Ballast", DefaultBallast);
            return batch.Select(t => (t.tile, TrackMesh.Build(t.tile, t.Item2, ballast))).ToList();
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
