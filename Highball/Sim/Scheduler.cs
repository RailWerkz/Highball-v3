using Highball.World;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A scheduled train's run on a day: its schedule entry, the day, and when it was due.
public sealed record ScheduleRun(int Entry, DateTime Day, DateTime Due);

/// A scheduled train on the route: its train, its run, when it came on, the place beyond the route it's leaving by (none: it ties down
/// where it's going on the route), whether it's reached that place (its front past it), how long it's stood there, the stop it's
/// making or running to next (its entry's Stopping; past the last, it's running to where it's going), and when it's to leave the stop
/// it's at (none: not there yet).
public sealed record ScheduledRunning(int Train, ScheduleRun Run, DateTime Appeared, (double X, double Z)? Off, bool Reached = false, double Standing = 0.0,
    int Stop = 0, DateTime? Until = null);

/// The schedule as it's saved: the runs made (each entry and day), those due and waiting to appear, the trains on the route, and when
/// it was last looked at.
public sealed record ScheduleState((int Entry, DateTime Day)[] Ran, ScheduleRun[] Waiting, ScheduledRunning[] Running, DateTime? Checked);

/// The schedule kept (the host's; World.LineData.Schedule): once a second, against the route's clock (World.SkyClock), each train whose
/// time's come since it last looked, on a day it runs, is due. A train due is made up (its engines and cars, as its entry has them) and
/// appears where it's from, as its symbol reads (or as set), standing, cold and dark (its crew starts it up), its air charged: at a
/// place off the world (an Off World location: LocationKind.Beyond), its lead unit's nose there, the rest of it behind on the track
/// running off the route (a generated train made no longer than that takes); at a place on it, on a free track there long enough (a
/// yard's tracks, departure tracks first, its nose at the track's first end; another place's own track). Where there's no room for it, or a train's in the way, it waits and comes when
/// there is (late). An AI crew takes it, ordered on to where it's going by the route the dispatcher lines: to a place beyond the route,
/// it's taken off once its last car's past that place (or it's stood at the end of the track there); to one on the route, it ties down
/// there. On the way it makes its stops in order: run to each place, stood there so many minutes, and the work done as it comes to a
/// stand (a crew change: nothing more; helpers put on behind it, or cut off its rear and taken away; held, till it's released). Tied
/// down on the route, its crew comes off. An outbound entry (no engines or cars) never comes on: a train players have made up is sent
/// out as it (Depart). A player who takes a train
/// over ends its stops. The clock set on or back (an hour or more at once) lets what's passed go.
public sealed class Scheduler
{
    /// How often it looks (seconds run), how long a train may stand past the place it leaves by before it's taken off (seconds), the
    /// track that has to be clear ahead of a train coming on from beyond the route (metres), how far a place may be from its track
    /// (metres), the braking a train coming on at speed is given room for (metres a second squared), and how near a stop's place a
    /// train's front must stand to have made it (metres).

    private const double LookEvery = 1.0, StandOff = 10.0, ClearAhead = 500.0, OnTrack = 15.0, Braking = 0.15, AtStop = 50.0;

    /// How far the clock may jump at once and what's passed still be due.
    private static readonly TimeSpan MostJump = TimeSpan.FromHours(1);

    private readonly HashSet<(int Entry, DateTime Day)> _ran = [];
    private readonly List<ScheduleRun> _waiting = [];
    private readonly Dictionary<int, ScheduledRunning> _running = [];
    private DateTime? _checked;
    private double _since;

    /// Counted up each time what's run, waiting or on the route changes (for joined players to be told).
    public int Version { get; private set; }

    /// How long what's run is kept (days back from today), so a day's not run twice.
    private const int KeepDays = 2;

    /// The runs made (each entry and day).
    public IReadOnlyCollection<(int Entry, DateTime Day)> Ran => _ran;

    /// The schedule as a joined player was last told it, and the host's as it last looked (to see it's changed).
    private List<ScheduledTrain> _told = [];
    private List<ScheduledTrain>? _seen;

    /// The schedule: the host's own (the route's line data), or as a joined player was told it.
    public List<ScheduledTrain> Entries(Simulation sim) => sim.Remote ? _told : sim.Railway.Lines.Schedule;

    /// A joined player told the schedule.
    public void Told(List<ScheduledTrain> entries) => (_told, Version) = (entries, Version + 1);

