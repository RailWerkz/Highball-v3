using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The route's signalling as the game has it: single player opened, the camera flown over each tile with signals, and every signal
/// read in logged (its kind, heads, where, the track it governs onto, its routes and the next signal along each, what it shows and
/// why), with the controlled junctions and the circuits' joints, to plan the stage 3 scenarios on the real route.
public sealed class RouteSignals : ITest
{
    public string Name => "route-signals";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private static readonly (int I, int J)[] SignalTiles = [(500, 216), (500, 217), (501, 214), (501, 215), (501, 216), (501, 217), (502, 213), (502, 214), (503, 212), (503, 216)];

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var network = simulation.Railway.Network;
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");

        var logged = new HashSet<int>();
        foreach (var (i, j) in SignalTiles)
        {
            var middle = source.FromRoute(((i + 0.5) * Tiles.Size, -(j - 0.5) * Tiles.Size));
            (camera.X, camera.Y, camera.Z) = (middle.X, 500.0, middle.Z);
            fly.Stop();
            yield return Step.For(4.0);
            yield return Step.Until(() => world.Ready, 120, $"tile {i},{j} to be read in");
            yield return Step.For(1.0);
            run.Note($"NOTE  --- tile {i},{j}: {network.Signals.Count} signals read in, {network.Junctions.Count} junctions");
            foreach (var signal in network.Signals.Values.OrderBy(x => x.Id))
            {
                if (!logged.Add(signal.Id) || !network.Nodes.TryGetValue(signal.Joint, out var joint))
                    continue;
                var onto = network.FacingSegment(signal);
                var shown = simulation.Signals.Shown(signal);
                var routes = network.RoutesOf(signal).Select(r =>
                    $"[{string.Join(",", r.Switches.Select(w => $"J{w.Junction.Id}={w.Set}"))} -> {(r.Next is { } n ? $"#{n.Id}{(n.Kind == SignalKind.Controlled ? "C" : "A")}" : r.IntoDark ? "dark" : "end")} {r.Length:0}m]");
                run.Note($"NOTE  S{signal.Id} {signal.Kind} at ({joint.X:0},{joint.Z:0}) facing {signal.Facing:0} heads {string.Join(" ", signal.Heads)} onto seg {onto?.Id} {onto?.TrackType} '{onto?.Name}' " +
                         $"routes {string.Join(" ", routes)} shows {shown.Aspect?.Name ?? "-"} ({shown.Why})");
            }
        }

        foreach (var junction in network.Junctions.Values.Where(x => x.Controlled).OrderBy(x => x.Id))
            run.Note($"NOTE  J{junction.Id} {junction.Kind} No.{junction.Number} points {string.Join(",", junction.Points)} at " +
                     $"{string.Join(" ", junction.Points.Where(network.Nodes.ContainsKey).Select(p => $"({network.Nodes[p].X:0},{network.Nodes[p].Z:0})"))} set {simulation.Railway.SetOf(junction)}");
        run.Pass("Route signalling logged");
    }
}
