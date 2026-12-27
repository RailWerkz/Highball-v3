using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Setting up a game of the player's own, by its tabs: Extra Board, a place on it to start at (the first, where the player last was),
/// with no train; Trains, a train saved where it stood, put back there; Consists, a saved consist, made up in F2 to be put on the track,
/// and the Extra Board's place to start at; World, a world saved, as it was; Autosave, the same of the worlds the game saved itself. The train or consist picked's seen from the
/// side along under its list. Along the foot, whether other players can join it, and on which port; Launch goes into it.
public sealed class ScenarioScreen : SetupScreen
{
    private static readonly string[] Names = ["Extra Board", "Trains", "Consists", "World", "Autosave"];
    private const int BoardTab = 0, TrainTab = 1, ConsistTab = 2, WorldTab = 3, AutosaveTab = 4;
    private int _tab = BoardTab;

    private readonly string _route = TileFiles.Route;
    private List<SavedTrain> _trains = [];
    private List<SavedConsist> _consists = [];
    private ExtraBoard _board = null!;
    private List<WorldSaveFile> _worlds = [], _autosaves = [];

    /// What's picked: the place to start at (0: where the player last was), with no train or with a consist; a train; a consist; a world and an autosave.
    private int _train, _consist, _place, _world, _autosave;

    /// The pick moved by the arrows: brought into sight.
    private bool _reveal;

    /// Whether others can join, and the port they do on.
    private bool _open;
    private readonly ImInputString _port = Filled(Protocol.DefaultPort.ToString(CultureInfo.InvariantCulture), 5);

    /// The train seen from the side, its cars made up once it's picked.
    private (SavedConsist Of, TrainCar[] Cars)? _made;

    /// The world picked, being read off the main thread: which it is, what's in it (or why it can't be read), and its picture (a train
    /// picked, only that).
    private sealed record Opened(WorldSave? Save, string? Why, ModelTextures.Pixels? Picture);
    private (bool World, string Name, DateTime Saved)? _reading;
    private Task<Opened>? _read;
    private (Texture2D Texture, ImTextureRef Ref)? _picture;

    /// Clicked twice before it's read: launched once it is.
    private bool _launching;

    private bool Worlds => _tab is WorldTab or AutosaveTab;
    private List<WorldSaveFile> Listed => _tab == AutosaveTab ? _autosaves : _worlds;
    private int At { get => _tab switch { BoardTab => _place, TrainTab => _train, ConsistTab => _consist, WorldTab => _world, _ => _autosave }; set => _ = _tab switch { BoardTab => _place = value, TrainTab => _train = value, ConsistTab => _consist = value, WorldTab => _world = value, _ => _autosave = value }; }
    private WorldSaveFile? World => Worlds && At >= 0 && At < Listed.Count ? Listed[At] : null;
    private Opened? Contents => _read is { IsCompletedSuccessfully: true } ? _read.Result : null;
    private SavedTrain? Train => _tab == TrainTab && _train >= 0 && _train < _trains.Count ? _trains[_train] : null;
    private SavedConsist? Consist => _tab == ConsistTab && _consist >= 0 && _consist < _consists.Count ? _consists[_consist] : null;
    private ExtraBoardPlace? Place => _place > 0 && _place <= _board.Places.Count ? _board.Places[_place - 1] : null;

    protected override string Title => "Scenario";
    protected override string Primary => "Launch";
    protected override bool PrimaryEnabled => (!_open || PortOf(_port) is not null) && _tab switch
    {
        BoardTab => true,
        TrainTab => Train is not null,
        ConsistTab => Consist is not null,
        _ => World is not null && Contents?.Save is not null,
    };

    public override void Enter()
    {
        base.Enter();
        List();
    }

    /// Back from a game: what was saved in it listed, what was picked kept where it's still there.
    public override void Resume()
    {
        base.Resume();
        var (train, consist, place) = (_train >= 0 && _train < _trains.Count ? _trains[_train].Name : null, _consist >= 0 && _consist < _consists.Count ? _consists[_consist].Name : null, Place?.Name);
        List();
        _train = Math.Max(_trains.FindIndex(t => t.Name == train), 0);
        _consist = Math.Max(_consists.FindIndex(c => c.Name == consist), 0);
        _place = place is null ? 0 : _board.Places.ToList().FindIndex(p => p.Name == place) + 1;
    }

