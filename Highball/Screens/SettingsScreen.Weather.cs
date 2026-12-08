using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Settings' rows for how trains ride (General's Ride), the weather's own tab (Weather: what it's doing, fixed or evolving), and how
/// the weather and the light in the air are drawn (Graphics' Weather and light). Temperatures, wind speeds and snow depths in the
/// draft's units.
public sealed partial class SettingsScreen
{
    private static readonly string[] OffLevels = ["OFF", "LOW", "MEDIUM", "HIGH", "ULTRA"];
    private static readonly string[] LampShadowLevels = ["OFF", "2 LAMPS", "4 LAMPS", "8 LAMPS"];
    private static readonly string[] WaterLevels = ["OFF", "LOW", "MEDIUM", "HIGH"];
    private static readonly string[] WreckLevels = ["GENTLE", "REALISTIC"];
    private static readonly string[] BootLevels = ["ARCADE", "REALISTIC"];
    private static readonly string[] WeatherModes = ["Fixed", "Evolving"];
    private static readonly string[] Falling = Enum.GetNames<Sim.Precipitation>();
    private static readonly string[] FallingNames = ["NONE", "RAIN", "SNOW", "SLEET", "FREEZING RAIN"];

    /// How the cars ride and what the cab feels; how readily things go wrong; road traffic.
    private static void RideRows(Menu general, Settings s)
    {
        general.Add(new MenuItem { Label = "Ride", Heading = true });
        general.Add(new MenuItem { Label = "Car motion", Value = () => s.CarMotion ? "ON" : "OFF", OnChange = _ => s.CarMotion = !s.CarMotion });
        general.Add(new MenuItem
        {
            Label = "Cab motion",
            Value = () => s.CabMotion <= 0f ? "OFF" : $"{s.CabMotion * 100f:0}%",
            Meter = () => s.CabMotion / 2f,
            OnChange = d => s.CabMotion = MathF.Round(Math.Clamp(s.CabMotion + d * 0.1f, 0f, 2f), 1),
        });
        general.Add(new MenuItem
        {
            Label = "Head stabilization",
            Value = () => $"{s.HeadStabilisation * 100f:0}%",
            Meter = () => s.HeadStabilisation,
            Enabled = () => s.CabMotion > 0f,
            OnChange = d => s.HeadStabilisation = MathF.Round(Math.Clamp(s.HeadStabilisation + d * 0.1f, 0f, 1f), 1),
        });
        general.Add(new MenuItem { Label = "Control hints", Value = () => s.ControlHints ? "ON" : "OFF", OnChange = _ => s.ControlHints = !s.ControlHints });
        general.Add(new MenuItem
        {
            Label = "Control silhouettes",
            Value = () => s.ControlSilhouettes ? "ON" : "OFF",
            OnChange = _ => s.ControlSilhouettes = !s.ControlSilhouettes,
        });
        general.Add(Level("Wrecks", WreckLevels, () => s.Wrecks, v => s.Wrecks = v));
        general.Add(Level("Computer boot", BootLevels, () => s.ComputerBoot, v => s.ComputerBoot = v));
        general.Add(new MenuItem { Label = "Road traffic", Value = () => s.RoadTraffic ? "ON" : "OFF", OnChange = _ => s.RoadTraffic = !s.RoadTraffic });
    }

    /// The light in the air and what weather's drawn with.
    private static void WeatherEffectRows(Menu graphics, Settings s)
    {
        graphics.Add(new MenuItem { Label = "Weather and light", Heading = true });
        graphics.Add(Level("Volumetric lighting", OffLevels, () => s.VolumetricLights, v => s.VolumetricLights = v));
        graphics.Add(Level("Particles", OffLevels, () => s.Particles, v => s.Particles = v));
        graphics.Add(Level("Lamp shadows", LampShadowLevels, () => s.LampShadows, v => s.LampShadows = v));
        graphics.Add(Level("Snow and rain", CloudLevels, () => s.WeatherQuality, v => s.WeatherQuality = v));
        graphics.Add(Level("Water", WaterLevels, () => s.WaterQuality, v => s.WaterQuality = v));
        graphics.Add(new MenuItem { Label = "Lens flare", Value = () => s.LensFlare ? "ON" : "OFF", OnChange = _ => s.LensFlare = !s.LensFlare });
    }

