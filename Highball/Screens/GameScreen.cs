using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Input;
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
/// whole window, flown round (FlyCamera) from the place picked on its Extra Board (none: where the player last was on it; over its middle tile the first
/// time) or following the train driven (ChaseCamera), and its trains run
/// (Simulation) and drawn. Alone or hosting, the route's the one picked and the trains are run here; joined, the route's the host's
/// (once this player's copy is checked against it) and the trains are the host's snapshots (GameLink). F1 drives this player's train
/// (DriveHud), F2 makes up a train and puts it on the track (ConsistWindow; a consist picked in the menu, already made up there; a saved train picked there (standing) is put back where it stood as the route opens, the camera beside it; a world picked there (loaded) is put on the route as it opens, and waits for it to be ready), F4 saves places and goes to them (ExtraBoardWindow), F6 its horns and bell (HornsWindow); the rest
/// (time and weather, settings, keybinds, the developer windows) is in the menu bar along the top (DrawMenus); the pointer over a turnout's stand within SwitchReach outlines it, and a click throws it; a click on a
/// vehicle selects it (outlined, its window open: VehicleWindow), a click on nothing lets it go; 1 follows it, 2 flies free, Page Up and
/// Page Down step through its train, T steps the tags over the vehicles (Keys). Everything the player does to the trains is a command,
/// carried out by whoever runs them (GameLink.Send). Till the world's ready it's under a loading screen (LoadingScreen); Escape asks
/// whether to go back (ExitConfirm).
public sealed partial class GameScreen(GameRole role, string route = "", string address = "", int port = Protocol.DefaultPort, SavedConsist? train = null, ExtraBoardPlace? start = null, WorldSave? loaded = null, SavedTrain? standing = null) : Screen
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
    private readonly Messages _messages = new();
    private readonly HardwareOverlay _hardware = new();

    private readonly VramOverlay _vram = new();
    private readonly ThreadProfiler _threads = new();
    private readonly NetworkOverlay _network = new();
    private readonly ConsistWindow _consist = new();
    private readonly DriveHud _drive = new();
    private readonly Alerter _alerter = new();
    private readonly DistanceCounter _counter = new();
    private readonly Ptc _ptc = new();
    private readonly CabScreens _screens = new();

    /// The train this player drives, and its PTC as the dispatcher was last told of it.
    private (int Train, TrainPtc Ptc)? _ptcTold;
    private readonly CabReadings _readings = new();
    private readonly VehicleWindow _vehicle = new();
    private readonly CouplingWindow _couplingWindow = new();

    /// The wrecked car clicked (its wreck id; none), shown on its card.
    private int? _wreck;

    /// The wrecked car being put back on the track (its wreck id: drawn as a ghost where a click would put it), if one is.
    private int? _rerailing;

    /// Joined, the wreck whose putting back's been asked of the host, till its answer: it's gone from the wrecks (put back), or refused.
    private int? _rerailAsked;
    private readonly WreckWindow _wreckWindow = new();

    /// The turntable clicked (its building's id; none), worked in its window, and the vehicles by it, for its plan.
    private int? _turntable;
    private readonly TurntableWindow _turntableWindow = new();
    private readonly List<TurntableWindow.Near> _byTurntable = [];
    private readonly LampsWindow _lamps = new();
    private readonly ExhaustWindow _exhaustWindow = new();
    private readonly SoundsWindow _soundsWindow = new();
    private readonly HornsWindow _hornsWindow = new();
    private readonly WarrantWindow _warrantWindow = new();
    private readonly LineupWindow _lineupWindow = new();
    private readonly TrainStrips _strips = new();
    private readonly ExtraBoardWindow _extraBoardWindow = new();
    private readonly SavesWindow _saves = new();
    private readonly TrainSaver _trainSaver = new();

    /// The train just placed that's to be saved (Save as train), till it's on the track: its name, whether it's hot, and the trains
    /// there before it.
    private (string Name, bool Hot, HashSet<int> Before)? _savingTrain;

    /// The saved train picked in the menu asked to be put on, not there yet; and why it couldn't be, till that can be read.
    private bool _standingAsked;
    private string? _notStood;

    /// The route's Extra Board, once its ground's open.
    private ExtraBoard? _extraBoard;
    private readonly DispatchBoard _board = new();
    private readonly RouteMap _map = new();
    private readonly TimeWeatherWindow _weather = new();
    private readonly Options.MenuBar _bar = new();
    private readonly LoadingScreen _loading = new();
    private readonly ExitConfirm _confirm = new();
    private string? _routeName;

    /// Whether a list was open, or a box being typed in, when last drawn: Escape puts that away.
    private bool _escapeTaken;

    /// How much of the screen's right a panel there covers, and how far down what's across its foot stands: for Time & Weather, drawn
    /// with the menus.
    private (float Covered, float Bottom) _footOf = (0f, float.MaxValue);
    private readonly List<VehiclePose> _poses = [];

    /// The cars' bodies riding on their springs (Settings' Car motion), and the cab's seat and head (Cab motion).
    private readonly CarMotion _motion = new();
    private readonly CabRide _ride = new();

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
    private (int, int, double, double, bool, double, bool, Headlight, Headlight, bool, bool, bool, bool, bool, bool, bool) _sent;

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
        if (role != GameRole.Alone)
            _board.Login = new DispatchLogin(() => _link?.Player ?? -1);
        _board.Travel = place =>
        {
            if (_world?.Terrain is { } ground)
                Travel(ground.Source, place);
        };
        (_fly, _chase, _cab) = (new FlyCamera(_camera), new ChaseCamera(_camera), new CabCamera(_camera));
        // (The train picked on the way in, made up in F2 to be put on.)
        if (train is not null)
            _consist.Open(train);
        if (role == GameRole.Join)
        {
            var client = new ClientLink(address, port);
            client.Struck += Struck;
            _link = client;
            return;
        }

        (_world, _simulation) = Simulation.Open(route, remote: false);
        Weather.Current = _simulation.Weather;
        _simulation.Traffic.Struck += (train, _, mass) => Struck(train, mass);
        _simulation.Derailed += SayDerailed;
        _link = role == GameRole.Host ? new HostLink(_simulation!, route, port) : new HostLink(_simulation!, route, Protocol.AlonePort, alone: true);
    }

    /// When a car last came off the rails (Environment.TickCount64; none yet), and how long after it the rest of its wreck's cars aren't said too.
    private long? _derailedAt;

    private const long WreckQuiet = 5000;

    /// A car off the rails: why, said in the refusals' colour (the first car of a wreck only: the rest follow from it).
    private void SayDerailed(Train train, TrainCar car, Derailment why, double speed)
    {
        var now = Environment.TickCount64;
        if (_derailedAt is { } was && now - was < WreckQuiet)
            return;
        _derailedAt = now;
        var what = car.RoadNumber.Length > 0 ? $"{(train.Symbol.Length > 0 ? train.Symbol + " " : "")}car {car.RoadNumber}" : train.Symbol.Length > 0 ? $"A car of {train.Symbol}" : "A car";
        var cause = why switch
        {
            Derailment.Climbed => "its wheel flange climbed the rail: too much sideways force (too fast for the curve, or pushed or pulled too hard on it)",
            Derailment.Rolled => "it rolled over: too fast for the curve (or blown over by the wind)",
            Derailment.StringLined => "string-lined: pulled off to the inside of the curve by too much pull through the train",
            Derailment.Jackknifed => "jackknifed: pushed off the curve by too much buff (shove) through the train",
            Derailment.Overrode => "its coupler rode up over the next car's in a hard run-in",
            Derailment.EndOfTrack => "it ran off the end of the track",
            Derailment.DamagedTrack => "it ran onto track a wreck had torn up",
            Derailment.Collision => "it was hit too hard by another train",
            Derailment.Derail => "a derail put it off the track",
            _ => "it came off the rails",
        };
        var said = $"{what} derailed at {RailWerkz.Core.Settings.Units.Speed(Math.Abs(speed))}: {cause}";
        _messages.Say("derailed", () => said, Stop, 10.0);
    }

    /// A train's hit a road vehicle (so heavy, kg): its cab jolted, if it's the one ridden.
    private void Struck(Train train, double mass)
    {
        if (_shown == View.Cab && train.Driver == _link?.Player)
            _ride.Jolt(mass);
    }

    public override void Exit()
    {
        if (role != GameRole.Join)
            RailWerkz.Core.Settings.Settings.Save();
        if (_paused)
        {
            _paused = false;
            AudioEngine.PauseWorld(false);
        }

        // (Where the player was kept, to start from next time.)
        if (_extraBoard is { } board && _world?.Terrain is { } ground)
        {
            board.Last = Here(ground.Source, "");
            board.Save();
        }

        _extraBoard = null;
        _network.Exit();
        // (Joined, the host's sky and physics let go: this player's own again.)
        SkyClock.Release();
        Tuning.Release();
        _sounds.Dispose();
        _couplerSounds.Dispose();
        _airSounds.Dispose();
        _crossingBells.Dispose();
        _truckSounds.Dispose();
        _ambience.Dispose();
        _alerter.Dispose();
        _screens.Dispose();
        _weather.Dispose();
        _saves.Dispose();
        _trainSaver.Dispose();
        foreach (var click in _clicks)
            click.Dispose();
        _clicks.Clear();
        _link?.Dispose();
        _world?.Dispose();
        _simulation?.Wrecks.Dispose();
        (_link, _world, _simulation) = (null, null, null);
        Weather.Current = null;
    }

    public override void Update(float dt)
    {
        // (Escape asks whether to go back, or takes the question away, once there's no list open or box being typed in for it to put
        // away; Delete while a train's being placed stops placing it, the
        // Consist Creator back.)
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !_keybinds.Capturing && !_escapeTaken)
            _confirm.Toggle();
        _confirm.Update();
        if (_confirm.Open || _loading.Holding)
            return;
        if (_consist.Placing && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            _consist.Placing = false;
            Sfx.Back();
        }

        if (_rerailing is not null && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            _rerailing = null;
            Sfx.Back();
        }

        // (Alone, Pause or P pauses the game: the trains held, the world's sounds held, the menus' music played till it's pressed again.)
        if (Bindings.Pressed("Game.Pause"))
            TogglePause();

        _overlay.Update();
        _hardware.Update();
        _vram.Update();
        // (Every worker's last frame taken, once a frame: the thread profiler's, and a network audit's.)
        Workers.Sample(Game.Instance.FrameCpuMs);
        _network.Update(_link);
        _consist.Update();
        _drive.Update();
        _hornsWindow.Update();
        _strips.Update();
        _extraBoardWindow.Update();
        _board.Update();
        _map.Update();
        if (Bindings.Pressed("Window.Weather"))
            _weather.Shown = !_weather.Shown;
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _size = new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y));
        var dt = ImGui.GetIO().DeltaTime;
        if (_link is not { } link)
            return;
        // (The keys read for Keybinds before they're held: the key waited for, or one pressed to find its binds.)
        _keybinds.Listen();
        if (_confirm.Open || _loading.Holding || _keybinds.Capturing)
            Keyboard.Hold();
        else if (_keybinds.WantsKeys)
            Keyboard.KeysBlocked = true;
        // (The trains run on to now before the link's updated: a host's snapshots stamped with now, and those that came to a joined player
        // run on to the same now: HostClock.)
        if (_simulation is { } running && _world?.Terrain is not null && link.Status is null && !_paused && !((loaded is not null || standing is not null && role != GameRole.Join) && _loading.Holding))
        {
            using (MainSteps.Simulation.Begin())
                running.Advance(dt);
            if (role != GameRole.Join)
            {
                GameClock.Run(dt);
                _saves.Update(dt, running, route, Here(_world.Terrain.Source, ""));
            }
        }

        _saves.Settle();
        if (_trainSaver.Settle(_world?.Renderer?.Vehicles.Waiting == true) is var (told, failed))
            _messages.Say("train saved", () => told, failed ? Stop : Text);

        using (MainSteps.Network.Begin())
            link.Update(dt, Highball.App.Game.FrameStamp);
        if (link is ClientLink client)
        {
            if (client.Ready && _world is null)
            {
                (_world, _simulation) = Simulation.Open(client.Route!, remote: true);
                Weather.Current = _simulation.Weather;
                client.Attach(_simulation);
            }

            if (client.TakeRefused() is { } why)
            {
                if (_standingAsked)
                    NotStood(why);
                else
                    _messages.Refused(why);
                _savingTrain = null;
                _rerailAsked = null;
            }
        }

        if (_world is { } world && _simulation is { } simulation && link.Status is null)
            Play(world, simulation, link, size, dt);

        using (MainSteps.Windows.Begin())
        {
            _overlay.Draw(draw, size);
            _hardware.Draw(draw, size);
            _vram.Draw(draw, size);
            _network.Draw(draw, size);
            DrawMenus();
        }

        // (The route's name once it's known: joining, the host's address till then.)
        if (_routeName is null && (role != GameRole.Join || (link as ClientLink)?.Route is not null))
            _routeName = TileFiles.RouteName(role != GameRole.Join ? route : ((ClientLink)link).Route!);
        _loading.Draw(size, _routeName ?? address, link.Status, _world);
        _confirm.Draw(size, () => Game.Instance.Pop());
        _escapeTaken = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup) || ImGui.GetIO().WantTextInput;
    }

    /// A frame of the game: the trains run (or the host's followed), the camera flown or following, the world brought up to date round
    /// it, the stand under the pointer outlined (and thrown on a click) or, waiting to place a train, the train put where the track's
    /// clicked; the trains drawn; the windows and their commands.
    private void Play(RouteWorld world, Simulation simulation, GameLink link, float2 size, float dt)
    {
        if (world.TakeOpened() is { } opened)
        {
            _extraBoard = new ExtraBoard(role == GameRole.Join ? ((ClientLink)link).Route! : route);
            if (loaded is not null && WorldSaves.Put(simulation, loaded) is var missed and > 0)
                _messages.Refused($"{missed} train{(missed == 1 ? "" : "s")} couldn't be put back (their track or vehicles are gone)");
            if ((loaded?.View ?? PutStanding(simulation, link) ?? start ?? _extraBoard.Last) is { } place)
                Travel(opened, place);
            else
            {
                // (Over the middle of the tile the ground's opened round.)
                (_camera.X, _camera.Z) = (Tiles.Size * 0.5, -Tiles.Size * 0.5);
                _camera.Y = opened.HeightAt(_camera.X, _camera.Z) + StartHeight;
            }
        }

        var driven = simulation.TrainOf(link.Player);
        Remap(simulation);
        if (driven is not null)
            _standingAsked = false;
        if (_notStood is { } reason && !_loading.Holding)
        {
            _messages.Refused(reason);
            _notStood = null;
        }

        SavePlaced(simulation, link);
        if (RailWerkz.Core.Settings.Settings.Current.LetOthersWork != _permitSent && link.Player >= 0)
        {
            _permitSent = RailWerkz.Core.Settings.Settings.Current.LetOthersWork;
            link.Send(new PermitCommand(RailWerkz.Core.Settings.Settings.Current.LetOthersWork));
        }

        if (world.Terrain is { } terrain)
        {
            _poses.Clear();
            var motion = RailWerkz.Core.Settings.Settings.Current.CarMotion ? _motion : null;
            var stepped = _paused ? 0.0 : dt;
            motion?.Begin(stepped);
            using (MainSteps.TrainsDrawn.Begin())
                foreach (var train in simulation.Trains)
                    TrainPoses.Add(train, simulation.Railway, Drawn(train, simulation, link), _poses, motion, stepped);
            motion?.End();
            // (Each engine's readings, for its gauges: its cab's displays, its tank's fuel readout.)
            var readings = _readings.Fill(simulation.Trains, _paused ? 0.0 : dt, driven?.Id ?? -1, _alerter.Lit, _counter.FeetFor);
            for (var k = 0; k < _poses.Count; k++)
                if (readings.TryGetValue(_poses[k].Key, out var values))
                    _poses[k] = _poses[k] with { Readings = values };

            Keys(simulation);
            Flashlight(world);
            Fly(terrain.Source, simulation, driven);
            // (The PTC of the cab ridden in drawn afresh every PtcScreen.Redraw, and as soon as it's ridden in.)
            _ptcIn -= dt;
            if (_cabModel is var (ridden, _) && (ridden != _ptcFor || _ptcIn <= 0f)
                && simulation.Trains.FirstOrDefault(t => t.Id == ridden / TrainPoses.KeysPerTrain) is { } riddenTrain)
            {
                PtcScreen.Draw(world.Renderer!.Vehicles.Ptc.Draw(), simulation.Railway, riddenTrain, (int)(ridden % TrainPoses.KeysPerTrain), _ptc);
                (_ptcFor, _ptcIn) = (ridden, PtcScreen.Redraw);
            }

            // (The stock screens of the cab ridden in (CabScreens), drawn afresh every CabScreens.Redraw and at once as it's ridden in.)
            (_screensIn, _screensDt) = (_screensIn - dt, _screensDt + dt);
            if (_cabModel is var (inCab, _) && (inCab != _screensFor || _screensIn <= 0f)
                && simulation.Trains.FirstOrDefault(t => t.Id == inCab / TrainPoses.KeysPerTrain) is { } cabTrain
                && inCab % TrainPoses.KeysPerTrain < cabTrain.Cars.Count)
            {
                _screens.Draw(world.Renderer!.Vehicles, cabTrain, (int)(inCab % TrainPoses.KeysPerTrain), readings.TryGetValue(inCab, out var cabReadings) ? cabReadings : null,
                    _paused ? 0.0 : _screensDt, _counter, _ptc.TrainId == cabTrain.Id ? _ptc.Last?.Current : null);
                (_screensFor, _screensIn, _screensDt) = (inCab, CabScreens.Redraw, 0f);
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
            AddWrecks(simulation, world.Renderer!.Plumes);
            AddTraffic(simulation);
            _ambience.Update(_shown != View.Cab, world.Renderer!.Sky.RealSunDirection, SkyClock.Now.SkyMonth, SkyClock.Now.SkyDay);
            var pointing = !Keyboard.PointerBlocked && !Looking;
            // (In the cab, its controls worked by hand first: one under the pointer taken over anything else a click would do.)
            var handled = CabHand(world, terrain.Source, simulation, size, driven, pointing && !_consist.Placing && _rerailing is null, dt, command => link.Send(command));
            EaseOpens(world.Renderer!.Vehicles, simulation, dt);
            var hovered = pointing && !handled && !_consist.Placing && _rerailing is null ? StandUnderPointer(world, terrain.Source, size) : null;
            world.Renderer!.HoveredSwitch = hovered;
            // (Else the derail under the pointer outlined, as a stand is.)
            var derail = hovered is null && pointing && !handled && !_consist.Placing && _rerailing is null ? DerailUnderPointer(world, terrain.Source, size) : null;
            (world.Renderer.Derails.OnOf, world.Renderer.Derails.Hovered) = (simulation.Railway.Derails.IsOn, derail?.Id);
            // (Else the men at work sign under it.)
            var sign = hovered is null && derail is null && pointing && !handled && !_consist.Placing && _rerailing is null ? WorkSignUnderPointer(world, terrain.Source, size) : null;
            (world.Renderer.WorkSigns.StandsOf, world.Renderer.WorkSigns.Hovered) = (simulation.Railway.WorkSigns.Stands, sign?.Id);
            world.Renderer.WorkSigns.Turn(dt, placed => simulation.Trains.Any(t => t.Speed != 0.0 && simulation.Railway.WorkSigns.IsUnder(t, placed.Object.Id)));
            // (Else the control point's signal under the pointer outlined, as a stand is.)
            var pointed = hovered is null && derail is null && sign is null && pointing && !handled && !_consist.Placing && _rerailing is null ? SignalUnderPointer(world, terrain.Source, size) : null;
            world.Renderer.Signals.Outline(pointed is { } over ? world.Track.PlacementOf(over) : null);
            world.Renderer.HoveredSignal = pointed is not null;
            // (Else the gate in a fence under it.)
            var gate = hovered is null && derail is null && sign is null && pointed is null && pointing && !handled && !_consist.Placing && _rerailing is null ? GateUnderPointer(world, terrain.Source, size) : null;
            (world.Renderer.Fences.StandsOf, world.Renderer.Fences.Hovered) = (simulation.Railway.Gates.Stands, gate);
            // (Else the turntable's bridge under it, but for a vehicle before it.)
            var table = hovered is null && derail is null && sign is null && pointed is null && gate is null && _shown != View.Cab && pointing && !handled && !_consist.Placing && _rerailing is null
                ? TurntableUnderPointer(world, terrain.Source, simulation, size) : null;
            world.Renderer.MovingBridges.MovedBy = simulation.Railway.Bridges.Drawn;
            world.Renderer.MovingBridges.Hovered = table;
            if (pointed is { } hint)
                SignalHint(simulation, hint);
            if (_rerailing is { } putting && simulation.Wrecks.Shown.All(w => w.Id != putting))
                _rerailing = null;
            world.Renderer.Ghost = pointing && _rerailing is { } rerailing ? RerailGhost(terrain.Source, simulation, size, rerailing)
                : _consist.Placing && pointing ? Ghost(terrain.Source, simulation, size) : null;
            if (pointing && !handled && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (_rerailing is { } rerail)
                    PutBack(terrain.Source, simulation, link, size, rerail);
                else if (_consist.Placing)
                    PlaceTrain(terrain.Source, simulation, link, size);
                else if (hovered is { } junction)
                {
                    if (link.Send(new ThrowCommand(junction, Crew: true)) is { } why)
                        RefusedThrow(simulation, junction, why);
                }
                else if (derail is not null)
                {
                    if (link.Send(new DerailCommand(derail.Id, derail.Tile)) is { } why)
                        _messages.Refused(why);
                }
                else if (sign is not null)
                {
                    if (link.Send(new WorkSignCommand(sign.Id, sign.Tile)) is { } why)
                        _messages.Refused(why);
                }
                else if (gate is var (fenceId, gateId))
                {
                    if (link.Send(new GateCommand(fenceId, gateId, world.Fences.Items.GetValueOrDefault(fenceId)?.Tile)) is { } why)
                        _messages.Refused(why);
                }
                else if (table is { } turntable)
                {
                    if (_turntable != turntable)
                        Sfx.Toggle();
                    (_turntable, _wreck, _coupling, _selected) = (turntable, null, null, null);
                }
                // (A control point's signal's worked from the dispatch board: a click on it does nothing.)
                else if (pointed is null && _shown != View.Cab)
                {
                    // (Not from the cab: there a click's for its controls, never a vehicle, coupler or wreck outside.)
                    var vehicle = VehicleUnderPointer(terrain.Source, size);
                    var coupler = CouplerUnderPointer(terrain.Source, simulation, size);
                    var wreck = WreckUnderPointer(terrain.Source, simulation, size);
                    var was = (_wreck, _coupling, _selected, _turntable);
                    (_wreck, _turntable) = (null, null);
                    if (wreck is { } hit && (vehicle is null || hit.Along < vehicle.Value.Along) && coupler is null)
                        (_wreck, _coupling, _selected) = (hit.Id, null, null);
                    else if (coupler is { } head)
                        (_coupling, _selected) = ((head.Car, head.Rear), null);
                    else
                        (_coupling, _selected) = (null, vehicle?.Vehicle);
                    // (A card opened, changed or let go with the click: the vehicle's, the coupler's or the wreck's.)
                    if (was != (_wreck, _coupling, _selected, _turntable))
                        Sfx.Toggle();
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
            world.Renderer.SelectedWreck = WreckOutline(simulation);
            using (MainSteps.TrainsDrawn.Begin())
                {
                world.Renderer.Vehicles.Set(_poses);
                world.Renderer.Vehicles.Cab = _cabModel;
                // (The cab of the engine this player drives read ahead, so it's there the moment they ride in it.)
                world.Renderer.Vehicles.CabAhead = driven is { LeadUnit: >= 0 and var lead } ? driven.Cars[lead].Livery.Cab : null;
            }
            // (Each crossing's gates drawn between its last two steps, as the trains are; following a host, where they've been moved to.)
            var alpha = simulation.Remote ? 1.0 : simulation.Alpha;
            if (world.ShowOf is null)
                (world.ShowOf, world.ShowsVersion) = (simulation.Signals.Show, () => simulation.Signals.Version);
            world.Renderer.Crossings.WarningOf = id => simulation.Crossings.Warnings.TryGetValue(id, out var warning)
                ? (warning.Lit, warning.Before + (warning.Gates - warning.Before) * alpha) : default;
            // (The snow the trains have cleared, drawn swept off the track.)
            world.Renderer.Swept.Condition = simulation.Railway.Condition;
            world.Renderer.Swept.SegmentOf ??= id => simulation.Railway.Network.Segments.TryGetValue(id, out var segment) ? segment : null;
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
        // (Along the foot of the screen, what's drawn the length of a train: the driven one's air and couplings, the pictures of the
        // train a vehicle or a coupling's selected in. The Drive panel on them, and the panel about what's selected stopping at them.)
        var selected = _selected is var (id, _) ? simulation.Trains.FirstOrDefault(t => t.Id == id) : null;
        var (couplingTrain, couplingAt) = CouplingOf(simulation) is var (ct, cat) ? (ct, cat) : ((Train?)null, -2);
        var covered = MathF.Max(MathF.Max(_vehicle.Covers, _couplingWindow.Covers), MathF.Max(_wreckWindow.Covers, _turntableWindow.Covers));
        var shown = selected ?? couplingTrain;
        var cars = selected is not null ? (_selected?.Car ?? -1, _selected?.Car ?? -1) : couplingTrain is null ? (-1, -1)
            : (Math.Max(couplingAt, 0), Math.Min(couplingAt + 1, couplingTrain.Cars.Count - 1));
        var foot = _strips.Draw(size, size.X, driven, shown, cars, picked =>
        {
            if (shown is not null)
                (_wreck, _turntable, _coupling, _selected) = (null, null, null, (shown.Id, picked));
        }, dt);
        _drive.Draw(size, foot, driven, _controls, driven is null ? 0.0 : driven.GradeOf(Math.Max(driven.LeadUnit, 0), simulation.Railway));
        var c = _controls;
        // (The driving keys (Driving: as the player's bound them), worked as the cab's levers and the Drive panel work the same controls;
        // a unit's own switches on the cab ridden in, if it's this train's, else its lead unit. The horn blown while its key or the cab's
        // horn lever's held; bail-off held while its key is (or the panel's button). Typing, they're let go.)
        if (driven is not null)
        {
            var unit = _cabUnit is { } cab && cab.Train.Id == driven.Id ? cab
                : driven.LeadUnit >= 0 && driven.Cars[driven.LeadUnit].Systems is { } lead ? new CabUnit(driven, driven.LeadUnit, lead, command => link.Send(command))
                : (CabUnit?)null;
            var hornKey = Driving.Keys(Drive(unit), _paused ? 0.0 : dt);
            c.Horn = _hornHeld || hornKey;
            c.Crossing = _crossingHeld;
            var bailKey = Driving.Bailing;
            if (bailKey || _bailKey)
                c.Bail = bailKey;
            _bailKey = bailKey;
            // (An automatic bell (Vehicle.xml Sounds AutoBell): the lead unit's horn blown rings it, left ringing till it's stopped.)
            if (c.Horn && driven.LeadUnit >= 0 && driven.Cars[driven.LeadUnit].Def.Sounds.AutoBell)
                c.Bell = true;
        }

        // (The alerter (Settings.Alerter): its key (Alerter.Acknowledge) resets it, as the cab's acknowledge button does; through its penalty the brakes and throttle
        // sent are its, not the driver's.)
        _alerter.Update(_paused ? 0.0 : dt, driven, c, driven is not null && _acknowledged);
        _acknowledged = false;
        // (The distance counter (the cab's IFD keys F1 and 1): its beep as it reaches the train's length, or nothing counting down.)
        if (_counter.Update(driven))
            Click("event:/Cab/CounterBeep");
        // (PTC, where the engine driven has it: through its penalty the brakes and throttle sent are its.)
        _ptc.Update(_paused ? 0.0 : dt, simulation.Railway, driven, c, simulation.Trains, simulation.Signals, link is not ClientLink { Silent: > HostQuiet });
        // (Told to the dispatcher as it changes.)
        if (driven is null || _ptc.Report is not { } report || _ptc.TrainId != driven.Id)
            _ptcTold = null;
        else if (_ptcTold != (driven.Id, report))
        {
            _ptcTold = (driven.Id, report);
            link.Send(new PtcCommand(driven.Id, report));
        }

        if (_ptc.TakeAlert())
            Click("event:/Cab/CounterBeep");
        var (notch, automatic) = _alerter.Sent(c);
        (notch, automatic) = _ptc.Sent(notch, automatic);
        var now = (c.Reverser, notch, c.Dynamic, automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell, c.LeadSand, c.DitchFlash, c.Crossing);
        if (driven is not null && now != _sent)
        {
            _sent = now;
            link.Send(new ControlsCommand(driven.Id, c.Reverser, notch, c.Dynamic, automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell, c.LeadSand, c.DitchFlash, c.Crossing));
        }

        // (The messages at the top right, under the menu bar and any card there; the windows on the right under them. A command sent
        // from a window that's refused says why there.)
        var under = MathF.Max(_bar.Height, _overlay.Bottom);
        var top = _messages.Draw(new float2(size.X - covered, size.Y), under, dt);
        var side = _drive.Seen ? _drive.Right > size.X - covered + 1f ? _drive.Top : foot : foot;
        side = MathF.Min(side, _vram.Top);
        // (Across the foot of the screen, on the Drive panel: making up a train, or the time and weather. The panels at the sides stop at
        // it, where that leaves them room.)
        _footOf = (covered, MathF.Min(_drive.Top, _network.Top));
        _consist.Draw(size, driven, MathF.Max(_bar.Height, _hardware.Bottom), _footOf.Bottom, covered);
        var across = _consist.Panel.Seen ? _consist.Panel : _weather.Panel;
        var least = under + 380f * MathF.Min(Style.S(1f), size.X / 1920f);
        if (across.Seen && across.Right > size.X - covered + 1f && across.Top > least)
            side = MathF.Min(side, across.Top);
        // (And those at its left, over the Drive panel where that's under them.)
        var wide = SidePanel.Framed * MathF.Min(Style.S(1f), size.X / 1920f);
        var (leftTop, leftFoot) = (MathF.Max(_bar.Height, _hardware.Bottom), _drive.Seen && _drive.Left < wide ? _drive.Top : foot);
        if (across.Seen && across.Left < wide && across.Top > least)
            leftFoot = MathF.Min(leftFoot, across.Top);
        void Sent(Command command)
        {
            if (link.Send(command) is { } why)
                _messages.Refused(why);
        }

        _vehicle.Draw(size, selected, _selected?.Car ?? -1, selected is not null && simulation.May(selected, link.Player), selected?.Driver == link.Player,
            selected is not null && simulation.Removable(selected, link.Player),
            simulation.Railway.Lines, Sent, () => _selected = null, under, side);
        _couplingWindow.Draw(size, couplingTrain, couplingAt, couplingTrain is not null && simulation.May(couplingTrain, link.Player),
            Sent, () => _coupling = null, under, side);
        var wrecked = _wreck is { } wreckId ? simulation.Wrecks.Shown.FirstOrDefault(w => w.Id == wreckId) : default;
        if (_wreck is not null && wrecked.Car is null)
            _wreck = null;
        // (Putting a car back is placed as a train is: a ghost where a click would put it. Only the host knows what track's torn up.)
        _wreckWindow.Draw(size, _wreck is null ? null : wrecked, simulation.Wrecks.Shown,
            simulation.Remote ? null : site => simulation.Railway.Damage.TornOf(site).Any(), _rerailing is not null, id => _wreck = id, command =>
            {
                if (command is WreckCommand { Action: WreckAction.Rerail } rerail)
                    (_rerailing, _consist.Placing) = (rerail.Wreck, false);
                else
                    Sent(command);
            },
            () => _wreck = null, under, side);
        // (Let go once another's selected some other way, or its tile is.)
        if (_wreck is not null || _coupling is not null || _selected is not null)
            _turntable = null;
        var tabled = _turntable is { } tableId && simulation.Railway.Network.Objects.TryGetValue(tableId, out var turned) ? turned : null;
        if (tabled is null)
            _turntable = null;
        else
            VehiclesBy(tabled);
        _turntableWindow.Draw(size, tabled, simulation, _byTurntable, Sent, () => _turntable = null, under, side);
        _selectedCar = _selected is var (keptId, keptCar) && simulation.Trains.FirstOrDefault(t => t.Id == keptId) is { } kept && keptCar < kept.Cars.Count
            ? kept.Cars[keptCar] : null;
        _followedCar = _followed is var (followId, followCar) && simulation.Trains.FirstOrDefault(t => t.Id == followId) is { } follow && followCar < follow.Cars.Count
            ? follow.Cars[followCar] : null;
        _lamps.Draw(size, driven);
        _exhaustWindow.Draw(size);
        _soundsWindow.Draw(size);
        _hornsWindow.Draw(size, driven, command => link.Send(command), leftTop, leftFoot);
        _warrantWindow.Draw(size, driven, simulation.Signals, command =>
        {
            if (link.Send(command) is { } why)
                _messages.Refused(why);
        }, leftTop, leftFoot);
        _lineupWindow.Draw(size, simulation, role != GameRole.Join);
        var here = world.Terrain?.Source;
        _extraBoardWindow.Draw(size, _routeName ?? "", _extraBoard, here is null ? null : name => Here(here, name), place => Travel(here!, place), leftTop, leftFoot);
        if (role != GameRole.Join)
            _saves.Draw(size, simulation, route, _routeName ?? route, Here(world.Terrain!.Source, ""), leftTop, leftFoot);
        _board.Draw(size, world, simulation, command =>
        {
            var why = link.Send(command);
            if (why is not null && command is ThrowCommand t && simulation.Signals.Unlocked.Contains(t.Junction))
                _messages.Refused(why);
            return why;
        }, role switch { GameRole.Host => "Hosting", GameRole.Join => link.Status is null ? "Connected" : "Disconnected", _ => "Playing alone" });
        TellTrackTime(simulation, driven);
        _map.Draw(size, world, world.Terrain?.Source.ToRoute(_camera.X, _camera.Z));
        if (_shown == View.Cab && _riding is { } riding && (riding.Def.Cab is null || riding.Def.CabEyeWindow))
            _eye.Draw(size, riding.Def, riding.Side);
        _network.Record(dt, driven ?? (_followed is var (followedTrain, _) ? simulation.Trains.FirstOrDefault(t => t.Id == followedTrain) : null), driven is not null,
            world.Terrain is { } ground ? Tiles.Under(ground.Source.ToRoute(_camera.X, _camera.Z)) : null);
    }

    /// Where the camera is, as a place of a name.
    private ExtraBoardPlace Here(TerrainSource source, string name)
    {
        var (east, south) = source.ToRoute(_camera.X, _camera.Z);
        return new ExtraBoardPlace(name, east, _camera.Y, -south, _camera.Yaw * 180f / MathF.PI, _camera.Pitch * 180f / MathF.PI);
    }

    /// The camera taken to a place, flying free there; the trains stay where they are.
    private void Travel(TerrainSource source, ExtraBoardPlace place)
    {
        (_camera.X, _camera.Z) = source.FromRoute((place.East, -place.North));
        // (Never under ground that's in; what's still being read is flown over once it is.)
        _camera.Y = source.TryHeightAt(_camera.X, _camera.Z, out var ground) ? Math.Max(place.Height, ground + FlyCamera.GroundClearance) : place.Height;
        (_view, _camera.Roll, _heard) = (View.Free, 0f, null);
        _fly.Look(place.Yaw * MathF.PI / 180f, place.Pitch * MathF.PI / 180f, 1f, _fly.Speed);
        _shown = View.Free;
    }

    /// Where a train's drawn: joined, another player's as the host had it a little while ago, between its snapshots (TrainPoses.Between);
    /// this player's own, and every train hosting or alone, as it's run here.
    private static TrainPoses.Drawn Drawn(Train train, Simulation simulation, GameLink link) =>
        link is ClientLink { Clock: { Shown: { } shown } clock } && train.Driver != link.Player
            ? TrainPoses.Between(train, simulation.Railway, shown, simulation.Tick + clock.Offset, simulation.Alpha)
            : TrainPoses.Live(train, simulation.Alpha);

    /// The wrecked cars drawn with the trains (Wrecks.Shown), each as it lies: its trucks and couplers where they'd be under it on the
    /// track, all turned with it. Keyed below nought, apart from the trains' vehicles. And what's coming off each (its fire, leak, dust,
    /// blast) as a plume.
    private void AddWrecks(Simulation simulation, List<WreckPlume> plumes)
    {
        var coupler = VehicleLibrary.Coupler;
        var turnRound = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.PI);
        plumes.Clear();
        foreach (var wreck in simulation.Wrecks.Shown)
        {
            var (car, def, turn) = (wreck.Car, wreck.Car.Def, wreck.Turn);
            if (wreck.Fire > 0f || wreck.Leak > 0f || wreck.Dust > 0f || wreck.Blast > 0f)
            {
                var along = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, turn);
                var up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, turn);
                plumes.Add(new WreckPlume(wreck.Id, wreck.At, new float3(along.X, along.Y, along.Z), new float3(up.X, up.Y, up.Z), (float)def.Length,
                    wreck.Fire, wreck.Leak, wreck.Dust, wreck.Blast));
            }

            PartPose At(float y, double z, System.Numerics.Quaternion facing)
            {
                var p = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(0f, y, (float)z), turn);
                return new PartPose((wreck.At.X + p.X, wreck.At.Y + p.Y, wreck.At.Z + p.Z), facing);
            }

            var pivot = def.Length * 0.5 - coupler.Reach;
            _poses.Add(new VehiclePose(-1 - wreck.Id, def.Id, car.Livery.Model, def.Hide, def.Trucks is { } trucks ? VehicleLibrary.TruckModel(trucks) : null, coupler.Model,
                new PartPose(wreck.At, turn), At(0f, def.FrontTruck, turn), At(0f, def.RearTruck, turn), 0.0, 0.0,
                At((float)coupler.Height, pivot, turn), At((float)coupler.Height, -pivot, turn * turnRound), 0.0,
                Number: VehiclePose.NumberOf(car.RoadNumber), Length: (float)def.Length, Loads: CarLoads.Of(car)));
        }
    }

    /// The selected wreck's cars, and the track it tore up (only the host knows that), for its outline (WorldRenderer.SelectedWreck);
    /// none while no wreck's selected.
    private (IReadOnlyList<long>, IReadOnlyList<((double X, double Y, double Z), (double X, double Y, double Z), bool)>)? WreckOutline(Simulation simulation)
    {
        _wreckCars.Clear();
        _wreckTorn.Clear();
        if (_wreck is not { } id || simulation.Wrecks.Shown.FirstOrDefault(w => w.Id == id) is not { Car: not null } picked)
            return null;
        foreach (var w in simulation.Wrecks.Shown)
            if (w.Site == picked.Site)
                _wreckCars.Add(-1 - w.Id);
        const double Step = 1.0;
        foreach (var (segmentId, lo, hi) in simulation.Railway.Damage.TornOf(picked.Site))
        {
            if (!simulation.Railway.Network.Segments.TryGetValue(segmentId, out var segment))
                continue;
            var leg = new Leg(segment, true);
            var steps = Math.Max(1, (int)Math.Ceiling((hi - lo) / Step));
            for (var k = 0; k <= steps; k++)
            {
                var (at, way) = simulation.Railway.Place(leg, lo + (hi - lo) * k / steps);
                _wreckTorn.Add((at, way, k == 0));
            }
        }

        return (_wreckCars, _wreckTorn);
    }

    private readonly List<long> _wreckCars = [];
    private readonly List<((double X, double Y, double Z), (double X, double Y, double Z), bool)> _wreckTorn = [];

    /// The road vehicles drawn with the trains (RoadTraffic.Shown): bodies only, no trucks or couplers. Keyed below the wrecks.
    private void AddTraffic(Simulation simulation)
    {
        foreach (var v in simulation.Traffic.Shown)
        {
            if (RoadVehicleDef.Find(v.Vehicle) is not { } def)
                continue;
            var body = new PartPose(v.At, v.Turn);
            var key = -TrafficKeys - v.Id * TrainPoses.KeysPerTrain;
            _poses.Add(new VehiclePose(key, def.Id, def.Model, [], null, "", body, body, body, 0.0, 0.0, body, body, 0.0, Parts: def.Parts));
            if (v.Trailer is var (at, turn) && def.Trailer is { } trailer)
            {
                var part = new PartPose(at, turn);
                _poses.Add(new VehiclePose(key - 1, def.Id, trailer.Model, [], null, "", part, part, part, 0.0, 0.0, part, part, 0.0, Parts: trailer.Parts));
            }
        }
    }

    /// Where road vehicles' keys start (below nought, under the wrecks'): each has a train's worth of its own (its trailer's the next
    /// after its own), so one whose model's still being read is waited for alone, not with all the rest hidden till it's in.
    private const long TrafficKeys = 1L << 40;

    /// The wrecked car the ray from the camera through the pointer meets first (its wreck id, how far along the ray): each taken as a
    /// box round its body as a vehicle on the track is.
    private (int Id, double Along)? WreckUnderPointer(TerrainSource source, Simulation simulation, float2 size)
    {
        var ray = PointerRay(size);
        (int Id, double Along)? best = null;
        foreach (var wreck in simulation.Wrecks.Shown)
        {
            var (from, way) = RayInto(source, new PartPose(wreck.At, wreck.Turn), ray);
            var half = wreck.Car.Def.Length * 0.5;
            if (Slab(from, way, new System.Numerics.Vector3((float)-PickHalfWidth, 0f, (float)-half), new System.Numerics.Vector3((float)PickHalfWidth, (float)PickHeight, (float)half))
                    is { } along && (best is null || along < best.Value.Along))
                best = (wreck.Id, along);
        }

        return best;
    }

    /// The vehicle the ray from the camera through the pointer meets first (its train's id, its place in it): each vehicle taken as a box
    /// round its body (as long as it is, PickHalfWidth either side, PickHeight over its origin), turned as its body is.
    private ((int Train, int Car) Vehicle, double Along)? VehicleUnderPointer(TerrainSource source, float2 size)
    {
        var ray = PointerRay(size);
        (long Key, double Along)? best = null;
        foreach (var pose in _poses)
        {
            if (pose.Key < 0 || VehicleLibrary.Find(pose.Vehicle) is not { } def)
                continue;
            var (from, way) = RayInto(source, pose.Body, ray);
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
        foreach (var pose in _poses.Where(p => p.Key >= 0))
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
        if (Bindings.Pressed("View.Cab"))
            _view = View.Cab;
        if (Bindings.Pressed("View.Follow"))
            _view = View.Orbit;
        if (Bindings.Pressed("View.Free"))
            _view = View.Free;
        if (Bindings.Pressed("View.Tags"))
            _tags = (Tags)(((int)_tags + 1) % 3);
        var step = Bindings.Pressed("View.Ahead") ? -1 : Bindings.Pressed("View.Behind") ? 1 : 0;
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

    /// The flashlight (WorldRenderer.Flashlight): F tapped turns it on or off; the mouse wheel turned while F's held makes it brighter or
    /// dimmer (turning it on), the wheel then not the camera's.
    private void Flashlight(RouteWorld world)
    {
        var io = ImGui.GetIO();
        var held = Bindings.Down("View.Flashlight");
        if (held && !_flashHeld)
            _flashTurned = false;
        if (held && io.MouseWheel != 0f)
        {
            _flashBright = Math.Clamp(_flashBright * MathF.Pow(FlashStep, io.MouseWheel), FlashLeast, FlashMost);
            (_flashOn, _flashTurned) = (true, true);
            io.MouseWheel = 0f;
        }

        if (!held && _flashHeld && !_flashTurned)
            _flashOn = !_flashOn;
        _flashHeld = held;
        world.Renderer!.Flashlight = _flashOn ? _flashBright : 0f;
    }

    /// Whether the flashlight's on, how bright (a share of its full), whether F was held last frame and whether the wheel's turned
    /// while it's held.
    private bool _flashOn, _flashHeld, _flashTurned;
    private float _flashBright = 1f;

    /// How much brighter each notch of the wheel makes the flashlight, and how dim and how bright it goes.
    private const float FlashStep = 1.25f, FlashLeast = 0.005f, FlashMost = 4f;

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
        // (Heard from inside the cab while it's ridden in, as Run8's InsideCab has it; less so as its windows or door open, and not at all
        // with one wide open.)
        Emitter.Cab = _shown == View.Cab ? 1f - _cabOpened : 0f;
    }

    /// The engine ridden in, in the cab view: its kind, and which way its X goes on the screen looking ahead along it (+1 to the right).
    private (VehicleDef Def, float Side)? _riding;

    /// The engine ridden in, in the cab view, whose livery has a cab model: its key (VehiclePose.Key) and that model (VehicleMeshes.Cab).
    private (long Key, string Model)? _cabModel;

    /// The lever of the cab ridden in being moved by hand (held down on it): its name, where it was grabbed (in its body's own axes,
    /// from its origin), how far it was set then, and how far the pointer's moved it to.
    private (string Name, System.Numerics.Vector3 Grab, float From, float Value)? _handling;

    /// Where each of the cab ridden in's levers is shown (its name's), eased to where it's set once it's let go; and the clicks of its
    /// notches still sounding.
    private readonly Dictionary<string, float> _leversShown = [];
    private readonly List<Emitter> _clicks = [];

    /// How fast a lever let go eases to its notch (how quickly what's left of the way dies away, each second).
    private const float LeverEase = 18f;

    /// The cab ridden in's controls worked by hand (only the driver's, in their own train): the one under the pointer outlined (filled
    /// in the accent colour); held down on, a lever follows the pointer round its pivot, its control set to where it rests there (the
    /// notch nearest, or as it's put where it's free: Controls.Nearest; each notch clicking as it's reached), and let go, it eases
    /// there; a pull lever's pulled while it's held (the horn blown; the bell rung or stopped as it's pushed) and springs back. A lever
    /// let go stays where it rests while its control's as that leaves it (the auto brake's FS, SUP and HO ask the same), else it's
    /// shown as its control's set. Whether the pointer's on one (or moving one): a click's taken.
    private bool CabHand(RouteWorld world, TerrainSource source, Simulation simulation, float2 size, Train? driven, bool pointing, float dt,
        Action<Command> send)
    {
        var vehicles = world.Renderer!.Vehicles;
        vehicles.HoveredControl = null;
        _hinted = null;
        if (_cabModel is not var (cabKey, _) || vehicles.CabControls is not { } controls || _poses.FirstOrDefault(p => p.Key == cabKey) is not { } pose
            || simulation.Trains.FirstOrDefault(t => t.Id == cabKey / TrainPoses.KeysPerTrain) is not { } train)
        {
            (_handling, _hornHeld, _crossingHeld) = (null, false, false);
            _leversShown.Clear();
            _leversRest.Clear();
            _worked.Clear();
            _leversSet.Clear();
            _pulses.Clear();
            (_hornWas, _bellWas) = (false, null);
            vehicles.CabLevers.Clear();
            (_cabUnit, _brakeWas) = (null, null);
            return false;
        }

        var car = (int)(cabKey % TrainPoses.KeysPerTrain);
        var unit = car < train.Cars.Count ? train.Cars[car].Systems : null;
        _cabUnit = unit is null ? null : new CabUnit(train, car, unit, send);

        var mine = driven is not null && driven.Id == train.Id && driven.Id == _controlsFor;
        var set = mine ? _controls : train.Controls;
        BrakeAir(mine);
        // (The ray through the pointer in the engine's own axes, from its body's origin.)
        var (from, way) = RayInto(source, pose.Body, PointerRay(size));

        var taken = false;
        if (_handling is { } held)
        {
            var lever = Array.Find(controls.Levers, l => l.Name == held.Name);
            if (lever is null || !mine || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (lever is { Pull: false })
                    _leversRest[lever.Name] = Highball.World.Controls.Nearest(lever, held.Value);
                (_hornHeld, _crossingHeld) = (false, false);
                _handling = null;
            }
            else
            {
                _notchWait = Math.Max(_notchWait - dt, 0f);
                if (!lever.Pull && Highball.World.Controls.TurnedFrom(lever, vehicles.PivotOf(lever), held.Grab, from, way) is { } turned)
                {
                    _handling = held = held with { Value = Math.Clamp(held.From + turned * Highball.World.Controls.PerRadian(lever) / lever.Stiff, lever.Low, lever.High) };
                    var want = Paced(lever, Highball.World.Controls.Nearest(lever, held.Value));
                    Work(lever, want);
                    // (The throttle, dynamic brake or reverser held where its control stays (its interlock, or a notch at a time), shown there.)
                    if (lever.Name is "Throttle" or "Dynamic" or "Reverser" && SetOf(lever, _controls) is var setAt && setAt != Highball.World.Controls.Nearest(lever, held.Value))
                        _handling = held with { Value = setAt };
                }

                _hinted = lever.Name;
                taken = true;
            }
        }
        else if (pointing && (mine ? vehicles.ControlUnder(from, way) : null) is var pointed
            && vehicles.OpenUnder(from, way) is var opening && (pointed is not null || opening is not null))
        {
            // (Whichever's nearer: a control, or a part that opens (anyone in the cab may open it), opened or shut as it's clicked.)
            if (opening is var (part, at) && (pointed is not var (_, leverAt) || at < leverAt))
            {
                _hinted = part.Name;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    if (!_opensWanted.TryGetValue(cabKey, out var wanted))
                        _opensWanted[cabKey] = wanted = [];
                    if (vehicles.CabOpens is { } opens)
                    {
                        _opensOf[cabKey] = opens;
                        opens.Want(wanted, part.Name, !wanted.GetValueOrDefault(part.Name));
                    }
                }
            }
            else if (pointed is var (under, along))
            {
                _hinted = under.Name;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    var now = _leversShown.TryGetValue(under.Name, out var shown) ? shown : SetOf(under, set);
                    _handling = (under.Name, from + way * along, now, under.Pull ? under.High : now);
                    _worked[under.Name] = now;
                    if (under.Pull)
                        Pulled(under);
                }
            }

            taken = true;
        }

        // (The pull levers worked otherwise than by hand, pulled and heard as they are by hand: the horn's held out while the horn's blown
        // (its key, or the bell's own pull), the bell's pulled as the bell's rung or stopped (its key, the F1 panel, or an automatic bell
        // rung by the horn), and the others as their keys are pressed.)
        foreach (var name in _pulses.Keys.ToArray())
            if ((_pulses[name] -= dt) <= 0f)
                _pulses.Remove(name);
        if (mine)
        {
            if (_controls.Horn && !_hornWas)
                PullSound(controls, "Horn");
            if (_bellWas is { } bellWas && _controls.Bell != bellWas)
                Pulse(controls, "Bell");
            foreach (var (verb, names) in PullKeys)
                if (Bindings.Pressed(verb))
                    foreach (var name in names)
                        Pulse(controls, name);
            (_hornWas, _bellWas) = (_controls.Horn, _controls.Bell);
        }
        else
            (_hornWas, _bellWas) = (false, null);

        var ease = 1f - MathF.Exp(-LeverEase * dt);
        foreach (var lever in controls.Levers)
        {
            var handled = _handling is { } h && h.Name == lever.Name;
            if (mine)
                Clicked(lever, unit, handled);
            var pulled = lever.Pull && (lever.Name == "Horn" && set.Horn || _pulses.ContainsKey(lever.Name));
            var target = handled ? _handling!.Value.Value
                : pulled ? lever.High
                : UnitSetOf(lever, unit) is { } onUnit ? onUnit
                : _leversRest.TryGetValue(lever.Name, out var rest) && Same(lever, rest, set) ? rest
                : SetOf(lever, set);
            var shown = handled && !lever.Pull || !_leversShown.TryGetValue(lever.Name, out var was) ? target : was + (target - was) * ease;
            _leversShown[lever.Name] = shown;
            vehicles.CabLevers[lever.Name] = shown;
        }

        // (The control under the pointer (or held) outlined, and its hint shown, as the settings ask.)
        var settings = RailWerkz.Core.Settings.Settings.Current;
        if (settings.ControlSilhouettes)
            vehicles.HoveredControl = _hinted;
        if (settings.ControlHints && _hinted is { } hinted)
            Hint(ControlHints.Of(hinted));
        return taken;
    }

    /// The cab control under the pointer this frame (or held), by its name.
    private string? _hinted;

    /// Whether each locomotive's parts that open are wanted open (by its key, then the part's name: Opens.Part.Name), as they've been
    /// clicked; each eased there over OpenTime seconds (VehicleMeshes.Opened).
    private readonly Dictionary<long, Dictionary<string, bool>> _opensWanted = [];

    /// Each of those locomotives' parts that open (what each needs open first).
    private readonly Dictionary<long, Opens> _opensOf = [];

    private const float OpenTime = 1.2f;

    /// How far open the cab ridden in's widest open window or door is (0 all shut to 1).
    private float _cabOpened;

    /// The parts that open eased towards where they're wanted, a locomotive's let go once all its are shut (and one gone, gone).
    private void EaseOpens(VehicleMeshes vehicles, Simulation simulation, float dt)
    {
        foreach (var key in _opensWanted.Keys.ToArray())
        {
            var wanted = _opensWanted[key];
            if (!simulation.Trains.Any(t => t.Id == key / TrainPoses.KeysPerTrain))
            {
                _opensWanted.Remove(key);
                _opensOf.Remove(key);
                vehicles.Opened.Remove(key);
                continue;
            }

            if (!vehicles.Opened.TryGetValue(key, out var shown))
                vehicles.Opened[key] = shown = [];
            var opens = _opensOf.GetValueOrDefault(key);
            foreach (var (name, open) in wanted)
                if (opens is null || opens.Free(name, open, shown))
                    shown[name] = Math.Clamp(shown.GetValueOrDefault(name) + (open ? dt : -dt) / OpenTime, 0f, 1f);
            if (wanted.Values.All(open => !open) && shown.Values.All(v => v <= 0f))
            {
                _opensWanted.Remove(key);
                _opensOf.Remove(key);
                vehicles.Opened.Remove(key);
            }
        }

        _cabOpened = _cabModel is { } cab && vehicles.Opened.TryGetValue(cab.Key, out var opened)
            ? opened.Where(o => o.Key.StartsWith("Window", StringComparison.Ordinal) || o.Key == "CabDoor").Select(o => o.Value).DefaultIfEmpty(0f).Max()
            : 0f;
    }

    /// The throttle, dynamic brake and reverser moved by hand a notch at a time, NotchGap seconds at least apart, however fast they're
    /// swung (each notch's click heard, not all at once): where a lever's put on its way to where it's wanted (a notch nearest it).
    private float Paced(Highball.World.Controls.Lever lever, float want)
    {
        if (lever.Name is not ("Throttle" or "Dynamic" or "Reverser") || lever.Notches.Length < 2)
            return want;
        var notches = lever.Notches;
        int IndexOf(float v)
        {
            var best = 0;
            for (var k = 1; k < notches.Length; k++)
                if (MathF.Abs(notches[k] - v) < MathF.Abs(notches[best] - v))
                    best = k;
            return best;
        }

        var (at, to) = (IndexOf(SetOf(lever, _controls)), IndexOf(want));
        if (at == to)
            return want;
        if (_notchWait > 0f)
            return notches[at];
        _notchWait = NotchGap;
        return notches[at + Math.Sign(to - at)];
    }

    private const float NotchGap = 0.12f;

    /// How long till the throttle, dynamic brake or reverser can be put another notch (Paced).
    private float _notchWait;

    /// A control point's signal under the pointer: a card just over it with what it shows now (and why), and how it's set.
    private static void SignalHint(Simulation simulation, TrackSignal signal)
    {
        var shown = simulation.Signals.Shown(signal);
        var control = simulation.Signals.ControlOf(signal.Id) switch
        {
            SignalControl.Fleet => "fleeted (clear for every train)",
            SignalControl.Proceed => "cleared once (for one train)",
            SignalControl.CallOn => "called on",
            _ => "held at Stop",
        };
        string[] lines =
        [
            $"Signal {signal.Id}: {shown.Aspect?.Name ?? "Stop"}" + (shown.Why.Length > 0 ? $" ({shown.Why})" : ""),
            $"Now {control}",
        ];
        var list = ImGui.GetForegroundDrawList();
        var (font, height, line, pad) = (MonoBold, S(12f), S(16f), new float2(S(8f), S(5f)));
        var width = lines.Max(l => Canvas.TextSize(font, height, l).X);
        var box = new float2(width, line * lines.Length - (line - height));
        var pointer = ImGui.GetMousePos();
        var min = new float2(pointer.X - box.X * 0.5f, pointer.Y - S(22f) - box.Y) - pad;
        list.AddRectFilled(min, min + box + pad * 2f, Surface.WithAlpha(0.9f), S(4f));
        list.AddRect(min, min + box + pad * 2f, Stroke, S(4f));
        for (var k = 0; k < lines.Length; k++)
            Canvas.Text(list, font, height, min + pad + new float2(0f, line * k), Text, lines[k]);
    }

    /// A control's hint: a card as a vehicle's tag is, just over the pointer.
    private static void Hint(string words)
    {
        var list = ImGui.GetBackgroundDrawList();
        var (font, height, pad) = (MonoBold, S(12f), new float2(S(6f), S(3f)));
        var text = Canvas.TextSize(font, height, words);
        var pointer = ImGui.GetMousePos();
        var min = new float2(pointer.X - text.X * 0.5f, pointer.Y - S(18f) - text.Y) - pad;
        list.AddRectFilled(min, min + text + pad * 2f, Surface.WithAlpha(0.85f), S(4f));
        list.AddRect(min, min + text + pad * 2f, Stroke, S(4f));
        Canvas.Text(list, font, height, min + pad, Text, words);
    }

    /// The cab's horn lever held (blowing the horn, as its key does).
    private bool _hornHeld, _crossingHeld;

    /// Bail-off's key held last frame (so letting it go lets bail-off go).
    private bool _bailKey;

    /// The cab's acknowledge button pushed (or its key) since the alerter last looked.
    private bool _acknowledged;

    /// Where each of the cab ridden in's levers was last let go (by its name).
    private readonly Dictionary<string, float> _leversRest = [];

    /// How far a lever's control is set (as its lever has it): the reverser reverse, neutral and forward from 0; the dynamic brake off,
    /// set up, then its notches 1 to 8 from 2 (DynamicSetUp: set up, not braking); the auto brake (its notches REL, MIN, FS, SUP, HO and
    /// EMER) released, from MIN to FS as far as its reduction, at FS for a full service, at EMER in emergency; the independent from
    /// released to full along its whole way; the sander and the lead sand off or on; the headlight switches off, dim or bright; a pull lever at rest.
    private static float SetOf(Highball.World.Controls.Lever lever, TrainControls set)
    {
        var n = lever.Notches;
        return lever.Name switch
        {
            "Throttle" => set.Notch,
            "Reverser" => set.Reverser + 1,
            "Dynamic" => Driving.DynamicPlace(set),
            "Automatic" when n.Length == 6 => set.Emergency ? n[5] : Driving.Service(set) is { } service ? n[1] + (float)service * (n[2] - n[1]) : n[0],
            "Independent" => lever.Low + (float)Math.Clamp(set.Independent, 0.0, 1.0) * (lever.High - lever.Low),
            "Sand" => set.Sand ? lever.High : lever.Low,
            "LeadSand" => set.LeadSand ? lever.High : lever.Low,
            "Front" => LampSwitch(lever, set.Front),
            "Rear" => LampSwitch(lever, set.Rear),
            "Ditch" when lever.Notches.Length == 3 => set.DitchFlash ? lever.Low : set.Ditch ? lever.High : lever.Notches[1],
            "Ditch" => set.Ditch ? lever.High : lever.Low,
            _ => Drawn(lever),
        };
    }

    /// Where a lever stands as its model's drawn (its turn or slide nothing): where a switch that sets nothing of the game's starts.
    private static float Drawn(Highball.World.Controls.Lever lever) => lever.Angles[1] == lever.Angles[0] ? lever.Low
        : Math.Clamp(lever.Low - lever.Angles[0] / (lever.Angles[1] - lever.Angles[0]) * (lever.High - lever.Low), lever.Low, lever.High);

    /// The cab ridden in's own engine's switches its levers set (the engine's, not the train's controls), each by its lever's name: a
    /// breaker of its own (LocoAction), or a switch (LocoSwitch).
    private static readonly Dictionary<string, LocoAction> UnitBreakers = new()
    {
        ["Control"] = LocoAction.Control,
        ["FuelPump"] = LocoAction.FuelPump,
    };

    private static readonly Dictionary<string, LocoSwitch> UnitSwitches = new()
    {
        ["EngineRun"] = LocoSwitch.EngineRun,
        ["GenField"] = LocoSwitch.GenField,
        ["DynamicBrake"] = LocoSwitch.DynamicBrake,
        ["ShortHoodHeadlights"] = LocoSwitch.ShortHoodHeadlights,
        ["LongHoodHeadlights"] = LocoSwitch.LongHoodHeadlights,
        ["EngineControl"] = LocoSwitch.EngineControl,
        ["MuHeadlights"] = LocoSwitch.MuLights,
    };

    /// Where a lever stands for its engine's switch as it's set (a breaker in at its last notch, out at its first; the engine control
    /// switch at its notch, jog to run; the MU headlight setup switch at its knob's place: Driving.MuKnob); none, a lever that sets none.
    private static float? UnitSetOf(Highball.World.Controls.Lever lever, LocoSystems? unit)
    {
        if (unit is null)
            return null;
        if (UnitBreakers.TryGetValue(lever.Name, out var action))
            return (action == LocoAction.Control ? unit.ControlBreaker : unit.FuelPumpBreaker) ? lever.High : lever.Low;
        if (!UnitSwitches.TryGetValue(lever.Name, out var s))
            return null;
        return s switch
        {
            LocoSwitch.MuLights => Driving.MuKnobPlace(unit),
            LocoSwitch.EngineControl => unit.SwitchAt(s),
            _ => unit.In(s) ? lever.High : lever.Low,
        };
    }

    /// A lever's engine's switch set where it rests (Driving: sent as the driver's command, if it isn't so already).
    private static void UnitApply(Highball.World.Controls.Lever lever, float value, CabUnit cab)
    {
        var on = value >= (lever.Low + lever.High) * 0.5f;
        var at = (int)MathF.Round(value);
        if (UnitBreakers.TryGetValue(lever.Name, out var action))
            Driving.Breaker(cab, action, on);
        else if (UnitSwitches.TryGetValue(lever.Name, out var s))
        {
            if (s == LocoSwitch.MuLights)
                Driving.MuKnobTo(cab, at);
            else
                Driving.Switch(cab, s, s == LocoSwitch.EngineControl ? at : on ? 1 : 0);
        }
    }

    /// The levers that set the train's controls (SetOf, Apply and Of know them); any other sets its engine's switches (UnitSetOf), or
    /// nothing of the game's, and stays where it's put.
    private static readonly HashSet<string> TrainLevers = ["Throttle", "Reverser", "Dynamic", "Automatic", "Independent", "Sand", "LeadSand", "Front", "Rear", "Ditch"];

    /// Where a headlight switch stands for a headlight as it's switched: off at its first notch, dim at its middle, bright at its last
    /// (medium, which the drive window sets but the switch hasn't, shown between dim and bright).
    private static float LampSwitch(Highball.World.Controls.Lever lever, Headlight h) => lever.Low + (lever.High - lever.Low) * h switch
    {
        Headlight.Dim => 0.5f,
        Headlight.Medium => 0.75f,
        Headlight.Bright => 1f,
        _ => 0f,
    };

    /// A headlight as its switch sets it where it rests.
    private static Headlight LampSwitched(Highball.World.Controls.Lever lever, float value)
    {
        var share = (value - lever.Low) / (lever.High - lever.Low);
        return share < 0.25f ? Headlight.Off : share < 0.75f ? Headlight.Dim : Headlight.Bright;
    }

    /// A lever's controls put where it rests at a value (the throttle and dynamic brake as the drive window sets them: either out of
    /// off, the other's let off; the auto brake's SUP and HO a full service as its FS, EMER an emergency).
    private static void Apply(Highball.World.Controls.Lever lever, float value, TrainControls c)
    {
        var n = lever.Notches;
        switch (lever.Name)
        {
            case "Throttle":
                Driving.Throttle(c, (int)MathF.Round(value));
                break;
            case "Reverser":
                Driving.Reverser(c, (int)MathF.Round(value) - 1);
                break;
            case "Dynamic":
                Driving.Dynamic(c, (int)MathF.Round(value));
                break;
            case "Automatic" when n.Length == 6:
                if (value >= (n[4] + n[5]) * 0.5f)
                    Driving.Emergency(c);
                else if (value >= n[1])
                    Driving.ServiceAt(c, (value - n[1]) / (n[2] - n[1]));
                else
                    Driving.Release(c);
                break;
            case "Independent":
                Driving.Independent(c, (value - lever.Low) / (lever.High - lever.Low));
                break;
            case "Sand":
                c.Sand = value >= (lever.Low + lever.High) * 0.5f;
                break;
            case "LeadSand":
                c.LeadSand = value >= (lever.Low + lever.High) * 0.5f;
                break;
            case "Front":
                c.Front = LampSwitched(lever, value);
                break;
            case "Rear":
                c.Rear = LampSwitched(lever, value);
                break;
            case "Ditch" when lever.Notches.Length == 3:
                // (A three-way ditch switch: flashing, off, on.)
                (c.DitchFlash, c.Ditch) = (value < (lever.Notches[0] + lever.Notches[1]) * 0.5f, value > (lever.Notches[1] + lever.Notches[2]) * 0.5f);
                break;
            case "Ditch":
                c.Ditch = value >= (lever.Low + lever.High) * 0.5f;
                break;
        }
    }

    /// What of the controls a lever sets (to tell whether moving it changed them).
    private static (double, bool) Of(Highball.World.Controls.Lever lever, TrainControls c) => lever.Name switch
    {
        "Throttle" => (c.Notch, false),
        "Reverser" => (c.Reverser, false),
        "Dynamic" => (c.Dynamic, false),
        "Automatic" => (c.Automatic, c.Emergency),
        "Independent" => (c.Independent, false),
        "Sand" => (c.Sand ? 1.0 : 0.0, false),
        "LeadSand" => (c.LeadSand ? 1.0 : 0.0, false),
        "Front" => ((double)c.Front, false),
        "Rear" => ((double)c.Rear, false),
        "Ditch" => (c.Ditch ? 1.0 : 0.0, c.DitchFlash),
        _ => (0.0, false),
    };

    /// Whether a lever resting at a value leaves its controls as they're set (tried on a copy kept for it).
    private static bool Same(Highball.World.Controls.Lever lever, float value, TrainControls set)
    {
        Tried.Set(set);
        Apply(lever, value, Tried);
        return Of(lever, Tried) == Of(lever, set);
    }

    private static readonly TrainControls Tried = new();

    /// A lever's controls (or its engine's switch) set where it rests by hand; a notch's click sounded as it's reached (not along a free
    /// stretch): a toggle's sound on as it's put up its notches, off as it's put down them.
    private void Work(Highball.World.Controls.Lever lever, float value)
    {
        var was = _worked.TryGetValue(lever.Name, out var last) ? last : value;
        _worked[lever.Name] = value;
        bool changed;
        if (TrainLevers.Contains(lever.Name))
        {
            var before = Of(lever, _controls);
            Apply(lever, value, _controls);
            changed = Of(lever, _controls) != before;
        }
        else
        {
            changed = value != was;
            if (changed && _cabUnit is { } cab)
                UnitApply(lever, value, cab);
        }

        if (changed && lever.Sound is { } sound && !lever.Free.Any(f => value > f.From && value < f.To))
            Click(sound == ToggleOn && value < was ? ToggleOff : sound);
    }

    private const string ToggleOn = "event:/Cab/ToggleOn", ToggleOff = "event:/Cab/ToggleOff";

    /// Where each lever's control (or its engine's switch) was set last frame, by its name.
    private readonly Dictionary<string, float> _leversSet = [];

    /// A lever's control changed without its hand on it (by a key, or the F1 panel): its notch's click, as Work sounds it by hand (not
    /// along a free stretch; a toggle's off as it's put down). Held by hand, Work's already sounded it.
    private void Clicked(Highball.World.Controls.Lever lever, LocoSystems? unit, bool handled)
    {
        if (lever.Pull)
            return;
        float? at = UnitSetOf(lever, unit) ?? (TrainLevers.Contains(lever.Name) ? SetOf(lever, _controls) : null);
        if (at is not { } value)
            return;
        var known = _leversSet.TryGetValue(lever.Name, out var was);
        _leversSet[lever.Name] = value;
        if (handled || !known || value == was || lever.Sound is not { } sound || lever.Free.Any(f => value > f.From && value < f.To))
            return;
        Click(sound == ToggleOn && value < was ? ToggleOff : sound);
    }

    /// The keys that work a cab's pull levers (other than the horn and the bell, which follow their controls), and the levers' names
    /// (the IFD's and the PTC's on either screen).
    private static readonly (string Verb, string[] Names)[] PullKeys =
    [
        ("Alerter.Acknowledge", ["CabSignalAck"]), ("Ifd.F1", ["Ifd1_F1", "Ifd2_F1"]), ("Ifd.1", ["Ifd1_1", "Ifd2_1"]),
        ("Ptc.1", ["Ptc1_1", "Ptc2_1"]), ("Ptc.2", ["Ptc1_2", "Ptc2_2"]), ("Ptc.3", ["Ptc1_3", "Ptc2_3"]), ("Ptc.4", ["Ptc1_4", "Ptc2_4"]),
        ("Ptc.5", ["Ptc1_5", "Ptc2_5"]), ("Ptc.6", ["Ptc1_6", "Ptc2_6"]), ("Ptc.7", ["Ptc1_7", "Ptc2_7"]), ("Ptc.8", ["Ptc1_8", "Ptc2_8"]),
        ("Ptc.Dim", ["Ptc1_Dim", "Ptc2_Dim"]),
        ("Unit.EngineStart", ["EngineStart"]), ("Unit.FuelTrip", ["EmergencyFuelTrip"]),
    ];

    /// How long a pull lever worked other than by hand stays pulled out (seconds), and those pulled now with how long they've left.
    private const float PulseSeconds = 0.25f;
    private readonly Dictionary<string, float> _pulses = [];

    /// Whether the horn was blown and the bell rung last frame, as this player has them (the bell's none till it's known, so a cab
    /// got into doesn't sound it).
    private bool _hornWas;
    private bool? _bellWas;

    /// A pull lever of the cab's pulled out for a moment, and its sound.
    private void Pulse(Highball.World.Controls controls, string name)
    {
        if (Array.Find(controls.Levers, l => l.Pull && l.Name == name) is null)
            return;
        _pulses[name] = PulseSeconds;
        PullSound(controls, name);
    }

    /// A pull lever's sound, as it's pulled by hand (none if the cab has no such lever).
    private void PullSound(Highball.World.Controls controls, string name)
    {
        if (Array.Find(controls.Levers, l => l.Pull && l.Name == name) is { Sound: { } sound })
            Click(sound);
    }

    /// Where each lever of the cab ridden in was last worked to (by its name), from where it stood as it was taken hold of.
    private readonly Dictionary<string, float> _worked = [];

    /// The cab ridden in: its train, which car it is, its engine's systems, and where its commands go.
    private CabUnit? _cabUnit;

    /// What driving works on, with a unit's own switches worked on the one given (Driving): the player's controls, the alerter's
    /// acknowledge, the distance counter.
    private Drive Drive(CabUnit? unit) => new()
    {
        Controls = _controls,
        Unit = unit,
        Acknowledge = () => _acknowledged = true,
        CounterPress = _counter.Press,
        CounterSwitch = _counter.Switch,
        PtcPress = PtcPressed,
    };

    /// Whether the cab ridden in has stock screens (CabScreens), and if so, whether its desk screens are GE's Evolution ones; none, none.
    private bool? RiddenScreens()
    {
        if (_cabModel is not var (key, _) || _simulation?.Trains.FirstOrDefault(t => t.Id == key / TrainPoses.KeysPerTrain) is not { } train
            || key % TrainPoses.KeysPerTrain >= train.Cars.Count || train.Cars[(int)(key % TrainPoses.KeysPerTrain)] is not { Def.Screens: { } files } car)
            return null;
        return files.IfdOf(car.RoadNumber) is { } file && Path.GetFileNameWithoutExtension(file).Contains("Evo", StringComparison.OrdinalIgnoreCase);
    }

    /// A key of the PTC's pressed (Ptc.Press), its screen drawn afresh at once.
    private void PtcPressed(int key)
    {
        _ptc.Press(key);
        _ptcIn = 0f;
    }

    /// A pull lever pulled: the horn blown while it's held, the bell rung (or stopped) as it's pushed, a sander button's sand switched; an IFD's F1 the distance counter
    /// started or reset, its 1 key switched up or down; a PTC's keys pressed; ENGINE START the engine started (with its engine control switch at start),
    /// EMERGENCY FUEL TRIP it stopped; its sound as it's pulled.
    private void Pulled(Highball.World.Controls.Lever lever)
    {
        switch (lever.Name)
        {
            case "Horn":
                (_hornHeld, _hornWas) = (true, true);
                break;
            case "CrossingLight":
                _crossingHeld = true;
                break;
            case "Bell":
                Driving.Do("Bell", Drive(_cabUnit));
                _bellWas = _controls.Bell;
                break;
            case "CabSignalAck":
                Driving.Do("Alerter.Acknowledge", Drive(_cabUnit));
                break;
            case "Sand":
                // (A sander button, pushed to switch the sand on or off: held in while it's on.)
                Driving.Do("Sand", Drive(_cabUnit));
                break;
            case ['I', 'f', 'd', '1' or '2', '_', .. var key] when RiddenScreens() is { } evo:
                _screens.Press(lever.Name[3] - '0', key, evo, _counter);
                _screensIn = 0f;
                break;
            case "Ifd1_F1" or "Ifd2_F1":
                Driving.Do("Ifd.F1", Drive(_cabUnit));
                break;
            case "Ifd1_1" or "Ifd2_1":
                Driving.Do("Ifd.1", Drive(_cabUnit));
                break;
            case ['P', 't', 'c', '1' or '2', '_', .. var key]:
                Driving.Do("Ptc." + key, Drive(_cabUnit));
                break;
            case "EngineStart":
                Driving.Do("Unit.EngineStart", Drive(_cabUnit));
                break;
            case "EmergencyFuelTrip":
                Driving.Do("Unit.FuelTrip", Drive(_cabUnit));
                break;
        }

        if (lever.Sound is { } sound)
            Click(sound);
    }

    /// A control's sound played once (the Cab bank's: not placed, heard as the driver hears it); those finished let go.
    private Emitter? Click(string path)
    {
        AudioEngine.LoadBank("Cab");
        _clicks.RemoveAll(e =>
        {
            if (e.Playing)
                return false;
            e.Dispose();
            return true;
        });
        if (Emitter.Make(path) is { } click)
        {
            click.Start();
            _clicks.Add(click);
            return click;
        }

        return null;
    }

    /// The brake handles' air heard in the cab ridden in, as the driver's controls change (by hand or by key): the auto brake put to a
    /// heavier service, its apply (not started again while it's still sounding; its release cut off); put back to release, its release
    /// (its apply cut off); the independent bailed off, its hiss and its valve's squeak. None when it isn't theirs.
    private void BrakeAir(bool mine)
    {
        var now = (_controls.Automatic, _controls.Bail);
        if (!mine || _brakeWas is not var (automatic, bail))
        {
            _brakeWas = mine ? now : null;
            return;
        }

        _brakeWas = now;
        if (now.Automatic > automatic + 1e-4 && now.Automatic > AirBrake.Released && _autoApply is not { Playing: true })
        {
            _autoRelease?.Stop();
            _autoApply = Click("event:/Cab/AutoApply");
        }
        else if (now.Automatic <= AirBrake.Released && automatic > AirBrake.Released)
        {
            _autoApply?.Stop();
            _autoRelease = Click("event:/Cab/AutoRelease");
        }

        if (now.Bail && !bail)
        {
            Click("event:/Cab/Bail");
            Click("event:/Cab/BailSqueak");
        }
    }

    /// The driver's auto brake and bail-off as they were last frame (none, not theirs to hear), and the auto brake's apply and release
    /// sounding.
    private (double Automatic, bool Bail)? _brakeWas;
    private Emitter? _autoApply, _autoRelease;

    /// How long the host's to have said nothing for the PTC's link with the office to be lost (seconds).
    private const double HostQuiet = 3.0;

    /// The engine whose PTC was drawn last (its key), and how long till it's drawn again (seconds).
    private long _ptcFor = -1;
    private long _screensFor = -1;
    private float _screensIn, _screensDt;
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
            {
                _cab.Restart();
                _ride.Restart();
            }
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
        _camera.Roll = 0f;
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
            var settings = RailWerkz.Core.Settings.Settings.Current;
            var riddenTrain = simulation.Trains.First(t => t.Id == cabKey / TrainPoses.KeysPerTrain);
            var cabEngine = riddenCar.Systems is { } engineOf
                ? new CabEngine(engineOf.State, engineOf.Rpm, def.Engine.NotchRpm[0], def.Engine.NotchRpm[^1])
                : (CabEngine?)null;
            _ride.Step(settings.CarMotion ? _motion.Of(cabKey) : null, ridden.Turn, riddenTrain.Speed, ImGui.GetIO().DeltaTime, settings.CabMotion,
                settings.HeadStabilisation, cabEngine, def.CabIsolated);
            _cab.Update(!Keyboard.PointerBlocked, (rx, ridden.At.Y, rz), ridden.Turn, _eye.Eye(def), _ride);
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

    /// The derail the pointer's over, within SwitchReach of the camera: the one whose rail passes nearest the ray through the pointer
    /// (within DerailPick of it).
    private RouteObject? DerailUnderPointer(RouteWorld world, TerrainSource source, float2 size)
    {
        var (dx, dy, dz) = PointerRay(size);
        (RouteObject Derail, double Along)? best = null;
        foreach (var placed in world.Renderer!.Derails.Placed)
        {
            var left = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, placed.Turn) * (float)(TrackCant.RailCentres * 0.5);
            var (wx, wz) = source.FromRoute((placed.X + left.X, placed.Z + left.Z));
            var (rx, ry, rz) = (wx - _camera.X, placed.Y + left.Y + DerailHeight - _camera.Y, wz - _camera.Z);
            var along = rx * dx + ry * dy + rz * dz;
            if (along <= 0.0 || rx * rx + ry * ry + rz * rz > SwitchReach * SwitchReach)
                continue;
            var (ox, oy, oz) = (rx - dx * along, ry - dy * along, rz - dz * along);
            if (ox * ox + oy * oy + oz * oz <= DerailPick * DerailPick && (best is null || along < best.Value.Along))
                best = (placed.Object, along);
        }

        return best?.Derail;
    }

    /// The men at work sign the pointer's over, within SwitchReach of the camera, with no vehicle before it.
    private RouteObject? WorkSignUnderPointer(RouteWorld world, TerrainSource source, float2 size) =>
        world.Track.WorkSigns.Count > 0 && world.Renderer!.WorkSigns.Under(source.Origin, _camera.X, _camera.Y, _camera.Z, PointerRay(size), SwitchReach) is var (sign, along) &&
        (VehicleUnderPointer(source, size) is not { } vehicle || vehicle.Along > along) ? sign : null;

    /// The gate in a fence the pointer's over, within SwitchReach of the camera, with no vehicle before it.
    private (int Fence, int Gate)? GateUnderPointer(RouteWorld world, TerrainSource source, float2 size) =>
        world.Renderer!.Fences.Under(source.Origin, _camera.X, _camera.Y, _camera.Z, PointerRay(size), SwitchReach) is var (fence, gate, along) &&
        (VehicleUnderPointer(source, size) is not { } vehicle || vehicle.Along > along) ? (fence, gate) : null;

    /// How near a derail's rail the pointer must be, and how high over the track's grade its middle is (metres).
    private const double DerailPick = 0.5, DerailHeight = 0.4;

    /// How far from the camera a turntable can be pointed at (metres), and its bridge's box: half as wide, and how far under and over its
    /// rails' tops.
    private const double TurntableReach = 200.0;
    private const float TableHalf = 2.4f, TableUnder = 1.6f, TableOver = 0.5f;

    /// The turntable whose bridge the ray from the camera through the pointer meets, nearer than any vehicle.
    private int? TurntableUnderPointer(RouteWorld world, TerrainSource source, Simulation simulation, float2 size)
    {
        (int Id, double Along)? best = null;
        foreach (var (placed, model) in world.Renderer!.MovingBridges.Placed)
        {
            if (model.Rim is not { } rim)
                continue;
            var (wx, wz) = source.FromRoute((placed.X, placed.Z));
            if ((wx - _camera.X) * (wx - _camera.X) + (wz - _camera.Z) * (wz - _camera.Z) > TurntableReach * TurntableReach)
                continue;
            var turn = MovingModels.TurnOf(placed.Heading + simulation.Railway.Bridges.Drawn(placed.Id));
            var (from, way) = RayInto(source, new PartPose((placed.X, placed.Y + Crossings.RailTop, placed.Z), turn), PointerRay(size));
            if (Slab(from, way, new System.Numerics.Vector3(-TableHalf, -TableUnder, (float)-rim), new System.Numerics.Vector3(TableHalf, TableOver, (float)rim)) is { } along
                && (best is null || along < best.Value.Along))
                best = (placed.Id, along);
        }

        return best is { } hit && (VehicleUnderPointer(source, size) is not { } vehicle || vehicle.Along > hit.Along) ? hit.Id : null;
    }

    /// The vehicles on a turntable and near round it, as they're drawn (_byTurntable).
    private void VehiclesBy(RouteObject table)
    {
        _byTurntable.Clear();
        foreach (var pose in _poses)
        {
            var (x, z) = (pose.Body.At.X - table.X, pose.Body.At.Z - table.Z);
            if (pose.Key < 0 || x * x + z * z > 45.0 * 45.0 || VehicleLibrary.Find(pose.Vehicle) is not { } def)
                continue;
            var way = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, pose.Body.Turn);
            _byTurntable.Add(new TurntableWindow.Near(x, z, way.X, way.Z, def.Length, pose.Engine is not null));
        }
    }

    /// The track and time the train this player's driving has (its limits, how long it was given for, whether it's overdue), as last told.
    private readonly Dictionary<int, (string Limits, double Given, bool Overdue)> _trackTimes = [];

    /// The driver told of their track and time: as it's given or changed, as its time runs out, and as it's ended.
    private void TellTrackTime(Simulation simulation, Train? driven)
    {
        var signals = simulation.Signals;
        if (_trackTimes.Count == 0 && signals.TrackTimes.Count == 0)
            return;
        foreach (var time in signals.TrackTimes.Values)
        {
            var now = (time.Limits, time.Given, signals.TimeLeft(time.Id) < 0.0);
            if (time.Train != driven?.Id || (_trackTimes.TryGetValue(time.Id, out var told) && told == now))
                continue;
            _trackTimes[time.Id] = now;
            _messages.Say($"track time {time.Id}", () => $"Track and time, {time.Limits}: {DispatchBoard.Left(signals.TimeLeft(time.Id))}", now.Item3 ? Stop : Text, 10.0);
        }

        foreach (var (id, told) in _trackTimes.ToList())
            if (!signals.TrackTimes.ContainsKey(id))
            {
                _trackTimes.Remove(id);
                _messages.Say($"track time {id}", () => $"Track and time, {told.Limits}: reported clear", Text, 10.0);
            }
    }

    /// A switch that wouldn't throw: why, said under its own key; while the interlocking here still holds it (a time lock counting down,
    /// a train still on it), live till it lets go.
    private void RefusedThrow(Simulation simulation, int junction, string why)
    {
        var key = $"switch {junction}";
        if (simulation.Railway.Network.Junctions.TryGetValue(junction, out var j) && simulation.Signals.CrewLocked(j, simulation.Trains) is not null
            && (simulation.Signals.Unlocked.Contains(j.Id) || !simulation.Signals.AtControlPoint(j)))
            _messages.Live(key, () => simulation.Signals.CrewLocked(j, simulation.Trains), Stop);
        else
            _messages.Say(key, () => why, Stop);
    }

    /// How far from the camera a control point's signal can be pointed at (metres), how near the ray through the pointer has to pass its mast
    /// (metres), and how far up its mast its heads are looked for (over its foot: a mast's, a bridge's catwalk).
    private const double SignalReach = 400.0, SignalPick = 0.9, HeadsFrom = 3.0, HeadsTo = 9.0, BridgeHeadsTo = 4.0;

    /// The control point's signal whose heads the pointer's over, within SignalReach: the one whose mast (from HeadsFrom up) passes nearest
    /// the ray from the camera through the pointer (within SignalPick), the nearest along the ray of those that do. Only the signals filed
    /// in the tiles within SignalReach looked at.
    private TrackSignal? SignalUnderPointer(RouteWorld world, TerrainSource source, float2 size)
    {
        var (dx, dy, dz) = PointerRay(size);
        (TrackSignal Signal, double Along)? best = null;
        var under = Tiles.Under(source.ToRoute(_camera.X, _camera.Z));
        var reach = (int)Math.Ceiling(SignalReach / Tiles.Size);
        var near = new List<TrackSignal>();
        for (var dj = -reach; dj <= reach; dj++)
            for (var di = -reach; di <= reach; di++)
                if (world.Track.TileSignals.TryGetValue(new Tile(under.I + di, under.J + dj), out var filed))
                    near.AddRange(filed.Values);
        foreach (var signal in near)
        {
            if (signal.Kind != SignalKind.Controlled || world.Track.MastOf(signal) is not { } mast)
                continue;
            var (wx, wz) = source.FromRoute(mast.At);
            var (rx, rz) = (wx - _camera.X, wz - _camera.Z);
            if (rx * rx + rz * rz > SignalReach * SignalReach)
                continue;
            // (Nearest the ray along the mast's heads: the ray's nearest point to the vertical line, kept to the heads' height.)
            var (low, high) = mast.OnBridge ? (mast.Y, mast.Y + BridgeHeadsTo) : (mast.Y + (signal.Dwarf ? 0.0 : HeadsFrom), mast.Y + (signal.Dwarf ? 1.0 : HeadsTo));
            var flat = dx * dx + dz * dz;
            var along = flat > 1e-9 ? (rx * dx + rz * dz) / flat : 0.0;
            if (along <= 0.0)
                continue;
            var y = Math.Clamp(_camera.Y + dy * along, low, high);
            var (ox, oy, oz) = (_camera.X + dx * along - wx, _camera.Y + dy * along - y, _camera.Z + dz * along - wz);
            if (ox * ox + oy * oy + oz * oz <= SignalPick * SignalPick && (best is null || along < best.Value.Along))
                best = (signal, along);
        }

        return best?.Signal;
    }

    /// A ray from the camera (which way it goes: PointerRay) in a body's own axes: from the camera as it is from the body's origin.
    private (System.Numerics.Vector3 From, System.Numerics.Vector3 Way) RayInto(TerrainSource source, PartPose body, (double X, double Y, double Z) ray)
    {
        var (wx, wz) = source.FromRoute((body.At.X, body.At.Z));
        var back = System.Numerics.Quaternion.Conjugate(body.Turn);
        return (System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)(_camera.X - wx), (float)(_camera.Y - body.At.Y), (float)(_camera.Z - wz)), back),
            System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)ray.X, (float)ray.Y, (float)ray.Z), back));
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
        {
            renderer.Render(cmd, _size, _camera, terrain, guides: false);
            _saves.Record(cmd, renderer, _size);
            _trainSaver.Record(cmd, renderer, _size);
        }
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
            if (why is not null)
                _messages.Refused(why);
            return;
        }

        var before = simulation.Trains.Select(t => t.Id).ToHashSet();
        if (link.Send(new PlaceCommand([.. _consist.Cars.Select(CarSpec.Of)], leg.Segment.Id, leg.Forward, along, _consist.Symbol, _consist.Hot)) is { } refused)
        {
            _messages.Refused(refused);
            return;
        }

        _savingTrain = _consist.SaveAs is { } name ? (name, _consist.Hot, before) : null;
        _consist.Placed();
    }

    /// The route the game's on (joined, the host's).
    private string RouteIn(GameLink link) => role == GameRole.Join ? (link as ClientLink)?.Route ?? "" : route;

    /// The train just placed saved where it stands, once it's on the track (joined, once the host's put it there).
    private void SavePlaced(Simulation simulation, GameLink link)
    {
        if (_savingTrain is not var (name, hot, before) || simulation.Trains.FirstOrDefault(t => t.Owner == link.Player && !before.Contains(t.Id)) is not { } train)
            return;
        _savingTrain = null;
        var look = Ptc.Read(simulation.Railway, train, Math.Max(train.LeadUnit, 0));
        var subdivision = train.Path.Legs.Reverse().Select(l => l.Segment.Name).FirstOrDefault(n => n is { Length: > 0 }) ?? "";
        var milepost = look.MilepostAt(look.Front) is { } mile
            ? Subdivisions.Milepost(Subdivisions.Load(simulation.Railway.Network.RouteFolder), subdivision, mile.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)) : "";
        _trainSaver.Save(RouteIn(link), name, TrainFiles.Take(simulation.Railway, train, hot, subdivision, milepost), () => DownScreen(simulation, train));
    }

    /// How far down the screen a train's front is (0 to 1; halfway where it isn't in sight).
    private double DownScreen(Simulation simulation, Train train)
    {
        const double Middle = 2.4;
        if (_world?.Terrain is not { } ground)
            return 0.5;
        var (at, _) = simulation.Railway.Place(train.Path.FrontLeg, train.Path.Front);
        var (x, z) = ground.Source.FromRoute((at.X, at.Z));
        var to = new float3((float)(x - _camera.X), (float)(at.Y + Middle - _camera.Y), (float)(z - _camera.Z));
        float Along(float3 way) => to.X * way.X + to.Y * way.Y + to.Z * way.Z;
        var ahead = Along(_camera.Forward);
        return ahead <= 0f ? 0.5 : Math.Clamp(0.5 - 0.5 * Along(_camera.Up) / (ahead * MathF.Tan(_camera.FieldOfView * 0.5f)), 0.0, 1.0);
    }

    /// The saved train picked in the menu asked to be put back where it stood, as the route opens: where to look at it from, beside its
    /// front (none: none picked, or it was saved on another route).
    private ExtraBoardPlace? PutStanding(Simulation simulation, GameLink link)
    {
        if (standing is null)
            return null;
        if (!string.Equals(Path.GetFileName(RouteIn(link)), Path.GetFileName(standing.Route), StringComparison.OrdinalIgnoreCase))
        {
            NotStood("it was saved on another route");
            return null;
        }

        var at = standing.At;
        _standingAsked = true;
        if (link.Send(new PlaceCommand(standing.Consist.Cars, at.Legs[^1].Segment, at.Legs[^1].Forward, standing.Along, standing.Consist.Symbol, standing.Hot, at)) is { } why)
            NotStood(why);

        // (Ahead of it and off to its right, looking back at it.)
        const double Ahead = 22.0, Aside = 12.0, Up = 4.5, Back = 12.0, Down = 2.0;
        simulation.Railway.Network.SegmentsNear(Tiles.Under(at.X, at.Z));
        var rail = simulation.Railway.Nearest((at.X, at.Z), (at.WayX, at.WayZ), PlaceReach) is var (leg, along) ? simulation.Railway.Place(leg, along).At.Y : StartHeight;
        var (x, z) = (at.X + at.WayX * Ahead - at.WayZ * Aside, at.Z + at.WayZ * Ahead + at.WayX * Aside);
        var (dx, dz) = (at.X - at.WayX * Back - x, at.Z - at.WayZ * Back - z);
        return new ExtraBoardPlace("", x, rail + Up, -z, (float)(Math.Atan2(dx, -dz) * 180.0 / Math.PI), (float)(Math.Atan2(-Down, Math.Sqrt(dx * dx + dz * dz)) * 180.0 / Math.PI));
    }

    /// A saved train that couldn't be put back where it stood: why, said once it can be read, and its consist made up to be placed by hand.
    private void NotStood(string why)
    {
        (_standingAsked, _notStood) = (false, $"{standing!.Name} couldn't be put back: {char.ToLowerInvariant(why[0])}{why[1..]}");
        _consist.Open(standing.Consist);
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
    private (Leg Leg, double Along)? FrontUnderPointer(TerrainSource source, Simulation simulation, float2 size, out string? why) =>
        FrontUnderPointer(source, simulation, size, _consist.Cars[0].Def.Length, out why);

    /// The same for a first vehicle this long (metres).
    private (Leg Leg, double Along)? FrontUnderPointer(TerrainSource source, Simulation simulation, float2 size, double firstLength, out string? why)
    {
        if (TrackUnderPointer(source, simulation, size, out why) is not var (leg, along))
            return null;
        var path = TrackPath.Lay(simulation.Railway, leg, along, 0.0)!;
        path.Move(Train.Margin + firstLength * 0.5);
        return (path.FrontLeg, path.Front);
    }

    /// The train being made up's first vehicle where a click would put it, its middle under the pointer (laid as Simulation.Place lays it: the whole train's length
    /// of track from where its front goes, pushed ahead where there's too little behind), and whether all of it fits there (where it
    /// doesn't, where its first vehicle alone would go); none where there's no track under the pointer.
    private (VehiclePose Pose, bool Fits)? Ghost(TerrainSource source, Simulation simulation, float2 size)
    {
        if (_consist.Cars.Count == 0 || FrontUnderPointer(source, simulation, size, out _) is not var (leg, along)
            || GhostCar(CarSpec.Of(_consist.Cars[0])) is not { } first)
            return null;
        first.RoadNumber = first.Livery.Carried(first.RoadNumber) ?? first.Livery.Number;
        var path = TrackPath.Lay(simulation.Railway, leg, along, Train.LengthOf(_consist.Cars) + 2.0 * Train.Margin);
        var fits = path is not null;
        path ??= TrackPath.Lay(simulation.Railway, leg, along, Train.LengthOf([first]) + 2.0 * Train.Margin);
        return path is not null && GhostPose(first, path, simulation.Railway) is { } ghost ? (ghost, fits) : null;
    }

    /// The car a ghost's drawn as (settled), made again only when what it's made from changes, not every frame.
    private TrainCar? GhostCar(CarSpec spec)
    {
        if (_ghostCar is null || _ghostSpec != spec)
        {
            (_ghostCar, _ghostSpec) = (spec.Make(), spec);
            _ghostCar?.Settle();
        }

        return _ghostCar;
    }

    private TrainCar? _ghostCar;
    private CarSpec _ghostSpec;

    /// A lone car's pose laid on a path, as TrainPoses puts it, keyed as the ghost's; none if it has none.
    private VehiclePose? GhostPose(TrainCar car, TrackPath path, Railway railway)
    {
        _ghostPoses.Clear();
        TrainPoses.Add(new Train(-1, -1, [car], path), railway, 1.0, _ghostPoses);
        return _ghostPoses.Count > 0 ? _ghostPoses[0] with { Key = VehicleMeshes.GhostKey } : null;
    }

    private readonly List<VehiclePose> _ghostPoses = [];

    /// The wrecked car being put back where a click would put it, its middle under the pointer, and whether it can go there (the track
    /// long enough, near enough the wreck, not torn up: Simulation.RerailFault); none where there's no track under the pointer.
    private (VehiclePose Pose, bool Fits)? RerailGhost(TerrainSource source, Simulation simulation, float2 size, int wreck)
    {
        if (simulation.Wrecks.Shown.FirstOrDefault(w => w.Id == wreck) is not { Car: not null } pose
            || FrontUnderPointer(source, simulation, size, pose.Car.Def.Length, out _) is not var (leg, along) || GhostCar(CarSpec.Of(pose.Car)) is not { } car)
            return null;
        (car.Reversed, car.RoadNumber) = (false, pose.Car.RoadNumber);
        if (TrackPath.Lay(simulation.Railway, leg, along, Train.LengthOf([car]) + 2.0 * Train.Margin) is not { } path)
            return null;
        var fits = Simulation.RerailFault(simulation.Railway, path, pose) is null;
        return GhostPose(car, path, simulation.Railway) is { } ghost ? (ghost, fits) : null;
    }

    /// The wrecked car being put back asked to go where the pointer's clicked; placing done once it's gone, why not shown if it can't
    /// (still placing, to click again).
    private void PutBack(TerrainSource source, Simulation simulation, GameLink link, float2 size, int wreck)
    {
        if (simulation.Wrecks.Shown.FirstOrDefault(w => w.Id == wreck) is not { Car: not null } pose)
        {
            _rerailing = null;
            return;
        }

        if (FrontUnderPointer(source, simulation, size, pose.Car.Def.Length, out var why) is not var (leg, along))
        {
            if (why is not null)
                _messages.Refused(why);
            return;
        }

        // (Joined, once asked it's the host's answer that's waited for, not clicked for again.)
        if (_rerailAsked == wreck)
            return;
        if (link.Send(new WreckCommand(wreck, pose.Site, WreckAction.Rerail, leg.Segment.Id, leg.Forward, along)) is { } refused)
        {
            _messages.Refused(refused);
            return;
        }
        if (link is ClientLink)
            _rerailAsked = wreck;
        else
            _rerailing = null;
    }
}
