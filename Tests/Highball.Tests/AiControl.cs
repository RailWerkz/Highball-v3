using System.Text.Json;
using System.Text.Json.Serialization;
using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Control of a train passed between a player and an AI crew through the game's own commands (built in memory, the game not started):
/// let go of to an AI crew (AI Recrew) and taken back only standing, a crew order given by command and refused while it moves, a crew
/// order as it goes over the wire, and an AI crew part way through an order saved and put back, finishing it.
public static class AiControl
{
    public const string Name = "ai-control";

    private const double Step = 0.05;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-aictl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { Play(run, folder); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder)
    {
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Begin();
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (6000.0, 0.0))], null, null, "Main");
        track.End();
        foreach (var s in track.Segments.Values)
            s.SpeedLimit = 40.0;
        var sim = new Simulation(track);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
        var main = track.Segments.Values.First();
        var why = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", ""), .. Enumerable.Range(0, 5).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))],
            main.Id, main.Part.At(1.0).X > main.Part.At(0.0).X, 1500.0, ""), 0);
        if (!run.Check(why is null && sim.Trains.Count == 1, $"A train put on{(why is null ? "" : $": {why}")}"))
            return;
        var train = sim.Trains[0];
        sim.Apply(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false), 0);
        void Go(double seconds) { for (var t = 0.0; t < seconds; t += Step) sim.Advance(Step); }
        void Drive(int notch, double automatic) =>
            sim.Apply(new ControlsCommand(train.Id, 1, notch, 0.0, automatic, false, 0.0, false, default, default, false, false, false, false, false), 0);
        Go(300.0);
        run.Check(train.Driver == 0, $"Player 0 drives it (driver {train.Driver})");

        run.Note("=== Let go of to an AI crew, only standing");
        Drive(4, 0.0);
        Go(30.0);
        var refused = sim.Apply(new ControlCommand(train.Id, false), 0);
        run.Check(refused is not null && train.Driver == 0, $"Moving at {Math.Abs(train.Speed) / 0.44704:0.0} mph: refused ({refused})");
        Drive(0, 1.0);
        for (var t = 0.0; t < 300.0 && Math.Abs(train.Speed) > 0.0; t += Step) { Drive(0, 1.0); sim.Advance(Step); }
        Drive(0, 0.0);
        var released = sim.Apply(new ControlCommand(train.Id, false), 0);
        run.Check(released is null && train.Ai && train.Driver == Train.AiCrew && sim.Crews.ContainsKey(train.Id),
            $"Stopped: AI recrewed ({released ?? "done"}), driver {train.Driver}");

        run.Note("=== A crew order by command");
        var from = train.Odometer;
        var ordered = sim.Apply(new CrewOrderCommand(train.Id, new CrewOrder(true, CrewHow.Distance, Distance: 800.0)), 0);
        Go(40.0);
        run.Check(ordered is null && Math.Abs(train.Speed) > 1.0, $"Ordered forward 800 m: under way at {Math.Abs(train.Speed) / 0.44704:0.0} mph");
        var again = sim.Apply(new CrewOrderCommand(train.Id, new CrewOrder(false, CrewHow.ToLimit)), 0);
        var take = sim.Apply(new ControlCommand(train.Id, true), 0);
        run.Check(again is not null && take is not null && train.Ai, $"Moving: no new order ({again}), not taken ({take})");

        run.Note("=== Saved part way, and put back");
        var save = WorldSaves.Take(sim, "test");
        var options = new JsonSerializerOptions { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
        save = JsonSerializer.Deserialize<WorldSave>(JsonSerializer.Serialize(save, options), options)!;
        var savedTrain = save.Trains.Single();
        run.Check(savedTrain.Crewed && savedTrain.Crew is { How: CrewHow.Distance, Forward: true } left && left.Distance < 800.0 && left.Distance > 0.0,
            $"Saved with its crew: {savedTrain.Crew?.Distance:0.0} m left of 800");
        var gone = train.Odometer - from;
        var back = new Simulation(track);
        var put = WorldSaves.Put(back, save);
        var again2 = back.Trains.SingleOrDefault();
        run.Check(again2 is { Ai: true } && back.Crews.ContainsKey(again2.Id), $"Put back with its AI crew ({put} missed)");
        if (again2 is null)
            return;
        var startedAt = again2.Odometer;
        for (var t = 0.0; t < 600.0; t += Step)
        {
            back.Advance(Step);
            if (back.Crews.TryGetValue(again2.Id, out var c) && c.State == CrewState.Done && Math.Abs(again2.Speed) < 0.01)
                break;
        }

        var total = gone + (again2.Odometer - startedAt);
        run.Check(Math.Abs(total - 800.0) < 18.0, $"Finished its order after: {total:0.0} m in all");

        run.Note("=== Told to stop while it runs");
        var told = new List<CrewState>();
        back.CrewTold += t => told.Add(t.Crew.State);
        back.Apply(new CrewOrderCommand(again2.Id, new CrewOrder(false, CrewHow.Distance, Distance: 2000.0)), 0);
        for (var t = 0.0; t < 60.0; t += Step) back.Advance(Step);
        var speed = Math.Abs(again2.Speed);
        var stopFrom = again2.Odometer;
        var stopped = back.Apply(new CrewOrderCommand(again2.Id, new CrewOrder(true, CrewHow.Stop)), 0);
        var stopTook = 0.0;
        for (; stopTook < 300.0 && again2.Crew.State != CrewState.Done; stopTook += Step) back.Advance(Step);
        run.Check(stopped is null && again2.Crew.State == CrewState.Done && Math.Abs(again2.Speed) < 0.06,
            $"Running at {speed / 0.44704:0.0} mph, told to stop: stood in {stopTook:0} s, {Math.Abs(again2.Odometer - stopFrom):0} m");
        run.Check(told.Contains(CrewState.Running) && told.Contains(CrewState.Stopping) && told[^1] == CrewState.Done,
            $"What its crew was doing told as it changed: {string.Join(", ", told.Distinct())}");

        run.Note("=== Taken back standing");
        var taken = back.Apply(new ControlCommand(again2.Id, true), 0);
        back.Advance(Step);
        run.Check(taken is null && again2.Driver == 0 && !again2.Ai && back.Crews.Count == 0, $"Taken ({taken ?? "done"}): driver {again2.Driver}, crews {back.Crews.Count}");

        run.Note("=== Over the wire");
        var sent = new CrewOrderCommand(7, new CrewOrder(false, CrewHow.ToPlace, CrewThen.Uncouple, 0.0, ((10.5, -3.0), (200.25, 4.0)), 3, 15.0));
        var writer = new MessageWriter();
        Protocol.Write(writer, sent);
        var reader = new MessageReader(writer.Bytes);
        var read = Protocol.ReadCommand(ref reader);
        run.Check(read is CrewOrderCommand got && got.Train == 7 && got.Order == sent.Order, $"Read back as sent: {read}");
        again2.Crew = new CrewStatus(CrewState.Running, StopKind.Signal);
        Protocol.WriteCrew(writer, again2);
        var crewReader = new MessageReader(writer.Bytes);
        var (crewTrain, status) = Protocol.ReadCrew(ref crewReader);
        run.Check(crewTrain == again2.Id && status == again2.Crew, $"What its crew's doing, read back as sent: {status}");
    }
}