    /// The host's schedule written (in the game): joined players to be told.
    public void Changed() => Version++;

    /// When it last looked (the route's clock then).
    public DateTime? Checked => _checked;
    /// The runs due and not on the route yet, and the scheduled trains on it (by train).
    public IReadOnlyList<ScheduleRun> Waiting => _waiting;
    public IReadOnlyDictionary<int, ScheduledRunning> Running => _running;

    /// The route's clock now.
    public static DateTime Now()
    {
        var now = SkyClock.Now;
        return new DateTime(Math.Clamp(now.SkyYear, 1, 9998), Math.Clamp(now.SkyMonth, 1, 12), 1).AddDays(Math.Max(now.SkyDay, 1) - 1).AddHours(now.SkyHour);
    }

    public ScheduleState Save() => new([.. _ran], [.. _waiting], [.. _running.Values], _checked);

    public void Take(ScheduleState? state)
    {
        (_checked, _since) = (state?.Checked, 0.0);
        _ran.Clear();
        _waiting.Clear();
        _running.Clear();
        Version++;
        if (state is null)
            return;
        _ran.UnionWith(state.Ran);
        _waiting.AddRange(state.Waiting);
        foreach (var running in state.Running)
            _running[running.Train] = running;
    }

    /// Run on so many seconds (the host's).
    internal void Step(Simulation sim, double seconds)
    {
        _since += seconds;
        if (_since < LookEvery)
            return;
        var standing = _since;
        _since = 0.0;
        var now = Now();
        var schedule = sim.Railway.Lines.Schedule;
        if (!ReferenceEquals(_seen, schedule))
            (_seen, Version) = (schedule, Version + 1);

        // (Due since it last looked.)
        if (_checked is { } last && now >= last && now - last <= MostJump)
            foreach (var entry in schedule)
                for (var day = last.Date.AddDays(-1); day <= now.Date; day = day.AddDays(1))
                {
                    var due = day.AddMinutes(Math.Round(entry.Hour * 60.0));
                    if (!entry.Outbound && due > last && due <= now && entry.RunsOn(day) && _ran.Add((entry.Id, day)))
                    {
                        _waiting.Add(new ScheduleRun(entry.Id, day, due));
                        Version++;
                    }
                }

        _checked = now;
        if (_ran.RemoveWhere(r => r.Day < now.Date.AddDays(-KeepDays)) > 0)
            Version++;

        // (Those waiting, on if they can be: the earliest due first.)
        _waiting.Sort((a, b) => a.Due.CompareTo(b.Due));
        for (var k = 0; k < _waiting.Count; k++)
        {
            var run = _waiting[k];
            if (schedule.Find(e => e.Id == run.Entry) is not { } entry)
            {
                _waiting.RemoveAt(k--);
                Version++;
                continue;
            }

            var (placed, never) = Appear(sim, entry, run, now);
            if (placed is null && never is null)
                continue;
            _waiting.RemoveAt(k--);
            Version++;
            if (never is not null)
                Log.Warn($"Schedule: {entry.Symbol} due {run.Due:HH:mm} can't run: {never}");
        }

        // (Those leaving, taken off once they're past the place they leave by.)
        foreach (var running in _running.Values.ToList())
        {
            if (sim.Trains.Find(t => t.Id == running.Train) is not { } train)
            {
                _running.Remove(running.Train);
                Version++;
                continue;
            }

            if (schedule.Find(e => e.Id == running.Run.Entry) is { } stopping && running.Stop < stopping.Stopping.Length)
            {
                if (train.Ai)
                    Stopping(sim, train, stopping, running, now);
                else
                    _running[running.Train] = running with { Stop = stopping.Stopping.Length, Until = null };
                continue;
            }

            if (running.Off is not { } off)
            {
                if (!train.Ai || train.Crew.State == CrewState.TiedDown)
                {
                    // (Tied down where it's going: its crew off, the train left for players to work.)
                    if (train.Ai)
                        sim.CrewOff(train);
                    _running.Remove(running.Train);
                    Version++;
                }

                continue;
            }

            var on = Covers(train, off);
            var stood = on && Math.Abs(train.Speed) < 0.05 ? running.Standing + standing : 0.0;
            if (running.Reached && !on || on && stood >= StandOff)
            {
                _running.Remove(running.Train);
                Version++;
                sim.Remove(train);
                continue;
            }

            _running[running.Train] = running with { Reached = running.Reached || on, Standing = stood };
        }
    }

