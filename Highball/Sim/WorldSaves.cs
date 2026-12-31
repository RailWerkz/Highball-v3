using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;

namespace Highball.Sim;

/// A track a train covers, a leg of it: its segment (and the tile it's on, read in before it's looked for), and the way it's run.
public sealed record WorldLeg(int Segment, int TileI, int TileJ, bool Forward);

/// A car as it's saved: what it is (its vehicle, its livery's id), how it's turned and loaded and written on, what's on its couplers
/// (and its loads' mix: TrainCar.Devices), its horn and bell; its handbrake, air brake, engine's loads and systems, wheels' and motors'
/// heat, angle cocks and knuckles; and its trucks off the rails (TruckOff: its front's Out and Way, its rear's; none, on them).
public sealed record WorldCar(string Vehicle, string Livery, bool Reversed, double Lading, string RoadNumber, string Destination, byte Devices,
    string Horn, string Bell, bool Handbrake, double HandbrakeTaken, AirState Air, LocoState? Loco, double Load, double DynamicLoad, double Wheels,
    double MotorTemperature, bool MotorCutOut, double DynamicSetup, double PowerSetup, AngleCock FrontCock, AngleCock RearCock,
    bool FrontKnuckleBroken, bool RearKnuckleBroken, string? Commodity = null, double Worked = 0.0, bool FrontKnuckleOpen = false, bool RearKnuckleOpen = false,
    double[]? Off = null);

/// A train as it's saved: its id and symbol; the track it covers (rear first), how far along its first leg its rear is and along its
/// last its front, and how far it's gone; its controls and the engine it's driven from; each car's speed and each coupling's stretch
/// and state (knuckles locked, hose joined, drawn apart: bits 1, 2, 4); its cars; its distributed power; whether its power's cut off and
/// how long its EOT's heard an emergency; its train sheet and OS times; and whether an AI crew has it, and what of its order's left.
public sealed record WorldTrain(int Id, string Symbol, WorldLeg[] Legs, double Rear, double Front, double Odometer, TrainControls Controls, int Lead,
    double[] Velocity, double[] Extension, byte[] Couplings, WorldCar[] Cars, DpState Dp, bool PowerCutOff, double Eot, TrainSheet? Sheet, TrainOs[] Os,
    bool Crewed = false, CrewOrder? Crew = null);

/// The signals as they're saved: each controlled signal's control, the traffic held, what's blocked, the signals running time and
/// fleeted for so many trains, the turnouts in local control, the track and time out (and how long's left of each), and who blocked
/// what and gave track and time when.
public sealed record WorldSignals((int Signal, SignalControl Control)[] Controls, int[] Traffic, int[] BlockedSegments, int[] BlockedSwitches,
    int[] BlockedSignals, (int Signal, double Left)[] Running, (int Signal, int Left)[] FleetFor, int[] Unlocked, (TrackTime Time, double Left)[] Times,
    DeviceBlock[] Blocks, (int Id, string Ok, string Until)[] TimeWhen);

/// The day and time as it's saved (the sky's: SkyClock).
public sealed record WorldClock(int Year, int Month, int Day, float Hour, string Region);

/// A world saved: its format's version, its route, when; the day and time, the weather, how each turnout's thrown, every train, the
/// signals, the dispatcher's orders (and the office its clearance numbers come from), the track wrecks have torn up, and the track
/// warrants out, the schedule (what's run, waiting and on the route), where the player's camera was, the drawbridges and turntables
/// not as they were placed, the derails worked, the fences' gates swung or knocked open, and the men at work signs taken down, put up or knocked down. Each part kept
/// apart, so later ones can be added without older saves failing to load.
public sealed record WorldSave(int Version, string Route, DateTime Saved, WorldClock Clock, WeatherState? Weather, double WeatherClock,
    (int Junction, int Route)[] Switches, WorldTrain[] Trains, WorldSignals Signals, int Office, TrackOrder[] Orders,
    (int Segment, double Lo, double Hi, int Site)[] Damage, TrackWarrant[]? Warrants = null, ScheduleState? Schedule = null, ExtraBoardPlace? View = null,
    BridgeState[]? Bridges = null, (int Derail, bool On)[]? Derails = null, (int Fence, int Gate, GateStands Stands)[]? Gates = null, (int Sign, SignStands Stands)[]? WorkSigns = null);

/// A world save's name, its route's and when it was saved, as listed.
public sealed record WorldSaveFile(string Name, DateTime Saved);