    private void List()
    {
        (_trains, _consists, _board, _made) = (TrainFiles.All(_route), ConsistFiles.All(), new ExtraBoard(_route), null);
        var saves = WorldSaves.All(_route);
        (_worlds, _autosaves) = (saves.FindAll(s => !WorldSaves.IsAutosave(s.Name)), saves.FindAll(s => WorldSaves.IsAutosave(s.Name)));
        (_world, _autosave) = (Math.Min(_world, _worlds.Count - 1), Math.Min(_autosave, _autosaves.Count - 1));
        (_world, _autosave) = (Math.Max(_world, 0), Math.Max(_autosave, 0));
    }

    public override void Exit()
    {
        FreePicture();
        base.Exit();
    }

    protected override void OnPrimary()
    {
        if (!PrimaryEnabled)
            return;
        var world = Worlds ? Contents!.Save : null;
        Game.Instance.Push(new GameScreen(_open ? GameRole.Host : GameRole.Alone, _route, port: _open ? PortOf(_port)!.Value : Protocol.DefaultPort,
            train: Consist, start: _tab is BoardTab or ConsistTab ? Place : null, loaded: world, standing: Train));
        FreePicture();
        (_reading, _read) = (null, null);
    }

    private void Pick(int tab)
    {
        if (tab != _tab)
            (_tab, _reveal, _launching) = (tab, true, false);
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        if (KeysFree && Keyboard.Pressed(ImGuiKey.Tab, true))
        {
            Pick((_tab + (ImGui.GetIO().KeyShift ? -1 : 1) + Names.Length) % Names.Length);
            Sfx.Toggle();
        }

        if (Moved() is var by and not 0)
            (At, _reveal, _launching) = (Stepped(At, by, 0, Count), true, false);
        Read();
        if (_launching && _read is { IsCompleted: true })
        {
            _launching = false;
            OnPrimary();
        }

        if (!Entered() || !PrimaryEnabled)
            return;
        Sfx.Select();
        OnPrimary();
    }

    private int Count => _tab switch { BoardTab => _board.Places.Count + 1, TrainTab => _trains.Count, ConsistTab => _consists.Count, _ => Listed.Count };

    /// The world picked read (or the train's picture), once it's another than was; its picture put on the GPU once that's in.
    private void Read()
    {
        var wanted = World is { } world ? (true, world.Name, world.Saved) : Train is { } train ? (false, train.Name, train.Saved) : ((bool, string, DateTime)?)null;
        if (wanted != _reading)
        {
            FreePicture();
            (_reading, _read) = (wanted, null);
            if (wanted is var (whole, name, _))
                _read = Task.Run(() =>
                {
                    var (save, why) = whole ? WorldSaves.Read(_route, name) : (null, null);
                    var file = whole ? WorldSaves.PictureOf(_route, name) : TrainFiles.PictureOf(_route, name);
                    return new Opened(save, why, File.Exists(file) ? ModelTextures.Decode(file) : null);
                });
        }

        if (_picture is null && Contents?.Picture is { Image: true } pixels)
        {
            var texture = Texture2D.FromPixels(pixels.Width, pixels.Height, pixels.Rgba, false, true, name: "saved picture");
            _picture = (texture, Game.Instance.AddTexture(texture));
        }
    }

    private void FreePicture()
    {
        if (_picture is not var (texture, shown))
            return;
        Game.Instance.RemoveTexture(shown);
        Gpu.Defer(texture.Dispose);
        _picture = null;
    }

