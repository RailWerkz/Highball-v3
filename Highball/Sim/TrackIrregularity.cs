using Highball.World;

namespace Highball.Sim;

/// How far the track under a wheel is from perfect, at any place on it: each rail's height off its design (vertical profile), the
/// line's sideways error (alignment), and how far the gauge is wider than standard; cross-level is the right rail's height less the
/// left's. Metres. Nothing's stored for it: it's a function of where on the track the place is, the same every time and on every
/// machine, so it costs nothing at any map size and never has to be rebuilt; editing track only changes what it's worked out from.
///
/// The rough part is noise shaped like the FRA's track geometry spectra (Ω^-4 at short wavelengths, rolling off past ~80 m),
/// sampled at the rails' own places in the world, so it carries on smoothly across every joint between segments and each rail's
/// different from the other (which is cross-level). How rough comes from the track's FRA class, worked out from its speed limit
/// (class 1 to 10 mph ... class 5 to 80 mph), times its kind (industry track rougher than main line), its ties (concrete smoother),
/// and a slow-changing wear field that makes about one stretch in ten worn (up to 2.5 times as rough) and one in twenty freshly
/// surfaced. On top of that, what's found on real track: low joints every 39 ft on jointed rail, staggered between the rails (what
/// rocks high cars at the wrong speed), soft spots, a bump at grade crossings and hand-set bridges' ends, and a kick at turnouts'
/// points and frogs. Each segment's features (its joints, crossings, bridge ends and points) are found once and kept with the
/// network's version, so only an edited segment's are found again.
public sealed class TrackIrregularity(TrackNetwork network)
{
    /// Each rail's height off its design, the line's sideways error, and the gauge's widening (metres). Cross-level: the right rail
    /// less the left.
    public readonly record struct Sample(double Left, double Right, double Alignment, double Gauge)
    {
        public double CrossLevel => Right - Left;
        public double Vertical => (Left + Right) * 0.5;
    }

    /// The FRA track class a speed limit makes (1 to 5).
    public static int ClassOf(double mph) => mph switch { <= 10.0 => 1, <= 25.0 => 2, <= 40.0 => 3, <= 60.0 => 4, _ => 5 };

    /// The FRA's limits for each class (inches): the most a rail's profile may be off over a 62 ft chord, cross-level, and alignment.
    /// Track in service sits well inside them: the noise's RMS is a share of the limit (Typical).
    private static readonly double[] ProfileLimit = [3.0, 2.75, 2.25, 2.0, 1.25], CrossLevelLimit = [3.0, 2.0, 1.75, 1.25, 1.0],
        AlignmentLimit = [5.0, 3.0, 1.75, 1.5, 0.75];

    private const double Typical = 0.14;

    /// Jointed rail's length (39 ft), how far either side of a joint it's low, and how low (metres).
    public const double RailLength = 11.887, JointReach = 1.2, JointDip = 0.006;

    /// How far either side of a crossing's or bridge end's middle its bump reaches, and how high; a turnout's kick the same.
    private const double BumpReach = 2.0, BumpHeight = 0.008, KickReach = 0.6, KickHeight = 0.004;

    private TrackCache<int, Features>? _features;

    /// A segment's own features, found once: where along it (metres from its From) its crossings, bridge ends and points are.
    private sealed record Features(double[] Bumps, double[] Kicks);

