using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Sim;

/// What's falling from the sky.
public enum Precipitation : byte { None, Rain, Snow, Sleet, FreezingRain }

/// The weather at a moment, as the host has it (and sends its players, a few bytes in each snapshot): the air's temperature and dew
/// point (°C), the wind (m/s, the way it blows from: degrees clockwise from north, its gustiness 0 to 1), what's falling and how hard
/// (0 to 1), fog (0 to 1, and how high it reaches, metres), the sky (CloudPreset's id), and what it's left: snow lying (metres) and how
/// wet the ground is (0 to 1); how long since rain or snow last fell (hours, for the rail drying) and how much of the railhead's film is
/// light rain's grease (0 to 1, B4's worst case).
public readonly record struct WeatherState(
    float Temperature,
    float DewPoint,
    float WindSpeed,
    float WindFrom,
    float Gustiness,
    Precipitation Falling,
    float Rate,
    float Fog,
    float FogHeight,
    string Clouds,
    float SnowDepth,
    float Wetness,
    float SinceFalling,
    float Grease)
{
    /// The relative humidity the dew point makes at the temperature (0 to 1; Magnus).
    public float Humidity => MathF.Exp(17.62f * DewPoint / (243.12f + DewPoint) - 17.62f * Temperature / (243.12f + Temperature));

    /// The wind's velocity (m/s: east and south, route metres' way), steady, gusts left out.
    public (double X, double Z) Wind
    {
        get
        {
            // (It blows from WindFrom, so towards the opposite way: north is -z.)
            var to = (WindFrom + 180f) * MathF.PI / 180f;
            return (WindSpeed * MathF.Sin(to), -WindSpeed * MathF.Cos(to));
        }
    }

    /// Whether what's falling is snow (or partly: sleet).
    public bool Snowing => Falling is Precipitation.Snow or Precipitation.Sleet;

    /// Whether what's falling is wet (rain, sleet, freezing rain).
    public bool Raining => Falling is Precipitation.Rain or Precipitation.Sleet or Precipitation.FreezingRain;
}

/// The weather, run by the host on the simulation's clock (Step) and followed by its players (Take): Fixed, it's what Settings' Weather
/// tab says (the snow lying and the ground's wetness still building and melting from it); Evolving, it starts from that and drifts,
/// fronts coming through every few hours with their own wind, sky and rain or snow, the temperature following the season and the time
/// of day. Wind's gusts are a field of noise across the route that moves with the wind (GustAt): the same at the same place and moment
/// for every car, tree and snowflake. Nothing's stored per place: snow and wetness are one figure for the route, the rest worked out
/// where it's asked for.
public sealed class Weather
{
    /// The weather shown: the game's (its simulation's), or none, outside a game (the editor), where Settings' is drawn.
    public static Weather? Current { get; set; }

    /// The weather now, as Settings has it where there's no game running (the editor's sky and snow).
    public static WeatherState Now => Current?.State ?? FromSettings(Settings.Current);

    public WeatherState State { get; private set; } = FromSettings(Settings.Current);

    /// How long it's run (seconds), for the gusts' drift.
    public double Clock { get; private set; }

    /// The front an evolving weather's heading for, how long till the next comes (seconds), and its dice.
    private WeatherState _front;
    private double _nextFront;
    private readonly Random _dice = new();

    /// The settings it last took up: changed in Settings, the weather starts again from them.
    private (string Mode, float Temperature, float Humidity, float Wind, float From, float Gusts, string Falling, float Rate, float Fog, float Snow, string Clouds) _taken;

    /// How quickly the weather eases towards an evolving front's (per second): most of the way in an hour.
    private const double Easing = 1.0 / 1200.0;

