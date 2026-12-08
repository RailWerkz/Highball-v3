using Highball.World;

namespace Highball.Sim;

/// How well wheels grip the rail at a place, as the weather's left it (Weather) and what grows beside the line: a share of the dry rail's
/// grip (1 dry and clean). Wet rail grips less, light rain's grease (the first half hour of it, before hard rain washes the rail) least;
/// dew on a still morning and frost the same; snow on the rail and freezing rain worst of all. In autumn, leaves fall on the rail where
/// there are trees beside it (the land cover's canopy, sampled where it's asked), crushed into a film that's far worse wet; trains running
/// over it wear it off, and it builds again in a few hours. The axles at the train's head meet the rail as it is and clean it for those
/// behind (Axle); sand laid by an engine helps the cars behind it too. The host's: nothing here travels, the trains' runs do.
public sealed class RailCondition
{
    /// The weather it's worked out for.
    public Weather? Weather { get; set; }

    /// How much tree canopy there is at a place (route metres; 0 to 1); none: the line's taken as clear of trees.
    public Func<double, double, double>? Canopy { get; set; }

    /// When a train last ran over each segment (the weather's clock, seconds): only segments trains have run on, so it grows with the
    /// trains, never the route.
    private readonly Dictionary<int, double> _run = [];

    /// How long a run-over railhead's leaf film takes to build again (seconds).
    private const double LeafRegrows = 3.0 * 3600.0;

    /// How much grip what's on the rail leaves: wet, greasy, frosted, snowed or iced (0 to 1).
    public static double WeatherShare(WeatherState w, float hour)
    {
        // (How wet the railhead is: wet while it rains and for the hour or so it takes to dry after, as wet as the ground is.)
        var wet = w.Raining ? 1.0 : Math.Exp(-w.SinceFalling / 0.75) * Math.Min(w.Wetness * 2.0, 1.0);
        var share = 1.0 - 0.18 * wet - 0.32 * w.Grease * Math.Max(wet, 0.5);
        // (Dew or frost: the air within a degree and a half of its dew point, at night or the morning after it, before the sun's dried it.)
        var morning = hour < 10f || hour > 21f ? 1.0 : 0.0;
        var damp = Math.Clamp((1.5 - (w.Temperature - w.DewPoint)) / 1.5, 0.0, 1.0) * morning * (1.0 - wet);
        share -= damp * (w.Temperature < 0f ? 0.3 : 0.22);
        // (Snow lying on the rail, and falling on it; freezing rain glazing it.)
        if (w.SnowDepth > 0.01f || w.Falling == Precipitation.Snow)
            share = Math.Min(share, 0.75 - 0.2 * Math.Min(w.SnowDepth / 0.2 + w.Rate * (w.Snowing ? 0.5 : 0.0), 1.0));
        if (w.Falling == Precipitation.FreezingRain || (w.Raining && w.Temperature < 0f))
            share = Math.Min(share, 0.35 + 0.15 * (1.0 - w.Rate));
        return Math.Clamp(share, 0.2, 1.0);
    }

    /// The rail's grip at a place on a segment (route metres; 0 to 1 of dry): the weather's and, in leaf season, the leaves'.
    public double At(TrackSegment segment, double x, double z)
    {
        if (Weather?.State is not { } w)
            return 1.0;
        var (day, hour) = Sim.Weather.Calendar();
        var share = WeatherShare(w, hour);
        var season = Sim.Weather.LeafSeason(day);
        if (season > 0f && Canopy is { } canopy)
        {
            var trees = Math.Clamp(canopy(x, z), 0.0, 1.0);
            // (The film worn off by the last train, building back over a few hours.)
            var built = _run.TryGetValue(segment.Id, out var then) ? Math.Clamp((Weather.Clock - then) / LeafRegrows, 0.15, 1.0) : 1.0;
            var wet = w.Raining || w.Wetness > 0.3f || w.Temperature - w.DewPoint < 1.5f;
            share *= 1.0 - season * trees * built * (wet ? 0.6 : 0.3);
        }

        return Math.Clamp(share, 0.12, 1.0);
    }

    /// A train's head ran over a segment: its leaf film worn off.
    public void RunOver(TrackSegment segment)
    {
        if (Weather is { } weather)
            _run[segment.Id] = weather.Clock;
    }

    /// The ground's height at a place (route metres), for cuts catching drifting snow; none: no cuts known.
    public Func<double, double, double>? Ground { get; set; }

    /// Where trains' heads have cleared the snow off each segment (metres along it from its From, the lowest and highest reached) and
    /// when they last did (the weather's clock): only segments trains have run on.
    private readonly Dictionary<int, (double Lo, double Hi, double When)> _cleared = [];

    /// How long snow falling at the hardest takes to bury cleared track again (hours to lie as deep as it fell anywhere: 5 cm an hour).
    private const double SnowPerHour = 0.05;