    /// A train making its stops: at a stop's place and stood (its crew's done its order), the work done and its time there begun; its
    /// time up, ordered on to the next (a stop whose place has gone, passed by).
    private void Stopping(Simulation sim, Train train, ScheduledTrain entry, ScheduledRunning running, DateTime now)
    {
        var lines = sim.Railway.Lines;
        var stop = entry.Stopping[running.Stop];
        var place = lines.Locations.Find(l => l.Id == stop.Place);
        if (running.Until is null && place is not null)
        {
            var front = sim.Railway.Place(train.Path.FrontLeg, train.Path.Front).At;
            var near = Lineup.DistanceTo(lines, place, (front.X, front.Z));
            if (train.Crew.State is not (CrewState.Done or CrewState.Waiting) || near > AtStop)
                return;
            switch (stop.Work)
            {
                case StopWork.SetOut when Block(sim, train, place) is var n and > 0 && n < train.Cars.Count:
                    // (Its rear block cut off where it stands: backed a little (its rear leading), and those cars left.)
                    sim.PutCrew(train, new CrewOrder(false, CrewHow.Distance, CrewThen.Uncouple, Distance: 1.0, Leave: n, Mph: 3.0));
                    break;
                case StopWork.PickUp when CarsAhead(sim, train, place):
                    sim.PutCrew(train, new CrewOrder(true, CrewHow.Couple, Mph: 5.0));
                    break;
                case StopWork.AddHelpers when Helpers(stop) is { Count: > 0 } helpers:
                    if (sim.AddHelpers(train, helpers) is null)
                        Log.Warn($"Schedule: {entry.Symbol}'s helpers at {place.Name} have no room behind it");
                    break;
                case StopWork.CutHelpers:
                    sim.CutHelpers(train);
                    break;
                case StopWork.Hold:
                    sim.Signals.Write(train.Id, sim.Signals.SheetOf(train.Id) with { Held = true });
                    break;
            }

            _running[running.Train] = running with { Until = now.AddMinutes(Math.Max(stop.Minutes, 0)) };
            return;
        }

        if (running.Until is { } until && now < until)
            return;
        // (Its work there done first: its crew's cut or coupling finished; held, released.)
        if (train.Crew.State is CrewState.Running or CrewState.Coupling or CrewState.Stretching or CrewState.Stopping
            || stop.Work == StopWork.Hold && sim.Signals.SheetOf(train.Id).Held)
            return;
        var next = running.Stop + 1;
        while (next < entry.Stopping.Length && lines.Locations.All(l => l.Id != entry.Stopping[next].Place))
            next++;
        _running[running.Train] = running with { Stop = next, Until = null };
        Version++;
        if (sim.Trains.Find(t => t.Id == running.Train) is { } on && Ends(lines, entry).To is { } to && OrderOn(lines, entry, next, to) is { } order)
            sim.PutCrew(on, order with { Forward = Toward(sim, on, order.Place) });
    }

    /// A train players have made up sent out as an outbound entry: its symbol written, its AI crew ordered on its stops to where it's
    /// going (the way the place lies), and run as the entry's train from there (taken off beyond the route, or tied down on it). Why
    /// not, if it can't be.
    internal string? Depart(Simulation sim, Train train, int entryId)
    {
        var lines = sim.Railway.Lines;
        if (lines.Schedule.Find(e => e.Id == entryId) is not { Outbound: true } entry)
            return "There's no such outbound train on the schedule";
        if (Ends(lines, entry).To is not { } to)
            return "Where it's going isn't on the route";
        if (train.Cars.All(c => c.Systems is null))
            return "It has no engines";
        if (_running.ContainsKey(train.Id))
            return "It's running on the schedule already";
        var stop = 0;
        while (stop < entry.Stopping.Length && lines.Locations.All(l => l.Id != entry.Stopping[stop].Place))
            stop++;
        var order = OrderOn(lines, entry, stop, to);
        sim.PutCrew(train, order with { Forward = Toward(sim, train, order.Place) });
        train.Symbol = entry.Symbol;
        sim.Retell(train);
        var now = Now();
        _running[train.Id] = new ScheduledRunning(train.Id, new ScheduleRun(entry.Id, now.Date, now), now, to.Kind == LocationKind.Beyond ? to.At : null, Stop: stop);
        Version++;
        return null;
    }

