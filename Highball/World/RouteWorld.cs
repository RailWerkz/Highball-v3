using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;

namespace Highball.World;

/// A route as it's drawn, the editor's and the game's alike: its track (TrackNetwork) and roads (RoadNetwork) streamed round the
/// camera, its ground (Terrain) opened from the tiles' index, and what's worked out from them built a tile at a time as they come in
/// and change (WorldRenderer draws it): the track and its junctions' own track, its bridges, the lights, poles, signs, buildings and
/// signals (RouteWorld.TrackMeshes), the grade crossings and the roads (RouteWorld.Roads).
///
/// Editing, it also keeps what's saved in step with the route as it's changed: the track graded (RouteWorld.Grading), the ground under
/// it shaped and the guides baked again (RouteWorld.Trackbed). Not editing (the game), it draws the route as it was saved and writes
/// nothing. Not drawn at all (a server: Open, drawn false), only its ground's opened and its track read round the trains and the players
/// (UpdateServer).
public sealed partial class RouteWorld : IDisposable
{
    public RouteWorld(string folder, bool editing)
    {
        Editing = editing;
        SetOf = LaidSet;
        Regions = Regions.Load(folder);
        Track = new TrackNetwork(folder, Regions);
        (_crossingWatch, _roadSignWatch, _signalWatch, _objectWatch) = (Track.Changed.Listen(), Track.Changed.Listen(), Track.Changed.Listen(), Track.Changed.Listen());
        _gateTrackWatch = Track.Changed.Listen();
        _padWatch = Track.PadsChanged.Listen();
        (_trackbedTileWatch, _meshTileWatch, _deckTrackWatch, _pavedWatch) = (Track.Changed.Listen(), Track.Changed.Listen(), Track.Changed.Listen(), Track.Changed.Listen());
        Track.Open();
        Roads = new RoadNetwork(folder, Regions);
        (_crossingRoadWatch, _roadWatch, _bridgeRoadWatch, _deckRoadWatch) = (Roads.Changed.Listen(), Roads.Changed.Listen(), Roads.Changed.Listen(), Roads.Changed.Listen());
        Track.RoadsUnder = Roads;
        Roads.Open();
        Walls = new WallNetwork(folder, Regions);
        Walls.Open();
        Fences = new FenceNetwork(folder, Regions);
        Fences.Open();
        Outlines = new OutlineNetwork(folder, Regions);
        Outlines.Open();
    }

    public bool Editing { get; }
    public Regions Regions { get; }
    public TrackNetwork Track { get; }
    public RoadNetwork Roads { get; }
    public WallNetwork Walls { get; }
    public FenceNetwork Fences { get; }

    /// Its bridges laid by outline.
    public OutlineNetwork Outlines { get; }

    /// The roads' bridges, worked out from its track and roads.
    public RoadBridges RoadBridges => field ??= new RoadBridges(Track, Roads);

    /// What draws it, made by Open (none, not drawn); its ground and lighting (drawn), once the ground's open.
    public WorldRenderer? Renderer { get; private set; }
    public Terrain? Terrain { get; private set; }
    public Lighting? Lighting { get; private set; }
    private Task<TerrainSource>? _opening;

    /// What's still being got ready round the camera: the ground's patches being built, the track's and the roads' tiles being read,
    /// the kinds of plant still loading and the painted tiles still being packed (not drawn, the track's only; none: the ground's not open yet).
    public int? Preparing => Terrain is not { } terrain ? null : Renderer is null ? Track.Reading : terrain.Building + Track.Reading + Roads.Reading + Renderer.PlantsLoading + Renderer.PaintPacking;

    /// Everything round the camera ready to be seen: the ground open and its patches built, the track and the roads read round it (not
    /// drawn: the ground open and the track read).
    public bool Ready => Terrain is { } terrain && (Renderer is not null ? terrain.Settled && Roads.Streamed : true) && Track.Streamed && Preparing == 0;

    /// How far the world reaches from the camera this frame (the View distance setting, past its height above the ground).
    public double ViewLimit { get; private set; } = double.MaxValue;

    /// Which route each turnout's set to (0 straight, 1 reverse), by its junction's id: as it's laid, editing; the game's trains' own
    /// (Railway.SetOf, as they and the player throw them).
    public Func<int, int> SetOf { get; set; }

    private int LaidSet(int junction) => Track.Junctions.TryGetValue(junction, out var j) ? j.Set : 0;

    /// What each signal shows (the interlocking's: Sim.Interlocking.Show), and a count that changes whenever any of them might show
    /// something else; none, every signal at stop.
    public Func<TrackSignal, SignalShow>? ShowOf { get; set; }
    public Func<int>? ShowsVersion { get; set; }

    /// The world made ready to draw (or, not drawn, only to run trains on): its renderer made and its ground opened (the tiles known from
    /// the index; nothing's read until the camera's near it), or, open already, told of the tiles downloaded since.
    public void Open(bool drawn = true)
    {
        if (drawn)
            Renderer ??= new WorldRenderer();
        if (Terrain is null)
            _opening ??= TerrainSource.Open(TileFiles.Known());
        else
            GradeToGround(Terrain.Source.Know(TileFiles.Known()));
    }

