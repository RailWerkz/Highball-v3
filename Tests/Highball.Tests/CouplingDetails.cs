using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;

namespace Highball.Tests;

/// The coupling window on a copy of a route (DrivenTrain): every control worked by a click, a train cut in two by it, and a car's air
/// bled (its brakes let off, where an open angle cock alone leaves them on).
public sealed class CouplingDetails : ITest
{
    public string Name => "coupling-window";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, "es44ah", "b40-8", "gondola_greenville_52", "autorack_89_trilevel", "boxcar_50_hc", "flatcar_centerbeam_73", "tank_trinity_t108_long",
                     "covered_hopper_ps_4750"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train, sim) = (scene.Screen, scene.Train, scene.Simulation);
        var hud = Peek.Field<DriveHud>(screen, "_drive");
        var controls = Peek.Field<TrainControls>(screen, "_controls");
        var size = ImGui.GetIO().DisplaySize;
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), size.X / 1920f);
        var left = size.X - MathF.Round(520f * k) - RailWerkz.UI.Casing.Rim(k);
        var bar = Peek.Field<object>(screen, "_bar");
        var overlay = Peek.Field<object>(screen, "_overlay");
        var top = MathF.Max((float)bar.GetType().GetProperty("Height")!.GetValue(bar)!, (float)overlay.GetType().GetProperty("Bottom")!.GetValue(overlay)!);

        IEnumerable<Step> At(float x, float y)
        {
            Input.Point(left + x * k, top + RailWerkz.UI.Casing.Rim(k) + y * k);
            yield return Step.For(0.12);
            Input.Click();
            yield return Step.For(0.4);
        }

        IEnumerable<Step> Key(int n, int of, float y, float from = 14f, float width = 486f) => At(from + (n + 0.5f) * (width + 3f) / of - 1.5f, y);
        IEnumerable<Step> A(int n, int of, float y) => Key(n, of, y, 14f, 231f);
        IEnumerable<Step> B(int n, int of, float y) => Key(n, of, y, 269f, 231f);
        IEnumerable<Step> P(string key)
        {
            run.Check(PlayWindows.Use(PlayWindows.Window("##coupling", "##couplingpage"), $"##{key}"), $"{key}'s there");
            yield return Step.For(0.4);
        }

        IEnumerable<Step> V()
        {
            var picked = Peek.Field<(int Train, int Car)?>(screen, "_selected");
            run.Check(PlayWindows.Use(PlayWindows.Window("##vehicle", "##vehicleCar"), $"##bleed{picked?.Car}0"), "Bleed air's there");
            yield return Step.For(0.4);
        }

        void Select(TrainCar car, bool rear)
        {
            Peek.Set(screen, "_selected", ((int Train, int Car)?)null!);
            Peek.Set(screen, "_selectedCar", null!);
            Peek.Set(screen, "_coupling", ((TrainCar Car, bool Rear)?)(car, rear));
        }

        IEnumerable<Step> Do(string name, IEnumerable<Step> clicks, Func<bool> now, double wait = 3.0)
        {
            var was = now();
            foreach (var step in clicks)
                yield return step;
            for (var i = 0; i < wait * 4 && !now(); i++)
                yield return Step.For(0.25);
            run.Check(now(), was ? $"{name} (it was already)" : name);
        }

        var cars = train.Cars.ToArray();
        yield return Step.Until(() => cars[0].Systems!.State == EngineState.Running && cars[^1].BrakePipe > 60.0, 100, "the train to charge");
        Select(cars[3], true);
        yield return Step.For(1.5);
        run.Shot("1-coupled");
        var (a, b) = (cars[3], cars[4]);
        var checks = new (string, Func<IEnumerable<Step>>, Func<bool>)[]
        {
            ("Left cock partial", () => P("cock31"), () => a.CockAt(true) == AngleCock.Partial),
            ("Left cock closed", () => P("cock30"), () => a.CockAt(true) == AngleCock.Closed),
            ("Right cock closed", () => P("cock40"), () => b.CockAt(false) == AngleCock.Closed),
            ("Hose parted", () => P("hose0"), () => !train.Hose[3]),
            ("Hose joined again", () => P("hose0"), () => train.Hose[3]),
            ("Hose parted again", () => P("hose0"), () => !train.Hose[3]),
        };
        foreach (var (name, what, now) in checks)
            foreach (var step in Do(name, what(), now))
                yield return step;
        run.Note($"NOTE  Coupler force {train.CouplerForce[3] / 4448.0:0} klb");
        foreach (var step in Do("Uncoupled", P("uncouple0"), () => !train.Coupled[3]))
            yield return step;
        foreach (var step in Do("Left knuckle shut", P("knuckle30"), () => !a.KnuckleOpen(true)))
            yield return step;
        foreach (var step in Do("Right knuckle open", P("knuckle41"), () => b.KnuckleOpen(false)))
            yield return step;
        foreach (var step in Do("Right cock opened", P("cock42"), () => b.CockAt(false) == AngleCock.Open))
            yield return step;
        run.Shot("2-venting");
        yield return Step.Until(() => b.BrakePipe < 1.0, 40, "the rear cars' pipe to empty");
        yield return Step.For(3.0);
        run.Note($"NOTE  Pipe empty: cylinders {string.Join(" ", cars.Skip(4).Select(c => c.Cylinder.ToString("0")))}, valves {string.Join(" ", cars.Skip(4).Select(c => c.Valve))}");
        run.Check(b.Cylinder > 20.0, "An open angle cock leaves the car's brakes on");
        foreach (var step in Do("Bleed air", P("bleed40"), () => b.BleedLeft > 0.0))
            yield return step;
        run.Shot("3-bleeding");
        var began = DateTime.UtcNow;
        yield return Step.Until(() => b.BleedLeft <= 0.0, 25, "the car to bleed");
        run.Note($"NOTE  Bled in {(DateTime.UtcNow - began).TotalSeconds + 0.6:0.0} s: reservoirs {b.Auxiliary:0} {b.EmergencyReservoir:0}, cylinder {b.Cylinder:0}, valve {b.Valve}; next car {cars[5].Cylinder:0}");
        run.Check(b.Cylinder < 1.0 && b.Auxiliary < 1.0 && b.EmergencyReservoir < 1.0 && b.Valve == BrakeValve.Release, "Bled, its brakes are off");
        run.Check(cars[5].Cylinder > 20.0, "The next car's stay on");
        run.Shot("4-bled");

        // (Drawn apart: the train's split, and what's selected is the front part's rear.)
        Input.Press(ImGuiKey.F1);
        (controls.Reverser, controls.Automatic, controls.Independent, controls.Notch) = (1, 0.0, 0.0, 2);
        var gap = 0.0;
        for (var i = 0; i < 400 && sim.Trains.Count < 2; i++)
        {
            if (train.Extension.Length > 3)
                gap = Math.Max(gap, train.Extension[3]);
            yield return Step.For(0.1);
        }

        run.Note($"NOTE  Drawn {gap:0.00} m apart as it split");
        run.Check(sim.Trains.Count == 2, "Drawn apart, split in two");
        (controls.Notch, controls.Independent) = (0, 1.0);
        yield return Step.For(1.5);
        run.Shot("5-rear-dash");
        run.Note($"NOTE  Dash as far as {hud.Right:0}, the window from {left:0}");
        var windowed = PlayWindows.Window("##coupling");
        run.Check(windowed.Pos.Y + windowed.Size.Y <= hud.Top + 1f, "The window stops at the dash");
        foreach (var step in At(502f, 30f))
            yield return step;
        yield return Step.For(0.8);
        run.Check(MathF.Abs(hud.Left + hud.Right - size.X) < 3f, "The dash is in the middle");
        Select(a, true);
        yield return Step.For(0.8);
        Input.Press(ImGuiKey.F1);
        yield return Step.Until(() => sim.Trains.All(t => Math.Abs(t.Speed) < 0.01), 40, "it to stop");
        yield return Step.For(1.0);
        var front = sim.Trains.First(t => t.Cars.Contains(a));
        foreach (var step in Do("EOT hung", P("device1"), () => a.DeviceAt(true) == EndDevice.Eot))
            yield return step;
        foreach (var step in Do("Flag hung", P("device2"), () => a.DeviceAt(true) == EndDevice.Flag))
            yield return step;
        foreach (var step in Do("Nothing hung", P("device0"), () => a.DeviceAt(true) == EndDevice.None))
            yield return step;
        foreach (var step in Do("Rear cock partial", P("cock31"), () => a.CockAt(true) == AngleCock.Partial))
            yield return step;
        run.Shot("6-rear");
        foreach (var step in Do("Rear cock closed", P("cock30"), () => a.CockAt(true) == AngleCock.Closed))
            yield return step;
        foreach (var step in Do("Rear knuckle open", P("knuckle31"), () => a.KnuckleOpen(true)))
            yield return step;

        // (The rear part's front, its knuckle broken as if it had parted.)
        Peek.Set(b, "<FrontKnuckleBroken>k__BackingField", true);
        Select(b, false);
        yield return Step.For(1.2);
        run.Shot("7-front-broken");
        foreach (var step in Do("New knuckle", P("fit0"), () => !b.FrontKnuckleBroken))
            yield return step;
        foreach (var step in Do("Front knuckle shut", P("knuckle00"), () => !b.KnuckleOpen(false)))
            yield return step;

        // (A car on a charged pipe: bled, it fills again from it. Its neighbour's an engine, with no rod.)
        var gondola = cars[2];
        Select(cars[1], true);
        yield return Step.For(1.0);
        yield return Step.Until(() => gondola.BrakePipe > 60.0 && gondola.Auxiliary > 40.0, 60, "the front part to charge again");
        foreach (var step in Do("Gondola bled", P("bleed20"), () => gondola.BleedLeft > 0.0))
            yield return step;
        run.Shot("8-engine-and-car");
        yield return Step.Until(() => gondola.BleedLeft <= 0.0, 25, "it to be let go");
        var least = gondola.Auxiliary;
        yield return Step.For(8.0);
        run.Note($"NOTE  Bled on a charged pipe: down to {least:0} psi, {gondola.Auxiliary:0} eight seconds after; pipe {gondola.BrakePipe:0}");
        run.Check(least < 20.0 && gondola.Auxiliary > least + 2.0, "On a charged pipe it fills again");

        // (The vehicle window's own, and closing.)
        foreach (var step in At(502f, 30f))
            yield return step;
        run.Check(Peek.Field<(TrainCar, bool)?>(screen, "_coupling") is null, "Closed by its cross");
        Peek.Set(screen, "_selected", ((int Train, int Car)?)(front.Id, 3));
        yield return Step.For(1.2);
        foreach (var step in Do("Bleed air on the vehicle window", V(), () => a.BleedLeft > 0.0))
            yield return step;
        run.Shot("9-vehicle");
        foreach (var step in Do("and let go", V(), () => a.BleedLeft <= 0.0, 0.5))
            yield return step;
        run.Pass("Done");
    }
}
