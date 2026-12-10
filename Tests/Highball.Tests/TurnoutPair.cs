using Highball.App;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// Two turnouts facing each other close enough that their own track overlaps on the straight between them (the route's junctions 25 and
/// 26: a siding each side of the main, staggered): single player opened at noon in clear weather, the fly camera put over the middle
/// between their points, pictured straight down, then low along the main from each end, then close over the middle.
public sealed class TurnoutPair : ITest
{
    public string Name => "turnout-pair";
    public TimeSpan Longest => TimeSpan.FromMinutes(6);

    private int First = 25, Second = 26;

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

        // (Their points: read in once the camera's near them.)
        (double X, double Y, double Z)? PointsOf(int id) => network.Junctions.TryGetValue(id, out var j) && network.Nodes.TryGetValue(j.Points[0], out var n)
            ? (n.X, n.Y, n.Z) : null;
        var guess = source.FromRoute((1025375.0, -443637.0));
        (camera.X, camera.Y, camera.Z) = (guess.X, 400.0, guess.Z);
        fly.Stop();
        // (The two turnouts nearest the spot, by where they are: their ids change as they're laid again.)
        (int, int)? Nearest()
        {
            var near = network.Junctions.Values.Where(j => j.Kind == JunctionKind.Turnout && PointsOf(j.Id) is { } p &&
                    Math.Abs(p.X - 1025375.0) + Math.Abs(p.Z - -443637.0) < 400.0)
                .OrderBy(j => Math.Abs(PointsOf(j.Id)!.Value.X - 1025375.0) + Math.Abs(PointsOf(j.Id)!.Value.Z - -443637.0)).Take(2).ToList();
            return near.Count == 2 ? (Math.Min(near[0].Id, near[1].Id), Math.Max(near[0].Id, near[1].Id)) : null;
        }
        yield return Step.Until(() => Nearest() is not null, 60, "the turnouts to be read in");
        if (Nearest() is var (first, second))
            (First, Second) = (first, second);
        run.Note($"NOTE  Turnouts {First} and {Second}");
        if (!run.Check(PointsOf(First) is not null && PointsOf(Second) is not null, $"Turnouts {First} and {Second} read in"))
            yield break;

