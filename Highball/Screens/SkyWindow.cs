using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F10 in a game: the day and the sky, a plain cut of the editor's Day n Nite, on a card as F11's and F12's are: the date (its year,
/// month and day each stepped), the time of day, and the clouds (stepped through their presets). Each applies at once, and is saved once
/// a change is let go of. It sits in the bottom right corner, sliding in from the right as it's shown and back out as it's put away (not
/// to be used till it's all the way in).
public sealed class SkyWindow
{
    private bool _shown, _changed;

    /// How far in it's slid.
    private readonly RailWerkz.UI.Anim.Slide _slide = new();

    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F10, false))
            _shown = !_shown;
    }

    public void Draw()
    {
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }

        var slid = _slide.Update(_shown);
        if (!_slide.Seen)
            return;
        var s = Settings.Current;
        var width = S(260f);
        // (Its bottom right corner a margin in from the screen's, slid off past the right edge by as much of it as isn't in.)
        var (screen, margin) = (ImGui.GetIO().DisplaySize, S(16f));
        var off = (width + S(24f) + margin * 2f) * (1f - slid);
        ImGui.SetNextWindowPos(new float2(screen.X - margin + off, screen.Y - margin), ImGuiCond.Always, new float2(1f, 1f));
        ImGui.SetNextWindowSize(new float2(width + S(24f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Stroke.Float4);
        ImGui.PushFont(MonoBold, S(12f));
        var inputs = _slide.Home && _shown ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs;
        if (ImGui.Begin("##sky", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.AlwaysAutoResize | inputs))
        {
            var inv = CultureInfo.InvariantCulture;
            Section("DATE");
            var (year, month, day) = (s.SkyYear, s.SkyMonth, s.SkyDay);
            year += Stepper("year", year.ToString(inv), width);
            month = (month - 1 + Stepper("month", inv.DateTimeFormat.GetMonthName(month).ToUpperInvariant(), width) + 12) % 12 + 1;
            year = Math.Clamp(year, 1900, 2100);
            var days = DateTime.DaysInMonth(year, month);
            day = (Math.Min(day, days) - 1 + Stepper("day", Math.Min(day, days).ToString(inv), width) + days) % days + 1;
            if ((year, month, day) != (s.SkyYear, s.SkyMonth, s.SkyDay))
                (s.SkyYear, s.SkyMonth, s.SkyDay, _changed) = (year, month, day, true);

            Section("TIME");
            var hour = s.SkyHour;
            Slider("##hour", "TIME OF DAY", ref hour, 0f, 24f, width, "", true, v => SettingsScreen.Clock(v));
            hour = MathF.Round(hour * 60f) / 60f % 24f;
            if (hour != s.SkyHour)
                (s.SkyHour, _changed) = (hour, true);

            Section("CLOUDS");
            var skies = CloudPreset.All;
            var at = Math.Max(Array.FindIndex(skies, p => p.Id == s.Clouds), 0);
            if (Stepper("clouds", skies[at].Label.ToUpperInvariant(), width) is var step and not 0)
                (s.Clouds, _changed) = (skies[(at + step + skies.Length) % skies.Length].Id, true);
        }

        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(5);
    }
}
