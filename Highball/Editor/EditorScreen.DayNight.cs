using Brutal.ImGuiApi;
using Highball.App;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// View > Day n Nite: the time of day the world's lit at. A map of the Earth with the night across it as it is at that moment (and
/// twilight fading into it), the sun where it's overhead and the route marked; the moment itself, on the region's clock; the region,
/// whose daylight saving the clock keeps; the date, the time and the day's presets; and the route's sunrise, sunset and daylight.
public sealed partial class EditorScreen
{
    private bool _showDayNight;
    private (Texture2D Texture, ImTextureRef Ref)? _earth;
    private bool _earthRead;

    /// The night's colour on the map, and how dark it gets.
    private static readonly Rgba NightShade = Rgba.Hex(0x030814);
    private const float NightMost = 0.78f;

    private void DrawDayNightWindow()
    {
        var width = S(460f);
        if (!BeginPanel("Day n Nite", width, ref _showDayNight))
        {
            ImGui.End();
            return;
        }

        var s = Settings.Current;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));

        // (Where the route is; before its ground's open, where the map's looking.)
        var (latitude, longitude) = _world.Lighting is { } lighting ? (lighting.Latitude, lighting.Longitude) : (Lat(_y), Lon(_x));
        var zone = LocalTime.Offset(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour);
        DayNightMap(width, latitude, longitude, zone);

        // The moment: its time large, its date and clock beside it.
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos() + new float2(0f, S(4f));
        var time = Screens.SettingsScreen.Clock(s.SkyHour);
        var timeSize = Canvas.TextSize(Bold, S(30f), time);
        Canvas.Text(list, Bold, S(30f), at, Text, time);
        var date = new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay);
        var right = at.X + timeSize.X + S(14f);
        Canvas.Text(list, Medium, S(15f), new float2(right, at.Y + S(3f)), Text, date.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
        Canvas.Text(list, Regular, S(13f), new float2(right, at.Y + S(21f)), TextDim,
            $"{LocalTime.ClockName(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour)}  ·  {LocalTime.OffsetName(zone)}");
        ImGui.Dummy(new float2(width, timeSize.Y + S(8f)));

        Section("Region");
        RegionPick(width);

        Section("Date");
        var (year, month, day) = ((float)s.SkyYear, (float)s.SkyMonth, (float)s.SkyDay);
        Slider("##daynightyear", "Year", ref year, 1900f, 2100f, width, "", true, v => $"{v:0}");
        Slider("##daynightmonth", "Month", ref month, 1f, 12f, width, "", true,
            v => System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName((int)MathF.Round(v)));
        var (y, m) = ((int)MathF.Round(year), (int)MathF.Round(month));
        Slider("##daynightday", "Day", ref day, 1f, DateTime.DaysInMonth(y, m), width, "", true, v => $"{v:0}");
        var d = Math.Clamp((int)MathF.Round(day), 1, DateTime.DaysInMonth(y, m));
        if ((y, m, d) != (s.SkyYear, s.SkyMonth, s.SkyDay))
            (s.SkyYear, s.SkyMonth, s.SkyDay, _settingsChanged) = (y, m, d, true);

        Section("Time");
        var hour = s.SkyHour;
        Slider("##daynighthour", "Time", ref hour, 0f, 24f, width, "", true, v => Screens.SettingsScreen.Clock(v));
        hour = MathF.Round(hour * 60f) / 60f % 24f;
        if (hour != s.SkyHour)
            (s.SkyHour, _settingsChanged) = (hour, true);
        var presets = Lighting.Presets;
        var each = new float2((width - S(8f) * (presets.Length - 1)) / presets.Length, 0f);
        for (var k = 0; k < presets.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{presets[k]}##daynightpreset", false, each, Accent) && Lighting.PresetHour(presets[k], latitude, longitude) is { } presetHour)
                (s.SkyHour, _settingsChanged) = ((float)presetHour, true);
        }

        // (The sky's clouds, by preset: three to a row.)
        Section("Clouds");
        var skies = CloudPreset.All;
        var third = new float2((width - S(8f) * 2f) / 3f, 0f);
        for (var k = 0; k < skies.Length; k++)
        {
            if (k % 3 != 0)
                ImGui.SameLine();
            if (Segment($"{skies[k].Label}##daynightclouds", s.Clouds == skies[k].Id, third, Accent) && s.Clouds != skies[k].Id)
                (s.Clouds, _settingsChanged) = (skies[k].Id, true);
        }

        Section("Sun");
        SunFacts(width, latitude, longitude, zone);

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Earth, night across it as it is at the moment set, the sun overhead where it's noon and the route marked.
    private void DayNightMap(float width, double latitude, double longitude, double zone)
    {
        var s = Settings.Current;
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
        var (sunLatitude, sunLongitude) = SunPosition.Overhead(s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, zone);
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
        list.AddRect(min, max, Edge, 0f, ImDrawFlags.None, 1f);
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

    /// The region the clock's set in, from the world's time zones by name.
    private void RegionPick(float width)
    {
        var s = Settings.Current;
        var region = LocalTime.Region;
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo("##daynightregion", region.DisplayName))
            return;
        foreach (var zone in LocalTime.Regions)
        {
            var chosen = zone.Id == region.Id;
            if (ImGui.Selectable(zone.DisplayName, chosen) && !chosen)
                (s.SkyRegion, _settingsChanged) = (zone.Id, true);
            if (chosen)
                ImGui.SetItemDefaultFocus();
        }

        ImGui.EndCombo();
    }

    /// The route's day: sunrise, sunset, how long it's light, and how high the sun is now.
    private static void SunFacts(float width, double latitude, double longitude, double zone)
    {
        var s = Settings.Current;
        var noonZone = LocalTime.Offset(s.SkyYear, s.SkyMonth, s.SkyDay, 12.0);
        var day = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, 12.0, noonZone);
        var now = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, zone);
        static string At(double hour) => Screens.SettingsScreen.Clock((float)((hour % 24.0 + 24.0) % 24.0));
        (string, string)[] facts;
        if (double.IsNaN(day.Sunrise))
        {
            var up = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, day.SolarNoon, noonZone).Elevation > 0f;
            facts = [("Sunrise", "None"), ("Sunset", "None"), ("Daylight", up ? "All day" : "None")];
        }
        else
        {
            var light = day.Sunset - day.Sunrise;
            var minutes = (int)Math.Round(light * 60.0);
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
