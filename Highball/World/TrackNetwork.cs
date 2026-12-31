using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;

namespace Highball.World;

/// A node: where segments start, end or meet. The route's metres: x east, z south (minus north); y the height of the ground.
public sealed class TrackNode
{
    public int Id;
    public double X, Y, Z;
    public readonly List<TrackSegment> Segments = [];

    /// Placed (clicked, or an end), or made: where a part laid crosses a tile's edge, or a curve joint between two parts worked out (a
    /// join's two arcs, the track either side of a node moved). One that's made isn't to be edited; it goes with its track.
    public NodeKind Kind;

    public bool Made => Kind != NodeKind.Placed;

    /// Whether a track circuit ends here (an insulated joint, or where a jointless circuit's tuned ends meet): circuits are worked out
    /// between these (TrackNetwork.CircuitOf).
    public bool CircuitJoint;

    /// Whether its height's held as set by hand (the Edit page's Page Up and Page Down): the track's graded through it at exactly its
    /// height, the track round it eased to it (GradeSolver).
    public bool Held;

    /// Whether a buffer stop stands at it (a bumping post, SignalMeshes): drawn only while it's a free end, one track's end.
    public bool BufferStop;

    /// Whether it's a building's own track's end inside it, at a stop there (BuildingTrack): no track's laid on from it, nor joined to it.
    public bool Closed;
}

public enum NodeKind { Placed, TileEdge, CurveJoint }

/// A segment: a straight or a curve from one node to another, in one tile (the one its middle's in), saved in that tile's file.
public sealed class TrackSegment
{
    public int Id;
    public TrackNode From = null!, To = null!;
    public TrackPart Part = null!;
    public string TrackType = "Main";
    public Tile Tile;

    /// The fastest trains may go over it (mph), as set in the editor; none where it's not been set.
    public double? SpeedLimit;

    /// The track's name (MAIN, MAIN 2, a siding's), as set in the editor; none where it's not been set.
    public string? Name;

    /// Its track's number (1, 2: MAIN 1, MAIN 2 beside each other on one line), as set in the editor or taken from OpenStreetMap's
    /// track ref when it was laid; none where it's not been set. What PTC lists it as with its type (Label).
    public string? Number;

    /// What it's called on its line: its type and its number (MAIN 2), or the number as it's written where it's more than a number
    /// (MT 2), or its type alone where it has none.
    public string Label => Number is not { Length: > 0 } number ? TrackType.ToUpperInvariant()
        : char.IsDigit(number[0]) ? $"{TrackType.ToUpperInvariant()} {number}" : number.ToUpperInvariant();

    /// The signal rules it's under (a rule set's id, Content/Signalling/RuleSets: CSX-Standard, NS-Standard, UP, BNSF...), as set in the
    /// editor or taken from OpenStreetMap's operator when it was laid; none where it's not been set (RuleSets.Default then).
    public string? RuleSet;

    /// The building it's the track of (its object's id: TrackNetwork.Buildings), or 0: laid, moved and taken away with it, and only
    /// rails (the building's floor is its bed), but where it's Bedded.
    public int Building;

    /// Whether, a building's own, it's outside it, on ties and ballast as other track (a yard's leads and switches).
    public bool Bedded;

    /// What it's paved in, as set in the editor: its rails level with the ground, no ties or ballast showing (PavedStrip).
    public Paving Paved { get; internal set; }

    /// How it's built, as set in the editor: its cant (inches the outer rail's raised on a curve; none: worked out from its speed,
    /// TrackCant.Auto), its rail (welded or jointed) and its ties (wood or concrete); each none where it's not been set (Ride: what it
    /// is then).
    public double? Cant;
    public RailKind? Rail;
    public TieKind? Ties;

    /// What it's made of, as set in the editor's Inspector (TrackMaterials); none where nothing's been set.
    public TrackMaterials? Look;

    /// How it's built, as it is: what's set, or the default for its kind of track (welded main line, jointed elsewhere; wood ties).
    public RailKind RailIs => Rail ?? (TrackType == "Main" ? RailKind.Welded : RailKind.Jointed);

    /// Whether it's a junction's leg (a turnout's diverging track, a crossover's...): laid level, as the junction is (TrackCant). Kept by
    /// its network as junctions and segments come and go.
    public bool Leg { get; internal set; }
    public TieKind TiesAre => Ties ?? TieKind.Wood;
}

public enum RailKind { Welded, Jointed }

public enum TieKind { Wood, Concrete }

/// What's set on a segment of how it's built (TrackSegment.Cant, Rail, Ties) and what it's made of (Look).
public readonly record struct SegmentRide(double? Cant, RailKind? Rail, TieKind? Ties, TrackMaterials? Look);

/// What a segment's track is made of where it's been set: material library names (MaterialLibrary), each one material or a set (space
/// between) that each piece picks one from (each tie its own); none for its use's own (Uses.xml: Track.Ballast, Track.Ties,
/// Track.TiePlates, Track.RailBase). Its ballast, its ties, its tie plates, its rail's web and base (how rusted: the head's kept bright where
/// the wheels run), how much oil and grime's dropped on the ballast between its rails, and the oil mat laid over it.
public sealed record TrackMaterials(string? Ballast = null, string? Ties = null, string? Plates = null, string? Rail = null, Grime? Oil = null, OilMat? Mat = null)
{
    /// Whether nothing's set (kept as none).
    public bool Empty => Ballast is null && Ties is null && Plates is null && Rail is null && Oil is null && Mat is null;

    /// It, or none where nothing's set.
    public TrackMaterials? OrNone => Empty ? null : this;
}

/// How much oil and grime's dropped between a track's rails.
public enum Grime { None, Light, Heavy }

/// Where an oil mat's bolted down over a track's ties (TrackMesh.LayMat): between its rails, or out to its ties' ends too.
public enum OilMat { None, Between, Full }

/// A change made to the track, as one step to undo or redo: the segments, nodes, junctions and signals it added and took away, the nodes it
/// moved (from where, to where), and the joints it set or took off.
public sealed class TrackChange
{
    public readonly List<TrackSegment> Added = [], Removed = [];
    public readonly List<TrackNode> AddedNodes = [], RemovedNodes = [];
    public readonly List<TrackJunction> AddedJunctions = [], RemovedJunctions = [];
    public readonly List<TrackSignal> AddedSignals = [], RemovedSignals = [];
    public readonly List<RouteObject> AddedObjects = [], RemovedObjects = [];
    public readonly Dictionary<TrackNode, ((double X, double Y, double Z) Before, (double X, double Y, double Z) After)> Moved = [];
    public readonly Dictionary<TrackNode, (bool Before, bool After)> Joints = [], Holds = [], BufferStops = [];
    public readonly Dictionary<TrackSegment, (double? Before, double? After)> Speeds = [];
    public readonly Dictionary<TrackSegment, (string? Before, string? After)> Names = [], Numbers = [];
    public readonly Dictionary<TrackSegment, (string? Before, string? After)> RuleSets = [];
    public readonly Dictionary<TrackSegment, (SegmentRide Before, SegmentRide After)> Rides = [];
    public readonly Dictionary<TrackSegment, (string Before, string After)> Types = [];
    public readonly Dictionary<TrackSegment, (Paving Before, Paving After)> Pavings = [];

