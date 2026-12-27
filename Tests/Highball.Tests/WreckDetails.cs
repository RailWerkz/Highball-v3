using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;

namespace Highball.Tests;

/// The wreck window on a copy of a route (DrivenTrain): a train wrecked at speed, another of its cars picked by its picture, its track
/// mended, a car put back on the track by a click on it, and the wreck cleared away.
public sealed class WreckDetails : ITest
{
    public string Name => "wreck-window";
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
        var size = ImGui.GetIO().DisplaySize;
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), size.X / 1920f);
        var left = size.X - MathF.Round(520f * k) - RailWerkz.UI.Casing.Rim(k);
        var bar = Peek.Field<object>(screen, "_bar");
        var overlay = Peek.Field<object>(screen, "_overlay");
        var top = MathF.Max((float)bar.GetType().GetProperty("Height")!.GetValue(bar)!, (float)overlay.GetType().GetProperty("Bottom")!.GetValue(overlay)!);
        IEnumerable<Step> At(float x, float y)
        {
            Input.Point(left + x * k, top + RailWerkz.UI.Casing.Rim(k) + y * k);
            yield return Step.For(0.15);
            Input.Click();
            yield return Step.For(0.5);
        }

        for (var i = 0; i < train.Velocity.Length; i++)
            train.Velocity[i] = 18.0;
        yield return Step.For(0.5);
        Peek.Set(train.Cars[4], "<Derailed>k__BackingField", Derailment.Climbed);
        yield return Step.Until(() => sim.Wrecks.Shown.Count > 0, 10, "it to come off");
        yield return Step.For(12.0);
        var shown = sim.Wrecks.Shown.ToList();
        run.Note($"NOTE  {shown.Count} cars off, {shown.Select(w => w.Site).Distinct().Count()} wrecks, {sim.Railway.Damage.Count} stretches torn");
        var one = shown.FirstOrDefault(w => w.Car.Def.Id.Contains("boxcar"));
        if (one.Car is null)
            one = shown[0];
        Peek.Set(screen, "_wreck", (int?)one.Id);
        yield return Step.For(1.5);
        run.Shot("1-wreck");
        var mates = sim.Wrecks.Shown.Where(w => w.Site == one.Site).ToList();
        if (mates.Count > 1)
        {
            var second = mates.First(w => w.Id != one.Id);
            // (Where its picture is, as the window lays them out.)
            var (x, row) = (6f, 0);
            foreach (var m in mates)
            {
                var w = (float)m.Car.Def.Length * 6.9f + 12f;
                if (x > 6f && x + w > 480f)
                    (x, row) = (6f, row + 1);
                if (m.Id == second.Id)
                {
                    foreach (var step in At(14f + x + w * 0.5f, 272f + 22f + 32f + 31f + 6f + row * 50f + 25f))
                        yield return step;
                    break;
                }

                x += w;
            }

            run.Check(Peek.Field<int?>(screen, "_wreck") == second.Id, "Another car picked by its picture");
            Peek.Set(screen, "_wreck", (int?)one.Id);
            yield return Step.For(0.4);
        }

        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.5);
        run.Shot("2-dash");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.0);

        // (How far down the keys are: past the rows of cars.)
        var (across, rows) = (6f, 1);
        foreach (var m in mates)
        {
            var w = (float)m.Car.Def.Length * 6.9f + 12f;
            if (across > 6f && across + w > 480f)
                (across, rows) = (6f, rows + 1);
            across += w;
        }

        var mend = 272f + 22f + 32f + 31f + rows * 50f + 18f + 22f + 14f;
        var torn = sim.Railway.Damage.TornOf(one.Site).Any();
        run.Note($"NOTE  Its track {(torn ? "torn up" : "good")}, {mates.Count} cars in {rows} rows");
        foreach (var step in At(260f, mend))
            yield return step;
        run.Check(!sim.Railway.Damage.TornOf(one.Site).Any(), torn ? "Its track mended" : "Its track good (it was)");
        run.Shot("3-mended");
        foreach (var step in At(260f, 272f + 22f + 14f))
            yield return step;
        run.Check(Peek.Field<int?>(screen, "_rerailing") == one.Id, "Waiting to put it back on the track");
        run.Shot("4-placing");
        Input.Press(ImGuiKey.Delete);
        yield return Step.For(0.5);
        run.Check(Peek.Field<int?>(screen, "_rerailing") is null, "Given up with Delete");
        foreach (var step in At(260f, mend + 32f))
            yield return step;
        yield return Step.For(1.0);
        run.Check(sim.Wrecks.Shown.All(w => w.Site != one.Site), "The wreck cleared away");
        run.Check(Peek.Field<int?>(screen, "_wreck") is null, "and its window gone");
        run.Pass("Done");
    }
}