    /// The way the lead unit faces (+1: towards its path's front) as it runs forward.
    private static int Way(Train train) => train.LeadFacing;

    /// Which way (its lead unit's forward, or not) a train's to run to get to a place: forward, unless the place is only behind it.
    private static bool Toward(Simulation sim, Train train, ((double X, double Z) From, (double X, double Z) To)? place)
    {
        if (place is not var (from, to))
            return true;
        var front = Way(train) > 0;
        var ahead = Lookahead.Along(sim.Railway, train, front, LookFor, [from, to], OnTrack);
        var behind = Lookahead.Along(sim.Railway, train, !front, LookFor, [from, to], OnTrack);
        if (ahead.Count > 0 || behind.Count > 0)
            return ahead.Count > 0;
        // (Not on the way either end as its switches are lined (a spur's, say): the nearer way it could be lined, any way they're thrown.)
        var path = train.Path;
        var (head, rear) = ((path.FrontLeg, path.Front), (path.RearLeg.Reversed, path.RearLeg.Length - path.Rear));
        var (onward, back) = (Reach(sim.Railway, front ? head : rear, from, to), Reach(sim.Railway, front ? rear : head, from, to));
        return onward is { } o ? back is not { } b || o <= b : back is null;
    }

    /// How far along track a place is from a point on a leg (travelling it), however the turnouts on the way are thrown; none, not within
    /// LookFor.
    private static double? Reach(Railway railway, (Leg Leg, double Along) start, (double X, double Z) from, (double X, double Z) to)
    {
        var done = new HashSet<(int, bool)>();
        var queue = new PriorityQueue<Leg, double>();
        queue.Enqueue(start.Leg, -start.Along);
        while (queue.TryDequeue(out var leg, out var at))
        {
            if (!done.Add((leg.Segment.Id, leg.Forward)) || at > LookFor)
                continue;
            var part = leg.Segment.Part;
            if (part.DistanceTo(from) <= OnTrack || part.DistanceTo(to) <= OnTrack)
                return Math.Max(at, 0.0);
            foreach (var next in railway.Branches(leg))
                queue.Enqueue(next, at + leg.Length);
        }

        return null;
    }

    /// How far along the track a place is looked for, to know which way to go to it (metres).
    private const double LookFor = 40000.0;

    /// How many cars at a train's rear are bound for a place (a destination tag reading its code): its block there.
    private static int Block(Simulation sim, Train train, LineLocation place)
    {
        var lines = sim.Railway.Lines;
        var rear = Way(train) > 0 ? train.Cars.Count - 1 : 0;
        var step = Way(train) > 0 ? -1 : 1;
        var n = 0;
        for (var k = rear; k >= 0 && k < train.Cars.Count && train.Cars[k].Systems is null && For(lines, train.Cars[k], place); k += step)
            n++;
        return n;
    }

    /// Whether a car's bound for a place: its destination tag its code.
    private static bool For(LineData lines, TrainCar car, LineLocation place) =>
        place.Code.Length > 0 && string.Equals(car.Destination, place.Code, StringComparison.OrdinalIgnoreCase);

    /// Whether cars (no engine among them) stand just ahead of a train at a place, to couple onto.
    private static bool CarsAhead(Simulation sim, Train train, LineLocation place)
    {
        var front = Way(train) > 0;
        foreach (var other in sim.Trains)
        {
            if (other == train || other.Cars.Any(c => c.Systems is not null) || Math.Abs(other.Speed) > Simulation.CrewStopped)
                continue;
            var ends = new List<(double X, double Z)> { Freight.CarAt(sim.Railway, other, 0), Freight.CarAt(sim.Railway, other, other.Cars.Count - 1) };
            if (ends.Any(e => Lineup.DistanceTo(sim.Railway.Lines, place, e) <= OnTrack + 30.0)
                && Lookahead.Along(sim.Railway, train, front, PickUpReach, ends, OnTrack).Count > 0)
                return true;
        }

        return false;
    }

