using System.Text.Json;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.App;

/// One of the game's releases: its build (v3.0.433), its patch (433: every commit on Highball counted), the day it was made, who made
/// it, and what changed.
public sealed record Release(string Build, int Patch, DateOnly Date, string Author, string[] Changes);

/// The game's build and its release history, from Content/Versions/<month>.X.<year>.json (Tools/Commit.py adds a release to this
/// month's file with every commit). Read once, when first asked for.
public static class Versions
{
    private static Release[]? _history;

    /// Every release, newest first (none: no version files).
    public static Release[] History => _history ??= Read();

    /// The build running: the newest release's ("v?" with no version files).
    public static string Build => History.Length > 0 ? History[0].Build : "v?";

    private static Release[] Read()
    {
        var folder = ContentPath.Get("Versions");
        if (!Directory.Exists(folder))
            return [];
        var releases = new List<Release>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.X.*.json"))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                if (!json.RootElement.TryGetProperty("game", out var game) || !game.TryGetProperty("releases", out var list))
                    continue;
                foreach (var r in list.EnumerateArray())
                    releases.Add(new Release(r.GetProperty("build").GetString() ?? "", int.Parse(r.GetProperty("patch").GetString() ?? "0"),
                        DateOnly.Parse(r.GetProperty("date").GetString() ?? "2000-01-01", System.Globalization.CultureInfo.InvariantCulture),
                        r.GetProperty("author").GetString() ?? "", [.. r.GetProperty("changes").EnumerateArray().Select(c => c.GetString() ?? "")]));
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
            {
                Log.Warn($"Couldn't read the version file {Path.GetFileName(file)}: {e.Message}");
            }
        }

        return [.. releases.OrderByDescending(r => r.Patch)];
    }
}
