using System.Collections.Concurrent;
using System.Diagnostics;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// HB_TRACKCHECK=1: after each rebuild round an edit, the same route built whole, and the two compared, inside the area the rebuild took
/// (LocalTrack.Takes) and outside it: each line point by point (missing, hashed differently, how far apart in plan and in height), the
/// other things by their TrackCanon text (missing, how far their numbers are apart), the shaped ground sample by sample, and the finer
/// ground round the bridge ends within DetailReach of the area (the rest the rebuild never touches). Logged.
public static class TrackCheck
{
    private const double DetailReach = 3000.0;

    public static void Against(RouteState route, Highball.Track.TerrainTiles raw, TrackPrint local, TrackStore store, LocalTrack rebuild)
    {
        var clock = Stopwatch.StartNew();
        var full = TrackBuild.Run(route, raw);
        var print = TrackPrint.Of(full.Lines);
        string Side(bool inside) => inside ? "inside" : "outside";

        // The lines.
        var worst = new Dictionary<string, double>();
        void Most(string what, double by) => worst[what] = Math.Max(worst.GetValueOrDefault(what), by);
        var counts = new Dictionary<string, int>();
        void Count(string what) => counts[what] = counts.GetValueOrDefault(what) + 1;
        foreach (var (name, line) in print.Lines)
        {
            var inside = Enumerable.Range(0, line.Count).Any(p => rebuild.Takes(line.X[p], line.Z[p]));
            if (!local.Lines.TryGetValue(name, out var mine) || mine.Count != line.Count)
            {
                Count($"lines missing or of another length {Side(inside)}");
                continue;
            }

            for (var p = 0; p < line.Count; p++)
            {
                var at = Side(rebuild.Takes(line.X[p], line.Z[p]));
                if (mine.Hash[p] != line.Hash[p])
                    Count($"points hashed differently {at}");
                Most($"line plan {at}", Math.Max(Math.Abs(mine.X[p] - line.X[p]), Math.Abs(mine.Z[p] - line.Z[p])));
                Most($"line height {at}", Math.Abs(mine.Y[p] - line.Y[p]));
            }
        }

        foreach (var (name, line) in local.Lines.Where(l => !print.Lines.ContainsKey(l.Key)))
            Count($"lines not in the full build {Side(Enumerable.Range(0, line.Count).Any(p => rebuild.Takes(line.X[p], line.Z[p])))}");

        // The things: those not alike word for word matched to the nearest of their kind (and key) in the other.
        bool In(TrackCanon.Thing t) => rebuild.Takes((t.X0 + t.X1) * 0.5, (t.Z0 + t.Z1) * 0.5);
        static string KeyOf(string text) => string.Join(' ', text.Split(' ', 3).Take(2));
        var mineByKey = local.Things.Values.Where(t => !print.Things.ContainsKey(t.Text)).ToLookup(t => KeyOf(t.Text));
        foreach (var thing in print.Things.Values.Where(t => !local.Things.ContainsKey(t.Text)))
        {
            var kind = thing.Text.Split(' ')[0];
            var near = mineByKey[KeyOf(thing.Text)].Select(t => TrackDiff.Apart(t.Text, thing.Text)).Where(d => d is not null).Min();
            if (near is { } by)
                Most($"{kind} {Side(In(thing))}", by);
            else
                Count($"{kind} unmatched {Side(In(thing))}");
        }

        foreach (var thing in local.Things.Values.Where(t => !print.Things.ContainsKey(t.Text)))
            Count($"{thing.Text.Split(' ')[0]} differing or only here {Side(In(thing))}");

        // The shaped ground.
        var samples = raw.Samples;
        var quads = samples - 1;
        var spacing = (double)raw.Spacing;
        var ground = new ConcurrentDictionary<string, double>();
        void Most2(string what, double by) => ground.AddOrUpdate(what, by, (_, had) => Math.Max(had, by));
        var shaped = new ConcurrentDictionary<CellId, bool>();
        var unshaped = 0;
        full.ShapeGround((id, before, _, heights) =>
        {
            shaped[id] = true;
            var change = store.Shaped(id);
            var (gx0, gz0) = (id.I * quads, -(id.J + 1) * quads);
            var (inside, outside) = (0.0, 0.0);
            for (var sz = 0; sz < samples; sz++)
                for (var sx = 0; sx < samples; sx++)
                {
                    var k = sz * samples + sx;
                    var by = Math.Abs(before[k] + (change?[k] ?? 0f) - heights[k]);
                    if (rebuild.Takes((gx0 + sx) * spacing, (gz0 + sz) * spacing))
                        inside = Math.Max(inside, by);
                    else
                        outside = Math.Max(outside, by);
                }

            if (change is null)
                Interlocked.Increment(ref unshaped);
            Most2("ground inside", inside);
            Most2("ground outside", outside);
        });
        var extraTiles = raw.Tiles.Count(t => !shaped.ContainsKey(t) && store.Shaped(t) is { } c && c.Any(v => v != 0f));

        // The finer ground near the edit.
        var centre = rebuild.Chunks.Select(c => ((c.X + 0.5) * rebuild.ChunkSize, (c.Z + 0.5) * rebuild.ChunkSize)).ToList();
        bool Near(NetworkLines.DetailRegion r)
        {
            var (x, z) = ((r.Gx0 + r.Gx1) * 0.5 * spacing, (r.Gz0 + r.Gz1) * 0.5 * spacing);
            return centre.Any(c => Math.Abs(c.Item1 - x) < DetailReach && Math.Abs(c.Item2 - z) < DetailReach);
        }

        var regions = new ConcurrentDictionary<NetworkLines.DetailRegion, bool>();
        var missingRegions = 0;
        full.ShapeDetails((region, heights, _) =>
        {
            regions[region] = true;
            var at = Side(rebuild.Takes((region.Gx0 + region.Gx1) * 0.5 * spacing, (region.Gz0 + region.Gz1) * 0.5 * spacing));
            if (store.Detail(region) is not { } mine || mine.Length != heights.Length)
            {
                Interlocked.Increment(ref missingRegions);
                return;
            }

            var by = 0.0;
            for (var k = 0; k < heights.Length; k++)
                by = Math.Max(by, Math.Abs(mine[k] - heights[k]));
            Most2($"detail {at}", by);
        }, Near);
        var extra = store.Details.Count(r => Near(r) && !regions.ContainsKey(r));

        var lines = string.Join(", ", worst.OrderBy(w => w.Key).Select(w => $"{w.Key} {w.Value * 1000.0:0.###} mm"));
        var things = counts.Count == 0 ? "none" : string.Join(", ", counts.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}"));
        var dirt = string.Join(", ", ground.OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Value * 1000.0:0.###} mm"));
        Log.Info($"Track check against a full build ({clock.ElapsedMilliseconds} ms): {print.Lines.Count} lines, {print.Things.Count} things; most apart: {lines}; " +
                 $"counted: {things}; ground most apart: {dirt}; tiles the full build shapes and this doesn't {unshaped}, this shapes and it doesn't " +
                 $"{extraTiles}; detail regions near here {regions.Count}, missing here {missingRegions}, only here {extra}");
    }
}
