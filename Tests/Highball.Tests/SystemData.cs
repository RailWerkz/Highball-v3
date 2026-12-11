using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// What the System Summary shows, on a main with a siding built in memory (the game not started): trains' times at control points,
/// their sheets, who blocked what, track and time's times, the dispatcher's stop and hold, end devices and what they do to the brakes;
/// and all of it told to a joined player's copy.
public static class SystemData
{
    public const string Name = "system-data";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-system-" + Guid.NewGuid().ToString("N"));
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
        Func<double, double, double> flat = (_, _) => 100.0;
        TrackSegment MainAt(double x) => track.Segments.Values.First(s => s.TrackType == "Main" && !track.IsLeg(s) && s.Part.DistanceTo((x, 0.0)) < 0.5);
        TrackNode FreeEnd(TrackJunction j) => j.Legs.Select(id => track.Segments[id]).SelectMany(s => new[] { s.From, s.To }).First(n => n.Segments.Count == 1);
        track.Begin();
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (16000.0, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var west = track.Place(track.PlanTurnout(MainAt(2500.0), (2500.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var east = track.Place(track.PlanTurnout(MainAt(5500.0), (5500.0, 0.0), (-1.0, 0.0), 10, Hand.Right, Hand.Right, 4.5)!, flat);
        var (a, b) = (FreeEnd(west), FreeEnd(east));
        track.LayChain(flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
        track.End();
        track.Begin();
        track.MakeControlPoint(west, SignalType.ColorLight);
        track.MakeControlPoint(east, SignalType.ColorLight);
        foreach (var x in new[] { 1000.0, 4000.0, 8000.0 })
            track.SignalStretch(MainAt(x), SignalType.ColorLight, flat);
        foreach (var s in track.Segments.Values)
            s.Name = "Test Sub";
        track.End();
        var sim = new Simulation(track);
        void Wait(double seconds) { for (var t = 0.0; t < seconds; t += 0.05) sim.Advance(0.05); }
        Train Put(double x, int cars)
        {
            var on = MainAt(x);
            var share = on.Part.ShareOf((x, 0.0));
            var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
            var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);
            var why = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", ""), .. Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))],
                on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, "Q123"), 0);
            run.Check(why is null, $"A train put on at {x:0}{(why is null ? "" : $": {why}")}");
            var made = sim.Trains[^1];
            sim.Apply(new HandbrakesCommand(made.Id, HandbrakesCommand.AllCars, false), 0);
            return made;
        }

        void Roll(Train t, double mps, double seconds)
        {
            for (var k = 0.0; k < seconds; k += 0.05) { Array.Fill(t.Velocity, mps); sim.Advance(0.05); }
        }

        Simulation Copy()
        {
            var copy = new Simulation(track, remote: true);
            var w = new MessageWriter();
            foreach (var id in sim.Signals.Sheeted)
            {
                Protocol.WriteSheet(w, sim.Signals, id);
                var r = new MessageReader(w.Bytes.ToArray());
                Protocol.ReadSheet(ref r, copy.Signals);
            }

            Protocol.WriteBlocks(w, sim.Signals);
            var blocks = new MessageReader(w.Bytes.ToArray());
            Protocol.ReadBlocks(ref blocks, copy.Signals);
            return copy;
        }

        Command? Sent(Command command)
        {
            var w = new MessageWriter();
            Protocol.Write(w, command);
            var r = new MessageReader(w.Bytes.ToArray());
            return Protocol.ReadCommand(ref r);
        }

        run.Note("=== Times at control points");
        var train = Put(1500.0, 4);
        run.Check(sim.Signals.OsOf(train.Id).Count == 0, "None yet");
        Roll(train, 20.0, 60.0);
        var times = sim.Signals.OsOf(train.Id);
        run.Check(times.Count == 1 && times[0].Direction == "EAST" && times[0].Mph == 45 && times[0].Subdivision == "TEST SUB" && times[0].Location.Length > 0, $"East past the first: {string.Join(" / ", times)}");
        Roll(train, 20.0, 160.0);
        run.Check(sim.Signals.OsOf(train.Id).Count == 2 && sim.Signals.OsOf(train.Id)[1].Location != times[0].Location, $"And the second: {string.Join(" / ", sim.Signals.OsOf(train.Id))}");
        var front = sim.Railway.Place(train.Path.At(0.0).Leg, train.Path.At(0.0).Along).At.X;
        run.Note($"      Front at {front:0}");
        Roll(train, -20.0, 60.0);
        run.Check(sim.Signals.OsOf(train.Id) is { Count: 3 } back && back[2].Direction == "WEST" && back[2].Location == back[1].Location, $"Backed over it: {string.Join(" / ", sim.Signals.OsOf(train.Id))}");

        run.Note("=== Its sheet");
        var sheet = new TrainSheet { Engine = "CSX 1", Direction = "WEST", Hotd = "X", MaxSpeed = 50, Tbop = 90, TotalHp = 8800, Priority = TrainPriority.High, HazMat = true, HighWide = true,
            KeyTrain = true, Helper = true, Comments = "One\nTwo " + new string('x', 400), Engineer = "SMITH", Conductor = "JONES" };
        var command = new TrainSheetCommand(train.Id, "M555", sheet);
        run.Check(Sent(command) is TrainSheetCommand got && got == command, "The command read back the same");
        var told = 0;
        sim.Tagged += _ => told++;
        run.Check(sim.Apply(command, 3) is null && sim.Signals.SheetOf(train.Id) == sheet && train.Symbol == "M555" && told == 1 && sim.Signals.SheetsToTell.Contains(train.Id), "Written, its symbol too, to be told");
        run.Check(Copy().Signals is var copied && copied.SheetOf(train.Id) == sheet && copied.OsOf(train.Id).SequenceEqual(sim.Signals.OsOf(train.Id)), "Told to a joined player's copy, with its times");

        run.Note("=== Blocks, and track and time");
        var signal = track.Signals.Values.First(s => s.Kind == SignalKind.Controlled).Id;
        var block = MainAt(9000.0).Id;
        sim.Apply(new BlockCommand(-1, -1, true, null, signal), 2);
        sim.Apply(new BlockCommand(-1, east.Id, true), 2);
        sim.Apply(new BlockCommand(block, -1, true), 1);
        run.Check(sim.Signals.DeviceBlocks.Count == 3 && sim.Signals.DeviceBlocks.Values.Select(d => d.Player).Order().SequenceEqual([1, 2, 2]), $"Three: {string.Join(" / ", sim.Signals.DeviceBlocks.Values)}");
        var notes = new BlockNotesCommand(BlockedKind.Signal, signal, "BROKEN");
        run.Check(Sent(notes) is BlockNotesCommand n && n == notes && sim.Apply(notes, 0) is null && sim.Signals.DeviceBlocks[(BlockedKind.Signal, signal)].Notes == "BROKEN", "Its notes written");
        var timeWhy = sim.Apply(new TrackTimeCommand(-1, train.Id, "M555", "A to B", [MainAt(500.0).Id], 1800.0), 0);
        run.Check(timeWhy is null && sim.Signals.TimeWhen.Count == 1 && sim.Signals.TimeWhen.Values.First() is var when && when.Ok != when.Until, $"Track and time: {timeWhy ?? sim.Signals.TimeWhen.Values.First().ToString()}");
        copied = Copy().Signals;
        run.Check(copied.DeviceBlocks.Values.OrderBy(d => d.Id).SequenceEqual(sim.Signals.DeviceBlocks.Values.OrderBy(d => d.Id)) && copied.TimeWhen.SequenceEqual(sim.Signals.TimeWhen), "Told to a joined player's copy");
        sim.Apply(new TrackTimeCommand(sim.Signals.TrackTimes.Keys.First(), train.Id, "", "", [], 0.0), 0);
        sim.Apply(new BlockCommand(-1, -1, false, null, signal), 0);
        sim.Apply(new BlockCommand(block, -1, false), 0);
        run.Check(sim.Signals.DeviceBlocks.Count == 1 && sim.Signals.TimeWhen.Count == 0, "Let be, and ended: gone");
        sim.Apply(new BlockCommand(-1, east.Id, false), 0);

        run.Note("=== Stop, hold, relinquish");
        run.Check(train.Driver == 0, "Driven");
        sim.Apply(new ControlsCommand(train.Id, 1, 0, 0.0, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
        Wait(90.0);
        Roll(train, 15.0, 1.0);
        sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Stop), 3);
        sim.Apply(new ControlsCommand(train.Id, 1, 8, 0.0, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
        Wait(90.0);
        run.Check(Math.Abs(train.Speed) < 0.01 && train.Controls.Notch == 0, $"Stopped, its driver's throttle open or not ({train.Speed:0.00} m/s)");
        sim.Apply(new ControlsCommand(train.Id, 1, 8, 0.0, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
        run.Check(train.Controls.Notch == 8, "Stopped, its driver has it again");
        sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Hold), 3);
        Wait(60.0);
        run.Check(sim.Signals.SheetOf(train.Id).Held && train.Controls.Notch == 0 && Math.Abs(train.Speed) < 0.01, "Held");
        sim.Apply(new TrainSheetCommand(train.Id, "M555", sheet), 3);
        run.Check(sim.Signals.SheetOf(train.Id).Held, "Its sheet written, still held");
        sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Release), 3);
        sim.Apply(new ControlsCommand(train.Id, 1, 4, 0.0, 0.0, false, 0.0, false, default, default, false, false, false, false, false), 0);
        Wait(0.5);
        run.Check(train.Controls.Notch == 4, "Let go on");
        sim.Apply(new ControlsCommand(train.Id, 0, 0, 0.0, 1.0, false, 1.0, false, default, default, false, false, false, false, false), 0);
        sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Stop), 3);
        Wait(90.0);
        run.Check(sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Relinquish), 3) is not null && train.Driver == 0, "Another player can't take it from its driver");
        run.Check(sim.Apply(new TrainOrderCommand(train.Id, TrainOrder.Relinquish), 0) is null && train.Driver == Train.NoDriver, "Let go of by its driver");

        run.Note("=== End devices");
        run.Check(train.Cars[^1].DeviceAt(rear: true) == EndDevice.None && !train.HasEot, "None at first");
        var eot = new EndDeviceCommand(train.Id, EndDevice.Eot);
        run.Check(Sent(eot) is EndDeviceCommand e && e == eot && sim.Apply(eot, 0) is null && train.HasEot, "An EOT hung");
        var writer = new MessageWriter();
        Protocol.WriteTags(writer, train);
        run.Check(train.Tags.Devices.Length == train.Cars.Count && CarSpec.Of(train.Cars[^1]).Make()!.Devices == train.Cars[^1].Devices, "Told, and saved with the car");
        Roll(train, 5.0, 0.2);
        run.Check(sim.Apply(new EndDeviceCommand(train.Id, EndDevice.Flag), 0) is not null, "Not while it's moving");
        Array.Fill(train.Velocity, 0.0);
        Wait(30.0);
        double Vented(bool with)
        {
            sim.Apply(new EndDeviceCommand(train.Id, with ? EndDevice.Eot : EndDevice.None), 0);
            sim.Apply(new ControlCommand(train.Id, true), 0);
            sim.Apply(new ControlsCommand(train.Id, 1, 0, 0.0, 0.0, false, 1.0, false, default, default, false, false, false, false, false), 0);
            Wait(400.0);
            train.Cars[1].SetCock(rear: true, AngleCock.Closed);
            var charged = train.Cars[^1].BrakePipe;
            sim.Apply(new ControlsCommand(train.Id, 1, 0, 0.0, 0.0, true, 1.0, false, default, default, false, false, false, false, false), 0);
            var t = 0.0;
            for (; t < 30.0 && train.Cars[^1].BrakePipe > charged * 0.5; t += 0.02)
                sim.Advance(0.02);
            train.Cars[1].SetCock(rear: true, AngleCock.Open);
            run.Note($"      {(with ? "EOT" : "None")}: rear pipe {charged:0} to half in {t:0.00} s");
            return t;
        }

        var (bare, dumped) = (Vented(false), Vented(true));
        run.Check(bare >= 30.0 && dumped < 5.0, "Past a closed angle cock, the rear dumps only with an EOT");
        sim.Apply(new EndDeviceCommand(train.Id, EndDevice.Flag), 0);
        run.Check(train.Cars[^1].DeviceAt(rear: true) == EndDevice.Flag && !train.HasEot, "A flag instead");
        sim.Apply(new EndDeviceCommand(train.Id, EndDevice.None), 0);
        run.Check(train.Cars[^1].DeviceAt(rear: true) == EndDevice.None, "Taken off");
    }
}
