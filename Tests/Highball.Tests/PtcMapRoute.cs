using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The PTC's map laid out from the track itself, along the Plymouth, Detroit and Saginaw subdivisions (read only: the game isn't started). An engine's run from
/// the start of every main track and siding on them to past its end, its map read every 5 m, each way, its cab facing each way,
/// and again with every crossover thrown. On each map (PtcScreen.Lay):
///   every track a lane of its own from end to end, none sharing one where they run abreast, and none a scrap (under 40 m, not ours);
///   every turnout's leg meeting the lanes it joins: from a track at its points, to the end of the track it leads to (a crossover's,
///   a track at its other points);
///   our line on a track of its own lane wherever it isn't moving, moving between lanes only along a leg it takes;
///   from one read to the next, the tracks still on it keeping their lanes, and our line where it was (moved along by as far as the
///   train went): the map never jumps;
///   every signal over a track of its lane at its place, ours over our line;
///   the bars over our line never on a lane's line;
///   every track's ends on the strip joined to a leg, another track, or the end of the track.
public static class PtcMapRoute
{
    public const string Name = "ptc-map-route";

    /// How far the train goes between reads (metres), and how far past the end of the track it starts on it runs.
    private const double Step = 5.0, Past = 100.0;

    /// How many runs go at once.
    private const int Workers = 8;

    /// How far apart the lanes are drawn, how high over our line a bar is, and how near a bar may come to a lane's line, half the
    /// widths of both and a little more (pixels, as PtcScreen draws them).
    private const float Beside = 15.4f, BarRise = 10f, Clear = 3.5f;

    /// Whether a lane's drawn (as far out as PtcScreen draws them).
    private static bool Visible(float lane) => Math.Abs(lane) <= 2.91f;

    /// The subdivisions swept.
    private static readonly HashSet<string> Swept = new(["Plymouth Subdivision", "Detroit Subdivision", "Saginaw Subdivision"], StringComparer.OrdinalIgnoreCase);

    /// How near two arrowheads may be (layout units).
    private const float Piled = 4f;

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        // (The Plymouth, Detroit and Saginaw subdivisions' main tracks and sidings, by the subdivision their segments are named for.)
        var all = network.Segments.Values.Where(s => s.TrackType is "Main" or "Siding" && s.Part.Length > 30.0).ToList();
        var named = all.GroupBy(s => Dispatchers.SubdivisionOf(s)).ToList();
        run.Note($"NOTE  main and siding segments by subdivision: {string.Join(", ", named.OrderBy(g => g.Key).Select(g => $"{(g.Key.Length > 0 ? g.Key : "(none)")} {g.Count()}"))}");
        var starts = named.Where(g => Swept.Contains(g.Key)).SelectMany(g => g).OrderBy(s => s.Id).ToList();
        var faults = new Dictionary<string, (int Count, List<string> Seen)>();
        var places = new Dictionary<string, Dictionary<string, int>>();
        var firsts = new Dictionary<string, string>();
        void Fault(string kind, string what)
        {
            lock (faults)
            {
                var (count, seen) = faults.TryGetValue(kind, out var was) ? was : (0, []);
                if (seen.Count < 4)
                    seen.Add(what);
                faults[kind] = (count + 1, seen);

                // (Where: the track, leg or signal it's about, as many maps as each.)
                var key = System.Text.RegularExpressions.Regex.Match(what[(what.IndexOf(':') + 1)..], @"(line|lines|J|signal|S)\s?-?\d+").Value;
                var of = places.TryGetValue(kind, out var had) ? had : places[kind] = [];
                of[key] = of.GetValueOrDefault(key) + 1;
                firsts.TryAdd($"{kind}|{key}", what);
            }
        }

        var (maps, walks) = (0, 0);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var cases = (from thrown in (bool[])[false, true] from start in starts from forward in (bool[])[true, false] from backward in (bool[])[false, true] select (thrown, start, forward, backward)).ToList();
        // (Split among workers, each with the route read in of its own: the network fills in what it's asked as it's asked, one at a time.)
        Parallel.For(0, Workers, worker =>
        {
            var own = worker == 0 ? network : new TrackNetwork(folder, Regions.Load(folder));
            if (worker > 0)
            {
                own.Open();
                own.ReadAll();
            }

            for (var k = worker; k < cases.Count; k += Workers)
                Walk(own, cases[k]);
        });

