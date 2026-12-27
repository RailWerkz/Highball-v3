using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.Sim;

namespace Highball.Tests;

/// The vehicle window, its train's pictures and the air and coupler strips, on a copy of a route (DrivenTrain): each page pictured, with
/// the Drive panel up and away.
public sealed class VehicleDetails : ITest
{
    public string Name => "vehicle-details";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, "es44ah", "b40-8", "gondola_greenville_52", "autorack_89_trilevel", "boxcar_50_hc", "flatcar_centerbeam_73", "tank_trinity_t108_long",
                     "covered_hopper_ps_4750", "open_hopper_100_4bay", "reefer_pcf_57", "autorack_89_trilevel", "es44ah"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train) = (scene.Screen, scene.Train);
        var window = Peek.Field<VehicleWindow>(screen, "_vehicle");
        var hud = Peek.Field<DriveHud>(screen, "_drive");
        var strips = Peek.Field<TrainStrips>(screen, "_strips");
        var size = ImGui.GetIO().DisplaySize;
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), size.X / 1920f);
        var left = size.X - MathF.Round(520f * k) - RailWerkz.UI.Casing.Rim(k);
        var top = MathF.Max(Peek.Field<object>(screen, "_bar") is { } bar ? (float)bar.GetType().GetProperty("Height")!.GetValue(bar)! : 0f, 0f);
        if (Peek.Field<object>(screen, "_overlay") is { } overlay)
            top = MathF.Max(top, (float)overlay.GetType().GetProperty("Bottom")!.GetValue(overlay)!);

        // A click on the panel, by its design's own measures from its top left.
        IEnumerable<Step> At(float x, float y)
        {
            Input.Point(left + x * k, top + RailWerkz.UI.Casing.Rim(k) + y * k);
            yield return Step.For(0.12);
            Input.Click();
            yield return Step.For(0.45);
        }

        // The nth of a row of keys (so many, across a width from its left), or of the pages.
        IEnumerable<Step> Key(int n, int of, float y, float from = 14f, float width = 472f) => At(from + (n + 0.5f) * (width + 3f) / of - 1.5f, y);
        IEnumerable<Step> Page(int n, int of) => Key(n, of, 115f, 14f, 492f);

        // One of the page's keys, by its name.
        IEnumerable<Step> Press(string key)
        {
            var name = Selected() is var (_, at) && train.Cars[at].Systems is null ? "Car" : new[] { "Drive", "Engine", "Brakes", "Train" }[Peek.Field<int>(window, "_enginePage")];
            run.Check(PlayWindows.Use(PlayWindows.Window("##vehicle", $"##vehicle{name}"), $"##{key}"), $"{key}'s there");
            yield return Step.For(0.45);
        }

        // A car's picture along the foot of the screen, over what's under the pictures.
        IEnumerable<Step> Picture(int car, float under = 0f, float past = 0f)
        {
            var x = 10f - past;
            for (var i = 0; i < car; i++)
                x += (float)train.Cars[i].Def.Length * 8f + 13f;
            Input.Point((x + (float)train.Cars[car].Def.Length * 4f + 5f) * k, size.Y - (under + 40f) * k);
            yield return Step.For(0.12);
            Input.Click();
            yield return Step.For(0.8);
        }

        (int, int)? Selected() => Peek.Field<(int Train, int Car)?>(screen, "_selected");
        var clicks = new List<(string Name, Func<IEnumerable<Step>> Do, Func<bool> Now)>();
        void Will(string name, Func<IEnumerable<Step>> what, Func<bool> now) => clicks.Add((name, what, now));

        Peek.Set(screen, "_selected", ((int Train, int Car)?)(train.Id, 0));
        yield return Step.Until(() => train.Cars[0].Systems!.State == EngineState.Running && train.Cars[11].Systems!.State == EngineState.Running, 90, "the engines to start");
        yield return Step.For(3.0);
        run.Shot("1-engine");
        run.Note($"NOTE  Road numbers {string.Join(" ", train.Cars.Select(c => c.RoadNumber))}");
        var (lead, engine) = (train.Cars[0], train.Cars[0].Systems!);
        var was = false;

        // The engine's page.
        Will("Isolate", () => Press("isolation0"), () => !engine.OnLine);
        Will("Stop", () => Press("engine1"), () => engine.State != EngineState.Running);
        Will("Start", () => new[] { Step.Until(() => engine.State == EngineState.Stopped, 30, "the engine to stop") }.Concat(Press("engine0")), () => engine.State is EngineState.Priming or EngineState.Cranking or EngineState.Running);
        Will("Run", () => Press("isolation1"), () => engine.OnLine);
        Will("Lights off", () => Press("breakers21"), () => !engine.LightsBreaker);
        Will("Lights on", () => Press("breakers21"), () => engine.LightsBreaker);
        Will("Fuel pump off", () => Press("breakers20"), () => !engine.FuelPumpBreaker);
        Will("Fuel pump on", () => Press("breakers20"), () => engine.FuelPumpBreaker);
        // The brakes' page.
        Will("Brakes page", () => Page(2, 4), () => Peek.Field<int>(window, "_enginePage") == 2);
        Will("Handbrake applied", () => Press("handbrake1"), () => lead.Handbrake);
        Will("Handbrake released", () => Press("handbrake0"), () => !lead.Handbrake);
        // The train's page.
        Will("Train page", () => Page(3, 4), () => Peek.Field<int>(window, "_enginePage") == 3);
        Will("Set handbrakes", () => Press("handbrakes0"), () => train.Cars.All(c => c.Handbrake));
        Will("Release handbrakes", () => Press("handbrakes1"), () => train.Cars.All(c => !c.Handbrake));
        Will("Retainers up", () => Press("retainers0"), () => train.Cars[4].Retainer == Retainer.HighPressure);
        Will("Retainers down", () => Press("retainers1"), () => train.Cars[4].Retainer == Retainer.Exhaust);
        Will("Independent", () => Press("dpmode1"), () => train.Dp.Mode == DpMode.Independent);
        Will("Remote throttle 3", () => Key(3, 9, 425f), () => train.Dp.RemoteNotch == 3);
        Will("Remote throttle idle", () => Key(0, 9, 425f), () => train.Dp.RemoteNotch == 0);
        Will("Remote dynamic 2", () => Key(2, 9, 481f), () => train.Dp.RemoteDynamic == 2);
        Will("Remote dynamic off", () => Key(0, 9, 481f), () => train.Dp.RemoteDynamic == 0);
        Will("Synchronous", () => Press("dpmode0"), () => train.Dp.Mode == DpMode.Synchronous);
        Will("Second engine picked", () => Picture(1), () => Selected() == (train.Id, 1));
        Will("Make lead unit", () => Press("engines2"), () => train.LeadUnit == 1);
        Will("First engine picked", () => Picture(0), () => Selected() == (train.Id, 0));
        Will("Lead unit again", () => Press("engines2"), () => train.LeadUnit == 0);
        // Driving, and an AI crew's orders.
        Will("Drive page", () => Page(0, 4), () => Peek.Field<int>(window, "_enginePage") == 0);
        Will("Road number typed", () => Typed($"number{train.Id}.0", "3055"), () => lead.RoadNumber == "3055");
        Will("Symbol typed", () => Typed($"symbol{train.Id}", "M514"), () => train.Symbol == "M514");
        Will("Hand to AI crew", () => Press("control0"), () => train.Ai);
        Will("Reverse", () => Press("crewway1"), () => !Order().Forward);
        Will("Forward", () => Press("crewway0"), () => Order().Forward);
        Will("So far", () => Press("crewhow1"), () => Order().How == CrewHow.Distance);
        Will("Farther", () => Press("crewlengthsmore"), () => Order().Lengths == 11);
        Will("Leave cars", () => Press("crewthen1"), () => Order().Then == CrewThen.Uncouple);
        Will("Wait", () => Press("crewthen0"), () => Order().Then == CrewThen.Wait);
        Will("Give order", () => Press("crew0"), () => train.Crew.State is not CrewState.Waiting);
        Will("Stop order", () => Press("crew1"), () => train.Crew.State is not (CrewState.Running or CrewState.Coupling or CrewState.Stretching));
        Will("Take control", () => Press("control0"), () => !train.Ai && train.Driver >= 0);
        // A car's.
        var box = train.Cars[4];
        Will("Boxcar picked", () => Picture(4), () => Selected() == (train.Id, 4));
        Will("Loaded", () => Press("load1"), () => box.Lading >= 0.99);
        Will("Load slid to half", () => At(268f, 209f), () => box.Lading is > 0.4 and < 0.6);
        Will("Empty", () => Press("load0"), () => box.Lading <= 0.0);
        Will("Destination typed", () => Typed($"destination{train.Id}.4", "Selkirk"), () => box.Destination == "Selkirk");
        Will("Car handbrake", () => Press("handbrake1"), () => box.Handbrake);
        Will("Car handbrake off", () => Press("handbrake0"), () => !box.Handbrake);
        Will("Retainer high", () => Press("retainer2"), () => box.Retainer == Retainer.HighPressure);
        Will("Retainer exhaust", () => Press("retainer0"), () => box.Retainer == Retainer.Exhaust);

        (int Train, bool Forward, CrewHow How, int Lengths, int Place, CrewThen Then, int Leave) Order() =>
            Peek.Field<(int, bool, CrewHow, int, int, CrewThen, int)>(window, "_order");
        IEnumerable<Step> Typed(string box, string words)
        {
            foreach (var step in Press(box))
                yield return step;
            foreach (var c in words)
                ImGui.GetIO().AddInputCharacter(c);
            yield return Step.For(0.2);
            Input.Press(ImGuiKey.Enter);
            yield return Step.For(0.5);
        }

        // (Too short a window for the whole page: what's below its foot is scrolled to by a player, not clicked here.)
        foreach (var (name, what, now) in clicks)
        {
            was = now();
            foreach (var step in what())
                yield return step;
            for (var i = 0; i < 12 && !now(); i++)
                yield return Step.For(0.25);
            run.Check(now(), was ? $"{name} (it was already)" : name);
            if (name is "Brakes page" or "Independent" or "Leave cars" or "Boxcar picked" or "Symbol typed" or "Second engine picked")
                run.Shot("2-" + name.Replace(' ', '-').ToLowerInvariant());
        }

        Input.Press(ImGuiKey.F1);
        (strips.Air, strips.Coupling) = (true, true);
        yield return Step.For(1.5);
        run.Shot("3-car-dash-strips");
        run.Check(hud.Top < size.Y - (140f + 186f) * k, "The dash stands on the strips and pictures");
        // (Along to the train's far end with the wheel, where it's longer than the screen's wide.)
        Input.Point(size.X * 0.5f, size.Y - 100f * k);
        yield return Step.For(0.2);
        for (var i = 0; i < 12; i++)
        {
            Input.Wheel(-1f);
            yield return Step.For(0.05);
        }

        var past = MathF.Max(18f + train.Cars.Sum(c => (float)c.Def.Length * 8f + 13f) - size.X / k, 0f);
        foreach (var step in Picture(11, 60f, past))
            yield return step;
        run.Note($"NOTE  Road numbers {string.Join(" ", train.Cars.Select(c => c.RoadNumber))}");
        run.Check(Selected() == (train.Id, 11), "Last engine picked under the dash");
        var before = RailWerkz.UI.Theme.Names();
        foreach (var theme in before)
        {
            RailWerkz.UI.Theme.Use(theme);
            yield return Step.For(0.4);
            run.Shot($"4-{theme.ToLowerInvariant()}");
        }

        Game.Instance.ApplyTheme();
        Peek.Set(window, "_enginePage", 1);
        foreach (var step in At(502f, 30f))
            yield return step;
        yield return Step.For(1.0);
        run.Check(Selected() is null, "Closed by its cross");
        run.Shot("5-dash-strips");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.2);
        run.Shot("6-strips");
        run.Check(hud.Top >= size.Y - 62f * k, "The dash gone, the strips left");
    }
}
