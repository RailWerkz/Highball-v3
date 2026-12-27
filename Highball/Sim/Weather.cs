using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Sim;

/// What's falling from the sky.
public enum Precipitation : byte { None, Rain, Snow, Sleet, FreezingRain }

/// The weather at a moment, as the host has it (and sends its players, a few bytes in each snapshot): the air's temperature and dew
/// point (°C), the wind (m/s, the way it blows from: degrees clockwise from north, its gustiness 0 to 1), what's falling and how hard
/// (0 to 1), fog (0 to 1, and how high it reaches, metres), the sky (CloudPreset's id: the one it's turning into), and what it's left:
/// snow lying (metres) and how wet the ground is (0 to 1); how long since rain or snow last fell (hours, for the rail drying), how much
/// of the railhead's film is light rain's grease (0 to 1, B4's worst case), and how thick the ice on lakes and rivers is (metres). The
/// sky it's turning from (CloudsFrom) and how far it's turned (CloudsBlend: 0 all CloudsFrom, 1 all Clouds), so one sky's clouds
/// thin away as the next's form.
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
    float Grease,
    float Ice,
    string CloudsFrom = "Clear",
    float CloudsBlend = 1f)
{
    /// How thick ice has to be before the water's drawn frozen over (metres).
    public const float IceShows = 0.02f;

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

    /// The sky as it mostly is now: the one it's turning into once it's more than half way.
    public string SkyNow => CloudsBlend >= 0.5f ? Clouds : CloudsFrom;

    /// Whether what's falling is wet (rain, sleet, freezing rain).
    public bool Raining => Falling is Precipitation.Rain or Precipitation.Sleet or Precipitation.FreezingRain;
}