    /// How far ahead cars are looked for to be picked up (metres).
    private const double PickUpReach = 1500.0;

    /// The order on to a train's stop (past its last stop, to where it's going: beyond the route, to stand there; on it, to tie down).
    private static CrewOrder OrderOn(LineData lines, ScheduledTrain entry, int stop, LineLocation to)
    {
        if (stop < entry.Stopping.Length && lines.Locations.Find(l => l.Id == entry.Stopping[stop].Place) is { } place)
            return new CrewOrder(true, CrewHow.ToPlace, CrewThen.Wait, Place: (place.At, place.At));
        var beyond = to.Kind == LocationKind.Beyond;
        return new CrewOrder(true, CrewHow.ToPlace, beyond ? CrewThen.Wait : CrewThen.TieDown, Place: (to.At, to.At));
    }

    /// The helpers a stop puts on.
    private static List<TrainCar> Helpers(ScheduledStop stop)
    {
        var cars = new List<TrainCar>();
        foreach (var units in stop.Helpers)
            for (var n = 0; n < Math.Clamp(units.Count, 0, 12); n++)
                if (new CarSpec(units.Model, Random.Shared.Next(16), false, 0.0, "", "").Make() is { } unit)
                    cars.Add(unit);
        return cars;
    }

    /// Where a scheduled train's from and going: as set, else as its symbol reads (a Beyond place's code first).
    private static (LineLocation? From, LineLocation? To) Ends(LineData lines, ScheduledTrain entry)
    {
        var reading = Symbols.Read(entry.Symbol, lines);
        LineLocation? Find(int set, string? code) =>
            set != 0 ? lines.Locations.Find(l => l.Id == set) : code is null ? null : lines.Locations.Find(l => l.Code == code && l.Kind == LocationKind.Beyond)
                                                                              ?? lines.Locations.Find(l => l.Code == code);
        return (Find(entry.From, reading?.From), Find(entry.To, reading?.To));
    }

    /// Whether a train's over a place on its track.
    private static bool Covers(Train train, (double X, double Z) at)
    {
        var path = train.Path;
        var legs = path.Legs;
        for (var k = 0; k < legs.Count; k++)
        {
            var leg = legs[k];
            if (leg.Segment.Part.DistanceTo(at) > OnTrack)
                continue;
            var share = leg.Segment.Part.NearestShare(at);
            var along = (leg.Forward ? share : 1.0 - share) * leg.Length;
            var (from, to) = (k == 0 ? path.Rear : 0.0, k == legs.Count - 1 ? path.Front : leg.Length);
            // (Within a stop's length of an end counts: a crew stops a little short of a point.)
            if (along >= from - OnTrack && along <= to + OnTrack)
                return true;
        }

        return false;
    }

    /// A train due put on the route; none, and why it never can be (none: it's waiting for room).
    private (Train? Placed, string? Never) Appear(Simulation sim, ScheduledTrain entry, ScheduleRun run, DateTime now)
    {
        var lines = sim.Railway.Lines;
        var (from, to) = Ends(lines, entry);
        var at = entry.Appear != 0 ? lines.Locations.Find(l => l.Id == entry.Appear) : from;
        if (at is null)
            return (null, "where it's from isn't on the route");
        if (to is null)
            return (null, "where it's going isn't on the route");
        var first = entry.Stopping.Select(s => lines.Locations.Find(l => l.Id == s.Place)).FirstOrDefault(l => l is not null) ?? to;
        // (Off the world: where its nose goes, and how much track's behind it.)
        var off = at.Kind == LocationKind.Beyond ? OffWorld(sim, at, first) : null;
        if (at.Kind == LocationKind.Beyond && off is null)
            return (null, null);
        if (MadeUp(sim, entry, to, off is { } o ? o.Room - 2.0 * Train.Margin : null) is not { Count: > 0 } cars)
            return (null, "it has no engines or cars");
        var length = Train.LengthOf(cars) + 2.0 * Train.Margin;
        var path = off is { } spot
            ? length <= spot.Room + 0.5 ? TrackPath.Lay(sim.Railway, spot.Leg, spot.Along, length) : null
            : OnTrackAt(sim, at, first, length);
        if (path is null || sim.Trains.Any(t => Overlaps(t.Path, path)))
            return (null, null);

        var train = sim.PutScheduled(cars, entry.Symbol, path);
        if (cars.Any(c => c.Commodity.Length > 0))
            sim.Retell(train);

        var stop = 0;
        while (stop < entry.Stopping.Length && lines.Locations.All(l => l.Id != entry.Stopping[stop].Place))
            stop++;
        sim.PutCrew(train, OrderOn(lines, entry, stop, to));
        _running[train.Id] = new ScheduledRunning(train.Id, run, now, to.Kind == LocationKind.Beyond ? to.At : null, Stop: stop);
        return (train, null);
    }

