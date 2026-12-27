using System.Collections.Concurrent;
using System.Diagnostics;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A model's texture with its maps (ModelMaps' set 0), as KeptTextures has it: nothing to bind until it's been read.
public sealed class KeptTexture
{
    internal TextureBinding? Binding;
    internal readonly List<Texture2D> Images = [];

    /// When it was last in use (Environment.TickCount64).
    internal long Used;

    /// Whether it's read and made.
    public bool Ready => Binding is not null;

    /// Bound as set 0; false (nothing bound, so nothing to draw with it yet) while it's still being read.
    public bool Bind(CommandBuffer cmd, VkPipelineLayout layout)
    {
        if (Binding is not { } binding)
            return false;
        binding.Bind(cmd, layout);
        return true;
    }
}

/// The textures of a kind of model, each once by its key, kept only while something drawn uses them: read off the main thread (Read
/// ahead of being wanted, or once it is), made on it, and let go LetGoAfter from when nothing in use has them, so a tile going and
/// coming back at the edge of reach doesn't read them again and again. TakeIn, once a frame, does both.
public sealed class KeptTextures<TKey>(string name, IEqualityComparer<TKey>? comparer = null) : IDisposable where TKey : notnull
{
    /// How long after its last use a texture's let go, how often that's looked at, and how long one read and never asked for is held (ms).
    public const long LetGoAfter = 20_000;
    private const long LookEvery = 1_000, ReadHeld = 60_000;

    /// How long a frame may spend making textures read late (ms; one's always made).
    private const double MakeBudget = 2.0;

    /// A texture's maps being read, by whichever thread asks first, and when they were asked for.
    private sealed record Reading(Lazy<ModelMaps.Maps> Maps, long At);

    private readonly ConcurrentDictionary<TKey, Reading> _reading = new(comparer ?? EqualityComparer<TKey>.Default);
    private readonly ConcurrentDictionary<TKey, KeptTexture> _kept = new(comparer ?? EqualityComparer<TKey>.Default);

    /// Those asked for before they were read, being read on the thread pool.
    private readonly List<(TKey Key, KeptTexture Texture, Reading Reading)> _waiting = [];

    /// The flat normal and the empty surface of those with no maps of their own.
    private Texture2D? _flat, _nothing;
    private long _looked;

    /// How many are held now.
    public int Count => _kept.Count;

    /// Reads a texture's maps here and now, unless they're held or read already (off the main thread), for Of to make at once.
    public void Read(TKey key, Func<ModelMaps.Maps> read)
    {
        if (_kept.TryGetValue(key, out var kept))
            Volatile.Write(ref kept.Used, Environment.TickCount64);
        else
            _ = ReadingOf(key, read).Maps.Value;
    }

    /// A texture by its key (main thread): the one held, or one made of its maps if they've been read (Read); else they're read on the
    /// thread pool, and it has nothing to bind till a TakeIn after.
    public KeptTexture Of(TKey key, Func<ModelMaps.Maps> read)
    {
        var now = Environment.TickCount64;
        if (_kept.TryGetValue(key, out var kept))
        {
            Volatile.Write(ref kept.Used, now);
            return kept;
        }

        _kept[key] = kept = new KeptTexture { Used = now };
        var reading = ReadingOf(key, read);
        if (reading.Maps.IsValueCreated)
            Make(key, kept, reading);
        else
        {
            _waiting.Add((key, kept, reading));
            var worker = Workers.Pool(name);
            Task.Run(() =>
            {
                using var working = worker.Begin();
                _ = reading.Maps.Value;
            });
        }

        return kept;
    }

    /// Once a frame, before it's drawn (main thread): those read since made; and, now and then, those nothing in use has had for
    /// LetGoAfter let go (inUse: every one that what's drawn has).
    public void TakeIn(Func<IEnumerable<KeptTexture>> inUse)
    {
        var spent = Stopwatch.StartNew();
        for (var k = 0; k < _waiting.Count;)
        {
            var (key, texture, reading) = _waiting[k];
            if (!reading.Maps.IsValueCreated)
            {
                k++;
                continue;
            }

            _waiting.RemoveAt(k);
            Make(key, texture, reading);
            if (spent.Elapsed.TotalMilliseconds > MakeBudget)
                break;
        }

        var now = Environment.TickCount64;
        if (now - _looked < LookEvery)
            return;
        _looked = now;
        LetGo(inUse(), now);
    }

    /// Those in use marked so as of now, and those last in use longer ago than LetGoAfter let go; with them, maps read that were never
    /// asked for (their tile gone before it was built).
    public void LetGo(IEnumerable<KeptTexture> inUse, long now)
    {
        foreach (var texture in inUse)
            Volatile.Write(ref texture.Used, now);
        // (One still being read is left till it's made.)
        foreach (var (key, texture) in _kept)
            if (texture.Ready && now - Volatile.Read(ref texture.Used) > LetGoAfter && _kept.TryRemove(key, out _))
                Free(texture);
        foreach (var (key, reading) in _reading)
            if (reading.Maps.IsValueCreated && now - reading.At > ReadHeld && !_waiting.Exists(w => ReferenceEquals(w.Reading, reading)))
                _reading.TryRemove(key, out _);
    }

    private Reading ReadingOf(TKey key, Func<ModelMaps.Maps> read) => _reading.GetOrAdd(key, _ => new Reading(new Lazy<ModelMaps.Maps>(() =>
    {
        try
        {
            return read();
        }
        catch (Exception e)
        {
            Log.Warn($"{name}: {key}: {e.Message}");
            return ModelMaps.White;
        }
    }), Environment.TickCount64));

    private void Make(TKey key, KeptTexture texture, Reading reading)
    {
        _reading.TryRemove(new KeyValuePair<TKey, Reading>(key, reading));
        var maps = reading.Maps.Value;
        Texture2D Made(ModelTextures.Map map, bool colour)
        {
            var made = ModelTextures.Make(map, "models." + maps.Name, colour, later: true);
            texture.Images.Add(made);
            return made;
        }

        var albedo = Made(maps.Colour, true);
        var normal = maps.Normal is { } n ? Made(n, false) : _flat ??= ModelTextures.Make(ModelTextures.Solid(0.5f, 0.5f, 1f), "models.flat", false, later: true);
        // (A surface map read has alpha 1; this one's 0, which model.frag reads as none.)
        var surface = maps.Surface is { } s ? Made(s, false) : _nothing ??= ModelTextures.Make(ModelTextures.Solid(1f, 1f, 1f, 0f), "models.none", false, later: true);
        texture.Binding = new TextureBinding(albedo, normal, surface);
    }

    private static void Free(KeptTexture texture)
    {
        texture.Binding?.Dispose();
        texture.Binding = null;
        foreach (var image in texture.Images)
            image.Dispose();
        texture.Images.Clear();
    }

    /// Every one let go, in use or not.
    public void Clear()
    {
        foreach (var texture in _kept.Values)
            Free(texture);
        _kept.Clear();
        _waiting.Clear();
        _reading.Clear();
        _flat?.Dispose();
        _nothing?.Dispose();
        (_flat, _nothing) = (null, null);
    }

    public void Dispose() => Clear();
}
