using System.Globalization;
using System.Text;
#if V2
using Highball.World;
#endif

namespace Highball.Track;

// The track as built, as text: every line, switch, layout, diamond, crossing pad, bridge and shaped tile, to the millimetre. The
// same file is compiled into Tools/V2TrackCanon against v2's own types (V2), so the two texts can only differ where the builds do.
public static class TrackCanon
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    private static string M(double v) => (Math.Round(v * 1000.0) / 1000.0).ToString("0.000", C);
    private static string M(float v) => M((double)v);

    public static void WriteLines(TextWriter o, NetworkLines lines)
    {
        var names = new Dictionary<NetworkLine, string>(ReferenceEqualityComparer.Instance);
        foreach (var line in lines.Lines)
            names[line] = $"{line.Name}";
        string N(NetworkLine line) => names.GetValueOrDefault(line) ?? "?";

        o.WriteLine($"lines {lines.Lines.Count}");
        foreach (var line in lines.Lines.OrderBy(l => l.Name).ThenBy(l => l.Key).ThenBy(l => l.Count > 0 ? l.X[0] : 0))
        {
            var kind = line.Rail ? "rail" : line.Mark ? "mark" : "road";
            o.WriteLine($"line {line.Name} key {line.Key} chain {line.Chain} {kind} class {line.Class} n {line.Count} tracks {line.Tracks} gauge {M(line.Gauge)} " +
                        $"bed {line.Bed} {M(line.BedHeight)} width {M(line.Width)} formation {M(line.Formation)} lanes {line.Lanes}" +
                        $"{(line.Oneway ? " oneway" : "")}{(line.Unpaved ? " unpaved" : "")}{(line.Embedded ? " embedded" : "")}{(line.Exact ? " exact" : "")}{(line.Disused ? " disused" : "")}");
            o.WriteLine($" nodes {string.Join(",", line.Nodes.Select(n => $"{n.Node}:{n.Point}"))}");
            var runs = new StringBuilder();
            for (var i = 0; i < line.Structures.Length;)
            {
                var j = i;
                while (j < line.Structures.Length && line.Structures[j] == line.Structures[i])
                    j++;
                runs.Append($"{line.Structures[i].ToString()[0]}{i}-{j} ");
                i = j;
            }

            o.WriteLine($" structures {runs.ToString().TrimEnd()}");
            if (line.Layers.Length > 0)
                o.WriteLine($" layers {string.Join(",", line.Layers)}");
            foreach (var z in line.TurnoutZones)
                o.WriteLine($" zone {z.Turnout.Node} {(z.Normal ? "normal" : "other")} rails {M(z.Rails.From)}-{M(z.Rails.To)} timbers {M(z.Timbers.From)}-{M(z.Timbers.To)} side {z.RailSide} ballast {M(z.Ballast.From)}-{M(z.Ballast.To)}");
            foreach (var (from, to, side) in line.RailCuts)
                o.WriteLine($" railcut {M(from)}-{M(to)} {side}");
            foreach (var (from, to) in line.TieCuts)
                o.WriteLine($" tiecut {M(from)}-{M(to)}");
            foreach (var (from, to) in line.BedDrops)
                o.WriteLine($" beddrop {M(from)}-{M(to)}");
            if (line.Alignment is { } alignment)
            {
                o.WriteLine($" alignment {alignment.Pieces.Count} pieces, {M(alignment.Length)} m");
                foreach (var p in alignment.Pieces)
                    o.WriteLine($"  piece {M(p.X)} {M(p.Z)} {(p.Heading * 1e6).ToString("0", C)}urad {M(p.Length)} {(p.Curvature * 1e9).ToString("0", C)}nk {(p.Fitted ? "fitted" : "")}");
            }

            if (line.MappedX.Length > 0)
                o.WriteLine($" mapped {string.Join(" ", line.MappedX.Zip(line.MappedZ).Select(p => $"{M(p.First)},{M(p.Second)}"))}");
            if (line.Drape.Length > 0)
                o.WriteLine($" drape {string.Join(",", line.Drape.Select(M))}");
            for (var p = 0; p < line.Count; p++)
            {
                var extra = new StringBuilder();
                if (line.Sink.Length > 0)
                    extra.Append($" sink {M(line.SinkOf(p))}");
                if (p < line.Shift.Length)
                    extra.Append($" shift {M(line.Shift[p])}");
                if (p < line.Junction.Length)
                    extra.Append($" j {M(line.Junction[p])}");
                o.WriteLine($" p {p} {M(line.X[p])} {M(line.Z[p])} y {M(line.Y[p])} g {M(line.Ground[p])} s {M(line.S[p])}{extra}");
            }
        }

        o.WriteLine($"turnouts {lines.Turnouts.Count}");
        foreach (var t in lines.Turnouts.OrderBy(t => t.Node).ThenBy(t => N(t.Reverse.Line)))
            o.WriteLine(Turnout(t, N));
        foreach (var ((node, line), size) in lines.Fitted.OrderBy(f => f.Key.Node).ThenBy(f => N(lines.Lines[f.Key.Line])))
            o.WriteLine($"fitted {node} {N(lines.Lines[line])} {size}");
        foreach (var (node, options) in lines.SwitchOptions.OrderBy(s => s.Key))
            o.WriteLine(Options(node, options));
        o.WriteLine($"links {string.Join(",", lines.Links.Order())}");
        foreach (var (node, why) in lines.CrossoverProblems.OrderBy(p => p.Key))
            o.WriteLine($"crossoverproblem {node} {why}");

        var layouts = lines.Layouts.Where(l => !IsQualityIssue(l.Issue)).ToList();
        o.WriteLine($"layouts {layouts.Count}");
        foreach (var l in layouts.Select(Layout).Order(StringComparer.Ordinal))
            o.WriteLine(l);

        o.WriteLine($"diamonds {lines.CrossingAssemblies.Count}");
        foreach (var d in lines.CrossingAssemblies.Select(d => Diamond(d, N)).Order(StringComparer.Ordinal))
            o.WriteLine(d);

        o.WriteLine($"pads {lines.Pads.Count}");
        foreach (var p in lines.Pads.OrderBy(p => p.Id))
            o.WriteLine(Pad(p));

        var bridges = lines.Bridges ?? [];
        o.WriteLine($"bridges {bridges.Count}");
        foreach (var b in bridges.OrderBy(b => b.Key).ThenBy(b => N(b.Reference)).ThenBy(b => b.First))
            o.WriteLine(Bridge(b, N));
    }

    private static string Leg(Leg leg, Func<NetworkLine, string> n) => $"{n(leg.Line)}@{leg.Point}{(leg.Direction > 0 ? "+" : "-")}";

    private static string Turnout(Turnout t, Func<NetworkLine, string> n) =>
        $"turnout {t.Node} at {M(t.X)} {M(t.Z)} side {t.Side} number {t.Number?.ToString() ?? "-"} frog {M(t.FrogNormal)} {M(t.FrogReverse)} blade {M(t.BladeLength)} " +
        $"timbers {M(t.TimberEnd)} ballast {M(t.BallastNormal)} {M(t.BallastReverse)} toe {Leg(t.Toe, n)} normal {Leg(t.Normal, n)} reverse {Leg(t.Reverse, n)} spread {string.Join(",", t.Spread.Select(M))}";

    private static string Options(long node, SwitchOptions options) =>
        $"options {node} auto {options.Auto?.ToString() ?? "-"} fits {string.Join(",", options.Fits)} chosen {options.Chosen?.ToString() ?? "-"} reach {(options.Reach is { } r ? M(r) : "-")}{(options.ReachByHand ? " byhand" : "")} why {options.Why ?? "-"}";

    private static string Layout(Layout l) =>
        $"layout {l.Kind} at {M(l.X)} {M(l.Z)} nodes {string.Join(",", l.Nodes)} number {l.Number?.ToString() ?? "-"} issue {l.Issue ?? "-"}";

    private static string Diamond(CrossingAssembly d, Func<NetworkLine, string> n) =>
        $"diamond at {M(d.X)} {M(d.Z)} y {M(d.Y)} degrees {M(d.Degrees)} tracks {string.Join(" ", d.Tracks.Select(t => $"{Leg(t.Out, n)}/{Leg(t.Back, n)}"))} range {string.Join(" ", d.Range.Select(r => $"{M(r.From)}-{M(r.To)}"))}";

    private static string Pad(CrossingPad p) =>
        $"pad {p.Id} at {M(p.X)} {M(p.Z)} dir {M(p.Dx)} {M(p.Dz)} half {M(p.Half)} low {M(p.Low)} high {M(p.High)} level {M(p.Level)}";

    /// A bridge, then its members, what it crosses and its piers, a line each.
    private static string Bridge(BridgeGroup b, Func<NetworkLine, string> n)
    {
        var o = new StringBuilder();
        o.Append($"bridge {b.Key} {(b.Rail ? "rail" : "road")} at {M(b.X)} {M(b.Z)} reference {n(b.Reference)} {b.First}-{b.Last} {M(b.From)}-{M(b.To)} " +
                 $"left {M(b.Left)} right {M(b.Right)} joined {(b.StartJoined ? 1 : 0)}{(b.EndJoined ? 1 : 0)} clear {M(b.StartClear)} {M(b.EndClear)}");
        foreach (var m in b.Members)
            o.Append($"\n member {n(m.Line)} {m.First}-{m.Last} offset {M(m.Offset)} half {M(m.Half)}");
        if (b.Covered is { } covered)
            o.Append($"\n covered {string.Join(" ", covered.Select(c => $"{M(c.From)}-{M(c.To)}"))}");
        foreach (var u in b.Under)
            o.Append($"\n under {M(u.S)} half {M(u.Half)} dir {M(u.Dx)} {M(u.Dz)} sine {M(u.Sine)}");
        if (b.AutoPiers is { } piers)
            o.Append($"\n piers {string.Join(" ", piers.Select(p => $"{M(p.S)}:{M(p.Ax)},{M(p.Az)}"))}");
        return o.ToString();
    }

