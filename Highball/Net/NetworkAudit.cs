using System.Diagnostics;
using System.Globalization;
using System.Text;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Net;

/// A record of how a joined player's game kept up with the host, kept from when it's started (F9: NetworkOverlay) till it's stopped or
/// has run Longest, then saved to Folder as a text file named for when it was saved. Its header says who this player was (driving a
/// train, or watching), and its totals; then a line a second (the train driven, or the one followed: its speed; the frames drawn and the
/// slowest; how busy the game kept the CPU (all its cores), the most a frame's main thread worked, how busy the GPU was (NVIDIA's), and
/// how many times .NET collected garbage (all, and full: a full one can stall a frame); the ping and the packets lost; the snapshots that
/// came, how old the last was and how unevenly they came; the most one found a train out by, and how many trains jumped), and between
/// them a line each time the camera or the train watched goes into another tile (TILE: what's built round it is built anew), and a line
/// for each thing gone wrong, as it happened: a frame over Hitch
/// (how much of it was the main thread's work, and its costliest steps then: MainSteps), no snapshot for Gap, the host's step suddenly
/// ClockMove steps further ahead or behind, the whole steps snapshots are run on by moved (HostClock.Offset), a snapshot older than's run on, and a train that jumped (put right by Train.EasedMost or
/// more, with what's still being eased in) or was found Corrected or more out. At most MostEventsASecond of those a second; past that
/// they're counted.
public sealed class NetworkAudit
{
    public const string Folder = @"D:\Github\RailWerkz\NetworkSync";

    /// The longest it runs (seconds).
    public const double Longest = 20.0 * 60.0;

    private const double Hitch = 0.1, Gap = 0.15, Corrected = 0.1;
    private const int ClockMove = HostClock.ClockMove, MostEventsASecond = 10;
    private const double Mph = RailWerkz.Core.Settings.Units.MphPerMetrePerSecond;

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    private readonly StringBuilder _lines = new();
    private string _address = "", _drove = "";

    /// The main thread's steps' times (MainSteps: each step, and each part of one, by the step it's in) in the last frame and the one
    /// before (milliseconds), sampled while it runs.
    private List<(string Name, string? Within, double Ms)> _steps = [], _stepsBefore = [];

    /// How long .NET's garbage collector had paused the game in all, at the last frame; and how long it paused it in that frame and the
    /// one before (milliseconds).
    private TimeSpan _paused;
    private double _pausedNow, _pausedBefore;
    private int _player;
    private DateTime _started;
    private double _sinceSnapshot;
    private double? _lead;
    private int? _offset;
    private Tile? _cameraTile, _trainTile;

    /// The game's CPU time, and .NET's collections (all, and full), at the start of the second; the most a frame's main thread worked in
    /// it (milliseconds).
    private TimeSpan _cpu;
    private int _collections, _fullCollections;
    private double _mainMost;

    /// This second's: frames, the slowest, snapshots, the most a train was put right by, jumps, things gone wrong (written and held back),
    /// and whether this player drove.
    private double _second, _slowest, _most;
    private int _frames, _snapshots, _jumpsNow, _events, _held;
    private bool _driving;

    /// The totals.
    private int _seconds, _drivenSeconds, _hitches, _gaps, _clockMoves, _offsetMoves, _behind, _jumps, _corrections, _watchedJumps, _watchedCorrections, _heldAll;
    private double _worstHitch, _worstGap, _worstCorrection, _topSpeed;

    public bool Running { get; private set; }
    public double Elapsed { get; private set; }