    public bool Empty => Added.Count == 0 && Removed.Count == 0 && AddedNodes.Count == 0 && RemovedNodes.Count == 0 && Moved.Count == 0 &&
                         AddedJunctions.Count == 0 && RemovedJunctions.Count == 0 && Joints.Count == 0 && Holds.Count == 0 && BufferStops.Count == 0 &&
                         AddedSignals.Count == 0 && RemovedSignals.Count == 0 && AddedObjects.Count == 0 && RemovedObjects.Count == 0 && Speeds.Count == 0 &&
                         Names.Count == 0 && Numbers.Count == 0 && RuleSets.Count == 0 && Rides.Count == 0 && Types.Count == 0 && Pavings.Count == 0;

    /// The tiles whose files it touches: where its segments and junctions are, and where the segments of the nodes it moved are.
    public HashSet<Tile> Tiles()
    {
        var tiles = new HashSet<Tile>(Added.Concat(Removed).Select(s => s.Tile));
        tiles.UnionWith(AddedJunctions.Concat(RemovedJunctions).Select(j => j.Tile));
        tiles.UnionWith(AddedSignals.Concat(RemovedSignals).Select(s => s.Tile));
        tiles.UnionWith(AddedObjects.Concat(RemovedObjects).Select(o => o.Tile));
        tiles.UnionWith(Speeds.Keys.Select(s => s.Tile));
        tiles.UnionWith(Names.Keys.Select(s => s.Tile));
        tiles.UnionWith(Numbers.Keys.Select(s => s.Tile));
        tiles.UnionWith(RuleSets.Keys.Select(s => s.Tile));
        tiles.UnionWith(Rides.Keys.Select(s => s.Tile));
        tiles.UnionWith(Types.Keys.Select(s => s.Tile));
        tiles.UnionWith(Pavings.Keys.Select(s => s.Tile));
        foreach (var node in Moved.Keys.Concat(Joints.Keys).Concat(Holds.Keys).Concat(BufferStops.Keys))
            tiles.UnionWith(node.Segments.Select(s => s.Tile));
        return tiles;
    }

    /// The tiles whose track or ground it reshapes (their track meshes, trackbed and grading worked out again): where its segments and
    /// junctions are, the segments of the nodes it moved or held, and its grade crossings and bridges (their roads and decks shape the
    /// ground). Not its signals and signal bridges, whose pads have their own (PadsChanged: only the trackbed's worked out again for them), or
    /// joints or other objects (a pole, a light, a sign, a building), which shape nothing.
    public HashSet<Tile> GroundTiles()
    {
        var tiles = new HashSet<Tile>(Added.Concat(Removed).Select(s => s.Tile));
        tiles.UnionWith(AddedJunctions.Concat(RemovedJunctions).Select(j => j.Tile));
        tiles.UnionWith(AddedObjects.Concat(RemovedObjects).Where(TrackNetwork.ShapesGround).Select(o => o.Tile));
        foreach (var node in Moved.Keys.Concat(Holds.Keys))
            tiles.UnionWith(node.Segments.Select(s => s.Tile));
        // (Cant, rail (its joints) and ties change how its track's built; and a curve's cant, or the track either side of a curve, how far the straights
        // beyond it are canted, as its cant's run off along them: TrackCant.RunOffTiles.)
        // (A track type's change does too: its rail (Main's welded, the rest jointed) and its curves' cant.)
        var canted = Rides.Where(r => r.Value.Before.Cant != r.Value.After.Cant || r.Value.Before.Ties != r.Value.After.Ties
                || r.Value.Before.Rail != r.Value.After.Rail || r.Value.Before.Look != r.Value.After.Look).Select(r => r.Key)
            .Concat(Types.Keys).Concat(Pavings.Keys).ToList();
        tiles.UnionWith(canted.Select(s => s.Tile));
        foreach (var segment in canted.Concat(Added).Concat(Removed).Concat(Moved.Keys.Concat(Holds.Keys).SelectMany(n => n.Segments)))
            tiles.UnionWith(TrackCant.RunOffTiles(segment));
        return tiles;
    }
}

/// The route's track: nodes and the segments between them, every segment in one tile; what the editor lays and edits, and what the
/// game runs on. Ids are the route's own, never used twice anywhere in it.
///
/// Its files go a tile at a time: each tile with track has its own file in its region's Track folder, named as the tile is
/// (Tile_+IIII_+JJJJ.xml), holding the segments in that tile and the nodes they run between (a node on a tile's edge in both tiles'
/// files); its junctions (TrackJunction) the same, in its region's Junctions folder, each under the tile its points are in; the next
/// free ids are kept for the whole route in NextIds.xml, so a tile can be read without the rest. Open finds which
/// tiles have a file (their names only); Stream reads the tiles near a place in the background (on the world's tile streamer, ordered
/// with the terrain, once it's given one; until then one after another) and lets go of tiles well behind it, unless something still
/// holds them or they're still being written; a change saves just the tiles it touched, after reading any of them not read yet, so
/// nothing in a file is ever lost. Writing goes one file after another.
///
///   <TrackDatabase Region="Midwest" Tile="Tile_+0500_+0217" Version="2">
///     <TrackDatabase.Nodes>
///       <Node Id="1" Position="1834512.204 31.250 512334.870" />       (east, height, north: the projection's metres)
///       <Node Id="5" Position="…" Kind="TileEdge" />                   (made: TileEdge, or CurveJoint between two parts)
///       <Node Id="7" Position="…" CircuitJoint="true" />               (a track circuit ends here)
///       <Node Id="9" Position="…" Held="true" />                       (its height held as set by hand)
///       <Node Id="11" Position="…" BufferStop="true" />                (a buffer stop at this end of the track)
///       <Node Id="13" Position="…" Closed="true" />                    (a building's track's end inside it: none's laid on from it)
///     </TrackDatabase.Nodes>
///     <TrackDatabase.Segments>
///       <Segment Id="1" From="1" To="2" TrackType="Main" />           (a straight)
///       <Segment Id="2" From="2" To="3" TrackType="Main" MidPoint="1834931.604 512244.770" />   (a curve: through its middle)
///       <Segment Id="3" From="3" To="4" TrackType="Main" SpeedLimit="40" Name="MAIN 2" />   (its speed limit, mph, and its name, where set)
///       <Segment Id="4" From="4" To="5" TrackType="Main" RuleSet="NS-Standard" />   (the signal rules it's under, where set)
///       <Segment Id="5" From="5" To="6" TrackType="Main" Spiral="1.000000 0.000000 0.00000000 -0.00114500 120.000" />
///                     (a spiral: the way it leaves From (east, north), its curvature at each end (1 / metres, plus to the left), its length)
///       <Segment Id="6" From="6" To="7" TrackType="Main" Cant="4.5" Rail="Jointed" Ties="Concrete" />   (how it's built, where set)
///       <Segment Id="7" From="7" To="8" TrackType="Yard" Ballast="GravelStones" TieMaterials="Wood062 Wood035" PlateMaterials="Metal054C"
///                RailMaterials="Rust010" Oil="Heavy" OilMat="Between" />   (what it's made of, where set: TrackMaterials)
///       <Segment Id="8" From="8" To="9" TrackType="Yard" Building="12" />   (a building's own track: its object's id; Bedded="true": on ties and ballast)
///       <Segment Id="9" From="9" To="10" TrackType="Industry" Paved="Concrete" />   (what it's paved in, where it is: Paving)
///     </TrackDatabase.Segments>
///   </TrackDatabase>
///
///   <Junctions Region="Midwest" Tile="Tile_+0500_+0217" Version="1">
///     <Junction Id="1" Kind="Turnout" Points="41" Legs="72 73" Number="10" Hand="Left" Stand="Right" />
///     <Junction Id="2" Kind="Crossover" Points="41 57" Legs="80 81 82" Number="10" Hand="Right" Stand="Left" Set="1" />
///     <Junction Id="3" Kind="Diamond" Crossing="80 95" At="1834512.204 512334.870" Angle="45.00" />
///   </Junctions>
public sealed partial class TrackNetwork(string routeFolder, Regions regions)
{
    private const string TrackFolderName = "Track", JunctionFolderName = "Junctions", SignalFolderName = "Signals", ObjectFolderName = "Objects",
        BridgeFolderName = "Bridges", TunnelFolderName = "Tunnels",
        NextIdsFileName = "NextIds.xml";

