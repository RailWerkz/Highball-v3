using Highball.Session;
using Highball.Session.Route;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

// The dedicated server, no window:  Highball.Server [--route FOLDER] [--port N] [--title "Route name"]
ContentPath.AppName = "Highball.Server";
Log.Init();

var port = Protocol.DefaultPort;
var title = "Untitled";
string? routeFolder = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
            port = p;
            i++;
            break;
        case "--title" when i + 1 < args.Length:
            title = args[++i];
            break;
        case "--route" when i + 1 < args.Length:
            routeFolder = args[++i];
            break;
        default:
            Console.WriteLine("Highball.Server [--route FOLDER] [--port N] [--title \"Route name\"]");
            return 1;
    }
}

using var links = RakNetServerLinks.Listen(port, Protocol.MaxPlayers, out var error);
if (links is null)
{
    Console.WriteLine(error);
    Log.Shutdown();
    return 1;
}

var state = new SessionState { RouteTitle = title };
if (routeFolder is not null)
{
    state.Route = RouteFiles.Load(Path.GetFullPath(routeFolder));
    if (title == "Untitled")
        state.RouteTitle = state.Route.Info.Name;
    Console.WriteLine($"Route {state.Route.Info.Name}: {state.Route.Cells.Count} cells, {state.Route.AllWays.Count():N0} ways, hash {state.Route.Hash():X16}");
}

var server = new SessionServer(links, state);
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    server.Stop();
};

Console.WriteLine($"Highball server: \"{state.RouteTitle}\" on UDP {port}, protocol {Protocol.Version}, {Protocol.TicksPerSecond} ticks a second. Ctrl+C stops it.");
server.Run();
Console.WriteLine($"Stopped after {server.Ticks} ticks at seq {server.State.Seq}.");
Log.Shutdown();
return 0;
