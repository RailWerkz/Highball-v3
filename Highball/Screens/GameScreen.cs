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
/// (DriveHud), F2 makes up a train and puts it on the track (ConsistWindow), F12 shows how it's running (PerformanceOverlay); the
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
    private readonly ConsistWindow _consist = new();
    private readonly DriveHud _drive = new();
    private readonly List<VehiclePose> _poses = [];

    /// This player's controls as they've set them in the driving HUD, for the train they're driving (by its id); and what was last sent.
    private TrainControls _controls = new();
    private int _controlsFor = -1;
    private (int, int, double, double, bool, double, Headlight, Headlight, bool) _sent;

    /// How high over the ground the camera starts, and how far from the middle of the view a train's put on the track (metres).
    private const double StartHeight = 300.0, PlaceReach = 60.0;

    /// How near the camera a turnout's stand can be thrown from (100 ft), how near the pointer's ray it has to pass (metres), and how
    /// high over its foot it's picked by.
    private const double SwitchReach = 30.48, StandPick = 0.8, StandMiddle = 0.5;

    /// How far over the lead car's railhead the camera looks at it (metres: about its middle).
    private const double LeadMiddle = 2.5;

    public override bool CapturesMouse => _following ? _chase.Looking : _fly.Looking;

    public override void Enter()
    {
        (_fly, _chase) = (new FlyCamera(_camera), new ChaseCamera(_camera));
        _consist.Place = PlaceTrain;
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
        _consist.Update();
        _drive.Update();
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
    }

    /// A frame of the game: the trains run (or the host's followed), the camera flown or following, the world brought up to date round
    /// it, the stand under the pointer outlined (and thrown on a click), the trains drawn; the windows and their commands.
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
            var hovered = !Keyboard.PointerBlocked && !looking ? StandUnderPointer(world, terrain.Source, size) : null;
            world.Renderer!.HoveredSwitch = hovered;
            if (hovered is { } junction && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                link.Send(new ThrowCommand(junction));
            world.Renderer.Vehicles.Set(_poses);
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
        var now = (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Front, c.Rear, c.Ditch);
        if (driven is not null && now != _sent)
        {
            _sent = now;
            link.Send(new ControlsCommand(driven.Id, c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Front, c.Rear, c.Ditch));
        }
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

    /// The train made up asked to be put on the track nearest the ground at the middle of the view, facing the way the camera looks, in
    /// place of this player's last; why not, if it can't be.
    private void PlaceTrain()
    {
        if (_world?.Terrain is not { } terrain || _simulation is not { } simulation || _link is not { } link)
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

        _consist.Refused = link.Send(new PlaceCommand([.. _consist.Cars.Select(CarSpec.Of)], leg.Segment.Id, leg.Forward, along));
    }
}
