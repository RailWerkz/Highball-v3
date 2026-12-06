using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// How a game's played: alone, hosting others (the player's own game theirs to join), or joined to a host.
public enum GameRole { Alone, Host, Join }

/// Playing a route: the route as it was saved (RouteWorld, not editing: nothing worked out again, nothing written), drawn across the
/// whole window, flown round (FlyCamera) from over its middle tile or following the train driven (ChaseCamera), and its trains run
/// (Simulation) and drawn. Alone or hosting, the route's the one picked and the trains are run here; joined, the route's the host's
/// (once this player's copy is checked against it) and the trains are the host's snapshots (GameLink). F1 drives this player's train
/// (DriveHud), F2 makes up a train and puts it on the track (ConsistWindow; a train picked in the menu, already made up there), F8 its lead unit's lamps (LampsWindow), F9 how the game's connected (NetworkOverlay), F10 the day and the clouds
/// (SkyWindow), F12 shows how it's running (PerformanceOverlay), F11 the hardware (HardwareOverlay); the pointer over a turnout's stand within SwitchReach outlines it, and a click throws it; a click on a
/// vehicle selects it (outlined, its window open: VehicleWindow), a click on nothing lets it go; 1 follows it, 2 flies free, Page Up and
/// Page Down step through its train, T steps the tags over the vehicles (Keys). Everything the player does to the trains is a command,
/// carried out by whoever runs them (GameLink.Send). Till the world's ready it's under a loading screen (LoadingScreen); Escape asks
/// whether to go back (ExitConfirm).
public sealed class GameScreen(GameRole role, string route = "", string address = "", int port = Protocol.DefaultPort, SavedTrain? train = null) : Screen
{
    private GameLink? _link;
    private RouteWorld? _world;
    private Simulation? _simulation;
    private readonly Camera _camera = new() { Pitch = -0.45f };
    private FlyCamera _fly = null!;
    private ChaseCamera _chase = null!;
    private CabCamera _cab = null!;

    /// Whether the game's paused (alone only: Pause or P).
    private bool _paused;
    private readonly CabEyeWindow _eye = new();
    private int2 _size;
    private readonly PerformanceOverlay _overlay = new();
    private readonly HardwareOverlay _hardware = new();
    private readonly NetworkOverlay _network = new();
    private readonly ConsistWindow _consist = new();
    private readonly DriveHud _drive = new();
    private readonly Alerter _alerter = new();
    private readonly Ptc _ptc = new();
    private readonly CabReadings _readings = new();
    private readonly VehicleWindow _vehicle = new();
    private readonly CouplingWindow _couplingWindow = new();
    private readonly LampsWindow _lamps = new();
    private readonly SoundsWindow _soundsWindow = new();
    private readonly HornsWindow _hornsWindow = new();
    private readonly SkyWindow _sky = new();
    private readonly LoadingScreen _loading = new();
    private readonly ExitConfirm _confirm = new();
    private string? _routeName;
    private readonly List<VehiclePose> _poses = [];

    /// The locomotives' sounds, heard from the camera.
    private readonly TrainSounds _sounds = new();
    private readonly CouplerSounds _couplerSounds = new();
    private readonly AirSounds _airSounds = new();
    private readonly CrossingBells _crossingBells = new();
    private readonly TruckSounds _truckSounds = new();
    private readonly AmbienceSounds _ambience = new();

    /// The vehicle selected (its train's id, its place in it), if one is; and the car itself, so it's found again once its train's split
    /// or coupled to another (Remap).
    private (int Train, int Car)? _selected;
    private TrainCar? _selectedCar, _followedCar;

    /// The coupling selected: a car, and which of its own ends (its rear, or its front), if one is.
    private (TrainCar Car, bool Rear)? _coupling;

    /// How far from the camera a coupler can be clicked (metres: about 50 ft), and how near the pointer's ray must pass its head.
    private const double CouplerReach = 15.24, CouplerPick = 0.6;

    /// A vehicle's size as it's picked by, round its body's origin (metres: half its width, its height over the railhead).
    private const double PickHalfWidth = 1.7, PickHeight = 4.9;

    /// This player's controls as they've set them in the driving HUD, for the train they're driving (by its id); and what was last sent.
    private TrainControls _controls = new();
    private int _controlsFor = -1;

    /// Whether this player lets others work their trains, as last told (Settings.LetOthersWork; none, not yet).
    private bool? _permitSent;
    private (int, int, double, double, bool, double, bool, Headlight, Headlight, bool, bool, bool, bool) _sent;

    /// How high over the ground the camera starts, and how far from where the track's clicked a train's put on it (metres).
    private const double StartHeight = 300.0, PlaceReach = 15.0;

    /// How near the camera a turnout's stand can be thrown from (100 ft), how near the pointer's ray it has to pass (metres), and how
    /// high over its foot it's picked by.
    private const double SwitchReach = 30.48, StandPick = 0.8, StandMiddle = 0.5;

    /// How far over the lead car's railhead the camera looks at it (metres: about its middle).
    private const double LeadMiddle = 2.5;

    public override bool CapturesMouse => Looking;

