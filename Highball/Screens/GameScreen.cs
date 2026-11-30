using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Playing a route: the route as it was saved (RouteWorld, not editing: nothing worked out again, nothing written), drawn across the
/// whole window, flown round (FlyCamera) from over its middle tile, and its trains run (Simulation) and drawn. F1 drives the train put
/// on last (DriveHud), F2 makes up a train and puts it on the track (ConsistWindow), F12 shows how it's running (PerformanceOverlay);
/// the pointer over a turnout's stand within SwitchReach outlines it, and a click throws it (as the trains have it: Railway). Escape
/// goes back.
public sealed class GameScreen(string route) : Screen
{
    private RouteWorld? _world;
    private Simulation? _simulation;
    private readonly Camera _camera = new() { Pitch = -0.45f };
    private FlyCamera? _fly;
    private int2 _size;
    private readonly PerformanceOverlay _overlay = new();
    private readonly ConsistWindow _consist = new();
    private readonly DriveHud _drive = new();
    private readonly List<VehiclePose> _poses = [];

    /// The train being driven: the one put on the track last.
    private Train? _driven;

    /// How high over the ground the camera starts, and how far from the middle of the view a train's put on the track (metres).
    private const double StartHeight = 300.0, PlaceReach = 60.0;

    /// How near the camera a turnout's stand can be thrown from (100 ft), how near the pointer's ray it has to pass (metres), and how
    /// high over its foot it's picked by.
    private const double SwitchReach = 30.48, StandPick = 0.8, StandMiddle = 0.5;

    public override bool CapturesMouse => _fly?.Looking ?? false;

    public override void Enter()
    {
        TileFiles.Use(route);
        _world = new RouteWorld(TileFiles.RouteFolder, editing: false);
        _simulation = new Simulation(_world.Track);
        _world.SetOf = _simulation.Railway.SetOf;
        _fly = new FlyCamera(_camera);
        _consist.Place = PlaceTrain;
        _world.Open();
    }

    public override void Exit()
    {
        _world?.Dispose();
        (_world, _simulation, _driven) = (null, null, null);
    }

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            Game.Instance.Pop();
        _overlay.Update();
        _consist.Update();
        _drive.Update();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _size = new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y));
        if (_world is not { } world || _fly is not { } fly || _simulation is not { } simulation)
            return;
        if (world.TakeOpened() is { } opened)
        {
            // (Over the middle of the tile the ground's opened round.)
            (_camera.X, _camera.Z) = (Tiles.Size * 0.5, -Tiles.Size * 0.5);
            _camera.Y = opened.HeightAt(_camera.X, _camera.Z) + StartHeight;
        }

        if (world.Terrain is { } terrain)
        {
            fly.Update(!Keyboard.PointerBlocked, terrain.Source);
            simulation.Advance(ImGui.GetIO().DeltaTime);
            world.Update(_camera, ImGui.GetIO().DeltaTime, trains: simulation.Tiles());
            var hovered = !Keyboard.PointerBlocked && !fly.Looking ? StandUnderPointer(world, terrain.Source, size) : null;
            world.Renderer!.HoveredSwitch = hovered;
            if (hovered is { } junction && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                simulation.Throw(junction);
            _poses.Clear();
            foreach (var train in simulation.Trains)
                TrainPoses.Add(train, simulation.Railway, simulation.Alpha, _poses);
            world.Renderer!.Vehicles.Set(_poses);
            world.UpdateTerrain(_camera);
        }
        else
            draw.AddRectFilled(new float2(0f, 0f), size, Background);

        _consist.Draw(size);
        _drive.Draw(size, _driven);
        _overlay.Draw(draw, size);
    }

    /// The junction whose stand the pointer's over, within SwitchReach of the camera: the stand whose middle passes nearest the ray from
    /// the camera through the pointer (within StandPick of it), the nearest along the ray of those that do.
    private int? StandUnderPointer(RouteWorld world, TerrainSource source, float2 size)
    {
        var mouse = ImGui.GetIO().MousePos;
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var (u, v) = (mouse.X / size.X * 2f - 1f, 1f - mouse.Y / size.Y * 2f);
        var d = _camera.Forward + _camera.Right * (u * tanY * size.X / size.Y) + _camera.Up * (v * tanY);
        var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        var (dx, dy, dz) = (d.X / length, d.Y / length, d.Z / length);
        (int Junction, double Along)? best = null;
        foreach (var (junction, (x, y, z)) in world.Renderer!.Switches.Stands())
        {
            var (wx, wz) = source.FromRoute((x, z));
            var (rx, ry, rz) = (wx - _camera.X, y + StandMiddle - _camera.Y, wz - _camera.Z);
            var along = rx * dx + ry * dy + rz * dz;
            if (along <= 0.0 || rx * rx + ry * ry + rz * rz > SwitchReach * SwitchReach)
                continue;
            var (ox, oy, oz) = (rx - dx * along, ry - dy * along, rz - dz * along);
            if (ox * ox + oy * oy + oz * oz <= StandPick * StandPick && (best is null || along < best.Value.Along))
                best = (junction, along);
        }

        return best?.Junction;
    }

    public override void RenderWorld(CommandBuffer cmd)
    {
        if (_world is { Terrain: { } terrain, Renderer: { } renderer } && _size.X > 0 && _size.Y > 0)
            renderer.Render(cmd, _size, _camera, terrain, guides: false);
    }

    public override void CompositeWorld(CommandBuffer cmd)
    {
        if (_world is { Terrain: not null, Renderer: { } renderer } && _size.X > 0 && _size.Y > 0)
            renderer.Composite(cmd, new int2(0, 0), _size);
    }

    /// The train made up put on the track nearest the ground at the middle of the view, facing the way the camera looks, in place of
    /// the one driven before; why not, if it can't be.
    private void PlaceTrain()
    {
        if (_world?.Terrain is not { } terrain || _simulation is not { } simulation)
            return;
        var source = terrain.Source;
        var forward = _camera.Forward;
        if (source.RayToGround((_camera.X, _camera.Y, _camera.Z), (forward.X, forward.Y, forward.Z), 20000.0) is not { } ground)
        {
            _consist.Refused = "The middle of the view isn't on the ground";
            return;
        }

        var heading = Math.Sqrt(forward.X * forward.X + forward.Z * forward.Z) is var flat and > 1e-6 ? (forward.X / flat, forward.Z / flat) : (0.0, -1.0);
        if (simulation.Railway.Nearest(source.ToRoute(ground.X, ground.Z), heading, PlaceReach) is not var (leg, along))
        {
            _consist.Refused = "No track near the middle of the view";
            return;
        }

        if (_driven is { } before)
            simulation.Remove(before);
        _driven = simulation.Place([.. _consist.Cars.Select(c => c.Copy())], leg, along);
        _consist.Refused = _driven is null ? "The track there isn't long enough for the train" : null;
    }
}
