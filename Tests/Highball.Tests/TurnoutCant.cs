using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// A canted curve running on from a turnout's diverging leg (the route's junction 42): single player opened at noon in clear weather, the cant
/// logged along the track either side of the points, and the track pictured low from the curve's side toward the points, and from above.
public sealed class TurnoutCant : ITest
{
    public string Name => Junction == 42 ? "turnout-cant" : $"turnout-cant-{Junction}";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    private readonly int Junction;

    public TurnoutCant(int junction = 42) => Junction = junction;

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var s = Settings.Current;
        (s.SkyMonth, s.SkyDay, s.SkyHour) = (6, 15, 12f);
        (s.WeatherMode, s.Temperature, s.SnowCover, s.Precipitation, s.PrecipitationRate, s.WindSpeed) = ("Fixed", 22f, 0f, "None", 0f, 0f);

        Game.Instance.Push(new GameScreen(GameRole.Alone, TileFiles.Route));
        yield return Step.Until(() => Game.Instance.Top is GameScreen, 10, "the game screen");
        var screen = (GameScreen)Game.Instance.Top!;
        var world = Peek.Field<RouteWorld?>(screen, "_world")!;
        var loading = Peek.Field<LoadingScreen>(screen, "_loading");
        yield return Step.Until(() => world.Ready && !loading.Holding, 240, "the route to load");
        Input.Front();
        yield return Step.For(2.0);

        var simulation = Peek.Field<Simulation>(screen, "_simulation");
        var network = simulation.Railway.Network;
        var source = world.Terrain!.Source;
        var camera = Peek.Field<Camera>(screen, "_camera");
        var fly = Peek.Field<FlyCamera>(screen, "_fly");

