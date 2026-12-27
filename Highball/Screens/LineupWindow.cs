using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The lineup (the menu bar's Train menu): the scheduled trains on the route, waiting and due in the next few hours (Sim.Lineup); and
/// for the host, the schedule written (ScheduleForm, the editor's own), saved to the route as it changes and told to joined players;
/// a tab each.
public sealed class LineupWindow
{
    private readonly MiddleWindow _window = new();
    private bool _shown, _schedule;
    private readonly ScheduleForm _form = new();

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

    public void Draw(float2 size, Simulation simulation, bool host)
    {
        if (!_shown)
            return;
        const float Margin = MiddleWindow.Margin, Row = 30f;
        if (!host)
            _schedule = false;
        var rows = Lineup.Rows(simulation);
        var schedule = _schedule;
        // (As tall as what's in it: the trains due, or the schedule and the train picked on it.)
        var wanted = schedule ? new float2(ScheduleForm.Across + Margin * 2f, MathF.Max(54f + _form.Tall + Margin, 420f)) : new float2(1280f, 81f + MathF.Max(rows.Count, 3) * Row + Margin);
        var open = true;
        if (_window.Begin("Lineup###lineup", size, wanted, false, ref open, out var draw, out var at, out var k, out var box))
        {
            var (tab, _) = host ? Instruments.Tabs(draw, "lineuptab", schedule ? 1 : 0, at + new float2(Margin, 11f) * k, k, "Lineup", "Schedule") : (0, MiddleWindow.Name(draw, at, k, "Lineup"));
            _schedule = tab == 1;
            if (schedule)
            {
                ImGui.SetCursorScreenPos(at + new float2(Margin, 54f) * k);
                if (ImGui.BeginChild("##scheduleform", new float2(box.X - Margin * 2f * k, MathF.Max(box.Y - (54f + Margin) * k, 1f))))
                    _form.Draw(simulation.Railway.Lines, change =>
                    {
                        var lines = simulation.Railway.Lines;
                        change(lines);
                        lines.Save(simulation.Railway.Network.RouteFolder);
                        simulation.Scheduler.Changed();
                    });
                ImGui.EndChild();
            }
            else
                Rows(draw, at, box, k, rows);
        }

        _window.End();
        if (!open)
            Shown = false;
    }

    /// The columns: each its name, and how far in it starts.
    private static readonly (string Name, float At)[] Columns = [("Due", 14f), ("Symbol", 84f), ("Class", 174f), ("From", 304f), ("To", 576f), ("Late", 848f), ("Where", 938f), ("", 1240f)];

    /// The trains due, one a row, every other one lifted a little.
    private static void Rows(ImDrawListPtr draw, float2 at, float2 box, float k, IReadOnlyList<LineupRow> rows)
    {
        const float Margin = MiddleWindow.Margin, Row = 30f;
        foreach (var (name, x) in Columns)
            Instruments.Words(draw, 14f * k, at + new float2(Margin + x, 56f) * k, TextDim, name);
        var (min, max) = (at + new float2(Margin, 80f) * k, at + box - new float2(Margin, Margin) * k);
        Bevel(draw, min, max, Well, true);
        ImGui.SetCursorScreenPos(min + new float2(k, k));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        if (ImGui.BeginChild("##lineuprows", max - min - new float2(2f * k, 2f * k)))
        {
            var (list, from) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos());
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var y = from.Y + i * Row * k;
                if (i % 2 == 1)
                    list.AddRectFilled(new float2(from.X, y), new float2(max.X - k, y + Row * k), Surface.WithAlpha(1f));
                string[] cells = [row.Due.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), row.Symbol, row.Class, row.From, row.To, Lineup.LateText(row.Late).ToLowerInvariant(), row.Where];
                for (var c = 0; c < cells.Length; c++)
                    Instruments.Clipped(list, c < 2 ? Mono : WordFont, (c < 2 ? 14f : 15f) * k, new float2(min.X + Columns[c].At * k, y + 6f * k), min.X + (Columns[c + 1].At - 8f) * k,
                        c == 5 ? Approach : Text, cells[c]);
            }

            ImGui.SetCursorScreenPos(from + new float2(0f, MathF.Max(rows.Count * Row * k - 1f, 0f)));
            ImGui.Dummy(new float2(1f, 1f));
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
    }
}
