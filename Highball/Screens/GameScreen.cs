using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// How a game's played: alone, hosting others (the player's own game theirs to join), or joined to a host.
public enum GameRole { Alone, Host, Join }

/// Playing a route: the route as it was saved (RouteWorld, not editing: nothing worked out again, nothing written), drawn across the
/// whole window, flown round (FlyCamera) from over its middle tile or following the train driven (ChaseCamera), and its trains run
/// (Simulation) and drawn. Alone or hosting, the route's the one picked and the trains are run here; joined, the route's the host's
/// (once this player's copy is checked against it) and the trains are the host's snapshots (GameLink). F1 drives this player's train
/// (DriveHud), F2 makes up a train and puts it on the track (ConsistWindow), F3 works its engines (PowerWindow), F12 shows how it's
/// running (PerformanceOverlay), F11 the hardware (HardwareOverlay); the
/// pointer over a turnout's stand within SwitchReach outlines it, and a click throws it. Everything the player does to the trains is a
/// command, carried out by whoever runs them (GameLink.Send). Escape goes back.
public sealed class GameScreen(GameRole role, string route = "", string address = "", int port = Protocol.DefaultPort) : Screen
{
    private GameLink? _link;
    private RouteWorld? _world;
    private Simulation? _simulation;
    private readonly Camera _camera = new() { Pitch = -0.45f };
    private FlyCamera _fly = null!;
    private ChaseCamera _chase = null!;
    private bool _following;
    private int2 _size;
    private readonly PerformanceOverlay _overlay = new();
    private readonly HardwareOverlay _hardware = new();
    private readonly ConsistWindow _consist = new();
    private readonly DriveHud _drive = new();
    private readonly PowerWindow _power = new();
    private readonly List<VehiclePose> _poses = [];

    /// This player's controls as they've set them in the driving HUD, for the train they're driving (by its id); and what was last sent.
    private TrainControls _controls = new();
    private int _controlsFor = -1;
    private (int, int, double, double, bool, double, bool, Headlight, Headlight, bool) _sent;

    /// How high over the ground the camera starts, and how far from where the track's clicked a train's put on it (metres).
    private const double StartHeight = 300.0, PlaceReach = 15.0;

    /// How near the camera a turnout's stand can be thrown from (100 ft), how near the pointer's ray it has to pass (metres), and how
    /// high over its foot it's picked by.
    private const double SwitchReach = 30.48, StandPick = 0.8, StandMiddle = 0.5;

    /// How far over the lead car's railhead the camera looks at it (metres: about its middle).
    private const double LeadMiddle = 2.5;

    public override bool CapturesMouse => _following ? _chase.Looking : _fly.Looking;

    public override void Enter()
    {
        (_fly, _chase) = (new FlyCamera(_camera), new ChaseCamera(_camera));
        if (role == GameRole.Join)
        {
            _link = new ClientLink(address, port);
            return;
        }

        Open(route, remote: false);
        _link = role == GameRole.Host ? new HostLink(_simulation!, route, port) : new LocalLink(_simulation!);
    }

    /// The game opened on a route: its world, and its trains (a joined player's following the host's).
    private void Open(string name, bool remote)
    {
        TileFiles.Use(name);
        _world = new RouteWorld(TileFiles.RouteFolder, editing: false);
        _simulation = new Simulation(_world.Track, remote);
        var world = _world;
        _simulation.Ground = (x, z) =>
        {
            if (world.Terrain is not { } terrain)
                return double.NegativeInfinity;
            var (wx, wz) = terrain.Source.FromRoute((x, z));
            return terrain.Source.HeightAt(wx, wz);
        };
        _world.SetOf = _simulation.Railway.SetOf;
        _world.Open();
    }