    /// The weather as Settings sets it, the ground's snow as lying there and dry if nothing's falling.
    public static WeatherState FromSettings(Settings s)
    {
        var falling = Enum.TryParse<Precipitation>(s.Precipitation, out var p) ? p : Precipitation.None;
        var dew = DewPointOf(s.Temperature, s.Humidity);
        return new WeatherState(s.Temperature, dew, s.WindSpeed, s.WindDirection, s.Gustiness, falling, falling == Precipitation.None ? 0f : s.PrecipitationRate,
            s.Fog, FogHeightOf(s.Fog, s.Temperature, dew), SkyFor(s.Clouds, falling, s.PrecipitationRate, s.WindSpeed), s.SnowCover,
            falling is Precipitation.Rain or Precipitation.Sleet or Precipitation.FreezingRain ? 0.6f : 0f, falling == Precipitation.None ? 12f : 0f, 0f);
    }

    /// The dew point of air at a temperature (°C) and relative humidity (0 to 1; Magnus).
    public static float DewPointOf(float temperature, float humidity)
    {
        var g = MathF.Log(Math.Clamp(humidity, 0.01f, 1f)) + 17.62f * temperature / (243.12f + temperature);
        return 243.12f * g / (17.62f - g);
    }

    /// How high fog reaches (metres): a thin ground fog, thicker the denser it is and the nearer the air is to its dew point.
    private static float FogHeightOf(float fog, float temperature, float dew) =>
        fog <= 0f ? 0f : 20f + 280f * fog * Math.Clamp(1f - (temperature - dew) / 8f, 0.2f, 1f);

    /// The sky for what's falling: the one set, unless rain or snow's falling from a sky that couldn't make it (overcast for steady rain
    /// or snow, a storm's for hard rain in a wind).
    private static string SkyFor(string set, Precipitation falling, float rate, float wind)
    {
        if (falling == Precipitation.None)
            return set;
        if (falling == Precipitation.Rain && rate > 0.7f && wind > 8f)
            return "Storm";
        return set is "Nimbostratus" or "Storm" or "Layered" or "Cumulonimbus" ? set : "Nimbostratus";
    }

    /// The day of the year and the hour on the route's clock (Settings' sky date and time).
    public static (int Day, float Hour) Calendar()
    {
        var s = Settings.Current;
        var month = Math.Clamp(s.SkyMonth, 1, 12);
        return (new DateTime(2001, month, Math.Clamp(s.SkyDay, 1, DateTime.DaysInMonth(2001, month))).DayOfYear, s.SkyHour);
    }

    /// The season's usual temperature at an hour of a day of the year (°C, a mid-latitude climate: coldest in mid-January, warmest in
    /// late July; coldest just before dawn, warmest mid-afternoon).
    public static float SeasonTemperature(int day, float hour) =>
        11f - 14f * MathF.Cos((day - 20) * MathF.Tau / 365f) + 5f * MathF.Cos((hour - 15f) * MathF.Tau / 24f);

    /// How much of the year's leaf fall it is (0 to 1): mid-October at its height, September to late November.
    public static float LeafSeason(int day) => Math.Clamp(1f - MathF.Abs(day - 290) / 40f, 0f, 1f);

    /// Run on (the host's), so long (seconds).
    public void Step(double dt)
    {
        Clock += dt;
        var s = Settings.Current;
        var taken = (s.WeatherMode, s.Temperature, s.Humidity, s.WindSpeed, s.WindDirection, s.Gustiness, s.Precipitation, s.PrecipitationRate, s.Fog, s.SnowCover, s.Clouds);
        if (taken != _taken)
        {
            // (Set again in Settings: from what's set, the snow lying as set there (unchanged unless that's what changed).)
            var snow = _taken.Snow == s.SnowCover && _taken.Mode is not null ? State.SnowDepth : s.SnowCover;
            var wet = _taken.Mode is not null ? State.Wetness : FromSettings(s).Wetness;
            State = FromSettings(s) with { SnowDepth = snow, Wetness = wet };
            _taken = taken;
            _front = State;
            _nextFront = 0.0;
        }

        var state = State;
        if (s.WeatherMode == "Evolving")
            state = Evolve(state, dt);
        State = Ground(state, dt);
    }

    /// A joined player's copy: the host's weather, as its snapshot has it.
    public void Take(WeatherState state, double clock) => (State, Clock) = (state, clock);

