using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Track warrants on a dark main (built in memory, the game not started), through the game's own commands: an AI crew held where dark
/// territory starts with no warrant (and PTC's stop there), a warrant issued and obeyed to its limit, report clear refused in the
/// limits, a second warrant run into and the first reported clear behind it by the crew, another train's warrant over the same track
/// refused unless joint, and the warrants saved and put back and sent over the wire.
public static class Warrants
{
    public const string Name = "warrants";

    private const double Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-warrants-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { Play(run, folder); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder)
    {
        const string line = "TEST";
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Begin();
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (6000.0, 0.0))], null, null, "Main");
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (40.0, line);

        // (Places: A behind where the train stands, B, C and D on; the main dark from 1000 m on.)
        var lines = new LineData();
        lines.Locations.Add(new LineLocation(1, LocationKind.Station, "Alpha", line, (800.0, 0.0), "AAA"));
        lines.Locations.Add(new LineLocation(2, LocationKind.Station, "Bravo", line, (3200.0, 0.0), "BBB"));
        lines.Locations.Add(new LineLocation(3, LocationKind.Station, "Charlie", line, (4600.0, 0.0), "CCC"));
        lines.Locations.Add(new LineLocation(4, LocationKind.Station, "Delta", line, (5500.0, 0.0), "DDD"));
        lines.Dark.Add(new DarkStretch(5, line, (1000.0, 0.0), (5800.0, 0.0)));
        lines.NextId = 6;
        lines.Save(folder);

        var sim = new Simulation(track);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var main = track.Segments.Values.OrderBy(s => Math.Min(s.Part.At(0.0).X, s.Part.At(1.0).X)).First();
        var far = track.Segments.Values.First(s => Math.Min(s.Part.At(0.0).X, s.Part.At(1.0).X) <= 5400.0 && Math.Max(s.Part.At(0.0).X, s.Part.At(1.0).X) > 5400.0);
        var farForward = far.Part.At(1.0).X > far.Part.At(0.0).X;
        CarSpec[] cars = [new CarSpec("es44ah", 0, false, 0.0, "", ""), .. Enumerable.Range(0, 5).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))];
        var placed = sim.Apply(new PlaceCommand(cars, main.Id, main.Part.At(1.0).X > main.Part.At(0.0).X, 950.0, ""), 0);
        if (!run.Check(placed is null && sim.Trains.Count == 1, $"A train put on{(placed is null ? "" : $": {placed}")}"))
            return;
        var train = sim.Trains[0];
        double Front(Train t) => sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
        double Rear(Train t) => sim.Railway.Place(t.Path.RearLeg, t.Path.Rear).At.X;
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        void Go(double seconds) { for (var t = 0.0; t < seconds; t += Step) sim.Advance(Step); }
        Go(120.0);
        sim.Apply(new ControlCommand(train.Id, false), 0);
        run.Check(train.Ai, $"AI crew on, its front at {Front(train):0.0} m, rear at {Rear(train):0.0} m");

        // (A second train on the dark main further on, standing.)
        var second = sim.Apply(new PlaceCommand(cars, far.Id, farForward, farForward ? 5400.0 - far.Part.At(0.0).X : far.Part.At(0.0).X - 5400.0, ""), 0);
        var other = sim.Trains.FirstOrDefault(t => t != train);
        if (!run.Check(second is null && other is not null, $"A second train put on at {(other is null ? 0.0 : Front(other)):0.0} m{(second is null ? "" : $": {second}")}") || other is null)
            return;

        void Ordered(string what)
        {
            var why = sim.Apply(new CrewOrderCommand(train.Id, new CrewOrder(true, CrewHow.ToLimit)), 0);
            for (var t = 0.0; t < 900.0; t += Step)
            {
                sim.Advance(Step);
                if (train.Crew.State == CrewState.Done)
                    break;
            }

            run.Note($"{what}: ordered ({why ?? "taken"}), front at {Front(train):0.0} m, crew {train.Crew.State} {train.Crew.HeldBy}");
        }

        run.Note("=== No warrant");
        var look = Ptc.Read(sim.Railway, train, train.LeadUnit, sim.Signals);
        var ptcStop = look.Stops.Find(s => s.Kind == TargetKind.Authority);
        run.Check(ptcStop.Kind == TargetKind.Authority && Math.Abs(ptcStop.Distance - look.Front - (990.0 - Front(train))) < 3.0,
            $"PTC: stop where dark territory starts, {ptcStop.Distance - look.Front:0.0} m ahead of its front (dark at 1000 m)");
        Ordered("To the limit");
        run.Check(Front(train) is > 970.0 and < 1000.0 && train.Crew.State == CrewState.Done,
            $"AI crew stopped short of dark territory: front at {Front(train):0.0} m");

        run.Note("=== Warrant from Alpha to Bravo");
        var given = sim.Apply(new WarrantCommand(train.Id, 1, 2, "", WarrantWork.Proceed, -1), 0);
        var first = sim.Signals.Warrants.Values.FirstOrDefault(w => w.Train == train.Id);
        run.Check(given is null && first is not null && first.Spans.Sum(s => s.Hi - s.Lo) is var covered && Math.Abs(covered - 2400.0) < 1.0,
            $"Issued ({given ?? "done"}): {first?.FromName} TO {first?.ToName}, {first?.Spans.Sum(s => s.Hi - s.Lo):0.0} m of main (800 to 3200)");
        look = Ptc.Read(sim.Railway, train, train.LeadUnit, sim.Signals);
        ptcStop = look.Stops.Find(s => s.Kind == TargetKind.Authority);
        run.Check(ptcStop.Kind == TargetKind.Authority && Math.Abs(ptcStop.Distance - look.Front - (3190.0 - Front(train))) < 3.0,
            $"PTC: stop at the warrant's limit, {ptcStop.Distance - look.Front:0.0} m ahead of its front (limit at 3200 m)");
        Ordered("To the limit");
        run.Check(Front(train) is > 3170.0 and < 3200.0 && train.Crew.State == CrewState.Done,
            $"AI crew stopped short of the limit: front at {Front(train):0.0} m");
        var clear = first is null ? null : sim.Apply(new WarrantClearCommand(first.Id), 0);
        run.Check(clear is not null && sim.Signals.Warrants.Count == 1, $"Report clear in its limits: refused ({clear})");

        run.Note("=== Warrant from Bravo to Charlie, run into");
        given = sim.Apply(new WarrantCommand(train.Id, 2, 3, "", WarrantWork.Proceed, -1), 0);
        run.Check(given is null && sim.Signals.Warrants.Count == 2, $"Issued over its own ({given ?? "done"})");
        Ordered("To the limit");
        run.Check(Front(train) is > 4570.0 and < 4600.0, $"Stopped short of Charlie: front at {Front(train):0.0} m");
        run.Check(first is not null && !sim.Signals.Warrants.ContainsKey(first.Id) && sim.Signals.Warrants.Count == 1,
            $"Its rear past Bravo ({Rear(train):0.0} m): the first reported clear by its crew, {sim.Signals.Warrants.Count} out");

        run.Note("=== Another train over the same track");
        var refused = sim.Apply(new WarrantCommand(other.Id, 2, 4, "", WarrantWork.Proceed, -1), 0);
        run.Check(refused is not null && sim.Signals.Warrants.Count == 1, $"Bravo to Delta over the first train's: refused ({refused})");
        var joint = sim.Apply(new WarrantCommand(other.Id, 2, 4, "", WarrantWork.WorkBetween, train.Id), 0);
        run.Check(joint is null && sim.Signals.Warrants.Count == 2, $"Joint with it: issued ({joint ?? "done"})");

        run.Note("=== Saved and put back");
        var options = new JsonSerializerOptions { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
        var save = JsonSerializer.Deserialize<WorldSave>(JsonSerializer.Serialize(WorldSaves.Take(sim, "test"), options), options)!;
        run.Note($"Saved: {save.Warrants?.Length.ToString() ?? "none"} warrants");
        var back = new Simulation(track);
        WorldSaves.Put(back, save);
        run.Check(Same(back.Signals.Warrants.Values, sim.Signals.Warrants.Values), $"{back.Signals.Warrants.Count} warrants put back as saved");

        run.Note("=== Over the wire");
        var writer = new MessageWriter();
        Protocol.WriteWarrants(writer, sim.Signals);
        var reader = new MessageReader(writer.Bytes);
        var copy = new Simulation(track);
        Protocol.ReadWarrants(ref reader, copy.Signals);
        run.Check(Same(copy.Signals.Warrants.Values, sim.Signals.Warrants.Values), $"{copy.Signals.Warrants.Count} warrants read back as sent");
        var sent = new WarrantCommand(3, 1, 4, "2", WarrantWork.WorkBetween, 9);
        Protocol.Write(writer, sent);
        reader = new MessageReader(writer.Bytes);
        var read = Protocol.ReadCommand(ref reader);
        run.Check(read == sent, $"Warrant command read back as sent: {read}");
    }

    private static bool Same(IEnumerable<TrackWarrant> a, IEnumerable<TrackWarrant> b)
    {
        var (x, y) = (a.OrderBy(w => w.Id).ToList(), b.OrderBy(w => w.Id).ToList());
        return x.Count == y.Count && x.Zip(y).All(p => p.First with { Spans = [] } == p.Second with { Spans = [] } && p.First.Spans.SequenceEqual(p.Second.Spans));
    }
}