    public override void Exit()
    {
        _link?.Dispose();
        _world?.Dispose();
        (_link, _world, _simulation) = (null, null, null);
    }

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            Game.Instance.Pop();
        _overlay.Update();
        _hardware.Update();
        _consist.Update();
        _drive.Update();
        _power.Update();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _size = new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y));
        var dt = ImGui.GetIO().DeltaTime;
        if (_link is not { } link)
            return;
        link.Update(dt);
        if (link is ClientLink client)
        {
            if (client.Ready && _world is null)
            {
                Open(client.Route!, remote: true);
                client.Attach(_simulation!);
            }

            if (client.TakeRefused() is { } why)
                _consist.Refused = why;
        }

        if (_world is { } world && _simulation is { } simulation && link.Status is null)
            Play(world, simulation, link, size, dt);
        else
        {
            draw.AddRectFilled(new float2(0f, 0f), size, Background);
            if (link.Status is { } status)
                Canvas.Text(draw, Medium, S(20f), size * 0.5f, Text, status, Align.Center);
        }

        _overlay.Draw(draw, size);
        _hardware.Draw(draw, size);
    }

    /// A frame of the game: the trains run (or the host's followed), the camera flown or following, the world brought up to date round
    /// it, the stand under the pointer outlined (and thrown on a click) or, waiting to place a train, the train put where the track's
    /// clicked; the trains drawn; the windows and their commands.
    private void Play(RouteWorld world, Simulation simulation, GameLink link, float2 size, float dt)
    {
        if (world.TakeOpened() is { } opened)
        {
            // (Over the middle of the tile the ground's opened round.)
            (_camera.X, _camera.Z) = (Tiles.Size * 0.5, -Tiles.Size * 0.5);
            _camera.Y = opened.HeightAt(_camera.X, _camera.Z) + StartHeight;
        }

        var driven = simulation.TrainOf(link.Player);
        if (world.Terrain is { } terrain)
        {
            simulation.Advance(dt);
            _poses.Clear();
            var lead = -1;
            foreach (var train in simulation.Trains)
            {
                if (train == driven)
                    lead = _poses.Count;
                TrainPoses.Add(train, simulation.Railway, simulation.Alpha, _poses);
            }

            Fly(terrain.Source, driven, lead);
            world.Update(_camera, dt, trains: simulation.Tiles());
            var looking = _following ? _chase.Looking : _fly.Looking;
            var pointing = !Keyboard.PointerBlocked && !looking;
            var hovered = pointing && !_consist.Placing ? StandUnderPointer(world, terrain.Source, size) : null;
            world.Renderer!.HoveredSwitch = hovered;
            if (pointing && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (_consist.Placing)
                    PlaceTrain(terrain.Source, simulation, link, size);
                else if (hovered is { } junction)
                    link.Send(new ThrowCommand(junction));
            }
            world.Renderer.Vehicles.Set(_poses);
            // (Each crossing's gates drawn between its last two steps, as the trains are; following a host, where they've been moved to.)
            var alpha = simulation.Remote ? 1.0 : simulation.Alpha;
            world.Renderer.Crossings.WarningOf = id => simulation.Crossings.Warnings.TryGetValue(id, out var warning)
                ? (warning.Lit, warning.Before + (warning.Gates - warning.Before) * alpha) : default;
            world.UpdateTerrain(_camera);
        }

        // (This player's controls: fresh for each train they put on; sent whenever they're changed.)
        if (driven?.Id != _controlsFor)
            (_controls, _controlsFor) = (new TrainControls(), driven?.Id ?? -1);
        _consist.Draw(size);
        _drive.Draw(size, driven, _controls, on =>
        {
            if (driven is not null)
                link.Send(new HandbrakesCommand(driven.Id, on));
        });
        var c = _controls;
        var now = (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch);
        if (driven is not null && now != _sent)
        {
            _sent = now;
            link.Send(new ControlsCommand(driven.Id, c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch));
        }

        _power.Draw(size, driven, command => link.Send(command));
    }

    /// The camera flown, or (Follow set in the driving HUD, with a train being driven) following the train's lead car (its pose, lead): a
    /// little over its body, its heading the way the train's front faces. Going back to flying takes up from where it's looking.
    private void Fly(TerrainSource source, Train? driven, int lead)
    {
        var follow = _drive.Follow && driven is not null && lead >= 0;
        if (follow != _following)
        {
            _following = follow;
            if (follow)
                _chase.Restart();
            else
                _fly.Look(_camera.Yaw, _camera.Pitch, _camera.Zoom, _fly.Speed);
        }

        if (!follow)
        {
            _fly.Update(!Keyboard.PointerBlocked, source);
            return;
        }

        var body = _poses[lead].Body;
        var (x, z) = source.FromRoute((body.At.X, body.At.Z));
        var front = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, body.Turn) * driven!.Cars[0].Facing;
        _chase.Update(!Keyboard.PointerBlocked, (x, body.At.Y + LeadMiddle, z), MathF.Atan2(front.X, -front.Z), source);
    }

    /// The junction whose stand the pointer's over, within SwitchReach of the camera: the stand whose middle passes nearest the ray from
    /// the camera through the pointer (within StandPick of it), the nearest along the ray of those that do.
    private int? StandUnderPointer(RouteWorld world, TerrainSource source, float2 size)
    {
        var (dx, dy, dz) = PointerRay(size);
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

    /// Which way the ray from the camera through the pointer goes (a unit vector).
    private (double X, double Y, double Z) PointerRay(float2 size)
    {
        var mouse = ImGui.GetIO().MousePos;
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var (u, v) = (mouse.X / size.X * 2f - 1f, 1f - mouse.Y / size.Y * 2f);
        var d = _camera.Forward + _camera.Right * (u * tanY * size.X / size.Y) + _camera.Up * (v * tanY);
        var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        return (d.X / length, d.Y / length, d.Z / length);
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

    public override bool GeneratesFrames => _world is { Terrain: not null, Renderer: not null } && _size.X > 0 && _size.Y > 0;

    /// The train made up asked to be put on the track nearest where the pointer's clicked the ground, its front facing the camera, in
    /// place of this player's last; placing done once it's asked for, why not shown if it can't be (still placing, to click again).
    private void PlaceTrain(TerrainSource source, Simulation simulation, GameLink link, float2 size)
    {
        var ray = PointerRay(size);
        if (source.RayToGround((_camera.X, _camera.Y, _camera.Z), ray, 20000.0) is not { } ground)
        {
            _consist.Refused = "That isn't on the ground";
            return;
        }

        // (Its front toward the camera: the way from the ground clicked to it, along the ground; straight down, back along the view.)
        var (tx, tz) = (_camera.X - ground.X, _camera.Z - ground.Z);
        var flat = Math.Sqrt(tx * tx + tz * tz);
        var heading = flat > 1e-6 ? (tx / flat, tz / flat) : (-(double)_camera.Forward.X, -(double)_camera.Forward.Z);
        if (simulation.Railway.Nearest(source.ToRoute(ground.X, ground.Z), heading, PlaceReach) is not var (leg, along))
        {
            _consist.Refused = "No track there";
            return;
        }

        _consist.Refused = link.Send(new PlaceCommand([.. _consist.Cars.Select(CarSpec.Of)], leg.Segment.Id, leg.Forward, along));
        _consist.Placing = _consist.Refused is not null;
    }
}
