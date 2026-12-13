using Brutal.ImGuiApi;
using Highball.Screens;
using Highball.Sim;

namespace Highball.Tests;

/// The ES44AH put on the Detroit Subdivision's main at milepost 24 (or another place on a main), its cab facing east (the way the mileposts count down), then
/// pictures from its cab: out of the window, then its PTC screen showing its map (told its consist and where it is, enforcing), from
/// the seat and close up.
public sealed class PtcCab(string name = "ptc-cab", double x = 1026777.0, double z = -444658.0) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    /// Where it's put (route metres): milepost 24 on the Detroit Subdivision's main, or another place.
    private readonly (double X, double Z) _post = (x, z);

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, loco: "es44ah", place: Pick))
            yield return step;
        if (!scene.Ready)
            yield break;

        // (Facing east: turned round if its cab's looking west.)
        var railway = scene.Simulation.Railway;
        var train = scene.Train;
        double East()
        {
            var look = Ptc.Read(railway, train, 0);
            return look.Ahead.Count > 0 ? railway.Place(look.Ahead[0].Leg, look.Ahead[0].From).Way.X : 0.0;
        }

        if (East() < 0.0)
        {
            train.Cars[0].Reversed = !train.Cars[0].Reversed;
            run.Note("NOTE  Engine turned to face east");
        }

        run.Check(East() > 0.0, "Cab facing east");
        Input.Press(ImGuiKey._1);
        yield return Step.For(5.0);
        if (!run.Check(scene.Shown == "Cab", $"Cab view shown ({scene.Shown})"))
            yield break;
        run.Shot("4-cab");

        // (The PTC told its consist and where it is, enforcing, its map shown.)
        var ptc = Peek.Field<Ptc>(scene.Screen, "_ptc");
        void Put(string name, object value) => typeof(Ptc).GetProperty(name)!.SetValue(ptc, value);
        Put("Consist", PtcConsist.Of(train));
        Put("Located", true);
        Put("State", PtcState.Active);
        Put("Page", PtcPage.Map);
        // (The game let run, for its PTC screen to be drawn again (only done while it runs); the engine's handbrake holds it.)
        Peek.Set(scene.Screen, "_paused", false);

        // (Time for it to read the route's track and lay out the subdivision it's on, on its worker.)
        yield return Step.For(20.0);
        var cab = Peek.Field<App.CabCamera>(scene.Screen, "_cab");
        foreach (var (turn, tilt, zoom, name) in new[] { (-0.62f, -0.34f, 1f, "5-ptc"), (-0.94f, -0.17f, 1.8f, "6-ptc-close") })
        {
            Peek.Set(cab, "_turnTarget", turn);
            Peek.Set(cab, "_tiltTarget", tilt);
            Peek.Set(cab, "_zoomTarget", zoom);
            Peek.Set(scene.Screen, "_ptcIn", 0f);
            yield return Step.For(3.0);
            run.Shot(name);
        }

        // (Again later, drawn afresh (the game's clock still, its screen's drawn again only when told).)
        yield return Step.For(10.0);
        Peek.Set(scene.Screen, "_ptcIn", 0f);
        yield return Step.For(1.0);
        run.Shot("7-ptc-close-later");

        // (Its map laid out now, from the track under it.)
        var under = Ptc.Read(railway, train, 0);
        var now = PtcScreen.Lay(railway, under, new PtcLayout.Memory());
        run.Note($"NOTE  Map laid now: {now.Tracks.Count} tracks ({string.Join(", ", now.Tracks.Where(t => Math.Abs(t.Lane) <= 3f).Select(t => $"lane {t.Lane} {t.Start:0}..{t.End:0}"))}), {now.Turns.Count} legs, {now.Diamonds.Count} diamonds; drawn last {Peek.Field<float>(scene.Screen, "_ptcIn"):0.0} s to go");
    }

    /// Its place on the main.
    private (double X, double Y, double Z)? Pick(Railway railway, (double X, double Z) opened) =>
        railway.Network.SegmentsNear(_post, 10.0).Where(s => s.TrackType == "Main").Select(s => railway.Place(new Leg(s, true), s.Part.NearestShare(_post) * s.Part.Length).At)
            .Cast<(double X, double Y, double Z)?>().FirstOrDefault();
}
