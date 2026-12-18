using Brutal.ImGuiApi;
using Highball.Sim;

namespace Highball.Screens;

/// The System Summary's LINEUP page: the scheduled trains on the route, waiting and due in the next few hours (Sim.Lineup).
public sealed partial class DispatchBoard
{
    private static void LineupRows(Simulation simulation)
    {
        if (!BeginRows("##lineup", ("DUE", 0f), ("SYMBOL", 1f), ("CLASS", 1f), ("FROM", 1f), ("TO", 1f), ("LATE", 0f), ("WHERE", 1f)))
            return;
        foreach (var row in Lineup.Rows(simulation))
        {
            ImGui.TableNextRow();
            Cell(row.Due.ToString("HH:mm", C));
            Cell(row.Symbol);
            Cell(row.Class.ToUpperInvariant());
            Cell(row.From.ToUpperInvariant());
            Cell(row.To.ToUpperInvariant());
            Cell(Lineup.LateText(row.Late));
            Cell(row.Where.ToUpperInvariant());
        }

        ImGui.EndTable();
    }
}
