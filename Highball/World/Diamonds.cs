using Brutal.Numerics;

namespace Highball.World;

/// A diamond group to build (DiamondMesh): tracks crossing one another close together (one track over another, several side by side
/// over one, each crossing a TrackJunction of its own), built as one. Its tracks, each as pieces end to end turned to run the way its
/// distance runs (0 at its first piece's start), their heights as they're to lie (a group's tracks keep to one level through it); and
/// where they cross: which two, and how far along each.
public sealed record DiamondPlan(List<List<Trackbed.Piece>> Tracks, List<(int A, int B, double SA, double SB)> Crossings);

/// What a diamond group lays in place of its tracks' own, by distance along them: where each track's own rails are left out (the
/// group's laid instead, cut for the flangeways), where its own ties are (the through track's lengthened in their place, or, the other
/// track's, where they'd run into the through track's), each tie the group lays itself (every one where a track's own rails are left out, as
/// its own ties go with them, and the through track's lengthened: whose, where, and how far it reaches either side of its track, to its right), where each keeps to the group's level, and at each crossing which track runs through (and, where
/// it's steep, the stretch of the other's rails on slabs: from its last tie before to its first after).
public sealed record DiamondLayout(List<(int Track, double From, double To)> Rails, List<(int Track, double From, double To)> Ties,
    List<(int Track, double S, double Low, double High)> Timbers, List<(int Track, double From, double To)> Level,
    List<(int Through, int Other, double ST, double SO, (double From, double To)? Slabs)> Crossings);

/// A diamond group's own track, worked out from its tracks as they really run (curves and all), so it can't help but meet them, laid
/// as real diamonds are (a bolted crossing with cast inserts). At each crossing the track crossed by the most (one track over several side by side) runs through on its own
/// ties; the other's ties stop where they'd run into its, and the other's rails cross on the through track's ties: where a crossing's
/// steep (crossing the through track's ties too near their length to sit on them every tie's width), each on a base plate from its last
/// tie before to its first after, and where it's shallower, on plates on the through track's ties, those lengthened out to carry its
/// rails as far as its own ties are left out; one long plate under all the rails too close on a tie for one each. Each
/// track's rails run through the group with a flangeway cut where the other's wheels cross, its ends there slanted along the other's
/// rail, a guard rail inside each a flangeway off, flared at its ends, a filler between the two and bolts through them; rails run on
/// unbroken from one crossing to the next close by along a track. Where two rails cross, a casting: its flangeways' floor, and its arms solid
/// under the rails' heads. Its tracks' beds overlapping show as one, but
/// for where their tops lie flush, so a pad over that: a hair above them, as dirty at each place as the nearest track makes it.
public static class DiamondMesh
{
    private const double RailCentre = 0.7548, HeadHalf = 0.0373, Flangeway = 0.0476, TieLength = 2.5908;
    private const float TieTop = 0.483f, RailFoot = TieTop + 0.016f, TieSpacing = 0.495f;

    /// How far a track's rails run on past its last rail crossing; its guard rails past it, then flaring in over so far, by so much.
    private const double Tail = 1.2, GuardTail = 0.65, Flare = 0.45, FlareIn = 0.07;

    /// A guard rail's middle from its running rail's (a head's width and a flangeway apart).
    private const double Guard = 2.0 * HeadHalf + Flangeway;

    /// How close one crossing's rails can end to the next one's along a track and run on into it as one.
    private const double JoinGap = 3.0;

    /// How far a track eases from the group's level back onto its own grade.
    public const double LevelEase = 15.0;

    /// How far a base plate reaches from its rail, out from the track and in past its guard rail.
    private const double SlabOut = 0.2, SlabIn = 0.3;

    /// The steepest crossing whose other track's rails are carried on plates on the through track's ties rather than on base plates (its sine).
    private const double SlabFrom = 0.87;

    /// How far past a rail's middle a plate on a tie reaches (one by itself, and a long one), and how far a casting's arms run on along each
    /// rail past its middle block. How deep the flangeways are over their floors (Turnouts.cs's), and where a casting's underside is over the
    /// rails' feet; how far to the side its arms fill, a hair inside the rails' heads; how far apart the fillers' bolts are. (By eye, but for the
    /// flangeways' depth: no published sizes found.)
    private const double PlateHalf = 0.178, PlateEdge = 0.16, Arm = 0.40, FloorUp = TrackMesh.RailHigh - 0.0495, UnderUp = 0.030, ArmHalf = 0.0362, BoltsApart = 0.55;

    /// A base plate's top: a hair under the rails' seat, so a plate of the through track's own ties under it shows where they
    /// overlap, not the two flickering.
    private const float CastTop = RailFoot - 0.003f;

    /// The shortest a tie's cut to.
    private const double ShortTie = 0.7;

    /// Half a tie's width (along its track).
    private const double TieHalfWidth = 0.115;

    /// How far the pad's top stands over the beds' tops it covers (so it's what's seen there).
    private const float PadLift = 0.006f;