        var (a, b) = (PointsOf(First)!.Value, PointsOf(Second)!.Value);
        var (wa, wb) = (source.FromRoute((a.X, a.Z)), source.FromRoute((b.X, b.Z)));
        var length = Math.Sqrt((wb.X - wa.X) * (wb.X - wa.X) + (wb.Z - wa.Z) * (wb.Z - wa.Z));
        var (dx, dz) = ((wb.X - wa.X) / length, (wb.Z - wa.Z) / length);
        var (mx, my, mz) = ((wa.X + wb.X) * 0.5, (a.Y + b.Y) * 0.5, (wa.Z + wb.Z) * 0.5);
        run.Note($"NOTE  Points {length:0.0} m apart");
        // (The signals round them: where each stands from the middle (along, from the first's points toward the second's, and across, + to
        // the right), which way it faces, its heads, its bridge, the track it governs onto, and its routes.)
        foreach (var signal in network.Signals.Values.OrderBy(x => x.Id))
        {
            if (!network.Nodes.TryGetValue(signal.Joint, out var joint))
                continue;
            var (ox, oz) = (joint.X - (a.X + b.X) * 0.5, joint.Z - (a.Z + b.Z) * 0.5);
            var (rx, rz) = (b.X - a.X, b.Z - a.Z);
            var rl = Math.Sqrt(rx * rx + rz * rz);
            var (along, across) = ((ox * rx + oz * rz) / rl, (ox * rz - oz * rx) / rl);
            if (Math.Abs(along) > 400.0 || Math.Abs(across) > 60.0)
                continue;
            var onto = network.FacingSegment(signal);
            var routes = network.RoutesOf(signal).Select(r =>
                $"[{string.Join(",", r.Switches.Select(w => $"J{w.Junction.Id}={w.Set}"))} -> {(r.Next is { } n ? $"#{n.Id}" : "end")} {r.Length:0}m]");
            run.Note($"NOTE  Signal {signal.Id} {signal.Kind} along {along:0.0} across {across:0.0} facing {signal.Facing:0} side {signal.Side} " +
                     $"heads {string.Join(" ", signal.Heads)} bridge {signal.Bridge} onto seg {onto?.Id} {onto?.TrackType} joint {signal.Joint} routes {string.Join(" ", routes)}");
        }
        (double Along, double Across) Place(TrackNode n)
        {
            var (ox, oz) = (n.X - (a.X + b.X) * 0.5, n.Z - (a.Z + b.Z) * 0.5);
            var (rx, rz) = (b.X - a.X, b.Z - a.Z);
            var rl = Math.Sqrt(rx * rx + rz * rz);
            return ((ox * rx + oz * rz) / rl, (ox * rz - oz * rx) / rl);
        }
        foreach (var segment in network.Segments.Values.OrderBy(x => x.Id))
        {
            var (f, t) = (Place(segment.From), Place(segment.To));
            if (Math.Min(Math.Abs(f.Along), Math.Abs(t.Along)) > 400.0 || Math.Min(Math.Abs(f.Across), Math.Abs(t.Across)) > 60.0)
                continue;
            run.Note($"NOTE  Segment {segment.Id} {segment.TrackType} node {segment.From.Id}{(segment.From.CircuitJoint ? "*" : "")} ({f.Along:0},{f.Across:0.0}) " +
                     $"-> node {segment.To.Id}{(segment.To.CircuitJoint ? "*" : "")} ({t.Along:0},{t.Across:0.0})");
        }
        foreach (var id in new[] { First, Second })
        {
            var j = network.Junctions[id];
            run.Note($"NOTE  Junction {id} points {string.Join(",", j.Points)} legs {string.Join(",", j.Legs)}");
        }
        var yaw = MathF.Atan2((float)dx, (float)-dz);

        (camera.X, camera.Y, camera.Z) = (mx, my + 60.0, mz);
        fly.Look(yaw, -1.55f, 1f, fly.Speed);
        fly.Stop();
        yield return Step.For(3.0);
        yield return Step.Until(() => world.Ready, 120, "the track there to be built");
        yield return Step.For(3.0);

        foreach (var (name, back, side, up, pitch, turn) in new[]
                 {
                     ("1-above", 0.0, 0.0, 70.0, -1.55f, 0f),
                     ("2-middle-close", 0.0, 0.0, 14.0, -1.55f, 0f),
                     ("3-along-from-first", length * 0.5 + 15.0, 0.0, 3.0, -0.12f, 0f),
                     ("4-along-from-second", -(length * 0.5 + 15.0), 0.0, 3.0, -0.12f, MathF.PI),
                     ("5-middle-oblique", 12.0, 8.0, 6.0, -0.45f, 0f),
                     ("6-edge-left-far", -length * 0.25, -14.0, 7.0, -0.5f, -MathF.PI * 0.5f),
                     ("7-edge-right-far", -length * 0.25, 14.0, 7.0, -0.5f, MathF.PI * 0.5f),
                     ("8-edge-left-near", length * 0.25, -14.0, 7.0, -0.5f, -MathF.PI * 0.5f),
                     ("9-edge-right-near", length * 0.25, 14.0, 7.0, -0.5f, MathF.PI * 0.5f),
                 })
        {
            (camera.X, camera.Y, camera.Z) = (mx - dx * back + dz * side, my + up, mz - dz * back - dx * side);
            fly.Look(yaw + turn, pitch, 1f, fly.Speed);
            fly.Stop();
            yield return Step.For(3.0);
            run.Shot(name);
        }

        run.Pass("Turnout pair pictured");
    }
}
