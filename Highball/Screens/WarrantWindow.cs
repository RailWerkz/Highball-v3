using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The driven train's track warrants (the menu bar's Train menu): each one's number, limits, track, instructions and when it was
/// issued, and REPORT CLEAR, once the train's out of its limits.
public sealed class WarrantWindow
{
    private bool _shown;

    /// Shown or put away.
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

    public void Draw(float2 size, Train? train, Interlocking signals, Action<Command> send)
    {
        if (!_shown || train is null)
            return;
        var width = S(340f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.4f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(6f)));
        var open = _shown;
        if (ImGui.Begin("Track warrants###warrants", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var first = true;
            foreach (var w in signals.Warrants.Values.Where(w => w.Train == train.Id).OrderBy(w => w.Id))
            {
                if (!first)
                    ImGui.Separator();
                first = false;
                ImGui.TextColored(Accent.Float4, $"WARRANT {w.Id}");
                ImGui.TextColored(Text.Float4, w.From == w.To ? w.FromName : $"{w.FromName} TO {w.ToName}");
                var track = w.Track.Length == 0 ? "MAIN" : char.IsDigit(w.Track[0]) ? $"MAIN {w.Track}" : w.Track.ToUpperInvariant();
                ImGui.TextColored(Text.Float4, $"{track}, {(w.Work == WarrantWork.WorkBetween ? "WORK BETWEEN" : "PROCEED")}");
                ImGui.TextColored(TextDim.Float4, $"ISSUED {w.Issued}");
                var within = signals.Within(train, w);
                ImGui.BeginDisabled(within);
                if (ImGui.Button($"REPORT CLEAR##clear{w.Id}", new float2(width, 0f)))
                    send(new WarrantClearCommand(w.Id));
                ImGui.EndDisabled();
                if (within && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("STILL IN ITS LIMITS");
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        if (!open)
            Shown = false;
    }
}