    /// The weather: fixed as set here, or evolving from it; the air, the wind, what's falling, fog, and snow lying at the start.
    private static void WeatherRows(Menu weather, Settings s)
    {
        weather.Add(new MenuItem { Label = "Weather", Heading = true });
        weather.Add(new MenuItem
        {
            Label = "Mode",
            Value = () => s.WeatherMode.ToUpperInvariant(),
            OnChange = d => s.WeatherMode = WeatherModes[(Math.Max(Array.IndexOf(WeatherModes, s.WeatherMode), 0) + d + WeatherModes.Length) % WeatherModes.Length],
        });
        weather.Add(new MenuItem
        {
            Label = "Temperature",
            Value = () => s.Units == UnitSystem.Imperial ? $"{s.Temperature * 9f / 5f + 32f:0} °F" : $"{s.Temperature:0} °C",
            Meter = () => (s.Temperature + 30f) / 75f,
            OnChange = d => s.Temperature = Math.Clamp(s.Temperature + d, -30f, 45f),
        });
        weather.Add(new MenuItem
        {
            Label = "Humidity",
            Value = () => $"{s.Humidity * 100f:0}%",
            Meter = () => s.Humidity,
            OnChange = d => s.Humidity = MathF.Round(Math.Clamp(s.Humidity + d * 0.05f, 0.05f, 1f), 2),
        });
        weather.Add(new MenuItem { Label = "Wind", Heading = true });
        weather.Add(new MenuItem
        {
            Label = "Wind speed",
            Value = () => s.Units == UnitSystem.Imperial ? $"{s.WindSpeed * (float)Units.MphPerMetrePerSecond:0} MPH" : $"{s.WindSpeed * 3.6f:0} KM/H",
            Meter = () => s.WindSpeed / 30f,
            OnChange = d => s.WindSpeed = MathF.Round(Math.Clamp(s.WindSpeed + d, 0f, 30f)),
        });
        weather.Add(new MenuItem
        {
            Label = "Wind from",
            Value = () => $"{Compass(s.WindDirection)} · {s.WindDirection:0}°",
            OnChange = d => s.WindDirection = ((s.WindDirection + d * 22.5f) % 360f + 360f) % 360f,
        });
        weather.Add(new MenuItem
        {
            Label = "Gusts",
            Value = () => $"{s.Gustiness * 100f:0}%",
            Meter = () => s.Gustiness,
            OnChange = d => s.Gustiness = MathF.Round(Math.Clamp(s.Gustiness + d * 0.1f, 0f, 1f), 1),
        });
        weather.Add(new MenuItem { Label = "Sky", Heading = true });
        weather.Add(new MenuItem
        {
            Label = "Falling",
            Value = () => FallingNames[Math.Max(Array.IndexOf(Falling, s.Precipitation), 0)],
            OnChange = d => s.Precipitation = Falling[(Math.Max(Array.IndexOf(Falling, s.Precipitation), 0) + d + Falling.Length) % Falling.Length],
        });
        weather.Add(new MenuItem
        {
            Label = "How hard",
            Value = () => $"{s.PrecipitationRate * 100f:0}%",
            Meter = () => s.PrecipitationRate,
            Enabled = () => s.Precipitation != "None",
            OnChange = d => s.PrecipitationRate = MathF.Round(Math.Clamp(s.PrecipitationRate + d * 0.1f, 0.1f, 1f), 1),
        });
        weather.Add(new MenuItem
        {
            Label = "Fog",
            Value = () => s.Fog <= 0f ? "NONE" : $"{s.Fog * 100f:0}%",
            Meter = () => s.Fog,
            OnChange = d => s.Fog = MathF.Round(Math.Clamp(s.Fog + d * 0.1f, 0f, 1f), 1),
        });
        weather.Add(new MenuItem
        {
            Label = "Snow lying",
            Value = () => s.SnowCover <= 0f ? "NONE" : s.Units == UnitSystem.Imperial ? $"{s.SnowCover / 0.0254f:0} IN" : $"{s.SnowCover * 100f:0} CM",
            Meter = () => s.SnowCover / 1.5f,
            OnChange = d => s.SnowCover = MathF.Round(Math.Clamp(s.SnowCover + d * 0.05f, 0f, 1.5f), 2),
        });
    }

    /// A direction (degrees clockwise from north) as a compass point.
    private static string Compass(float degrees) => CompassPoints[(int)MathF.Round(degrees / 22.5f) % 16];

    private static readonly string[] CompassPoints = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
}
