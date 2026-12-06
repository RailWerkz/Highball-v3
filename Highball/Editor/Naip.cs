using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Highball.World;

namespace Highball.Editor;

/// USDA NAIP aerial photos (public domain; 0.6 m a pixel since 2016, 1 m before), from Microsoft's Planetary Computer. It finds the
/// photos over a tile (its STAC search, newest first), then reads each one's cloud-optimised GeoTIFF with range requests: the header once,
/// then only the 512-pixel tiles of it the tile of the route covers, at the coarsest of its levels no coarser than Coarsest a pixel
/// (deflated, red, green, blue and near infrared bytes, in UTM). Each of the route tile's pixels is taken from the newest photo that has
/// it, sampled where it falls in that photo's UTM zone.
public sealed class Naip(HttpClient http, Func<HttpResponseMessage, CancellationToken, Task<byte[]>> body)
{
    private const string Search = "https://planetarycomputer.microsoft.com/api/stac/v1/search";
    private const string TokenUrl = "https://planetarycomputer.microsoft.com/api/sas/v1/token/naip";

    /// The coarsest level of a photo it reads (metres a pixel).
    private const double Coarsest = 1.25;

    /// How far apart (pixels) the places it works out exactly in UTM are; those between are interpolated.
    private const int Grid = 32;

    /// How many range requests it has out at once.
    private const int RangesAtOnce = 12;

    /// How long it uses a token for before asking for another (they last a day).
    private static readonly TimeSpan TokenFor = TimeSpan.FromMinutes(45);

    private readonly SemaphoreSlim _ranges = new(RangesAtOnce);
    private readonly SemaphoreSlim _tokenGate = new(1);
    private (string Token, DateTime Until)? _token;
    private readonly ConcurrentDictionary<string, Task<Cog>> _cogs = new();

    /// One level of a photo: its size in pixels, its tiles' size, how many bytes a pixel, its predictor (2: each byte less the one to its
    /// left), and where each tile's bytes are.
    private sealed record Level(int Width, int Height, int TileSize, int Samples, int Predictor, long[] Offsets, long[] Counts);

    /// A photo: its EPSG code, its north-west corner (metres in that), its full-size pixel (metres), and its levels, finest first.
    private sealed record Cog(int Epsg, double West, double North, double Scale, List<Level> Levels);

