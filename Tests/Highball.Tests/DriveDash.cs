using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// F1's dash on a copy of a route (its folder in HIGHBALL_TEST_ROUTE; never the route itself): every one of its controls worked with the
/// mouse, each found where it's drawn, and what the train was then sent; the dash pictured idle, pulling, braking, in emergency, and in
/// each theme.
public sealed class DriveDash : ITest
{
    public string Name => "drive-dash";
    public TimeSpan Longest => TimeSpan.FromMinutes(5);

    public IEnumerable<Step> Run(Run run)
    {
        // (HIGHBALL_TEST_DC set: its DC engine leads, the load meter in amps.)
        var dc = Environment.GetEnvironmentVariable("HIGHBALL_TEST_DC") is not null;
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, dc ? "b40-8" : "es44ah", dc ? "es44ah" : "b40-8", "autorack_89_trilevel", "autorack_89_trilevel", "boxcar_50_hc", "covered_hopper_ps_4750"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train) = (scene.Screen, scene.Train);
        Input.Press(ImGuiKey._2);
        yield return Step.For(1.0);
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.0);
        var hud = Peek.Field<DriveHud>(screen, "_drive");
        run.Check(hud.Shown, "F1 shows it");
        var size = ImGui.GetIO().DisplaySize;
        var k = MathF.Min(RailWerkz.UI.Style.S(1f), size.X / 1920f);
        var rim = RailWerkz.UI.Casing.Rim(k);
        var (left, foot) = (hud.Left + rim, size.Y - rim);
        run.Note($"NOTE  Window {size.X:0} x {size.Y:0}, drawn at {k:0.00}");
        run.Shot("1-idle");

        // (A place on the dash as it's drawn at 1080 lines.)
        IEnumerable<Step> Click(float x, float y)
        {
            Input.Point(left + x * k, foot - (1080f - y) * k);
            yield return Step.For(0.15);
            Input.Click();
            yield return Step.For(0.35);
        }

        var c = train.Controls;
        const float Side = 1080f - 158f;
        float Handle(float at, float bottom) => Side + bottom - 7f - at * (bottom - 45f - 14f);
        float Notch(int place, int of) => Handle(place / (of - 1f), 149f);
        var worked = new (string What, float X, float Y, Func<bool> Is)[]
        {
            ("Reverse", 49f, Side + 130f, () => c.Reverser == -1),
            ("Neutral", 49f, Side + 88f, () => c.Reverser == 0),
            ("Forward", 49f, Side + 47f, () => c.Reverser == 1),
            ("Dynamic, set up", 182f, Notch(1, 10), () => c.Dynamic is > 0.0 and < 0.01),
            ("Dynamic 5", 182f, Notch(6, 10), () => Math.Abs(c.Dynamic - 5.0 / 8.0) < 0.01),
            ("Throttle 3, the dynamic let off", 104f, Notch(3, 9), () => c.Notch == 3 && c.Dynamic == 0.0),
            ("Throttle idle", 104f, Notch(0, 9), () => c.Notch == 0),
            ("Automatic, minimum", 260f, Handle(0.1f, 149f), () => c.Automatic > AirBrake.Released && c.Automatic < 0.1),
            ("Automatic, half way", 260f, Handle(0.55f, 149f), () => c.Automatic is > 0.4 and < 0.6),
            ("Automatic, full", 260f, Handle(1f, 149f), () => c.Automatic > 0.98 && !c.Emergency),
            ("Automatic, released", 260f, Handle(0f, 149f), () => c.Automatic <= AirBrake.Released),
            ("Independent, half", 352f, Handle(0.5f, 121f), () => c.Independent is > 0.45 and < 0.55),
            ("Independent, released", 352f, Handle(0f, 121f), () => c.Independent < 0.01),
            ("Front dim", 1270f, Side + 43f, () => c.Front == Headlight.Dim),
            ("Front medium", 1321f, Side + 43f, () => c.Front == Headlight.Medium),
            ("Front bright", 1372f, Side + 43f, () => c.Front == Headlight.Bright),
            ("Rear dim", 1270f, Side + 72f, () => c.Rear == Headlight.Dim),
            ("Rear off", 1218f, Side + 72f, () => c.Rear == Headlight.Off),
            ("Sand", 1336f, Side + 102f, () => c.Sand),
            ("Sand off", 1336f, Side + 102f, () => !c.Sand),
        };
        foreach (var (what, x, y, done) in worked)
        {
            foreach (var step in Click(x, y))
                yield return step;
            run.Check(done(), $"{what} (reverser {c.Reverser}, notch {c.Notch}, dynamic {c.Dynamic:0.000}, auto {c.Automatic:0.000}, ind {c.Independent:0.00}, front {c.Front}, rear {c.Rear})");
        }

        var ditch = c.Ditch;
        foreach (var step in Click(1212f, Side + 102f))
            yield return step;
        run.Check(c.Ditch != ditch, "Ditch lights turned over");
        Input.Point(left + 375f * k, foot - (1080f - Side - 138f) * k);
        yield return Step.For(0.2);
        Input.Down();
        yield return Step.For(0.4);
        run.Check(c.Bail, "Bail off while it's held");
        Input.Up();
        yield return Step.For(0.4);
        run.Check(!c.Bail, "and let go");

        // (Pulling, once its engines are up.)
        yield return Step.Until(() => train.Cars[0].Systems!.MakesPower, 90, "the engine to start");
        Input.Press(ImGuiKey._2);
        foreach (var step in Click(104f, Notch(5, 9)))
            yield return step;
        Input.PointAtMiddle();
        yield return Step.For(25.0);
        run.Check(Math.Abs(train.Speed) > 0.5, "It pulls away");
        run.Note($"NOTE  {train.Speed / 0.44704:0.0} mph, effort {train.Cars[0].Effort / 4448.0:0} klb");
        run.Shot("2-pulling");
        foreach (var theme in RailWerkz.UI.Theme.Names())
        {
            RailWerkz.UI.Theme.Use(theme);
            yield return Step.For(0.5);
            run.Shot($"3-{theme}");
        }

        Game.Instance.ApplyTheme();

        // (Its dynamic brake, a reduction, and the strips under it; then emergency, and out of it.)
        foreach (var step in Click(182f, Notch(7, 10)))
            yield return step;
        foreach (var step in Click(260f, Handle(0.4f, 149f)))
            yield return step;
        // (Not by their keys: the player may have given them others.)
        var strips = Peek.Field<TrainStrips>(screen, "_strips");
        (strips.Air, strips.Coupling) = (true, true);
        yield return Step.For(1.0);
        foot -= 60f * k;
        yield return Step.Until(() => train.Cars[0].DynamicLoad > 0.4, 30, "the dynamic brake to load");
        yield return Step.For(1.0);
        run.Note($"NOTE  Brake cylinders {string.Join(" ", train.Cars.Select(car => car.Cylinder.ToString("0")))}");
        run.Note($"NOTE  Dynamic load {train.Cars[0].DynamicLoad:0.00}, effort {train.Cars[0].Effort / 4448.0:0} klb");
        run.Shot("4-braking");
        foreach (var step in Click(1274f, Side + 135f))
            yield return step;
        run.Check(c.Emergency, "Emergency");
        yield return Step.For(1.0);
        run.Shot("5-emergency");
        foreach (var step in Click(1274f, Side + 135f))
            yield return step;
        run.Check(!c.Emergency, "and out of it");
        Input.Press(ImGuiKey.F1);
        yield return Step.For(1.0);
        run.Check(!hud.Shown, "F1 puts it away");
        run.Shot("6-away");
        run.Pass("Pictured");
    }
}