    /// Whether the camera's being turned with the mouse, as its view has it.
    private bool Looking => _shown switch { View.Cab => _cab.Looking, View.Orbit => _chase.Looking, _ => _fly.Looking };

    public override void Enter()
    {
        (_fly, _chase, _cab) = (new FlyCamera(_camera), new ChaseCamera(_camera), new CabCamera(_camera));
        // (The train picked on the way in, made up in F2 to be put on.)
        if (train is not null)
            _consist.Open(train);
        if (role == GameRole.Join)
        {
            _link = new ClientLink(address, port);
            return;
        }

        (_world, _simulation) = Simulation.Open(route, remote: false);
        _link = role == GameRole.Host ? new HostLink(_simulation!, route, port) : new LocalLink(_simulation!);
    }

    public override void Exit()
    {
        if (_paused)
        {
            _paused = false;
            AudioEngine.PauseWorld(false);
        }

        _network.Exit();
        _sounds.Dispose();
        _couplerSounds.Dispose();
        _airSounds.Dispose();
        _crossingBells.Dispose();
        _truckSounds.Dispose();
        _ambience.Dispose();
        _alerter.Dispose();
        _link?.Dispose();
        _world?.Dispose();
        (_link, _world, _simulation) = (null, null, null);
    }

    public override void Update(float dt)
    {
        // (Escape asks whether to go back, or takes the question away; Delete while a train's being placed stops placing it, the
        // Consist Creator back.)
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            _confirm.Toggle();
        _confirm.Update();
        if (_confirm.Open || _loading.Holding)
            return;
        if (_consist.Placing && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            (_consist.Placing, _consist.Refused) = (false, null);
        // (Alone, Pause or P pauses the game: the trains held, the world's sounds held, the menus' music played till it's pressed again.)
        if (role == GameRole.Alone && !_loading.Holding && !Keyboard.KeysBlocked
            && (ImGui.IsKeyPressed(ImGuiKey.Pause, false) || ImGui.IsKeyPressed(ImGuiKey.P, false)))
        {
            _paused = !_paused;
            AudioEngine.PauseWorld(_paused);
            AudioEngine.PlayMusic(_paused ? MusicTrack.Paused : MusicTrack.None);
        }

        _overlay.Update();
        _hardware.Update();
        _network.Update(_link);
        _consist.Update();
        _drive.Update();
        _lamps.Update();
        _soundsWindow.Update();
        _hornsWindow.Update();
        _sky.Update();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _size = new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y));
        var dt = ImGui.GetIO().DeltaTime;
        if (_link is not { } link)
            return;
        if (_confirm.Open || _loading.Holding)
            Keyboard.Hold();
        // (The trains run on to now before the link's updated: a host's snapshots stamped with now, and those that came to a joined player
        // run on to the same now: HostClock.)
        if (_simulation is { } running && _world?.Terrain is not null && link.Status is null && !_paused)
            using (MainSteps.Simulation.Begin())
                running.Advance(dt);
        using (MainSteps.Network.Begin())
            link.Update(dt, Highball.App.Game.FrameStamp);
        if (link is ClientLink client)
        {
            if (client.Ready && _world is null)
            {
                (_world, _simulation) = Simulation.Open(client.Route!, remote: true);
                client.Attach(_simulation);
            }

            if (client.TakeRefused() is { } why)
                _consist.Refused = _vehicle.Notice = _couplingWindow.Notice = why;
        }

        if (_world is { } world && _simulation is { } simulation && link.Status is null)
            Play(world, simulation, link, size, dt);

        using (MainSteps.Windows.Begin())
        {
            _overlay.Draw(draw, size);
            _hardware.Draw(draw, size);
            _network.Draw(draw, size);
        }

        // (The route's name once it's known: joining, the host's address till then.)
        if (_routeName is null && (role != GameRole.Join || (link as ClientLink)?.Route is not null))
            _routeName = TileFiles.RouteName(role != GameRole.Join ? route : ((ClientLink)link).Route!);
        _loading.Draw(size, _routeName ?? address, link.Status, _world);
        _confirm.Draw(size, () => Game.Instance.Pop());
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
        Remap(simulation);
        if (RailWerkz.Core.Settings.Settings.Current.LetOthersWork != _permitSent && link.Player >= 0)
        {
            _permitSent = RailWerkz.Core.Settings.Settings.Current.LetOthersWork;
            link.Send(new PermitCommand(RailWerkz.Core.Settings.Settings.Current.LetOthersWork));
        }