    /// Its engines, then its cars, made: generated by its type (MakeUp.Made); a saved train's; or as its entry lists them (each block's cars
    /// of its kind, or of the kind that usually carries its commodity, loaded or empty, written for its destination or the train's);
    /// made up in blocks (MakeUp).
    private static List<TrainCar>? MadeUp(Simulation sim, ScheduledTrain entry, LineLocation to, double? fits = null)
    {
        var lines = sim.Railway.Lines;
        var places = entry.Stopping.Select(s => s.Place).Append(to.Id).ToList();
        var blocks = new Dictionary<int, int>();
        int BlockOf(TrainCar car)
        {
            var place = lines.Locations.Find(l => l.Code.Length > 0 && string.Equals(l.Code, car.Destination, StringComparison.OrdinalIgnoreCase))?.Id ?? to.Id;
            if (!blocks.TryGetValue(place, out var at))
                blocks[place] = at = places.IndexOf(place) is var i and >= 0 ? i : places.Count - 1;
            return at;
        }

        // (Generated by its type: its cars and its power.)
        if (entry.Made is { } made)
            return MakeUp.Made(sim, entry, made, to, BlockOf, Random.Shared, fits);

        if (Listed(sim, entry, to) is not { Count: > 0 } listed)
            return null;
        var power = listed.TakeWhile(c => c.Systems is not null).ToList();
        return MakeUp.Order(power, listed.Skip(power.Count).ToList(), BlockOf);
    }

    /// Its engines, then its cars, as its entry lists them (a block's cars numbered apart from the cars there are, carrying its commodity
    /// where it's one).
    private static List<TrainCar>? Listed(Simulation sim, ScheduledTrain entry, LineLocation to)
    {
        var cars = new List<TrainCar>();
        var saved = entry.PowerTrain.Length > 0 || entry.CarsTrain.Length > 0 ? TrainFiles.All() : [];
        static bool Engine(CarSpec spec) => VehicleLibrary.Find(spec.Vehicle)?.Kind == VehicleKind.Locomotive;
        if (entry.PowerTrain.Length > 0)
            cars.AddRange(saved.Find(s => s.Name == entry.PowerTrain)?.Cars.Where(Engine).Select(c => c.Make()).OfType<TrainCar>() ?? []);
        else
            foreach (var units in entry.Units)
                for (var n = 0; n < Math.Clamp(units.Count, 0, 12); n++)
                    if (new CarSpec(units.Model, Random.Shared.Next(16), false, 0.0, "", "").Make() is { } unit)
                        cars.Add(unit);
        if (cars.Count == 0)
            return null;

        if (entry.CarsTrain.Length > 0)
            cars.AddRange(saved.Find(s => s.Name == entry.CarsTrain)?.Cars.Where(c => !Engine(c)).Select(c => c.Make()).OfType<TrainCar>() ?? []);
        else
        {
            var taken = sim.Trains.SelectMany(t => t.Cars).Select(Freight.NameOf).ToHashSet();
            foreach (var block in entry.Blocks)
            {
                var commodity = Commodities.Of(block.Kind);
                var kinds = commodity?.Cars ?? [block.Kind];
                var fits = VehicleLibrary.All.Where(v => v.Kind == VehicleKind.Car && kinds.Contains(v.KindName, StringComparer.OrdinalIgnoreCase)).ToList();
                if (fits.Count == 0)
                    continue;
                for (var n = 0; n < Math.Clamp(block.Cars, 0, Train.MostCars); n++)
                {
                    var def = fits[Random.Shared.Next(fits.Count)];
                    var livery = Random.Shared.Next(Math.Max(def.Liveries.Count, 1));
                    if (new CarSpec(def.Id, livery, false, block.Loaded ? 1.0 : 0.0, Freight.NumberFor(def, livery, taken),
                            block.To.Length > 0 ? block.To : to.Code, 0, commodity?.Name ?? "").Make() is { } car)
                    {
                        cars.Add(car);
                        taken.Add(Freight.NameOf(car));
                    }
                }
            }
        }

        return cars.Count > Train.MostCars ? cars[..Train.MostCars] : cars;
    }