    protected override void DrawTop(ImDrawListPtr draw, float left, float top, float k)
    {
        if (MenuParts.Tabs(draw, Names, _tab, left, top, k) is var clicked and >= 0)
            Pick(clicked);
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (_tab == BoardTab)
        {
            var (place, launch) = Table(draw, "##places", min, max, k, [("Name", 16f)], Count, _place, _reveal, (rows, i, a, b, on) => Name(rows, PlaceName(i), a, b.X - 16f * k, b.Y, k, on));
            _reveal = false;
            if (place >= 0)
                _place = place;
            if (launch)
                OnPrimary();
            return;
        }

        var foot = Worlds ? max.Y : max.Y - (StripTall + Gap) * k;
        var list = new float2(min.X + ListWide * k, foot);
        var from = new float2(min.X + (ListWide + Gap) * k, min.Y);
        var to = new float2(max.X, foot);
        var twice = false;
        var clicked = -1;
        MenuParts.Panel(draw, from, to);
        switch (_tab)
        {
            case TrainTab:
                (clicked, twice) = Table(draw, "##trains", min, list, k, [("Name", 16f), ("Saved", 0f)], Count, _train, _reveal, (rows, i, a, b, on) => NameAndWhen(rows, _trains[i].Name, _trains[i].Saved, a, b, k, on));
                DrawTrain(draw, from, to, k);
                break;
            case ConsistTab:
                (clicked, twice) = Table(draw, "##consists", min, list, k, [("Name", 16f), ("Saved", 0f)], Count, _consist, _reveal, (rows, i, a, b, on) => NameAndWhen(rows, _consists[i].Name, _consists[i].Saved, a, b, k, on));
                DrawConsist(draw, from, to, k);
                break;
            default:
                (clicked, twice) = Table(draw, $"##worlds{_tab}", min, list, k, [("Name", 16f), ("Saved", 0f)], Count, At, _reveal, (rows, i, a, b, on) => NameAndWhen(rows, Listed[i].Name, Listed[i].Saved, a, b, k, on));
                DrawWorld(draw, from, to, k);
                break;
        }

        _reveal = false;
        if (!Worlds)
            Strip(draw, $"{_tab}{Train?.Name ?? Consist?.Name}", (Train?.Consist ?? Consist) is { } seen ? CarsOf(seen) : [], new float2(min.X, max.Y - StripTall * k), max, k);
        if (clicked >= 0)
            (At, _launching) = (clicked, false);
        if (!twice)
            return;
        // (A world clicked twice may still be being read.)
        if (Worlds)
            _launching = true;
        else
            OnPrimary();
    }

    private string PlaceName(int i) => i > 0 ? _board.Places[i - 1].Name : _board.Last is null ? "Middle of the route" : "Last position";

    private TrainCar[] CarsOf(SavedConsist train)
    {
        if (!ReferenceEquals(_made?.Of, train))
            _made = (train, Made(train));
        return _made.Value.Cars;
    }

    /// The Trains tab's: the train picked, its picture, and where it stands.
    private void DrawTrain(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (Train is not { } train)
            return;
        var (at, left) = (min + new float2(28f, 22f) * k, min.X + 540f * k);
        at.Y += DrawPicture(draw, min, max, 290f, k, (float)train.Down);
        Large(draw, train.Name, at, left - 40f * k, k);
        Readings(draw, at + new float2(0f, 62f * k), 440f * k, k, Facts(train.Consist, CarsOf(train.Consist)));
        Section(draw, "Location", new float2(left, at.Y + 6f * k), k);
        Readings(draw, new float2(left, at.Y + 62f * k), max.X - 28f * k - left, k, Where(train));
    }

    /// Where a train stands, what the route has a name for, and whether its engines are running.
    private static IEnumerable<(string, string)> Where(SavedTrain train)
    {
        if (train.Subdivision.Length > 0)
            yield return ("Subdivision", train.Subdivision);
        if (train.Milepost.Length > 0)
            yield return ("Milepost", train.Milepost);
        yield return ("Facing", train.Facing);
        yield return ("Engines", train.Hot ? "Running" : "Shut down");
    }

    /// The Consists tab's: the consist picked, and where to start with it.
    private void DrawConsist(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (Consist is not { } consist)
            return;
        var (at, left) = (min + new float2(28f, 22f) * k, min.X + 540f * k);
        Large(draw, consist.Name, at, left - 40f * k, k);
        Readings(draw, at + new float2(0f, 62f * k), 440f * k, k, Facts(consist, CarsOf(consist)));
        Section(draw, "Extra Board", new float2(left, at.Y + 6f * k), k);
        var (row, _) = Choices(draw, "##start", new float2(left, at.Y + 44f * k), max.X - 28f * k, max.Y - 24f * k, k, _board.Places.Count + 1, _place, PlaceName);
        if (row >= 0)
            _place = row;
    }