    /// A segment's stretches under grade crossings' roads (metres along it from its From): kept plowed by the roads' crews, no snow on
    /// the track there; none: no crossings known.
    public Func<TrackSegment, (double Lo, double Hi)[]>? Crossed { get; set; }

    /// Whether a place on a segment (metres along it) is under a crossing's road.
    public bool UnderCrossing(TrackSegment segment, double along)
    {
        if (Crossed is not { } crossed)
            return false;
        foreach (var (lo, hi) in crossed(segment))
            if (along >= lo && along <= hi)
                return true;
        return false;
    }

    /// The snow on the track at a place (metres deep over the railhead's level; route metres, its rail's height y): what's lying (Weather)
    /// where no train's cleared it lately, or what's fallen since one did; plus drifts, where the wind's piled it: a function of the place
    /// (seeded deep spots a few hundred metres apart, deeper in strong wind and in cuts), nothing stored. And its density (kg/m³: wet snow
    /// near freezing heavy, powder in hard frost light).
    public (double Depth, double Density) SnowAt(TrackSegment segment, double along, double x, double y, double z)
    {
        if (Weather?.State is not { } w || (w.SnowDepth <= 0.005f && w.Falling != Precipitation.Snow))
            return (0.0, 0.0);
        if (UnderCrossing(segment, along))
            return (0.0, 0.0);
        var lying = (double)w.SnowDepth;
        var drift = 0.0;
        if (lying > 0.02)
        {
            var spot = TrackIrregularity.Noise(x / 180.0, z / 180.0, 77);
            var deep = Math.Clamp((spot - 0.68) / 0.27, 0.0, 1.0);
            var cut = Ground is { } ground ? Math.Clamp(ground(x, z) - y, 0.0, 6.0) : 0.0;
            drift = deep * deep * (0.3 + w.WindSpeed * 0.12) * Math.Clamp(lying / 0.15, 0.0, 1.0) * (1.0 + cut / 3.0);
        }

        var depth = lying + drift;
        if (_cleared.TryGetValue(segment.Id, out var clear) && along >= clear.Lo - 1.0 && along <= clear.Hi + 1.0)
        {
            var since = Math.Max(Weather.Clock - clear.When, 0.0) / 3600.0;
            var fallen = w.Falling == Precipitation.Snow ? SnowPerHour * w.Rate * since : w.Falling == Precipitation.Sleet ? SnowPerHour * 0.3 * w.Rate * since : 0.0;
            depth = Math.Min(depth, fallen + drift * Math.Min(since * w.WindSpeed * 0.05, 1.0));
        }

        var density = 100.0 + 250.0 * Math.Clamp((w.Temperature + 8.0) / 8.0, 0.0, 1.0);
        return (Math.Max(depth, 0.0), density);
    }

    /// A train's head ran from one place on a segment to another (metres along it): the snow cleared between.
    public void Clear(TrackSegment segment, double from, double to)
    {
        if (Weather is not { } weather || weather.State.SnowDepth <= 0.0f && weather.State.Falling == Precipitation.None)
            return;
        var (lo, hi) = (Math.Min(from, to), Math.Max(from, to));
        if (_cleared.TryGetValue(segment.Id, out var was) && hi >= was.Lo - 2.0 && lo <= was.Hi + 2.0)
            (lo, hi) = (Math.Min(lo, was.Lo), Math.Max(hi, was.Hi));
        _cleared[segment.Id] = (lo, hi, weather.Clock);
    }

    /// How cleared of snow a place on a segment is, for drawing the swept track (0 buried to 1 swept): 1 just cleared, back to nought as
    /// what's fallen since buries it.
    public double ClearedShare(TrackSegment segment, double along)
    {
        if (Weather?.State is not { } w || !_cleared.TryGetValue(segment.Id, out var clear) || along < clear.Lo || along > clear.Hi)
            return 0.0;
        var since = Math.Max(Weather.Clock - clear.When, 0.0) / 3600.0;
        var fallen = w.Snowing ? SnowPerHour * w.Rate * since : 0.0;
        return Math.Clamp(1.0 - fallen / 0.04, 0.0, 1.0);
    }

    /// The segments with snow cleared on them, and how far along.
    public IEnumerable<(int Segment, double Lo, double Hi)> ClearedSpans => _cleared.Select(kv => (kv.Key, kv.Value.Lo, kv.Value.Hi));

    /// The grip an axle finds a share of the way back from a train's head (k cars from the leading end, its leading car 0): what's lost
    /// at the head's partly made good behind it (the leading wheels have cleaned and dried the rail), and better still where an engine
    /// ahead has sanded it.
    public static double Axle(double head, int k, bool sandedAhead)
    {
        var lost = (1.0 - head) * (k == 0 ? 1.0 : Math.Max(0.45, Math.Pow(0.8, k)));
        var share = 1.0 - lost;
        return sandedAhead ? share + (1.0 - share) * 0.5 : share;
    }
}
