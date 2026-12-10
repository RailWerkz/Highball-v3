using RailWerkz.Core.Settings;

namespace Highball.Sim;

/// The game-wide physics the simulation runs with (PhysicsTuning), and the Wrecks setting: the host's in a joined game (sent in each
/// snapshot: Protocol), so a joined player's own train runs on this machine exactly as the host runs it; else this player's own
/// settings. A joined player's own settings are left as they were, for when they play alone or host.
public static class Tuning
{
    private static (PhysicsTuning Physics, int Wrecks)? _host;

    public static PhysicsTuning Now => _host?.Physics ?? Settings.Current.Physics;

    /// The Wrecks setting the game runs with: 0 Gentle, 1 Realistic.
    public static int Wrecks => _host?.Wrecks ?? Settings.Current.Wrecks;

    /// Gentle wrecks (the Wrecks setting's Gentle).
    public static bool Gentle => Wrecks == 0;

    /// Whether they're the host's (joined), not to be changed here.
    public static bool Hosted => _host is not null;

    public static void Take(PhysicsTuning physics, int wrecks) => _host = (physics, wrecks);

    public static void Release() => _host = null;
}
