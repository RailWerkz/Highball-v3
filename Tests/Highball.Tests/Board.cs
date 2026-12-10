using System.Diagnostics;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The dispatch board (F3) on the real route: opened by its key as a player does, how its diagram's laid out logged, shot bare; then
/// worked through the interlocking calls (RouteCommand, BlockCommand, ThrowCommand: as the board sends them) with trains on, shot
/// again; the refusals a dispatcher should get asked for and logged.
public sealed class Board : ITest
{
    public string Name => "board";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private const string Engine = "es44ah";

    public IEnumerable<Step> Run(Run run)
    {
        using var files = new BoardFiles();
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        // (No page drawn: none on the board. Then every subdivision's drafted.)
        BoardPages.Save(TileFiles.RouteFolder, []);
        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        var sim = Peek.Field<Simulation>(screen, "_simulation");
        var track = sim.Railway.Network;
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");
        var middle = source.FromRoute((1027500.0, -440800.0));
        (camera.X, camera.Y, camera.Z) = (middle.X, 1500.0, middle.Z);
        fly.Stop();
        yield return Step.Until(() => new[] { 192, 194, 205, 214 }.All(track.Signals.ContainsKey), 120, "the signals to be read in");
        yield return Step.For(2.0);

        // (F3, as a player presses it.)
        var board = Peek.Field<DispatchBoard>(screen, "_board");
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => Peek.Field<TrackNetwork?>(board, "_copy") is not null, 120, "the board to open on F3");
        run.Check(board.Shown && board.Pages.Count == 0, "With no page drawn the board has none");
        yield return Step.For(0.5);
        run.Shot("board-none");
        Input.Press(ImGuiKey.F3);
        yield return Step.For(0.5);
        var copy = Peek.Field<TrackNetwork?>(board, "_copy")!;
        var layout = BoardLayout.Build(copy);
        BoardPages.Save(TileFiles.RouteFolder, layout.Pages(copy, null, new Dictionary<string, SubdivisionInfo>()));
        board = new DispatchBoard();
        Peek.Set(screen, "_board", board);
        var clock = Stopwatch.StartNew();
        Input.Press(ImGuiKey.F3);
        yield return Step.Until(() => board.Shown, 5, "the board to open on F3");
        run.Pass("F3 opens the board");
        yield return Step.Until(() => board.Pages.Count > 0, 120, "the board's diagram to be laid out");
        run.Note($"      Laid out in {clock.Elapsed.TotalSeconds:0.0} s: {layout.Pieces.Count} segments, {layout.Circuits.Count} circuits, {layout.Signals.Count} control point signals, " +
                 $"{layout.Switches.Count} switch points, lanes {layout.LaneLow}..{layout.LaneHigh}, {layout.Length:0} units long");
        foreach (var label in layout.Labels.OrderBy(l => l.X))
            run.Note($"        {label.Kind,-12} {label.Text,-28} at {label.X,6:0.0}, lane {label.Lane:0.0}");
        foreach (var group in layout.Pieces.GroupBy(p => (int)Math.Round(p.Points.Max(q => Math.Abs(q.Y)))).OrderBy(g => g.Key))
        {
            var kinds = group.Select(p => copy.Segments[p.Segment]).GroupBy(x => $"{x.TrackType}/{x.Name}").Select(g => $"{g.Key} x{g.Count()} ({g.Sum(x => x.Part.Length):0} m)");
            run.Note($"      lane {group.Key}: {string.Join(", ", kinds)}  X {group.Min(p => p.Points.Min(q => q.X)):0.0}..{group.Max(p => p.Points.Max(q => q.X)):0.0}");
        }
        run.Check(layout.Pieces.Count > 0 && layout.Signals.Count > 0, "The diagram has track and control point signals");
        yield return Step.For(1.0);
        run.Shot("board-bare");

        // (Trains on, and the board worked.)
        Train? Behind(int id, double back)
        {
            var signal = track.Signals[id];
            var joint = track.Nodes[signal.Joint];
            var onto = track.FacingSegment(signal)!;
            var (node, from, left) = (joint, onto, back);
            while (node.Segments.FirstOrDefault(x => x != from) is { } next)
            {
                var far = TrackNetwork.Other(next, node);
                if (left <= next.Part.Length || far.Segments.Count != 2)
                {
                    var before = sim.Trains.Count;
                    sim.Apply(new PlaceCommand([new CarSpec(Engine, 0, false, 0.0, "", ""), new CarSpec(Engine, 0, false, 0.0, "", "")], next.Id, next.From == far,
                        Math.Clamp(next.Part.Length - Math.Min(left, next.Part.Length - 1.0), 0.0, next.Part.Length)), 0);
                    return sim.Trains.Count > before ? sim.Trains[^1] : null;
                }

                left -= next.Part.Length;
                (node, from) = (far, next);
            }

            return null;
        }

        var south = Behind(192, 150.0);
        if (south is not null)
            south.Symbol = "Q-LACBAR";
        var north = Behind(194, 500.0);
        run.Check(south is not null && north is not null, "Two trains put on: one named Q-LACBAR, one by its engine's road number");
        yield return Step.For(1.0);

        var why = sim.Apply(new RouteCommand(192, 213, -1, SignalControl.Proceed, track.Signals[192].Tile), 0);
        run.Check(why is null && sim.Railway.SetOf(137) == 1, $"S192 routed onto main B (the wye lined by the call): {why ?? sim.Signals.Shown(track.Signals[192]).Aspect?.Name}");
        why = sim.Apply(new RouteCommand(194, 190, -1, SignalControl.Proceed, track.Signals[194].Tile), 0);
        run.Note($"      Route S194 north against it: {why ?? "cleared"}");
        run.Check(why is not null, $"S194 refused against S192's route: {why}");
        why = sim.Apply(new RouteCommand(194, 999999, -1, SignalControl.Proceed), 0);
        run.Check(why is not null, $"A route to nowhere refused: {why}");
        // (A track blocked on main A, then a route into it asked for.)
        var mainA = track.FacingSegment(track.Signals[205])!;
        why = sim.Apply(new BlockCommand(mainA.Id, -1, true, mainA.Tile), 0);
        run.Check(why is null && sim.Signals.Blocked(track.CircuitOf(mainA)), $"Main A's track blocked{(why is null ? "" : $": {why}")}");
        why = sim.Apply(new BlockCommand(-1, 58, true, track.Junctions[58].Tile), 0);
        run.Check(why is null, $"J58 blocked{(why is null ? "" : $": {why}")}");
        why = sim.Apply(new ThrowCommand(58), 0);
        run.Check(why is not null, $"A blocked switch can't be thrown: {why}");
        yield return Step.For(2.0);
        foreach (var (time, text, refused) in Peek.Field<List<(string, string, bool)>>(board, "_log"))
            run.Note($"      log {time} {(refused ? "REFUSED " : "")}{text}");
        run.Shot("board-working");
        run.Pass("Board shot");
    }
}