        void Walk(TrackNetwork network, (bool, TrackSegment, bool, bool) c)
        {
            var (thrown, start, forward, backward) = c;
            start = network.Segments[start.Id];
            var sim = new Simulation(network);
            if (thrown)
                foreach (var j in network.Junctions.Values.Where(j => j.Kind == JunctionKind.Crossover))
                    sim.Railway.Throw(j, 1);
            if (sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, backward, 0.0, "", "")], start.Id, forward, Math.Min(25.0, start.Part.Length)), 0) is not null
                || sim.Trains.Count == 0)
                return;
            Interlocked.Increment(ref walks);
            var train = sim.Trains[0];
            var memory = new PtcLayout.Memory();
            PtcLayout? last = null;
            Dictionary<int, float>? lanes = null;
            var way = train.Cars[train.LeadUnit].Facing > 0 ? 1.0 : -1.0;
            for (var gone = 0.0; gone <= start.Part.Length + Past; gone += Step)
            {
                var look = Ptc.Read(sim.Railway, train, train.LeadUnit, sim.Signals);
                var map = PtcScreen.Lay(sim.Railway, look, memory);
                Interlocked.Increment(ref maps);
                var at = $"S{start.Id} {(forward ? "+" : "-")}{(backward ? " cab back" : "")}{(thrown ? " crossovers thrown" : "")} {gone:0} m";
                Faults(map, look, at, Fault, network);
                if (Environment.GetEnvironmentVariable("PTC_DUMP") is { } dump && dump == at)
                    lock (faults)
                    {
                        Console.WriteLine($"DUMP {at}: from {map.From:0} to {map.To:0}, behind {(look.Behind.Count > 0 ? look.Behind[^1].End : 0):0} ahead {(look.Ahead.Count > 0 ? look.Ahead[^1].End : 0):0}");
                        foreach (var t in map.Tracks) Console.WriteLine($"DUMP track {t.Line} lane {t.Lane} {t.Start:0}..{t.End:0}{(t.Ours ? " ours" : "")} [{string.Join(",", t.Segments)}]");
                        Console.WriteLine($"DUMP route {string.Join(" ", map.Route.Select(r => $"({r.At:0},{r.Lane})"))}");
                        foreach (var u in map.Turns) Console.WriteLine($"DUMP turn {u}");
                    }
                var now = map.Tracks.SelectMany(t => t.Segments.Select(s => (s, Lane: t.Lane + map.Scroll))).GroupBy(p => p.s).ToDictionary(g => g.Key, g => g.First().Lane);
                if (last is not null && lanes is not null)
                {
                    var same = last.Tracks.Select(t => t.Line).ToHashSet().SetEquals(map.Tracks.Select(t => t.Line));
                    foreach (var (segment, lane) in now)
                        if (same && lanes.TryGetValue(segment, out var had) && Math.Abs(had - lane) > 1e-3f && (Visible(had - last.Scroll) || Visible(lane - map.Scroll)))
                        {
                            Fault("a track changed lanes", $"{at}: S{segment} {had} to {lane}{(last.Tracks.Exists(t => t.Ours && t.Segments.Contains(segment)) != map.Tracks.Exists(t => t.Ours && t.Segments.Contains(segment)) ? " (ours then, not now or the other way)" : "")}");
                            break;
                        }

                    // (Our line where it was, and the lanes scrolled across no more than it's moved under the cab.)
                    var (was, is_) = (last.LaneAt(0.0) + last.Scroll, map.LaneAt(-way * Step) + map.Scroll);
                    var moved = Math.Abs(map.LaneAt(0.0) + map.Scroll - (last.LaneAt(0.0) + last.Scroll));
                    if (Math.Abs(was - is_) > 0.01f || Math.Abs(last.Scroll - map.Scroll) > moved + 0.01f)
                        Fault("the map jumped", $"{at}: our line {was:0.##} under the cab, now {is_:0.##} there");
                }

                (last, lanes) = (map, now);
                if (train.Path.Move(Step) < Step - 1e-6)
                    break;
            }
        }

        run.Note($"NOTE  {walks} runs, {maps} maps laid in {watch.Elapsed.TotalSeconds:0.0} s ({watch.Elapsed.TotalMilliseconds / Math.Max(maps, 1):0.0} ms each)");
        foreach (var kind in Kinds)
        {
            var (count, seen) = faults.TryGetValue(kind, out var f) ? f : (0, []);
            run.Check(count == 0, count == 0 ? $"No map with {kind}" : $"{count} maps with {kind}: {string.Join("; ", seen)}");
            if (count > 0)
            {
                run.Note($"NOTE  {places[kind].Count} places with {kind}, most: {string.Join(", ", places[kind].OrderByDescending(p => p.Value).Take(12).Select(p => $"{p.Key} ({p.Value})"))}");
                foreach (var p in places[kind].OrderByDescending(p => p.Value))
                    run.Note($"NOTE    first {p.Key}: {firsts[$"{kind}|{p.Key}"]}");
            }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static readonly string[] Kinds = ["a track in two lanes", "two tracks in one lane", "a scrap of track", "a leg from no track", "a leg to no track",
        "our line off its track", "our line moving with no leg", "a track changed lanes", "the map jumped", "a signal off its track", "our signal off our line", "a bar on a lane",
        "a bar over a move", "arrows piled up", "signals piled up", "the label on something drawn", "a track end joined to nothing"];

    /// What's wrong with a map, each as a kind and where.
    private static void Faults(PtcLayout map, Ptc.Look look, string at, Action<string, string> fault, TrackNetwork network)
    {
        bool Covers(PtcLayout.Track t, double s, double slack) => t.Start - slack <= s && s <= t.End + slack;

        foreach (var line in map.Tracks.GroupBy(t => t.Line))
            if (line.Select(t => t.Lane).Distinct().Count() > 1)
                fault("a track in two lanes", $"{at}: line {line.Key}");
        foreach (var a in map.Tracks)
            foreach (var b in map.Tracks)
                if (a.Line < b.Line && Same(a.Lane, b.Lane) && Visible(a.Lane) && Math.Min(a.End, b.End) - Math.Max(a.Start, b.Start) > 20.0)
                    fault("two tracks in one lane", $"{at}: lines {a.Line} and {b.Line} in lane {a.Lane} {Math.Max(a.Start, b.Start):0}..{Math.Min(a.End, b.End):0}");
        foreach (var t in map.Tracks)
            if (!t.Ours && t.End - t.Start < 40.0 && t.Start > map.From + 1.0 && t.End < map.To - 1.0
                && !map.Turns.Exists(u => u.Kind == PtcLayout.TurnKind.Branch && (Math.Abs(u.To - t.Start) < 1.0 || Math.Abs(u.To - t.End) < 1.0)))
                fault("a scrap of track", $"{at}: line {t.Line} lane {t.Lane} {t.Start:0}..{t.End:0}");

        foreach (var u in map.Turns)
        {
            if (!Visible(u.FromLane) || u.From < map.From || u.From > map.To)
                continue;
            if (!map.Tracks.Exists(t => Same(t.Lane, u.FromLane) && Covers(t, u.From, 15.0)))
                fault("a leg from no track", $"{at}: J{u.Junction} {u.Kind} at {u.From:0} lane {u.FromLane}");
            var ends = u.Kind switch
            {
                PtcLayout.TurnKind.Branch => map.Tracks.Exists(t => Same(t.Lane, u.ToLane) && Covers(t, u.To, 1.0)),
                PtcLayout.TurnKind.Crossover => map.Tracks.Exists(t => Same(t.Lane, u.ToLane) && Covers(t, u.To, 15.0)),
                _ => true,
            };
            if (!ends && Visible(u.ToLane) && u.To >= map.From && u.To <= map.To)
                fault("a leg to no track", $"{at}: J{u.Junction} {u.Kind} {u.From:0} lane {u.FromLane} to {u.To:0} lane {u.ToLane}");
        }

        var knots = map.Route;
        for (var k = 1; k < knots.Count; k++)
        {
            var (a, b) = (knots[k - 1], knots[k]);
            if (Math.Abs(a.Lane - b.Lane) < 1e-3f || a.At <= map.From + 1.0 || b.At >= map.To - 1.0)
                continue;
            if (!map.Turns.Exists(u => u.Taken && (Near(u.From, a.At) && Near(u.To, b.At) && Same(u.FromLane, a.Lane) && Same(u.ToLane, b.Lane)
                                                   || Near(u.From, b.At) && Near(u.To, a.At) && Same(u.FromLane, b.Lane) && Same(u.ToLane, a.Lane))))
                fault("our line moving with no leg", $"{at}: lane {a.Lane} at {a.At:0} to {b.Lane} at {b.At:0}");
        }

        for (var s = map.From + 1.0; s < map.To - 1.0; s += 25.0)
        {
            var lane = map.LaneAt(s);
            if (!Flat(s) || !Visible(lane))
                continue;
            if (!map.Tracks.Exists(t => t.Ours && Same(t.Lane, lane) && Covers(t, s, 1.0)))
            {
                fault("our line off its track", $"{at}: at {s:0} in lane {lane}");
                break;
            }
        }

        foreach (var m in map.Masts)
        {
            if (!Visible(m.Lane))
                continue;
            if (!map.Tracks.Exists(t => Same(t.Lane, m.Lane) && Covers(t, m.At, 30.0)))
                fault("a signal off its track", $"{at}: signal {m.Id} at {m.At:0} lane {m.Lane}");
            var ours = map.LaneAt(m.At);
            if (m.Ours && Math.Abs(ours - m.Lane) > 1e-3f && Math.Abs(map.LaneAt(m.At - 100.0) - map.LaneAt(m.At + 100.0)) < 1e-3f)
                fault("our signal off our line", $"{at}: signal {m.Id} at {m.At:0} lane {m.Lane}, our line's {ours}");
        }

        foreach (var (start, end) in map.Bars)
            for (var s = start; s <= end; s += 10.0)
            {
                var lane = map.LaneAt(s);
                if (!Flat(s))
                    continue;
                var bar = lane * Beside - BarRise;
                if (map.Tracks.Exists(t => Covers(t, s, 0.0) && Math.Abs(t.Lane * Beside - bar) < Clear))
                {
                    fault("a bar on a lane", $"{at}: {start:0}..{end:0}");
                    break;
                }
            }

        foreach (var (start, end) in map.Bars)
            for (var s = start + 1.5; s <= end - 1.5; s += 5.0)
                if (!Flat(s))
                {
                    fault("a bar over a move", $"{at}: {start:0}..{end:0} at {s:0}");
                    break;
                }

        var tips = map.Turns.Where(u => u.Kind != PtcLayout.TurnKind.Crossover && Visible(u.FromLane) && u.To >= map.From && u.To <= map.To)
            .Select(u => (X: PtcLayout.XOf(u.To), Y: PtcLayout.YOf(u.ToLane), u.Junction)).ToList();
        for (var a = 0; a < tips.Count; a++)
            for (var b = a + 1; b < tips.Count; b++)
                if (Math.Abs(tips[a].X - tips[b].X) < Piled && Math.Abs(tips[a].Y - tips[b].Y) < Piled)
                {
                    fault("arrows piled up", $"{at}: J{tips[a].Junction} and J{tips[b].Junction} at {tips[a].X:0},{tips[a].Y:0}");
                    a = tips.Count;
                    break;
                }

        foreach (var m in map.Masts)
            if (Visible(m.Lane) && map.Masts.Exists(n => n.Id < m.Id && n.Way == m.Way && Same(n.Lane, m.Lane) && Math.Abs(PtcLayout.XOf(n.At) - PtcLayout.XOf(m.At)) < 12f))
            {
                fault("signals piled up", $"{at}: signal {m.Id} at {m.At:0} lane {m.Lane}");
                break;
            }

        if (map.Label is var (id, marked, lane2, dx, dy, text) && map.Masts.FindIndex(m => m.Id == id) is >= 0 and var mast)
        {
            var (x, y) = (PtcLayout.XOf(marked) + dx, PtcLayout.YOf(lane2) + dy);
            if (map.Blocks(x, y - PtcLayout.LabelHeight, x + PtcLayout.LabelWidth(text), y, map.Masts[mast]))
                fault("the label on something drawn", $"{at}: {text} at {marked:0} lane {lane2}");
        }

        // (Every track's ends on the strip at a leg's end, another track's, or the end of the track.)
        foreach (var t in map.Tracks)
            foreach (var e in (ReadOnlySpan<double>)[t.Start, t.End])
            {
                if (!Visible(t.Lane) || e <= map.From + 1.0 || e >= map.To - 1.0)
                    continue;
                // (A leg on it within a little of its end: off to one side or the other of the leg's end, the line's width at most.)
                var joined = map.Turns.Exists(u => Math.Abs(u.From - e) < 15.0 && Same(u.FromLane, t.Lane) && Covers(t, u.From, 1.0)
                                                   || Math.Abs(u.To - e) < 15.0 && Same(u.ToLane, t.Lane) && Covers(t, u.To, 1.0))
                    || map.Tracks.Exists(o => o != t && Same(o.Lane, t.Lane) && (Near(o.Start, e) || Near(o.End, e)))
                    || t.Segments.Any(id => network.Segments.TryGetValue(id, out var s) && (s.From.Segments.Count == 1 || s.To.Segments.Count == 1));
                if (!joined)
                {
                    fault("a track end joined to nothing", $"{at}: line {t.Line} lane {t.Lane} {t.Start:0}..{t.End:0} end at {e:0}, legs by it: "
                                                           + string.Join(", ", map.Turns.Where(u => Math.Abs(u.From - e) < 60.0 || Math.Abs(u.To - e) < 60.0).Select(u => $"{u.Kind} {u.From:0} lane {u.FromLane} to {u.To:0} lane {u.ToLane}")));
                    break;
                }
            }

        bool Flat(double s) => Same(map.LaneAt(s - 1.0), map.LaneAt(s + 1.0));
        static bool Near(double a, double b) => Math.Abs(a - b) < 1.0;
        static bool Same(float a, float b) => Math.Abs(a - b) < 1e-3f;
    }
}