#if !V2
    /// One of the things built besides the lines (a switch, its options, a layout, a diamond, a pad, a bridge, a detail region): its
    /// text here, and the box on the plan it lies in (world metres).
    public readonly record struct Thing(string Text, double X0, double Z0, double X1, double Z1);

    /// Everything built besides the lines, each a Thing: what two builds are compared by, place by place. (A switch's options or
    /// problem at a node no line passes through is nowhere, and left out.)
    public static List<Thing> Things(NetworkLines lines)
    {
        static string N(NetworkLine line) => $"{line.Name}";
        var at = new Dictionary<long, (double X, double Z)>();
        foreach (var line in lines.Lines)
            foreach (var (node, point) in line.Nodes)
                at.TryAdd(node, (line.X[point], line.Z[point]));
        var things = new List<Thing>();
        void Add(string text, double x0, double z0, double x1, double z1) => things.Add(new Thing(text, x0, z0, x1, z1));
        void AtNode(string text, long node)
        {
            if (at.TryGetValue(node, out var p))
                Add(text, p.X, p.Z, p.X, p.Z);
        }

        foreach (var t in lines.Turnouts)
            Add(Turnout(t, N), t.X, t.Z, t.X, t.Z);
        foreach (var ((node, line), size) in lines.Fitted)
            AtNode($"fitted {node} {N(lines.Lines[line])} {size}", node);
        foreach (var (node, options) in lines.SwitchOptions)
            AtNode(Options(node, options), node);
        foreach (var node in lines.Links)
            AtNode($"link {node}", node);
        foreach (var (node, why) in lines.CrossoverProblems)
            AtNode($"crossoverproblem {node} {why}", node);
        foreach (var l in lines.Layouts.Where(l => !IsQualityIssue(l.Issue)))
            Add(Layout(l), l.X, l.Z, l.X, l.Z);
        foreach (var d in lines.CrossingAssemblies)
            Add(Diamond(d, N), d.X, d.Z, d.X, d.Z);
        foreach (var p in lines.Pads)
            Add(Pad(p), p.X, p.Z, p.X, p.Z);
        foreach (var b in lines.Bridges ?? [])
        {
            var (x0, z0, x1, z1) = (b.X, b.Z, b.X, b.Z);
            foreach (var (line, first, last) in b.Members.Select(m => (m.Line, m.First, m.Last)).Append((b.Reference, b.First, b.Last)))
                for (var p = Math.Max(first, 0); p <= Math.Min(last, line.Count - 1); p++)
                    (x0, z0, x1, z1) = (Math.Min(x0, line.X[p]), Math.Min(z0, line.Z[p]), Math.Max(x1, line.X[p]), Math.Max(z1, line.Z[p]));
            Add(Bridge(b, N), x0, z0, x1, z1);
        }

        var spacing = lines.Spacing;
        foreach (var r in lines.DetailRegions)
            Add($"detail {r.Cx} {r.Cz} sub {r.Sub}", r.Gx0 * spacing, r.Gz0 * spacing, r.Gx1 * spacing, r.Gz1 * spacing);
        return things;
    }
