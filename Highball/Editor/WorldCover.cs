using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using Highball.World;

namespace Highball.Editor;

/// ESA WorldCover 2021 (v200, 10 m, CC-BY 4.0): what covers the land, by class (10 trees, 20 shrubland, 30 grassland, 40 cropland,
/// 50 built-up, 60 bare, 70 snow and ice, 80 water, 90 wetland, 95 mangroves, 100 moss and lichen). Read from its public cloud-optimised
/// GeoTIFFs, one for each 3 by 3 degrees, with range requests: each file's header once, then only the 1024-pixel tiles of it a tile of
/// the route covers (deflated bytes, a byte a pixel, rows north to south from the file's north-west corner, 1/12000 of a degree each).
/// A part of the world with no file (the open sea) is water.
public sealed class WorldCover(HttpClient http, Func<HttpResponseMessage, CancellationToken, Task<byte[]>> body)
{
    /// How many cells a tile of the route's cover has a side (8 m each).
    public const int Cells = Highball.World.TileFiles.CoverCells;

    private const string Base = "https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/";
    private const int FileDegrees = 3;
    private const int PixelsPerDegree = 12000;
    private const byte Water = 80;

    private sealed record Header(int Size, int TileSize, uint[] Offsets, uint[] Counts);

    private readonly ConcurrentDictionary<string, Task<Header?>> _headers = new();
    private readonly ConcurrentDictionary<(string File, int Tile), Task<byte[]>> _tiles = new();

    /// A tile of the route's cover: Cells by Cells classes, rows south to north (as its heights), each the class under its middle.
    public async Task<byte[]> Of(Tile tile, CancellationToken token)
    {
        var cover = new byte[Cells * Cells];
        // (Every cell's place first, then the pixels they need fetched together.)
        var places = new (string File, int Px, int Py)[Cells * Cells];
        for (var row = 0; row < Cells; row++)
            for (var column = 0; column < Cells; column++)
            {
                var (lat, lon) = Tiles.Inverse((tile.I + (column + 0.5) / Cells) * Tiles.Size, (tile.J + (row + 0.5) / Cells) * Tiles.Size);
                var (fileLat, fileLon) = ((int)Math.Floor(lat / FileDegrees) * FileDegrees, (int)Math.Floor(lon / FileDegrees) * FileDegrees);
                // (The file's pixels run from its north-west corner.)
                var px = (int)Math.Floor((lon - fileLon) * PixelsPerDegree);
                var py = (int)Math.Floor((fileLat + FileDegrees - lat) * PixelsPerDegree);
                places[row * Cells + column] = (FileName(fileLat, fileLon), px, py);
            }

        foreach (var group in places.Select((p, i) => (p, i)).GroupBy(x => x.p.File))
        {
            var header = await HeaderOf(group.Key, token);
            if (header is null)
            {
                foreach (var (_, i) in group)
                    cover[i] = Water;
                continue;
            }

            var across = (header.Size + header.TileSize - 1) / header.TileSize;
            foreach (var byTile in group.GroupBy(x => Math.Clamp(x.p.Py, 0, header.Size - 1) / header.TileSize * across + Math.Clamp(x.p.Px, 0, header.Size - 1) / header.TileSize))
            {
                var pixels = await TileOf(group.Key, header, byTile.Key, token);
                foreach (var ((_, px, py), i) in byTile)
                {
                    var (x, y) = (Math.Clamp(px, 0, header.Size - 1) % header.TileSize, Math.Clamp(py, 0, header.Size - 1) % header.TileSize);
                    cover[i] = pixels.Length == 0 ? Water : pixels[y * header.TileSize + x];
                }
            }
        }

        // (A class of 0 is no data: the sea, past the coast.)
        for (var i = 0; i < cover.Length; i++)
            if (cover[i] == 0)
                cover[i] = Water;
        return cover;
    }

    /// The file covering the 3 by 3 degrees from a south-west corner: ..._N42W084_Map.tif.
    private static string FileName(int lat, int lon) => string.Create(CultureInfo.InvariantCulture,
        $"ESA_WorldCover_10m_2021_v200_{(lat >= 0 ? 'N' : 'S')}{Math.Abs(lat):00}{(lon >= 0 ? 'E' : 'W')}{Math.Abs(lon):000}_Map.tif");

    private Task<Header?> HeaderOf(string file, CancellationToken token) => _headers.GetOrAdd(file, f => ReadHeader(f, token));

    private Task<byte[]> TileOf(string file, Header header, int index, CancellationToken token) =>
        _tiles.GetOrAdd((file, index), _ => ReadTile(file, header, index, token));

    private async Task<byte[]?> Range(string file, long from, long count, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Base + file);
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, from + count - 1);
            try
            {
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    return null;
                response.EnsureSuccessStatusCode();
                return await body(response, token);
            }
            catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), token);
            }
        }
    }

    /// The first IFD of a file (the full-resolution image): its size, its tiles' size, and where each tile's bytes are. Null if there's
    /// no such file (the sea).
    private async Task<Header?> ReadHeader(string file, CancellationToken token)
    {
        const int Head = 65536;
        var d = await Range(file, 0, Head, token);
        if (d is null)
            return null;
        if (d.Length < 8 || d[0] != 'I' || d[1] != 'I' || BitConverter.ToUInt16(d, 2) != 42)
            throw new InvalidDataException($"{file}: not a little-endian TIFF");

        var ifd = (int)BitConverter.ToUInt32(d, 4);
        var count = BitConverter.ToUInt16(d, ifd);
        var (size, tileSize, compression) = (0, 0, 1);
        (long At, int N) offsets = default, counts = default;
        for (var k = 0; k < count; k++)
        {
            var at = ifd + 2 + k * 12;
            var (tag, type, n) = (BitConverter.ToUInt16(d, at), BitConverter.ToUInt16(d, at + 2), (int)BitConverter.ToUInt32(d, at + 4));
            var value = type == 3 ? BitConverter.ToUInt16(d, at + 8) : (int)BitConverter.ToUInt32(d, at + 8);
            switch (tag)
            {
                case 256: size = value; break;
                case 259: compression = value; break;
                case 322: tileSize = value; break;
                case 324: offsets = (n == 1 ? at + 8 : BitConverter.ToUInt32(d, at + 8), n); break;
                case 325: counts = (n == 1 ? at + 8 : BitConverter.ToUInt32(d, at + 8), n); break;
            }
        }

        if (compression != 8 || tileSize == 0 || size == 0)
            throw new InvalidDataException($"{file}: not deflated tiles");
        uint[] Read((long At, int N) array)
        {
            if (array.At + array.N * 4L > d.Length)
                throw new InvalidDataException($"{file}: its tile list is past the header read");
            var values = new uint[array.N];
            for (var i = 0; i < array.N; i++)
                values[i] = BitConverter.ToUInt32(d, (int)array.At + i * 4);
            return values;
        }

        return new Header(size, tileSize, Read(offsets), Read(counts));
    }

    /// One of a file's tiles, inflated: TileSize by TileSize classes, rows north to south.
    private async Task<byte[]> ReadTile(string file, Header header, int index, CancellationToken token)
    {
        var bytes = await Range(file, header.Offsets[index], header.Counts[index], token) ?? [];
        if (bytes.Length == 0)
            return [];
        using var inflate = new ZLibStream(new MemoryStream(bytes), CompressionMode.Decompress);
        var pixels = new byte[header.TileSize * header.TileSize];
        var read = 0;
        while (read < pixels.Length && inflate.Read(pixels, read, pixels.Length - read) is var n and > 0)
            read += n;
        return pixels;
    }
}