    /// Once a frame, first: the ground taken in (its lighting with it) if it's opened since; its source then, to put the camera over.
    public TerrainSource? TakeOpened()
    {
        if (Terrain is not null || _opening is not { IsCompleted: true } opening)
            return null;
        _opening = null;
        if (!opening.IsCompletedSuccessfully)
        {
            Log.Warn($"Terrain: {opening.Exception?.GetBaseException().Message}");
            return null;
        }

        var source = opening.Result;
        Terrain = new Terrain(source);
        Track.UseStreamer(source.Streamer);
        Roads.UseStreamer(source.Streamer);
        Track.GroundWhole = (x, z) => source.FromRoute((x, z)) is var (wx, wz) && source.GroundLoaded(wx, wz);
        Track.WaterAt = (x, z) => source.FromRoute((x, z)) is var (wx, wz) && source.WaterAt(wx, wz);
        Track.OsmTunnelAt = OsmTunnelAt;
        var (lat, lon) = Tiles.Inverse((source.Origin.I + 0.5) * Tiles.Size, (source.Origin.J + 0.5) * Tiles.Size);
        LocalTime.UseRoute(lat, lon);
        Lighting = Renderer is null ? null : new Lighting(Renderer, lat, lon, Tiles.Convergence(lon));
        return source;
    }

    /// Once a frame (so many seconds on from the last), the camera moved: how far the world reaches set (wholly faded into the haze there,
    /// and nothing drawn past it); the track and the roads streamed round the camera, as far as the view reaches and a tile more, holding
    /// the tiles the editor still needs (held, heldRoads) and round the trains (the tiles under them); what's worked out from them brought
    /// up to date; and the turnouts eased towards the routes they're set to.
    public void Update(Camera camera, float seconds, Func<HashSet<Tile>>? held = null, Func<HashSet<Tile>>? heldRoads = null, IReadOnlyCollection<Tile>? trains = null)
    {
        if (Terrain is not { } terrain || Renderer is not { } renderer)
            return;
        var source = terrain.Source;
        var (east, south) = source.ToRoute(camera.X, camera.Z);
        var (lat, lon) = Tiles.Inverse(east, -south);
        Lighting?.Over(lat, lon);
        var above = Math.Max(0.0, camera.Y - source.HeightAt(camera.X, camera.Z));
        ViewLimit = Settings.Current.ViewDistance + above;
        renderer.Sky.SetViewLimit((float)ViewLimit);
        terrain.ViewLimit = ViewLimit;

        var reach = (int)Math.Ceiling(Math.Min(ViewLimit, 200000.0) / Tiles.Size) + 1;
        var centre = Tiles.Under(source.ToRoute(camera.X, camera.Z));
        (_centre, _reach) = (centre, reach);
        using (MainSteps.Streaming.Begin())
        {
            Track.Stream(centre, reach, held ?? NoneHeld, trains);
            Roads.Stream(centre, reach, heldRoads ?? NoneHeld);
            Walls.Stream(centre, reach);
            Fences.Stream(centre, reach, round: trains);
            Outlines.Stream(centre, reach, true);
        }

        using (MainSteps.Bridges.Begin())
            UpdateDecks();

        if (Editing)
        {
            using (MainSteps.Grading.Begin())
                UpdateGrading(source, centre);
            using (MainSteps.Trackbed.Begin())
                UpdateTrackbed(source);
            using (MainSteps.Guides.Begin())
                RebakeGuides(source);
        }

        using (MainSteps.Bridges.Begin())
            LookAtBridges(source);
        using (MainSteps.TrackMeshes.Begin())
            UpdateTrackMeshes(source);
        using (MainSteps.Crossings.Begin())
            UpdateCrossings(source);
        using (MainSteps.Roads.Begin())
            UpdateRoads(source);
        UpdateWalls(source, renderer);
        UpdateFences(source, renderer, east, south, seconds);
        renderer.Buildings.Loose.Update(source, Track, east, south);
        using (MainSteps.Bridges.Begin())
            BuildDecks(source, renderer);
        renderer.Switches.Update(seconds, SetOf);
    }

    private static HashSet<Tile> NoneHeld() => [];

    /// Once a frame, not drawn (a server's): the track read round the tiles given (the trains', the players') and nowhere else.
    public void UpdateServer(IReadOnlyCollection<Tile> around)
    {
        if (Terrain is null)
            return;
        using (MainSteps.Streaming.Begin())
        {
            Track.Stream(default, -1, NoneHeld, around);
            Fences.Stream(default, -1, round: around);
        }
    }

    /// Once a frame, last (after anything that changed the ground): the lighting put on, and the ground's patches chosen round the
    /// camera.
    public void UpdateTerrain(Camera camera)
    {
        if (Terrain is not { } terrain)
            return;
        Lighting!.Apply();
        terrain.DetailFactor = Quality.TerrainDetail;
        var forward = camera.Forward;
        terrain.Facing = (forward.X, forward.Z);
        using (MainSteps.Terrain.Begin())
            terrain.Update(camera.X, camera.Y, camera.Z);
    }

    /// The world let go: waited on until the GPU's done with it.
    public void Dispose()
    {
        if (Renderer is null && Terrain is null)
            return;
        RailWerkz.Vulkan.Gpu.WaitIdle();
        Track.UseStreamer(null);
        Roads.UseStreamer(null);
        Terrain?.Dispose();
        Terrain?.Source.Dispose();
        Renderer?.Dispose();
        (Terrain, Renderer, Lighting, _opening) = (null, null, null, null);
        Sky.Shutdown();
        SunShadows.Shutdown();
        TerrainCover.Shutdown();
        TerrainImagery.Shutdown();
        LocalLights.Shutdown();
        MaterialTextures.Shutdown();
    }
}
