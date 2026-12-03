using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Server;

/// The dedicated server: a route opened with nothing drawn (its ground's source and its track, read round the trains and round every
/// player's camera: RouteWorld.UpdateServer), its trains run and players taken in as any host does (HostLink), and how it's going shown
/// in the console (Readout). Which route and port: Server.json beside it ({ "Route": "...", "Port": 27960 }), then the command line
/// (--route, --port) over it; no route given and only one there, that one. Ctrl+C stops it.
public static class Program
{
    /// How long a turn of the loop takes at least (seconds): the trains run at their own fixed step (Simulation.Step) however many
    /// turns there are, and snapshots go out at theirs.
    private const double Turn = 1.0 / 60.0;

    public static int Main(string[] args)
    {
        ContentPath.AppName = "HighballServer";
        Log.Init();
        try
        {
            return Run(args);
        }
        catch (Exception e)
        {
            Log.Error($"Fatal: {e}");
            throw;
        }
        finally
        {
            Log.Shutdown();
        }
    }

    private static int Run(string[] args)
    {
        Log.Info($"Highball Server {typeof(Program).Assembly.GetName().Version}");
        if (Choose(args) is not var (route, port))
            return 1;

        var stop = false;
        Console.CancelKeyPress += (_, e) => (e.Cancel, stop) = (true, true);
        TimeBeginPeriod(1); // (Sleep to the millisecond, not Windows' default 15.6 ms, so the turns come evenly.)

        Log.Info($"Opening {TileFiles.RouteName(route)} on port {port}");
        var (world, simulation) = Simulation.Open(route, remote: false, drawn: false);
        using var link = new HostLink(simulation, route, port);
        if (link.Status is { } why)
        {
            Log.Error($"Couldn't host on port {port}: {why}");
            world.Dispose();
            return 1;
        }

        using var readout = new Readout(route, port);
        var clock = Stopwatch.StartNew();
        var last = 0.0;
        while (!stop)
        {
            var now = clock.Elapsed.TotalSeconds;
            var seconds = now - last;
            last = now;

            if (world.TakeOpened() is not null)
                Log.Info("Route open");
            if (world.Terrain is not null)
            {
                var started = Stopwatch.GetTimestamp();
                simulation.Advance(seconds);
                readout.Stepped(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            // (The players heard and the snapshot sent once the trains are run on to now: it's stamped with now, HostClock.)
            link.Update(seconds, System.Diagnostics.Stopwatch.GetTimestamp());
            if (world.Terrain is not null)
            {
                var tiles = simulation.Tiles();
                tiles.UnionWith(link.LookedAt);
                world.UpdateServer(tiles);
            }

            readout.Update(now, world, simulation, link);
            if (Turn - (clock.Elapsed.TotalSeconds - now) is var spare and > 0.0)
                Thread.Sleep(TimeSpan.FromSeconds(spare));
        }

        world.Dispose();
        Log.Info("Server stopped");
        return 0;
    }

    /// The route and port to host: Server.json's, then the command line's over it. None, if they're wrong (said why, and what there is).
    private static (string Route, int Port)? Choose(string[] args)
    {
        var (route, port) = ((string?)null, Protocol.DefaultPort);
        var file = Path.Combine(AppContext.BaseDirectory, "Server.json");
        if (File.Exists(file))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<ServerFile>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                (route, port) = (settings?.Route ?? route, settings?.Port ?? port);
            }
            catch (JsonException e)
            {
                Log.Error($"Server.json: {e.Message}");
                return null;
            }
        }

        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "--route" when value is not null:
                    route = value;
                    i++;
                    break;
                case "--port" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536:
                    port = p;
                    i++;
                    break;
                default:
                    Log.Error($"Not understood: {args[i]}. Use --route <route> and --port <port>.");
                    return null;
            }
        }

        var routes = TileFiles.Routes();
        var chosen = route is null
            ? routes.Length == 1 ? routes[0] : null
            : routes.FirstOrDefault(r => string.Equals(r, route, StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(TileFiles.RouteName(r), route, StringComparison.OrdinalIgnoreCase));
        if (chosen is not null)
            return (chosen, port);

        Log.Error(routes.Length == 0 ? $"No routes in {Path.Combine(ContentPath.SourceRoot, "Route")}"
            : route is null ? "Which route? Give one in Server.json or with --route."
            : $"No route called {route}.");
        foreach (var r in routes)
            Log.Info($"  {r} ({TileFiles.RouteName(r)})");
        return null;
    }

    /// Server.json.
    private sealed record ServerFile(string? Route, int? Port);

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);
}