    /// An evolving weather run on: a new front every three to ten hours, eased towards.
    private WeatherState Evolve(WeatherState now, double dt)
    {
        _nextFront -= dt;
        if (_nextFront <= 0.0)
        {
            _front = NextFront(now);
            _nextFront = (3.0 + _dice.NextDouble() * 7.0) * 3600.0;
        }

        var k = (float)(1.0 - Math.Exp(-Easing * dt));
        var (day, hour) = Calendar();
        // (The temperature follows the season and the hour, the front's own warmth or chill on top.)
        var warmth = _front.Temperature - SeasonTemperature(day, 12f);
        var temperature = Lerp(now.Temperature, SeasonTemperature(day, hour) + warmth, k);
        var spread = Lerp(now.Temperature - now.DewPoint, _front.Temperature - _front.DewPoint, k);
        var falling = k > 0f && _dice.NextDouble() < k * 4.0 ? _front.Falling : now.Falling;
        // (Snow or rain as the air has it, whatever the front brought.)
        if (falling != Precipitation.None)
            falling = temperature < -1f ? Precipitation.Snow : temperature < 1.5f ? Precipitation.Sleet : falling is Precipitation.Snow or Precipitation.Sleet ? Precipitation.Rain : falling;
        // (Fog at dawn where the air's near saturated and the wind's light.)
        var dawn = Math.Clamp(1f - MathF.Abs(hour - 6.5f) / 3f, 0f, 1f);
        var fogWanted = Math.Clamp((2.5f - spread) / 2.5f, 0f, 1f) * Math.Clamp(1f - now.WindSpeed / 6f, 0f, 1f) * (0.4f + 0.6f * dawn);
        var fog = Lerp(now.Fog, Math.Max(fogWanted, _front.Fog), k);
        var dew = temperature - Math.Max(spread, 0f);
        return now with
        {
            Temperature = temperature,
            DewPoint = dew,
            WindSpeed = Lerp(now.WindSpeed, _front.WindSpeed, k),
            WindFrom = LerpAngle(now.WindFrom, _front.WindFrom, k),
            Gustiness = Lerp(now.Gustiness, _front.Gustiness, k),
            Falling = falling,
            Rate = Lerp(now.Rate, falling == Precipitation.None ? 0f : _front.Rate, k),
            Fog = fog,
            FogHeight = FogHeightOf(fog, temperature, dew),
            Clouds = k > 0f && _dice.NextDouble() < k * 3.0 ? _front.Clouds : now.Clouds,
        };
    }

    /// The next front to come through: clearing, unsettled, or wet (snow if it's cold enough), its wind veering round.
    private WeatherState NextFront(WeatherState now)
    {
        var (day, _) = Calendar();
        var roll = _dice.NextDouble();
        var temperature = SeasonTemperature(day, 12f) + (float)(_dice.NextDouble() * 10.0 - 5.0);
        var wind = (float)(1.0 + _dice.NextDouble() * (roll > 0.7 ? 14.0 : 7.0));
        var from = (now.WindFrom + (float)(_dice.NextDouble() * 120.0 - 40.0) + 360f) % 360f;
        if (roll < 0.4)
            return now with { Temperature = temperature, DewPoint = temperature - 8f, WindSpeed = wind, WindFrom = from, Gustiness = 0.2f, Falling = Precipitation.None,
                Rate = 0f, Fog = 0f, Clouds = _dice.NextDouble() < 0.5 ? "Clear" : "FairWeather" };
        if (roll < 0.7)
            return now with { Temperature = temperature, DewPoint = temperature - 4f, WindSpeed = wind, WindFrom = from, Gustiness = 0.4f, Falling = Precipitation.None,
                Rate = 0f, Fog = 0f, Clouds = _dice.NextDouble() < 0.5 ? "Layered" : "Stratocumulus" };
        var falling = temperature < -1f ? Precipitation.Snow : Precipitation.Rain;
        var rate = (float)(0.2 + _dice.NextDouble() * 0.8);
        return now with { Temperature = temperature, DewPoint = temperature - 0.5f, WindSpeed = wind, WindFrom = from, Gustiness = 0.6f, Falling = falling, Rate = rate,
            Fog = 0f, Clouds = SkyFor("Nimbostratus", falling, rate, wind) };
    }