        if (world.Terrain is { } terrain)
        {
            _poses.Clear();
            using (MainSteps.TrainsDrawn.Begin())
                foreach (var train in simulation.Trains)
                    TrainPoses.Add(train, simulation.Railway, Drawn(train, simulation, link), _poses);
            // (Each engine's readings, for its gauges: its cab's displays, its tank's fuel readout.)
            var readings = _readings.Fill(simulation.Trains, _paused ? 0.0 : dt, driven?.Id ?? -1, _alerter.Lit);
            for (var k = 0; k < _poses.Count; k++)
                if (readings.TryGetValue(_poses[k].Key, out var values))
                    _poses[k] = _poses[k] with { Readings = values };

            Keys(simulation);
            Fly(terrain.Source, simulation, driven);
            // (The PTC of the cab ridden in drawn afresh every PtcScreen.Redraw, and as soon as it's ridden in.)
            _ptcIn -= dt;
            if (_cabModel is var (ridden, _) && (ridden != _ptcFor || _ptcIn <= 0f)
                && simulation.Trains.FirstOrDefault(t => t.Id == ridden / TrainPoses.KeysPerTrain) is { } riddenTrain)
            {
                PtcScreen.Draw(world.Renderer!.Vehicles.Ptc.Draw(), simulation.Railway, riddenTrain, (int)(ridden % TrainPoses.KeysPerTrain), _ptc);
                (_ptcFor, _ptcIn) = (ridden, PtcScreen.Redraw);
            }
            // (The track read in round the trains, and, hosting, round every player; joined, where this player's looking told.)
            var tiles = simulation.Tiles();
            if (link is HostLink host)
                tiles.UnionWith(host.LookedAt);
            else if (link is ClientLink client)
                client.Look(Tiles.Under(terrain.Source.ToRoute(_camera.X, _camera.Z)));
            world.Update(_camera, dt, trains: tiles);
            Listen(dt);
            _sounds.Update(_poses, simulation, terrain.Source, (_camera.X, _camera.Y, _camera.Z), dt);
            _couplerSounds.Update(_poses, simulation, terrain.Source, (_camera.X, _camera.Y, _camera.Z), dt);
            _airSounds.Update(_poses, simulation, terrain.Source, (_camera.X, _camera.Y, _camera.Z), dt);
            _crossingBells.Update(simulation, terrain.Source, (_camera.X, _camera.Y, _camera.Z));
            _truckSounds.Update(_poses, simulation, terrain.Source, (_camera.X, _camera.Y, _camera.Z), dt);
            _ambience.Update(_shown != View.Cab, world.Renderer!.Sky.RealSunDirection, RailWerkz.Core.Settings.Settings.Current.SkyMonth, RailWerkz.Core.Settings.Settings.Current.SkyDay);
            var pointing = !Keyboard.PointerBlocked && !Looking;
            var hovered = pointing && !_consist.Placing ? StandUnderPointer(world, terrain.Source, size) : null;
            world.Renderer!.HoveredSwitch = hovered;
            world.Renderer.Ghost = _consist.Placing && pointing ? Ghost(terrain.Source, simulation, size) : null;
            if (pointing && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (_consist.Placing)
                    PlaceTrain(terrain.Source, simulation, link, size);
                else if (hovered is { } junction)
                    link.Send(new ThrowCommand(junction));
                else
                {
                    var vehicle = VehicleUnderPointer(terrain.Source, size);
                    var coupler = CouplerUnderPointer(terrain.Source, simulation, size);
                    if (coupler is { } head)
                        (_coupling, _selected) = ((head.Car, head.Rear), null);
                    else
                        (_coupling, _selected) = (null, vehicle?.Vehicle);
                }
            }

            // (The selected vehicle, and the one followed, let go once its train's gone; the one followed the last selected, kept once
            // the selection's let go.)
            if (_selected is var (trainId, _) && simulation.Trains.All(t => t.Id != trainId))
                _selected = null;
            if (_selected is { } picked)
                _followed = picked;
            else if (_followed is var (followedId, _) && simulation.Trains.All(t => t.Id != followedId))
                _followed = null;
            world.Renderer.SelectedVehicle = _selected is var (t, car) ? t * TrainPoses.KeysPerTrain + car : null;
            world.Renderer.SelectedCoupling = CouplingHeads(simulation);
            using (MainSteps.TrainsDrawn.Begin())
                {
                world.Renderer.Vehicles.Set(_poses);
                world.Renderer.Vehicles.Cab = _cabModel;
            }
            // (Each crossing's gates drawn between its last two steps, as the trains are; following a host, where they've been moved to.)
            var alpha = simulation.Remote ? 1.0 : simulation.Alpha;
            world.Renderer.Crossings.WarningOf = id => simulation.Crossings.Warnings.TryGetValue(id, out var warning)
                ? (warning.Lit, warning.Before + (warning.Gates - warning.Before) * alpha) : default;
            world.UpdateTerrain(_camera);
            DrawTags(terrain.Source, simulation, size);
            Compass.Draw(ImGui.GetBackgroundDrawList(), new float2(0f, 0f), size, Compass.Heading(_camera, terrain.Source));
        }

        // (This player's controls: each train they take as it's set (a new one's fresh); sent whenever they're changed.)
        if (driven?.Id != _controlsFor)
        {
            (_controls, _controlsFor) = (new TrainControls(), driven?.Id ?? -1);
            if (driven is not null)
                _controls.Set(driven.Controls);
            _sent = default;
        }
        using var windows = MainSteps.Windows.Begin();
        _consist.Draw(size, driven, _hardware.Bottom, MathF.Min(_drive.Top, _network.Top));
        _drive.Draw(size, driven, _controls, driven is null ? 0.0 : driven.GradeOf(Math.Max(driven.LeadUnit, 0), simulation.Railway));
        var c = _controls;
        // (Space blows the horn while it's held; B rings the bell or stops it. Typing, the horn's let go.)
        if (driven is not null)
        {
            c.Horn = !Keyboard.KeysBlocked && ImGui.IsKeyDown(ImGuiKey.Space);
            if (!Keyboard.KeysBlocked && ImGui.IsKeyPressed(ImGuiKey.B, false))
                c.Bell = !c.Bell;
        }