    /// The track under a place a distance along a segment (metres from its From).
    public Sample At(TrackSegment segment, double along)
    {
        var part = segment.Part;
        var t = Math.Clamp(along / Math.Max(part.Length, 1e-9), 0.0, 1.0);
        var (x, z) = part.At(t);
        var (dx, dz) = part.DirectionAt(t);
        // (Its left is (dz, -dx): z south.)
        var (lx, lz) = (dz, -dx);
        var half = TrackCant.RailCentres * 0.5;
        var amplitude = Roughness(segment, x, z);
        var cls = ClassOf(segment.SpeedLimit ?? TrackCant.TrackSpeed(segment.TrackType)) - 1;
        var profile = ProfileLimit[cls] * TrackCant.MetresPerInch * Typical * amplitude;
        var cross = CrossLevelLimit[cls] * TrackCant.MetresPerInch * Typical * amplitude;
        var alignment = AlignmentLimit[cls] * TrackCant.MetresPerInch * Typical * amplitude;

        // (The line's height (shared by both rails) and each rail's own, from noise at each rail's place; alignment and gauge their
        // own channels.)
        var common = Spectrum(x, z, 0) * profile;
        var left = common + Spectrum(x + lx * half, z + lz * half, 1) * cross * 0.5;
        var right = common + Spectrum(x - lx * half, z - lz * half, 2) * cross * 0.5;
        var line = Spectrum(x, z, 3) * alignment;
        var gauge = Math.Max(0.0, Spectrum(x, z, 4)) * alignment * 0.3 * (segment.TrackType == "Industry" ? 2.5 : 1.0);

        // (Soft spots: now and then the bed's soft for a few metres, both rails sinking.)
        var soft = Noise(x * 0.02, z * 0.02, 5);
        if (soft > 0.6)
        {
            var dip = (soft - 0.6) / 0.4 * profile * 2.0 * (0.5 + 0.5 * Noise(x * 0.25, z * 0.25, 6));
            (left, right) = (left - dip, right - dip);
        }

        // (Low joints on jointed rail: every rail length along it, the right rail's half a length on from the left's.)
        if (segment.RailIs == RailKind.Jointed)
        {
            var worn = JointDip * Math.Min(amplitude, 2.0);
            left -= Joint(along, 0.0) * worn;
            right -= Joint(along, RailLength * 0.5) * worn;
        }

        var features = FeaturesOf(segment);
        foreach (var at in features.Bumps)
        {
            var d = Math.Abs(along - at);
            if (d < BumpReach)
            {
                var bump = BumpHeight * 0.5 * (1.0 + Math.Cos(Math.PI * d / BumpReach)) * Math.Min(amplitude, 1.5);
                (left, right) = (left + bump, right + bump * (0.6 + 0.4 * Noise(at, 0.5, 7)));
            }
        }

        foreach (var at in features.Kicks)
        {
            var d = Math.Abs(along - at);
            if (d < KickReach)
            {
                var kick = KickHeight * (1.0 - d / KickReach);
                (left, right) = (left - kick, right - kick * 0.5);
                line += kick * 0.5;
            }
        }

        return new Sample(left, right, line, gauge);
    }

    /// How much rougher the track is at a turnout's node than plain track, and how far from it that fades out (metres: about a No. 10
    /// turnout's length).
    private const double TurnoutRoughness = 1.4, TurnoutReach = 30.0;

