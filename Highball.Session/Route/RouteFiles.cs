using System.IO.Compression;
using System.Text.Json;

namespace Highball.Session.Route;

/// A route on disk:
///   Route.json            its facts (RouteInfo) and the format
///   Cells/I_J.cell        each cell's bytes (RouteCell.Bytes), Brotli-compressed; Cells/Loose.cell for what has no place
///   Terrain/I_J/          each built terrain tile's files (heights, cover, tile facts), as v2 made them
/// A cell's file holds exactly what's sent to a player joining, so a save is only ever the cells that changed, and the
/// route a player loads is byte for byte the route the server holds.
public static class RouteFiles
{
    public const int Format = 1;
    public const string CellsFolder = "Cells";
    public const string TerrainFolder = "Terrain";
    private const string InfoName = "Route.json";

    private sealed record InfoFile(int Format, RouteInfo Info);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string CellPath(string folder, CellKey key) => Path.Combine(folder, CellsFolder, $"{key}.cell");

    public static bool Exists(string folder) => File.Exists(Path.Combine(folder, InfoName));

    /// Writes the route's facts, every cell given (all of them if null), and takes out the files of cells no longer there.
    public static void Save(string folder, RouteState route, IEnumerable<CellKey>? only = null)
    {
        Directory.CreateDirectory(Path.Combine(folder, CellsFolder));
        WriteAtomic(Path.Combine(folder, InfoName), JsonSerializer.SerializeToUtf8Bytes(new InfoFile(Format, route.Info), Json));

        var keys = only?.ToHashSet() ?? [.. route.Cells.Keys];
        Parallel.ForEach(keys, key =>
        {
            var path = CellPath(folder, key);
            if (route.Cells.TryGetValue(key, out var cell))
                WriteAtomic(path, Compress(cell.Bytes));
            else if (File.Exists(path))
                File.Delete(path);
        });

        if (only is null)
            foreach (var file in Directory.GetFiles(Path.Combine(folder, CellsFolder), "*.cell"))
                if (CellKey.TryParse(Path.GetFileNameWithoutExtension(file), out var key) && !route.Cells.ContainsKey(key))
                    File.Delete(file);
    }

    public static RouteState Load(string folder)
    {
        var info = JsonSerializer.Deserialize<InfoFile>(File.ReadAllBytes(Path.Combine(folder, InfoName)))
                   ?? throw new InvalidDataException($"{folder}: Route.json is empty");
        if (info.Format != Format)
            throw new InvalidDataException($"{folder}: route format {info.Format}; this game reads {Format}.");

        var files = Directory.Exists(Path.Combine(folder, CellsFolder)) ? Directory.GetFiles(Path.Combine(folder, CellsFolder), "*.cell") : [];
        var cells = new RouteCell[files.Length];
        Parallel.For(0, files.Length, i =>
        {
            var cell = RouteCell.Decode(Decompress(File.ReadAllBytes(files[i])));
            if (cell.Key.ToString() != Path.GetFileNameWithoutExtension(files[i]))
                throw new InvalidDataException($"{files[i]} holds cell {cell.Key}.");
            cells[i] = cell;
        });
        return new RouteState(info.Info, cells);
    }

    private static byte[] Compress(byte[] raw)
    {
        var output = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        if (!BrotliEncoder.TryCompress(raw, output, out var length, 5, 22))
            throw new InvalidOperationException("Brotli failed");
        return output[..length];
    }

    private static byte[] Decompress(byte[] data)
    {
        using var raw = new MemoryStream();
        using (var brotli = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress))
            brotli.CopyTo(raw);
        return raw.ToArray();
    }

    /// Written beside the file and moved over it, so a file is never seen half written.
    private static void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
