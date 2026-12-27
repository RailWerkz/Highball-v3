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

/// Time & Weather, in a game and in the editor alike (the menu bar's Weather menu), across the foot of the screen (FootPanel), the sky
/// in sight over it: the one place the world's date, time of day and weather are set. At its left a map of the Earth with the night
/// across it as it is at that moment, the sun where it's overhead and the route marked; the moment itself, on the clock where the player
/// is (World.LocalTime: the time zone there; the route's railroad time beside it where that's another), set here or matched to the
/// computer's; how long it's light that day, and how high the sun is. Beside it the day from midnight to midnight, as light as it is
/// there, dragged to set the time; the day's presets and the date, set on that same clock; then the weather. The date and time run on in
/// a game from where they're set (World.GameClock), or are the computer's own moment. Fixed, the weather's as it's set here, its clouds
/// picked by their pictures (Content/UI/Clouds); evolving, it drifts from what's set here, so what it's doing now is shown, not set.
/// Each applies at once, and is saved once a change is let go of. In a game with others the date and time are set before it starts and
/// only run on with it, not changed by anyone, the host too (World.SkyClock); joined, the weather's the host's too (Sim.Weather), shown
/// and not changed.
public sealed class TimeWeatherWindow
{
    private readonly FootPanel _panel = new(446f, 446f);
    private bool _shown, _changed;

    /// Where it is, for what's to keep clear of it.
    public FootPanel Panel => _panel;

    /// The skies' pictures (none: no file), read as they're first wanted.
    private readonly Dictionary<string, (Texture2D Texture, ImTextureRef Ref)?> _skies = [];
    private (Texture2D Texture, ImTextureRef Ref)? _earth;
    private bool _earthRead;

    /// The night's colour on the map, and how dark it gets.
    private static readonly Rgba NightShade = Rgba.Hex(0x030814);
    private const float NightMost = 0.78f;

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

    /// Drawn where it's shown, between top and bottom, clear of a panel down the screen's right (covered): the player at a place on
    /// Earth; locked, the host's (joined); the clock locked, a game with others.
    public void Draw(float2 size, float top, float bottom, float covered, double latitude, double longitude, bool locked, bool clockLocked = false)
    {
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }

        if (_panel.Ousted(_shown))
            _shown = false;
        if (!_panel.Seen)
            return;
        _panel.Draw("##timeweather", size, top, bottom, covered, _shown, (draw, at, k, _) =>
        {
            const float Left = 14f, Map = 490f, Inner = 530f, Right = 1873f;
            // (The moment on the clock where the player is.)
            var (_, here) = LocalTime.RailroadClock(latitude, longitude);
            var local = LocalTime.At(SkyClock.Now, here);
            var now = new SkyMoment(local.Year, local.Month, local.Day, (float)local.TimeOfDay.TotalHours, here.Id);
            var zone = here.GetUtcOffset(local).TotalHours;
            var s = Settings.Current;
            var held = locked || clockLocked;

            this.Map(draw, at + new float2(Left, 17f) * k, new float2(Map, Map * 0.5f) * k, k, latitude, longitude, zone, now);
            Moment(draw, at + new float2(Left, 274f) * k, k, local, here, now, zone);
            var clock = new Column(draw, at + new float2(Left, 342f) * k, Map * k, k);
            ImGui.BeginDisabled(held);
            if (clock.Keys("clockmode", new KeyOf("Set here", !s.SkyMatchComputer), new KeyOf("Match computer clock", s.SkyMatchComputer)) is var mode and >= 0 && !held && mode == 1 != s.SkyMatchComputer)
                (s.SkyMatchComputer, _changed) = (mode == 1, true);
            ImGui.EndDisabled();
            if (s.SkyMatchComputer && !held)
                GameClock.Run(0.0);
            var (sunrise, sunset, daylight, sun) = Sun(latitude, longitude, here, now);
            clock.Pair(a => a.Reading("Daylight", daylight), b => b.Reading("Sun now", sun));

            held |= s.SkyMatchComputer;
            ImGui.BeginDisabled(held);
            Day(draw, at + new float2(Inner, 21f) * k, (Right - Inner) * k, k, latitude, longitude, here, now, sunrise, sunset, held, s);
            Date(draw, at + new float2(Inner, 92f) * k, (Right - Inner) * k, k, latitude, longitude, here, now, held, s);
            ImGui.EndDisabled();

            Weather(draw, at + new float2(Inner, 138f) * k, (Right - Inner) * k, k, s, locked);
            if (SidePanel.Cross(draw, at + new float2(1910f, 6f) * k, k))
                Shown = false;
        });
    }

    /// The moment: its time large, its date and clock beside it.
    private static void Moment(ImDrawListPtr draw, float2 at, float k, DateTime local, TimeZoneInfo here, SkyMoment now, double zone)
    {
        var (time, type) = (LocalTime.Clock(now.SkyHour), 42f * k * HeadingScale);
        var box = Canvas.TextSize(PlateFont, type, time);
        draw.AddText(PlateFont, type, at + new float2(0f, 30f * k - box.Y * 0.5f), Text, time);
        var x = at.X + box.X + 16f * k;
        Instruments.Words(draw, 15f * k, new float2(x, at.Y + 11f * k), Text, local.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture));
        // (Its zone, and, where it's not the route's, the route's railroad time.)
        var (letter, railroad) = LocalTime.Route;
        var clock = $"{(here.IsDaylightSavingTime(local) ? here.DaylightName : here.StandardName)}, {LocalTime.OffsetName(zone)}";
        if (railroad.Id != here.Id)
            clock += $", railroad {LocalTime.At(SkyClock.Now, railroad).ToString("HH:mm", CultureInfo.InvariantCulture)} {letter}T";
        Instruments.Clipped(draw, WordFont, 14f * k, new float2(x, at.Y + 31f * k), at.X + 490f * k, TextDim, clock);
    }

    /// How light the sky is with the sun so high (degrees over the horizon), as a colour.
    private static Rgba Light(float height)
    {
        ReadOnlySpan<(float At, uint Colour)> steps = [(-16f, 0x070B18), (-9f, 0x0B1430), (-4f, 0x5B4A63), (0f, 0xD98A55), (6f, 0x86B0D8), (35f, 0xA9D0F0)];
        if (height <= steps[0].At)
            return Rgba.Hex(steps[0].Colour);
        for (var i = 1; i < steps.Length; i++)
            if (height < steps[i].At)
                return Rgba.Mix(Rgba.Hex(steps[i - 1].Colour), Rgba.Hex(steps[i].Colour), (height - steps[i - 1].At) / (steps[i].At - steps[i - 1].At));
        return Rgba.Hex(steps[^1].Colour);
    }

    /// The day from midnight to midnight, as light as it is there: clicked or dragged along to set the time, the wheel over it a quarter
    /// of an hour.
    private void Day(ImDrawListPtr draw, float2 at, float width, float k, double latitude, double longitude, TimeZoneInfo here, SkyMoment now, double sunrise, double sunset,
        bool held, Settings s)
    {
        const int Pieces = 96;
        var max = at + new float2(width, 42f * k);
        Span<Rgba> light = stackalloc Rgba[Pieces + 1];
        for (var i = 0; i <= Pieces; i++)
        {
            var hour = i * 24.0 / Pieces;
            light[i] = Light(SunPosition.At(latitude, longitude, now.SkyYear, now.SkyMonth, now.SkyDay, hour,
                here.GetUtcOffset(new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay).AddHours(hour)).TotalHours).Elevation);
        }

        for (var i = 0; i < Pieces; i++)
            draw.AddRectFilledMultiColor(new float2(at.X + width * i / Pieces, at.Y), new float2(at.X + width * (i + 1) / Pieces, max.Y), light[i], light[i + 1], light[i + 1], light[i]);
        Bevel(draw, at, max, null, true);
        void Mark(double hour, string words)
        {
            if (double.IsNaN(hour))
                return;
            hour = (hour % 24.0 + 24.0) % 24.0;
            var x = at.X + width * (float)(hour / 24.0);
            for (var y = at.Y + 2f * k; y < max.Y - 2f * k; y += 8f * k)
                draw.AddLine(new float2(x, y), new float2(x, MathF.Min(y + 4f * k, max.Y - k)), Rgba.White.WithAlpha(0.7f), k);
            var text = $"{words} {LocalTime.Clock((float)hour)}";
            var left = x + 7f * k + Canvas.TextSize(Mono, 13f * k, text).X > max.X ? -7f * k - Canvas.TextSize(Mono, 13f * k, text).X : 7f * k;
            draw.AddText(Mono, 13f * k, new float2(x + left + k, at.Y + 14f * k), Rgba.Black.WithAlpha(0.8f), text);
            draw.AddText(Mono, 13f * k, new float2(x + left, at.Y + 13f * k), Rgba.White, text);
        }

        Mark(sunrise, "Sunrise");
        Mark(sunset, "Sunset");
        for (var h = 0; h <= 24; h += 3)
        {
            var x = at.X + width * h / 24f;
            draw.AddRectFilled(new float2(x, max.Y + 3f * k), new float2(x + MathF.Max(1f, MathF.Floor(k)), max.Y + 9f * k), TextDim);
            Instruments.Figures(draw, 12.5f * k, new float2(x, max.Y + 10f * k), TextDim, $"{h:00}:00", h == 0 ? Align.Left : h == 24 ? Align.Right : Align.Center);
        }

        ImGui.SetCursorScreenPos(at - new float2(6f, 4f) * k);
        ImGui.InvisibleButton("##daybar", new float2(width + 12f * k, 50f * k));
        ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
        WidgetSounds.Quiet();
        var set = now.SkyHour;
        if (ImGui.IsItemActive())
            set = Math.Clamp((ImGui.GetIO().MousePos.X - at.X) / width, 0f, 1f) * 24f;
        else if (ImGui.IsItemHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0f)
            set = (MathF.Round(set * 4f + MathF.Sign(wheel)) / 4f + 24f) % 24f;
        var minutes = Math.Min((int)MathF.Round(set * 60f), 24 * 60 - 1);
        // (Only where it's moved: the clock runs on by the second, not to be held to the minute.)
        if (!held && set != now.SkyHour && minutes != (int)(now.SkyHour * 60f))
        {
            if (minutes / 30 != (int)(now.SkyHour * 2f))
                Sfx.Slider();
            SetLocal(s, new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay).AddMinutes(minutes), here);
        }

        var hand = at.X + width * now.SkyHour / 24f;
        Bevel(draw, new float2(hand - 6f * k, at.Y - 4f * k), new float2(hand + 6f * k, max.Y + 4f * k), held ? Raised : Accent, false);
    }

    /// The day's presets, and the date: its day, month and year, each stepped back or on.
    private void Date(ImDrawListPtr draw, float2 at, float width, float k, double latitude, double longitude, TimeZoneInfo here, SkyMoment now, bool held, Settings s)
    {
        var presets = new Column(draw, at, 400f * k, k);
        var keys = Lighting.Presets.Select(p => new KeyOf(p)).ToArray();
        if (presets.Keys("weatherpreset", keys) is var preset and >= 0 && !held && Lighting.PresetHour(Lighting.Presets[preset], latitude, longitude, now, here) is { } hour)
            SetLocal(s, new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay).AddHours(hour), here);

        var x = at.X + width;
        var date = new DateTime(now.SkyYear, now.SkyMonth, now.SkyDay);
        int Step(string id, string words, float wide)
        {
            x -= wide * k;
            var (y, key) = (at.Y, 28f * k);
            var by = Arrow(draw, $"##{id}back", new float2(x, y), k, true) ? -1 : Arrow(draw, $"##{id}on", new float2(x + wide * k - key, y), k, false) ? 1 : 0;
            Bevel(draw, new float2(x + key + 2f * k, y), new float2(x + wide * k - key - 2f * k, y + 32f * k), Well, true);
            Instruments.Figures(draw, 14f * k, new float2(x + wide * 0.5f * k, y + 8f * k), held ? TextFaint : Text, words, Align.Center);
            x -= 14f * k;
            return by;
        }

        var year = Step("weatheryear", $"{date.Year}", 130f);
        var month = Step("weathermonth", LocalTime.MonthName(date.Month), 168f);
        var day = Step("weatherday", $"{date.Day}", 112f);
        Instruments.Words(draw, 14f * k, new float2(x - Canvas.TextSize(WordFont, 14f * k, "Date").X, at.Y + 8f * k), TextDim, "Date");
        if (held || year + month + day == 0)
            return;
        var to = date.AddYears(year).AddMonths(month).AddDays(day);
        if (to.Year is >= 1900 and <= 2100)
            SetLocal(s, to.AddHours(now.SkyHour), here);
    }

    /// A key with an arrow on it, stepping again while it's held.
    private static bool Arrow(ImDrawListPtr draw, string id, float2 at, float k, bool left)
    {
        ImGui.PushItemFlag(ImGuiItemFlags.ButtonRepeat, true);
        var pressed = Instruments.Key(draw, id, "", at, at + new float2(28f, 32f) * k, k, false);
        ImGui.PopItemFlag();
        Canvas.Arrow(draw, at + new float2(14f, 16f) * k, 9f * k, ImGui.GetStyle().Alpha < 0.99f ? TextFaint : Text, left);
        return pressed;
    }

    /// The day where the player is (on its clock, here): sunrise and sunset (hours; NaN, none), how long it's light, and how high the sun is.
    private static (double Sunrise, double Sunset, string Daylight, string Sun) Sun(double latitude, double longitude, TimeZoneInfo here, SkyMoment s)
    {
        var zone = here.GetUtcOffset(new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay).AddHours(s.SkyHour)).TotalHours;
        var noonZone = here.GetUtcOffset(new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay, 12, 0, 0)).TotalHours;
        var day = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, 12.0, noonZone);
        var now = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, zone).Elevation;
        string daylight;
        if (double.IsNaN(day.Sunrise))
            daylight = SunPosition.At(latitude, longitude, s.SkyYear, s.SkyMonth, s.SkyDay, day.SolarNoon, noonZone).Elevation > 0f ? "All day" : "None";
        else
        {
            var minutes = (int)Math.Round((day.Sunset - day.Sunrise) * 60.0);
            daylight = $"{minutes / 60}h {minutes % 60:00}m";
        }

        return (day.Sunrise, day.Sunset, daylight, now >= 0f ? $"{now:0}° up" : $"{-now:0}° down");
    }

    /// The weather: fixed or evolving, the sky's clouds by their pictures, and (fixed) each of the rest as set, or what it's doing now.
    private void Weather(ImDrawListPtr draw, float2 at, float width, float k, Settings s, bool locked)
    {
        // (Joined, or evolving: what the weather's doing now, as the host has it.)
        var evolving = s.WeatherMode == "Evolving";
        var shown = locked || evolving;
        draw.AddText(PlateFont, 16.5f * k * HeadingScale, at + new float2(0f, 7f * k), Accent, "Clouds");
        ImGui.BeginDisabled(locked);
        var modes = new Column(draw, at + new float2(width - 260f * k, 0f), 260f * k, k);
        if (modes.Keys("weathermode", new KeyOf("Fixed", !evolving), new KeyOf("Evolving", evolving)) is var mode and >= 0 && !locked && mode == 1 != evolving)
            (s.WeatherMode, _changed) = (mode == 1 ? "Evolving" : "Fixed", true);
        ImGui.EndDisabled();

        var skies = CloudPreset.All;
        var sky = shown ? CloudPreset.Find(Sim.Weather.Now.SkyNow).Id : s.Clouds;
        var each = (width + 4f * k) / skies.Length;
        for (var i = 0; i < skies.Length; i++)
        {
            var (a, on) = (at + new float2(i * each, 36f * k), string.Equals(skies[i].Id, sky, StringComparison.OrdinalIgnoreCase));
            var b = a + new float2(each - 4f * k, 95f * k);
            ImGui.SetCursorScreenPos(a);
            ImGui.BeginDisabled(shown);
            if (ImGui.InvisibleButton($"##clouds{skies[i].Id}", b - a) && !shown && !on)
                (s.Clouds, _changed) = (skies[i].Id, true);
            var hovered = ImGui.IsItemHovered();
            ImGui.EndDisabled();
            Bevel(draw, a, b, on ? Well : hovered ? RaisedHover : Raised, on);
            var fade = shown && !on ? 0.35f : 1f;
            if (Sky(skies[i].Id) is { } picture)
                draw.AddImage(picture, a + new float2(4f, 4f) * k, new float2(b.X - 4f * k, a.Y + 66f * k), null, null, Rgba.White.WithAlpha(fade));
            Instruments.Words(draw, 14f * k, new float2((a.X + b.X) * 0.5f, a.Y + 71f * k), on ? Accent : Text.WithAlpha(fade), skies[i].Label, Align.Center);
            if (on)
                draw.AddRect(a, b, Accent, 0f, ImDrawFlags.None, 2f * k);
        }

        var under = at + new float2(0f, 142f * k);
        if (shown)
            Now(draw, under, width, k);
        else
            Set(draw, under, width, k, s);
    }

    /// A setting of the weather's (Options.SettingList), by its name.
    private static T Of<T>(string label) where T : Setting => (T)SettingList.All.First(x => x.Page == Page.Weather && x.Label == label);

    private static readonly Highball.Options.Range Temperature = Of<Highball.Options.Range>("Temperature"), Humidity = Of<Highball.Options.Range>("Humidity"), Fog = Of<Highball.Options.Range>("Fog"),
        WindSpeed = Of<Highball.Options.Range>("Wind speed"), WindFrom = Of<Highball.Options.Range>("Wind from"), Gusts = Of<Highball.Options.Range>("Gusts"),
        HowHard = Of<Highball.Options.Range>("How hard"), SnowLying = Of<Highball.Options.Range>("Snow lying");
    private static readonly Choice Falling = Of<Choice>("Falling");

    /// The weather set: the air, the wind (its compass turned to where it's from), and what's falling and lying.
    private void Set(ImDrawListPtr draw, float2 at, float width, float k, Settings s)
    {
        void Slide(Column page, string name, Highball.Options.Range range)
        {
            var can = range.IsEnabled(s);
            ImGui.BeginDisabled(!can);
            var was = range.Meter(s) ?? 0f;
            var to = page.Slide(name, $"weather{range.Label}", was, _ => range.Shown(s));
            ImGui.EndDisabled();
            if (can && to != was && range.Snap(range.Min + to * (range.Max - range.Min)) is var value && value != range.Get(s))
            {
                range.Set(s, value);
                _changed = true;
            }

            page.Space(-2f);
        }

        var air = new Column(draw, at, 330f * k, k);
        air.Heading("Air");
        Slide(air, "Temperature", Temperature);
        Slide(air, "Humidity", Humidity);
        Slide(air, "Fog", Fog);

        if (Compass(draw, at + new float2(435f, 71f) * k, k, WindFrom.Get(s), WindSpeed.Shown(s), true) is { } from && WindFrom.Snap(from) is var turned && turned != WindFrom.Get(s))
        {
            WindFrom.Set(s, turned);
            _changed = true;
        }

        var wind = new Column(draw, at + new float2(530f, 0f) * k, 222f * k, k) { Named = 46f };
        wind.Heading("Wind");
        Slide(wind, "Speed", WindSpeed);
        Slide(wind, "Gusts", Gusts);
        wind.Reading("From", $"{WindFrom.Get(s) % 360f:0}°");

        var sky = new Column(draw, at + new float2(782f, 0f) * k, width - 782f * k, k) { Named = 98f };
        sky.Heading("Rain and snow");
        var names = Falling.Names(s);
        // (What falls as set: what it turns to at this temperature lit, what can't be greyed.)
        var falls = Array.IndexOf(names, Falling.Shown(s));
        var keys = names.Select((n, i) => new KeyOf(n, i == falls, Falling.IsAllowed(s, i))).ToArray();
        if (sky.Keys("weatherfalling", keys) is var picked and >= 0 && picked != Falling.Get(s))
        {
            Falling.Set(s, picked);
            _changed = true;
        }

        sky.Space(-2f);
        Slide(sky, "How hard", HowHard);
        Slide(sky, "Snow lying", SnowLying);
    }

    /// What the weather's doing now (Sim.Weather.Now): the wind on its compass, the rest each a figure under its name.
    private static void Now(ImDrawListPtr draw, float2 at, float width, float k)
    {
        var w = Sim.Weather.Now;
        var imperial = Settings.Current.Units == UnitSystem.Imperial;
        Compass(draw, at + new float2(76f, 71f) * k, k, w.WindFrom, imperial ? $"{w.WindSpeed * (float)Units.MphPerMetrePerSecond:0} mph" : $"{w.WindSpeed * 3.6f:0} km/h", false);
        var falling = w.Falling switch
        {
            Sim.Precipitation.None => "None",
            Sim.Precipitation.FreezingRain => $"Freezing rain, {w.Rate * 100f:0}%",
            _ => $"{w.Falling}, {w.Rate * 100f:0}%",
        };
        ReadOnlySpan<(string, string)> facts =
        [
            ("Temperature", imperial ? $"{w.Temperature * 9f / 5f + 32f:0} °F" : $"{w.Temperature:0} °C"),
            ("Humidity", $"{w.Humidity * 100f:0}%"),
            ("Falling", falling),
            ("Fog", w.Fog <= 0f ? "None" : $"{w.Fog * 100f:0}%"),
            ("Snow lying", w.SnowDepth <= 0f ? "None" : imperial ? $"{w.SnowDepth / 0.0254f:0} in" : $"{w.SnowDepth * 100f:0} cm"),
        ];
        ReadOnlySpan<float> across = [196f, 406f, 596f, 916f, 1126f];
        for (var i = 0; i < facts.Length; i++)
        {
            Instruments.Words(draw, 14f * k, at + new float2(across[i], 43f) * k, TextDim, facts[i].Item1);
            draw.AddText(PlateFont, 24f * k * HeadingScale, at + new float2(across[i], 63f) * k, Text, facts[i].Item2);
        }
    }

    /// A compass about its middle, the wind's speed on it and its arrow in from where it's from; to be turned, dragged round (or the
    /// wheel over it): where that puts it (none, left as it is).
    private static float? Compass(ImDrawListPtr draw, float2 middle, float k, float from, string speed, bool turns)
    {
        const float Radius = 71f;
        float2 Way(float degrees)
        {
            var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180f);
            return new float2(sin, -cos);
        }

        float? to = null;
        var hovered = false;
        if (turns)
        {
            ImGui.SetCursorScreenPos(middle - new float2(Radius, Radius) * k);
            ImGui.InvisibleButton("##compass", new float2(Radius, Radius) * 2f * k);
            ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
            WidgetSounds.Quiet();
            hovered = ImGui.IsItemHovered() || ImGui.IsItemActive();
            var off = ImGui.GetIO().MousePos - middle;
            if (ImGui.IsItemActive() && off.X * off.X + off.Y * off.Y > 64f * k * k)
                to = (MathF.Atan2(off.X, -off.Y) * 180f / MathF.PI + 360f) % 360f;
            else if (ImGui.IsItemHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0f)
                to = (from + MathF.Sign(wheel) * 22.5f + 360f) % 360f;
        }

        draw.AddCircleFilled(middle, Radius * k, Well, 72);
        draw.AddCircle(middle, Radius * k, hovered ? BevelLight : StrokeStrong, 72, k);
        for (var a = 0; a < 360; a += 15)
            draw.AddLine(middle + Way(a) * (67f * k), middle + Way(a) * ((a % 45 == 0 ? 58f : 62f) * k), a % 90 == 0 ? Text : TextDim, (a % 45 == 0 ? 2f : 1f) * k);
        foreach (var (name, a) in ((string, float)[])[("N", 0f), ("E", 90f), ("S", 180f), ("W", 270f)])
        {
            var box = Canvas.TextSize(PlateFont, 15f * k * HeadingScale, name);
            draw.AddText(PlateFont, 15f * k * HeadingScale, middle + Way(a) * (47f * k) - box * 0.5f, TextDim, name);
        }

        var (tip, left, right) = (middle + Way(from) * (40f * k), middle + Way(from - 9f) * (57f * k), middle + Way(from + 9f) * (57f * k));
        draw.AddTriangleFilled(tip, left, right, Accent);
        var parts = speed.Split(' ', 2);
        var figure = Canvas.TextSize(MonoBold, 23f * k, parts[0]);
        draw.AddText(MonoBold, 23f * k, middle - new float2(figure.X * 0.5f, figure.Y * 0.5f + 3f * k), Text, parts[0]);
        Instruments.Figures(draw, 12f * k, middle + new float2(0f, 10f * k), TextDim, parts.Length > 1 ? parts[1] : "", Align.Center);
        return to;
    }

    /// A sky's picture, taken in the game (Content/UI/Clouds): one read a frame.
    private ImTextureRef? Sky(string id)
    {
        if (_skies.TryGetValue(id, out var known))
            return known?.Ref;
        if (_skyRead == ImGui.GetFrameCount())
            return null;
        _skyRead = ImGui.GetFrameCount();
        try
        {
            var texture = Texture2D.Load($"UI/Clouds/{id}.jpg", false, true);
            _skies[id] = (texture, Game.Instance.AddTexture(texture));
        }
        catch (Exception e)
        {
            RailWerkz.Core.Logging.Log.Warn($"Sky picture {id}: {e.Message}");
            _skies[id] = null;
        }

        // (Drawn from the next frame, once it's in.)
        return null;
    }

    private int _skyRead = -1;

    /// The Earth, night across it as it is at the moment, the sun overhead where it's noon and the route marked.
    private void Map(ImDrawListPtr list, float2 min, float2 size, float k, double latitude, double longitude, double zone, SkyMoment now)
    {
        var max = min + size;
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
        list.AddCircleFilled(sun, (k * 11f), Rgba.Hex(0xFFD978, 0.18f));
        list.AddCircleFilled(sun, (k * 7f), Rgba.Hex(0xFFD978, 0.35f));
        list.AddCircleFilled(sun, (k * 4.5f), Rgba.Hex(0xFFE9A8));
        var route = Place(latitude, longitude);
        list.AddCircleFilled(route, (k * 6f), Rgba.Black.WithAlpha(0.45f));
        list.AddCircle(route, (k * 5f), Accent, 0, (k * 2f));
        list.AddCircleFilled(route, (k * 2f), Accent);
        Bevel(list, min, max, null, true);
    }

    /// The Earth's picture let go, and the skies', as the screen it's on is left.
    public void Dispose()
    {
        if (_earth is { } earth)
        {
            Game.Instance.RemoveTexture(earth.Ref);
            RailWerkz.Vulkan.Gpu.Defer(earth.Texture.Dispose);
        }

        (_earth, _earthRead) = (null, false);
        foreach (var sky in _skies.Values)
            if (sky is { } read)
            {
                Game.Instance.RemoveTexture(read.Ref);
                RailWerkz.Vulkan.Gpu.Defer(read.Texture.Dispose);
            }

        _skies.Clear();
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

}
