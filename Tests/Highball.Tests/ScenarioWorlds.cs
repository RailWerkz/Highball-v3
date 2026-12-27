using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// A world saved in a game with a train on the track, gone back to from the scenario page's World tab: its picture and what's in it
/// shown there, launched for others to join, and the train where it was; then deleted there. And the autosaves: five kept, the newest
/// first. Under the test's own names; the player's own saves aren't touched.
public sealed class ScenarioWorlds : ITest
{
    public string Name => "scenario-worlds";
    public TimeSpan Longest => TimeSpan.FromMinutes(12);
    private const string Save = "Scenario test";

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new DrivenTrain();
        foreach (var step in scene.Enter(run, "es44ah", "b40-8", "gondola_greenville_52", "autorack_89_trilevel"))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, sim, route) = (scene.Screen, scene.Simulation, TileFiles.Route);
        if (!run.Check(WorldSaves.All(route).All(s => s.Name != Save), "No save of the test's name there"))
            yield break;

        // (The autosaves, on a route of the test's own.)
        const string Own = "HighballTestAutosaves";
        var folder = Path.Combine(ContentPath.UserData, "Saves", Own);
        if (!run.Check(!Directory.Exists(folder), "No autosaves of the test's there"))
            yield break;
        var taken = WorldSaves.Take(sim, Own);
        for (var i = 1; i <= 7; i++)
            WorldSaves.WriteAutosave(Own, taken with { Office = i }, i == 6 ? null : [(byte)i]);
        var offices = Enumerable.Range(1, 5).Select(n => WorldSaves.Read(Own, n == 1 ? "Autosave" : $"Autosave {n}").Save?.Office ?? -1).ToArray();
        run.Check(offices.SequenceEqual([7, 6, 5, 4, 3]) && WorldSaves.All(Own).Count == 5, $"Five autosaves kept, the newest first ({string.Join(' ', offices)})");
        run.Check(File.ReadAllBytes(WorldSaves.PictureOf(Own, "Autosave")) is [7] && !File.Exists(WorldSaves.PictureOf(Own, "Autosave 2"))
            && File.ReadAllBytes(WorldSaves.PictureOf(Own, "Autosave 3")) is [5], "Each with its own picture");
        File.Delete(Path.Combine(folder, "Autosave 3.json"));
        WorldSaves.WriteAutosave(Own, taken with { Office = 8 }, null);
        run.Check(WorldSaves.Read(Own, "Autosave 4").Save?.Office == 4 && WorldSaves.Read(Own, "Autosave 3").Save?.Office == 6, "One deleted, only those newer than it move");
        Directory.Delete(folder, true);

        // (Looked at from beside the train, so there's something in the picture.)
        yield return Step.For(1.0);
        var camera = Peek.Field<Camera>(screen, "_camera");
        var saves = Peek.Field<SavesWindow>(screen, "_saves");
        saves.Shown = true;
        yield return Step.For(1.0);
        var page = PlayWindows.Window("##saves");
        run.Check(!page.IsNull(), "Save & Load opened");
        var here = (camera.X, camera.Y, camera.Z);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        saves.GetType().GetMethod("Write", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(saves, [sim, route, Save,
            typeof(GameScreen).GetMethod("Here", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(screen, [Peek.Field<RouteWorld>(screen, "_world").Terrain!.Source, ""])]);
        run.Note($"NOTE  Taking the world down held the frame {watch.Elapsed.TotalMilliseconds:0.0} ms");
        yield return Step.Until(() => WorldSaves.All(route).Any(s => s.Name == Save), 15, "the world to be saved");
        run.Check(File.Exists(WorldSaves.PictureOf(route, Save)), "Saved with its picture");
        run.Shot("01-saved");
        if (File.Exists(WorldSaves.PictureOf(route, Save)))
            File.Copy(WorldSaves.PictureOf(route, Save), Path.Combine(run.Folder, "01a-picture.png"), true);
        var rear = scene.Train.Path.Rear;
        var symbol = scene.Train.Symbol;
        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is MainMenuScreen, 30, "the main menu");
        yield return Step.For(1.5);

        foreach (var s in MenuScreens.Choose(0)) yield return s;
        if (!run.Check(Game.Instance.Top is ScenarioScreen, "Play opens the scenario page"))
            yield break;
        var scenario = (ScenarioScreen)Game.Instance.Top!;
        foreach (var s in MenuScreens.Tab(3)) yield return s;
        yield return Step.For(2.0);
        run.Check(Peek.Field<int>(scenario, "_world") == 0 && Peek.Field<List<WorldSaveFile>>(scenario, "_worlds")[0].Name == Save, "The newest world's picked");
        run.Shot("02-world");
        foreach (var s in MenuScreens.Use("##open")) yield return s;
        foreach (var s in MenuScreens.Use("##primary")) yield return s;
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open");
        var again = (GameScreen)Game.Instance.Top!;
        run.Check(Peek.Field<GameRole>(again, "<role>P") == GameRole.Host, "Launch hosts it");
        var loading = Peek.Field<LoadingScreen>(again, "_loading");
        yield return Step.For(1.5);
        run.Shot("03-loading");
        yield return Step.Until(() => !loading.Holding, 240, "the world to load");
        var back = Peek.Field<Simulation>(again, "_simulation").Trains.FirstOrDefault(t => t.Symbol == symbol);
        run.Check(back is not null && back.Cars.Count == 4, "The train's there, whole");
        run.Check(back is not null && Math.Abs(back.Path.Rear - rear) < 5.0, $"and where it was ({back?.Path.Rear:0.0} m along, saved at {rear:0.0})");
        var seen = Peek.Field<Camera>(again, "_camera");
        run.Check(Math.Abs(seen.X - here.X) + Math.Abs(seen.Z - here.Z) < 5.0, "The camera's where it was");
        yield return Step.For(2.0);
        run.Shot("04-loaded");
        Game.Instance.Pop();
        yield return Step.Until(() => Game.Instance.Top is ScenarioScreen, 30, "the scenario page");
        yield return Step.For(1.0);
        run.Check(Peek.Field<List<WorldSaveFile>>(scenario, "_worlds") is [{ Name: Save }, ..], "Back at the page, the world still first");
        foreach (var s in MenuScreens.Use("##delete")) yield return s;
        yield return Step.For(1.0);
        run.Check(WorldSaves.All(route).All(s => s.Name != Save) && !File.Exists(WorldSaves.PictureOf(route, Save)), "Delete world takes it and its picture away");
        run.Shot("05-deleted");

        // (A saved consist of the player's launched the same way, if there's one: alone, whole.)
        if (ConsistFiles.All().Count > 0)
        {
            foreach (var s in MenuScreens.Tab(2)) yield return s;
            foreach (var s in MenuScreens.Set(200f, 90f + 34f + 21f)) yield return s;
            foreach (var s in MenuScreens.Use("##alone")) yield return s;
            foreach (var s in MenuScreens.Use("##primary")) yield return s;
            yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game to open with a train");
            var third = (GameScreen)Game.Instance.Top!;
            run.Check(Peek.Field<GameRole>(third, "<role>P") == GameRole.Alone, "Not hosted when others aren't allowed");
            var last = Peek.Field<LoadingScreen>(third, "_loading");
            yield return Step.Until(() => !last.Holding, 240, "the route to load");
            yield return Step.For(3.0);
            run.Shot("06-consist-launched");
            run.Check(Peek.Field<ConsistWindow>(third, "_consist").Shown, "The saved consist's made up, ready to be put on the track");
        }

        run.Pass("Done");
    }
}