    /// The tile streamer's band for track: with the guides, after the terrain's coarse heights.
    public const int Band = 2;

    /// What a tile's file holds, read.
    private sealed record TileTrack(List<(int Id, double X, double Y, double Z, NodeKind Kind, bool CircuitJoint, bool Held, bool BufferStop, bool Closed)> Nodes,
        List<(int Id, int From, int To, (double X, double Z)? Mid, string Type, double? Speed, string? Name, string? RuleSet, double[]? Spiral, SegmentRide Ride, string? Number, int Building, Paving Paved, bool Bedded)> Segments, List<TrackJunction> Junctions, List<TrackSignal> Signals,
        List<RouteObject> Objects, Dictionary<int, (double[] Heights, Gap[]? Gaps)> Grades);

    private readonly Dictionary<int, TrackNode> _nodes = [];
    private readonly Dictionary<int, TrackSegment> _segments = [];
    private readonly Dictionary<Tile, HashSet<TrackSegment>> _tileSegments = [];
    private int _nextNodeId = 1, _nextSegmentId = 1, _nextJunctionId = 1, _nextSignalId = 1, _nextObjectId = 1;

    /// The tiles taken in; every tile with a track file (and the file), and with a junctions file; tiles whose files couldn't be read
    /// (never written, so they aren't lost); tiles being read, and those read.
    private readonly HashSet<Tile> _loadedTiles = [];
    private readonly Dictionary<Tile, string> _files = [], _junctionFiles = [], _signalFiles = [], _objectFiles = [], _bridgeFiles = [], _tunnelFiles = [];
    private readonly HashSet<Tile> _unreadable = [];
    private readonly HashSet<Tile> _loading = [];
    private readonly ConcurrentQueue<(Tile Tile, TileTrack? Read)> _read = new();
    private readonly Dictionary<Tile, string> _tileRegions = [];

    /// Writing (and, without a streamer, reading), one after another; the tiles with writes not finished yet, and how many; the
    /// streamer reading tiles, once there is one.
    private Task _io = Task.CompletedTask;
    private readonly ConcurrentDictionary<Tile, int> _writing = [];
    private TileStreamer? _streamer;

    /// The tile streamed round, and how many tiles round it, when the tiles were last chosen.
    private (Tile Tile, int Reach, int Trains)? _streamedAt;

    /// The change being made, if one is.
    private TrackChange? _change;

    public IReadOnlyDictionary<int, TrackNode> Nodes => _nodes;

    /// Counts every change to what's held (segments and junctions in and out, nodes moved), for what's made from it to know when to
    /// be made again.
    public int Version { get; private set; }

    /// Counts the changes in Version made to the track itself (an edit, undone or redone, a joint set): not its tiles read in or let go
    /// as the camera and the trains move (StreamVersion, StreamedTiles). What's worked out from track and kept for it drops it all at one of
    /// these, but only what's near a tile read in or let go (TrackCache).
    public int EditVersion { get; private set; }

    /// Counts the tiles read in or let go (each also in Version).
    public int StreamVersion { get; private set; }

    /// The tiles read in or let go (only those: not edits), for what's kept to drop only what's round them.
    public ChangedTiles StreamedTiles { get; } = new();

    /// Whether a tile's being read in or let go now: its changes are the streaming's, not edits.
    private int _streaming;

    /// A change to what's held counted (and to the track itself, but while a tile's read in or let go).
    private void Bump()
    {
        Version++;
        if (_streaming == 0)
            EditVersion++;
    }

    /// Counts every name set (which shapes nothing, so Version doesn't), for what shows them.
    public int NameVersion { get; private set; }

    /// The tiles each change (its grading's too) touches, for what's made from the network to make again only round them.
    public ChangedTiles Changed { get; } = new();

    /// The tiles a node's in: where it is, and where its segments are filed.
    private void TouchNode(TrackNode node)
    {
        Changed.Touch(Tiles.Under((node.X, node.Z)));
        foreach (var segment in node.Segments)
            Changed.Touch(segment.Tile);
    }
    public IReadOnlyDictionary<int, TrackSegment> Segments => _segments;

    /// The segments in each tile taken in.
    public IReadOnlyDictionary<Tile, HashSet<TrackSegment>> TileSegments => _tileSegments;

    private string IdsFile => Path.Combine(routeFolder, NextIdsFileName);

    public static bool IsFreeEnd(TrackNode node) => node.Segments.Count == 1;

    /// Whether track can be laid on from a node, or joined to it: a free end that isn't closed (TrackNode.Closed).
    public static bool TakesTrack(TrackNode node) => IsFreeEnd(node) && !node.Closed;

    public static TrackNode Other(TrackSegment segment, TrackNode node) => segment.From == node ? segment.To : segment.From;

    // --- Opening and streaming. ---

    /// Every tile with a file found, and the next ids read.
    public void Open()
    {
        foreach (var region in regions.Names)
            foreach (var (name, files) in (ReadOnlySpan<(string, Dictionary<Tile, string>)>)[(TrackFolderName, _files), (JunctionFolderName, _junctionFiles), (SignalFolderName, _signalFiles), (ObjectFolderName, _objectFiles),
                         (BridgeFolderName, _bridgeFiles), (TunnelFolderName, _tunnelFiles)])
            {
                var folder = Path.Combine(routeFolder, regions.FolderOf(region), name);
                if (!Directory.Exists(folder))
                    continue;
                foreach (var file in Directory.EnumerateFiles(folder, "Tile_*.xml"))
                    if (TileFiles.TileOfName(Path.GetFileNameWithoutExtension(file)) is { } tile)
                        files[tile] = file;
            }

        if (File.Exists(IdsFile))
        {
            var root = XDocument.Load(IdsFile).Root!;
            (_nextNodeId, _nextSegmentId) = ((int)root.Attribute("NextNode")!, (int)root.Attribute("NextSegment")!);
            _nextJunctionId = (int?)root.Attribute("NextJunction") ?? 1;
            _nextSignalId = (int?)root.Attribute("NextSignal") ?? 1;
            _nextObjectId = (int?)root.Attribute("NextObject") ?? 1;
        }
    }