    /// A track's way and its middle a distance along it (straight on past its ends), and its height there.
    private static ((double X, double Z) At, (double X, double Z) Way, double Height) On(List<Trackbed.Piece> track, double s)
    {
        var start = 0.0;
        for (var k = 0; k < track.Count; k++)
        {
            var piece = track[k];
            var length = Math.Max(piece.Part.Length, 1e-9);
            if (s > start + length && k < track.Count - 1)
            {
                start += length;
                continue;
            }

            var t = (s - start) / length;
            var held = Math.Clamp(t, 0.0, 1.0);
            var (at, way) = (piece.Part.At(held), piece.Part.DirectionAt(held));
            var past = (t - held) * length;
            return ((at.X + way.X * past, at.Z + way.Z * past), way, piece.HeightAt(held));
        }

        return (default, (1.0, 0.0), 0.0);
    }

    private static (double X, double Z) Right((double X, double Z) way) => (-way.Z, way.X);

    /// A place off a track to its right, so far along it.
    private static (double X, double Z) Beside(List<Trackbed.Piece> track, double s, double off)
    {
        var (at, way, _) = On(track, s);
        var right = Right(way);
        return (at.X + right.X * off, at.Z + right.Z * off);
    }

    /// How far a place is off a track (to its right), and where along it it's square across from (looked for from s).
    private static double Off(List<Trackbed.Piece> track, (double X, double Z) p, ref double s)
    {
        for (var k = 0; k < 4; k++)
        {
            var (at, way, _) = On(track, s);
            s += (p.X - at.X) * way.X + (p.Z - at.Z) * way.Z;
        }

        var (there, d, _) = On(track, s);
        var r = Right(d);
        return (p.X - there.X) * r.X + (p.Z - there.Z) * r.Z;
    }

    /// Where along one track, so far off it, the other's so far off it (looked for from where each is given): how far along each.
    private static (double S, double T) Meet(List<Trackbed.Piece> track, double off, List<Trackbed.Piece> other, double otherOff, double s, double t)
    {
        for (var k = 0; k < 8; k++)
        {
            var error = Off(other, Beside(track, s, off), ref t) - otherOff;
            var slope = Dot(On(track, s).Way, Right(On(other, t).Way));
            if (Math.Abs(slope) < 0.05)
                slope = Math.Sign(slope + 1e-9) * 0.05;
            s -= error / slope;
        }

        return (s, t);
    }

    /// How far to the right of a track, square across from it so far along, the other's so far off it.
    private static double Across(List<Trackbed.Piece> track, double s, List<Trackbed.Piece> other, double otherOff, double t)
    {
        var y = 0.0;
        var r = Right(On(track, s).Way);
        for (var k = 0; k < 6; k++)
        {
            var error = Off(other, Beside(track, s, y), ref t) - otherOff;
            var slope = Dot(r, Right(On(other, t).Way));
            if (Math.Abs(slope) < 0.05)
                slope = Math.Sign(slope + 1e-9) * 0.05;
            y -= error / slope;
        }

        return y;
    }

    private static double Dot((double X, double Z) a, (double X, double Z) b) => a.X * b.X + a.Z * b.Z;

    /// How far along a track its bed's texture is so far along it (as TrackMesh draws it: by its grade run, scaled to its ties' spacing).
    private static double BedAlong(List<Trackbed.Piece> track, double s)
    {
        var start = 0.0;
        for (var k = 0; k < track.Count; k++)
        {
            var piece = track[k];
            var length = Math.Max(piece.Part.Length, 1e-9);
            if (s > start + length && k < track.Count - 1)
            {
                start += length;
                continue;
            }

            var run = piece.Profile.Run.Length;
            var scale = TieSpacing / (run / Math.Max(1.0, Math.Round(run / TieSpacing)));
            return (piece.Profile.S0 + (piece.Profile.S1 - piece.Profile.S0) * ((s - start) / length)) * scale;
        }

        return s;
    }

    /// Where a track's own ties are, along it (as TrackMesh lays them: evenly through each grade run).
    private static List<double> TieSlots(List<Trackbed.Piece> track)
    {
        var slots = new List<double>();
        var start = 0.0;
        foreach (var piece in track)
        {
            var run = piece.Profile.Run.Length;
            var spacing = run / Math.Max(1.0, Math.Round(run / TieSpacing));
            var (s0, s1) = (piece.Profile.S0, piece.Profile.S1);
            var (first, last) = ((int)Math.Ceiling(Math.Min(s0, s1) / spacing - 0.5), (int)Math.Floor(Math.Max(s0, s1) / spacing - 0.5));
            for (var k = first; k <= last; k++)
            {
                var t = ((k + 0.5) * spacing - s0) / (s1 - s0);
                if (t >= 0.0 && t < 1.0)
                    slots.Add(start + t * piece.Part.Length);
            }

            start += piece.Part.Length;
        }

        slots.Sort();
        return slots;
    }

    /// Stretches along each track run together where they overlap or come within a gap of one another.
    private static List<(int Track, double From, double To)> Merged(IEnumerable<(int Track, double From, double To)> stretches, double gap)
    {
        var merged = new List<(int, double, double)>();
        foreach (var group in stretches.GroupBy(s => s.Track))
        {
            (double From, double To)? run = null;
            foreach (var (_, from, to) in group.OrderBy(s => s.From))
            {
                if (run is { } r && from <= r.To + gap)
                    run = (r.From, Math.Max(r.To, to));
                else
                {
                    if (run is { } done)
                        merged.Add((group.Key, done.From, done.To));
                    run = (from, to);
                }
            }

            if (run is { } last)
                merged.Add((group.Key, last.From, last.To));
        }

        return merged;
    }

