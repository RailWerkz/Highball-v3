using System.Reflection;
using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// What the dispatch board lights with a train in a control point, on the real route's track (read only, the game not started): CP 30's
/// other track not red for it, the block ahead of it still green though its signal's back at stop, till it's in it; and CP 40's slant
/// on a flat bit of its own.
public static class BoardLights
{
    public const string Name = "board-lights";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var layout = BoardLayout.Build(network);
        var page = layout.Pages(network).First(p => p.Items.Exists(i => i.Junction == 30) && p.Items.Exists(i => i.Junction == 126));
        var flat = page.Items.FindAll(i => i.Junction == 126 && i.Route == 1 && i.Y0 == i.Y1);
        run.Check(flat.Count == 1 && Math.Abs(flat[0].X1 - flat[0].X0 - 0.75f) < 0.01f, $"CP 40's slant starts on a flat bit ({string.Join(", ", flat.Select(i => $"{i.X0}..{i.X1}"))})");
        foreach (var p in layout.Pages(network))
            run.Note($"      {p.Name}: flat bits {string.Join(", ", p.Items.Where(i => i.Junction >= 0 && i.Y0 == i.Y1 && p.Items.Exists(o => o.Junction == i.Junction && o.Route == i.Route && o.Y0 != o.Y1 && o.Segments.SequenceEqual(i.Segments))).Select(i => $"J{i.Junction}/{i.Route}"))}");

        var sim = new Simulation(network);
        var board = new DispatchBoard();
        Peek.Set(board, "_copy", network);
        void Call(string name, params object[] args) => typeof(DispatchBoard).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(board, args);
        void Look(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.05)
                sim.Signals.Step(0.05, sim.Trains);
            Call("Light", network, sim);
            Call("FindApart", page, sim);
            Call("FindAhead", page, sim);
        }

        string Of(int segment, int junction = -1, int route = 0)
        {
            var item = page.Items.Find(i => i.Segments.Contains(segment) && i.Junction == junction && (junction < 0 || i.Route == route))!;
            var colour = typeof(DispatchBoard).GetMethod("Colour", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(board, [item, sim])!;
            return new[] { "Clear", "Occupied", "Routed", "Unlined" }.First(n => typeof(BoardCanvas).GetField(n)!.GetValue(null)!.Equals(colour));
        }

        Look(0.5);
        var why = sim.Apply(new RouteCommand(105, 157, -1, SignalControl.Proceed, network.Signals[105].Tile), 0);
        run.Check(why is null, $"Signal 105 cleared west to 157: {why ?? "yes"}");
        // (The switch it threw done flashing.)
        Look(20.0);
        run.Check((Of(752, 30, 1), Of(1141)) == ("Routed", "Routed"), $"Cleared: CP 30 and the block west of it green ({Of(752, 30, 1)}, {Of(1141)})");
        Train Put(int segment, bool forward, double along)
        {
            sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", "")], segment, forward, along), 0);
            return sim.Trains[^1];
        }

        var s = network.Segments[709];
        var train = Put(709, network.Nodes[443] == s.To, s.Part.Length * 0.9);
        Look(0.5);
        run.Note($"      Train on {string.Join(" ", train.Path.Legs.Select(l => l.Segment.Id))}");
        run.Check(sim.Signals.ControlOf(105) == SignalControl.Stop, "The train's in CP 30: its signal's back at stop");
        run.Check((Of(752, 30, 1), Of(751)) == ("Occupied", "Occupied"), $"Its way through is red ({Of(752, 30, 1)}, {Of(751)})");
        run.Check((Of(747, 31), Of(754)) == ("Clear", "Clear"), $"The other track isn't ({Of(747, 31)}, {Of(754)})");
        run.Check(Of(1141) == "Routed", $"The block ahead's still green ({Of(1141)})");
        sim.Trains.Remove(train);
        s = network.Segments[1141];
        train = Put(1141, network.Nodes[688] == s.To, s.Part.Length * 0.5);
        Look(0.5);
        run.Check((Of(1141), Of(751)) == ("Occupied", "Clear"), $"In it, it's red, and CP 30 clear behind ({Of(1141)}, {Of(751)})");
        run.Check(Of(1142) != "Routed", $"Past the next signal, at stop, isn't green ({Of(1142)})");
        sim.Trains.Remove(train);
        Look(0.5);
        run.Check(Of(1141) == "Clear", $"It's gone: clear ({Of(1141)})");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
