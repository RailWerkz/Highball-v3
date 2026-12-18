using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The lineup (the menu bar's Train menu): the scheduled trains on the route, waiting and due in the next few hours (Sim.Lineup); and
/// for the host, the schedule written (ScheduleForm, the editor's own), saved to the route as it changes and told to joined players.
public sealed class LineupWindow
{
    private bool _shown;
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
        ImGui.SetNextWindowPos(new float2(size.X * 0.5f - S(320f), size.Y * 0.25f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(S(900f), S(320f)), ImGuiCond.FirstUseEver);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        var open = _shown;
        if (ImGui.Begin("Lineup###lineup", ref open, ImGuiWindowFlags.NoCollapse))
        {
            if (host && ImGui.BeginTabBar("##lineuptabs"))
            {
                if (ImGui.BeginTabItem("LINEUP"))
                {
                    Rows(simulation);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("SCHEDULE"))
                {
                    _form.Draw(simulation.Railway.Lines, change =>
                    {
                        var lines = simulation.Railway.Lines;
                        change(lines);
                        lines.Save(simulation.Railway.Network.RouteFolder);
                        simulation.Scheduler.Changed();
                    });
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }
            else if (!host)
                Rows(simulation);
        }

        ImGui.End();
        ImGui.PopStyleVar();
        if (!open)
            Shown = false;
    }

    /// The trains due, each column as wide as what's in it, the list no wider than its columns.
    private static void Rows(Simulation simulation)
    {
        var rows = Lineup.Rows(simulation).Select(row => (Row: row, Cells: new[]
        {
            row.Due.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), row.Symbol, row.Class.ToUpperInvariant(),
            row.From.ToUpperInvariant(), row.To.ToUpperInvariant(), Lineup.LateText(row.Late), row.Where.ToUpperInvariant(),
        })).ToList();
        string[] heads = ["DUE", "SYMBOL", "CLASS", "FROM", "TO", "LATE", "WHERE"];
        var (widths, total) = FitColumns.Of(heads, rows.Select(r => r.Cells));
        if (ImGui.BeginTable("##lineuprows", heads.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV, new float2(total, 0f)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            for (var k = 0; k < heads.Length; k++)
                ImGui.TableSetupColumn(heads[k], ImGuiTableColumnFlags.WidthFixed, widths[k]);
            ImGui.TableHeadersRow();
            foreach (var (row, cells) in rows)
            {
                ImGui.TableNextRow();
                for (var k = 0; k < cells.Length; k++)
                {
                    ImGui.TableSetColumnIndex(k);
                    ImGui.TextColored(k == 5 && row.Late is not null ? Accent.Float4 : Text.Float4, cells[k]);
                }
            }

            ImGui.EndTable();
        }
    }
}
