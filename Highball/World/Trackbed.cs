namespace Highball.World;

/// Where the ground's shaped to carry the track, a sample a metre: how far it is from the nearest track's centreline (Distance), and the
/// height of the track's formation there (Level: the height of the segment's nodes, evenly between them), if it's within Trackbed.Reach
/// of any (On).
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
public struct TrackbedSample
{
    public float Level, Distance;
    public byte On;
}

/// The ground under the track: a formation (a flat top as wide as a single track's roadbed, 24 ft, each side of every track; between
/// tracks side by side it runs on across) at the height of the track's nodes, its sides sloping down to the ground below it on a fill
/// (1 in 2) or up to the ground above it in a cut (1 in 1.5) until they meet it, as far as Reach. Worked out from the track, a tile at
/// a time (Build: from the segments near it), kept with the tile's edits (TileEdits.Trackbed), and laid over the ground last (Apply),
/// against whatever ground's there as it's read, so the slopes always meet it. The formation's ground is dirt (DirtOf). A grade
/// crossing's road shapes it too (Road), as a formation of its own width: On 1 where a track's shaped it, 2 a road.
public static class Trackbed
{
    /// How far either side of a track's centreline its formation's flat (metres).
    public const double Formation = 3.66;

    /// How far either side of a track's middle a crossing's road leaves the ground to the track (its ties' half length and a little).
    public const double UnderTies = 1.4;

    /// How much a fill's side falls, and a cut's rises, a metre out.
    public const float FillSlope = 0.5f, CutSlope = 1f / 1.5f;

    /// How far from a track's centreline the ground's shaped at most (metres): a fill 20 m high, or a cut 27 m deep, meets the ground
    /// within it.
    public const double Reach = Formation + 40.0;

    /// A stretch of a piece a turnout lays its own track over (shares of the way along its part): its plain ties left out there, and
    /// its inner rail (the one to its right where Rail's positive, its left where it's negative; neither where it's nothing: only the
    /// ties, where a turnout's ties run on over it).
    public readonly record struct Clip(double From, double To, float Rail = 0f);

    /// A level a piece keeps to through a diamond (DiamondMesh), the tracks crossing there lying at one height: from one distance along
    /// it to another (metres from its start; either may be past its ends), easing back to its own grade over so far either side.
    public readonly record struct Level(double From, double To, double Y, double Ease);

    /// A segment's shape and its grade (TrackNetwork.ProfileOf): the formation's height along it. Where turnouts or diamonds lay their
    /// own track over it, the stretches clipped (Clips), its ballast let down where their beds are instead (Ballast: shares of the way
    /// along); where it's a turnout's reverse route, the straight route it keeps to the height of (Follows: a crossover's track two,
    /// one from each end); through a diamond, the level it keeps to (Levels); and the stretches a bridge carries it over (Bridged: shares
    /// of the way along), where the ground's left as it is.
    /// Its cant (TrackCant.Along), where it has any: inches at shares of the way along (plus: its right rail raised, as its part runs),
    /// evenly between (a spiral's ramps with its curvature, which is even along it; a curve's the same all along; a straight's runs off
    /// a curve's beyond it).
    public readonly record struct Piece(TrackPart Part, SegmentProfile Profile, Clip[]? Clips = null, (double From, double To)[]? Ballast = null,
        TurnoutFollow[]? Follows = null, Level[]? Levels = null, (double From, double To)[]? Bridged = null, (double T, double Inches)[]? Cant = null)
    {
        /// How far it's rolled a share t of the way along (radians; plus: its right side up): its cant over the rails' centres.
        public double RollAt(double t) => Cant is { } cant
            ? Math.Asin(Math.Clamp(InchesAt(cant, Math.Clamp(t, 0.0, 1.0)) * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0))
            : 0.0;

        private static double InchesAt((double T, double Inches)[] cant, double t)
        {
            for (var k = 1; k < cant.Length; k++)
                if (t <= cant[k].T || k == cant.Length - 1)
                {
                    var (a, b) = (cant[k - 1], cant[k]);
                    return b.T > a.T ? a.Inches + (b.Inches - a.Inches) * Math.Clamp((t - a.T) / (b.T - a.T), 0.0, 1.0) : b.Inches;
                }

            return cant[0].Inches;
        }

        /// The formation's height a share t of the way along its part: its own grade's; or, where it's a turnout's reverse route, the
        /// straight route's beside it through the turnout (both lie in one plane there), and through a diamond, the diamond's level,
        /// each eased back to its own after (the difference each makes added).
        public double HeightAt(double t)
        {
            var own = Profile.HeightAt(t);
            var height = own;
            foreach (var level in Levels ?? [])
            {
                var x = t * Part.Length;
                var w = Math.Clamp(Math.Max(Math.Max(level.From - x, x - level.To), 0.0) / Math.Max(level.Ease, 1e-6), 0.0, 1.0);
                height += (level.Y - own) * (1.0 - w * w * (3.0 - 2.0 * w));
            }

            foreach (var f in Follows ?? [])
            {
                var u = f.Start + (f.Turned ? 1.0 - t : t) * f.Length;
                var w = u <= f.Until ? 0.0 : u >= f.Own ? 1.0 : (u - f.Until) / (f.Own - f.Until);
                w = w * w * (3.0 - 2.0 * w);
                if (w >= 1.0)
                    continue;
                var (x, z) = Part.At(t);
                var along = (x - f.Points.X) * f.Way.X + (z - f.Points.Z) * f.Way.Z;
                height += (f.StraightAt(along) - own) * (1.0 - w);
            }

            return height;
        }
    }

