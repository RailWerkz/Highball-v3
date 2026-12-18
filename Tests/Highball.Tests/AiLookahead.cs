using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// What an AI train's crew see ahead (Sim.Lookahead), on a main with a siding built in memory (the game not started): the end of the
/// track, a blocked switch both ways (a track blocked off at both ends), a switch lined against it, cars standing ahead, cars fouling
/// the track that meets its own, and speed limits held till the train's past them.
public static class AiLookahead
{
    public const string Name = "ai-lookahead";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-ailook-" + Guid.NewGuid().ToString("N"));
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
        track.LayChain(flat, [TrackPart.Straight((0.0, 0.0), (4000.0, 0.0))], null, null, "Main");
        track.End();
        track.Begin();
        var west = track.Place(track.PlanTurnout(MainAt(1000.0), (1000.0, 0.0), (1.0, 0.0), 10, Hand.Left, Hand.Left, 4.5)!, flat);
        var east = track.Place(track.PlanTurnout(MainAt(3000.0), (3000.0, 0.0), (-1.0, 0.0), 10, Hand.Right, Hand.Right, 4.5)!, flat);
        var (a, b) = (FreeEnd(west), FreeEnd(east));
        track.LayChain(flat, [TrackPart.Straight((a.X, a.Z), (b.X, b.Z))], a, b, "Siding");
        track.End();
        var sim = new Simulation(track);
        var wagon = VehicleLibrary.All.First(v => v.Kind == VehicleKind.Car && v.Loads);

