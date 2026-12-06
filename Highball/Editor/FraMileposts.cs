using System.Globalization;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Editor;

/// The FRA's railroad mileposts (the Federal Railroad Administration's Rail Mileposts, public domain: Vendor/FRA/Rail_Mileposts_*.csv,
/// the newest there): where each milepost is, whose railroad's it is, and its number, filed by the route's tile it's in (its place in the
/// route's metres). Read once, in the background, the first time they're wanted; none till then, or where there's no such file.
public static class FraMileposts
{
    /// A milepost: where (the route's metres, x east, z south), whose (its railroad's mark: CSXT, NS), and its number.
    public readonly record struct Post(double X, double Z, string Railroad, int Number);

    private static Task<Dictionary<Tile, List<Post>>>? _read;

    /// The mileposts in a tile, if they've been read (none till they are).
    public static IReadOnlyList<Post> In(Tile tile)
    {
        _read ??= Task.Run(Read);
        return _read.IsCompletedSuccessfully && _read.Result.TryGetValue(tile, out var posts) ? posts : [];
    }

    private static Dictionary<Tile, List<Post>> Read()
    {
        var byTile = new Dictionary<Tile, List<Post>>();
        var folder = ContentPath.Get("Vendor/FRA");
        var file = Directory.Exists(folder) ? Directory.GetFiles(folder, "Rail_Mileposts_*.csv").Order(StringComparer.Ordinal).LastOrDefault() : null;
        if (file is null)
            return byTile;
        try
        {
            using var reader = new StreamReader(file);
            var header = Fields(reader.ReadLine() ?? "");
            var (road, number, lat, lon) = (header.IndexOf("RAILROAD"), header.IndexOf("MILEPOST"), header.IndexOf("LAT"), header.IndexOf("LONG"));
            if (road < 0 || number < 0 || lat < 0 || lon < 0)
                throw new InvalidDataException("not the columns it should have");
            var c = CultureInfo.InvariantCulture;
            while (reader.ReadLine() is { } line)
            {
                var f = Fields(line);
                if (f.Count <= Math.Max(Math.Max(road, number), Math.Max(lat, lon))
                    || !double.TryParse(f[lat], NumberStyles.Float, c, out var la) || !double.TryParse(f[lon], NumberStyles.Float, c, out var lo)
                    || !int.TryParse(f[number], NumberStyles.Integer | NumberStyles.AllowThousands, c, out var n))
                    continue;
                var (x, y) = Tiles.Forward(la, lo);
                var tile = new Tile((int)Math.Floor(x / Tiles.Size), (int)Math.Floor(y / Tiles.Size));
                if (!byTile.TryGetValue(tile, out var posts))
                    byTile[tile] = posts = [];
                posts.Add(new Post(x, -y, f[road], n));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Warn($"FRA mileposts: {e.Message}");
        }

        return byTile;
    }

    /// A line's fields, each as it's quoted (a comma inside quotes is part of its field).
    private static List<string> Fields(string line)
    {
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                    quoted = !quoted;
            }
            else if (ch == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
                field.Append(ch);
        }

        fields.Add(field.ToString());
        return fields;
    }
}