    /// What a group lays in place of its tracks' own.
    public static DiamondLayout Layout(DiamondPlan plan)
    {
        var counts = new int[plan.Tracks.Count];
        foreach (var (a, b, _, _) in plan.Crossings)
            (counts[a], counts[b]) = (counts[a] + 1, counts[b] + 1);

        var rails = new List<(int, double, double)>();
        var ties = new List<(int, double, double)>();
        var timbers = new Dictionary<(int Track, double S), (double Low, double High)>();
        var slots = new Dictionary<int, List<double>>();
        var crossings = new List<(int, int, double, double, (double, double)?)>();
        foreach (var (a, b, sa, sb) in plan.Crossings)
        {
            var (ta, tb) = (plan.Tracks[a], plan.Tracks[b]);
            var (wa, wb) = (On(ta, sa).Way, On(tb, sb).Way);
            var sin = Math.Max(Math.Abs(wa.X * wb.Z - wa.Z * wb.X), 0.05);
            var cos = Math.Abs(Dot(wa, wb));

            // (Each track's rails, from before its first rail crossing to past its last.)
            foreach (var (x, y, sx, sy) in (ReadOnlySpan<(int, int, double, double)>)[(a, b, sa, sb), (b, a, sb, sa)])
            {
                var (low, high) = (double.MaxValue, double.MinValue);
                foreach (var off in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                    foreach (var otherOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                    {
                        var (s, _) = Meet(plan.Tracks[x], off, plan.Tracks[y], otherOff, sx, sy);
                        (low, high) = (Math.Min(low, s), Math.Max(high, s));
                    }

                rails.Add((x, low - Tail, high + Tail));
            }

            // (The through track: the one crossed by the most. The other's ties stop where any part of one would reach under the through
            // track's (their half length, and as far again across it as a tie of the other's leans, and its half width); the through
            // track's ties lengthened out under the other's rails where they lie past a tie's end, as far as that.)
            var (t, o, st, so) = counts[b] > counts[a] ? (b, a, sb, sa) : (a, b, sa, sb);
            var (track, other) = (plan.Tracks[t], plan.Tracks[o]);
            var reach = TieLength * 0.5 * (1.0 + cos) + TieHalfWidth * sin;
            var (outFrom, outTo) = (so - reach / sin, so + reach / sin);
            ties.Add((o, outFrom, outTo));
            if (!slots.TryGetValue(t, out var own))
                slots[t] = own = TieSlots(track);
            if (!slots.TryGetValue(o, out var others))
                slots[o] = others = TieSlots(other);

            // (As far out as the other's rails lie off the through track up to its first ties kept either side, and a plate's half width.)
            var kept = others.Where(x => x < outFrom || x > outTo).ToList();
            var resume = new[] { kept.Where(x => x < outFrom).DefaultIfEmpty(outFrom).Max(), kept.Where(x => x > outTo).DefaultIfEmpty(outTo).Min() };
            var carry = resume.Max(x => Math.Abs(x - so)) * sin + RailCentre * cos + 0.2;
            crossings.Add((t, o, st, so, sin >= SlabFrom ? (resume[0] + TieHalfWidth, resume[1] - TieHalfWidth) : null));
            // (Only where the crossing's shallow: where it's steep the other's rails are on slabs. Only to where the other's rails lie
            // between its last tie kept before and its first after: past those its own ties carry them.)
            if (sin >= SlabFrom)
                continue;
            // (Every one of the through track's ties its rails cross, lengthened or not: the group lays those itself, plates and all.)
            var span = (carry + RailCentre) / sin + TieLength;
            foreach (var s in own.Where(s => Math.Abs(s - st) <= span))
            {
                var ((low, high), crossed) = ((-TieLength * 0.5, TieLength * 0.5), false);
                foreach (var otherOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var y = Across(track, s, other, otherOff, so);
                    crossed |= Math.Abs(y) <= TieLength * 0.5;
                    var u = so;
                    Off(other, Beside(track, s, y), ref u);
                    if (Math.Abs(y) <= carry && u > resume[0] && u < resume[1])
                        (low, high) = (Math.Min(low, y - 0.35), Math.Max(high, y + 0.35));
                }

                if (crossed || low < -TieLength * 0.5 || high > TieLength * 0.5)
                    timbers[(t, s)] = timbers.TryGetValue((t, s), out var was) ? (Math.Min(was.Low, low), Math.Max(was.High, high)) : (low, high);
            }
        }

        // (And every other tie of each track's where its own rails are left out, but for those left out by the crossings: TrackMesh leaves a
        // track's ties out wherever its rails are.)
        var mergedRails = Merged(rails, JoinGap);
        foreach (var (x, from, to) in mergedRails)
        {
            if (!slots.TryGetValue(x, out var own))
                slots[x] = own = TieSlots(plan.Tracks[x]);
            foreach (var s in own.Where(s => s >= from && s <= to && !ties.Exists(o => o.Item1 == x && s >= o.Item2 && s <= o.Item3)))
                timbers.TryAdd((x, s), (-TieLength * 0.5, TieLength * 0.5));
        }

        // (A lengthened tie no longer than up to another track's own there: that holds the rails past it.)
        foreach (var ((x, s), (low, high)) in timbers.Where(k => k.Value.Low < -TieLength * 0.5 - 1e-6 || k.Value.High > TieLength * 0.5 + 1e-6).ToList())
        {
            var (at, way, _) = On(plan.Tracks[x], s);
            var near = new List<((double X, double Z) At, (double X, double Z) Way)>();
            foreach (var (y, own) in slots.Where(k => k.Key != x))
                foreach (var u in own)
                    if (!ties.Exists(o => o.Item1 == y && u >= o.Item2 && u <= o.Item3) && On(plan.Tracks[y], u) is var there && Math.Abs(there.At.X - at.X) + Math.Abs(there.At.Z - at.Z) < 12.0)
                        near.Add((there.At, there.Way));
            bool Met(double off) => near.Exists(k =>
            {
                foreach (var side in (ReadOnlySpan<double>)[-TieHalfWidth, 0.0, TieHalfWidth])
                {
                    var d = (X: at.X - way.Z * off + way.X * side - k.At.X, Z: at.Z + way.X * off + way.Z * side - k.At.Z);
                    if (Math.Abs(Dot(d, k.Way)) < TieHalfWidth + 0.03 && Math.Abs(Dot(d, Right(k.Way))) < TieLength * 0.5 + 0.03)
                        return true;
                }

                return false;
            });
            double Until(double to)
            {
                var off = Math.Sign(to) * TieLength * 0.5;
                while (Math.Abs(off) < Math.Abs(to) && !Met(off + Math.Sign(to) * 0.03))
                    off += Math.Sign(to) * 0.03;
                return Math.Abs(off) < Math.Abs(to) ? off : to;
            }

            timbers[(x, s)] = (low < -TieLength * 0.5 ? Until(low) : low, high > TieLength * 0.5 ? Until(high) : high);
        }

        // (Where a track's own ties stop at another's, each cut short instead if enough of it's clear of the others' to stand a rail on: so a
        // slanting crossing's corners aren't left bare. Its ends held off them, and off those of any other track there.)
        var kept_ = ties.ToList();
        var standing = new List<((double X, double Z) At, (double X, double Z) Way, double Low, double High)>();
        foreach (var (x, own) in slots)
            foreach (var s in own)
                if (timbers.TryGetValue((x, s), out var size) || !kept_.Exists(o => o.Item1 == x && s >= o.Item2 && s <= o.Item3))
                    standing.Add((On(plan.Tracks[x], s).At, On(plan.Tracks[x], s).Way, size.High > size.Low ? size.Low : -TieLength * 0.5, size.High > size.Low ? size.High : TieLength * 0.5));
        foreach (var (x, from, to) in kept_)
            foreach (var s in slots[x].Where(s => s >= from && s <= to && !timbers.ContainsKey((x, s))).ToList())
            {
                var (at, way, _) = On(plan.Tracks[x], s);
                var near = standing.Where(k => (k.At.X - at.X) * (k.At.X - at.X) + (k.At.Z - at.Z) * (k.At.Z - at.Z) < 36.0).ToList();
                bool Clear(double off) => !near.Exists(k =>
                {
                    foreach (var side in (ReadOnlySpan<double>)[-TieHalfWidth, 0.0, TieHalfWidth])
                    {
                        var d = (X: at.X - way.Z * off + way.X * side - k.At.X, Z: at.Z + way.X * off + way.Z * side - k.At.Z);
                        if (Math.Abs(Dot(d, k.Way)) < TieHalfWidth + 0.03 && Dot(d, Right(k.Way)) is var across && across > k.Low - 0.03 && across < k.High + 0.03)
                            return true;
                    }

                    return false;
                });
                var (best, start) = ((Low: 0.0, High: 0.0), double.NaN);
                const double Step = 0.04;
                for (var off = -TieLength * 0.5; off <= TieLength * 0.5 + Step; off += Step)
                {
                    var clear = off <= TieLength * 0.5 + 1e-6 && Clear(off);
                    if (clear && double.IsNaN(start))
                        start = off;
                    if (!clear && !double.IsNaN(start))
                    {
                        if (off - Step - start > best.High - best.Low)
                            best = (start, off - Step);
                        start = double.NaN;
                    }
                }

                if (best.High - best.Low < ShortTie || !(best.Low < RailCentre - 0.2 && best.High > RailCentre + 0.2 || best.Low < -RailCentre - 0.2 && best.High > -RailCentre + 0.2))
                    continue;
                timbers[(x, s)] = best;
                standing.Add((at, way, best.Low, best.High));
            }

        // (Each in place of the track's own there.)
        var laid = timbers.Select(k => (k.Key.Track, k.Key.S, k.Value.Low, k.Value.High)).OrderBy(k => k.Track).ThenBy(k => k.S).ToList();
        ties.AddRange(laid.Select(k => (k.Track, k.S - 0.05, k.S + 0.05)));

        var mergedTies = Merged(ties, 0.0);
        var level = Merged(mergedRails.Concat(mergedTies).Select(r => (r.Track, r.From - 0.5, r.To + 0.5)), 0.0);
        return new DiamondLayout(mergedRails, mergedTies, laid, level, crossings);
    }

    /// A diamond group's own track added to a tile's (its corner's place in the route's metres).
    public static void Build(DiamondPlan plan, double x0, double z0, List<TrackVertex> vertices, List<uint> indices, List<TieInstance> timbers,
        List<TieInstance> plates, float ballastSeed, List<TieInstance>? fittings = null)
    {
        var layout = Layout(plan);
        float3 Local((double X, double Z) p, double y) => new((float)(p.X - x0), (float)y, (float)(p.Z - z0));
        static float3 Side((double X, double Z) way) => new((float)-way.Z, 0f, (float)way.X);

        // Where every two rails cross (each crossing's four), for its casting.
        var corners = new List<(int A, int B, double SA, double SB, double OffA, double OffB, (double X, double Z) At)>();
        foreach (var (a, b, sa, sb) in plan.Crossings)
            foreach (var offA in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                foreach (var offB in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var (s, t) = Meet(plan.Tracks[a], offA, plan.Tracks[b], offB, sa, sb);
                    corners.Add((a, b, s, t, offA, offB, Beside(plan.Tracks[a], s, offA)));
                }

        // A bolt, a pair of spikes or a block (TrackMesh.Fittings), at a rail's foot, out to one side of it (+1: its right).
        void Fitting(float shape, float3 at, (double X, double Z) way, int side) =>
            fittings?.Add(TieInstance.At(at, side < 0 ? way : (-way.X, -way.Z)) with { Shape = shape });

        // A solid along a track from one distance to another, from so far off it to so far, from so high over the rails' feet to so high.
        void Along(List<Trackbed.Piece> track, double from, double to, double off0, double off1, double under, double top)
        {
            if (to - from < 0.02)
                return;
            var steps = Math.Max(1, (int)Math.Ceiling((to - from) / 1.0));
            var rings = new List<float3[]>();
            for (var k = 0; k <= steps; k++)
            {
                var (p, way, height) = On(track, from + (to - from) * k / steps);
                var (at, side) = (Local(p, height + RailFoot), Side(way));
                float3 Corner(double off, double up) => at + side * (float)off + new float3(0f, (float)up, 0f);
                rings.Add([Corner(off0, under), Corner(off1, under), Corner(off1, top), Corner(off0, top)]);
            }

            TrackMesh.Loft(vertices, indices, rings, 2f);
        }

        // Each track's guard rails' straight stretches.
        var guarded = layout.Rails.ConvertAll(r => (r.Track, From: r.From + Tail - GuardTail, To: r.To - Tail + GuardTail));

        // Each track's rails over its stretches: its running rails, and its guard rails inside them, each cut where another track's
        // flangeways cross it.
        foreach (var (x, from, to) in layout.Rails)
        {
            var track = plan.Tracks[x];
            var crossing = plan.Crossings.Where(c => c.A == x || c.B == x).Select(c => c.A == x ? (Other: c.B, S: c.SA, T: c.SB) : (Other: c.A, S: c.SB, T: c.SA))
                .Where(c => c.S >= from - Tail && c.S <= to + Tail).ToList();

            // (The stretches along a rail of this track, so far off it, where it's cut for another's: always for its flangeways; a running
            // rail where the other's guard rail crosses it; and where two running rails or two guard rails cross, the later track's, so
            // only one runs through. Each with how its ends slant.)
            List<(double From, double To, float Slant)> Cuts(double off, bool guard)
            {
                var cuts = new List<(double, double, float)>();
                const double Gauge = RailCentre - HeadHalf;
                foreach (var (o, s, t) in crossing)
                {
                    var bands = new List<(double, double)> { (Gauge - Flangeway, Gauge) };
                    if (!guard || x > o)
                        bands.Add((RailCentre - Guard - HeadHalf, RailCentre - Guard + HeadHalf));
                    if (!guard && x > o)
                        bands.Add((RailCentre - HeadHalf, RailCentre + HeadHalf));
                    foreach (var (lo, hi) in bands.SelectMany(b => new[] { b, (-b.Item2, -b.Item1) }))
                    {
                        var (s1, t1) = Meet(track, off, plan.Tracks[o], lo, s, t);
                        var (s2, _) = Meet(track, off, plan.Tracks[o], hi, s, t);
                        // (Its ends along the other's rail: so far along for every metre across, to the right.)
                        var (way, otherWay) = (On(track, s1).Way, On(plan.Tracks[o], t1).Way);
                        var across = Right(otherWay);
                        var slant = (float)(-Dot(Right(way), across) / (Math.Abs(Dot(way, across)) < 0.05 ? 0.05 * Math.Sign(Dot(way, across) + 1e-9) : Dot(way, across)));
                        cuts.Add((Math.Min(s1, s2), Math.Max(s1, s2), slant));
                    }
                }

                return [.. cuts.OrderBy(c => c.Item1)];
            }

            // (Whether the track bends over a stretch: else its rails need sections only at their ends and where they flare.)
            bool Bends(double s0, double s1)
            {
                var (a, b) = (On(track, s0).Way, On(track, s1).Way);
                return Math.Abs(a.X * b.Z - a.Z * b.X) > 1e-4;
            }

            // (A rail along the track from one distance to another, so far off it (flared in at its ends), its ends slanted: sections
            // at its ends, where it starts and stops flaring, and every metre where the track bends.)
            void Rail(double s0, double s1, Func<double, double> off, float slant0, float slant1, double[] breaks, bool guard)
            {
                if (s1 - s0 < 0.02)
                    return;
                var at = new List<double> { s0, s1 };
                at.AddRange(breaks.Where(b => b > s0 + 0.01 && b < s1 - 0.01));
                if (Bends(s0, s1))
                    at.AddRange(Enumerable.Range(1, (int)Math.Ceiling(s1 - s0) - 1).Select(k => s0 + k * (s1 - s0) / Math.Ceiling(s1 - s0)));
                var rings = new List<(float3 Centre, float3 Side, float Along, float Scale, float Shift, float Low)>();
                foreach (var s in at.Order())
                {
                    var (p, way, height) = On(track, s);
                    var side = Side(way);
                    rings.Add((Local(p, height + RailFoot) + side * (float)off(s), side, (float)s, 1f, 0f, 1f));
                }

                // (A guard rail's top's dull: the wheels don't run on it.)
                TrackMesh.ExtrudeRail(vertices, indices, rings, slant0, slant1, guard ? [.. rings.Select(_ => 0.08f)] : null);
            }

            // (What's left of a stretch outside the cuts, each piece with its ends' slants: none where it's the stretch's own end.)
            void Pieces(double s0, double s1, double off, bool guard, Func<double, double> lateral, double[] breaks)
            {
                var (at, slant) = (s0, 0f);
                foreach (var (cut0, cut1, cutSlant) in Cuts(off, guard))
                {
                    if (cut1 <= at || cut0 >= s1)
                        continue;
                    Rail(at, Math.Min(cut0, s1), lateral, slant, cutSlant, breaks, guard);
                    (at, slant) = (Math.Max(at, cut1), cutSlant);
                }

                Rail(at, s1, lateral, slant, 0f, breaks, guard);
            }

            var (guardFrom, guardTo) = (from + Tail - GuardTail, to - Tail + GuardTail);
            foreach (var sign in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var off = sign * RailCentre;
                Pieces(from, to, off, false, _ => off, []);
                var guard = off - sign * Guard;
                double Flared(double s) => guard - sign * FlareIn * Math.Clamp(Math.Max(guardFrom - s, s - guardTo) / Flare, 0.0, 1.0);
                Pieces(guardFrom - Flare, guardTo + Flare, guard, true, Flared, [guardFrom, guardTo]);

                // (The filler between the two, up to the flangeway's floor (a hair under the castings'), and the bolts through it all, clear of the
                // castings' own.)
                Along(track, guardFrom, guardTo, off - sign * 0.006, guard + sign * 0.006, UnderUp, FloorUp - 0.001);
                var crossed = corners.Where(c => c.A == x && c.OffA == off || c.B == x && c.OffB == off).Select(c => c.A == x ? c.SA : c.SB).ToList();
                var bolts = Math.Max(1, (int)Math.Round((guardTo - guardFrom - 0.2) / BoltsApart));
                for (var k = 0; k <= bolts; k++)
                {
                    var s = guardFrom + 0.1 + (guardTo - guardFrom - 0.2) * k / bolts;
                    if (crossed.Exists(c => Math.Abs(c - s) < Arm + 0.35))
                        continue;
                    var (p, way, height) = On(track, s);
                    Fitting(-4f, Local(p, height + RailFoot) + Side(way) * (float)off, way, (int)sign);
                }
            }
        }

        // Where two rails cross, a casting: a block under them and their guard rails, up to the flangeways' floor; and its arms on along each rail,
        // solid from the webs out to just inside the heads on both outer sides, bolted through.
        foreach (var (a, b, sa, sb, offA, offB, _) in corners)
        {
            var (ta, tb) = (plan.Tracks[a], plan.Tracks[b]);
            var (signA, signB) = (Math.Sign(offA), Math.Sign(offB));
            var (wa, wb) = (On(ta, sa).Way, On(tb, sb).Way);
            var sin = Math.Max(Math.Abs(wa.X * wb.Z - wa.Z * wb.X), 0.1);
            var level_ = On(ta, sa).Height + RailFoot;
            float3[] Ring(double up) => [.. ((ReadOnlySpan<(double, double)>)[(ArmHalf, ArmHalf), (-Guard - ArmHalf, ArmHalf), (-Guard - ArmHalf, -Guard - ArmHalf), (ArmHalf, -Guard - ArmHalf)]).ToArray()
                .Select(c => Local(Beside(ta, Meet(ta, offA + signA * c.Item1, tb, offB + signB * c.Item2, sa, sb).S, offA + signA * c.Item1), level_ + up))];
            TrackMesh.Loft(vertices, indices, [Ring(UnderUp), Ring(FloorUp)], TurnoutMesh.CastSteel);
            foreach (var (track, s, off, sign, x) in (ReadOnlySpan<(List<Trackbed.Piece>, double, double, int, int)>)[(ta, sa, offA, signA, a), (tb, sb, offB, signB, b)])
            {
                var (_, from, to) = guarded.Find(g => g.Track == x && s >= g.From && s <= g.To);
                var reach = (Guard + ArmHalf) / sin + Arm;
                var (s0, s1) = (Math.Max(s - reach, from), Math.Min(s + reach, to));
                // (Each stopped either side of the other track's flangeway: nothing over its floor there.)
                var (other, otherOff, otherSign, near) = x == a ? (tb, offB, signB, sb) : (ta, offA, signA, sa);
                foreach (var (in_, out_) in (ReadOnlySpan<(double, double)>)[(off, off + sign * ArmHalf), (off - sign * Guard, off - sign * (Guard + ArmHalf))])
                {
                    var (low, high) = (double.MaxValue, double.MinValue);
                    foreach (var mine in (ReadOnlySpan<double>)[in_, out_])
                        foreach (var its in (ReadOnlySpan<double>)[otherOff - otherSign * HeadHalf, otherOff - otherSign * (HeadHalf + Flangeway)])
                        {
                            var at = Meet(track, mine, other, its, s, near).S;
                            (low, high) = (Math.Min(low, at - 0.002), Math.Max(high, at + 0.002));
                        }

                    Along(track, s0, Math.Min(low, s1), in_, out_, UnderUp - 0.004, 0.150);
                    Along(track, Math.Max(high, s0), s1, in_, out_, UnderUp - 0.004, 0.150);
                }

                foreach (var d in (ReadOnlySpan<double>)[-reach + 0.08, -reach + 0.27, reach - 0.27, reach - 0.08])
                    if (s + d > s0 && s + d < s1)
                    {
                        var (p, way, height) = On(track, s + d);
                        Fitting(-1f, Local(p, height + RailFoot) + Side(way) * (float)(off + sign * 0.026), way, sign);
                    }
            }
        }

        // Under the other track's rails where a crossing's steep, a base plate each, from its last tie before to its first after, its top the
        // rails' seat (a hair under).
        var level = On(plan.Tracks[plan.Crossings[0].A], plan.Crossings[0].SA).Height;
        var slabbed = new List<(int Other, int Sign, double From, double To, double Near)>();
        foreach (var (t, o, st, so, slabs) in layout.Crossings)
        {
            if (slabs is not var (from, to))
                continue;
            foreach (var sign in (ReadOnlySpan<int>)[-1, 1])
            {
                Slab(vertices, indices, [.. ((ReadOnlySpan<(double, double)>)[(SlabOut, from), (-SlabIn, from), (-SlabIn, to), (SlabOut, to)]).ToArray()
                    .Select(c => Local(Beside(plan.Tracks[o], c.Item2, sign * (RailCentre + c.Item1)), level + CastTop))], CastTop - TieTop);
                slabbed.Add((o, sign, from, to, so));
            }
        }

        // Where the tracks' beds' tops overlap, a pad a hair above them (so it's what's seen there, not the two flickering), textured as they are
        // (by the world), its dirt by how far each place is from the nearest of the tracks: so it runs on into each bed at its edges.
        foreach (var (t, o, st, so, _) in layout.Crossings)
        {
            var (through, other) = (plan.Tracks[t], plan.Tracks[o]);
            var shoulder = (double)TrackMesh.Shoulder;
            const int Cells = 12;
            var first = (uint)vertices.Count;
            for (var i = 0; i <= Cells; i++)
                for (var k = 0; k <= Cells; k++)
                {
                    var (a, b) = ((2.0 * i / Cells - 1.0) * shoulder, (2.0 * k / Cells - 1.0) * shoulder);
                    var (s, _) = Meet(through, a, other, b, st, so);
                    var p = Beside(through, s, a);
                    // (Let down to them at its edges.)
                    var lift = i is 0 or Cells || k is 0 or Cells ? -0.002f : PadLift;
                    vertices.Add(new TrackVertex(Local(p, level + TrackMesh.Crib + lift), new float3(0f, 1f, 0f),
                        new float2((float)BedAlong(through, s), (float)Math.Min(Math.Abs(a), Math.Abs(b))), new float2(0f, ballastSeed)));
                }

            for (var i = 0; i < Cells; i++)
                for (var k = 0; k < Cells; k++)
                {
                    var c = first + (uint)(i * (Cells + 1) + k);
                    TrackMesh.QuadOut(vertices, indices, c, c + 1, c + Cells + 2, c + Cells + 1);
                }
        }

        // The group's own ties, and on each a plate under every rail that stands on it, square to its rail: or one long one under those too close for
        // one each (a rail and its guard rail; two tracks' where they come together), spiked outside its outermost. None where a base plate is.
        foreach (var (t, s, low, high) in layout.Timbers)
        {
            var track = plan.Tracks[t];
            var (at, way, height) = On(track, s);
            var top = Local(at, height + TieTop);
            timbers.Add(TieInstance.At(top + Side(way) * (float)((low + high) * 0.5), way, (float)((high - low) / TieLength)));

            // (Each rail on it: how far across it reaches from and to, its outermost rails there, which way they run and whether one plate does.)
            var on = new List<(double From, double To, double First, double Last, (double X, double Z) FirstWay, (double X, double Z) LastWay, bool Plain)>();
            void Stand(int x, double off, Func<double, double> acrossAt, double u, (double X, double Z) railWay)
            {
                var sign = Math.Sign(off);
                var guard = guarded.Exists(g => g.Track == x && u >= g.From && u <= g.To);
                var (rail, last) = (acrossAt(off), acrossAt(guard ? off - sign * Guard : off));
                var (a, b) = guard ? (acrossAt(off + sign * PlateEdge), acrossAt(off - sign * (Guard + PlateEdge))) : (acrossAt(off - PlateHalf), acrossAt(off + PlateHalf));
                if (Math.Min(rail, last) < low + 0.08 || Math.Max(rail, last) > high - 0.08)
                    return;
                on.Add((Math.Max(Math.Min(a, b), low + 0.02), Math.Min(Math.Max(a, b), high - 0.02), Math.Min(rail, last), Math.Max(rail, last), railWay, railWay, !guard));
            }

            foreach (var off in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
            {
                var p = Beside(track, s, off);
                if (!slabbed.Exists(b =>
                {
                    var u = b.Near;
                    var y = (Off(plan.Tracks[b.Other], p, ref u) - b.Sign * RailCentre) * b.Sign;
                    return u > b.From - 0.1 && u < b.To + 0.1 && y < SlabOut + 0.1 && y > -SlabIn - 0.1;
                }))
                    Stand(t, off, y => y, s, way);
            }

            foreach (var (through, o, st, so, slabs) in layout.Crossings)
            {
                if (through != t || slabs is not null)
                    continue;
                var other = plan.Tracks[o];
                foreach (var off in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var y = Across(track, s, other, off, so);
                    if (Math.Abs(y) > 20.0)
                        continue;
                    var u = so;
                    Off(other, Beside(track, s, y), ref u);
                    var railWay = On(other, u).Way;
                    Stand(o, off, e => Across(track, s, other, e, u), u, Dot(railWay, way) < 0.0 ? (-railWay.X, -railWay.Z) : railWay);
                }
            }

            on.Sort((a, b) => a.From.CompareTo(b.From));
            for (var k = 0; k < on.Count; k++)
            {
                var plate = on[k];
                for (; k + 1 < on.Count && on[k + 1].From < plate.To + 0.03; k++)
                    plate = (plate.From, Math.Max(plate.To, on[k + 1].To), Math.Min(plate.First, on[k + 1].First), Math.Max(plate.Last, on[k + 1].Last),
                        plate.First <= on[k + 1].First ? plate.FirstWay : on[k + 1].FirstWay, plate.Last >= on[k + 1].Last ? plate.LastWay : on[k + 1].LastWay, false);
                if (plate.Plain)
                {
                    plates.Add(TieInstance.At(top + Side(way) * (float)plate.First, plate.FirstWay));
                    continue;
                }

                TurnoutMesh.PlateOn(vertices, indices, top, way, (float)plate.From, (float)plate.To, TrackMesh.Hash((int)Math.Round((at.X + plate.From) * 41.0) * 73856093 ^ (int)Math.Round(at.Z * 41.0) * 19349663));
                Fitting(-2f, top + Side(way) * (float)plate.First, plate.FirstWay, -1);
                Fitting(-2f, top + Side(way) * (float)plate.Last, plate.LastWay, 1);
            }
        }
    }

    /// A flat slab: its top's corners (in order round it), its sides down so far; textured as the plates are, by where each corner is.
    private static void Slab(List<TrackVertex> vertices, List<uint> indices, float3[] top, float depth)
    {
        var material = new float2(2f, 0.5f);
        var middle = (top[0] + top[1] + top[2] + top[3]) * 0.25f;
        void Face(float3 a, float3 b, float3 c, float3 d)
        {
            var (u, v) = (b - a, d - a);
            var n = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            var length = MathF.Max(MathF.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z), 1e-6f);
            n *= 1f / length;
            var centre = (a + b + c + d) * 0.25f;
            var outward = centre - middle + new float3(0f, depth * 0.5f, 0f);
            if (n.X * outward.X + n.Y * outward.Y + n.Z * outward.Z < 0f)
                (n, b, d) = (n * -1f, d, b);
            var first = (uint)vertices.Count;
            foreach (var p in (ReadOnlySpan<float3>)[a, b, c, d])
                vertices.Add(new TrackVertex(p, n, TrackMesh.BoxUv(p, n), material));
            TrackMesh.Quad(vertices, indices, first, first + 1, first + 2, first + 3);
        }

        var down = new float3(0f, -depth, 0f);
        Face(top[0], top[1], top[2], top[3]);
        for (var k = 0; k < 4; k++)
        {
            var (a, b) = (top[k], top[(k + 1) % 4]);
            Face(a, b, b + down, a + down);
        }
    }
}
