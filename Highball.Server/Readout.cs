using System.Globalization;
using System.Text;
using Highball.Net;
using Highball.Sim;
using Highball.World;

namespace Highball.Server;

/// How the server's going, in the console, drawn over again once a second: the server (its route, port, how long it's been up, the
/// players in), the simulation (how long its steps take, on average and at worst over the last second, its trains and cars, the track
/// tiles read in), the network (what goes out and comes in a second, bytes and messages, bytes sent again, the snapshots' size and rate),
/// a row for each player (their ping, the train they're driving, what goes to and comes from them a second, the packets lost), and under
/// it all the log's last lines, as many as fit. The log's taken from the console (what Log writes there) to be drawn with the rest. With
/// the output not a console (sent to a file), the log goes through as it is, and a line of the numbers is written every minute.
public sealed class Readout : IDisposable
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    private const double Every = 1.0, LineEvery = 60.0;

    private readonly string _route;
    private readonly int _port;
    private readonly TextWriter _console = Console.Out;
    private readonly bool _drawn = !Console.IsOutputRedirected;
    private readonly Queue<string> _log = new();
    private readonly Lock _gate = new();

    /// The steps' time this second so far (their total, the longest, how many turns ran them) and as it was over the last; the messages
    /// counted when that second started and how many went out and came in a second over it; when it was last drawn (and written).
    private double _stepTotal, _stepWorst;
    private int _steps;
    private (double Average, double Worst) _step;
    private (long Sent, long Received) _countedAt, _messages;
    private double _drawnAt, _writtenAt;

    public Readout(string route, int port)
    {
        (_route, _port) = (route, port);
        if (!_drawn)
            return;
        Console.SetOut(new Catcher(this));
        Console.CursorVisible = false;
        Console.Clear();
    }

    /// A step of the trains run, taking so long (ms).
    public void Stepped(double milliseconds) => (_stepTotal, _stepWorst, _steps) = (_stepTotal + milliseconds, Math.Max(_stepWorst, milliseconds), _steps + 1);

    /// Once a turn of the loop (now: seconds since it started): once a second, the numbers taken and drawn.
    public void Update(double now, RouteWorld world, Simulation simulation, HostLink link)
    {
        if (now - _drawnAt < Every)
            return;
        var second = now - _drawnAt;
        _drawnAt = now;
        _step = (_steps > 0 ? _stepTotal / _steps : 0.0, _stepWorst);
        _messages = ((long)((link.Sent - _countedAt.Sent) / second), (long)((link.Received - _countedAt.Received) / second));
        _countedAt = (link.Sent, link.Received);
        (_stepTotal, _stepWorst, _steps) = (0.0, 0.0, 0);

        var lines = Lines(now, world, simulation, link);
        if (_drawn)
            Draw(lines);
        else if (now - _writtenAt >= LineEvery)
        {
            _writtenAt = now;
            foreach (var line in lines.Take(3))
                _console.WriteLine(line);
        }
    }

    private List<string> Lines(double now, RouteWorld world, Simulation simulation, HostLink link)
    {
        var players = link.Players.ToList();
        var links = players.Select(p => p.Link).OfType<Session.Link>().ToList();
        var up = TimeSpan.FromSeconds(now);
        var lines = new List<string>
        {
            string.Create(C, $"HIGHBALL SERVER   {TileFiles.RouteName(_route)}   port {_port}   up {(int)up.TotalHours:00}:{up:mm\\:ss}   players {players.Count}/{Protocol.Players}   {(world.Terrain is null ? "opening the route" : "running")}"),
            string.Create(C, $"SIMULATION   step {_step.Average:0.00} ms   worst {_step.Worst:0.00} ms   trains {simulation.Trains.Count}   cars {simulation.Trains.Sum(t => t.Cars.Count)}   track tiles {world.Track.Loaded}"),
            string.Create(C, $"NETWORK      out {Rate(links.Aggregate(0UL, (s, l) => s + l.Out))}   in {Rate(links.Aggregate(0UL, (s, l) => s + l.In))}   resent {Rate(links.Aggregate(0UL, (s, l) => s + l.Resent))}   messages {_messages.Sent}/s out, {_messages.Received}/s in   snapshot {link.SnapshotBytes} B at {1.0 / Simulation.SnapshotEvery:0}/s"),
            "",
            $"{"PLAYER",-8}{"PING",-9}{"TRAIN",-18}{"OUT",-13}{"IN",-13}LOSS",
        };
        foreach (var (player, connection) in players)
        {
            var train = simulation.TrainOf(player);
            var name = train is null ? "-" : train.Symbol.Length > 0 ? train.Symbol : string.Create(C, $"train {train.Id}");
            lines.Add(connection is { } l
                ? string.Create(C, $"{player,-8}{l.Ping + " ms",-9}{name,-18}{Rate(l.Out),-13}{Rate(l.In),-13}{l.Loss * 100f:0.0}%")
                : string.Create(C, $"{player,-8}{"-",-9}{name,-18}"));
        }

        return lines;
    }

    /// The numbers at the top, the log's last lines under them, each line written over the last time's (no flicker), past the window
    /// cleared.
    private void Draw(List<string> lines)
    {
        int width, height;
        try
        {
            (width, height) = (Math.Max(20, Console.WindowWidth - 1), Math.Max(10, Console.WindowHeight));
        }
        catch (IOException)
        {
            return;
        }

        lines.Add("");
        lines.Add("LOG");
        lock (_gate)
            lines.AddRange(_log.TakeLast(Math.Max(0, height - lines.Count - 1)));

        var text = new StringBuilder();
        for (var i = 0; i < height - 1; i++)
        {
            var line = i < lines.Count ? lines[i] : "";
            text.Append(line.Length > width ? line[..width] : line.PadRight(width)).Append('\n');
        }

        try
        {
            Console.SetCursorPosition(0, 0);
        }
        catch (IOException)
        {
            return;
        }

        _console.Write(text.ToString());
    }

    /// A line the log wrote, kept to be drawn (the last hundred).
    private void Take(string line)
    {
        lock (_gate)
        {
            _log.Enqueue(line);
            while (_log.Count > 100)
                _log.Dequeue();
        }
    }

    /// Bytes a second, in KB.
    private static string Rate(ulong bytes) => string.Create(C, $"{bytes / 1024.0:0.0} KB/s");

    /// The console as it was, and the log's last lines written out as they are, so nothing's lost once it's stopped.
    public void Dispose()
    {
        if (!_drawn)
            return;
        Console.SetOut(_console);
        Console.CursorVisible = true;
        Console.Clear();
        lock (_gate)
            foreach (var line in _log)
                _console.WriteLine(line);
    }

    /// What's written to the console while it's drawn: taken a line at a time, for Draw.
    private sealed class Catcher(Readout readout) : TextWriter
    {
        private readonly StringBuilder _line = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                readout.Take(_line.ToString().TrimEnd('\r'));
                _line.Clear();
            }
            else
                _line.Append(value);
        }

        public override void Write(string? value)
        {
            foreach (var c in value ?? "")
                Write(c);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Write('\n');
        }
    }
}
