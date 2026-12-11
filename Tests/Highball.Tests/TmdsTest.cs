using System.Diagnostics;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;

namespace Highball.Tests;

/// TMDS outside the game: a game played alone run here with nothing drawn; a copy joined to it on this PC (its track read, a train put on
/// seen, a route lined from it); then TMDS.exe itself started on it, pictured, a second window opened with the mouse, the game ended and
/// begun again.
public static class TmdsTest
{
    public const string Name = "tmds";
    private const string Engine = "es44ah";

    public static int Check()
    {
        ContentPath.AppName = "HighballTests";
        var run = new Run(Name);
        try { Play(run); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private sealed class Host : IDisposable
    {
        public readonly RouteWorld World;
        public readonly Simulation Sim;
        public readonly HostLink Link;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _last;

        public Host(string route)
        {
            (World, Sim) = Simulation.Open(route, remote: false, drawn: false);
            Link = new HostLink(Sim, route, Protocol.AlonePort, alone: true);
        }

        public void Turn()
        {
            var now = _clock.Elapsed.TotalSeconds;
            World.TakeOpened();
            Sim.Advance(now - _last);
            Link.Update(now - _last, Stopwatch.GetTimestamp());
            World.UpdateServer(Sim.Tiles());
            _last = now;
        }

        public void For(double seconds, Action? also = null, Func<bool>? until = null)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds && until?.Invoke() != true)
            {
                Turn();
                also?.Invoke();
                Thread.Sleep(10);
            }
        }

        public void Dispose()
        {
            Link.Dispose();
            World.Dispose();
        }
    }

