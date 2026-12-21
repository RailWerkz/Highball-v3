using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Options;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Time & Weather, in a game and in the editor alike (the menu bar's Weather menu): the one place the world's date, time of day and
/// weather are set. A map of the Earth with the night across it as it is at that moment, the sun where it's overhead and the route
/// marked; the moment itself, on the clock where the player is (World.LocalTime: the time zone there; the route's railroad time beside
/// it where that's another); the date, the time and the day's presets, set on that same clock; the sunrise, sunset and daylight there;
/// then the weather. The date and time run on in a game from where they're set (World.GameClock), or are the computer's own moment,
/// matched to its clock. Fixed, the weather's as it's set here, its clouds picked; evolving, it drifts from what's set here, so what
/// it's doing now is shown, not set. Each applies at once, and is saved once a change is let go of. In a game with others the date and
/// time are set before it starts and only run on with it, not changed by anyone, the host too (World.SkyClock); joined, the weather's
/// the host's too (Sim.Weather), shown and not changed.
public sealed class TimeWeatherWindow
{
    private bool _shown, _changed;
    private (Texture2D Texture, ImTextureRef Ref)? _earth;
    private bool _earthRead;

    /// The night's colour on the map, and how dark it gets.
    private static readonly Rgba NightShade = Rgba.Hex(0x030814);
    private const float NightMost = 0.78f;

    private static readonly Rgba Hairline = Rgba.Hex(0x2E3138);

    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            Sfx.Toggle();
        }
    }

    /// Drawn where it's shown: the player at a place on Earth; locked, the host's (joined); the clock locked, a game with others.
    public void Draw(double latitude, double longitude, bool locked, Where where, bool clockLocked = false)
    {
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }

        if (!_shown)
            return;
        var width = S(460f);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * 0.5f, ImGuiCond.FirstUseEver, new float2(0.5f, 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var open = ImGui.Begin("Time & Weather", ref _shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize);
        ImGui.PopStyleVar();
        if (!open)
        {
            ImGui.End();
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        // (The moment on the clock where the player is.)
        var (_, here) = LocalTime.RailroadClock(latitude, longitude);
        var local = LocalTime.At(SkyClock.Now, here);
        var now = new SkyMoment(local.Year, local.Month, local.Day, (float)local.TimeOfDay.TotalHours, here.Id);
        var zone = here.GetUtcOffset(local).TotalHours;
        Map(width, latitude, longitude, zone, now);

        // The moment: its time large, its date and clock beside it.
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos() + new float2(0f, S(4f));
        var time = LocalTime.Clock(now.SkyHour);
        var timeSize = Canvas.TextSize(Bold, S(30f), time);
        Canvas.Text(list, Bold, S(30f), at, Text, time);
        var date = new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay);
        var right = at.X + timeSize.X + S(14f);
        Canvas.Text(list, Medium, S(15f), new float2(right, at.Y + S(3f)), Text, date.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture));
        // (Its zone, and, where it's not the route's, the route's railroad time.)
        var (letter, railroad) = LocalTime.Route;
        var clock = $"{(here.IsDaylightSavingTime(local) ? here.DaylightName : here.StandardName)}  ·  {LocalTime.OffsetName(zone)}";
        if (railroad.Id != here.Id)
            clock += $"  ·  Railroad {LocalTime.At(SkyClock.Now, railroad).ToString("HH:mm", CultureInfo.InvariantCulture)} {letter}T";
        Canvas.Text(list, Regular, S(13f), new float2(right, at.Y + S(21f)), TextDim, clock);
        ImGui.Dummy(new float2(width, timeSize.Y + S(8f)));

        var s = Settings.Current;
        var held = locked || clockLocked;
        ImGui.BeginDisabled(held);

        // (Matched to the computer's clock: the date and time its own, not set here.)
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Set here##clockmode", !s.SkyMatchComputer, half, Accent) && !held && s.SkyMatchComputer)
            (s.SkyMatchComputer, _changed) = (false, true);
        ImGui.SameLine();
        if (Segment("Match computer clock##clockmode", s.SkyMatchComputer, half, Accent) && !held && !s.SkyMatchComputer)
            (s.SkyMatchComputer, _changed) = (true, true);
        if (s.SkyMatchComputer && !held)
            GameClock.Run(0.0);
        ImGui.BeginDisabled(s.SkyMatchComputer);

        Section("Date");
        var (year, month, day) = ((float)now.SkyYear, (float)now.SkyMonth, (float)now.SkyDay);
        Slider("##weatheryear", "Year", ref year, 1900f, 2100f, width, "", !held, v => $"{v:0}");
        Slider("##weathermonth", "Month", ref month, 1f, 12f, width, "", !held, v => LocalTime.MonthName((int)MathF.Round(v)));
        var (y, m) = ((int)MathF.Round(year), (int)MathF.Round(month));
        Slider("##weatherday", "Day", ref day, 1f, DateTime.DaysInMonth(y, m), width, "", !held, v => $"{v:0}");
        var d = Math.Clamp((int)MathF.Round(day), 1, DateTime.DaysInMonth(y, m));
        if (!held && (y, m, d) != (now.SkyYear, now.SkyMonth, now.SkyDay))
            SetLocal(s, new DateTime(y, m, d).AddHours(now.SkyHour), here);

        Section("Time");
        var hour = now.SkyHour;
        Slider("##weatherhour", "Time", ref hour, 0f, 24f, width, "", !held, v => LocalTime.Clock(v));
        // (Only where it's moved: the clock runs on by the second, not to be held to the minute.)
        if (!held && hour != now.SkyHour)
            SetLocal(s, new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay).AddHours(MathF.Round(hour * 60f) / 60f % 24f), here);
        var presets = Lighting.Presets;
        var each = new float2((width - S(8f) * (presets.Length - 1)) / presets.Length, 0f);
        for (var k = 0; k < presets.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{presets[k]}##weatherpreset", false, each, Accent) && !held && Lighting.PresetHour(presets[k], latitude, longitude, now, here) is { } presetHour)
                SetLocal(s, new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay).AddHours(presetHour), here);
        }

        ImGui.EndDisabled();
        ImGui.EndDisabled();
        Section("Sun");
        SunFacts(width, latitude, longitude, here, now);

        Weather(width, s, locked, where);
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The weather: its mode; fixed, each of it as set and the clouds picked; evolving, what it's doing now.
    private void Weather(float width, Settings s, bool locked, Where where)
    {
        Section("Weather");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        ImGui.BeginDisabled(locked);
        if (Segment("Fixed##weathermode", s.WeatherMode != "Evolving", half, Accent) && !locked && s.WeatherMode == "Evolving")
            (s.WeatherMode, _changed) = ("Fixed", true);
        ImGui.SameLine();
        if (Segment("Evolving##weathermode", s.WeatherMode == "Evolving", half, Accent) && !locked && s.WeatherMode != "Evolving")
            (s.WeatherMode, _changed) = ("Evolving", true);
        ImGui.EndDisabled();

        // (Joined, or evolving: what the weather's doing now, as the host has it.)
        if (locked || s.WeatherMode == "Evolving")
        {
            Now(width);
            return;
        }

        SettingMenus.Items(Page.Weather, where, locked, setting => setting.Label != "Mode");

        // (The sky's clouds, by preset: three to a row.)
        ImGui.SeparatorText("Clouds");
        var skies = CloudPreset.All;
        var third = new float2((width - S(8f) * 2f) / 3f, 0f);
        for (var k = 0; k < skies.Length; k++)
        {
            if (k % 3 != 0)
                ImGui.SameLine();
            if (Segment($"{skies[k].Label}##weatherclouds", s.Clouds == skies[k].Id, third, Accent) && s.Clouds != skies[k].Id)
                (s.Clouds, _changed) = (skies[k].Id, true);
        }

    }

    /// What the weather's doing now (Sim.Weather.Now), each a figure under its name, four to a row.
    private static void Now(float width)
    {
        var w = Sim.Weather.Now;
        var imperial = Settings.Current.Units == UnitSystem.Imperial;
        var falling = w.Falling == Sim.Precipitation.None ? "None" : $"{w.Falling} · {w.Rate * 100f:0}%";
        (string, string)[] facts =
        [
            ("Temperature", imperial ? $"{w.Temperature * 9f / 5f + 32f:0} °F" : $"{w.Temperature:0} °C"),
            ("Humidity", $"{w.Humidity * 100f:0}%"),
            ("Wind", imperial ? $"{w.WindSpeed * (float)Units.MphPerMetrePerSecond:0} mph" : $"{w.WindSpeed * 3.6f:0} km/h"),
            ("From", $"{w.WindFrom:0}°"),
            ("Falling", falling),
            ("Fog", w.Fog <= 0f ? "None" : $"{w.Fog * 100f:0}%"),
            ("Snow", w.SnowDepth <= 0f ? "None" : imperial ? $"{w.SnowDepth / 0.0254f:0} in" : $"{w.SnowDepth * 100f:0} cm"),
            ("Clouds", CloudPreset.Find(w.Clouds).Label),
        ];
        var list = ImGui.GetWindowDrawList();
        var column = width / 4f;
        for (var row = 0; row < facts.Length; row += 4)
        {
            var at = ImGui.GetCursorScreenPos();
            for (var k = row; k < Math.Min(row + 4, facts.Length); k++)
            {
                var x = at.X + column * (k - row);
                Canvas.Text(list, Regular, S(12f), new float2(x, at.Y), TextDim, facts[k].Item1);
                Canvas.Text(list, Bold, S(15f), new float2(x, at.Y + S(16f)), Text, facts[k].Item2);
            }

            ImGui.Dummy(new float2(width, S(38f)));
        }
    }

    /// The Earth, night across it as it is at the moment, the sun overhead where it's noon and the route marked.
    private void Map(float width, double latitude, double longitude, double zone, SkyMoment now)
    {
        var size = new float2(width, width * 0.5f);
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var max = min + size;
        var list = ImGui.GetWindowDrawList();
        if (Earth() is { } earth)
            list.AddImage(earth, min, max, null, null, Rgba.White);
        else
            list.AddRectFilled(min, max, Rgba.Hex(0x15283C));

        // (The night: how far each point of a grid over the map has the sun under its horizon, the cells between shaded smoothly from
        // their corners, clear by day, darkening through twilight to full night twelve degrees down.)
        var (sunLatitude, sunLongitude) = SunPosition.Overhead(now.SkyYear, now.SkyMonth, now.SkyDay, now.SkyHour, zone);
        const int Across = 96, Down = 48;
        var (sinSun, cosSun) = Math.SinCos(sunLatitude * Math.PI / 180.0);
        Span<float> shade = stackalloc float[(Across + 1) * (Down + 1)];
        for (var j = 0; j <= Down; j++)
        {
            var (sinLat, cosLat) = Math.SinCos((90.0 - j * 180.0 / Down) * Math.PI / 180.0);
            for (var i = 0; i <= Across; i++)
            {
                var turn = (-180.0 + i * 360.0 / Across - sunLongitude) * Math.PI / 180.0;
                var height = Math.Asin(Math.Clamp(sinLat * sinSun + cosLat * cosSun * Math.Cos(turn), -1.0, 1.0)) * 180.0 / Math.PI;
                var t = (float)Math.Clamp((0.5 - height) / 12.5, 0.0, 1.0);
                shade[j * (Across + 1) + i] = t * t * (3f - 2f * t) * NightMost;
            }
        }

        var cell = new float2(size.X / Across, size.Y / Down);
        for (var j = 0; j < Down; j++)
            for (var i = 0; i < Across; i++)
            {
                var (a, b) = (shade[j * (Across + 1) + i], shade[j * (Across + 1) + i + 1]);
                var (c, e) = (shade[(j + 1) * (Across + 1) + i + 1], shade[(j + 1) * (Across + 1) + i]);
                if (a + b + c + e <= 0f)
                    continue;
                var low = min + new float2(i * cell.X, j * cell.Y);
                list.AddRectFilledMultiColor(low, low + cell, NightShade.WithAlpha(a), NightShade.WithAlpha(b), NightShade.WithAlpha(c), NightShade.WithAlpha(e));
            }

        float2 Place(double lat, double lon) => min + new float2((float)((lon + 180.0) / 360.0) * size.X, (float)((90.0 - lat) / 180.0) * size.Y);

        // (The sun, a soft glow round a bright disc; the route, a ring in the accent.)
        var sun = Place(sunLatitude, sunLongitude);
        list.AddCircleFilled(sun, S(11f), Rgba.Hex(0xFFD978, 0.18f));
        list.AddCircleFilled(sun, S(7f), Rgba.Hex(0xFFD978, 0.35f));
        list.AddCircleFilled(sun, S(4.5f), Rgba.Hex(0xFFE9A8));
        var route = Place(latitude, longitude);
        list.AddCircleFilled(route, S(6f), Rgba.Black.WithAlpha(0.45f));
        list.AddCircle(route, S(5f), Accent, 0, S(2f));
        list.AddCircleFilled(route, S(2f), Accent);
        list.AddRect(min, max, Hairline, 0f, ImDrawFlags.None, 1f);
    }

    /// The Earth's picture let go, as the screen it's on is left.
    public void Dispose()
    {
        if (_earth is { } earth)
        {
            Game.Instance.RemoveTexture(earth.Ref);
            RailWerkz.Vulkan.Gpu.Defer(earth.Texture.Dispose);
        }

        (_earth, _earthRead) = (null, false);
    }

    /// The Earth's picture (NASA's Blue Marble), read the first time it's wanted.
    private ImTextureRef? Earth()
    {
        if (!_earthRead)
        {
            _earthRead = true;
            try
            {
                var texture = Texture2D.Load("Sky/Planets/2k_earth.jpg", false, true);
                _earth = (texture, Game.Instance.AddTexture(texture));
            }
            catch (Exception e)
            {
                RailWerkz.Core.Logging.Log.Warn($"Earth map: {e.Message}");
            }
        }

        return _earth?.Ref;
    }

    /// The date and time set as a moment on the player's clock (here: its zone), kept on the route's.
    private void SetLocal(Settings s, DateTime local, TimeZoneInfo here)
    {
        var route = LocalTime.ToRoute(local, here);
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, _changed) = (route.Year, route.Month, route.Day, (float)route.TimeOfDay.TotalHours, true);
    }

    /// The day where the player is (on its clock, here): sunrise, sunset, how long it's light, and how high the sun is now.
    private static void SunFacts(float width, double latitude, double longitude, TimeZoneInfo here, SkyMoment s)
    {
        var zone = here.GetUtcOffset(new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay).AddHours(s.SkyHour)).TotalHours;
        var noonZone = here.GetUtcOffset(new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay, 12, 0, 0)).TotalHours;
        var day = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, 12.0, noonZone);
        var now = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, zone);
        static string At(double hour) => LocalTime.Clock((float)((hour % 24.0 + 24.0) % 24.0));
        (string, string)[] facts;
        if (double.IsNaN(day.Sunrise))
        {
            var up = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, day.SolarNoon, noonZone).Elevation > 0f;
            facts = [("Sunrise", "None"), ("Sunset", "None"), ("Daylight", up ? "All day" : "None")];
        }
        else
        {
            var minutes = (int)Math.Round((day.Sunset - day.Sunrise) * 60.0);
            facts = [("Sunrise", At(day.Sunrise)), ("Sunset", At(day.Sunset)), ("Daylight", $"{minutes / 60}h {minutes % 60:00}m")];
        }

        facts = [.. facts, ("Sun now", now.Elevation >= 0f ? $"{now.Elevation:0}° up" : $"{-now.Elevation:0}° down")];
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var column = width / facts.Length;
        for (var k = 0; k < facts.Length; k++)
        {
            var x = at.X + column * k;
            Canvas.Text(list, Regular, S(12f), new float2(x, at.Y), TextDim, facts[k].Item1);
            Canvas.Text(list, Bold, S(17f), new float2(x, at.Y + S(17f)), Text, facts[k].Item2);
        }

        ImGui.Dummy(new float2(width, S(40f)));
    }
}
