using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// The dwarfs with a lunar (read only: the game isn't started): every dwarf on the route, as the Inspector's "can't show" has it, as
/// it is and as the kind its routes call for (TrackNetwork.HeadsOf: a three-light or two-head dwarf with its lunar where they need
/// Restricting); both lunar dwarfs showing Restricting in every rule set that shows it on a dwarf with a lunar; and Medium Approach
/// Medium (red, yellow, flashing green) shown where a signal's lined diverging to the next lined diverging, not Medium Advance
/// Approach.
public static class DwarfLunar
{
    public const string Name = "dwarf-lunar";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.GetFullPath(TileFiles.RouteFolder);
        var network = new TrackNetwork(folder, Regions.Load(folder));
        network.Open();
        network.ReadAll();
        var sim = new Simulation(network);
        var signals = network.TileSignals.Values.SelectMany(d => d.Values).ToList();

        static bool Restricting(SignalAspect a) => a.Here == HereIndication.Restricted;
        foreach (var rules in RuleSets.List)
            if (Interlocking.CanShow(rules, [SignalType.DwarfFour], Restricting, dwarf: true) is var four
                && Interlocking.CanShow(rules, [SignalType.DwarfTwoLunar], Restricting, dwarf: true) is var two)
                run.Note($"NOTE  {rules.Name}: Restricting on 3 lights + lunar {(four ? "yes" : "no")}, on 2 heads + lunar {(two ? "yes" : "no")}");
        var csx = RuleSets.Of("CSX-Standard")!;
        run.Check(Interlocking.CanShow(csx, [SignalType.DwarfFour], Restricting, dwarf: true), "CSX standard: 3 lights + lunar shows Restricting");
        run.Check(Interlocking.CanShow(csx, [SignalType.DwarfTwoLunar], Restricting, dwarf: true), "CSX standard: 2 heads + lunar shows Restricting");
        run.Check(!Interlocking.CanShow(csx, [SignalType.DwarfThree], Restricting, dwarf: true), "CSX standard: 3 lights (no lunar) can't");

        foreach (var signal in signals.Where(s => s.Dwarf))
        {
            var onto = network.FacingSegment(signal)!;
            var called = network.HeadsOf(signal, onto, signal.Heads[0]);
            var now = sim.Signals.CantShow(signal);
            var then = sim.Signals.CantShow(signal with { Heads = called });
            run.Note($"NOTE  dwarf {signal.Id}: {signal.Heads[0]}{(signal.HeadsSet ? " (set by hand)" : "")}, its routes call for {called[0]}; "
                     + $"can't show as it is: [{string.Join("; ", now)}], as {called[0]}: [{string.Join("; ", then)}]");
            if (TrackSignal.Lunar(signal.Heads[0]) is not null)
                run.Check(then.Count == 0, $"dwarf {signal.Id} as {called[0]} shows all its routes call for");
        }

        // (Every signal cleared as it'd be lined, no trains: the editor's way.)
        var cleared = new Interlocking(sim.Railway) { Unset = SignalControl.Fleet };
        var (medium, wrong) = (0, new List<string>());
        foreach (var signal in signals.Where(s => !s.Dwarf && s.Heads.Length >= 3))
            foreach (var route in cleared.RoutesOf(signal).Where(r => Interlocking.RouteSpeed(r) is >= 30.0 and < double.PositiveInfinity && r.Next is not null))
                foreach (var onward in cleared.RoutesOf(route.Next!).Where(q => Interlocking.RouteSpeed(q) is >= 30.0 and < double.PositiveInfinity))
                {
                    foreach (var (junction, set) in route.Switches.Concat(onward.Switches))
                        sim.Railway.Throw(junction, set);
                    var shown = cleared.Shown(signal);
                    if (shown.Aspect?.Name == "Medium Approach Medium")
                        medium++;
                    else
                        wrong.Add($"{signal.Id} to {route.Next!.Id}: {shown.Aspect?.Name}");
                }

        run.Check(medium > 0 && wrong.Count == 0, $"Medium Approach Medium lined diverging to diverging: {medium} shown{(wrong.Count > 0 ? $", else {string.Join("; ", wrong)}" : "")}");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
