using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Brutal.ImGuiApi;
using Brutal.StbApi;
using Highball.App;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// A map's 256-pixel raster tiles (zoom, x, y) from a tile server (OpenStreetMap's own map, OpenRailwayMap's styles), cached on disk in
/// %LocalAppData%/Highball/MapCache/{name} and kept as textures while they're on screen. Downloads go two at a time to each server with
/// the app's name as the User-Agent (both servers' tile policies ask both), and only for tiles on screen now, the nearest the middle of the
/// view first: tiles scrolled or zoomed past are never fetched.
public sealed class MapTiles(string name, string urlFormat) : IDisposable
{
    public const int TileSize = 256;
    public const int MaxZoom = 19;

    /// OpenStreetMap's map, and OpenRailwayMap's styles (see-through, the railways alone) to lay over it.
    public static MapTiles OpenStreetMap() => new("osm", "https://tile.openstreetmap.org/{0}/{1}/{2}.png");
    public static MapTiles OpenRailwayMap(string style) => new($"orm-{style}", "https://tiles.openrailwaymap.org/" + style + "/{0}/{1}/{2}.png");

    private const int MaxTextures = 320;
    private const int UploadsPerFrame = 6;
    private const int Downloads = 2;

    /// Frames a tile that isn't loading is remembered after it was last wanted (so one just off screen isn't asked for again).
    private const int Forget = 600;

    private readonly string _cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "MapCache", name);
    private static readonly HttpClient Http = CreateClient();

    private enum State { Reading, Waiting, Downloading, Done, Failed }

    private sealed class Entry
    {
        public Texture2D? Texture;
        /// The frame it can first be drawn in: its upload's recorded at the top of the frame after it's made (Texture2D's later).
        public long ReadyFrame;
        public ImTextureRef Ref;
        public int LastUsed;
        public double Priority;
        public State State;
    }

    private readonly Dictionary<(int Z, int X, int Y), Entry> _entries = [];
    private readonly ConcurrentQueue<((int Z, int X, int Y) Key, byte[]? Pixels, int Width, int Height, bool Missing)> _loaded = new();
    private int _frame;
    private int _downloading;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Highball-Editor", typeof(MapTiles).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return client;
    }

    /// Once a frame, before drawing: what finished loading uploaded, and the textures longest off screen let go.
    public void BeginFrame()
    {
        _frame++;
        for (var n = 0; n < UploadsPerFrame && _loaded.TryDequeue(out var done); n++)
        {
            if (!_entries.TryGetValue(done.Key, out var entry))
                continue;
            if (done.Missing)
            {
                // (Not on disk: it waits its turn to be downloaded, if it's still wanted.)
                entry.State = State.Waiting;
                continue;
            }

            if (done.Pixels is null)
            {
                entry.State = State.Failed;
                continue;
            }

            // (A tile that came twice lets go of the first before taking the second, so none is left registered.)
            Release(entry);
            entry.Texture = Texture2D.FromPixels(done.Width, done.Height, done.Pixels, false, false, name: "map", later: true);
            entry.ReadyFrame = _frame + 1;
            entry.Ref = Game.Instance.AddTexture(entry.Texture);
            entry.State = State.Done;
        }

        // (Tidied a few times a second, not every frame: what's waiting or failed and long unseen forgotten, the textures held kept
        // to the most.)
        if (_frame % 15 != 0)
            return;
        foreach (var (key, entry) in _entries.Where(e => e.Value.State is State.Waiting or State.Failed && _frame - e.Value.LastUsed > Forget).ToList())
            _entries.Remove(key);
        var textured = _entries.Where(e => e.Value.Texture is not null).ToList();
        if (textured.Count <= MaxTextures)
            return;
        foreach (var (key, entry) in textured.OrderBy(e => e.Value.LastUsed).Take(textured.Count - MaxTextures))
        {
            Release(entry);
            _entries.Remove(key);
        }
    }

    /// Once a frame, after drawing: downloads started for what's waiting and on screen, nearest the middle of the view first.
    public void EndFrame()
    {
        var free = Downloads - Volatile.Read(ref _downloading);
        if (free <= 0)
            return;
        foreach (var (key, entry) in _entries.Where(e => e.Value.State == State.Waiting && e.Value.LastUsed == _frame).OrderBy(e => e.Value.Priority)
                     .Take(free).ToList())
        {
            entry.State = State.Downloading;
            Interlocked.Increment(ref _downloading);
            _ = Task.Run(() => Download(key));
        }
    }

    /// A tile's texture, if it's in; read from the disk if it isn't, or downloaded in its turn (priority: lower sooner).
    public ImTextureRef? Get(int z, int x, int y, double priority)
    {
        var key = (z, x, y);
        if (!_entries.TryGetValue(key, out var entry))
        {
            _entries[key] = entry = new Entry { State = State.Reading };
            _ = Task.Run(() => Read(key));
        }

        entry.LastUsed = _frame;
        entry.Priority = priority;
        return entry.Texture is not null && _frame >= entry.ReadyFrame ? entry.Ref : null;
    }

    /// A tile's texture if it's in already, without asking for it.
    public ImTextureRef? Peek(int z, int x, int y)
    {
        if (!_entries.TryGetValue((z, x, y), out var entry) || entry.Texture is null || _frame < entry.ReadyFrame)
            return null;
        entry.LastUsed = _frame;
        return entry.Ref;
    }

    private string PathOf((int Z, int X, int Y) key) => Path.Combine(_cache, key.Z.ToString(), key.X.ToString(), $"{key.Y}.png");

    private async Task Read((int Z, int X, int Y) key)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            _loaded.Enqueue((key, null, 0, 0, true));
            return;
        }

        try
        {
            Decoded(key, await File.ReadAllBytesAsync(path));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Log.Warn($"Map tile {name} {key.Z}/{key.X}/{key.Y}: {e.Message}");
            _loaded.Enqueue((key, null, 0, 0, false));
        }
    }

    private async Task Download((int Z, int X, int Y) key)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(string.Format(urlFormat, key.Z, key.X, key.Y));
            var path = PathOf(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
            Decoded(key, bytes);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            Log.Warn($"Map tile {name} {key.Z}/{key.X}/{key.Y}: {e.Message}");
            _loaded.Enqueue((key, null, 0, 0, false));
        }
        finally
        {
            Interlocked.Decrement(ref _downloading);
        }
    }

    private void Decoded((int Z, int X, int Y) key, byte[] bytes)
    {
        using var image = Stb.LoadFromMemory(bytes, 4);
        _loaded.Enqueue((key, image.AsSpan().ToArray(), image.Width, image.Height, false));
    }

    private static void Release(Entry entry)
    {
        if (entry.Texture is not { } texture)
            return;
        Game.Instance.RemoveTexture(entry.Ref);
        Gpu.Defer(texture.Dispose);
        entry.Texture = null;
    }

    public void Dispose()
    {
        foreach (var entry in _entries.Values)
            Release(entry);
        _entries.Clear();
    }
}