    /// A turnout's reverse route keeping to the straight route's height (TurnoutMesh): its points and the way the straight runs from
    /// them, the straight's pieces from the points (each its grade along it and how long it is); where along the reverse route this
    /// piece starts and how long it is (and whether its part runs back toward the points); how far along the reverse route it keeps to
    /// the straight's height (Until), and by how far it's eased back to its own (Own).
    public sealed record TurnoutFollow((double X, double Z) Points, (double X, double Z) Way, (SegmentProfile Profile, double Length)[] Straight,
        double Start, double Length, bool Turned, double Until, double Own)
    {
        /// The straight's height so far along it from the points (its last piece's end past it).
        public double StraightAt(double along)
        {
            foreach (var (profile, length) in Straight)
            {
                if (along <= length)
                    return profile.HeightAt(Math.Clamp(along / Math.Max(length, 1e-9), 0.0, 1.0));
                along -= length;
            }

            return Straight.Length > 0 ? Straight[^1].Profile.HeightAt(1.0) : 0.0;
        }
    }

    /// A grade crossing's road (Crossings.RoadBed): its middle from one end to the other, the height the ground's shaped to under it
    /// at evenly spaced places along it (Heights, the first at Part's From, the last at its To), and how far either side of its middle
    /// that's flat (its half width and its shoulders). The ground's shaped to it as to a track's formation, its sides sloping to the
    /// ground past that; never under a track's ties.
    public sealed record Road(TrackPart Part, float[] Heights, double HalfWidth)
    {
        public double HeightAt(double t)
        {
            var x = Math.Clamp(t, 0.0, 1.0) * (Heights.Length - 1);
            var k = Math.Min((int)x, Heights.Length - 2);
            return Heights[k] + (Heights[k + 1] - Heights[k]) * (x - k);
        }
    }

    /// A paved surface (RoadArea) as the trackbed shapes the ground under it: its outline, each corner at the height the ground's shaped
    /// to there, its triangles, and how far past its edge the ground's flat (its shoulders). Flat under it and its shoulders, the ground
    /// sloping to meet it past them, as a road's.
    public sealed record Area((double X, double Y, double Z)[] Ring, List<(int A, int B, int C)> Triangles, double Shoulder);

    /// The ground's height at a sample shaped by the trackbed there: the formation's height on it; past it, the ground below a fill's
    /// side raised to it, or above a cut's side cut down to it.
    public static float Apply(TrackbedSample s, float ground)
    {
        var beyond = (float)(s.Distance - Formation);
        if (beyond <= 0f)
            return s.Level;
        return s.Level >= ground ? MathF.Max(ground, s.Level - beyond * FillSlope) : MathF.Min(ground, s.Level + beyond * CutSlope);
    }

    /// How much of the ground's dirt at a distance from the nearest track (0 to 255): all of it on the formation, fading out over a
    /// metre past it.
    public static int DirtOf(float distance) => (int)Math.Clamp((Formation + 1.0 - distance) * 255.0, 0.0, 255.0);

    /// How much of the ground's dirt at a sample (0 to 255): a track's formation's as DirtOf; a crossing's road's only to RoadDirt past
    /// its edge (under its skirts), fading out over half a metre, its shoulders left grown over. (A road's distance is from its
    /// shoulders' outer edge less Formation: its own edge Crossings.Shoulder in from Formation.)
    public static int DirtOf(TrackbedSample sample) => sample.On == 2
        ? (int)Math.Clamp((Formation - Crossings.Shoulder + RoadDirt + 0.5 - sample.Distance) * 2.0 * 255.0, 0.0, 255.0)
        : DirtOf(sample.Distance);

    /// How far past a crossing's road's edge the ground's all dirt.
    public const double RoadDirt = 0.3;

