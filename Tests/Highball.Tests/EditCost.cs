using System.Diagnostics;
using System.Reflection;
using Highball.World;

namespace Highball.Tests;

/// What a change to the track costs the main thread round the outlined bridges in the busiest yard, with no window, on a copy of a route's
/// track (its folder given; never the route itself): its grades changed a round at a time (by the yard, then further off), track taken
/// away and put back, and after each the decks and the junctions brought up to date and timed, and checked against both worked out
/// afresh (the decks' piers from every track and road round each place, as they once were). The ground's not in.
public static class EditCost
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    public static int Check(string folder)
    {
        var run = new Run("edit-cost");
        Func<double, double, double> none = (_, _) => double.NaN;
        using var world = new RouteWorld(folder, false);
        var track = world.Track;
        // (The gaps as they were saved, whatever's graded: with no ground in, none would be found again.)
        track.GroundWhole = (_, _) => false;
        track.ReadAll();
        var yard = track.TileSegments.MaxBy(t => t.Value.Count).Key;
        world.Outlines.Stream(yard, 3, true);
        world.Walls.Stream(yard, 3, true);
        var outlines = world.Outlines.Items.Values.ToList();
        MethodInfo On(string name) => typeof(RouteWorld).GetMethod(name, Any)!;
        var (update, gather) = (On("UpdateDecks"), On("GatherJunctions"));
        HashSet<Tile> Round(Tile t, int reach) => [.. from j in Enumerable.Range(-reach, 2 * reach + 1) from i in Enumerable.Range(-reach, 2 * reach + 1) select new Tile(t.I + i, t.J + j)];
        double Time(Action act)
        {
            var clock = Stopwatch.StartNew();
            act();
            return clock.Elapsed.TotalMilliseconds;
        }

        void Forget()
        {
            foreach (var kept in new[] { "_besideFound", "_bridgesMade", "_bridgesRound", "_runsRound" })
                (Peek.Field<System.Collections.IDictionary>(track, kept)).Clear();
        }

        string Bridges(Tile t) => string.Join("; ", track.BridgesRound(t, none).Select(b => $"{b.Run[0].Segment.Id} {b.From:R} {b.To:R} {b.Type} {b.Across} {b.Clear?.Length}"));

        // (Its piers kept clear of every track and road near each place, looked for afresh at each.)
        bool Beneath((double X, double Z) p, double height, double clear) =>
            world.Roads.SegmentsNear(p, 30.0).Exists(r => r.Part.DistanceTo(p) is var d && d < r.Section.Outer + clear && d > r.Section.Inner - clear) ||
            track.SegmentsNear(p, Trackbed.Formation + clear).Exists(s => track.ProfileOf(s).HeightAt(s.Part.NearestShare(p)) < height - 3.0);
        var wallLines = WallNetwork.Runs(world.Walls.Walls.Values).Select(r => WallLine.Of([.. r.Select(w => w.Look)])).OfType<WallLine>().ToList();
        OutlineDeck Afresh(BridgeOutline o)
        {
            var (x0, z0, x1, z1) = (o.Look.Corners.Min(p => p.X) - 2, o.Look.Corners.Min(p => p.Z) - 2, o.Look.Corners.Max(p => p.X) + 2, o.Look.Corners.Max(p => p.Z) + 2);
            var near = wallLines.FindAll(w => w.Bounds.X1 >= x0 && w.Bounds.X0 <= x1 && w.Bounds.Z1 >= z0 && w.Bounds.Z0 <= z1);
            List<(double X, double Z)> ends = near.Count == 0 ? [] : [.. world.Walls.Walls.Values.SelectMany(w => new[] { w.Look.Start, w.Look.End }).Where(p => p.X >= x0 && p.X <= x1 && p.Z >= z0 && p.Z <= z1)];
            return (OutlineDeck)typeof(OutlineDeck).GetConstructors(Any)[0].Invoke([o, track.TracksOver(o.Look), near, ends, (Func<(double X, double Z), double, double, bool>)Beneath]);
        }

        bool Alike(OutlineDeck a, OutlineDeck b)
        {
            bool Near(IEnumerable<double> x, IEnumerable<double> y) => x.Count() == y.Count() && x.Zip(y).All(p => Math.Abs(p.First - p.Second) < 1e-6);
            return a.Type == b.Type && a.Abutments.Length == b.Abutments.Length && Near(a.Piers, b.Piers) && Near(a.Ring.SelectMany(p => new[] { p.X, p.Y, p.Z }), b.Ring.SelectMany(p => new[] { p.X, p.Y, p.Z })) &&
                   Near(a.Tracks.SelectMany(t => t).SelectMany(p => new[] { p.X, p.Z, p.Height }), b.Tracks.SelectMany(t => t).SelectMany(p => new[] { p.X, p.Z, p.Height }));
        }

        var (random, decksWrong, bridgesWrong, looks, moved, fewest) = (new Random(5), 0, 0, 0, 0, int.MaxValue);
        double afresh = 0.0, gatheredAfresh = 0.0;
        void Look(string what, Action change, int rounds)
        {
            var (decks, junctions) = (new List<double>(), new List<double>());
            for (var n = 0; n < rounds; n++)
            {
                var was = world.Decks.ToDictionary(d => d.Key, d => d.Value.Stamp);
                change();
                decks.Add(Time(() => update.Invoke(world, null)));
                moved += world.Decks.Count(d => was.TryGetValue(d.Key, out var s) && s != d.Value.Stamp);
                junctions.Add(Time(() => gather.Invoke(world, [Round(yard, 2)])));
                looks++;
                var fresh = new List<OutlineDeck>();
                afresh = Math.Max(afresh, Time(() => fresh = outlines.ConvertAll(Afresh)));
                decksWrong += fresh.Count(d => !Alike(d, world.Decks[d.Id]));
                var round = Round(yard, 1).ToList();
                var kept = round.ConvertAll(Bridges);
                fewest = Math.Min(fewest, round.Sum(t => track.BridgesRound(t, none).Count));
                Forget();
                gatheredAfresh = Math.Max(gatheredAfresh, Time(() => gather.Invoke(world, [Round(yard, 2)])));
                bridgesWrong += round.ConvertAll(Bridges).Zip(kept).Count(p => p.First != p.Second);
            }

            run.Note($"      {what}: decks median {decks.Order().ElementAt(decks.Count / 2):0.0} ms, worst {decks.Max():0.0}; junctions median {junctions.Order().ElementAt(junctions.Count / 2):0.0} ms, worst {junctions.Max():0.0}");
        }

        // (So many segments graded a little higher or lower.)
        void Grade(Tile at, int count, bool byOutline)
        {
            var solved = Peek.Field<Dictionary<int, double[]>>(track, "_solved");
            var from = track.TileSegments[at].Where(s => solved.ContainsKey(s.Id) && (!byOutline || outlines.Exists(o => s.Part.DistanceTo(o.Look.Corners[0]) < 40.0))).OrderBy(s => s.Id).ToList();
            var picked = Enumerable.Range(0, count).Select(_ => from[random.Next(from.Count)]).Distinct().ToList();
            var by = (random.NextDouble() - 0.5) * 2.0 + (byOutline && random.Next(3) == 0 ? -4.0 : 0.0);
            var window = new GradeWindow(at, track.Version, [.. picked.Select(s => new GradeWindow.Segment(s.Id, s.Part, true, false, 0, 0, [], [], [], true))], [], [], GradeRules.Track);
            track.TakeGrades(window, picked.ToDictionary(s => s.Id, s => solved[s.Id].Select(h => h + by).ToArray()));
        }

        Look("first", () => { }, 1);
        Look("nothing changed", () => { }, 5);
        Look("graded in the yard, 10 segments", () => Grade(yard, 10, false), 15);
        Look("graded by the outlines", () => Grade(yard, 6, true), 15);
        var off = track.TileSegments.Where(t => Math.Abs(t.Key.I - yard.I) == 3 && t.Value.Count > 0).MaxBy(t => t.Value.Count).Key;
        Look($"graded three tiles off ({off.I},{off.J})", () => Grade(off, 10, false), 5);
        TrackSegment? gone = null;
        var (attach, detach) = (typeof(TrackNetwork).GetMethod("Attach", Any, [typeof(TrackSegment)])!, typeof(TrackNetwork).GetMethod("Detach", Any, [typeof(TrackSegment)])!);
        var there = track.TileSegments[yard].Where(s => track.JunctionOfLeg(s) is null && outlines.Exists(o => s.Part.DistanceTo(o.Look.Corners[0]) < 30.0)).OrderBy(s => s.Id).ToList();
        Look("track by an outline taken away, put back", () =>
        {
            if (gone is { } back)
                (_, gone) = (attach.Invoke(track, [back]), null);
            else
                detach.Invoke(track, [gone = there[random.Next(there.Count)]]);
        }, 12);

        // (A bridge passed over as too far off a crossover's track is never near it.)
        var (legs, missed) = (0, 0);
        foreach (var t in Round(yard, 2).Where(track.TileSegments.ContainsKey))
            foreach (var s in track.TileSegments[t].Where(s => track.JunctionOfLeg(s) is { Kind: JunctionKind.Crossover }))
            {
                legs++;
                var middle = s.Part.At(0.5);
                foreach (var b in track.BridgesRound(t, none).Where(b => !b.Run.Exists(r => r.Segment.Part.AtLeast(middle) <= s.Part.Length * 0.5 + 7.0)))
                    missed += Enumerable.Range(0, 21).Count(k => b.Nearest(s.Part.At(k / 20.0)).Distance < 7.0);
            }

        run.Note($"      worked out afresh, worst: decks the old way {afresh:0.0} ms, junctions with nothing kept {gatheredAfresh:0.0} ms");
        run.Check(decksWrong == 0 && moved > 0, $"{outlines.Count} decks looked at {looks} times, {moved} changed: {decksWrong} not as worked out afresh");
        run.Check(bridgesWrong == 0 && fewest > 20, $"Bridges round 9 tiles ({fewest} of them at the fewest) looked at {looks} times: {bridgesWrong} not as worked out afresh");
        run.Check(missed == 0 && legs > 0, $"{legs} crossover tracks: {missed} places by a bridge passed over");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