    /// The route's folder.
    public string RouteFolder => routeFolder;

    /// Every tile with a file read in now (a copy that reads the whole route and never changes it: the dispatch board's, BoardLayout).
    public void ReadAll()
    {
        foreach (var tile in _files.Keys.Concat(_junctionFiles.Keys).Concat(_signalFiles.Keys).Concat(_objectFiles.Keys).Concat(_bridgeFiles.Keys).Concat(_tunnelFiles.Keys).Distinct().ToList())
            EnsureLoaded(tile);
    }

    /// Tiles read on the world's tile streamer from now on (null: one after another, alone). Reads asked for on the one before are
    /// asked for again.
    public void UseStreamer(TileStreamer? streamer)
    {
        _streamer = streamer;
        _loading.Clear();
        _streamedAt = null;
        _wanted = null;
    }

    /// The tiles last chosen to be read round the camera and the trains (Stream); none, none chosen yet.
    private HashSet<Tile>? _wanted;

    /// Whether the tiles round a place have been chosen to be read (Stream's been called), how many are still being read, and how many
    /// are read in.
    public bool Streamed => _streamedAt is not null;
    public int Reading => _loading.Count;
    public int Loaded => _loadedTiles.Count;

    /// Once a frame: tiles read in the background taken in; and when the place streamed round has moved into another tile (or the
    /// reach has changed, or the trains have moved onto others), the tiles within reach of it and round each train's (trains: the tiles
    /// under them) with files read, and tiles well behind both let go unless held.
    public void Stream(Tile centre, int reach, Func<HashSet<Tile>> held, IReadOnlyCollection<Tile>? trains = null)
    {
        // (One read for a place no longer streamed round (the camera's jumped on since it was asked for) isn't taken in: it'd be
        // held, meshed and signalled till the camera next moved into another tile. It's read again if it's wanted again.)
        while (_read.TryDequeue(out var done))
        {
            _loading.Remove(done.Tile);
            if (done.Read is null)
                _unreadable.Add(done.Tile);
            else if (!_loadedTiles.Contains(done.Tile) && (_wanted is null || _wanted.Contains(done.Tile)))
                TakeIn(done.Tile, done.Read);
        }

        trains ??= [];
        var trainsAt = trains.Aggregate(trains.Count, (hash, tile) => unchecked(hash + tile.GetHashCode()));
        if (_streamedAt == (centre, reach, trainsAt))
            return;
        _streamedAt = (centre, reach, trainsAt);

        // (Round the camera as far as the view; round each train's tiles one more, the track it's running onto.)
        var wanted = _wanted = new HashSet<Tile>();
        for (var dj = -reach; dj <= reach; dj++)
            for (var di = -reach; di <= reach; di++)
                wanted.Add(new Tile(centre.I + di, centre.J + dj));
        foreach (var at in trains)
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    wanted.Add(new Tile(at.I + di, at.J + dj));
        foreach (var tile in wanted)
        {
            if (IsLoaded(tile) || _loading.Contains(tile) || _unreadable.Contains(tile))
                continue;
            _loading.Add(tile);
            var (file, junctionFile, signalFile) = (_files.GetValueOrDefault(tile), _junctionFiles.GetValueOrDefault(tile), _signalFiles.GetValueOrDefault(tile));
            string?[] objectFiles = [_objectFiles.GetValueOrDefault(tile), _bridgeFiles.GetValueOrDefault(tile), _tunnelFiles.GetValueOrDefault(tile)];
            void Read()
            {
                try
                {
                    _read.Enqueue((tile, ReadTile(tile, file, junctionFile, signalFile, objectFiles)));
                }
                catch (Exception)
                {
                    _read.Enqueue((tile, null));
                }
            }

            if (_streamer is { } streamer)
                streamer.Enqueue(tile, Band, Read);
            else
                _io = _io.ContinueWith(_ => Read(), TaskScheduler.Default);
        }

        var far = _loadedTiles.Where(t => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J)) > reach + 2 &&
                                          !trains.Any(at => Math.Max(Math.Abs(t.I - at.I), Math.Abs(t.J - at.J)) <= 3)).ToList();
        if (far.Count == 0)
            return;
        // (A tile still being written isn't let go: read again before it's written, it'd come back as it was.)
        var keep = held();
        foreach (var tile in far)
            if (!keep.Contains(tile) && !_writing.ContainsKey(tile))
                LetGo(tile);
    }

    /// What's being read and written finished (one that failed doesn't stop it).
    public void Flush()
    {
        try
        {
            _io.Wait();
        }
        catch (AggregateException)
        {
        }
    }

    /// Whether a tile's track is read in (or it has none to read).
    public bool IsLoaded(Tile tile) =>
        _loadedTiles.Contains(tile) || (!_files.ContainsKey(tile) && !_junctionFiles.ContainsKey(tile) && !_signalFiles.ContainsKey(tile) &&
                                     !_objectFiles.ContainsKey(tile) && !_bridgeFiles.ContainsKey(tile) && !_tunnelFiles.ContainsKey(tile));

    /// The region a tile's track is filed in: the one its middle's in, or the nearest.
    private string RegionOf(Tile tile)
    {
        if (_tileRegions.TryGetValue(tile, out var known))
            return known;
        return _tileRegions[tile] = regions.OfTile(tile);
    }

    private string FileOf(Tile tile, string folder = TrackFolderName) =>
        Path.Combine(routeFolder, regions.FolderOf(RegionOf(tile)), folder, TileFiles.NameOf(tile) + ".xml");

    /// A tile's files read (its track, its junctions, its signals, its objects, bridges and tunnels: those it has). Positions to the
    /// route's metres (x east, z south).
    private static TileTrack ReadTile(Tile tile, string? file, string? junctionFile, string? signalFile, string?[] objectFiles)
    {
        var c = CultureInfo.InvariantCulture;
        var root = file is null ? new XElement("TrackDatabase") : XDocument.Load(file).Root!;
        var nodes = new List<(int, double, double, double, NodeKind, bool, bool, bool, bool)>();
        foreach (var e in root.Element("TrackDatabase.Nodes")?.Elements("Node") ?? [])
        {
            var p = ((string)e.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            var kind = Enum.TryParse<NodeKind>((string?)e.Attribute("Kind"), out var k) ? k : NodeKind.Placed;
            nodes.Add(((int)e.Attribute("Id")!, p[0], p[1], -p[2], kind, (bool?)e.Attribute("CircuitJoint") ?? false, (bool?)e.Attribute("Held") ?? false,
                (bool?)e.Attribute("BufferStop") ?? false, (bool?)e.Attribute("Closed") ?? false));
        }

        var segments = new List<(int, int, int, (double, double)?, string, double?, string?, string?, double[]?, SegmentRide, string?, int, Paving, bool)>();
        foreach (var e in root.Element("TrackDatabase.Segments")?.Elements("Segment") ?? [])
        {
            (double, double)? mid = null;
            if ((string?)e.Attribute("MidPoint") is { } text)
            {
                var m = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
                mid = (m[0], -m[1]);
            }

            segments.Add(((int)e.Attribute("Id")!, (int)e.Attribute("From")!, (int)e.Attribute("To")!, mid, (string?)e.Attribute("TrackType") ?? "Main",
                (string?)e.Attribute("SpeedLimit") is { } limit ? double.Parse(limit, c) : null, (string?)e.Attribute("Name"), (string?)e.Attribute("RuleSet"),
                (string?)e.Attribute("Spiral") is { } spiral ? spiral.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray() : null,
                new SegmentRide((string?)e.Attribute("Cant") is { } cant ? double.Parse(cant, c) : null,
                    Enum.TryParse<RailKind>((string?)e.Attribute("Rail"), out var rail) ? rail : null, Enum.TryParse<TieKind>((string?)e.Attribute("Ties"), out var ties) ? ties : null,
                    new TrackMaterials((string?)e.Attribute("Ballast"), (string?)e.Attribute("TieMaterials"), (string?)e.Attribute("PlateMaterials"),
                        (string?)e.Attribute("RailMaterials"), Enum.TryParse<Grime>((string?)e.Attribute("Oil"), out var oil) ? oil : null,
                        Enum.TryParse<OilMat>((string?)e.Attribute("OilMat"), out var mat) ? mat : null).OrNone),
                (string?)e.Attribute("Number"), (int?)e.Attribute("Building") ?? 0,
                Enum.TryParse<Paving>((string?)e.Attribute("Paved"), out var paved) ? paved : Paving.None, (bool?)e.Attribute("Bedded") ?? false));
        }

        return new TileTrack(nodes, segments, junctionFile is null ? [] : ReadJunctions(tile, junctionFile), signalFile is null ? [] : ReadSignals(tile, signalFile),
            [.. objectFiles.Where(f => f is not null).SelectMany(f => ReadObjects(tile, f!))], ReadGrades(file));
    }

    /// The shortest a curve's read as one from its file (metres, end to end): any shorter's read straight.
    private const double ShortestCurve = 0.5;

    /// A tile's file, read, taken in: its nodes (one node however many tiles' files it's in) and segments. Streaming, not an edit.
    private void TakeIn(Tile tile, TileTrack read)
    {
        _streaming++;
        try
        {
            TakeInTrack(tile, read);
        }
        finally
        {
            _streaming--;
            StreamVersion++;
            StreamedTiles.Touch(tile);
        }
    }

    private void TakeInTrack(Tile tile, TileTrack read)
    {
        _loadedTiles.Add(tile);
        foreach (var n in read.Nodes)
            if (!_nodes.ContainsKey(n.Id))
                _nodes[n.Id] = new TrackNode { Id = n.Id, X = n.X, Y = n.Y, Z = n.Z, Kind = n.Kind, CircuitJoint = n.CircuitJoint, Held = n.Held, BufferStop = n.BufferStop, Closed = n.Closed };
        foreach (var s in read.Segments)
            if (!_segments.ContainsKey(s.Id) && _nodes.TryGetValue(s.From, out var from) && _nodes.TryGetValue(s.To, out var to))
            {
                // (A spiral's file has north up, so its way's z and its turn are the other way round. A curve too short for its middle,
                // saved to the millimetre, to say how it bends (a scrap cut off at a tile's edge just past a joint) is read straight.)
                var part = s.Spiral is [var wx, var wn, var k0, var k1, var length]
                    ? TrackPart.Clothoid((from.X, from.Z), Math.Atan2(-wn, wx), -k0, -k1, length) with { To = (to.X, to.Z) }
                    : s.Mid is { } m && Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z)) >= ShortestCurve
                        ? TrackPart.Through((from.X, from.Z), m, (to.X, to.Z)) : TrackPart.Straight((from.X, from.Z), (to.X, to.Z));
                Attach(new TrackSegment
                {
                    Id = s.Id, From = from, To = to, Part = part, TrackType = s.Type, Tile = tile, SpeedLimit = s.Speed, Name = s.Name, RuleSet = s.RuleSet, Number = s.Number,
                    Cant = s.Ride.Cant, Rail = s.Ride.Rail, Ties = s.Ride.Ties, Look = s.Ride.Look, Building = s.Building, Paved = s.Paved, Bedded = s.Bedded,
                });
            }
        foreach (var junction in read.Junctions)
            if (!_junctions.ContainsKey(junction.Id))
                AttachJunction(junction);
        foreach (var signal in read.Signals)
            if (!_signals.ContainsKey(signal.Id))
                AttachSignal(signal);
        foreach (var routeObject in read.Objects)
            if (!_objects.ContainsKey(routeObject.Id))
                AttachObject(routeObject);
        foreach (var id in read.Objects.Where(o => o.Kind == ObjectKind.Structure).Select(o => o.Id).Concat(read.Segments.Select(s => s.Building)).Where(id => id != 0).Distinct().ToList())
            LineUp(id);
        foreach (var (id, (heights, gaps)) in read.Grades)
        {
            _solved.TryAdd(id, heights);
            if (gaps is not null)
                _gaps.TryAdd(id, new FoundGaps(gaps, 0, false, true, ++_gapsCount));
        }
    }

    /// A tile read now, if it has a file and isn't yet (after what's being read and written before it): before a change saves it.
    /// The segments in a tile and the tiles round it, read first where they weren't.
    public List<TrackSegment> SegmentsNear(Tile tile)
    {
        var near = new List<TrackSegment>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                EnsureLoaded(round);
                if (_tileSegments.TryGetValue(round, out var segments))
                    near.AddRange(segments);
            }

        return near;
    }

    private void EnsureLoaded(Tile tile)
    {
        if (IsLoaded(tile) || _unreadable.Contains(tile))
            return;
        // (Its own writes finished first: not everything being written. A tile written is held till its writes are done, so one that
        // isn't held has none.)
        if (_writing.ContainsKey(tile))
            Flush();
        try
        {
            TakeIn(tile, ReadTile(tile, _files.GetValueOrDefault(tile), _junctionFiles.GetValueOrDefault(tile), _signalFiles.GetValueOrDefault(tile),
                [_objectFiles.GetValueOrDefault(tile), _bridgeFiles.GetValueOrDefault(tile), _tunnelFiles.GetValueOrDefault(tile)]));
        }
        catch (Exception)
        {
            _unreadable.Add(tile);
        }
    }

    /// A tile let go: its junctions, its segments (and their grades), and any node left with none. Streaming, not an edit.
    private void LetGo(Tile tile)
    {
        _streaming++;
        try
        {
            LetGoTrack(tile);
        }
        finally
        {
            _streaming--;
            StreamVersion++;
            StreamedTiles.Touch(tile);
        }
    }

    private void LetGoTrack(Tile tile)
    {
        if (_tileJunctions.TryGetValue(tile, out var junctions))
            foreach (var junction in junctions.Values.ToList())
                DetachJunction(junction);
        _tileJunctions.Remove(tile);
        if (_tileSignals.TryGetValue(tile, out var signals))
            foreach (var signal in signals.Values.ToList())
                DetachSignal(signal);
        _tileSignals.Remove(tile);
        if (_tileObjects.TryGetValue(tile, out var objects))
            foreach (var routeObject in objects.Values.ToList())
                DetachObject(routeObject);
        _tileObjects.Remove(tile);
        if (_tileSegments.TryGetValue(tile, out var segments))
            foreach (var segment in segments.ToList())
            {
                Detach(segment);
                _solved.Remove(segment.Id);
                _gradedAt.Remove(segment.Id);
                ForgetGaps(segment);
                foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                    if (end.Segments.Count == 0)
                        _nodes.Remove(end.Id);
            }

        _tileSegments.Remove(tile);
        _bridgesMade.Remove(tile);
        _besideFound.Remove(tile);
        _loadedTiles.Remove(tile);
    }

    // --- Saving. ---

    /// The tiles given read if they weren't, then saved, and the next ids with them.
    private void SaveTiles(IEnumerable<Tile> tiles)
    {
        var list = tiles.ToList();
        foreach (var tile in list)
            EnsureLoaded(tile);
        foreach (var tile in list)
        {
            SaveTile(tile);
            SaveJunctions(tile);
            SaveSignals(tile);
            SaveObjects(tile);
        }

        Write(IdsFile, string.Create(CultureInfo.InvariantCulture,
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<NextIds NextNode=\"{_nextNodeId}\" NextSegment=\"{_nextSegmentId}\" NextJunction=\"{_nextJunctionId}\" NextSignal=\"{_nextSignalId}\" NextObject=\"{_nextObjectId}\" />\r\n"));
    }

    /// A tile's file written again with the segments in it and their nodes, in the background: what's written copied now (the nodes and
    /// segments change as the track's edited), its text made as it's written.
    private void SaveTile(Tile tile)
    {
        if (_unreadable.Contains(tile))
            return;
        var c = CultureInfo.InvariantCulture;
        var segments = (_tileSegments.TryGetValue(tile, out var set) ? set : []).OrderBy(s => s.Id).ToList();
        if (segments.Count == 0 && !_files.ContainsKey(tile))
            return;
        var nodes = segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().OrderBy(n => n.Id)
            .Select(n => (n.Id, n.X, n.Y, n.Z, n.Made, n.Kind, n.CircuitJoint, n.Held, n.BufferStop, n.Closed)).ToList();
        var pieces = segments.Select(s => (s.Id, From: s.From.Id, To: s.To.Id, s.TrackType, s.SpeedLimit, s.Name, s.Number, s.RuleSet, Middle: s.Part.Curve ? s.Part.At(0.5) : ((double X, double Z)?)null,
                Spiral: s.Part.Spiral ? s.Part : null, Ride: new SegmentRide(s.Cant, s.Rail, s.Ties, s.Look), s.Building, s.Paved, s.Bedded))
            .ToList();
        var region = RegionOf(tile);
        string Text()
        {
            var text = new StringBuilder();
            text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<TrackDatabase Region=\"{System.Security.SecurityElement.Escape(region)}\" Tile=\"{TileFiles.NameOf(tile)}\" Version=\"2\">\r\n\r\n");
            text.Append("  <TrackDatabase.Nodes>\r\n");
            foreach (var n in nodes)
                text.Append(c, $"    <Node Id=\"{n.Id}\" Position=\"{n.X:0.000} {n.Y:0.000} {-n.Z:0.000}\"{(n.Made ? $" Kind=\"{n.Kind}\"" : "")}{(n.CircuitJoint ? " CircuitJoint=\"true\"" : "")}{(n.Held ? " Held=\"true\"" : "")}{(n.BufferStop ? " BufferStop=\"true\"" : "")}{(n.Closed ? " Closed=\"true\"" : "")} />\r\n");
            text.Append("  </TrackDatabase.Nodes>\r\n\r\n");
            text.Append("  <TrackDatabase.Segments>\r\n");
            foreach (var s in pieces)
            {
                text.Append(c, $"    <Segment Id=\"{s.Id}\" From=\"{s.From}\" To=\"{s.To}\" TrackType=\"{s.TrackType}\"");
                if (s.Middle is { } m)
                    text.Append(c, $" MidPoint=\"{m.X:0.000} {-m.Z:0.000}\"");
                if (s.SpeedLimit is { } limit)
                    text.Append(c, $" SpeedLimit=\"{limit:0.##}\"");
                if (s.Name is { } name)
                    text.Append($" Name=\"{System.Security.SecurityElement.Escape(name)}\"");
                if (s.Number is { } number)
                    text.Append($" Number=\"{System.Security.SecurityElement.Escape(number)}\"");
                if (s.RuleSet is { } rules)
                    text.Append($" RuleSet=\"{System.Security.SecurityElement.Escape(rules)}\"");
                if (s.Spiral is { } spiral && spiral.StartDirection() is var (wx, wz))
                    text.Append(c, $" Spiral=\"{wx:0.000000} {-wz:0.000000} {-spiral.K0:0.00000000} {-spiral.K1:0.00000000} {spiral.SpiralLength:0.000}\"");
                if (s.Ride.Cant is { } cant)
                    text.Append(c, $" Cant=\"{cant:0.##}\"");
                if (s.Ride.Rail is { } rail)
                    text.Append($" Rail=\"{rail}\"");
                if (s.Ride.Ties is { } ties)
                    text.Append($" Ties=\"{ties}\"");
                if (s.Ride.Look is { } look)
                {
                    foreach (var (attribute, value) in (ReadOnlySpan<(string, string?)>)[("Ballast", look.Ballast), ("TieMaterials", look.Ties),
                        ("PlateMaterials", look.Plates), ("RailMaterials", look.Rail), ("Oil", look.Oil?.ToString()), ("OilMat", look.Mat?.ToString())])
                        if (value is not null)
                            text.Append($" {attribute}=\"{System.Security.SecurityElement.Escape(value)}\"");
                }
                if (s.Building != 0)
                    text.Append(c, $" Building=\"{s.Building}\"");
                if (s.Bedded)
                    text.Append(" Bedded=\"true\"");
                if (s.Paved != Paving.None)
                    text.Append($" Paved=\"{s.Paved}\"");
                text.Append(" />\r\n");
            }

            text.Append("  </TrackDatabase.Segments>\r\n\r\n");
            text.Append("</TrackDatabase>\r\n");
            return text.ToString();
        }

        var file = FileOf(tile);
        _files[tile] = file;
        _loadedTiles.Add(tile);
        _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
        Write(file, Text, tile);
    }

    /// A file written in the background (after what's written before it): to a file beside it, then put in its place; the tile it's
    /// for, if it's one, marked written when it's done.
    private void Write(string file, string content, Tile? tile = null) => Write(file, () => content, tile);

    /// A file written in the background as Write, its text made there (from what was copied for it: nothing it reads may change).
    private void Write(string file, Func<string> content, Tile? tile = null) =>
        _io = _io.ContinueWith(previous =>
        {
            try
            {
                Files.ReplaceText(file, content());
            }
            finally
            {
                if (tile is { } t && _writing.AddOrUpdate(t, 0, (_, n) => n - 1) <= 0)
                    _writing.TryRemove(t, out _);
            }
        }, TaskScheduler.Default);

    // --- Changing the track. ---

    /// A change begun: what's added, taken away and moved from now on is kept in it.
    public void Begin() => _change = new TrackChange();

    /// The change finished and the tiles it touched saved; the change, or null if it changed nothing.
    public TrackChange? End()
    {
        if (_change is { } making)
        {
            CheckJunctions(making);
            CheckSignals(making);
            FollowTrack(making);
            HeadsAround(making);
        }
        var change = _change;
        _change = null;
        if (change is null || change.Empty)
            return null;
        SaveTiles(change.Tiles());
        return change;
    }

    /// The change being made given up: all of it put back as it was, nothing saved.
    public void Abandon()
    {
        if (_change is { } change)
            Revert(change);
        _change = null;
    }

    public TrackNode NewNode(double x, double y, double z)
    {
        var node = new TrackNode { Id = _nextNodeId++, X = x, Y = y, Z = z };
        _nodes[node.Id] = node;
        _change?.AddedNodes.Add(node);
        return node;
    }

    public void AddSegment(TrackSegment segment)
    {
        Attach(segment);
        _change?.Added.Add(segment);
    }

    public void RemoveSegment(TrackSegment segment)
    {
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
    }

    public void RemoveNode(TrackNode node)
    {
        _nodes.Remove(node.Id);
        if (_change is { } change && !change.AddedNodes.Remove(node))
            change.RemovedNodes.Add(node);
    }

    /// A node moved, as part of the change being made (not one at a building's own track: it's where the building has it).
    public void MoveNode(TrackNode node, double x, double y, double z)
    {
        if (!AtBuilding(node))
            PutNode(node, x, y, z);
    }

    private void PutNode(TrackNode node, double x, double y, double z)
    {
        if (_change is { } change)
            change.Moved[node] = (change.Moved.TryGetValue(node, out var known) ? known.Before : (node.X, node.Y, node.Z), (x, y, z));
        TouchNode(node);
        (node.X, node.Y, node.Z) = (x, y, z);
        TouchNode(node);
        Bump();
    }

    /// A node's height held as set by hand (or let go), at a height, as part of the change being made (not one at a building's own
    /// track: it's at the building's).
    public void HoldNode(TrackNode node, bool held, double y)
    {
        if (!AtBuilding(node))
            Hold(node, held, y);
    }

    private void Hold(TrackNode node, bool held, double y)
    {
        if (node.Held != held)
        {
            if (_change is { } change)
                change.Holds[node] = (change.Holds.TryGetValue(node, out var known) ? known.Before : node.Held, held);
            node.Held = held;
        }

        PutNode(node, node.X, y, node.Z);
    }

    /// Whether a buffer stop can stand at a node: a free end, placed (not where track's cut at a tile's edge, its far side not read).
    public static bool TakesBufferStop(TrackNode node) => TakesTrack(node) && node.Kind == NodeKind.Placed;

    /// Whether the track ends for good at a node, out in the open: a free end, placed, not at a turntable's rim or a building's stop.
    public bool EndsAt(TrackNode node) => TakesBufferStop(node) && TableAt(node) is null;

    /// A buffer stop put at a node (a free end) or taken off it, as part of the change being made.
    public void SetBufferStop(TrackNode node, bool stop)
    {
        if (node.BufferStop == stop)
            return;
        if (_change is { } change)
            change.BufferStops[node] = (change.BufferStops.TryGetValue(node, out var known) ? known.Before : node.BufferStop, stop);
        node.BufferStop = stop;
        TouchNode(node);
        Bump();
    }

    /// Parts one after another laid as segments of a kind of track: each split where it crosses a tile's edge (a tile-edge node
    /// there), from a node (or a new one where the first starts), through a new node between each, to a node (or a new one where the
    /// last ends), new nodes at the height given, with a speed limit, a name and signal rules (or none). Where a part's marked inner, the node after it is a joint.
    /// The segments laid, in order.
    public List<TrackSegment> LayChain(Func<double, double, double> heightAt, List<TrackPart> parts, TrackNode? from, TrackNode? to, string trackType,
        bool[]? inner = null, double? speedLimit = null, string? name = null, string? ruleSet = null, string? number = null)
    {
        var laid = new List<TrackSegment>();
        var pieces = new List<(TrackPart Part, NodeKind After)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var split = TrackGeometry.SplitAtTiles(parts[i]);
            for (var k = 0; k < split.Count; k++)
                pieces.Add((split[k], k < split.Count - 1 ? NodeKind.TileEdge
                    : inner is not null && i < inner.Length && inner[i] ? NodeKind.CurveJoint : NodeKind.Placed));
        }

        if (pieces.Count == 0)
            return laid;
        TrackNode Make((double X, double Z) p) => NewNode(p.X, heightAt(p.X, p.Z), p.Z);
        var at = from ?? Make(pieces[0].Part.From);
        for (var k = 0; k < pieces.Count; k++)
        {
            var part = pieces[k].Part;
            var next = k == pieces.Count - 1 && to is not null ? to : Make(part.To);
            if (next.Kind == NodeKind.Placed && next != to)
                next.Kind = pieces[k].After;
            // (The ends exactly on the nodes.)
            part = part.Bends ? part with { From = (at.X, at.Z), To = (next.X, next.Z) } : TrackPart.Straight((at.X, at.Z), (next.X, next.Z));
            var segment = new TrackSegment
            {
                Id = _nextSegmentId++, From = at, To = next, Part = part, TrackType = trackType, Tile = Tiles.Under(part.At(0.5)),
                SpeedLimit = speedLimit, Name = name, RuleSet = ruleSet, Number = number,
            };
            AddSegment(segment);
            laid.Add(segment);
            at = next;
        }

        return laid;
    }

    /// A segment's speed limit set (or taken off), as part of the change being made. Nothing's shaped by it: only its file's saved.
    public void SetSpeedLimit(TrackSegment segment, double? limit)
    {
        if (segment.SpeedLimit == limit)
            return;
        if (_change is { } change)
            change.Speeds[segment] = (change.Speeds.TryGetValue(segment, out var known) ? known.Before : segment.SpeedLimit, limit);
        segment.SpeedLimit = limit;
    }

    /// A segment's name set (or taken off), as part of the change being made. Nothing's shaped by it: only its file's saved.
    public void SetName(TrackSegment segment, string? name)
    {
        if (segment.Name == name)
            return;
        if (_change is { } change)
            change.Names[segment] = (change.Names.TryGetValue(segment, out var known) ? known.Before : segment.Name, name);
        segment.Name = name;
        NameVersion++;
    }

    /// A segment's track number set (or taken off), as part of the change being made. Nothing's shaped by it: only its file's saved.
    public void SetNumber(TrackSegment segment, string? number)
    {
        if (segment.Number == number)
            return;
        if (_change is { } change)
            change.Numbers[segment] = (change.Numbers.TryGetValue(segment, out var known) ? known.Before : segment.Number, number);
        segment.Number = number;
        NameVersion++;
    }

    /// A segment's signal rules set (or taken off), as part of the change being made. Nothing's shaped by it: only its file's saved.
    public void SetRuleSet(TrackSegment segment, string? ruleSet)
    {
        if (segment.RuleSet == ruleSet)
            return;
        if (_change is { } change)
            change.RuleSets[segment] = (change.RuleSets.TryGetValue(segment, out var known) ? known.Before : segment.RuleSet, ruleSet);
        segment.RuleSet = ruleSet;
        Bump();
    }

    /// How a segment's built set (its cant, rail and ties, and what it's made of; each none for its default), as part of the change being made. Its cant and
    /// ties change its track's mesh: only its own tile's made again.
    public void SetRide(TrackSegment segment, SegmentRide ride)
    {
        var was = new SegmentRide(segment.Cant, segment.Rail, segment.Ties, segment.Look);
        if (was == ride)
            return;
        if (_change is { } change)
            change.Rides[segment] = (change.Rides.TryGetValue(segment, out var known) ? known.Before : was, ride);
        (segment.Cant, segment.Rail, segment.Ties, segment.Look) = (ride.Cant, ride.Rail, ride.Ties, ride.Look?.OrNone);
        Changed.Touch(segment.Tile);
        Bump();
    }

    /// A segment's track type set (Main, Branch, Siding, Controlled Yard, Yard, Industry), as part of the change being made. Its rail's look follows it
    /// (only its own tile's made again); its circuit too (Yard track's on none) and the heads of the signals round it (HeadsAround).
    public void SetTrackType(TrackSegment segment, string type)
    {
        if (segment.TrackType == type)
            return;
        if (_change is { } change)
            change.Types[segment] = (change.Types.TryGetValue(segment, out var known) ? known.Before : segment.TrackType, type);
        segment.TrackType = type;
        Changed.Touch(segment.Tile);
        Bump();
    }

    /// A change undone, and the tiles it touched saved.
    public void Undo(TrackChange change)
    {
        Revert(change);
        SaveTiles(change.Tiles());
    }

    /// A change put back as it was.
    private void Revert(TrackChange change)
    {
        Changed.Touch(change.Tiles());
        foreach (var node in change.Moved.Keys)
            Changed.Touch(Tiles.Under((node.X, node.Z)));
        foreach (var (node, (before, _)) in change.Joints)
            node.CircuitJoint = before;
        foreach (var (node, (before, _)) in change.Holds)
            node.Held = before;
        foreach (var (node, (before, _)) in change.BufferStops)
            node.BufferStop = before;
        foreach (var (segment, (before, _)) in change.Speeds)
            segment.SpeedLimit = before;
        foreach (var (segment, (before, _)) in change.Names)
            segment.Name = before;
        foreach (var (segment, (before, _)) in change.Numbers)
            segment.Number = before;
        foreach (var (segment, (before, _)) in change.RuleSets)
            segment.RuleSet = before;
        foreach (var (segment, (before, _)) in change.Rides)
            (segment.Cant, segment.Rail, segment.Ties, segment.Look) = (before.Cant, before.Rail, before.Ties, before.Look);
        foreach (var (segment, (before, _)) in change.Pavings)
            Pave(segment, before);
        foreach (var (segment, (before, _)) in change.Types)
        {
            segment.TrackType = before;
            Changed.Touch(segment.Tile);
        }
        foreach (var routeObject in change.AddedObjects)
            DetachObject(routeObject);
        foreach (var signal in change.AddedSignals)
            DetachSignal(signal);
        foreach (var junction in change.AddedJunctions)
            DetachJunction(junction);
        foreach (var (node, (before, _)) in change.Moved)
            (node.X, node.Y, node.Z) = before;
        foreach (var segment in change.Added)
            Detach(segment);
        foreach (var node in change.AddedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.RemovedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Removed)
            Attach(segment);
        foreach (var junction in change.RemovedJunctions)
            AttachJunction(junction);
        foreach (var signal in change.RemovedSignals)
            AttachSignal(signal);
        foreach (var routeObject in change.RemovedObjects)
            AttachObject(routeObject);
        Bump();
    }

    /// A change undone made again, and the tiles it touched saved.
    public void Redo(TrackChange change)
    {
        foreach (var segment in change.Removed)
            Detach(segment);
        foreach (var node in change.RemovedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.AddedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Added)
            Attach(segment);
        foreach (var (node, (_, after)) in change.Moved)
            (node.X, node.Y, node.Z) = after;
        foreach (var junction in change.RemovedJunctions)
            DetachJunction(junction);
        foreach (var junction in change.AddedJunctions)
            AttachJunction(junction);
        foreach (var signal in change.RemovedSignals)
            DetachSignal(signal);
        foreach (var signal in change.AddedSignals)
            AttachSignal(signal);
        foreach (var routeObject in change.RemovedObjects)
            DetachObject(routeObject);
        foreach (var routeObject in change.AddedObjects)
            AttachObject(routeObject);
        foreach (var (node, (_, after)) in change.Joints)
            node.CircuitJoint = after;
        foreach (var (node, (_, after)) in change.Holds)
            node.Held = after;
        foreach (var (node, (_, after)) in change.BufferStops)
            node.BufferStop = after;
        foreach (var (segment, (_, after)) in change.Speeds)
            segment.SpeedLimit = after;
        foreach (var (segment, (_, after)) in change.Names)
            segment.Name = after;
        foreach (var (segment, (_, after)) in change.Numbers)
            segment.Number = after;
        foreach (var (segment, (_, after)) in change.RuleSets)
            segment.RuleSet = after;
        foreach (var (segment, (_, after)) in change.Rides)
            (segment.Cant, segment.Rail, segment.Ties, segment.Look) = (after.Cant, after.Rail, after.Ties, after.Look?.OrNone);
        foreach (var (segment, (_, after)) in change.Pavings)
            Pave(segment, after);
        foreach (var (segment, (_, after)) in change.Types)
        {
            segment.TrackType = after;
            Changed.Touch(segment.Tile);
        }
        Bump();
        Changed.Touch(change.Tiles());
        foreach (var node in change.Moved.Keys)
            Changed.Touch(Tiles.Under((node.X, node.Z)));
        SaveTiles(change.Tiles());
    }

    private void Attach(TrackSegment segment)
    {
        Bump();
        Changed.Touch(segment.Tile);
        _segments[segment.Id] = segment;
        if (segment.Paved != Paving.None)
            _paved.Add(segment.Id);
        if (!_tileSegments.TryGetValue(segment.Tile, out var inTile))
            _tileSegments[segment.Tile] = inTile = [];
        inTile.Add(segment);
        segment.From.Segments.Add(segment);
        segment.To.Segments.Add(segment);
        TouchJoined(segment, 2);
        segment.Leg = IsLeg(segment);
    }

    private void Detach(TrackSegment segment)
    {
        Bump();
        Changed.Touch(segment.Tile);
        _segments.Remove(segment.Id);
        _paved.Remove(segment.Id);
        if (_tileSegments.TryGetValue(segment.Tile, out var inTile))
            inTile.Remove(segment);
        segment.From.Segments.Remove(segment);
        segment.To.Segments.Remove(segment);
        TouchJoined(segment, 1);
    }

    /// The tiles of the track a segment's just been joined to (now two at a node) or taken from (now one): that track's end there is no
    /// longer open, or is now (EndsAt), so it's drawn again too.
    private void TouchJoined(TrackSegment segment, int now)
    {
        foreach (var node in (TrackNode[])[segment.From, segment.To])
            if (node.Kind == NodeKind.Placed && node.Segments.Count == now)
                foreach (var other in node.Segments)
                    if (other.Tile != segment.Tile)
                        Changed.Touch(other.Tile);
    }
}