/// The weather, run by the host on the simulation's clock (Step) and followed by its players (Take): Fixed, it's what Settings' Weather
/// tab says, kept as it is (the snow lying as set, never building or melting; ice on the water whenever it's below freezing), only
/// what can be at the temperature set (Fit: no snow lying or falling on a hot day); Evolving, it starts from the air and wind set,
/// the snow and ice the season would have left, and drifts, fronts coming through every few hours with their own wind, sky and rain
/// or snow, the temperature following the season and the time of day, snow building up as it falls and settling and melting, the
/// ice thickening in the cold and thawing. Wind's gusts are a field of noise across the route that moves with the wind (GustAt): the same at the same place and moment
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

    /// How much warmer or colder than the season's usual the front is (°C): kept apart from its temperature, so when the date moves on
    /// (or's set to another month) the temperature follows the new season, the front's warmth on top. And the day of the year the
    /// weather last ran on, to tell a jump in the calendar (set, not run to) from a day going by.
    private float _frontWarmth;
    private int _lastDay = -1;

    /// How many days the calendar has to move at once to be a jump, the weather started again from the new season.
    private const int CalendarJump = 2;
    private readonly Random _dice = new();

    /// The skies an evolving weather's to turn through yet, after the one it's turning into (a front's sequence: SkySequence), and how
    /// long the turn it's in takes (seconds).
    private readonly Queue<string> _skies = new();
    private double _stage = SkyStage.Min;

    /// How long one sky takes to turn into the next (seconds, at random between these): clouds forming and thinning away.
    private static readonly (double Min, double Max) SkyStage = (40.0 * 60.0, 90.0 * 60.0);

    /// The settings it last took up: changed in Settings, the weather starts again from them.
    private (string Mode, float Temperature, float Humidity, float Wind, float From, float Gusts, string Falling, float Rate, float Fog, float Snow, string Clouds) _taken;

    /// How quickly the weather eases towards an evolving front's (per second): most of the way in an hour.
    private const double Easing = 1.0 / 1200.0;

    /// The weather as Settings sets it. Fixed: what's falling and the snow lying as set, as far as the temperature allows them (Fit,
    /// MostSnowLying), ice whenever it's below freezing. Evolving: nothing falling yet (the first front brings what it brings), the
    /// snow and ice the season would have left by now (SeasonSnow, SeasonIce). The ground dry if nothing's falling.
    public static WeatherState FromSettings(Settings s)
    {
        var evolving = s.WeatherMode == "Evolving";
        var set = Enum.TryParse<Precipitation>(s.Precipitation, out var p) ? p : Precipitation.None;
        var falling = evolving ? Precipitation.None : Fit(set, s.Temperature);
        var dew = DewPointOf(s.Temperature, s.Humidity);
        var sky = SkyFor(s.Clouds, falling, s.PrecipitationRate, s.WindSpeed);
        var snow = evolving ? SeasonSnow(s.Temperature) : Math.Min(s.SnowCover, MostSnowLying(s.Temperature));
        var ice = evolving ? SeasonIce(s.Temperature) : FixedIce(s.Temperature);
        return new WeatherState(s.Temperature, dew, s.WindSpeed, s.WindDirection, s.Gustiness, falling, falling == Precipitation.None ? 0f : s.PrecipitationRate,
            s.Fog, FogHeightOf(s.Fog, s.Temperature, dew), sky, snow,
            falling is Precipitation.Rain or Precipitation.Sleet or Precipitation.FreezingRain ? 0.6f : 0f, falling == Precipitation.None ? 12f : 0f, 0f, ice,
            sky, 1f);
    }

    /// Whether something can fall at a temperature (°C): rain above freezing, snow up to a little over it, sleet either side of it,
    /// freezing rain at or a little below it.
    public static bool Fits(Precipitation falling, float temperature) => falling switch
    {
        Precipitation.Rain => temperature >= 1f,
        Precipitation.Snow => temperature <= 2f,
        Precipitation.Sleet => temperature is >= -3f and <= 4f,
        Precipitation.FreezingRain => temperature is >= -10f and <= 0f,
        _ => true,
    };

    /// What falls instead, where what's set can't at the temperature: snow too warm turns to sleet, then rain; rain too cold to freezing
    /// rain, then snow; sleet to snow or rain; freezing rain to rain or snow.
    public static Precipitation Fit(Precipitation falling, float temperature)
    {
        if (Fits(falling, temperature))
            return falling;
        return falling switch
        {
            Precipitation.Snow => temperature <= 4f ? Precipitation.Sleet : Precipitation.Rain,
            Precipitation.Rain => temperature >= -3f ? Precipitation.FreezingRain : Precipitation.Snow,
            Precipitation.Sleet => temperature < -3f ? Precipitation.Snow : Precipitation.Rain,
            _ => temperature > 0f ? Precipitation.Rain : Precipitation.Snow,
        };
    }

    /// The most snow that can lie at a temperature (metres): any depth up to a few degrees over freezing, none by a mild day (13 °C), less
    /// and less between, as old snow lingers into a thaw.
    public static float MostSnowLying(float temperature) => 1.5f * Math.Clamp((13f - temperature) / 10f, 0f, 1f);

    /// Fixed weather's ice (metres): thick enough to show whenever it's below freezing, none above.
    private static float FixedIce(float temperature) => temperature < 0f ? 0.3f : 0f;

    /// The winter so far, as the date and the air set would have it: how cold it's been on the whole (°C, the season's average day
    /// and the air set, between them, so a cold snap set in a mild month counts for something).
    private static float WinterChill(float temperature)
    {
        var (day, _) = Calendar();
        return (SeasonTemperature(day, 9f) + temperature) * 0.5f;
    }

    /// The snow an evolving weather starts with (metres): what the winter would have left by now, deeper the colder it's been (half a
    /// metre at its coldest), none once it's mild, never more than can lie at the air set.
    private static float SeasonSnow(float temperature) =>
        Math.Min(0.5f * Math.Clamp((2f - WinterChill(temperature)) / 12f, 0f, 1f), MostSnowLying(temperature));

    /// The ice an evolving weather starts with (metres): as thick as six weeks at the winter's chill would freeze it (Stefan's law,
    /// IceGrowth), none if it's been above freezing or the air set is mild.
    private static float SeasonIce(float temperature)
    {
        var chill = WinterChill(temperature);
        return chill >= 0f || temperature > 5f ? 0f : IceGrowth * MathF.Sqrt(-chill * 42f);
    }

    /// Stefan's law for lake ice: so thick (metres) for each square root of degree-days of frost (°C days), and how much faster
    /// ice thaws for each degree over freezing (metres a day), more in sunshine.
    private const float IceGrowth = 0.027f, IceThaw = 0.005f;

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

    /// The day of the year and the hour on the route's clock (the world's: World.SkyClock).
    public static (int Day, float Hour) Calendar()
    {
        var s = World.SkyClock.Now;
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
            // (Set again in Settings: from what's set. Evolving on, its snow and ice kept as they've built; the ground's wetness kept.)
            var fresh = FromSettings(s);
            var going = _taken.Mode == "Evolving" && s.WeatherMode == "Evolving";
            State = fresh with
            {
                SnowDepth = going ? State.SnowDepth : fresh.SnowDepth,
                Ice = going ? State.Ice : fresh.Ice,
                Wetness = _taken.Mode is not null ? State.Wetness : fresh.Wetness,
            };
            _taken = taken;
            _skies.Clear();
            _front = State;
            _frontWarmth = State.Temperature - SeasonTemperature(Calendar().Day, 12f);
            _nextFront = 0.0;
        }

        var state = State;
        var evolving = s.WeatherMode == "Evolving";
        var (today, hourNow) = Calendar();
        var moved = _lastDay < 0 ? 0 : Math.Min(Math.Abs(today - _lastDay), 365 - Math.Abs(today - _lastDay));
        _lastDay = today;
        if (evolving && moved >= CalendarJump)
        {
            // (The date set to another time of year: the air, the snow and the ice as that season has them, a front of its own coming.)
            var temperature = SeasonTemperature(today, hourNow) + _frontWarmth;
            state = state with
            {
                Temperature = temperature,
                DewPoint = temperature - Math.Max(state.Temperature - state.DewPoint, 0f),
                SnowDepth = SeasonSnow(temperature),
                Ice = SeasonIce(temperature),
                Falling = Fits(state.Falling, temperature) ? state.Falling : Precipitation.None,
            };
            _nextFront = 0.0;
        }
        if (evolving)
            state = Evolve(state, dt);
        State = Ground(state, dt, evolving);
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
            // (The front's sky reached through the skies between: from the one it's turning into now.)
            _skies.Clear();
            foreach (var sky in SkySequence(now.Clouds, _front.Clouds))
                _skies.Enqueue(sky);
        }

        // (The sky turned on, a stage at a time: once it's turned, on into the next waiting.)
        var (from, to, blend) = (now.CloudsFrom, now.Clouds, now.CloudsBlend);
        blend = (float)Math.Min(blend + dt / _stage, 1.0);
        if (blend >= 1f && _skies.Count > 0)
        {
            (from, to, blend) = (to, _skies.Dequeue(), 0f);
            _stage = SkyStage.Min + _dice.NextDouble() * (SkyStage.Max - SkyStage.Min);
        }
        if (blend >= 1f)
            from = to;

        var k = (float)(1.0 - Math.Exp(-Easing * dt));
        var (day, hour) = Calendar();
        // (The temperature follows the season and the hour, the front's own warmth or chill on top.)
        var temperature = Lerp(now.Temperature, SeasonTemperature(day, hour) + _frontWarmth, k);
        var spread = Lerp(now.Temperature - now.DewPoint, _front.Temperature - _front.DewPoint, k);
        // (Rain or snow only from a sky that can make it, starting a little after it can; as the sky leaves off, eased away, not cut.)
        var wanted = SkyRains(from, to, blend) >= 0.75f ? _front.Falling : Precipitation.None;
        var falling = wanted == Precipitation.None ? now.Rate > 0.03f ? now.Falling : Precipitation.None
            : now.Falling != Precipitation.None || (k > 0f && _dice.NextDouble() < k * 4.0) ? wanted : Precipitation.None;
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
            Rate = falling == Precipitation.None ? 0f : Lerp(now.Rate, wanted == Precipitation.None ? 0f : _front.Rate, k),
            Fog = fog,
            FogHeight = FogHeightOf(fog, temperature, dew),
            Clouds = to,
            CloudsFrom = from,
            CloudsBlend = blend,
        };
    }

    /// How far a sky can make rain or snow (0 to 1): the raining skies' share of the sky turning from one to the other.
    private static float SkyRains(string from, string to, float blend)
    {
        static float Rains(string sky) => sky switch { "Nimbostratus" or "Storm" or "Cumulonimbus" => 1f, "Layered" => 0.8f, _ => 0f };
        return Lerp(Rains(from), Rains(to), blend);
    }

    /// The skies a front brings, in order, from the one the weather's turning into now to its own (the last), as real fronts
    /// come: a warm front's cirrus thickening to a layered sky and then the rain's overcast; showers and storms building out of
    /// cumulus; rain clearing through broken stratocumulus; a clear sky clouding over by its cumulus spreading out, or by
    /// altocumulus ahead of a layered sky.
    public static IEnumerable<string> SkySequence(string from, string to)
    {
        if (from == to)
            yield break;
        bool Is(params string[] skies) => Array.IndexOf(skies, from) >= 0;
        var rainy = Is("Nimbostratus", "Storm", "Cumulonimbus");
        var fair = Is("Clear", "FairWeather", "Cumulus", "Altocumulus", "Cirrus");
        switch (to)
        {
            case "Nimbostratus":
                if (fair)
                {
                    if (from != "Cirrus")
                        yield return "Cirrus";
                    yield return "Layered";
                }
                else if (from == "Stratocumulus")
                    yield return "Layered";
                break;
            case "Storm" or "Cumulonimbus":
                if (Is("Clear", "Cirrus", "Altocumulus"))
                    yield return "Cumulus";
                break;
            case "Clear" or "FairWeather" or "Cumulus" or "Cirrus" or "Altocumulus":
                if (rainy || from == "Layered")
                    yield return "Stratocumulus";
                break;
            case "Stratocumulus":
                if (Is("Clear", "Cirrus", "Altocumulus"))
                    yield return "Cumulus";
                break;
            case "Layered":
                if (Is("Clear", "Cirrus", "Cumulus", "FairWeather"))
                    yield return "Altocumulus";
                break;
        }
        yield return to;
    }

    /// The next front to come through: clearing, unsettled, or wet (snow if it's cold enough), its wind veering round.
    private WeatherState NextFront(WeatherState now)
    {
        var (day, _) = Calendar();
        var roll = _dice.NextDouble();
        _frontWarmth = (float)(_dice.NextDouble() * 10.0 - 5.0);
        var temperature = SeasonTemperature(day, 12f) + _frontWarmth;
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

    /// What's on the ground run on. Evolving: snow lying built by snowfall (its water up to 4 mm an hour at the hardest, made fluffier
    /// snow the colder it is: 6 times as deep near freezing, up to 20 times in hard frost), settling under its own weight (faster the
    /// warmer), and melted by warm air (about half a millimetre of depth an hour for each degree over freezing), the sun and rain; the
    /// ice on the water thickening in frost by Stefan's law (slower under snow) and thawing above freezing. Fixed: both kept as they are.
    /// Either way, the ground wetted by rain and melt, and dried by warm air, wind and dry air; the hours since anything fell; and light
    /// rain's grease on the rail building as it starts and washed off by rain that keeps on hard.
    private static WeatherState Ground(WeatherState w, double dt, bool evolving)
    {
        var hours = (float)(dt / 3600.0);
        var snow = w.SnowDepth;
        var ice = w.Ice;
        var melt = 0f;
        if (evolving)
        {
            var t = w.Temperature;
            var water = 0.004f * w.Rate * hours;
            var fluff = t >= 0f ? 6f : Math.Min(6f + -t * 1.4f, 20f);
            if (w.Falling == Precipitation.Snow)
                snow += water * fluff;
            else if (w.Falling == Precipitation.Sleet)
                snow += water * 3f;
            snow -= snow * Math.Min(0.002f + 0.0004f * Math.Max(t + 10f, 0f), 0.01f) * hours;

            // (The sun's warmth on it in the middle of a clear day, once it's near thawing.)
            var (_, hour) = Calendar();
            static float Clear(string sky) => sky is "Clear" or "FairWeather" or "Cirrus" ? 1f : 0.3f;
            var clear = Lerp(Clear(w.CloudsFrom), Clear(w.Clouds), w.CloudsBlend);
            var sun = Math.Max(MathF.Cos((hour - 13f) * MathF.Tau / 24f) * 1.6f - 0.6f, 0f) * clear * (t > -3f ? 1f : 0f);
            melt = Math.Max(t, 0f) * 0.0006f + sun * 0.0012f + (w.Raining && t > 0f ? 0.003f * w.Rate : 0f);
            snow = Math.Max(snow - melt * hours, 0f);

            // (Ice: Stefan's law, h² growing with the frost's degree-days, half as fast under a blanket of snow; thawing from above.)
            var days = hours / 24f;
            if (t < 0f)
            {
                var grow = IceGrowth * IceGrowth * -t * days / (2f * Math.Max(ice, 0.005f));
                ice += grow * (snow > 0.1f ? 0.5f : 1f);
            }
            else
                ice -= (IceThaw * t + sun * 0.01f) * days;
            ice = Math.Clamp(ice, 0f, 1f);
        }
        else
            ice = FixedIce(w.Temperature);

        var wet = w.Wetness;
        if (w.Raining)
            wet += (0.4f + 1.6f * w.Rate) * hours;
        wet += melt * 60f * hours * (w.SnowDepth > 0f ? 1f : 0f);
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
        return w with { SnowDepth = snow, Wetness = wet, SinceFalling = since, Grease = grease, Ice = ice };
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