    /// A tile's aerial photo: ImageryPixels a side, a metre a pixel, RGBA, rows north to south. Where no photo covers part of it, that
    /// part's the average of the rest; where none covers any of it, it throws.
    public async Task<byte[]> Photo(Tile tile, CancellationToken token)
    {
        const int side = TileFiles.ImageryPixels;
        var photo = new byte[side * side * 4];
        var filled = new bool[side * side];
        var left = side * side;
        var (x0, y0) = (tile.I * Tiles.Size, tile.J * Tiles.Size);
        foreach (var href in await ItemsOver(tile, token))
        {
            Cog cog;
            try
            {
                cog = await CogOf(href, token);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (Zone(cog.Epsg) is not { } zone)
                continue;
            var level = cog.Levels[0];
            foreach (var l in cog.Levels)
                if (cog.Scale * cog.Levels[0].Width / l.Width <= Coarsest)
                    level = l;
            var (sx, sy) = (cog.Scale * cog.Levels[0].Width / level.Width, cog.Scale * cog.Levels[0].Height / level.Height);
            var ts = level.TileSize;
            var across = (level.Width + ts - 1) / ts;

            // (Where the grid's places fall in the photo's level, in its pixels.)
            const int nodes = side / Grid + 1;
            var grid = new (double U, double V)[nodes * nodes];
            for (var row = 0; row < nodes; row++)
                for (var column = 0; column < nodes; column++)
                {
                    var (lat, lon) = Tiles.Inverse(x0 + column * Grid * Tiles.Size / side, y0 + Tiles.Size - row * Grid * Tiles.Size / side);
                    var (e, n) = Utm(lat, lon, zone);
                    grid[row * nodes + column] = ((e - cog.West) / sx - 0.5, (cog.North - n) / sy - 0.5);
                }

            (double U, double V) Source(int column, int row)
            {
                var (gx, gy) = ((column + 0.5) / Grid, (row + 0.5) / Grid);
                var (cx, cy) = (Math.Min((int)gx, nodes - 2), Math.Min((int)gy, nodes - 2));
                var (fx, fy) = (gx - cx, gy - cy);
                var (a, b) = (grid[cy * nodes + cx], grid[cy * nodes + cx + 1]);
                var (c, d) = (grid[(cy + 1) * nodes + cx], grid[(cy + 1) * nodes + cx + 1]);
                return ((a.U * (1 - fx) + b.U * fx) * (1 - fy) + (c.U * (1 - fx) + d.U * fx) * fy,
                    (a.V * (1 - fx) + b.V * fx) * (1 - fy) + (c.V * (1 - fx) + d.V * fx) * fy);
            }

            bool Inside(double u, double v) => u >= -0.5 && v >= -0.5 && u <= level.Width - 0.5 && v <= level.Height - 0.5;

            // (The photo's tiles the pixels still wanted need, fetched together.)
            var needed = new HashSet<int>();
            for (var row = 0; row < side; row++)
                for (var column = 0; column < side; column++)
                {
                    if (filled[row * side + column])
                        continue;
                    var (u, v) = Source(column, row);
                    if (!Inside(u, v))
                        continue;
                    var (iu, iv) = ((int)Math.Floor(u), (int)Math.Floor(v));
                    for (var dy = 0; dy < 2; dy++)
                        for (var dx = 0; dx < 2; dx++)
                            needed.Add(Math.Clamp(iv + dy, 0, level.Height - 1) / ts * across + Math.Clamp(iu + dx, 0, level.Width - 1) / ts);
                }

            if (needed.Count == 0)
                continue;
            var tiles = new Dictionary<int, byte[]>();
            var fetched = await Task.WhenAll(needed.Select(async index => (index, await TileOf(href, level, index, token))));
            foreach (var (index, pixels) in fetched)
                tiles[index] = pixels;

            // (Each wanted pixel inside it, from the photo's four pixels round it that have something: none that have, it's left.)
            var samples = level.Samples;
            for (var row = 0; row < side; row++)
                for (var column = 0; column < side; column++)
                {
                    var at = row * side + column;
                    if (filled[at])
                        continue;
                    var (u, v) = Source(column, row);
                    if (!Inside(u, v))
                        continue;
                    var (iu, iv) = ((int)Math.Floor(u), (int)Math.Floor(v));
                    var (fu, fv) = (u - iu, v - iv);
                    double r = 0, g = 0, b = 0, weight = 0;
                    for (var dy = 0; dy < 2; dy++)
                        for (var dx = 0; dx < 2; dx++)
                        {
                            var (px, py) = (Math.Clamp(iu + dx, 0, level.Width - 1), Math.Clamp(iv + dy, 0, level.Height - 1));
                            var pixels = tiles[py / ts * across + px / ts];
                            if (pixels.Length == 0)
                                continue;
                            var o = ((py % ts) * ts + px % ts) * samples;
                            if (pixels[o] == 0 && pixels[o + 1] == 0 && pixels[o + 2] == 0)
                                continue;
                            var w = (dx == 0 ? 1 - fu : fu) * (dy == 0 ? 1 - fv : fv) + 1e-6;
                            (r, g, b, weight) = (r + pixels[o] * w, g + pixels[o + 1] * w, b + pixels[o + 2] * w, weight + w);
                        }

                    if (weight <= 0)
                        continue;
                    photo[at * 4] = (byte)Math.Round(r / weight);
                    photo[at * 4 + 1] = (byte)Math.Round(g / weight);
                    photo[at * 4 + 2] = (byte)Math.Round(b / weight);
                    photo[at * 4 + 3] = 255;
                    filled[at] = true;
                    left--;
                }

            if (left == 0)
                break;
        }

        if (left == side * side)
            throw new InvalidDataException("no NAIP photo covers it");
        if (left > 0)
        {
            long r = 0, g = 0, b = 0;
            for (var i = 0; i < filled.Length; i++)
                if (filled[i])
                    (r, g, b) = (r + photo[i * 4], g + photo[i * 4 + 1], b + photo[i * 4 + 2]);
            var count = filled.Length - left;
            for (var i = 0; i < filled.Length; i++)
                if (!filled[i])
                    (photo[i * 4], photo[i * 4 + 1], photo[i * 4 + 2], photo[i * 4 + 3]) = ((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
        }

        return photo;
    }

    /// The photos over a tile (their GeoTIFFs' addresses), newest first.
    private async Task<List<string>> ItemsOver(Tile tile, CancellationToken token)
    {
        var corners = Tiles.CornersOf(tile);
        var ring = string.Join(",", corners.Append(corners[0]).Select(c => string.Create(CultureInfo.InvariantCulture, $"[{c.Lon},{c.Lat}]")));
        var query = $$"""{"collections":["naip"],"intersects":{"type":"Polygon","coordinates":[[{{ring}}]]},"sortby":[{"field":"datetime","direction":"desc"}],"limit":100}""";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var content = new StringContent(query, Encoding.UTF8, "application/json");
                using var response = await http.PostAsync(Search, content, token);
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await body(response, token));
                var hrefs = new List<string>();
                foreach (var feature in json.RootElement.GetProperty("features").EnumerateArray())
                    if (feature.TryGetProperty("assets", out var assets) && assets.TryGetProperty("image", out var image)
                        && image.TryGetProperty("href", out var href) && href.GetString() is { } h)
                        hrefs.Add(h);
                return hrefs;
            }
            catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), token);
            }
        }
    }

    /// The token that lets it read the photos (Planetary Computer's, anonymous), asked for afresh when it's old.
    private async Task<string> Token(CancellationToken token)
    {
        await _tokenGate.WaitAsync(token);
        try
        {
            if (_token is { } t && DateTime.UtcNow < t.Until)
                return t.Token;
            using var response = await http.GetAsync(TokenUrl, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await body(response, token));
            var value = json.RootElement.GetProperty("token").GetString() ?? throw new InvalidDataException("no token");
            _token = (value, DateTime.UtcNow + TokenFor);
            return value;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    /// Bytes of a photo's file, tried again after a wait where it fails, up to four times.
    private async Task<byte[]> Range(string href, long from, long count, CancellationToken token)
    {
        await _ranges.WaitAsync(token);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, href + "?" + await Token(token));
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, from + count - 1);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    if (response.StatusCode == HttpStatusCode.Forbidden)
                        _token = null;
                    response.EnsureSuccessStatusCode();
                    return await body(response, token);
                }
                catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 << attempt), token);
                }
            }
        }
        finally
        {
            _ranges.Release();
        }
    }

    /// A photo's header, read once (a failed read's forgotten, to be tried again).
    private async Task<Cog> CogOf(string href, CancellationToken token)
    {
        var task = _cogs.GetOrAdd(href, h => ReadCog(h, token));
        try
        {
            return await task;
        }
        catch
        {
            _cogs.TryRemove(new KeyValuePair<string, Task<Cog>>(href, task));
            throw;
        }
    }

    /// A photo's header: TIFF or BigTIFF, little-endian, its levels deflated 8-bit tiles of three samples or more.
    private async Task<Cog> ReadCog(string href, CancellationToken token)
    {
        var head = await Range(href, 0, 65536, token);
        if (head.Length < 16 || head[0] != 'I' || head[1] != 'I')
            throw new InvalidDataException("not a little-endian TIFF");
        var big = BitConverter.ToUInt16(head, 2) switch
        {
            42 => false,
            43 => true,
            _ => throw new InvalidDataException("not a TIFF"),
        };

        async Task<byte[]> Bytes(long at, long count) =>
            at + count <= head.Length ? head.AsSpan((int)at, (int)count).ToArray() : await Range(href, at, count, token);

        var (entrySize, countSize, pointerSize) = big ? (20, 8, 8) : (12, 2, 4);
        var ifd = big ? (long)BitConverter.ToUInt64(head, 8) : BitConverter.ToUInt32(head, 4);
        var levels = new List<Level>();
        var (epsg, west, north, scale) = (0, 0.0, 0.0, 0.0);
        while (ifd != 0 && levels.Count < 16)
        {
            var countBytes = await Bytes(ifd, countSize);
            var n = big ? (long)BitConverter.ToUInt64(countBytes) : BitConverter.ToUInt16(countBytes);
            var table = await Bytes(ifd + countSize, n * entrySize + pointerSize);
            var entries = new Dictionary<int, (int Type, long Count, int Field)>();
            for (var k = 0; k < n; k++)
            {
                var at = k * entrySize;
                var count = big ? (long)BitConverter.ToUInt64(table, at + 4) : BitConverter.ToUInt32(table, at + 4);
                entries[BitConverter.ToUInt16(table, at)] = (BitConverter.ToUInt16(table, at + 2), count, at + (big ? 12 : 8));
            }

            async Task<double[]> Values(int tag)
            {
                if (!entries.TryGetValue(tag, out var e))
                    return [];
                var width = e.Type switch { 1 => 1, 3 => 2, 4 => 4, 12 or 16 => 8, _ => throw new InvalidDataException($"tag {tag}: type {e.Type}") };
                var bytes = e.Count * width <= pointerSize
                    ? table.AsSpan(e.Field, (int)(e.Count * width)).ToArray()
                    : await Bytes(big ? (long)BitConverter.ToUInt64(table, e.Field) : BitConverter.ToUInt32(table, e.Field), e.Count * width);
                var values = new double[e.Count];
                for (var i = 0; i < values.Length; i++)
                    values[i] = e.Type switch
                    {
                        1 => bytes[i],
                        3 => BitConverter.ToUInt16(bytes, i * 2),
                        4 => BitConverter.ToUInt32(bytes, i * 4),
                        16 => BitConverter.ToUInt64(bytes, i * 8),
                        _ => BitConverter.ToDouble(bytes, i * 8),
                    };
                return values;
            }

            async Task<int> One(int tag, int otherwise) => await Values(tag) is { Length: > 0 } v ? (int)v[0] : otherwise;

            var first = levels.Count == 0 && scale == 0.0;
            var mask = (await One(254, 0) & 4) != 0;
            var bits = await Values(258);
            var samples = await One(277, 1);
            var good = !mask && await One(259, 1) is 8 or 32946 && await One(284, 1) == 1 && samples >= 3 && bits.All(b => b == 8)
                && await One(317, 1) is 1 or 2 && await One(322, 0) > 0;
            if (first)
            {
                if (!good)
                    throw new InvalidDataException("not deflated 8-bit tiles");
                var pixel = await Values(33550);
                var tie = await Values(33922);
                var keys = await Values(34735);
                if (pixel.Length < 2 || tie.Length < 6 || keys.Length < 4)
                    throw new InvalidDataException("no georeference");
                scale = pixel[0];
                (west, north) = (tie[3] - tie[0] * pixel[0], tie[4] + tie[1] * pixel[1]);
                for (var k = 4; k + 3 < keys.Length; k += 4)
                    if ((int)keys[k] == 3072 && (int)keys[k + 1] == 0)
                        epsg = (int)keys[k + 3];
            }

            if (good)
                levels.Add(new Level(await One(256, 0), await One(257, 0), await One(322, 0), samples, await One(317, 1),
                    [.. (await Values(324)).Select(v => (long)v)], [.. (await Values(325)).Select(v => (long)v)]));
            var next = n * entrySize;
            ifd = big ? (long)BitConverter.ToUInt64(table, (int)next) : BitConverter.ToUInt32(table, (int)next);
        }

        return new Cog(epsg, west, north, scale, levels);
    }

    /// One of a photo's tiles, inflated: TileSize by TileSize pixels of Samples bytes, rows north to south. Empty where it has none.
    private async Task<byte[]> TileOf(string href, Level level, int index, CancellationToken token)
    {
        if (index >= level.Counts.Length || level.Counts[index] == 0)
            return [];
        var bytes = await Range(href, level.Offsets[index], level.Counts[index], token);
        var row = level.TileSize * level.Samples;
        var pixels = new byte[row * level.TileSize];
        using (var inflate = new ZLibStream(new MemoryStream(bytes), CompressionMode.Decompress))
            inflate.ReadAtLeast(pixels, pixels.Length, throwOnEndOfStream: false);
        if (level.Predictor == 2)
            for (var y = 0; y < level.TileSize; y++)
                for (int i = y * row + level.Samples, end = (y + 1) * row; i < end; i++)
                    pixels[i] += pixels[i - level.Samples];
        return pixels;
    }

    /// The UTM zone of an EPSG code (NAD83 or WGS84 UTM north), or none.
    private static int? Zone(int epsg) => epsg switch
    {
        >= 26901 and <= 26923 => epsg - 26900,
        >= 32601 and <= 32660 => epsg - 32600,
        _ => null,
    };

    /// A place's easting and northing in a UTM zone (north), metres.
    private static (double E, double N) Utm(double lat, double lon, int zone)
    {
        const double a = 6378137.0, f = 1.0 / 298.257223563, k0 = 0.9996;
        const double e2 = f * (2 - f), e4 = e2 * e2, e6 = e4 * e2, ep2 = e2 / (1 - e2);
        var phi = lat * Math.PI / 180.0;
        var lambda0 = ((zone - 1) * 6 - 180 + 3) * Math.PI / 180.0;
        var (sin, cos, tan) = (Math.Sin(phi), Math.Cos(phi), Math.Tan(phi));
        var nu = a / Math.Sqrt(1 - e2 * sin * sin);
        var (t, c, aa) = (tan * tan, ep2 * cos * cos, cos * (lon * Math.PI / 180.0 - lambda0));
        var m = a * ((1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256) * phi - (3 * e2 / 8 + 3 * e4 / 32 + 45 * e6 / 1024) * Math.Sin(2 * phi)
            + (15 * e4 / 256 + 45 * e6 / 1024) * Math.Sin(4 * phi) - 35 * e6 / 3072 * Math.Sin(6 * phi));
        var (a2, a3) = (aa * aa, aa * aa * aa);
        var e = k0 * nu * (aa + (1 - t + c) * a3 / 6 + (5 - 18 * t + t * t + 72 * c - 58 * ep2) * a3 * a2 / 120) + 500000.0;
        var n = k0 * (m + nu * tan * (a2 / 2 + (5 - t + 9 * c + 4 * c * c) * a2 * a2 / 24
            + (61 - 58 * t + t * t + 600 * c - 330 * ep2) * a3 * a3 / 720));
        return (e, n);
    }
}
