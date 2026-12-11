using System.Diagnostics;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// A game hosted here with nothing drawn, and two players joined to it: each activating a subdivision, kept off the other's, and what
/// one had let go of when they leave.
public static class Dispatching
{
    public const string Name = "dispatching";
    private const int Port = 27975;

    public static int Check()
    {
        ContentPath.AppName = "HighballTests";
        var run = new Run(Name);
        try { Play(run); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private sealed class Joiner(string route) : IDisposable
    {
        public readonly ClientLink Link = new(Session.Loopback, Port);
        public Simulation? Copy;
        private readonly string _route = route;

        public void Turn(double seconds)
        {
            Copy?.Advance(seconds);
            Link.Update(seconds, Stopwatch.GetTimestamp());
            if (!Link.Ready || Copy is not null)
                return;
            var track = new TrackNetwork(TileFiles.RouteFolder, Regions.Load(TileFiles.RouteFolder));
            track.Open();
            track.ReadAll();
            Copy = new Simulation(track, remote: true);
            Link.Attach(Copy);
        }

        public void Dispose() => Link.Dispose();
    }

    private static void Play(Run run)
    {
        var route = TileFiles.Routes()[0];
        var (world, sim) = Simulation.Open(route, remote: false, drawn: false);
        using var host = new HostLink(sim, route, Port);
        var joiners = new List<Joiner> { new(route), new(route) };
        var clock = Stopwatch.StartNew();
        var last = 0.0;
        void For(double seconds, Func<bool>? until = null)
        {
            var end = clock.Elapsed.TotalSeconds + seconds;
            while (clock.Elapsed.TotalSeconds < end && until?.Invoke() != true)
            {
                var now = clock.Elapsed.TotalSeconds;
                world.TakeOpened();
                sim.Advance(now - last);
                host.Update(now - last, Stopwatch.GetTimestamp());
                world.UpdateServer(sim.Tiles());
                foreach (var j in joiners)
                    j.Turn(now - last);
                last = now;
                Thread.Sleep(10);
            }
        }

        For(30.0, () => joiners.All(j => j.Copy is not null));
        run.Check(joiners.All(j => j.Copy is not null), "Two players joined");
        var (a, b) = (joiners[0], joiners[1]);
        var track = a.Copy!.Railway.Network;

        // (Every signal and switch on a subdivision the board has a page of.)
        var pages = BoardPages.Load(TileFiles.RouteFolder);
        var names = pages.Select(p => BoardPages.SubdivisionOf(p, track)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var timed = Stopwatch.StartNew();
        var signals = track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled).Select(s => (s, Of(new SignalCommand(s.Id, SignalControl.Proceed, s.Tile)))).ToList();
        var switches = track.Junctions.Values.Where(j => j.Controlled).Select(j => (j, Of(new ThrowCommand(j.Id, j.Tile)))).ToList();
        run.Note($"      {signals.Count} signals and {switches.Count} switches looked up in {timed.Elapsed.TotalMilliseconds:0} ms");
        foreach (var g in signals.Select(s => string.Join("+", s.Item2)).Concat(switches.Select(s => string.Join("+", s.Item2))).GroupBy(n => n))
            run.Note($"      {(g.Key.Length > 0 ? g.Key : "(none)")}: {g.Count()}");
        run.Check(signals.All(s => s.Item2.Count == 1 && names.Contains(s.Item2[0])) && switches.All(s => s.Item2.Count == 1 && names.Contains(s.Item2[0])),
            "Every control point's signal and switch is on one of the board's subdivisions");
        List<string> Of(Command c) => Dispatchers.SubdivisionsOf(c, track, a.Copy!.Signals, a.Copy.Trains);

        var plymouth = names.First(n => n.StartsWith("Plymouth"));
        var saginaw = names.First(n => n.StartsWith("Saginaw"));
        string? Ask(Joiner j, Command c)
        {
            j.Link.TakeRefused();
            j.Link.Send(c);
            For(0.4);
            return j.Link.TakeRefused();
        }

        run.Check(Ask(a, new SubdivisionCommand(plymouth, true, "Smith, John (JS)")) is null && sim.Dispatchers.PlayerOf(plymouth) == a.Link.Player, "The first activates Plymouth");
        run.Check(b.Copy!.Dispatchers.PlayerOf(plymouth) == a.Link.Player, "The second's told so");
        var taken = Ask(b, new SubdivisionCommand(plymouth, true, ""));
        run.Check(taken is not null && sim.Dispatchers.PlayerOf(plymouth) == a.Link.Player, $"The second can't have it too ({taken})");
        run.Check(Ask(b, new SubdivisionCommand(plymouth, false, "")) is null && sim.Dispatchers.PlayerOf(plymouth) == a.Link.Player, "Nor take it off the first");
        run.Check(Ask(b, new SubdivisionCommand(saginaw, true, "")) is null && sim.Dispatchers.PlayerOf(saginaw) == b.Link.Player, "The second activates Saginaw");

        var theirs = signals.First(s => s.Item2[0] == plymouth).s;
        var own = signals.First(s => s.Item2[0] == saginaw).s;
        var block = new BlockCommand(-1, -1, true, theirs.Tile, theirs.Id);
        var no = Ask(b, block);
        run.Check(no is not null && !sim.Signals.BlockedSignals.Contains(theirs.Id), $"The second can't block a Plymouth signal ({no})");
        run.Check(sim.Apply(block, host.Player) is { } hosts && !sim.Signals.BlockedSignals.Contains(theirs.Id), $"Nor the host themself");
        run.Check(Ask(a, block) is null && sim.Signals.BlockedSignals.Contains(theirs.Id), "The first can");
        run.Check(Ask(b, new BlockCommand(-1, -1, true, own.Tile, own.Id)) is null && sim.Signals.BlockedSignals.Contains(own.Id), "The second can block a Saginaw one");
        var shared = switches.First(s => s.Item2[0] == plymouth).j;
        run.Check(Ask(b, new ThrowCommand(shared.Id, shared.Tile)) is { }, "The second can't throw a Plymouth switch");
        var detroit = names.First(n => n.StartsWith("Detroit"));
        var free = signals.First(s => s.Item2[0] == detroit).s;
        run.Check(Ask(b, new BlockCommand(-1, -1, true, free.Tile, free.Id)) is null && sim.Signals.BlockedSignals.Contains(free.Id), "Nobody's Detroit's worked by anyone");
        run.Check(Ask(b, new BlockCommand(track.FacingSegment(theirs)!.Id, -1, true, theirs.Tile)) is { }, "The second can't block Plymouth track");

        joiners.Remove(a);
        a.Dispose();
        For(15.0, () => sim.Dispatchers.PlayerOf(plymouth) is null);
        run.Check(sim.Dispatchers.PlayerOf(plymouth) is null && sim.Dispatchers.PlayerOf(saginaw) is not null, "The first gone, Plymouth's free and Saginaw isn't");
        run.Check(sim.Signals.BlockedSignals.Contains(theirs.Id), "What they'd done is as they left it");
        run.Check(Ask(b, new SubdivisionCommand(plymouth, true, "")) is null && sim.Dispatchers.PlayerOf(plymouth) == b.Link.Player, "The second has it now");
        b.Dispose();
        world.Dispose();
    }
}
