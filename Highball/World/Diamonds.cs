using Brutal.Numerics;

namespace Highball.World;

/// A diamond group to build (DiamondMesh): tracks crossing one another close together (one track over another, several side by side
/// over one, each crossing a TrackJunction of its own), built as one. Its tracks, each as pieces end to end turned to run the way its
/// distance runs (0 at its first piece's start), their heights as they're to lie (a group's tracks keep to one level through it); and
/// where they cross: which two, and how far along each.
public sealed record DiamondPlan(List<List<Trackbed.Piece>> Tracks, List<(int A, int B, double SA, double SB)> Crossings);

/// What a diamond group lays in place of its tracks' own, by distance along them: where each track's own rails are left out (the
/// group's laid instead, cut for the flangeways), where its own ties are (the through track's lengthened in their place, or, the other
/// track's, where they'd run into the through track's), each of the through track's ties lengthened (where, and how far it reaches either
/// side of its track, to its right), where each keeps to the group's level, and at each crossing which track runs through (and, where
/// it's steep, the stretch of the other's rails on slabs: from its last tie before to its first after).
public sealed record DiamondLayout(List<(int Track, double From, double To)> Rails, List<(int Track, double From, double To)> Ties,
    List<(int Track, double S, double Low, double High)> Timbers, List<(int Track, double From, double To)> Level,
    List<(int Through, int Other, double ST, double SO, (double From, double To)? Slabs)> Crossings);

