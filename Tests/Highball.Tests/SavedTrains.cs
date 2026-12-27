using System.Reflection;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// A train saved where it's put on the track from the Consist Creator (Save as train ticked), found on the scenario page's Trains tab
/// with its picture and location, launched and back where it stood with the camera beside it; one put over another refused, and one whose
/// track's gone made up in the Consist Creator instead; then deleted there. Under the test's own name.
public sealed class SavedTrains : ITest
{
    public string Name => "saved-trains";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);
    private const string Saved = "Saved train test";

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, "es44ah", "gondola_greenville_52"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, sim, route) = (scene.Screen, scene.Simulation, TileFiles.Route);
        if (!run.Check(TrainFiles.All(route).All(t => t.Name != Saved), "No train of the test's name there"))
            yield break;

        // (The track looked at from beside it, in the middle of the screen; well on from the train there.)
        CarSpec Car(string id) => new(id, 0, false, 0.0, "", "");
        var consist = Peek.Field<ConsistWindow>(screen, "_consist");
        var (front, way) = sim.Railway.Place(scene.Train.Path.FrontLeg, scene.Train.Path.Front);
        var target = (X: front.X + way.X * 120.0, Z: front.Z + way.Z * 120.0);
        var (cx, cz) = (target.X - way.Z * 30.0 + way.X * 25.0, target.Z + way.X * 30.0 + way.Z * 25.0);
        var (dx, dz) = (target.X - cx, target.Z - cz);
        const double Up = 25.0;
        typeof(GameScreen).GetMethod("Travel", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(screen, [Peek.Field<RouteWorld>(screen, "_world").Terrain!.Source,
            new ExtraBoardPlace("", cx, front.Y + Up, -cz, (float)(Math.Atan2(dx, -dz) * 180.0 / Math.PI), (float)(-Math.Atan2(Up, Math.Sqrt(dx * dx + dz * dz)) * 180.0 / Math.PI))]);
        consist.Open(new SavedConsist(Saved, DateTime.Now, "QTST", [Car("es44ah"), Car("b40-8"), Car("gondola_greenville_52"), Car("autorack_89_trilevel")]));
        yield return Step.For(2.0);
        run.Shot("01-consist-creator");
        var panel = PlayWindows.Window("##consist creator");
        if (panel.IsNull())
            run.Note("NOTE  No ##consist creator window");
        PlayWindows.Use(panel, "##astrain");
        yield return Step.For(1.5);
        run.Check(consist.SaveAs == Saved, $"Ticked, it takes the consist's name ({consist.SaveAs})");
        run.Shot("02-ticked");
        PlayWindows.Use(panel, "##placehot");
        yield return Step.For(1.0);
        run.Check(consist.Placing && consist.Hot, "Placing it");
        Input.PointAtMiddle();
        yield return Step.For(0.5);
        run.Shot("03-placing");
        Input.Click();
        yield return Step.Until(() => TrainFiles.All(route).Any(t => t.Name == Saved), 40, "the train to be saved");
        var train = sim.Trains.FirstOrDefault(t => t.Symbol == "QTST");
        if (!run.Check(train is not null, "It's on the track"))
            yield break;
        yield return Step.For(1.0);
        run.Shot("04-saved");
        run.Check(consist.SaveAs is null && !consist.Shown, "The Consist Creator's put away, unticked");
        var file = TrainFiles.All(route).First(t => t.Name == Saved);
        run.Note($"NOTE  {file.Subdivision} / {file.Milepost} / {file.Facing}, {(file.Hot ? "hot" : "cold")}, {file.At.Legs.Length} legs, {file.Consist.Cars.Count} cars");
        run.Check(File.Exists(TrainFiles.PictureOf(route, Saved)), "Saved with its picture");
        run.Check(file is { Hot: true, Consist: { Symbol: "QTST", Cars.Count: 4 } }, "Hot, its symbol and cars with it");
        var (stood, _) = sim.Railway.Place(train!.Path.FrontLeg, train.Path.Front);
        run.Check(Math.Abs(file.At.X - stood.X) + Math.Abs(file.At.Z - stood.Z) < 5.0, "Where it stands");

        // (Over the network, as it's sent.)
        var sent = new PlaceCommand(file.Consist.Cars, file.At.Legs[^1].Segment, file.At.Legs[^1].Forward, file.Along, "QTST", true, file.At);
        var writer = new MessageWriter();
        Protocol.Write(writer, sent);
        var reader = new MessageReader(writer.Bytes);
        var got = Protocol.ReadCommand(ref reader) as PlaceCommand;
        run.Check(got?.At is { } far && far.Legs.SequenceEqual(file.At.Legs) && far with { Legs = file.At.Legs } == file.At && got.Along == sent.Along && got.Hot, "Sent to a host whole");

        run.Check(sim.Apply(sent, 7) is "Another train is standing there", "Refused over another train");
        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is MainMenuScreen, 30, "the main menu");
        yield return Step.For(1.5);

        foreach (var s in MenuScreens.Choose(0)) yield return s;
        var scenario = (ScenarioScreen)Game.Instance.Top!;
        foreach (var s in MenuScreens.Tab(1)) yield return s;
        yield return Step.For(2.0);
        run.Check(Peek.Field<int>(scenario, "_tab") == 1 && Peek.Field<List<SavedTrain>>(scenario, "_trains") is [{ Name: Saved }, ..], "It's first of the trains on the scenario page");
        run.Shot("05-trains");
        foreach (var s in MenuScreens.Tab(2)) yield return s;
        foreach (var s in MenuScreens.Set(200f, 90f + 34f + 21f)) yield return s;
        yield return Step.For(1.0);
        run.Shot("06-consists");
        foreach (var s in MenuScreens.Tab(1)) yield return s;
        foreach (var s in MenuScreens.Use("##primary")) yield return s;
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open");
        var again = (GameScreen)Game.Instance.Top!;
        var loading = Peek.Field<LoadingScreen>(again, "_loading");
        yield return Step.Until(() => !loading.Holding, 240, "the route to load");
        yield return Step.For(3.0);
        run.Shot("07-launched");
        var sim2 = Peek.Field<Simulation>(again, "_simulation");
        var back = sim2.Trains.FirstOrDefault(t => t.Symbol == "QTST");
        if (run.Check(back is { Cars.Count: 4 }, "The train's on the track, whole"))
        {
            var (now, _) = sim2.Railway.Place(back!.Path.FrontLeg, back.Path.Front);
            run.Check(Math.Abs(now.X - stood.X) + Math.Abs(now.Z - stood.Z) < 1.0, $"where it was saved ({Math.Abs(now.X - stood.X) + Math.Abs(now.Z - stood.Z):0.00} m off)");
            run.Check(back.Path.Legs.Select(l => (l.Segment.Id, l.Forward)).SequenceEqual(file.At.Legs.Select(l => (l.Segment, l.Forward))), "over the same track");
            run.Check(back.Owner == Peek.Field<GameLink>(again, "_link").Player, "and the player's");
            var camera = Peek.Field<Camera>(again, "_camera");
            var (east, south) = Peek.Field<RouteWorld>(again, "_world").Terrain!.Source.ToRoute(camera.X, camera.Z);
            run.Check(Math.Sqrt(Math.Pow(east - now.X, 2) + Math.Pow(south - now.Z, 2)) < 40.0, "The camera's beside it");
            run.Check(!Peek.Field<ConsistWindow>(again, "_consist").Shown, "The Consist Creator isn't opened");
            // (Its track made again since: its pieces other ones, in the same place.)
            sim2.Remove(back);
            run.Check(sim2.Apply(sent with { At = file.At with { Legs = [.. file.At.Legs.Select(l => l with { Segment = -5 })] } }, 0) is null
                && sim2.Railway.Place(sim2.Trains[^1].Path.FrontLeg, sim2.Trains[^1].Path.Front) is var (moved, _) && Math.Abs(moved.X - stood.X) + Math.Abs(moved.Z - stood.Z) < 1.0,
                "Its track made again, it's put on what's there");
        }

        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is ScenarioScreen, 30, "the scenario page");

        // (One whose track isn't there any more.)
        var gone = file with { At = file.At with { X = file.At.X + 400.0, Z = file.At.Z + 400.0, Legs = [.. file.At.Legs.Select(l => l with { Segment = -5 })] } };
        Game.Instance.Push(new GameScreen(GameRole.Alone, route, standing: gone));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open again");
        var third = (GameScreen)Game.Instance.Top!;
        var last = Peek.Field<LoadingScreen>(third, "_loading");
        yield return Step.Until(() => !last.Holding, 240, "the route to load");
        yield return Step.For(1.5);
        run.Shot("08-track-gone");
        run.Check(Peek.Field<Simulation>(third, "_simulation").Trains.Count == 0 && Peek.Field<ConsistWindow>(third, "_consist") is { Shown: true, Cars.Count: 4 }, "Its track gone, it's made up in the Consist Creator");
        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is ScenarioScreen, 30, "the scenario page again");
        yield return Step.For(1.0);
        if (run.Check(Peek.Field<List<SavedTrain>>(scenario, "_trains")[Peek.Field<int>(scenario, "_train")].Name == Saved, "Back at the page, it's still picked"))
        {
            foreach (var s in MenuScreens.Use("##delete")) yield return s;
            yield return Step.For(1.0);
            run.Check(TrainFiles.All(route).All(t => t.Name != Saved) && !File.Exists(TrainFiles.PictureOf(route, Saved)), "Delete train takes it and its picture away");
        }

        run.Pass("Done");
    }
}