    /// Started (anew) on a joined player's game.
    public void Start(ClientLink client)
    {
        _lines.Clear();
        (_address, _player, _started, _drove, _lead, _cameraTile, _trainTile) = (client.Address, client.Player, DateTime.Now, "", null, null, null);
        (_offset, _paused, _pausedNow, _pausedBefore) = (null, GC.GetTotalPauseDuration(), 0.0, 0.0);
        (_cpu, _collections, _fullCollections, _mainMost) = (Process.GetCurrentProcess().TotalProcessorTime, GC.CollectionCount(0), GC.CollectionCount(2), 0.0);
        (Elapsed, _sinceSnapshot, _second, _slowest, _most, _frames, _snapshots, _jumpsNow, _events, _held, _driving) =
            (0.0, 0.0, 0.0, 0.0, 0.0, 0, 0, 0, 0, 0, false);
        (_seconds, _drivenSeconds, _hitches, _gaps, _clockMoves, _offsetMoves, _behind, _jumps, _corrections, _watchedJumps, _watchedCorrections, _heldAll) = (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        (_worstHitch, _worstGap, _worstCorrection, _topSpeed) = (0.0, 0.0, 0.0, 0.0);
        Running = true;
    }

    /// A frame of it, so many seconds long: the snapshots taken in this frame (ClientLink.TakenNow), the train watched (the one driven,
    /// else the one followed) and whether this player's driving it, and the tile under the camera. Once it's run Longest it's saved:
    /// where to, this frame.
    public string? Record(double seconds, ClientLink client, Train? watched, bool driving, Tile? camera)
    {
        if (!Running)
            return null;
        (Elapsed, _second, _sinceSnapshot) = (Elapsed + seconds, _second + seconds, _sinceSnapshot + seconds);
        (_frames, _slowest) = (_frames + 1, Math.Max(_slowest, seconds));
        Workers.Sample(Game.Instance.FrameCpuMs);
        _mainMost = Math.Max(_mainMost, Game.Instance.FrameCpuMs);
        if (camera != _cameraTile && camera is { } cameraTile)
        {
            if (_cameraTile is not null)
                Event(string.Create(C, $"TILE       the camera went into tile {cameraTile.I}, {cameraTile.J}"), always: true);
            _cameraTile = camera;
        }

        if (watched?.Path.Legs is [.., var front] && front.Segment.Tile != _trainTile)
        {
            if (_trainTile is not null)
                Event(string.Create(C, $"TILE       train {watched.Id} went into tile {front.Segment.Tile.I}, {front.Segment.Tile.J}"), always: true);
            _trainTile = front.Segment.Tile;
        }

        (_stepsBefore, _steps) = (_steps, [.. Workers.List.Where(w => w.IsStep).Select(w => (w.Name, w.Within?.Name, w.Current))]);
        var paused = GC.GetTotalPauseDuration();
        (_pausedBefore, _pausedNow, _paused) = (_pausedNow, (paused - _paused).TotalMilliseconds, paused);
        if (seconds > Hitch)
        {
            (_hitches, _worstHitch) = (_hitches + 1, Math.Max(_worstHitch, seconds));
            var collector = _pausedNow + _pausedBefore is var gc and >= 5.0 ? string.Create(C, $"; .NET's garbage collector paused it {gc:0} ms") : "";
            Event($"HITCH      a frame took {Ms(seconds)}, {Ms(Game.Instance.FrameCpuMs / 1000.0)} of it the main thread's work{Costliest()}{collector}");
        }

        foreach (var taken in client.TakenNow)
        {
            _snapshots++;
            if (_sinceSnapshot > Gap)
            {
                (_gaps, _worstGap) = (_gaps + 1, Math.Max(_worstGap, _sinceSnapshot));
                Event($"GAP        no snapshot for {Ms(_sinceSnapshot)}");
            }

            _sinceSnapshot = 0.0;
            if (_lead is { } before && Math.Abs(taken.Lead - before) >= ClockMove)
            {
                _clockMoves++;
                Event(string.Create(C, $"CLOCK      the host's clock went from {before:0.0} to {taken.Lead:0.0} steps ahead ({(taken.Lead - before) * Simulation.Step * 1000.0:+0;-0} ms)"));
            }

            _lead = taken.Lead;
            if (_offset is { } was && taken.Offset != was)
            {
                _offsetMoves++;
                Event(string.Create(C, $"OFFSET     snapshots run on {taken.Offset} steps past the host's, not {was} ({taken.Offset - was:+0;-0}: every train moved a step's travel each)"));
            }

            _offset = taken.Offset;
            if (taken.Steps > Train.MostAhead)
            {
                _behind++;
                Event($"BEHIND     a snapshot {Ms(taken.Steps * Simulation.Step)} old was run on only {Ms(Train.MostAhead * Simulation.Step)}");
            }

            // (Another player's train is drawn between its snapshots, not as it's run here: its copy put right isn't seen, so it's counted
            // apart.)
            foreach (var (train, error, jumped, speed, others) in taken.Trains)
            {
                var size = Math.Abs(error);
                if (others)
                {
                    if (jumped)
                        _watchedJumps++;
                    else if (size >= Corrected)
                        _watchedCorrections++;
                    continue;
                }

                (_most, _worstCorrection) = (Math.Max(_most, size), Math.Max(_worstCorrection, size));
                if (jumped)
                    (_jumps, _jumpsNow) = (_jumps + 1, _jumpsNow + 1);
                else if (size >= Corrected)
                    _corrections++;
                else
                    continue;
                Event(string.Create(C,
                    $"{(jumped ? "JUMP     " : "CORRECTED")}  train {train} found {error * 100.0:+0.0;-0.0} cm out at {Math.Abs(speed) * Mph:0.0} mph, run on {taken.Steps} steps"));
            }
        }

        var mph = watched is null ? (double?)null : Math.Abs(watched.Speed) * Mph;
        _topSpeed = Math.Max(_topSpeed, mph ?? 0.0);
        if (driving && watched is not null)
        {
            _driving = true;
            _drove = string.Create(C, $"driving train {(watched.Symbol.Length > 0 ? watched.Symbol : watched.Id.ToString(C))} ({watched.Cars.Count} cars)");
        }

        if (_second >= 1.0)
            Second(client, mph);
        return Elapsed >= Longest ? Stop() : null;
    }

    /// Stopped and saved: where to (none: it couldn't be, and why's in the log).
    public string? Stop()
    {
        if (!Running)
            return null;
        Running = false;
        var text = new StringBuilder()
            .AppendLine("HIGHBALL NETWORK AUDIT")
            .AppendLine(string.Create(C, $"Started   {_started:yyyy-MM-dd HH:mm:ss}, ran {Clock(Elapsed, false)}{(Elapsed >= Longest ? " (its longest)" : " (stopped)")}"))
            .AppendLine(string.Create(C, $"Player    {_player}, {(_drivenSeconds * 2 > _seconds ? _drove.ToUpperInvariant() : "SPECTATING")}"
                + $"{(_drivenSeconds > 0 && _drivenSeconds * 2 <= _seconds ? $" (drove for {_drivenSeconds} s)" : "")}"))
            .AppendLine($"Host      {_address}")
            .AppendLine()
            .AppendLine(string.Create(C, $"Top speed       {_topSpeed:0.0} mph"))
            .AppendLine(string.Create(C, $"Hitches         {_hitches} (frames over {Ms(Hitch)}; worst {Ms(_worstHitch)}; the simulation catches up {Ms(Simulation.Step * Simulation.MostSteps)} a frame)"))
            .AppendLine(string.Create(C, $"Gaps            {_gaps} (no snapshot for over {Ms(Gap)}; worst {Ms(_worstGap)})"))
            .AppendLine(string.Create(C, $"Clock moves     {_clockMoves} (the host's step {ClockMove} or more steps further ahead or behind at once)"))
            .AppendLine(string.Create(C, $"Offset moves    {_offsetMoves} (the whole steps snapshots are run on by moved: the clocks drifted apart, or one game hitched)"))
            .AppendLine(string.Create(C, $"Behind          {_behind} (snapshots older than {Ms(Train.MostAhead * Simulation.Step)}, run on only that far)"))
            .AppendLine(string.Create(C, $"Jumps           {_jumps} (trains put right {Train.EasedMost * 100.0:0} cm or more with what was still being eased in: too far to ease)"))
            .AppendLine(string.Create(C, $"Corrections     {_corrections} (trains found {Corrected * 100.0:0} cm or more out, eased in); the most out, {_worstCorrection * 100.0:0.0} cm"))
            .AppendLine(string.Create(C, $"Others' trains  {_watchedCorrections} corrections, {_watchedJumps} jumps (other players' trains, drawn between snapshots: not seen)"))
            .AppendLine(string.Create(C, $"Not written     {_heldAll} (past {MostEventsASecond} a second)"))
            .AppendLine()
            .AppendLine("TIME       ROLE     MPH   FPS  SLOWEST   CPU     MAIN    GPU   GC ALL/FULL   PING   LOSS  SNAPS    AGE  SPREAD  MOST CM  JUMPS")
            .Append(_lines);
        try
        {
            Directory.CreateDirectory(Folder);
            var name = $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}";
            var path = Path.Combine(Folder, name + ".txt");
            for (var k = 2; File.Exists(path); k++)
                path = Path.Combine(Folder, string.Create(C, $"{name} ({k}).txt"));
            File.WriteAllText(path, text.ToString());
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RailWerkz.Core.Logging.Log.Warn($"The network audit couldn't be saved: {e.Message}");
            return null;
        }
    }

