using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The snow-chase start (the route's far end, with this much snow lying: drive-away 1.5 m), then driven off as a player would: the
/// handbrakes released (the vehicle card's Release Handbrakes), the automatic and independent brakes released, the reverser forward and
/// the throttle in this notch (drive-away 2; the driving panel's controls), and, once it's doing that speed (20 mph unless told), a picture from in front of it
/// looking back along it. plow-spray: the same in snow shallow enough to run through, notch 8, for the plow's spray at speed.
public sealed class DriveAway(string name = "drive-away", float snow = 1.5f, int notch = 2, double mph = 20.0) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    /// How long it's given to get there (seconds), and how often its speed's
    /// noted on the way (seconds).
    private const double Given = 300.0, NoteEvery = 15.0;
    private readonly double _wanted = mph * 0.44704;

    /// The chase view's place for the picture: half a turn round from behind (in front, looking back), a little lower than it sits, and
    /// this far off (metres).
    private const float Ahead = MathF.PI, Tilt = -0.18f, Distance = 30f;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (Settings.Current.SnowCover, Settings.Current.Temperature) = (snow, -5f);
                     run.Note($"NOTE  Snow lying {snow} m, {Settings.Current.Temperature} C, weather {Settings.Current.WeatherMode}");
                 }, farEnd: true))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train) = (scene.Screen, scene.Train);

        // The handbrakes off, as the card's Release Handbrakes sends it.
        var link = Peek.Field<GameLink>(screen, "_link");
        var refused = link.Send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false));
        yield return Step.Until(() => train.Cars.All(c => !c.Handbrake), 10, "the handbrakes to release");
        if (!run.Check(refused is null, $"Handbrakes released{(refused is null ? "" : $" (refused: {refused})")}"))
            yield break;

        // The driving panel's controls: what it changes is sent on the next frame, as the panel's own clicks are.
        var controls = Peek.Field<TrainControls>(screen, "_controls");
        if (!run.Check(Peek.Field<int>(screen, "_controlsFor") == train.Id, "Driving this train"))
            yield break;
        (controls.Automatic, controls.Independent, controls.Reverser, controls.Notch) = (0.0, 0.0, 1, notch);
        yield return Step.For(1.0);
        var set = train.Controls;
        run.Check(set.Reverser == 1 && set.Notch == notch && set.Automatic <= 0.005 && set.Independent <= 0.005,
            $"Brakes released, reverser forward, notch {notch} (train has: reverser {set.Reverser}, notch {set.Notch}, auto {set.Automatic:0.00}, ind {set.Independent:0.00})");
        if (run.Stopped)
            yield break;

        // The chase view, swung round in front.
        Input.Press(ImGuiKey._2);
        yield return Step.For(1.0);
        var chase = Peek.Field<ChaseCamera>(screen, "_chase");
        Peek.Set(chase, "_turnTarget", Ahead);
        Peek.Set(chase, "_tiltTarget", Tilt);
        Peek.Set(chase, "_distanceTarget", Distance);

        var started = DateTime.Now;
        var noted = 0.0;
        var fastest = 0.0;
        while (Math.Abs(train.Speed) < _wanted)
        {
            var since = (DateTime.Now - started).TotalSeconds;
            fastest = Math.Max(fastest, Math.Abs(train.Speed));
            if (since >= noted)
            {
                run.Note($"NOTE  {since:0} s: {Math.Abs(train.Speed) / 0.44704:0.0} mph, {Plowing(scene, train)}");
                if (noted == NoteEvery * 2)
                    run.Shot("4-moving");
                noted += NoteEvery;
            }

            if (since > Given)
            {
                run.Shot($"5-front-not-{mph:0}mph");
                run.Fail($"Didn't reach {mph:0} mph in {Given:0} s (fastest {fastest / 0.44704:0.0} mph)");
                yield break;
            }

            yield return Step.Next;
        }

        run.Pass($"{mph:0} mph in {(DateTime.Now - started).TotalSeconds:0} s");
        run.Note($"NOTE  At {mph:0} mph: {Plowing(scene, train)}");
        run.Check(scene.Shown == "Orbit", $"Chase view (shown: {scene.Shown})");
        run.Shot($"5-front-{mph:0}mph");

        // And from beside it, a little ahead, for the spray's arcs out to the side.
        Peek.Set(chase, "_turnTarget", Ahead * 0.65f);
        yield return Step.For(2.0);
        run.Shot("6-side");
    }

    /// How it's plowing, as the game has it: the snow ahead of its leading car (the simulation's), the plows spraying it (the renderer's),
    /// and the powder and chunks in the air.
    private static string Plowing(LocoScene scene, Train train)
    {
        var ahead = train.Cars.Count > 0 ? train.Cars[0].SnowAhead : 0.0;
        if (scene.World.Renderer is not { } renderer)
            return $"snow ahead {ahead:0.00} m";
        var sprays = renderer.Vehicles.Sprays().ToList();
        var exhaust = Peek.Field<object>(renderer, "_exhaust");
        var puffs = Peek.Field<System.Collections.ICollection>(exhaust, "_puffs").Count;
        var chunks = Peek.Field<System.Collections.ICollection>(exhaust, "_chunks").Count;
        var spray = sprays.Count > 0 ? $"spray depth {sprays[0].Depth:0.00} m at {sprays[0].Speed:0.0} m/s" : "no spray";
        return $"snow ahead {ahead:0.00} m, {spray}, {puffs} puffs, {chunks} chunks";
    }
}