    /// A route tile's trackbed from the pieces of track near it (those within Reach of it, from its own and the tiles round it): each
    /// sample within Reach of any takes the nearest's distance and height. Then the crossings' roads near it, each as a formation of
    /// its own width (its distance from its middle less its half width, so its flat ends at its edge as a track's does at Formation),
    /// over any sample but those under a track's ties (so where the road crosses, the ground's filled up to it from the ties' ends,
    /// over the ballast's shoulders). Empty where there's none.
    public static EditGrid<TrackbedSample> Build(Tile tile, List<Piece> pieces, List<Road> roads, List<Area> areas)
    {
        var grid = new EditGrid<TrackbedSample>(TileEdits.HeightSamples);
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        const int Last = TileEdits.HeightSamples - 1;
        foreach (var piece in pieces)
        {
            var part = piece.Part;
            var (minX, minZ, maxX, maxZ) = Bounds(part);
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(minX - Reach - x0), 0), Math.Min((int)Math.Floor(maxX + Reach - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(minZ - Reach - z0), 0), Math.Min((int)Math.Floor(maxZ + Reach - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    var p = (x0 + sx, z0 + sz);
                    var t = part.NearestShare(p);
                    var (px, pz) = part.At(t);
                    var d = Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz));
                    if (d > Reach || piece.Bridged is { } bridged && bridged.Any(b => t > b.From && t < b.To))
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 0 || d < s.Distance)
                        s = new TrackbedSample { Level = (float)piece.HeightAt(t), Distance = (float)d, On = 1 };
                }
        }

        foreach (var road in roads)
        {
            var part = road.Part;
            var (minX, minZ, maxX, maxZ) = Bounds(part);
            var reach = road.HalfWidth - Formation + Reach;
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(minX - reach - x0), 0), Math.Min((int)Math.Floor(maxX + reach - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(minZ - reach - z0), 0), Math.Min((int)Math.Floor(maxZ + reach - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    var p = (x0 + sx, z0 + sz);
                    var t = part.NearestShare(p);
                    var (px, pz) = part.At(t);
                    var d = Math.Max(Math.Sqrt((p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz)) - road.HalfWidth + Formation, 0.0);
                    if (d > Reach)
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 1 && s.Distance <= UnderTies)
                        continue;
                    if (s.On == 0 || d < s.Distance)
                        s = new TrackbedSample { Level = (float)road.HeightAt(t), Distance = (float)d, On = 2 };
                }
        }

        // (A surface as a road: inside it, on its formation; outside, so far past its shoulders, at its edge's height there.)
        foreach (var area in areas)
        {
            var reach = area.Shoulder + Reach;
            var (sx0, sx1) = (Math.Max((int)Math.Ceiling(area.Ring.Min(p => p.X) - reach - x0), 0), Math.Min((int)Math.Floor(area.Ring.Max(p => p.X) + reach - x0), Last));
            var (sz0, sz1) = (Math.Max((int)Math.Ceiling(area.Ring.Min(p => p.Z) - reach - z0), 0), Math.Min((int)Math.Floor(area.Ring.Max(p => p.Z) + reach - z0), Last));
            for (var sz = sz0; sz <= sz1; sz++)
                for (var sx = sx0; sx <= sx1; sx++)
                {
                    var p = ((double)(x0 + sx), (double)(z0 + sz));
                    double d, level;
                    if (Outline.HeightAt(area.Ring, area.Triangles, p) is { } inside)
                        (d, level) = (0.0, inside);
                    else
                    {
                        var (edge, t, _, distance) = Outline.Nearest(area.Ring, p);
                        (d, level) = (Math.Max(distance - area.Shoulder, 0.0) + Formation, Outline.EdgeHeight(area.Ring, edge, t));
                    }

                    if (d > Reach)
                        continue;
                    ref var s = ref grid.At(sx, sz, null);
                    if (s.On == 1 && s.Distance <= UnderTies)
                        continue;
                    if (s.On == 0 || d < s.Distance)
                        s = new TrackbedSample { Level = (float)level, Distance = (float)d, On = 2 };
                }
        }

        return grid;
    }

    /// Whether a piece of track comes within Reach of a route tile.
    public static bool Near(TrackPart part, Tile tile)
    {
        var (minX, minZ, maxX, maxZ) = Bounds(part);
        var (x0, z0) = (tile.I * Tiles.Size, -(tile.J + 1) * Tiles.Size);
        return maxX + Reach >= x0 && minX - Reach <= x0 + Tiles.Size && maxZ + Reach >= z0 && minZ - Reach <= z0 + Tiles.Size;
    }

    /// A part's bounds (its points every 10 m or so, and its ends).
    private static (double MinX, double MinZ, double MaxX, double MaxZ) Bounds(TrackPart part)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(part.Length / 10.0));
        var (minX, minZ, maxX, maxZ) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var k = 0; k <= steps; k++)
        {
            var (x, z) = part.At(k / (double)steps);
            (minX, minZ, maxX, maxZ) = (Math.Min(minX, x), Math.Min(minZ, z), Math.Max(maxX, x), Math.Max(maxZ, z));
        }

        // (A curve bulges past its points by no more than its sagitta between them; a spiral by no more than its tightest end's.)
        var bulge = part.Curve ? part.Radius * (1.0 - Math.Cos(Math.Abs(part.Sweep) / steps * 0.5))
            : part.Spiral ? Math.Max(Math.Abs(part.K0), Math.Abs(part.K1)) * Math.Pow(part.Length / steps, 2.0) / 8.0 : 0.0;
        return (minX - bulge, minZ - bulge, maxX + bulge, maxZ + bulge);
    }
}