    /// How rough the track is at a place compared to its class (1: typical): its kind, its ties, turnouts, and the wear field.
    public static double Roughness(TrackSegment segment, double x, double z)
    {
        var kind = segment.TrackType switch { "Industry" => 1.5, "Yard" or "Controlled Yard" => 1.3, "Siding" => 1.2, "Branch" => 1.0, _ => 0.85 };
        var ties = segment.TiesAre == TieKind.Concrete ? 0.7 : 1.0;
        // (Wear: a slow field, a few hundred metres across; its top tenth worn, its bottom twentieth freshly surfaced.)
        var wear = Noise(x / 600.0, z / 600.0, 8);
        var zone = wear > 0.8 ? 1.0 + (wear - 0.8) / 0.2 * 1.5 : wear < 0.1 ? 0.5 + wear / 0.1 * 0.5 : 1.0;
        // (Through a turnout (within its length of the node it parts at) the track's rougher: its points, its closure rails and its
        // frog never hold their line as plain track does.)
        var turnout = 1.0;
        foreach (var end in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
            if (end.Segments.Count >= 3)
            {
                var d = Math.Sqrt((x - end.X) * (x - end.X) + (z - end.Z) * (z - end.Z));
                if (d < TurnoutReach)
                    turnout = Math.Max(turnout, 1.0 + (TurnoutRoughness - 1.0) * (1.0 - d / TurnoutReach));
            }

        return kind * ties * zone * turnout;
    }

    /// How low a rail is at a place for its joints (0 to 1): a smooth dip either side of each joint, its joints a rail length apart from
    /// so far along.
    private static double Joint(double along, double offset)
    {
        var d = (along - offset) % RailLength;
        if (d < 0.0)
            d += RailLength;
        d = Math.Min(d, RailLength - d);
        return d >= JointReach ? 0.0 : 0.5 * (1.0 + Math.Cos(Math.PI * d / JointReach));
    }

    /// A segment's features, found again only when the network's changed since round it (TrackCache).
    private Features FeaturesOf(TrackSegment segment)
    {
        _features ??= new TrackCache<int, Features>(network);
        if (_features.TryGetValue(segment.Id, out var known))
            return known;
        var stamp = _features.Stamp;
        var part = segment.Part;
        var bumps = new List<double>();
        var kicks = new List<double>();
        foreach (var o in network.ObjectsAround(segment.Tile))
        {
            if (o.Kind is not (ObjectKind.Crossing or ObjectKind.Bridge))
                continue;
            foreach (var (px, pz) in o.Kind == ObjectKind.Crossing ? (ReadOnlySpan<(double, double)>)[(o.X, o.Z)] : [(o.X, o.Z), (o.EndX, o.EndZ)])
            {
                var share = part.NearestShare((px, pz));
                var (x, z) = part.At(share);
                if ((x - px) * (x - px) + (z - pz) * (z - pz) < 4.0)
                    bumps.Add(share * part.Length);
            }
        }

        // (A turnout's points at a node it's on; its frog a turnout's length on, where the routes part.)
        foreach (var (end, along) in (ReadOnlySpan<(TrackNode, double)>)[(segment.From, 0.0), (segment.To, part.Length)])
            if (end.Segments.Count >= 3)
                kicks.Add(along);
        foreach (var tile in new HashSet<Tile> { segment.Tile, Tiles.Under(segment.From.X, segment.From.Z), Tiles.Under(segment.To.X, segment.To.Z) })
            if (network.TileJunctions.TryGetValue(tile, out var inTile))
                foreach (var diamond in inTile.Values)
                    if (diamond.Kind == JunctionKind.Diamond && diamond.Crossing.Contains(segment.Id))
                        kicks.Add(part.NearestShare(diamond.At) * part.Length);
        if (network.JunctionOfLeg(segment) is { Number: > 0 } junction)
        {
            // (The frog: about a turnout's lead from its points, along whichever leg this is.)
            var lead = junction.Number * 2.2;
            foreach (var (end, along, sign) in (ReadOnlySpan<(TrackNode, double, double)>)[(segment.From, 0.0, 1.0), (segment.To, part.Length, -1.0)])
                if (network.JunctionAt(end) == junction && lead < part.Length)
                    kicks.Add(along + sign * lead);
        }

        var features = new Features([.. bumps], [.. kicks]);
        // (From what's filed in its tile and those round it, and the tiles its ends are in.)
        _features.Set(segment.Id, features, [segment.Tile, Tiles.Under(segment.From.X, segment.From.Z), Tiles.Under(segment.To.X, segment.To.Z)], stamp);
        return features;
    }

    /// The rough part of a channel at a place (about -1 to 1 at its RMS): octaves of gradient noise from 64 m down to 2 m wavelength,
    /// each weaker by the spectrum's slope (amplitude falling as wavelength^1.5 toward the short ones).
    private static double Spectrum(double x, double z, int channel)
    {
        var (sum, weight) = (0.0, 0.0);
        var wavelength = 64.0;
        var amplitude = 1.0;
        for (var octave = 0; octave < 6; octave++)
        {
            sum += (Noise(x / wavelength, z / wavelength, channel * 16 + octave) * 2.0 - 1.0) * amplitude;
            weight += amplitude * amplitude;
            wavelength *= 0.5;
            amplitude *= 0.354;
        }

        return sum / Math.Sqrt(weight) * 2.2;
    }

    /// Smooth gradient noise at a place (0 to 1, 0.5 on average), one field for each seed.
    internal static double Noise(double x, double z, int seed)
    {
        var (ix, iz) = (Math.Floor(x), Math.Floor(z));
        var (fx, fz) = (x - ix, z - iz);
        double Corner(double cx, double cz, double ox, double oz)
        {
            var h = Hash((long)cx, (long)cz, seed);
            var angle = h * Math.Tau;
            return Math.Cos(angle) * ox + Math.Sin(angle) * oz;
        }

        var (u, v) = (fx * fx * fx * (fx * (fx * 6.0 - 15.0) + 10.0), fz * fz * fz * (fz * (fz * 6.0 - 15.0) + 10.0));
        var a = Corner(ix, iz, fx, fz);
        var b = Corner(ix + 1, iz, fx - 1.0, fz);
        var c = Corner(ix, iz + 1, fx, fz - 1.0);
        var d = Corner(ix + 1, iz + 1, fx - 1.0, fz - 1.0);
        var n = a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
        return Math.Clamp(0.5 + n * 0.7071, 0.0, 1.0);
    }

    /// A number from 0 to 1 for a cell and seed, the same every time.
    private static double Hash(long x, long z, int seed)
    {
        var h = (ulong)(x * 73856093L ^ z * 19349663L ^ seed * 83492791L);
        h ^= h >> 33;
        h *= 0xff51afd7ed558ccdUL;
        h ^= h >> 33;
        h *= 0xc4ceb9fe1a85ec53UL;
        h ^= h >> 33;
        return (h & 0xFFFFFF) / (double)0x1000000;
    }
}
