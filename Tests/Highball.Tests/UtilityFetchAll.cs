using Highball.App;
using Highball.Editor;
using Highball.Screens;
using Highball.World;

namespace Highball.Tests;

/// The utility lines of every 1 m tile of the route that's without them fetched, as the Tiles window's Fetch utility lines does: what
/// came in counted, by the model each marker would place.
public sealed class UtilityFetchAll : ITest
{
    public string Name => "utility-fetch";
    public TimeSpan Longest => TimeSpan.FromMinutes(90);

    public IEnumerable<Step> Run(Run run)
    {
        yield return Step.Until(() => Game.Instance?.Top is MainMenuScreen, 60, "the main menu");
        var missing = UtilityFetch.Missing(TileFiles.Downloaded());
        run.Note($"NOTE  {missing.Count} 1 m tiles without utility lines in {TileFiles.RouteFolder}");
        var fetch = new UtilityFetch(missing);
        var noted = 0;
        while (!fetch.Finished)
        {
            yield return Step.For(10.0);
            if (fetch.Done - noted >= 48)
            {
                noted = fetch.Done;
                run.Note($"      {fetch.Done} of {fetch.Total}, {fetch.Bytes / (1024.0 * 1024.0):0.0} MB");
            }
        }

        var models = new Dictionary<string, int>();
        var (lines, empty) = (0, 0);
        foreach (var tile in missing)
        {
            var path = Path.Combine(TileFiles.FolderOf(tile), UtilityTile.FileName);
            if (!File.Exists(path))
                continue;
            var u = UtilityTile.Read(path);
            lines += u.Lines.Count;
            var guides = u.Guides(tile).Where(g => g.Look >= UtilityTile.MarkerLook).ToList();
            empty += guides.Count == 0 ? 1 : 0;
            foreach (var line in u.Lines)
                foreach (var pole in line.Poles.Where(p => Tiles.Under(p.X, p.Z) == tile))
                    if (UtilityTile.ModelFor(line, pole) is { } m)
                        models[m] = models.GetValueOrDefault(m) + 1;
            foreach (var pole in u.Loose.Where(p => Tiles.Under(p.X, p.Z) == tile))
                if (UtilityTile.ModelFor(null, pole) is { } m)
                    models[m] = models.GetValueOrDefault(m) + 1;
        }

        run.Note($"NOTE  {lines} line stretches; {empty} tiles with no markers; {string.Join(", ", models.OrderByDescending(m => m.Value).Select(m => $"{m.Key} x{m.Value}"))}");
        run.Check(fetch.Error is null && fetch.Failed == 0 && fetch.Done == fetch.Total, $"Fetched {fetch.Done} of {fetch.Total} ({fetch.Failed} failed, {fetch.Bytes / (1024.0 * 1024.0):0.0} MB; {fetch.Error ?? "no error"})");
        run.Pass("Utility lines fetched");
    }
}
