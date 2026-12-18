using Brutal.ImGuiApi;
using Highball.Sim;

namespace Highball.Screens;

/// The System Summary's HELD page: the AI crews' trains standing held under way, what they're stopped short of, and why the AI
/// dispatcher's holding them (Train.Crew, as the host tells it).
public sealed partial class DispatchBoard
{
    /// The most a train may be moving and count as standing (metres a second).
    private const double HeldStanding = 0.05;

    private static void HeldRows(Simulation simulation)
    {
        if (!BeginRows("##held", ("TRAIN", 1f), ("WHERE", 1f), ("HELD BY", 1f), ("WHY", 2f)))
            return;
        foreach (var train in simulation.Trains)
        {
            if (!train.Ai || train.Crew is not { State: CrewState.Running, HeldBy: { } held } crew || Math.Abs(train.Speed) > HeldStanding)
                continue;
            ImGui.TableNextRow();
            Cell(train.Symbol.Length > 0 ? train.Symbol : "None");
            Cell(Lineup.Where(simulation, train).ToUpperInvariant());
            Cell(VehicleWindow.HeldText(held));
            Cell(crew.Why);
        }

        ImGui.EndTable();
    }
}
