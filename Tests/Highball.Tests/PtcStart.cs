using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The PTC started up through its keys, on an engine on a straight of track built in memory (the game not started): cut out and enforcing
/// nothing, through every step to enforcing; then what puts it back to cut out.
public static class PtcStart
{
    public const string Name = "ptc-start";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-ptc-" + Guid.NewGuid().ToString("N"));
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
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (9000.0, 0.0))], null, null, "Main");
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 10.0), (9000.0, 10.0))], null, null, "Siding");
        track.End();
        foreach (var s in track.Segments.Values)
            (s.SpeedLimit, s.Name) = (30.0, "Test Subdivision");
        var sim = new Simulation(track);
        var segment = track.Segments.Values.First(s => s.TrackType == "Main");
        sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", "")], segment.Id, true, 1000.0, "Q123"), 0);
        for (var t = 0.0; t < 0.3; t += 0.05)
            sim.Advance(0.05);
        if (!run.Check(sim.Trains.Count == 1, "An engine placed"))
            return;
        var train = sim.Trains[0];
        var ptc = new Ptc();
        var c = new TrainControls();
        Train? driven = train;
        double? speed = 0.0;
        void Wait(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.05)
            {
                ptc.Update(0.05, sim.Railway, driven, c, sim.Trains);
                var (notch, automatic) = ptc.Sent(c.Notch, c.Automatic);
                sim.Apply(new ControlsCommand(train.Id, c.Reverser, notch, c.Dynamic, automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell, c.LeadSand), 0);
                if (speed is { } v)
                    for (var k = 0; k < train.Velocity.Length; k++)
                        train.Velocity[k] = v;
                sim.Advance(0.05);
            }
        }

        void Press(string label)
        {
            var key = Array.IndexOf(ptc.Keys, label);
            run.Check(key >= 0, $"{ptc.State} {ptc.Page}: key {label}");
            if (key >= 0)
                ptc.Press(key + 1);
        }

        void At(PtcState state, PtcPage page) => run.Check(ptc.State == state && ptc.Page == page, $"At {state} {page} (is {ptc.State} {ptc.Page})");

        Wait(60.0);
        At(PtcState.CutOut, PtcPage.Map);
        run.Check(ptc.DepartNeeded, "Departure test needed");
        speed = 40.0 * 0.44704;
        Wait(15.0);
        run.Check(!ptc.Penalty && ptc.Warning is null, "Cut out: 10 over the limit, nothing done");
        speed = 0.0;
        Wait(1.0);

        Press("Init"); At(PtcState.CutOut, PtcPage.Erase);
        Press("NO"); At(PtcState.CutOut, PtcPage.Map);
        Press("Init"); Press("YES"); At(PtcState.Initializing, PtcPage.Railroads);
        run.Note($"NOTE  Railroads: {string.Join(", ", ptc.Rows)}");
        run.Check(Array.IndexOf(ptc.Keys, "Submit") < 0, "No Submit till a railroad's added");
        Press("Show All Railroads"); run.Note($"NOTE  All: {string.Join(", ", ptc.Rows)}");
        Press("v"); Press("^"); Press("Add"); Press("Submit"); At(PtcState.Initializing, PtcPage.WaitConfiguration);
        Wait(5.0); At(PtcState.Initializing, PtcPage.Terms);
        Press("Accept"); Press("Select"); Press("Submit"); At(PtcState.Initializing, PtcPage.EmployeeId);
        Press("^"); Press("^"); Press(">"); Press("v"); Press("Done");
        run.Check(ptc.Employee == "2900000", $"Employee ID {ptc.Employee}");
        At(PtcState.Initializing, PtcPage.Pin);
        Press("Done"); Wait(5.0); At(PtcState.Initializing, PtcPage.Clearance);
        Press("Submit"); At(PtcState.Initializing, PtcPage.TrainId);
        run.Check(ptc.TrainName == "Q123", $"Train ID {ptc.TrainName}");
        Press("Yes"); At(PtcState.Initializing, PtcPage.Accept);
        run.Check(Array.IndexOf(ptc.Keys, "Accept") < 0, "No Accept without the lead's orientation");
        Press("Modify"); Press("Locos"); Press("Modify Loco"); ptc.Press(4); Press("Enter"); Press("Enter");
        run.Check(ptc.Consist!.OrientationKnown, "Lead faces " + ptc.Consist.Locos[0].Orientation);
        Press("Length"); for (var k = 0; k < 5; k++) { while (ptc.Digits[ptc.Digit] != 0) ptc.Press(1); Press(">"); }
        Press("Enter"); Press("Accept");
        run.Check(Array.IndexOf(ptc.Keys, "Accept") < 0, "No Accept with no length");
        Press("Request New Consist");
        Press("Modify"); Press("Locos"); Press("Modify Loco"); ptc.Press(4); Press("Enter"); Press("Enter"); Press("Accept");
        run.Note($"NOTE  Consist: {ptc.Consist!.Locos.Count} engines, {ptc.Consist.Length} ft");
        var engines = ptc.Consist.Locos.Count;
        Press("Modify"); Press("Locos"); Press("Add Loco");
        run.Check(Array.IndexOf(ptc.Keys, "Enter") < 0, "No engine numbered nothing");
        Press(">"); Press("^"); Press("Enter"); At(PtcState.Initializing, PtcPage.Locos);
        run.Check(ptc.Consist.Locos.Count == engines + 1, $"Added {ptc.Consist.Locos[^1].Name}, place {ptc.Consist.Locos[^1].Position}");
        Press("Cancel"); run.Check(ptc.Consist.Locos.Count == engines, "Cancel: not added");
        Press("Locos"); Press("Add Loco"); Press("Cancel"); At(PtcState.Initializing, PtcPage.Locos);
        Press("Add Loco"); Press("^"); Press("Enter"); Press("Enter"); At(PtcState.Initializing, PtcPage.Modify);
        run.Check(ptc.Consist.Locos.Count == engines + 1, "Enter: added");
        Press("Accept");
        Press("Accept"); At(PtcState.Disengaged, PtcPage.DepartBegin);

        Press("Begin Test"); At(PtcState.Disengaged, PtcPage.DepartTest);
        Press("Fail Test"); At(PtcState.Disengaged, PtcPage.DepartBegin);
        c.Automatic = 0.0;
        Wait(90.0);
        run.Note($"NOTE  Brake pipe {ptc.Pipe:0} psi");
        Press("Begin Test");
        Wait(0.1);
        run.Check(c.Automatic >= 1.0, "The test puts the brakes on");
        for (var t = 0.0; t < 70.0 && ptc.Page == PtcPage.DepartTest; t += 0.5)
            Wait(0.5);
        At(PtcState.Disengaged, PtcPage.DepartHeard);
        run.Check(ptc.TakeAlert(), $"Its alert sounded, pipe from {ptc.PipeAtFirst:0} to {ptc.Pipe:0} psi");
        Press("Re-run Audible Test"); run.Check(ptc.TakeAlert(), "And again");
        Press("Pass Test");
        run.Check(!ptc.DepartNeeded, "Departure test on file");
        At(PtcState.Disengaged, PtcPage.Track);
        run.Note($"NOTE  Tracks: {string.Join("; ", ptc.Rows)}");
        Press("Select"); run.Note("NOTE  " + ptc.Prompt.Replace('\n', ' '));
        Press("NO"); Press("Select"); Press("YES"); At(PtcState.Disengaged, PtcPage.Direction);
        run.Note($"NOTE  Keys: {string.Join(", ", ptc.Keys)}");
        c.Automatic = 0.0;
        speed = 1.0;
        Wait(10.0);
        At(PtcState.Disengaged, PtcPage.Direction);
        Wait(4.0);
        At(PtcState.Active, PtcPage.Map);
        speed = 0.0;
        Wait(1.0);
        Press("Menu 1"); Press("Select Location"); Press("Select"); Press("YES"); Press("West");
        At(PtcState.Active, PtcPage.Map);
        speed = 1.0; Wait(10.0); At(PtcState.Active, PtcPage.Map);
        Wait(4.0); At(PtcState.Disengaged, PtcPage.Degraded); Press("Acknowledge"); At(PtcState.Disengaged, PtcPage.Direction);
        Wait(20.0); At(PtcState.Disengaged, PtcPage.Direction);
        speed = 0.0; Wait(1.0); Press("East"); At(PtcState.Active, PtcPage.Map);
        speed = 1.0; Wait(20.0); At(PtcState.Active, PtcPage.Map);
        speed = 0.0; Wait(1.0);

        // (The wrong track picked.)
        Press("Menu 1"); Press("Select Location");
        run.Note($"NOTE  Tracks: {string.Join("; ", ptc.Rows)}");
        Press("v"); Press("Select"); Press("YES"); Press("East"); At(PtcState.Active, PtcPage.Map);
        run.Check(ptc.OnTrack == "SIDING", $"Taken to be on {ptc.OnTrack}");
        speed = 1.0; Wait(14.0); At(PtcState.Disengaged, PtcPage.Degraded); Press("Acknowledge"); At(PtcState.Disengaged, PtcPage.Track);
        run.Check(ptc.OnTrack == "Main", $"Found to be on {ptc.OnTrack}");
        speed = 0.0; Wait(1.0); Press("Select"); Press("YES"); Press("East");
        speed = 1.0; Wait(20.0); speed = 0.0; Wait(1.0);
        At(PtcState.Active, PtcPage.Map);

        (driven, train.Driver) = (null, Train.NoDriver); Wait(1.0); (driven, train.Driver) = (train, 0); Wait(0.2);
        At(PtcState.Active, PtcPage.Map);
        speed = 34.0 * 0.44704;
        Wait(15.0);
        run.Check(ptc.OverSpeed && !ptc.Penalty, "Active: 4 over the limit, warned and no more");
        speed = 36.0 * 0.44704;
        Wait(0.5);
        run.Check(ptc.Penalty, "6 over: braked");
        speed = 0.0; Wait(1.0);
        run.Check(!ptc.Penalty, "Let go stopped");
        Running();
        train.Symbol = "Q124"; Wait(0.2);
        At(PtcState.CutOut, PtcPage.Map);
        run.Check(!ptc.DepartNeeded, "Its departure test still good");

        // Once running: restricted mode, parked, cut out and in, the consist changed, its place lost and not acknowledged.
        void Running()
        {
            const double ms = 0.44704;
            c.Reverser = 0;
            At(PtcState.Active, PtcPage.Map);

            speed = 5.0 * ms; Wait(1.0);
            run.Check(Array.IndexOf(ptc.Keys, "Restricted Mode On") < 0, "Moving: no restricted mode");
            speed = 0.0; Wait(1.0);
            Press("Restricted Mode On"); Press("NO"); At(PtcState.Active, PtcPage.Map);
            Press("Restricted Mode On"); Press("YES"); At(PtcState.Restricted, PtcPage.Map);
            run.Check(ptc.Located, "Map still there");
            speed = 15.0 * ms; Wait(10.0);
            run.Check(!ptc.Located && !ptc.OverSpeed && !ptc.Penalty, "Restricted, 15 mph: no map, no warning");
            speed = 19.5 * ms; Wait(5.0);
            run.Check(ptc.OverSpeed && !ptc.Penalty && ptc.Keys.Length == 0, "19.5: warned, its keys dark");
            speed = 20.5 * ms; Wait(0.2);
            run.Check(ptc.Penalty, "20.5: braked");
            speed = 10.0 * ms; Wait(1.0); run.Check(ptc.Penalty, "Held till stopped");
            speed = 0.0; Wait(1.0); run.Check(!ptc.Penalty, "Let go stopped");
            Press("Menu 1"); run.Check(Array.IndexOf(ptc.Keys, "Select Location") < 0, "Restricted: no location picked"); Press("Main");
            Press("Restricted Mode Off"); Press("YES"); At(PtcState.Restricted, PtcPage.Accept);
            run.Check(ptc.Prompt.StartsWith("RESTRICTED MODE WILL NOT"), "Its consist asked for");
            Press("Accept"); At(PtcState.Disengaged, PtcPage.Track);
            Press("Select"); Press("YES"); Press("East"); At(PtcState.Active, PtcPage.Map);

            Press("Menu 1"); Press("Park On"); run.Check(ptc.Parked, "Parked");
            speed = 2.0; Wait(4.0); run.Check(!ptc.Penalty, "Parked, moved 4 s");
            Wait(2.0); run.Check(ptc.Penalty, "6 s: braked");
            speed = 0.0; Wait(1.0); run.Check(!ptc.Penalty && ptc.Parked, "Stopped, let go, still parked");
            Press("Menu 1"); Press("Park Off"); run.Check(!ptc.Parked, "Unparked");
            c.Reverser = 1; Wait(0.2); Press("Menu 1"); run.Check(Array.IndexOf(ptc.Keys, "Park On") < 0, "Not with the reverser ahead"); c.Reverser = 0;

            Press("Cut Out"); Press("NO"); At(PtcState.Active, PtcPage.Map);
            Press("Menu 1"); Press("Cut Out"); Press("YES"); At(PtcState.CutOut, PtcPage.Map);
            speed = 50.0 * ms; Wait(5.0); run.Check(!ptc.Penalty && Array.IndexOf(ptc.Keys, "Cut In") < 0, "Cut out: nothing enforced, no cutting in at 50");
            speed = 18.0 * ms; Wait(1.0); Press("Cut In"); At(PtcState.Disengaged, PtcPage.Track);
            Press("Select"); Press("YES"); Press("East"); At(PtcState.Active, PtcPage.Map);

            speed = 0.0; Wait(1.0);
            var tons = ptc.Consist!.Tons;
            Press("Consist"); Press("Modify"); Press("Weight"); Press("^"); Press("Enter");
            run.Check(ptc.Consist!.Tons != tons, "Changed standing");
            speed = 3.0; Wait(1.0); At(PtcState.Active, PtcPage.Map); run.Check(ptc.Consist!.Tons == tons, "Moved off: as it was");
            speed = 0.0; Wait(1.0);

            Press("Menu 1"); Press("Select Location"); Press("Select Direction"); At(PtcState.Active, PtcPage.Direction);
            Press("West"); At(PtcState.Active, PtcPage.Map);
            speed = 8.0; Wait(3.0); At(PtcState.Disengaged, PtcPage.Degraded);
            run.Check(ptc.Warning is > 100, $"Braking in {ptc.Warning}");
            speed = 1.0; Wait(110.0); run.Check(!ptc.Penalty, "Not yet"); Wait(12.0); run.Check(ptc.Penalty, "Not acknowledged in 2 minutes: braked");
            run.Check(Array.IndexOf(ptc.Keys, "Acknowledge") < 0, "Answered only at a stand");
            speed = 0.0; Wait(1.0); run.Check(!ptc.Penalty, "Let go stopped"); Press("Acknowledge"); Press("East"); At(PtcState.Active, PtcPage.Map);
        }
    }
}