/// The worlds saved for a route (UserData/Saves/<the route's folder>/<name>.json, each with its picture beside it, <name>.png): written
/// from the host's simulation, read back into it, listed and deleted (to the Recycle Bin). The last Autosaves of those written every so
/// often (SavesWindow) are kept: Autosave the newest, then Autosave 2 and on.
public static class WorldSaves
{
    public const int Version = 1;
    public const string Autosave = "Autosave";

    /// How many autosaves are kept.
    public const int Autosaves = 5;

    private static string AutosaveName(int n) => n == 1 ? Autosave : $"{Autosave} {n}";

    /// Whether a name's one of the autosaves'.
    public static bool IsAutosave(string name) => Enumerable.Range(1, Autosaves).Any(n => name.Equals(AutosaveName(n), StringComparison.OrdinalIgnoreCase));

    /// The longest a save's name may be.
    public const int LongestName = 48;

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private static string FolderOf(string route) => Path.Combine(ContentPath.UserData, "Saves", Path.GetFileName(route.TrimEnd('/', '\\')));

    /// A name made fit for a file's (ConsistFiles.Fit's, LongestName at most).
    public static string Fit(string name) => new string([.. ConsistFiles.Fit(name).Take(LongestName)]).Trim();

    /// The saves for a route, newest first.
    public static List<WorldSaveFile> All(string route)
    {
        var folder = FolderOf(route);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.json").Select(f => new WorldSaveFile(Path.GetFileNameWithoutExtension(f), File.GetLastWriteTime(f)))
            .OrderByDescending(s => s.Saved)];
    }

    /// The simulation as it is now (the host's), taken down to be saved. On the sim's own thread: quick, its parts copied.
    public static WorldSave Take(Simulation simulation, string route)
    {
        var railway = simulation.Railway;
        var signals = simulation.Signals;
        var now = SkyClock.Now;
        var trains = simulation.Trains.Select(t => TakeTrain(t, signals) with
        {
            Crewed = t.Ai, Crew = simulation.Crews.TryGetValue(t.Id, out var crew) ? crew.Left : null,
        }).ToArray();
        var saved = new WorldSignals(
            [.. signals.Controls.Select(kv => (kv.Key, kv.Value))], [.. signals.Traffic], [.. signals.BlockedSegments], [.. signals.BlockedSwitches],
            [.. signals.BlockedSignals], [.. signals.Running.Select(kv => (kv.Key, kv.Value))], [.. signals.FleetFor.Select(kv => (kv.Key, kv.Value))],
            [.. signals.Unlocked], [.. signals.TrackTimes.Values.Select(t => (t, signals.TimeLeft(t.Id)))], [.. signals.DeviceBlocks.Values],
            [.. signals.TimeWhen.Select(kv => (kv.Key, kv.Value.Ok, kv.Value.Until))]);
        return new WorldSave(Version, Path.GetFileName(route.TrimEnd('/', '\\')), DateTime.Now, new WorldClock(now.SkyYear, now.SkyMonth, now.SkyDay, now.SkyHour, now.SkyRegion),
            simulation.Weather.State, simulation.Weather.Clock, [.. railway.Thrown], trains, saved, signals.Office, [.. signals.Orders.Values], [.. railway.Damage.Spans],
            [.. signals.Warrants.Values], simulation.Scheduler.Save(), Bridges: [.. railway.Bridges.States], Derails: [.. railway.Derails.States], Gates: [.. railway.Gates.States], WorkSigns: [.. railway.WorkSigns.States]);
    }

    private static WorldTrain TakeTrain(Train train, Interlocking signals)
    {
        var cars = train.Cars.Select(c => new WorldCar(c.Def.Id, c.Livery.Id, c.Reversed, c.Lading, c.RoadNumber, c.Destination, c.Devices, c.Horn, c.Bell,
            c.Handbrake, c.HandbrakeTaken, c.SaveAir(), c.Systems?.Save(), c.Load, c.DynamicLoad, c.WheelTemperature, c.MotorTemperature, c.MotorCutOut,
            c.DynamicSetup, c.PowerSetup, c.FrontCock, c.RearCock, c.FrontKnuckleBroken, c.RearKnuckleBroken, c.Commodity, c.Worked,
            c.FrontKnuckleOpen, c.RearKnuckleOpen, c.TrucksOff ? [c.FrontOff.Out, c.FrontOff.Way, c.RearOff.Out, c.RearOff.Way] : null)).ToArray();
        var couplings = new byte[train.Coupled.Length];
        for (var k = 0; k < couplings.Length; k++)
            couplings[k] = (byte)((train.Coupled[k] ? 1 : 0) | (train.Hose[k] ? 2 : 0) | (train.Apart[k] ? 4 : 0));
        var controls = new TrainControls();
        controls.Set(train.Controls);
        return new WorldTrain(train.Id, train.Symbol, [.. train.Path.Legs.Select(l => new WorldLeg(l.Segment.Id, l.Segment.Tile.I, l.Segment.Tile.J, l.Forward))],
            train.Path.Rear, train.Path.Front, train.Odometer, controls, train.LeadUnit, [.. train.Velocity], [.. train.Extension], couplings, cars,
            train.Dp.Save(), train.Air.PowerCutOff, train.Air.Eot, signals.Sheeted.Contains(train.Id) ? signals.SheetOf(train.Id) : null, [.. signals.OsOf(train.Id)]);
    }

    /// A save's picture's file (there or not).
    public static string PictureOf(string route, string name) => Path.Combine(FolderOf(route), Fit(name) + ".png");

    /// A world taken down written as the newest autosave, those there each made one older (up to the first gap in them, or the oldest,
    /// written over). Why not, if it couldn't be.
    public static string? WriteAutosave(string route, WorldSave save, byte[]? picture)
    {
        try
        {
            string Of(int n) => Path.Combine(FolderOf(route), AutosaveName(n) + ".json");
            var kept = 1;
            while (kept < Autosaves && File.Exists(Of(kept)))
                kept++;
            for (var n = kept; n > 1; n--)
            {
                File.Move(Of(n - 1), Of(n), true);
                var (from, to) = (PictureOf(route, AutosaveName(n - 1)), PictureOf(route, AutosaveName(n)));
                if (File.Exists(from))
                    File.Move(from, to, true);
                else
                    File.Delete(to);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }

        return Write(route, Autosave, save, picture);
    }

    /// A world taken down written as a save of a name (in place of one of that name), with its picture (a PNG), if there's one. Why
    /// not, if it couldn't be.
    public static string? Write(string route, string name, WorldSave save, byte[]? picture = null)
    {
        name = Fit(name);
        if (name.Length == 0)
            return "Give it a name";
        try
        {
            var folder = FolderOf(route);
            Directory.CreateDirectory(folder);
            Files.ReplaceText(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(save, Json));
            if (picture is not null)
                Files.Replace(PictureOf(route, name), stream => stream.Write(picture));
            else
                File.Delete(PictureOf(route, name));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return e.Message;
        }
    }

    /// A save read; none (and why) if it can't be.
    public static (WorldSave? Save, string? Why) Read(string route, string name)
    {
        try
        {
            var save = JsonSerializer.Deserialize<WorldSave>(File.ReadAllText(Path.Combine(FolderOf(route), Fit(name) + ".json")), Json);
            if (save is null)
                return (null, "It's empty");
            if (save.Version > Version)
                return (null, "It was saved by a newer version of the game");
            return (save, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return (null, e.Message);
        }
    }

    /// A save and its picture taken away (to the Recycle Bin).
    public static void Delete(string route, string name)
    {
        foreach (var file in new[] { Path.Combine(FolderOf(route), Fit(name) + ".json"), PictureOf(route, name) }.Where(File.Exists))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    /// A save put into the host's simulation in place of what's there: every train taken off and the saved ones put on, each as it was;
    /// the turnouts, signals, orders, torn track, weather, day and time as they were. How many trains couldn't be put back (their
    /// track or vehicles gone).
    public static int Put(Simulation simulation, WorldSave save)
    {
        var railway = simulation.Railway;
        var network = railway.Network;
        foreach (var train in simulation.Trains.ToList())
            simulation.Remove(train);

        // (The day and time, and the weather.)
        var s = Settings.Current;
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (save.Clock.Year, save.Clock.Month, save.Clock.Day, save.Clock.Hour);
        if (save.Clock.Region.Length > 0)
            s.SkyRegion = save.Clock.Region;
        Settings.Save();
        if (save.Weather is { } weather)
            simulation.Weather.Take(weather, save.WeatherClock);

        // (The turnouts: each thrown now and not in the save put back as it's laid, so a joined player's copy is told of it too.)
        var thrown = save.Switches.ToDictionary(t => t.Junction, t => t.Route);
        foreach (var (junction, _) in railway.Thrown.ToList())
            if (!thrown.ContainsKey(junction))
                thrown[junction] = network.Junctions.TryGetValue(junction, out var j) ? j.Set : 0;
        railway.TakeThrown(thrown);
        railway.Bridges.Take(save.Bridges ?? [], 0, []);
        railway.Derails.Take(save.Derails ?? []);
        railway.Gates.Take(save.Gates ?? []);
        railway.WorkSigns.Take(save.WorkSigns ?? []);

        var signals = simulation.Signals;
        var sv = save.Signals;
        signals.Take(sv.Controls, sv.Traffic, sv.BlockedSegments, sv.BlockedSwitches, sv.BlockedSignals, sv.Running, sv.FleetFor, sv.Unlocked, sv.Times, []);
        signals.TakeBlocks(sv.Blocks, sv.TimeWhen);
        signals.Take(save.Office, save.Orders);
        signals.TakeWarrants(save.Warrants ?? []);
        simulation.Scheduler.Take(save.Schedule);
        railway.Damage.Take(save.Damage);

        var missed = 0;
        foreach (var saved in save.Trains)
            if (PutTrain(simulation, saved) is { } train)
            {
                signals.TakeSheet(train.Id, saved.Sheet ?? TrainSheet.Blank, [.. saved.Os]);
                signals.SheetsToTell.Add(train.Id);
            }
            else
                missed++;

        simulation.NextIdPast(save.Trains.Select(t => t.Id).DefaultIfEmpty(0).Max());
        return missed;
    }

    private static Train? PutTrain(Simulation simulation, WorldTrain saved)
    {
        var railway = simulation.Railway;
        var network = railway.Network;
        var legs = new List<Leg>();
        foreach (var leg in saved.Legs)
        {
            network.SegmentsNear(new Tile(leg.TileI, leg.TileJ));
            if (!network.Segments.TryGetValue(leg.Segment, out var segment))
            {
                Log.Warn($"Saves: train {saved.Symbol} ({saved.Id}) not put back: its track's gone");
                return null;
            }

            legs.Add(new Leg(segment, leg.Forward));
        }

        var cars = new List<TrainCar>();
        foreach (var c in saved.Cars)
        {
            var livery = VehicleLibrary.Find(c.Vehicle) is { } def ? Math.Max(0, def.Liveries.ToList().FindIndex(l => l.Id == c.Livery)) : 0;
            if (new CarSpec(c.Vehicle, livery, c.Reversed, c.Lading, c.RoadNumber, c.Destination, c.Devices, c.Commodity ?? "").Make() is not { } car)
            {
                Log.Warn($"Saves: train {saved.Symbol} ({saved.Id}) not put back: vehicle {c.Vehicle} isn't there");
                return null;
            }

            (car.Horn, car.Bell, car.Worked) = (c.Horn, c.Bell, c.Worked);
            cars.Add(car);
        }

        if (cars.Count == 0 || saved.Velocity.Length != cars.Count || saved.Extension.Length != cars.Count - 1)
            return null;
        var path = TrackPath.Of(railway, legs, saved.Rear, saved.Front);
        var train = new Train(saved.Id, 0, cars, path) { Symbol = saved.Symbol, Driver = Train.NoDriver };
        train.SetUpMuLights();
        train.LinkDp();
        var detail = new TrainDetail([.. saved.Cars.Select(c => c.Handbrake)], [.. saved.Cars.Select(c => c.Lading)],
            [.. saved.Cars.Select(c => (c.Load, c.DynamicLoad, c.Air, c.HandbrakeTaken))], [.. saved.Cars.Select(c => c.Loco)], saved.Dp, saved.PowerCutOff, saved.Eot,
            [.. saved.Cars.Select(c => c.Wheels)], [.. saved.Cars.Select(c => (c.MotorTemperature, c.MotorCutOut, c.DynamicSetup, c.PowerSetup))],
            [.. saved.Cars.Select(c => (c.FrontCock, c.RearCock))], saved.Couplings,
            [.. saved.Cars.Select(c => (byte)((c.FrontKnuckleBroken ? 1 : 0) | (c.RearKnuckleBroken ? 2 : 0) | (c.FrontKnuckleOpen ? 4 : 0) | (c.RearKnuckleOpen ? 8 : 0)))]);
        train.Take(new TrainState(path, saved.Odometer, saved.Controls, saved.Lead, saved.Velocity, saved.Extension, detail,
            [.. saved.Cars.Select(c => c.Off is { Length: 4 } o ? (new TruckOff(o[0], Math.Sign(o[1])), new TruckOff(o[2], Math.Sign(o[3]))) : default)]), false, 0, railway);
        simulation.PutBack(train);
        if (saved.Crewed)
            simulation.PutCrew(train, saved.Crew);
        return train;
    }
}