    /// What's on the ground run on: snow lying built by snowfall (up to 5 cm an hour of fresh snow at the hardest) and melted by warm air
    /// and rain (about 4 mm an hour for each degree over freezing, more in the sun); the ground wetted by rain and melt, and dried by warm
    /// air, wind and dry air; the hours since anything fell; and light rain's grease on the rail building as it starts and washed off by
    /// rain that keeps on hard.
    private static WeatherState Ground(WeatherState w, double dt)
    {
        var hours = (float)(dt / 3600.0);
        var snow = w.SnowDepth;
        if (w.Falling == Precipitation.Snow)
            snow += 0.05f * w.Rate * hours;
        else if (w.Falling == Precipitation.Sleet)
            snow += 0.015f * w.Rate * hours;
        var melt = Math.Max(w.Temperature, 0f) * 0.004f + (w.Raining && w.Temperature > 0f ? 0.01f * w.Rate : 0f);
        snow = Math.Max(snow - melt * hours, 0f);

        var wet = w.Wetness;
        if (w.Raining)
            wet += (0.4f + 1.6f * w.Rate) * hours;
        wet += melt * 20f * hours * (w.SnowDepth > 0f ? 1f : 0f);
        if (!w.Raining)
            wet -= (0.08f + Math.Max(w.Temperature, 0f) * 0.012f + w.WindSpeed * 0.01f) * (1f - w.Humidity * 0.8f) * hours;
        wet = Math.Clamp(wet, 0f, 1f);

        var since = w.Falling == Precipitation.None ? Math.Min(w.SinceFalling + hours, 48f) : 0f;
        // (Light rain greases the rail within half an hour; hard rain washes it clean in an hour or two; it dries off as the rail does.)
        var grease = w.Grease;
        if (w.Raining)
            grease += (w.Rate < 0.4f ? 2f : 2f - w.Rate * 3f) * hours;
        else
            grease -= 0.3f * hours;
        grease = Math.Clamp(grease, 0f, 1f);
        return w with { SnowDepth = snow, Wetness = wet, SinceFalling = since, Grease = grease };
    }

    /// How hard the wind blows at a place (route metres) right now: its velocity (m/s, east and south), the steady wind and its gusts. The
    /// gusts are a field a few hundred metres across carried along with the wind, so they sweep across the ground, each lasting some
    /// seconds; at gustiness 1 they blow up to twice the steady wind, and lulls drop it by half.
    public (double X, double Z) GustAt(double x, double z) => GustAt(State, Clock, x, z);

    public static (double X, double Z) GustAt(WeatherState w, double clock, double x, double z)
    {
        var (wx, wz) = w.Wind;
        // (The field's carried with the wind: sampled where its air was so long ago.)
        var (px, pz) = (x - wx * clock, z - wz * clock);
        var slow = TrackIrregularity.Noise(px / 260.0, pz / 260.0, 41) - 0.5;
        var quick = TrackIrregularity.Noise(px / 70.0 + clock * 0.05, pz / 70.0, 42) - 0.5;
        var gust = 1.0 + w.Gustiness * (slow * 2.4 + quick * 1.2);
        // (A gust veers a little too.)
        var veer = w.Gustiness * (TrackIrregularity.Noise(px / 180.0, pz / 180.0, 43) - 0.5) * 0.6;
        var (sin, cos) = Math.SinCos(veer);
        return ((wx * cos - wz * sin) * Math.Max(gust, 0.3), (wx * sin + wz * cos) * Math.Max(gust, 0.3));
    }

    private static float Lerp(float a, float b, float k) => a + (b - a) * k;

    private static float LerpAngle(float a, float b, float k)
    {
        var d = ((b - a) % 360f + 540f) % 360f - 180f;
        return ((a + d * k) % 360f + 360f) % 360f;
    }
}