    /// The second's line, and the next second begun.
    private void Second(ClientLink client, double? mph)
    {
        var link = client.Link;
        var (cpu, collections, full) = (Process.GetCurrentProcess().TotalProcessorTime, GC.CollectionCount(0), GC.CollectionCount(2));
        var busy = (cpu - _cpu).TotalSeconds / Math.Max(_second, 1e-3) / Environment.ProcessorCount * 100.0;
        var gpu = GpuSensors.Read() is { Load: >= 0 } reading ? reading.Load.ToString(C) : "-";
        _lines.AppendLine(string.Create(C, $"{Clock(Elapsed, false),-9}  {(_driving ? "DRIVE" : "WATCH"),-5} {(mph is { } m ? m.ToString("0.0", C) : "-"),6} "
            + $"{_frames,5} {_slowest * 1000.0,6:0} ms {busy,4:0} % {_mainMost,5:0} ms {gpu,4} % {collections - _collections,5}/{full - _fullCollections,-5} "
            + $"{(link is { } l ? l.Ping.ToString(C) : "-"),5} ms {(link is { } k ? (k.Loss * 100f).ToString("0.0", C) : "-"),5} % "
            + $"{_snapshots,5} {client.Clock.Age * 1000.0,4:0} ms {client.Clock.Spread * 1000.0,4:0} ms {_most * 100.0,8:0.0} {_jumpsNow,6}"
            + $"{(_held > 0 ? $"   ({_held} more not written)" : "")}"));
        (_seconds, _drivenSeconds) = (_seconds + 1, _drivenSeconds + (_driving ? 1 : 0));
        (_second, _slowest, _most, _frames, _snapshots, _jumpsNow, _events, _held, _driving) = (_second % 1.0, 0.0, 0.0, 0, 0, 0, 0, 0, false);
        (_cpu, _collections, _fullCollections, _mainMost) = (cpu, collections, full, 0.0);
    }