        Train Put(TrackSegment on, double x, int cars, double z = 0.0)
        {
            var share = on.Part.NearestShare((x, z));
            var forward = on.Part.At(1.0).X > on.Part.At(0.0).X;
            var why = sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", ""), .. Enumerable.Range(0, cars).Select(_ => new CarSpec(wagon.Id, 0, false, 1.0, "", ""))],
                on.Id, forward, (forward ? share : 1.0 - share) * on.Part.Length, ""), 0);
            run.Check(why is null, $"A train put on at {x:0}{(why is null ? "" : $": {why}")}");
            return sim.Trains[^1];
        }

        string Show(Ahead ahead) => string.Join(", ", ahead.Stops.Take(4).Select(s => $"{s.Kind} {s.Distance:0.0}"));
        double FrontX(Train t) => sim.Railway.Place(t.Path.FrontLeg, t.Path.Front).At.X;
        double RearX(Train t) => sim.Railway.Place(t.Path.RearLeg, t.Path.Rear).At.X;

        var train = Put(MainAt(2000.0), 2000.0, 5);
        var (front, rear) = (FrontX(train), RearX(train));
        run.Note($"      Train from {rear:0.0} to {front:0.0}");
        var look = new Lookahead();
        Ahead Read(bool forward, double reach = 3000.0) => look.Read(sim.Railway, sim.Signals, sim.Trains, train, forward, reach, 0.0, true);

        run.Note("=== The end of the track");
        var ahead = Read(true);
        var toEnd = 4000.0 - front - Train.Margin;
        run.Check(ahead.First is { Kind: StopKind.EndOfTrack } end && Math.Abs(end.Distance - (toEnd + 2.0 * Train.Margin - Lookahead.EndShort)) < 3.0,
            $"Forward: stops short of the end, {toEnd:0.0} m on: {Show(ahead)}");

        run.Note("=== A track blocked off at both ends");
        run.Check(sim.Apply(new BlockCommand(-1, east.Id, true), 0) is null && sim.Apply(new BlockCommand(-1, west.Id, true), 0) is null, "Both switches blocked");
        ahead = Read(true);
        var toEast = 3000.0 - front;
        run.Check(ahead.First is { Kind: StopKind.Blocked } eb && eb.Id == east.Id && eb.Distance < toEast - Lookahead.StopShort + 1.0 && eb.Distance > toEast - 120.0,
            $"Forward: stops short of the east switch ({toEast:0.0} m on): {Show(ahead)}");
        ahead = Read(false);
        var toWest = rear - 1000.0;
        run.Check(ahead.First is { Kind: StopKind.Blocked } wb && wb.Id == west.Id && wb.Distance < toWest - Lookahead.StopShort + 1.0 && wb.Distance > toWest - 120.0,
            $"Reverse: stops short of the west switch ({toWest:0.0} m back): {Show(ahead)}");
        sim.Apply(new BlockCommand(-1, east.Id, false), 0);
        sim.Apply(new BlockCommand(-1, west.Id, false), 0);

        run.Note("=== A switch lined against it");
        void Settle() { for (var t = 0.0; t < 15.0; t += 0.05) sim.Advance(0.05); }
        var thrown = sim.Apply(new ThrowCommand(east.Id), 0);
        Settle();
        ahead = Read(true);
        run.Check(thrown is null && ahead.First is { Kind: StopKind.Switch } sw && sw.Id == east.Id,
            $"The east switch thrown for the siding{(thrown is null ? "" : $" ({thrown})")}: forward stops short of it: {Show(ahead)}");
        // (The whole main's one track circuit, the train on it: the switch is locked till it's off. Off, thrown back, and on again.)
        sim.Remove(train);
        Settle();
        var back = sim.Apply(new ThrowCommand(east.Id), 0);
        Settle();
        train = Put(MainAt(2000.0), 2000.0, 5);
        look.Forget();
        Settle();
        ahead = Read(true);
        run.Note($"      Thrown back: {back ?? "done"}");
        run.Check(sim.Railway.SetOf(east) == 0 && !ahead.Stops.Exists(s => s.Kind == StopKind.Switch), $"Thrown back for the main (set {sim.Railway.SetOf(east)}, laid {east.Set}): nothing in the way: {Show(ahead)}");

        run.Note("=== Cars standing ahead");
        var standing = Put(MainAt(2700.0), 2700.0, 3);
        var gap = RearX(standing) - front;
        ahead = Read(true);
        run.Check(ahead.Cars is { } cars && Math.Abs(cars - (gap + 2.0 * Train.Margin)) < 1.0 && ahead.First is { Kind: StopKind.Cars },
            $"Forward: cars {gap:0.0} m on (gap read {ahead.Cars:0.0}): {Show(ahead)}");
        sim.Remove(standing);

        run.Note("=== Cars fouling the siding's switch");
        var siding = track.Segments.Values.First(s => s.TrackType == "Siding" && !track.IsLeg(s));
        var fouler = Put(siding, siding.Part.At(0.5).X, 2, siding.Part.At(0.5).Z);
        // (Moved till its end's in the fouling point of the west switch.)
        var sidingWestEnd = Math.Min(siding.Part.At(0.0).X, siding.Part.At(1.0).X);
        var toward = FrontX(fouler) < RearX(fouler) ? 1.0 : -1.0;
        var over = Math.Min(FrontX(fouler), RearX(fouler)) - (sidingWestEnd - 20.0);
        fouler.Path.Move(toward * over);
        ahead = Read(false);
        run.Check(ahead.Stops.Exists(s => s.Kind == StopKind.Fouled && s.Id == fouler.Id),
            $"Reverse: stops short of the west switch, fouled by cars on the siding (their end at {Math.Min(FrontX(fouler), RearX(fouler)):0.0}): {Show(ahead)}");
        sim.Remove(fouler);

        run.Note("=== Speed limits");
        foreach (var s in track.Segments.Values.Where(s => s.TrackType == "Main"))
            s.SpeedLimit = s.Part.DistanceTo((3500.0, 0.0)) < 1.0 ? 25.0 : 60.0;
        ahead = Read(true);
        var at = 3600.0 - front;
        var length = Train.LengthOf(train.Cars);
        run.Check(ahead.MphAt(at, 99.0) == 25.0 && ahead.MphAt(1.0, 99.0) == 60.0,
            $"25 mph where it's set, 60 elsewhere: at {at:0} m {ahead.MphAt(at, 99.0)}, here {ahead.MphAt(1.0, 99.0)}");
        var after = ahead.Limits.Where(l => l.Mph == 25.0).Select(l => l.End).DefaultIfEmpty(0.0).Max();
        run.Check(after > 4000.0 - front - 1.0 + length - 5.0, $"Held till the whole train's past it: to {after:0} m ({length:0.0} m long)");
    }
}
