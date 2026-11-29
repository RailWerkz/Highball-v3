using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The track round the camera in 3D: the route's track (TrackNetwork) streamed round it, as far as the view reaches and one tile more,
/// holding the tiles the editor still needs; and what of it is on screen this frame, all that's drawn and picked.
public sealed partial class EditorScreen
{
    /// The segments in tiles on screen this frame, and their nodes.
    private readonly List<TrackSegment> _visibleSegments = [];
    private readonly HashSet<TrackNode> _visibleNodes = [];

    /// Once a frame in 3D: the track and the roads streamed round the camera.
    private void StreamTrack(TerrainSource source)
    {
        var reach = (int)Math.Ceiling(Math.Min(_viewLimit, 200000.0) / Tiles.Size) + 1;
        var centre = Tiles.Under(ToRoute(source, _camera.X, _camera.Z));
        _network.Stream(centre, reach, HeldTiles);
        _roadNetwork.Stream(centre, reach, HeldRoadTiles);
    }

    /// The road tiles something still holds: what can be undone or redone, the piece or node selected, the node a road being laid
    /// starts at.
    private HashSet<Tile> HeldRoadTiles()
    {
        var held = new HashSet<Tile>();
        foreach (var step in _undo.Concat(_redo))
            if (step.Roads is { } change)
                held.UnionWith(change.Tiles());
        if (_selectedRoad is { } road)
            held.Add(road.Tile);
        foreach (var node in (ReadOnlySpan<RoadNode?>)[_selectedRoadNode, _roadFrom])
            if (node is not null)
                held.UnionWith(node.Segments.Select(s => s.Tile));
        return held;
    }

    /// The tiles something still holds: what can be undone or redone, what's selected, what a line being laid starts or ends at.
    private HashSet<Tile> HeldTiles()
    {
        var held = new HashSet<Tile>();
        foreach (var step in _undo.Concat(_redo))
            if (step.Change is { } change)
                held.UnionWith(change.Tiles());
        void Node(TrackNode? node)
        {
            if (node is not null)
                held.UnionWith(node.Segments.Select(s => s.Tile));
        }

        Node(_selected);
        Node(_layFrom);
        foreach (var node in _layingTo)
            Node(node);
        foreach (var node in _joinEnds)
            Node(node);
        if (_selectedRun is { } run)
            held.UnionWith(run.Select(s => s.Tile));
        if (_selectedCircuit is { } circuit)
            held.Add(circuit.Tile);
        Node(_selectedJoint);
        if (_selectedSignal is { } signal)
            held.Add(signal.Tile);
        if (_selectedObject is { } routeObject)
            held.Add(routeObject.Tile);
        if (_selectedJunction is { } junction)
        {
            held.Add(junction.Tile);
            held.UnionWith(junction.Legs.Concat(junction.Crossing).Where(_network.Segments.ContainsKey).Select(id => _network.Segments[id].Tile));
        }

        return held;
    }

    /// Where each visible node is on screen this frame (those in front of the camera and within the view's reach), worked out once.
    private readonly Dictionary<TrackNode, float2> _nodeScreen = [];

    private float2? ScreenOf(TrackNode node) => _nodeScreen.TryGetValue(node, out var at) ? at : null;

    /// The nearest node on screen of those wanted, within so many pixels of a point (EndPickPixels unless said), if one is.
    private TrackNode? NearestNode(float2 mouse, Func<TrackNode, bool> wanted, float pixels = EndPickPixels)
    {
        TrackNode? best = null;
        var bestDistance = S(pixels) * S(pixels);
        foreach (var (node, at) in _nodeScreen)
        {
            var d = at - mouse;
            var distance = d.X * d.X + d.Y * d.Y;
            if (distance < bestDistance && wanted(node))
                (best, bestDistance) = (node, distance);
        }

        return best;
    }

    /// The segments and nodes in tiles on screen this frame (in front of the camera, inside the view, within the view's reach), and
    /// where the nodes are on screen.
    private void CollectVisible(TerrainSource source, float2 origin, float2 size)
    {
        _visibleSegments.Clear();
        _visibleNodes.Clear();
        _visibleJunctions.Clear();
        _visibleSignals.Clear();
        _visibleObjects.Clear();
        foreach (var (tile, objects) in _network.TileObjects)
            if (objects.Count > 0 && TileInView(tile, source, size))
                _visibleObjects.AddRange(objects.Values);
        foreach (var (tile, signals) in _network.TileSignals)
            if (signals.Count > 0 && TileInView(tile, source, size))
                _visibleSignals.AddRange(signals.Values);
        _nodeScreen.Clear();
        foreach (var (tile, junctions) in _network.TileJunctions)
            if (junctions.Count > 0 && TileInView(tile, source, size))
                _visibleJunctions.AddRange(junctions.Values);
        foreach (var (tile, segments) in _network.TileSegments)
        {
            if (segments.Count == 0 || !TileInView(tile, source, size))
                continue;
            foreach (var segment in segments)
            {
                _visibleSegments.Add(segment);
                _visibleNodes.Add(segment.From);
                _visibleNodes.Add(segment.To);
            }
        }

        foreach (var node in _visibleNodes)
            if (Project(Ground(source, (node.X, node.Z)), origin, size) is { } at)
                _nodeScreen[node] = at;
    }

    /// Whether any of a tile could be on screen: near enough, and not wholly behind the camera or off one side of the view (its
    /// corners from 300 m under the ground at its middle to 300 m over).
    private bool TileInView(Tile tile, TerrainSource source, float2 size)
    {
        var (x0, z0) = FromRoute(source, (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size));
        var (x1, z1) = (x0 + Tiles.Size, z0 + Tiles.Size);
        var dx = Math.Max(0.0, Math.Max(x0 - _camera.X, _camera.X - x1));
        var dz = Math.Max(0.0, Math.Max(z0 - _camera.Z, _camera.Z - z1));
        if (dx * dx + dz * dz > _viewLimit * _viewLimit)
            return false;
        var h = source.HeightAt((x0 + x1) * 0.5, (z0 + z1) * 0.5);
        var (f, r, u) = (_camera.Forward, _camera.Right, _camera.Up);
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f) * 1.1f;
        var tanX = tanY * size.X / size.Y;
        int behind = 0, left = 0, right = 0, below = 0, above = 0;
        foreach (var x in (ReadOnlySpan<double>)[x0, x1])
            foreach (var z in (ReadOnlySpan<double>)[z0, z1])
                foreach (var y in (ReadOnlySpan<double>)[h - 300.0, h + 300.0])
                {
                    var (rx, ry, rz) = ((float)(x - _camera.X), (float)(y - _camera.Y), (float)(z - _camera.Z));
                    var along = rx * f.X + ry * f.Y + rz * f.Z;
                    if (along <= 0.01f)
                    {
                        behind++;
                        continue;
                    }

                    var side = rx * r.X + ry * r.Y + rz * r.Z;
                    var up = rx * u.X + ry * u.Y + rz * u.Z;
                    if (side > along * tanX) right++;
                    if (side < -along * tanX) left++;
                    if (up > along * tanY) above++;
                    if (up < -along * tanY) below++;
                }

        return behind < 8 && left < 8 && right < 8 && above < 8 && below < 8;
    }
}