    /// The track nearest a place (read in first), and how far along it the place is.
    private static (TrackSegment Segment, double Along)? Near(TrackNetwork network, (double X, double Z) at, string line)
    {
        if (TrackSpans.Place(network, at, line, null) is { } main)
            return main;
        var nearest = network.SegmentsNear(Tiles.Under(at)).Where(s => s.Part.DistanceTo(at) < OnTrack).MinBy(s => s.Part.DistanceTo(at));
        return nearest is null ? null : (nearest, nearest.Part.NearestShare(at) * nearest.Part.Length);
    }

    /// The stretch of track a point's on, half so long each way from it (none: it's on no track, or the track doesn't run so far).
    private static IEnumerable<((double X, double Z), (double X, double Z))> Around(TrackNetwork network, (double X, double Z) at, double length)
    {
        if (network.SegmentsNear(Tiles.Under(at)).Where(s => s.Part.DistanceTo(at) < OnTrack).MinBy(s => s.Part.DistanceTo(at)) is not { } segment)
            yield break;
        var t = segment.Part.NearestShare(at);
        if (TrackNetwork.Along(segment, t, true, length * 0.5 + OnTrack) is { } ahead && TrackNetwork.Along(segment, t, false, length * 0.5 + OnTrack) is { } back)
            yield return (back.At, ahead.At);
    }

    /// How much track there is on from a place along a leg as lined, up to so far (metres).
    private static double Room(Railway railway, Leg leg, double along, double most)
    {
        var room = leg.Length - along;
        while (room < most && railway.Onward(leg) is { } next)
            (leg, room) = (next, room + next.Length);
        return room;
    }

    /// Coming on from off the world: its nose at the place facing on into the route (the way to its first stop, or the way the track
    /// goes on further: the other runs off the edge), and how much track there is behind it (metres, up to OffWorldMost); none if there's
    /// no track there, or the way on isn't free to be lined yet.
    private static (Leg Leg, double Along, double Room)? OffWorld(Simulation sim, LineLocation at, LineLocation first)
    {
        if (Near(sim.Railway.Network, at.At, at.Line) is not var (segment, along))
            return null;
        var (ahead, back) = (new Leg(segment, true), new Leg(segment, false));
        var (aheadAlong, backAlong) = (along, segment.Part.Length - along);
        // (Facing the way to its first stop (or where it's going), however the switches are thrown; that not found either way, the way
        // with more room.)
        var (toAhead, toBack) = (Reach(sim.Railway, (ahead, aheadAlong), first.At, first.At), Reach(sim.Railway, (back, backAlong), first.At, first.At));
        var most = OffWorldMost;
        var forward = toAhead is { } a ? toBack is not { } b || a <= b
            : toBack is null && Room(sim.Railway, ahead, aheadAlong, most) >= Room(sim.Railway, back, backAlong, most);
        var (leg, behind) = forward ? ((ahead, aheadAlong), (back, backAlong)) : ((back, backAlong), (ahead, aheadAlong));
        if (!KeepOn(sim, leg.Item1, leg.Item2, ClearAhead))
            return null;
        return (leg.Item1, leg.Item2, Room(sim.Railway, behind.Item1, behind.Item2, most));
    }

    /// How far behind an off-world place the track's looked along for a train coming on there (metres).
    private const double OffWorldMost = 6000.0;

    /// The facing switches on from a place, so far, kept off yard and industry track (thrown for the other way, where they're free to
    /// be: AiDispatcher.Throwable): a train coming on there runs onto the route's running track, however the last train left them. False: one
    /// that isn't can't be yet (it doesn't come on till it can).
    private static bool KeepOn(Simulation sim, Leg leg, double along, double most)
    {
        var railway = sim.Railway;
        for (var gone = leg.Length - along; gone < most; gone += leg.Length)
        {
            var branches = railway.Branches(leg);
            if (branches.Count == 2 && railway.Network.JunctionAt(leg.End) is { Kind: not JunctionKind.Diamond } junction
                && branches.FindIndex(b => !IntoYard(railway, b)) is var way and >= 0 && branches.Exists(b => IntoYard(railway, b))
                && railway.SetOf(junction) != way)
            {
                if (!AiDispatcher.Throwable(sim, junction))
                    return false;
                sim.Signals.Throw(junction, way);
            }

            if (railway.Onward(leg, look: true) is not { } next)
                return true;
            leg = next;
        }

        return true;
    }

