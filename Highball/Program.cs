using Highball.App;
using RailWerkz.Core.Logging;

try
{
    // (TMDS.exe beside Highball.exe is the same program under its own name: Highball.csproj.)
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { } name && name.Equals(Tmds.Title, StringComparison.OrdinalIgnoreCase))
        Tmds.Run();
    else
        Game.Run(args);
}
catch (Exception e)
{
    Log.Error($"Fatal: {e}");
    Log.Shutdown();
    throw;
}