    private static void Play(Run run)
    {
        var route = TileFiles.Routes()[0];
        var host = new Host(route);
        run.Check(host.Link.Alone && host.Link.Status is null, "A game played alone takes TMDS");

        // (A copy joined as TMDS joins.)
        var clock = Stopwatch.StartNew();
        using (var client = new ClientLink(Session.Loopback, Protocol.AlonePort))
        {
            Simulation? copy = null;
            var last = 0.0;
            void Turn()
            {
                var now = clock.Elapsed.TotalSeconds;
                copy?.Advance(now - last);
                client.Update(now - last, Stopwatch.GetTimestamp());
                last = now;
            }

            host.For(20.0, Turn, () => client.Ready);
            run.Check(client.Ready, $"Joined in {clock.Elapsed.TotalSeconds:0.0} s ({client.Status ?? "ready"})");
            var reading = Stopwatch.StartNew();
            var track = new TrackNetwork(TileFiles.RouteFolder, Regions.Load(TileFiles.RouteFolder));
            track.Open();
            track.ReadAll();
            run.Note($"      Its track read in {reading.Elapsed.TotalSeconds:0.00} s: {track.Segments.Count} segments, {track.Signals.Count} signals");
            copy = new Simulation(track, remote: true);
            client.Attach(copy);

            var signal = track.Signals[192];
            var onto = host.Sim.Railway.Network.SegmentsNear(signal.Tile) is not null ? track.FacingSegment(signal)! : null!;
            run.Note($"      {host.Sim.Apply(new PlaceCommand([new CarSpec(Engine, 0, false, 0.0, "", "")], onto.Id, true, onto.Part.Length * 0.5), 0) ?? "Train put on"}");
            host.For(3.0, Turn);
            run.Check(copy.Trains.Count == 1 && host.Sim.Trains.Count == 1, "The game's train is in the copy");
            host.For(2.0, Turn);
            run.Check(copy.Trains.Count == 1 && copy.Signals.Occupied(track.CircuitOf(copy.Trains[0].Path.Legs[0].Segment)), "Its track's occupied in the copy");
            client.Send(new SignalCommand(194, SignalControl.Proceed, track.Signals[194].Tile));
            host.For(2.0, Turn);
            run.Note($"      S194: {host.Sim.Signals.ControlOf(194)} in the game, {copy.Signals.ControlOf(194)} in the copy, refused: {client.TakeRefused()}");
            run.Check(host.Sim.Signals.ControlOf(194) == copy.Signals.ControlOf(194) && copy.Signals.ControlOf(194) != SignalControl.Stop, "A signal cleared from the copy is cleared in both");
            var steps = Stopwatch.StartNew();
            for (var k = 0; k < 120; k++)
                copy.Advance(1.0 / 60.0);
            run.Note($"      The copy run on: {steps.Elapsed.TotalMilliseconds / 120.0:0.00} ms a frame");
        }

        host.For(1.0);
        run.Check(host.Sim.Trains.Count == 1 && host.Sim.Gone.Count == 0, "The copy gone, the game goes on");

        // (TMDS.exe itself.)
        using var tmds = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "TMDS.exe")) { UseShellExecute = true })!;
        try
        {
            clock.Restart();
            host.For(30.0, null, () => { tmds.Refresh(); return tmds.MainWindowHandle != 0; });
            run.Note($"      TMDS.exe's window in {clock.Elapsed.TotalSeconds:0.0} s");
            host.For(1.5);
            Shot("1-starting");
            host.For(30.0, null, () => host.Link.Players.Any());
            run.Check(host.Link.Players.Any(), "TMDS.exe joins the game");
            host.For(5.0);
            Shot("2-joined");
            run.Note($"      {tmds.WorkingSet64 / 1048576} MB, {tmds.Threads.Count} threads");
            var cpu = tmds.TotalProcessorTime;
            host.For(4.0);
            tmds.Refresh();
            run.Note($"      {(tmds.TotalProcessorTime - cpu).TotalSeconds / 4.0 * 100.0:0} % of a core");

            Window.GetCursorPos(out var cursor);
            var before = Windows();
            Window.SetForegroundWindow(tmds.MainWindowHandle);
            host.For(0.5);
            var (at, _, _) = Window.Client(tmds.MainWindowHandle);
            for (var x = 300; x < 560 && Windows().Count == before.Count && !tmds.HasExited; x += 40)
                Click(at.X + x, at.Y + 14);
            host.For(1.0);
            var opened = Windows().Except(before).ToList();
            run.Check(opened.Count == 1, $"NEW WINDOW opens another ({opened.Count})");
            if (opened.Count == 1)
            {
                run.Note($"      Second picture: {Screenshot.Take(Path.Combine(run.Folder, "3-second.png"), opened[0]) ?? "taken"}");
                Window.GetWindowRect(opened[0], out var rect);
                run.Note($"      It's at {rect.Left}, {rect.Top}, {rect.Right - rect.Left} x {rect.Bottom - rect.Top}; owned by {Window.Owner(opened[0])}");
                Window.ShowWindow(tmds.MainWindowHandle, 6);
                host.For(1.5);
                run.Check(!tmds.HasExited && Window.IsWindowVisible(opened[0]), "The first put away, the second's still there");
                run.Note($"      {Screenshot.Take(Path.Combine(run.Folder, "4-second-alone.png"), opened[0]) ?? "taken"}");
                Window.ShowWindow(tmds.MainWindowHandle, 9);
                host.For(1.0);
                Window.SetForegroundWindow(tmds.MainWindowHandle);
                host.For(0.5);
                (at, _, _) = Window.Client(tmds.MainWindowHandle);
                Click(at.X + 60, at.Y + 14);
                host.For(1.0);
                Shot("5-summary");
                foreach (var w in Windows())
                {
                    Window.GetWindowRect(w, out var r);
                    run.Note($"      Window {w} at {r.Left}, {r.Top}, {r.Right - r.Left} x {r.Bottom - r.Top}, owned by {Window.Owner(w)}: {Screenshot.Take(Path.Combine(run.Folder, $"5-window-{w}.png"), w) ?? "taken"}");
                }
                Window.Close(opened[0]);
                host.For(1.0);
                run.Check(!tmds.HasExited && !Windows().Contains(opened[0]), "Closed, it goes and the rest stays");
            }

            host.Dispose();
            Thread.Sleep(3000);
            Shot("6-ended");
            run.Check(!tmds.HasExited, "The game ended, TMDS stays up");
            host = new Host(route);
            host.For(30.0, null, () => host.Link.Players.Any());
            run.Check(host.Link.Players.Any(), "A game begun again, it joins it");
            host.For(4.0);
            Shot("7-again");
            Window.SetCursorPos(cursor.X, cursor.Y);
            Window.Close(tmds.MainWindowHandle);
            for (var k = 0; k < 50 && !tmds.HasExited; k++)
                host.For(0.1);
            run.Check(tmds.HasExited && tmds.ExitCode == 0, "Closed, TMDS.exe ends");
        }
        finally
        {
            if (!tmds.HasExited)
                tmds.Kill();
            host.Dispose();
        }

        void Shot(string name) => run.Note($"      {name}: {Screenshot.Take(Path.Combine(run.Folder, name + ".png"), tmds.MainWindowHandle) ?? "taken"}");

        List<nint> Windows() => Window.Of(tmds.Id);

        void Click(int x, int y)
        {
            Window.SetCursorPos(x, y);
            host.For(0.2);
            if (!Window.Under(x, y, tmds.Id))
                return;
            Window.MouseEvent(2, 0, 0, 0, 0);
            host.For(0.1);
            Window.MouseEvent(4, 0, 0, 0, 0);
            host.For(0.5);
        }
    }
}