    /// The main thread's costliest steps over the last two frames (those of 5 ms or more, the three costliest; each with its costliest
    /// part, where it has one of 5 ms or more), for a hitch's line.
    private string Costliest()
    {
        var times = _steps.Concat(_stepsBefore).GroupBy(s => (s.Name, s.Within)).Select(g => (g.Key.Name, g.Key.Within, Ms: g.Sum(s => s.Ms))).ToList();
        var costliest = times.Where(s => s.Within is null && s.Ms >= 5.0).OrderByDescending(s => s.Ms).Take(3).Select(s =>
            times.Where(p => p.Within == s.Name && p.Ms >= 5.0).OrderByDescending(p => p.Ms).FirstOrDefault() is { Name: not null } part
                ? string.Create(C, $"{s.Name} {s.Ms:0} ms: {part.Name} {part.Ms:0} ms")
                : string.Create(C, $"{s.Name} {s.Ms:0} ms")).ToList();
        return costliest.Count > 0 ? $" ({string.Join(", ", costliest)})" : "";
    }

    /// Something gone wrong, written with when it was (if there's been room this second; always, written whatever).
    private void Event(string what, bool always = false)
    {
        if (!always && _events++ >= MostEventsASecond)
        {
            (_held, _heldAll) = (_held + 1, _heldAll + 1);
            return;
        }

        _lines.AppendLine($"{Clock(Elapsed, true)}  {what}");
    }

    /// How long it's run, as minutes and seconds (and thousandths).
    private static string Clock(double seconds, bool fine) =>
        fine ? string.Create(C, $"{(int)(seconds / 60.0):00}:{seconds % 60.0:00.000}") : string.Create(C, $"{(int)(seconds / 60.0):00}:{(int)(seconds % 60.0):00}");

    private static string Ms(double seconds) => string.Create(C, $"{seconds * 1000.0:0} ms");
}