        // (The alerter (Settings.Alerter): X resets it; through its penalty the brakes and throttle sent are its, not the driver's.)
        _alerter.Update(_paused ? 0.0 : dt, driven, c, driven is not null && !Keyboard.KeysBlocked && ImGui.IsKeyPressed(ImGuiKey.X, false));
        // (PTC, where the engine driven has it: through its penalty the brakes and throttle sent are its.)
        _ptc.Update(_paused ? 0.0 : dt, simulation.Railway, driven, c);
        var (notch, automatic) = _alerter.Sent(c);
        (notch, automatic) = _ptc.Sent(notch, automatic);
        var now = (c.Reverser, notch, c.Dynamic, automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell);
        if (driven is not null && now != _sent)
        {
            _sent = now;
            link.Send(new ControlsCommand(driven.Id, c.Reverser, notch, c.Dynamic, automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell));
        }

        var selected = _selected is var (id, _) ? simulation.Trains.FirstOrDefault(t => t.Id == id) : null;
        // (A vehicle's card too tall for the room between F12's card and F10's window: F10 slides aside till it's let go. The card's put
        // where it'll be once F10's gone.)
        _sky.Aside = selected is not null && _vehicle.Height > MathF.Min(_drive.Top, _sky.Top) - _overlay.Bottom - S(32f);
        _vehicle.Draw(size, selected, _selected?.Car ?? -1, selected is not null && simulation.May(selected, link.Player), selected?.Driver == link.Player,
            selected is not null && selected.Owner == link.Player || selected is not null && simulation.Gone.Contains(selected.Owner),
            command => _vehicle.Notice = link.Send(command) ?? _vehicle.Notice, () => _selected = null,
            _overlay.Bottom, MathF.Min(_drive.Top, _sky.Aside ? float.MaxValue : _sky.Top));
        var (couplingTrain, couplingAt) = CouplingOf(simulation) is var (ct, cat) ? (ct, cat) : ((Train?)null, -2);
        _couplingWindow.Draw(size, couplingTrain, couplingAt, couplingTrain is not null && simulation.May(couplingTrain, link.Player),
            command => _couplingWindow.Notice = link.Send(command) ?? _couplingWindow.Notice, () => _coupling = null,
            _overlay.Bottom, MathF.Min(_drive.Top, _sky.Top));
        _selectedCar = _selected is var (keptId, keptCar) && simulation.Trains.FirstOrDefault(t => t.Id == keptId) is { } kept && keptCar < kept.Cars.Count
            ? kept.Cars[keptCar] : null;
        _followedCar = _followed is var (followId, followCar) && simulation.Trains.FirstOrDefault(t => t.Id == followId) is { } follow && followCar < follow.Cars.Count
            ? follow.Cars[followCar] : null;
        _lamps.Draw(size, driven);
        _soundsWindow.Draw(size);
        _hornsWindow.Draw(size, driven, command => link.Send(command));
        if (_shown == View.Cab && _riding is { } riding && riding.Def.Cab is null)
            _eye.Draw(size, riding.Def, riding.Side);
        _sky.Draw();
        _network.Record(dt, driven ?? (_followed is var (followedTrain, _) ? simulation.Trains.FirstOrDefault(t => t.Id == followedTrain) : null), driven is not null,
            world.Terrain is { } ground ? Tiles.Under(ground.Source.ToRoute(_camera.X, _camera.Z)) : null);
        WidgetSounds.Update();
    }

    /// Where a train's drawn: joined, another player's as the host had it a little while ago, between its snapshots (TrainPoses.Between);
    /// this player's own, and every train hosting or alone, as it's run here.
    private static TrainPoses.Drawn Drawn(Train train, Simulation simulation, GameLink link) =>
        link is ClientLink { Clock: { Shown: { } shown } clock } && train.Driver != link.Player
            ? TrainPoses.Between(train, simulation.Railway, shown, simulation.Tick + clock.Offset, simulation.Alpha)
            : TrainPoses.Live(train, simulation.Alpha);

    /// The vehicle the ray from the camera through the pointer meets first (its train's id, its place in it): each vehicle taken as a box
    /// round its body (as long as it is, PickHalfWidth either side, PickHeight over its origin), turned as its body is.
    private ((int Train, int Car) Vehicle, double Along)? VehicleUnderPointer(TerrainSource source, float2 size)
    {
        var (dx, dy, dz) = PointerRay(size);
        (long Key, double Along)? best = null;
        foreach (var pose in _poses)
        {
            if (VehicleLibrary.Find(pose.Vehicle) is not { } def)
                continue;
            var (wx, wz) = source.FromRoute((pose.Body.At.X, pose.Body.At.Z));
            var back = System.Numerics.Quaternion.Conjugate(pose.Body.Turn);
            var from = System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)(_camera.X - wx), (float)(_camera.Y - pose.Body.At.Y), (float)(_camera.Z - wz)), back);
            var way = System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)dx, (float)dy, (float)dz), back);
            if (Slab(from, way, new System.Numerics.Vector3((float)-PickHalfWidth, 0f, (float)(-def.Length * 0.5)),
                    new System.Numerics.Vector3((float)PickHalfWidth, (float)PickHeight, (float)(def.Length * 0.5))) is { } along && (best is null || along < best.Value.Along))
                best = (pose.Key, along);
        }

        return best is { } hit ? (((int)(hit.Key / TrainPoses.KeysPerTrain), (int)(hit.Key % TrainPoses.KeysPerTrain)), hit.Along) : null;
    }

    /// The coupler head the ray from the camera through the pointer passes first (within CouplerPick of it anywhere from its pivot out
    /// to its knuckle, CouplerReach of the camera): its car, which of the car's own ends, and how far along the ray. Clicked, it's taken
    /// before the car it's on (whose box it's inside).
    private (TrainCar Car, bool Rear, double Along)? CouplerUnderPointer(TerrainSource source, Simulation simulation, float2 size)
    {
        var (dx, dy, dz) = PointerRay(size);
        (long Key, bool Rear, double Along)? best = null;
        foreach (var pose in _poses)
            foreach (var (head, rear) in new[] { (pose.FrontCoupler, false), (pose.RearCoupler, true) })
            {
                var (wx, wz) = source.FromRoute((head.At.X, head.At.Z));
                var outward = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, head.Turn);
                for (var share = 0.0; share <= 1.001; share += 0.25)
                {
                    var reach = share * VehicleLibrary.Coupler.Reach;
                    var (cx, cy, cz) = (wx + outward.X * reach - _camera.X, head.At.Y + outward.Y * reach - _camera.Y, wz + outward.Z * reach - _camera.Z);
                    var along = cx * dx + cy * dy + cz * dz;
                    var away = cx * cx + cy * cy + cz * cz;
                    if (along <= 0.0 || away > CouplerReach * CouplerReach || away - along * along > CouplerPick * CouplerPick)
                        continue;
                    if (best is null || along < best.Value.Along)
                        best = (pose.Key, rear, along);
                }
            }

        if (best is not { } hit || simulation.Trains.FirstOrDefault(t => t.Id == hit.Key / TrainPoses.KeysPerTrain) is not { } train
            || hit.Key % TrainPoses.KeysPerTrain is var index && index >= train.Cars.Count)
            return null;
        return (train.Cars[(int)index], hit.Rear, hit.Along);
    }

    /// Where the car of a selection is now (its train's id, its place): none if it's gone.
    private static (int Train, int Car)? Find(Simulation simulation, TrainCar car)
    {
        foreach (var train in simulation.Trains)
            if (train.Cars.IndexOf(car) is var index and >= 0)
                return (train.Id, index);
        return null;
    }

    /// The vehicle selected and the one followed found again, where their trains have been split or coupled to others (let go if
    /// they're gone).
    private void Remap(Simulation simulation)
    {
        if (_selectedCar is { } selected)
            _selected = Find(simulation, selected);
        if (_followedCar is { } followed)
            _followed = Find(simulation, followed);
    }

    /// The coupling selected as its train has it: the train, and the coupling (car Coupling and the next; -1 its front, its last car its
    /// rear); none if its car's gone.
    private (Train Train, int Coupling)? CouplingOf(Simulation simulation)
    {
        if (_coupling is not var (car, ownRear) || Find(simulation, car) is not var (id, index) || simulation.Trains.FirstOrDefault(t => t.Id == id) is not { } train)
            return null;
        var trainRear = ownRear == (car.Facing > 0);
        var coupling = trainRear ? index : index - 1;
        return (train, Math.Clamp(coupling, -1, train.Cars.Count - 1));
    }

    /// The coupler heads of the coupling selected, to be outlined: its car's, and the car's it's coupled to (if there is one).
    private (long Vehicle, bool Rear)[]? CouplingHeads(Simulation simulation)
    {
        if (CouplingOf(simulation) is not var (train, k))
            return null;
        (long, bool) Head(int car, bool trainRear) => (train.Id * TrainPoses.KeysPerTrain + car, trainRear == (train.Cars[car].Facing > 0));
        if (k < 0)
            return [Head(0, false)];
        if (k >= train.Cars.Count - 1)
            return [Head(train.Cars.Count - 1, true)];
        return [Head(k, true), Head(k + 1, false)];
    }

    /// How far along a ray (from a point, a way) it first enters a box (its least and most corners), if it does, ahead of its start.
    private static double? Slab(System.Numerics.Vector3 from, System.Numerics.Vector3 way, System.Numerics.Vector3 min, System.Numerics.Vector3 max)
    {
        var (near, far) = (0.0, double.PositiveInfinity);
        for (var k = 0; k < 3; k++)
        {
            var (o, d, lo, hi) = (from[k], way[k], min[k], max[k]);
            if (Math.Abs(d) < 1e-9)
            {
                if (o < lo || o > hi)
                    return null;
                continue;
            }

            var (t0, t1) = ((lo - o) / d, (hi - o) / d);
            (near, far) = (Math.Max(near, Math.Min(t0, t1)), Math.Min(far, Math.Max(t0, t1)));
            if (near > far)
                return null;
        }

        return near;
    }

    /// The keys (not while text's being typed): 1 rides in the cab of the last engine selected (else the driven train's lead unit), 2 follows the
    /// last vehicle selected round it, 3 flies free; Page Up and Page Down step to the vehicle
    /// ahead of the one selected (or, none selected, followed) or behind it in its train; T steps through the tags shown over the vehicles (none, their kinds, what's
    /// written on them).
    private void Keys(Simulation simulation)
    {
        if (Keyboard.KeysBlocked)
            return;
        if (ImGui.IsKeyPressed(ImGuiKey._1, false))
            _view = View.Cab;
        if (ImGui.IsKeyPressed(ImGuiKey._2, false))
            _view = View.Orbit;
        if (ImGui.IsKeyPressed(ImGuiKey._3, false))
            _view = View.Free;
        if (ImGui.IsKeyPressed(ImGuiKey.T, false))
            _tags = (Tags)(((int)_tags + 1) % 3);
        var step = ImGui.IsKeyPressed(ImGuiKey.PageUp, true) ? -1 : ImGui.IsKeyPressed(ImGuiKey.PageDown, true) ? 1 : 0;
        if (step != 0 && (_selected ?? _followed) is var (trainId, car) && simulation.Trains.FirstOrDefault(t => t.Id == trainId) is { } train)
        {
            var next = (trainId, Math.Clamp(car + step, 0, train.Cars.Count - 1));
            if (_selected is null)
                _followed = next;
            else
                _selected = next;
        }
    }

    /// What's shown over each vehicle (T): nothing, its kind's name, or what's written on it (a lead unit its train's symbol, any other
    /// its destination).
    private enum Tags { None, Kind, Written }

    private Tags _tags;

    /// The camera's views: in an engine's cab (1), following a vehicle round it (2), flown free (3).
    private enum View { Free, Cab, Orbit }

    /// The view asked for, and the one shown (free while there's nothing to ride in or follow); and the vehicle that's followed: the
    /// last selected (its train's id, its place), kept once the selection's let go.
    private View _view, _shown;
    private (int Train, int Car)? _followed;

    /// How far off a vehicle's tag is shown (metres: 256 ft), the share of that over which it fades out, and how far over its body's
    /// origin it hangs.
    private const double TagReach = 78.0, TagFade = 0.3, TagHeight = 5.4;

    /// A car's tag's colour half loaded (orange: green empty, red full either side of it).
    private static readonly Rgba HalfLoaded = Rgba.Hex(0xFF8000);

    /// Each vehicle's tag (T), over its roof where it's ahead of the camera and within TagReach (fading out towards it): on the screen's
    /// back layer, under the windows, in the overlays' type on a dark plate; an engine's white, a car's green empty, orange half loaded, red full.
    private void DrawTags(TerrainSource source, Simulation simulation, float2 size)
    {
        if (_tags == Tags.None)
            return;
        var list = ImGui.GetBackgroundDrawList();
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var aspect = size.X / Math.Max(size.Y, 1f);
        var (font, height, pad) = (MonoBold, S(12f), new float2(S(6f), S(3f)));
        foreach (var pose in _poses)
        {
            var (id, car) = ((int)(pose.Key / TrainPoses.KeysPerTrain), (int)(pose.Key % TrainPoses.KeysPerTrain));
            if (simulation.Trains.FirstOrDefault(t => t.Id == id) is not { } train || car >= train.Cars.Count)
                continue;
            var vehicle = train.Cars[car];
            var words = (_tags == Tags.Kind ? vehicle.Def.Name : car == train.LeadUnit ? train.Symbol : vehicle.Destination).ToUpperInvariant();
            if (words.Length == 0)
                continue;
            var (wx, wz) = source.FromRoute((pose.Body.At.X, pose.Body.At.Z));
            var rel = new System.Numerics.Vector3((float)(wx - _camera.X), (float)(pose.Body.At.Y + TagHeight - _camera.Y), (float)(wz - _camera.Z));
            var depth = System.Numerics.Vector3.Dot(rel, Of(_camera.Forward));
            var far = rel.Length() / TagReach;
            if (depth < 1f || far >= 1.0)
                continue;
            var shown = (float)Math.Clamp((1.0 - far) / TagFade, 0.0, 1.0);
            var load = (float)(vehicle.Def.Loads ? Math.Clamp(vehicle.Lading, 0.0, 1.0) : 0.0);
            var colour = vehicle.IsLocomotive ? Text : load < 0.5f ? Rgba.Mix(Clear, HalfLoaded, load * 2f) : Rgba.Mix(HalfLoaded, Stop, load * 2f - 1f);
            var x = System.Numerics.Vector3.Dot(rel, Of(_camera.Right)) / (depth * tanY * aspect);
            var y = System.Numerics.Vector3.Dot(rel, Of(_camera.Up)) / (depth * tanY);
            var at = new float2((x * 0.5f + 0.5f) * size.X, (0.5f - y * 0.5f) * size.Y);
            var text = Canvas.TextSize(font, height, words);
            var min = at - new float2(text.X * 0.5f, text.Y) - pad;
            list.AddRectFilled(min, min + text + pad * 2f, Surface.WithAlpha(0.85f * shown), S(4f));
            list.AddRect(min, min + text + pad * 2f, Stroke.WithAlpha(Stroke.A * shown), S(4f));
            Canvas.Text(list, font, height, min + pad, colour.WithAlpha(shown), words);
        }
    }

    private static System.Numerics.Vector3 Of(float3 v) => new(v.X, v.Y, v.Z);

    /// The camera flown, or (following, 1) following the last vehicle selected: a little over its body, its heading the way its train's
    /// front faces. Going back to flying takes up from where it's looking.
    /// Where the camera was last frame (for how fast it's going: Doppler).
    private (double X, double Y, double Z)? _heard;

    /// The camera's velocity as sound hears it (eased over HeardEase seconds).
    private float3 _hearing;
    private const float HeardEase = 0.3f;

    /// The camera made where sound's heard from (AudioEngine.Listen): its velocity over the frame, and which way it faces.
    private void Listen(float dt)
    {
        var now = (_camera.X, _camera.Y, _camera.Z);
        var moved = _heard is { } was && dt > 0f
            ? new float3((float)((now.X - was.X) / dt), (float)((now.Y - was.Y) / dt), (float)((now.Z - was.Z) / dt))
            : new float3(0f, 0f, 0f);
        _heard = now;
        // (Eased: a frame that takes longer or shorter, or the camera jumping, doesn't jerk every sound's pitch.)
        var ease = dt > 0f ? 1f - MathF.Exp(-dt / HeardEase) : 0f;
        _hearing = new float3(_hearing.X + (moved.X - _hearing.X) * ease, _hearing.Y + (moved.Y - _hearing.Y) * ease, _hearing.Z + (moved.Z - _hearing.Z) * ease);
        AudioEngine.Listen(_hearing, _camera.Forward, _camera.Up);
        // (Heard from inside the cab while it's ridden in, as Run8's InsideCab has it.)
        Emitter.Cab = _shown == View.Cab;
    }

    /// The engine ridden in, in the cab view: its kind, and which way its X goes on the screen looking ahead along it (+1 to the right).
    private (VehicleDef Def, float Side)? _riding;

    /// The engine ridden in, in the cab view, whose livery has a cab model: its key (VehiclePose.Key) and that model (VehicleMeshes.Cab).
    private (long Key, string Model)? _cabModel;

    /// The engine whose PTC was drawn last (its key), and how long till it's drawn again (seconds).
    private long _ptcFor = -1;
    private float _ptcIn;

    private void Fly(TerrainSource source, Simulation simulation, Train? driven)
    {
        var picked = _selected ?? _followed;
        var key = picked is var (trainId, car) ? trainId * TrainPoses.KeysPerTrain + car : -1;
        var lead = _poses.FindIndex(p => p.Key == key);
        // (The cab ridden in: the engine followed, else the driven train's lead unit.)
        var cabKey = picked is var (cabTrain, cabCar) && simulation.Trains.FirstOrDefault(t => t.Id == cabTrain) is { } pickedTrain
            && cabCar < pickedTrain.Cars.Count && pickedTrain.Cars[cabCar].IsLocomotive
            ? key
            : driven is { LeadUnit: >= 0 } ? driven.Id * TrainPoses.KeysPerTrain + driven.LeadUnit : -1;
        var cab = _poses.FindIndex(p => p.Key == cabKey);
        var shown = _view switch { View.Cab when cab >= 0 => View.Cab, View.Orbit when lead >= 0 => View.Orbit, _ => View.Free };
        if (shown != _shown)
        {
            var was = _shown;
            _shown = shown;
            if (shown == View.Cab)
                _cab.Restart();
            else if (shown == View.Orbit)
            {
                _camera.Zoom = 1f;
                _chase.Restart();
            }
            else
                _fly.Look(_camera.Yaw, _camera.Pitch, was == View.Cab ? 1f : _camera.Zoom, _fly.Speed);
        }

        _riding = null;
        _cabModel = null;
        if (shown == View.Cab)
        {
            var ridden = _poses[cab].Body;
            var riddenCar = simulation.Trains.First(t => t.Id == cabKey / TrainPoses.KeysPerTrain).Cars[(int)(cabKey % TrainPoses.KeysPerTrain)];
            var def = riddenCar.Def;
            if (riddenCar.Livery.Cab is { } cabModel)
                _cabModel = (cabKey, cabModel);
            var (rx, rz) = source.FromRoute((ridden.At.X, ridden.At.Z));
            // (Its X's way on the screen: the camera's right looking ahead along it.)
            var across = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, ridden.Turn);
            var ahead = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, ridden.Turn);
            var heading = MathF.Atan2(ahead.X, -ahead.Z);
            var side = across.X * MathF.Cos(heading) + across.Z * MathF.Sin(heading) >= 0f ? 1f : -1f;
            _riding = (def, side);
            _cab.Update(!Keyboard.PointerBlocked, (rx, ridden.At.Y, rz), ridden.Turn, _eye.Eye(def));
            return;
        }

        if (shown == View.Free)
        {
            _fly.Update(!Keyboard.PointerBlocked, source);
            return;
        }

        var body = _poses[lead].Body;
        var (x, z) = source.FromRoute((body.At.X, body.At.Z));
        var facing = simulation.Trains.First(t => t.Id == key / TrainPoses.KeysPerTrain).Cars[(int)(key % TrainPoses.KeysPerTrain)].Facing;
        var front = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, body.Turn) * facing;
        _chase.Update(!Keyboard.PointerBlocked, (x, body.At.Y + LeadMiddle, z), MathF.Atan2(front.X, -front.Z), body.Turn, source);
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

    public override void AfterInterface(CommandBuffer cmd) => _world?.Renderer?.Vehicles.RecordLive(cmd);

    public override bool GeneratesFrames => _world is { Terrain: not null, Renderer: not null } && _size.X > 0 && _size.Y > 0;

    /// The train made up asked to be put on the track nearest where the pointer's clicked the ground, its front facing the camera, in
    /// place of this player's last; placing done once it's asked for, why not shown if it can't be (still placing, to click again).
    private void PlaceTrain(TerrainSource source, Simulation simulation, GameLink link, float2 size)
    {
        if (_consist.Cars.Count == 0)
            return;
        if (FrontUnderPointer(source, simulation, size, out var why) is not var (leg, along))
        {
            _consist.Refused = why;
            return;
        }

        _consist.Refused = link.Send(new PlaceCommand([.. _consist.Cars.Select(CarSpec.Of)], leg.Segment.Id, leg.Forward, along, _consist.Symbol));
        if (_consist.Refused is null)
            _consist.Placed();
    }

    /// Where on the track a train's front would be put, the pointer where it is: the track nearest where it's over the ground, run so the
    /// train's front faces the camera; none (and why) where it isn't over the ground or there's no track near.
    private (Leg Leg, double Along)? TrackUnderPointer(TerrainSource source, Simulation simulation, float2 size, out string? why)
    {
        why = null;
        if (source.RayToGround((_camera.X, _camera.Y, _camera.Z), PointerRay(size), 20000.0) is not { } ground)
        {
            why = "That isn't on the ground";
            return null;
        }

        // (Its front toward the camera: the way from the ground clicked to it, along the ground; straight down, back along the view.)
        var (tx, tz) = (_camera.X - ground.X, _camera.Z - ground.Z);
        var flat = Math.Sqrt(tx * tx + tz * tz);
        var heading = flat > 1e-6 ? (tx / flat, tz / flat) : (-(double)_camera.Forward.X, -(double)_camera.Forward.Z);
        if (simulation.Railway.Nearest(source.ToRoute(ground.X, ground.Z), heading, PlaceReach) is not var (leg, along))
        {
            why = "No track there";
            return null;
        }

        return (leg, along);
    }

    /// Where on the track the train being made up's front goes for its first vehicle's middle to be under the pointer (TrackUnderPointer):
    /// that far on ahead of it, the way the train faces (as far as the track goes); none (and why) where there's no track there.
    private (Leg Leg, double Along)? FrontUnderPointer(TerrainSource source, Simulation simulation, float2 size, out string? why)
    {
        if (TrackUnderPointer(source, simulation, size, out why) is not var (leg, along))
            return null;
        var path = TrackPath.Lay(simulation.Railway, leg, along, 0.0)!;
        path.Move(Train.Margin + _consist.Cars[0].Def.Length * 0.5);
        return (path.FrontLeg, path.Front);
    }

    /// The train being made up's first vehicle where a click would put it, its middle under the pointer (laid as Simulation.Place lays it: the whole train's length
    /// of track from where its front goes, pushed ahead where there's too little behind), and whether all of it fits there (where it
    /// doesn't, where its first vehicle alone would go); none where there's no track under the pointer.
    private (VehiclePose Pose, bool Fits)? Ghost(TerrainSource source, Simulation simulation, float2 size)
    {
        if (_consist.Cars.Count == 0 || FrontUnderPointer(source, simulation, size, out _) is not var (leg, along)
            || CarSpec.Of(_consist.Cars[0]).Make() is not { } first)
            return null;
        first.Settle();
        first.RoadNumber = first.Livery.Carried(first.RoadNumber) ?? first.Livery.Number;
        var path = TrackPath.Lay(simulation.Railway, leg, along, Train.LengthOf(_consist.Cars) + 2.0 * Train.Margin);
        var fits = path is not null;
        path ??= TrackPath.Lay(simulation.Railway, leg, along, Train.LengthOf([first]) + 2.0 * Train.Margin);
        if (path is null)
            return null;
        var poses = new List<VehiclePose>();
        TrainPoses.Add(new Train(-1, -1, [first], path), simulation.Railway, 1.0, poses);
        return poses.Count > 0 ? (poses[0] with { Key = VehicleMeshes.GhostKey }, fits) : null;
    }
}