/// A diamond group's own track, worked out from its tracks as they really run (curves and all), so it can't help but meet them, laid
/// as real diamonds are. At each crossing the track crossed by the most (one track over several side by side) runs through on its own
/// ties; the other's ties stop where they'd run into its, and the other's rails cross on the through track's ties: where a crossing's
/// steep (crossing the through track's ties too near their length to sit on them every tie's width), each on a cast slab from its last
/// tie before to its first after, and where it's shallow, on plates on the through track's ties, those lengthened out to carry its
/// rails as far as its own ties are left out. Each
/// track's rails run through the group with a flangeway cut where the other's wheels cross, its ends there slanted along the other's
/// rail, a guard rail inside each a flangeway off, flared at its ends; rails run on unbroken from one crossing to the next close by
/// along a track. A cast plate under each place two rails cross (where there's no slab). Its tracks' beds overlapping show as one, but
/// for where their tops lie flush, so a pad over that: flat, a hair above them.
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

    /// How far a cast plate reaches from where two rails cross, along each; how far a slab reaches either side of its rail.
    private const double Casting = 0.3, SlabHalf = 0.2;

    /// The steepest crossing whose other track's rails are carried on plates on the through track's ties rather than on slabs (its sine).
    private const double SlabFrom = 0.7;

    /// A casting's or slab's top: a hair under the rails' seat, so a plate of the through track's own ties under it shows where they
    /// overlap, not the two flickering.
    private const float CastTop = RailFoot - 0.003f;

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
            var span = (carry + RailCentre) / sin + TieLength;
            foreach (var s in own.Where(s => Math.Abs(s - st) <= span))
            {
                var (low, high) = (-TieLength * 0.5, TieLength * 0.5);
                foreach (var otherOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var y = Across(track, s, other, otherOff, so);
                    var u = so;
                    Off(other, Beside(track, s, y), ref u);
                    if (Math.Abs(y) <= carry && u > resume[0] && u < resume[1])
                        (low, high) = (Math.Min(low, y - 0.35), Math.Max(high, y + 0.35));
                }

                if (low < -TieLength * 0.5 || high > TieLength * 0.5)
                    timbers[(t, s)] = timbers.TryGetValue((t, s), out var was) ? (Math.Min(was.Low, low), Math.Max(was.High, high)) : (low, high);
            }
        }

        // (Each lengthened tie in place of the through track's own there.)
        var laid = timbers.Select(k => (k.Key.Track, k.Key.S, k.Value.Low, k.Value.High)).OrderBy(k => k.Track).ThenBy(k => k.S).ToList();
        ties.AddRange(laid.Select(k => (k.Track, k.S - 0.05, k.S + 0.05)));

        var mergedRails = Merged(rails, JoinGap);
        var mergedTies = Merged(ties, 0.0);
        var level = Merged(mergedRails.Concat(mergedTies).Select(r => (r.Track, r.From - 0.5, r.To + 0.5)), 0.0);
        return new DiamondLayout(mergedRails, mergedTies, laid, level, crossings);
    }

    /// A diamond group's own track added to a tile's (its corner's place in the route's metres).
    public static void Build(DiamondPlan plan, double x0, double z0, List<TrackVertex> vertices, List<uint> indices, List<TieInstance> timbers,
        List<TieInstance> plates, float ballastSeed)
    {
        var layout = Layout(plan);
        float3 Local((double X, double Z) p, double y) => new((float)(p.X - x0), (float)y, (float)(p.Z - z0));
        static float3 Side((double X, double Z) way) => new((float)-way.Z, 0f, (float)way.X);

        // Where every two rails cross (each crossing's four), for its cast plate and to keep plates off it.
        var corners = new List<(int A, int B, double SA, double SB, double OffA, double OffB, (double X, double Z) At)>();
        foreach (var (a, b, sa, sb) in plan.Crossings)
            foreach (var offA in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                foreach (var offB in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var (s, t) = Meet(plan.Tracks[a], offA, plan.Tracks[b], offB, sa, sb);
                    corners.Add((a, b, s, t, offA, offB, Beside(plan.Tracks[a], s, offA)));
                }

        bool NearCorner((double X, double Z) p) =>
            corners.Exists(c => (c.At.X - p.X) * (c.At.X - p.X) + (c.At.Z - p.Z) * (c.At.Z - p.Z) < (Casting + 0.12) * (Casting + 0.12));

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
            void Rail(double s0, double s1, Func<double, double> off, float slant0, float slant1, double[] breaks)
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

                TrackMesh.ExtrudeRail(vertices, indices, rings, slant0, slant1);
            }

            // (What's left of a stretch outside the cuts, each piece with its ends' slants: none where it's the stretch's own end.)
            void Pieces(double s0, double s1, double off, bool guard, Func<double, double> lateral, double[] breaks)
            {
                var (at, slant) = (s0, 0f);
                foreach (var (cut0, cut1, cutSlant) in Cuts(off, guard))
                {
                    if (cut1 <= at || cut0 >= s1)
                        continue;
                    Rail(at, Math.Min(cut0, s1), lateral, slant, cutSlant, breaks);
                    (at, slant) = (Math.Max(at, cut1), cutSlant);
                }

                Rail(at, s1, lateral, slant, 0f, breaks);
            }

            var (guardFrom, guardTo) = (from + Tail - GuardTail, to - Tail + GuardTail);
            foreach (var sign in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                var off = sign * RailCentre;
                Pieces(from, to, off, false, _ => off, []);
                var guard = off - sign * Guard;
                double Flared(double s) => guard - sign * FlareIn * Math.Clamp(Math.Max(guardFrom - s, s - guardTo) / Flare, 0.0, 1.0);
                Pieces(guardFrom - Flare, guardTo + Flare, guard, true, Flared, [guardFrom, guardTo]);
            }
        }

        // Under the other track's rails where a crossing's steep, a cast slab each, from its last tie before to its first after; else a
        // cast plate where each two rails cross. Their tops the rails' seat (a hair under).
        var level = On(plan.Tracks[plan.Crossings[0].A], plan.Crossings[0].SA).Height;
        var slabbed = new List<(int Other, double From, double To)>();
        foreach (var (t, o, st, so, slabs) in layout.Crossings)
        {
            var (through, other) = (plan.Tracks[t], plan.Tracks[o]);
            foreach (var otherOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
            {
                if (slabs is var (from, to))
                {
                    Slab(vertices, indices, [.. ((ReadOnlySpan<(double, double)>)[(-SlabHalf, from), (SlabHalf, from), (SlabHalf, to), (-SlabHalf, to)]).ToArray()
                        .Select(c => Local(Beside(other, c.Item2, otherOff + c.Item1), level + CastTop))], CastTop - TieTop);
                    slabbed.Add((o, from, to));
                    continue;
                }

                foreach (var throughOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var (s, u) = Meet(through, throughOff, other, otherOff, st, so);
                    (double X, double Z) Corner(double dt, double dO) => Beside(through, Meet(through, throughOff + dt, other, otherOff + dO, s, u).S, throughOff + dt);
                    Slab(vertices, indices, [.. ((ReadOnlySpan<(double, double)>)[(-1, -1), (1, -1), (1, 1), (-1, 1)]).ToArray()
                        .Select(c => Local(Corner(c.Item1 * Casting, c.Item2 * Casting), level + CastTop))], CastTop - TieTop);
                }
            }
        }

        // Where the tracks' beds' tops overlap, a pad a hair above them (so it's what's seen there, not the two flickering), textured
        // just as the through track's bed under it is, so it's seen as that bed.
        foreach (var (t, o, st, so, _) in layout.Crossings)
        {
            var (through, other) = (plan.Tracks[t], plan.Tracks[o]);
            var shoulder = (double)TrackMesh.Shoulder;
            var padCorners = ((ReadOnlySpan<(double, double)>)[(-1, -1), (1, -1), (1, 1), (-1, 1)]).ToArray().Select(c =>
            {
                var (s, _) = Meet(through, c.Item1 * shoulder, other, c.Item2 * shoulder, st, so);
                return (Place: Local(Beside(through, s, c.Item1 * shoulder), level), Uv: new float2((float)BedAlong(through, s), (float)(c.Item1 * shoulder)));
            }).ToArray();
            Pad(vertices, indices, padCorners, ballastSeed);
        }

        // The through track's ties lengthened, each in place of its own there.
        foreach (var (t, s, low, high) in layout.Timbers)
        {
            var (at, way, height) = On(plan.Tracks[t], s);
            timbers.Add(TieInstance.At(Local(at, height + TieTop) + Side(way) * (float)((low + high) * 0.5), way, (float)((high - low) / TieLength)));
        }

        // A plate under each of the other track's rails where it crosses a tie of the through track's, turned to its rail (not on a slab,
        // nor where a cast plate is): the through track's own ties' plates are their own.
        foreach (var (t, o, st, so, _) in layout.Crossings)
        {
            var (through, other) = (plan.Tracks[t], plan.Tracks[o]);
            var lengthened = layout.Timbers.Where(k => k.Track == t).ToDictionary(k => k.S, k => (k.Low, k.High));
            foreach (var s in TieSlots(through))
            {
                var (low, high) = lengthened.TryGetValue(s, out var extent) ? extent : (-TieLength * 0.5, TieLength * 0.5);
                foreach (var otherOff in (ReadOnlySpan<double>)[-RailCentre, RailCentre])
                {
                    var y = Across(through, s, other, otherOff, so);
                    if (y < low + 0.15 || y > high - 0.15)
                        continue;
                    var p = Beside(through, s, y);
                    var u = so;
                    Off(other, p, ref u);
                    if (NearCorner(p) || slabbed.Exists(c => c.Other == o && u >= c.From && u <= c.To))
                        continue;
                    plates.Add(TieInstance.At(Local(p, level + TieTop), On(other, u).Way));
                }
            }
        }
    }

    /// A crossing's pad of ballast: flat over four corners (in order round it, from the tile's corner, at the formation's height, each with
    /// where the ballast's texture is there), its top a hair over the beds' tops, a lip round it down to them.
    private static void Pad(List<TrackVertex> vertices, List<uint> indices, (float3 Place, float2 Uv)[] corners, float ballastSeed)
    {
        var material = new float2(0f, ballastSeed);
        var (top, lip) = ((float)TrackMesh.Crib + PadLift, PadLift);
        var middle = (corners[0].Place + corners[1].Place + corners[2].Place + corners[3].Place) * 0.25f;
        void Face((float3 P, float2 Uv) a, (float3 P, float2 Uv) b, (float3 P, float2 Uv) c, (float3 P, float2 Uv) d, float3 normal)
        {
            var first = (uint)vertices.Count;
            foreach (var (p, uv) in (ReadOnlySpan<(float3, float2)>)[a, b, c, d])
                vertices.Add(new TrackVertex(p, normal, uv, material));
            TrackMesh.Quad(vertices, indices, first, first + 1, first + 2, first + 3);
        }

        var up = new float3(0f, top, 0f);
        var raised = corners.Select(c => (P: c.Place + up, c.Uv)).ToArray();
        Face(raised[0], raised[1], raised[2], raised[3], new float3(0f, 1f, 0f));
        for (var k = 0; k < 4; k++)
        {
            var (a, b) = (raised[k].P, raised[(k + 1) % 4].P);
            var d = b - a;
            var normal = new float3(d.Z, 0f, -d.X);
            var length = MathF.Max(MathF.Sqrt(normal.X * normal.X + normal.Z * normal.Z), 1e-6f);
            normal *= 1f / length;
            var away = (a + b) * 0.5f - middle;
            if (normal.X * away.X + normal.Z * away.Z < 0f)
                normal *= -1f;
            var drop = new float3(0f, -lip, 0f);
            var (ua, ub) = (raised[k].Uv, raised[(k + 1) % 4].Uv);
            Face((a, ua), (b, ub), (b + drop, ub), (a + drop, ua), normal);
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