    /// The world picked: its picture, its day, time and weather, and the trains in it.
    private void DrawWorld(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (World is not { } world)
            return;
        var at = min + new float2(28f, 22f) * k;
        var left = min.X + 540f * k;
        at.Y += DrawPicture(draw, min, max, 400f, k);
        Large(draw, world.Name, at, left - 40f * k, k);
        if (Contents is not { } contents)
            return;
        if (contents.Save is not { } save)
        {
            MenuParts.Words(draw, 17f, at + new float2(0f, 73f * k), k, Stop, contents.Why ?? "");
            return;
        }

        Readings(draw, at + new float2(0f, 62f * k), 440f * k, k, FactsOf(save));
        Section(draw, "Trains", new float2(left, at.Y + 6f * k), k);
        var (from, to) = (new float2(left, at.Y + 62f * k), new float2(max.X - 28f * k, max.Y - 12f * k));
        if (MenuParts.Begin($"##worldtrains{world.Name}", from, to, k))
        {
            var start = ImGui.GetCursorScreenPos();
            MenuParts.Reach(Readings(ImGui.GetWindowDrawList(), start, ImGui.GetContentRegionAvail().X - 2f * k, k, save.Trains.Select(t =>
            {
                var engines = t.Cars.Count(c => VehicleLibrary.Find(c.Vehicle)?.Kind == VehicleKind.Locomotive);
                return (t.Symbol.Length > 0 ? t.Symbol : $"{t.Id}", $"{Counted(engines, "engine")}, {Counted(t.Cars.Length - engines, "car")}");
            })));
        }

        MenuParts.End();

        static string Counted(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
    }

    /// The picture of what's picked across the top of its panel, so tall, a light line under it: how far down what's under it goes (none
    /// yet, or there isn't one: not at all).
    private float DrawPicture(ImDrawListPtr draw, float2 min, float2 max, float tall, float k, float middle = 0.5f)
    {
        if (_picture is not var (texture, shown))
            return 0f;
        var (a, b) = (min + new float2(1f, 1f) * MathF.Max(1f, k), new float2(max.X - MathF.Max(1f, k), min.Y + tall * k));
        // (Covering its place, cut off where it's another shape: evenly, or round what's so far down it.)
        var (box, own) = ((b.X - a.X) / (b.Y - a.Y), (float)texture.Width / texture.Height);
        var part = own > box ? new float2(box / own, 1f) : new float2(1f, own / box);
        var corner = new float2((1f - part.X) * 0.5f, Math.Clamp(middle - part.Y * 0.5f, 0f, 1f - part.Y));
        draw.AddImage(shown, a, b, corner, corner + part, Rgba.White);
        draw.AddRectFilled(new float2(a.X, b.Y), new float2(b.X, b.Y + MathF.Max(1f, k)), BevelLight);
        return (tall - 2f) * k;
    }

    private static IEnumerable<(string, string)> FactsOf(WorldSave save)
    {
        var clock = save.Clock;
        yield return ("Date", $"{LocalTime.MonthName(clock.Month)} {clock.Day}, {clock.Year}");
        yield return ("Time", LocalTime.Clock(clock.Hour));
        if (save.Weather is { } weather)
        {
            yield return ("Weather", weather.Falling switch
            {
                Precipitation.None => CloudPreset.Find(weather.SkyNow).Label,
                Precipitation.FreezingRain => "Freezing rain",
                var falling => $"{falling}",
            });
            yield return ("Temperature", Units.Temperature(weather.Temperature));
        }

        yield return ("Track warrants", $"{save.Warrants?.Length ?? 0}");
    }

    protected override void DrawFoot(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        var tall = max.Y - min.Y;
        if (Train is { } train && Delete("Delete train"))
        {
            TrainFiles.Delete(_route, train.Name);
            List();
            _train = Math.Clamp(_train, 0, Math.Max(_trains.Count - 1, 0));
        }
        else if (Consist is { } consist && Delete("Delete consist"))
        {
            ConsistFiles.Delete(consist.Name);
            List();
            _consist = Math.Clamp(_consist, 0, Math.Max(_consists.Count - 1, 0));
        }
        else if (World is { } world && Delete(_tab == AutosaveTab ? "Delete autosave" : "Delete world"))
        {
            WorldSaves.Delete(_route, world.Name);
            List();
        }

        var x = max.X - 580f * k;
        var middle = (min.Y + max.Y) * 0.5f;
        MenuParts.Words(draw, 18f, new float2(x, middle), k, TextDim, "Other players");
        var (top, foot) = (middle - 18f * k, middle + 18f * k);
        if (Instruments.Key(draw, "##alone", "Not allowed", new float2(x + 136f * k, top), new float2(x + 246f * k, foot), k * 1.26f, !_open))
            _open = false;
        if (Instruments.Key(draw, "##open", "Can join", new float2(x + 250f * k, top), new float2(x + 360f * k, foot), k * 1.26f, _open))
            _open = true;
        ImGui.BeginDisabled(!_open);
        Field(draw, "Port", _port, new float2(x + 386f * k, top), x + 432f * k, x + 552f * k, 36f, k, true);
        ImGui.EndDisabled();

        bool Delete(string words) => MenuParts.Key(draw, "##delete", words, min, new float2(min.X + 190f * k, min.Y + tall), k, KeyWords);
    }
}