        // (Its tile's middle first, so the track's read in.)
        var tile = new Tile(500, 216);
        var middle = source.FromRoute(((tile.I + 0.5) * Tiles.Size, -(tile.J - 0.5) * Tiles.Size));
        (camera.X, camera.Y, camera.Z) = (middle.X, 600.0, middle.Z);
        fly.Stop();
        yield return Step.Until(() => network.Junctions.ContainsKey(Junction), 90, $"junction {Junction} to be read in");
        var junction = network.Junctions[Junction];
        var points = network.Nodes[junction.Points[0]];
        run.Note($"NOTE  Junction {Junction} points node {points.Id} at ({points.X:0.0}, {points.Z:0.0}), {points.Segments.Count} segments there");
        // (Over the points, low, the track round there all read in and built before it's measured.)
        var over = source.FromRoute((points.X, points.Z));
        (camera.X, camera.Y, camera.Z) = (over.X, points.Y + 80.0, over.Z);
        fly.Stop();
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 120, "the track there to be built");
        yield return Step.For(3.0);

        // (Every segment within 150 m of the points: its shape, its tightest radius, its cant and roll along it, and how far over a car
        // would lean on it at 5 mph (the curve's pull against the cant, for a centre of gravity 2 m up, as Train's check has it).)
        foreach (var segment in network.Segments.Values.OrderBy(x => x.Id))
        {
            double Far(TrackNode n) => Math.Sqrt((n.X - points.X) * (n.X - points.X) + (n.Z - points.Z) * (n.Z - points.Z));
            if (Math.Min(Far(segment.From), Far(segment.To)) > 150.0)
                continue;
            var (tightest, mostCant, mostLean) = (0.0, 0.0, 0.0);
            for (var k = 0; k <= 20; k++)
            {
                var t = k / 20.0;
                var curve = Math.Abs(segment.Part.CurvatureAt(t));
                var cant = TrackCant.At(segment, t);
                var roll = Math.Asin(Math.Clamp(cant * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0));
                var v = 5.0 * 0.44704;
                var lean = Math.Abs(v * v * curve - 9.81 * Math.Sin(Math.Abs(roll))) * 2.0 / (9.81 * 0.7175);
                (tightest, mostCant, mostLean) = (Math.Max(tightest, curve), Math.Max(mostCant, Math.Abs(cant)), Math.Max(mostLean, lean));
            }

            run.Note($"NOTE  Seg {segment.Id} {(segment.Part.Curve ? "curve" : segment.Part.Spiral ? "spiral" : "straight")} {segment.Part.Length:0.0} m nodes {segment.From.Id}({segment.From.Segments.Count})->{segment.To.Id}({segment.To.Segments.Count}) " +
                     $"leg {segment.Leg} tightest r{(tightest > 0 ? 1.0 / tightest : double.PositiveInfinity):0.0} cant max {mostCant:0.00} set {segment.Cant} lean@5mph {mostLean:0.00}");
        }

        // (The cant along each way out from the points, every 5 m for 150 m: no step anywhere (half an inch in 5 m at most), and where
        // the diverging leg ends, the track beyond it.)
        TrackSegment? beyond = null;
        TrackNode? legEnd = null;
        foreach (var first in points.Segments)
        {
            var leg = network.IsLeg(first);
            var line = new List<string>();
            var steepest = 0.0;
            double? last = null;
            var (segment, node, gone) = (first, points, 0.0);
            while (gone < 150.0)
            {
                var length = segment.Part.Length;
                var forward = segment.From == node;
                for (var d = 0.0; d < length && gone + d < 150.0; d += 5.0)
                {
                    var cant = Math.Abs(TrackCant.At(segment, forward ? d / length : 1.0 - d / length));
                    line.Add($"{gone + d:0}:{cant:0.00}");
                    if (last is { } was)
                        steepest = Math.Max(steepest, Math.Abs(cant - was));
                    last = cant;
                }

                if (leg)
                    run.Note($"NOTE    seg {segment.Id} at {gone:0} m: {(segment.Part.Curve ? $"curve r{segment.Part.Radius:0}" : segment.Part.Spiral ? "spiral" : "straight")} length {length:0.0} leg {segment.Leg} " +
                             $"set {segment.Cant} type {segment.TrackType} limit {segment.SpeedLimit} cant ends {TrackCant.At(segment, 0.0):0.00}/{TrackCant.At(segment, 1.0):0.00} far node kind {TrackNetwork.Other(segment, node).Kind}");
                gone += length;
                var far = TrackNetwork.Other(segment, node);
                if (leg && segment == first && far.Segments.Count == 2)
                {
                    legEnd = far;
                    beyond = far.Segments[0] == segment ? far.Segments[1] : far.Segments[0];
                }

                node = far;
                if (node.Segments.Count != 2)
                    break;
                segment = node.Segments[0] == segment ? node.Segments[1] : node.Segments[0];
            }

            run.Note($"NOTE  Out along segment {first.Id} ({(leg ? "leg" : first.Part.Curve ? "curve" : first.Part.Spiral ? "spiral" : "straight")}), metres:inches  {string.Join(" ", line)}");
            run.Check(steepest <= 0.5, $"Out along segment {first.Id}: no step in the cant (steepest {steepest:0.00} in over 5 m)");
        }

        if (!run.Check(beyond is not null && legEnd is not null, "The track beyond the diverging leg found"))
            yield break;
        run.Note($"NOTE  Leg 824 marked {network.Segments[824].Leg}; beyond: segment {beyond!.Id} curve {beyond.Part.Curve} spiral {beyond.Part.Spiral} cant set {beyond.Cant} " +
                 $"type {beyond.TrackType} limit {beyond.SpeedLimit} radius {beyond.Part.Radius:0} length {beyond.Part.Length:0}; from node {beyond.From.Id} to {beyond.To.Id}; cant at its from {TrackCant.At(beyond, 0.0):0.00}, middle {TrackCant.At(beyond, 0.5):0.00}, to {TrackCant.At(beyond, 1.0):0.00}; leg end node {legEnd!.Id} has {legEnd.Segments.Count} ({string.Join(",", legEnd.Segments.Select(x => $"{x.Id}{(x.Leg ? "L" : "")}"))})");

        // (Looking back along it toward the leg's end, from 35 m on, low; then from above.)
        var fromLeg = beyond!.From == legEnd;
        var back = Math.Min(35.0, beyond.Part.Length) / beyond.Part.Length;
        var (bx, bz) = beyond.Part.At(fromLeg ? back : 1.0 - back);
        var from = source.FromRoute((bx, bz));
        var to = source.FromRoute((legEnd!.X, legEnd.Z));
        var yaw = MathF.Atan2((float)(to.X - from.X), (float)-(to.Z - from.Z));
        foreach (var (name, x, z, up, pitch) in new[]
                 {
                     ("1-toward-leg-low", from.X, from.Z, 2.5, -0.12f),
                     ("2-toward-leg", from.X, from.Z, 6.0, -0.3f),
                     ("3-above", (from.X + to.X) * 0.5, (from.Z + to.Z) * 0.5, 45.0, -1.55f),
                 })
        {
            (camera.X, camera.Y, camera.Z) = (x, legEnd.Y + up, z);
            fly.Look(yaw, pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(3.0);
            yield return Step.Until(() => world.Ready, 120, "the track there to be built");
            yield return Step.For(2.0);
            run.Shot(name);
        }

        run.Pass("Turnout cant pictured");
    }
}