#endif

    // v2's FindLayouts lists TrackQuality's defects as layouts too; that report isn't part of v3's build.
    private static bool IsQualityIssue(string? issue) => issue is not null && (issue.StartsWith("Sharp bend:", StringComparison.Ordinal) || issue.StartsWith("Height step:", StringComparison.Ordinal));

    /// One detail region of finer ground: its cell and how much finer, a hash of every sample to the millimetre, and every 16th.
    public static string Detail(int cx, int cz, int sub, float[] heights, int samples)
    {
        var hash = 14695981039346656037UL;
        foreach (var h in heights)
        {
            var mm = (long)Math.Round(h * 1000.0);
            for (var b = 0; b < 8; b++)
                hash = (hash ^ (byte)(mm >> (8 * b))) * 1099511628211UL;
        }

        var o = new StringBuilder($"detail {cx}_{cz} sub {sub} hash {hash:x16}\n");
        for (var z = 0; z < samples; z += 16)
        {
            o.Append(' ');
            for (var x = 0; x < samples; x += 16)
                o.Append(' ').Append(M(heights[z * samples + x]));
            o.Append('\n');
        }

        return o.ToString();
    }

    /// One shaped tile: how much of it the lines changed, a hash of every sample to the millimetre, and every 50th sample.
    public static string Tile(string id, float[] raw, float[] shaped, int samples)
    {
        var (changed, most) = (0, 0.0);
        var hash = 14695981039346656037UL;
        for (var i = 0; i < shaped.Length; i++)
        {
            var d = Math.Abs(shaped[i] - raw[i]);
            if (d > 0.0005)
                changed++;
            most = Math.Max(most, d);
            var mm = (long)Math.Round(shaped[i] * 1000.0);
            for (var b = 0; b < 8; b++)
                hash = (hash ^ (byte)(mm >> (8 * b))) * 1099511628211UL;
        }

        var o = new StringBuilder();
        o.Append($"tile {id} changed {changed} most {M(most)} hash {hash:x16}\n");
        for (var z = 0; z < samples; z += 50)
        {
            o.Append(' ');
            for (var x = 0; x < samples; x += 50)
                o.Append(' ').Append(M(shaped[z * samples + x]));
            o.Append('\n');
        }

        return o.ToString();
    }
}