    /// Whether a branch runs into yard or industry track before the next switch (or within IntoYardReach).
    private static bool IntoYard(Railway railway, Leg leg)
    {
        for (var gone = 0.0; gone < IntoYardReach; gone += leg.Length)
        {
            if (Lookahead.YardTrack(leg.Segment))
                return true;
            if (railway.Branches(leg).Count != 1 || railway.Onward(leg, look: true) is not { } next)
                return false;
            leg = next;
        }

        return false;
    }

    private const double IntoYardReach = 1000.0;

    /// Standing at a place on the route: on a free track there long enough for it (a yard's tracks, departure tracks first; another
    /// place's, the track its point's on, as long as the train each way from it), its front at the end nearer where it's going.
    private static TrackPath? OnTrackAt(Simulation sim, LineLocation at, LineLocation to, double length)
    {
        var lines = sim.Railway.Lines;
        var network = sim.Railway.Network;
        YardRole[] order = [YardRole.Departure, YardRole.RunThrough, YardRole.Receiving, YardRole.Classification, YardRole.Storage];
        var stretches = at.Kind == LocationKind.Yard
            ? lines.YardTracks.Where(y => y.Yard == at.Id && order.Contains(y.Role)).OrderBy(y => Array.IndexOf(order, y.Role)).Select(y => (y.From, y.To)).ToList()
            : [.. Around(network, at.At, length)];
        var goal = to.At;
        foreach (var (a, b) in stretches)
        {
            network.SegmentsNear(Tiles.Under(a));
            network.SegmentsNear(Tiles.Under(b));
            if (TrackStretches.Between(network, a, b) is not var (_, segments, stretch) || stretch < length)
                continue;
            // (Its front at a yard track's first end; another place's, the end nearer where it's going, a little short of it.)
            var (front, rear) = at.Kind == LocationKind.Yard || Distance(a, goal) <= Distance(b, goal) ? (a, b) : (b, a);
            if (segments.Where(s => s.Part.DistanceTo(front) < LineData.OnTrack).MinBy(s => s.Part.DistanceTo(front)) is not { } segment)
                continue;
            var share = segment.Part.NearestShare(front);
            var (x, z) = segment.Part.DirectionAt(share);
            var forward = x * (front.X - rear.X) + z * (front.Z - rear.Z) > 0.0;
            var along = (forward ? share : 1.0 - share) * segment.Part.Length;
            var leg = new Leg(segment, forward);
            var path = TrackPath.Lay(sim.Railway, leg, Math.Max(along - Math.Min(5.0, (stretch - length) * 0.5), 0.0), length);
            if (path is not null && !sim.Trains.Any(t => Overlaps(t.Path, path)))
                return path;
        }

        return null;
    }

    private static double Distance((double X, double Z) a, (double X, double Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// The track a path covers: each segment and the piece of it (metres from its From node).
    private static IEnumerable<(int Segment, double Lo, double Hi)> Pieces(TrackPath path)
    {
        var legs = path.Legs;
        for (var k = 0; k < legs.Count; k++)
        {
            var leg = legs[k];
            var (a, b) = (k == 0 ? path.Rear : 0.0, k == legs.Count - 1 ? path.Front : leg.Length);
            var (x, y) = leg.Forward ? (a, b) : (leg.Length - b, leg.Length - a);
            yield return (leg.Segment.Id, Math.Min(x, y), Math.Max(x, y));
        }
    }

    private static bool Overlaps(TrackPath a, TrackPath b)
    {
        var mine = Pieces(b).ToList();
        foreach (var (segment, lo, hi) in Pieces(a))
            foreach (var (other, olo, ohi) in mine)
                if (segment == other && Math.Min(hi, ohi) - Math.Max(lo, olo) > -1.0)
                    return true;
        return false;
    }
}
