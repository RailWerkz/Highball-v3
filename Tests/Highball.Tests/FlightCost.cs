using System.Diagnostics;
using System.Reflection;
using Highball.World;

namespace Highball.Tests;

/// What a tile of track coming into view costs the main thread: a copy of the route's track (its folder given; never the route itself)
/// streamed a tile at a time across its busiest places, each tile's junctions gathered and its bridges worked out as the editor does it,
/// each timed, and what they're spent in sampled. The ground's not in (gaps as they were saved). No window.
public static class FlightCost
{
    public const string Name = "flight-cost";

    public static int Check(string folder, string part = "")
    {
        var run = new Run(Name + part);
        using var sampler = new StackSampler();
        var any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var gather = typeof(RouteWorld).GetMethod("GatherJunctions", any)!;
        Func<double, double, double> none = (_, _) => double.NaN;
        HashSet<Tile> Round(Tile t, int reach) => [.. from j in Enumerable.Range(-reach, 2 * reach + 1) from i in Enumerable.Range(-reach, 2 * reach + 1) select new Tile(t.I + i, t.J + j)];

        List<(Tile Tile, int Segments, int Tunnels)> busiest;
        using (var whole = new RouteWorld(folder, false))
        {
            whole.Track.ReadAll();
            busiest = [.. whole.Track.TileSegments.Select(t => (t.Key, t.Value.Count, whole.Track.TileObjects.TryGetValue(t.Key, out var o) ? o.Values.Count(x => x.Kind == ObjectKind.Tunnel) : 0)).OrderByDescending(t => t.Item2)];
            run.Note($"      {busiest.Count} tiles of track, {busiest.Sum(b => b.Segments)} segments, {busiest.Sum(b => b.Tunnels)} tunnels set; segments a tile: median {busiest[busiest.Count / 2].Segments}, most {busiest[0].Segments}");
        }

        string? doing = null;
        var stop = false;
        var stacks = new Dictionary<string, int>();
        var shares = new Dictionary<string, int>();
        var taken = 0;
        var watcher = new Thread(() =>
        {
            while (!stop)
            {
                Thread.Sleep(2);
                if (doing is null)
                    continue;
                var look = sampler.Look();
                taken++;
                foreach (var m in look.Split(" < ").Distinct())
                    shares[m] = shares.GetValueOrDefault(m) + 1;
            }
        }) { IsBackground = true };
        watcher.Start();

        var clockAll = Stopwatch.StartNew();
        foreach (var place in part != "" ? [] : busiest.Take(1).Concat(busiest.Where(b => b.Tunnels > 0).Take(1)).Concat(busiest.Skip(busiest.Count / 2).Take(1)))
        {
            using var world = new RouteWorld(folder, false);
            var track = world.Track;
            var timings = new Dictionary<string, List<double>>();
            double Time(string what, Action act)
            {
                doing = what;
                var clock = Stopwatch.StartNew();
                act();
                doing = null;
                (timings.TryGetValue(what, out var list) ? list : timings[what] = []).Add(clock.Elapsed.TotalMilliseconds);
                return clock.Elapsed.TotalMilliseconds;
            }

            // (Flown west to east over it, two tiles' reach.)
            for (var step = -3; step <= 3 && clockAll.Elapsed.TotalSeconds < 40; step++)
            {
                var at = new Tile(place.Tile.I + step, place.Tile.J);
                do
                {
                    track.Stream(at, 3, () => []);
                    Thread.Sleep(1);
                } while (track.Reading > 0);
                track.Stream(at, 3, () => []);
                var ahead = new Tile(at.I + 1, at.J);
                if (!track.TileSegments.TryGetValue(ahead, out var filed) || filed.Count == 0)
                    continue;
                Time("junctions gathered, one tile", () => gather.Invoke(world, [Round(ahead, 2)]));
                Time("the same again, nothing changed", () => gather.Invoke(world, [Round(ahead, 2)]));
                Time("tunnels near it, once", () => track.TunnelsNear(ahead));
                Time("bridges round it", () => track.BridgesRound(ahead, none));
                Time("bridges round it again", () => track.BridgesRound(ahead, none));
                // (As when any tile's read or let go anywhere: FreshBridges finds the network's version other than it was.)
                Peek.Set(track, "_bridgesOf", (int.MinValue, 0, 0, 0, 0, 0, 0));
                Time("bridges round it, other track read since", () => track.BridgesRound(ahead, none));
                var near = Round(ahead, 1).Where(track.TileSegments.ContainsKey).SelectMany(t => track.TileSegments[t]).ToList();
                Time("tunnels of each segment a tile round", () => near.ForEach(s => track.TunnelsOf(s)));
                Time("tunnels of the tiles they're in, each tile once", () => near.Select(s => s.Tile).Distinct().ToList().ForEach(t => track.TunnelsNear(t)));
                Time("cant of each segment a tile round", () => near.ForEach(s => TrackCant.Along(s)));
                (timings.TryGetValue("(count) segments a tile round", out var n) ? n : timings["(count) segments a tile round"] = []).Add(near.Count);
                Time("road decks in it", () => world.RoadBridges.RoadDecksIn(ahead, none));
            }

            run.Note($"      tile {place.Tile.I},{place.Tile.J}: {place.Segments} segments, {place.Tunnels} tunnels");
            foreach (var (what, list) in timings)
                run.Note($"        {what}: worst {list.Max():0.0} ms, median {list.Order().ElementAt(list.Count / 2):0.0} ms ({list.Count})");
        }

        // (Flown across the busiest places a tile at a time, as the game does it (each tile of track first seen: its junctions and bridges),
        // and as the editor does (those, and the trackbed of it and the eight round it checked again, one after another).)
        foreach (var place in part == "" ? [] : new[] { part.StartsWith("yard") ? busiest[0].Tile : busiest.First(b => b.Tunnels > 0).Tile })
            foreach (var editor in new[] { part.EndsWith("editor") })
            {
                using var world = new RouteWorld(folder, false);
                var track = world.Track;
                var (seen, checks) = (new HashSet<Tile>(), 0);
                var (each, checkedOnce) = (new List<double>(), new HashSet<Tile>());
                doing = "flown";
                for (var step = -2; step <= 2; step++)
                {
                    var at = new Tile(place.I + step, place.J);
                    do
                    {
                        track.Stream(at, 3, () => []);
                        Thread.Sleep(1);
                    } while (track.Reading > 0);
                    track.Stream(at, 3, () => []);
                    var due = new HashSet<Tile>();
                    void Timed(Action act)
                    {
                        var clock = Stopwatch.StartNew();
                        act();
                        each.Add(clock.Elapsed.TotalMilliseconds);
                    }

                    foreach (var tile in track.TileSegments.Where(t => t.Value.Count > 0).Select(t => t.Key).ToList())
                        if (seen.Add(tile))
                        {
                            Timed(() => gather.Invoke(world, [Round(tile, 2)]));
                            Timed(() => track.BridgesRound(tile, none));
                            due.UnionWith(Round(tile, 1));
                        }

                    if (editor)
                        foreach (var tile in due.Where(checkedOnce.Add))
                        {
                            checks++;
                            Timed(() => gather.Invoke(world, [Round(tile, 2)]));
                        }
                }

                doing = null;
                run.Note($"      flown across {place.I},{place.J} as the {(editor ? "editor" : "game")}: {each.Sum():0} ms of main thread, {seen.Count} tiles of track, {checks} trackbed checks; pieces of work over 16 ms: {each.Count(m => m > 16.0)}, worst {each.Max():0} ms");
            }

        stop = true;
        run.Note($"      samples {taken}; in: " + string.Join(", ", shares.OrderByDescending(s => s.Value).Take(40).Select(s => $"{s.Key} {100.0 * s.Value / Math.Max(taken, 1):0}%")));
        run.Pass("Measured");
        run.Write();
        return 0;
    }
}
