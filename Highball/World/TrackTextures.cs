using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The track's PBR materials, at the size the settings ask for, as TrackMaterials (Content/Presets/Track.json) says: three maps each,
/// colour, normal, and ambient occlusion, roughness, metalness and height packed into one, in that order. Decoded on a worker thread
/// (the JPEGs take far longer than the upload); until they're up, everything's drawn with a neutral grey. A texture used by several
/// parts is loaded once. Loaded again when another paved surface comes into use (SurfaceTextures.Version).
///
/// Bound as set 1 of the line pipeline (Lines: line.frag's order) and of the part pipeline (Ties, Plates: a tie's or plate's own
/// model texture, then its material's three maps).
public sealed class TrackTextures : IDisposable
{
    /// The rock, the rail's top and its sides and the bridge steel, three maps each; the paints' textures (MapSlots, three maps each);
    /// the paints' palette; the paved surfaces' textures (SurfaceTextures.Slots, three maps each) and their lookup.
    public const int MapSlots = 7;
    public const int LineCount = 4 * 3 + MapSlots * 3 + 1 + SurfaceTextures.Slots * 3 + 1;
    public const int PartCount = 4;

    public static VkDescriptorSetLayout LineLayout => TextureBinding.SetLayoutFor(LineCount);
    public static VkDescriptorSetLayout PartLayout => TextureBinding.SetLayoutFor(PartCount);

    /// The line shader's first four texture sets, in its order.
    private static readonly TrackMaterials.Slot[] LineSlots =
        [TrackMaterials.Slot.Ballast, TrackMaterials.Slot.RailTop, TrackMaterials.Slot.RailSide, TrackMaterials.Slot.BridgeSteel];

    private readonly Texture2D _neutral = Texture2D.Solid(new byte4(128, 128, 128, 255));
    private readonly Texture2D _tieModel;
    private readonly Texture2D _plateModel;
    private readonly List<Texture2D> _owned = [];
    private Task<Dictionary<(string Id, string Size), TrackMaterials.Maps?>>? _decoding;
    private int _decodingVersion = -1;
    private int _version = -1;

    public TextureBinding Lines { get; private set; }
    public TextureBinding Ties { get; private set; }
    public TextureBinding Plates { get; private set; }

    /// tie, plate: the models' own colour maps (as made in Blender).
    public TrackTextures(Texture2D tie, Texture2D plate)
    {
        (_tieModel, _plateModel) = (tie, plate);
        Lines = new TextureBinding([.. Enumerable.Repeat(_neutral, LineCount)]);
        Ties = new TextureBinding(_tieModel, _neutral, _neutral, _neutral);
        Plates = new TextureBinding(_plateModel, _neutral, _neutral, _neutral);
    }

    /// The size textures are loaded at: Low 1K, Ultra 4K, 2K between (TrackTextureQuality); the ballast never under 2K, its stones
    /// a few centimetres across. A texture that doesn't come in a size is loaded at the nearest it does (TrackMaterials.Decode).
    private static string SizeOf(TrackMaterials.Slot? slot)
    {
        var quality = Math.Clamp(Settings.Current.TrackTextureQuality, 0, 3);
        var size = quality switch { <= 0 => "1K", >= 3 => "4K", _ => "2K" };
        return slot == TrackMaterials.Slot.Ballast && size == "1K" ? "2K" : size;
    }

    /// The paints' distinct textures, in the order they're first used (MapSlots at most), and which each paint takes.
    private static List<string> MapsOf(TrackMaterials materials, out int[] slotOf)
    {
        var textures = new List<string>();
        slotOf = new int[TrackMaterials.Paints.Length];
        for (var i = 0; i < slotOf.Length; i++)
        {
            var texture = materials.PaintOf(i).Texture;
            var at = textures.IndexOf(texture);
            if (at < 0)
            {
                at = textures.Count;
                textures.Add(texture);
            }

            slotOf[i] = at;
        }

        return textures;
    }

    /// Every (texture, size) the materials and the surfaces in use need.
    private static List<(string Id, string Size)> Needed()
    {
        var materials = TrackMaterials.Current;
        var needed = new List<(string, string)>();
        foreach (var (slot, _) in TrackMaterials.Slots)
            needed.Add((materials.TextureOf(slot), SizeOf(slot)));
        foreach (var texture in MapsOf(materials, out _))
            needed.Add((texture, SizeOf(null)));
        foreach (var id in SurfaceTextures.Bound(out _))
            if (id.Length > 0)
                needed.Add((id, SizeOf(null)));
        return [.. needed.Distinct()];
    }

    /// Starts decoding what's wanted, and binds it once it's done. Called every frame.
    public void Update()
    {
        if (_decoding is { IsCompleted: true } done)
        {
            _decoding = null;
            Apply(done.Result);
            _version = _decodingVersion;
        }

        if (_decoding is null && SurfaceTextures.Version != _version)
        {
            _decodingVersion = SurfaceTextures.Version;
            var needed = Needed();
            _decoding = Task.Run(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var results = new TrackMaterials.Maps?[needed.Count];
                Parallel.For(0, needed.Count, i => results[i] = TrackMaterials.Decode(needed[i].Id, needed[i].Size));
                Log.Info($"Track textures: {needed.Count} decoded in {clock.ElapsedMilliseconds} ms");
                return Enumerable.Range(0, needed.Count).ToDictionary(i => needed[i], i => results[i]);
            });
        }
    }

    private void Apply(Dictionary<(string Id, string Size), TrackMaterials.Maps?> decoded)
    {
        var loaded = new Dictionary<(string, string), Texture2D[]>();
        foreach (var (key, maps) in decoded)
        {
            if (maps is not { } d)
                continue;
            var name = Path.GetFileName(key.Id.TrimEnd('/'));
            loaded[key] =
            [
                Texture2D.FromPixels(d.Width, d.Height, d.Color, repeat: true, mipmaps: true, srgb: true, name: name + ".color"),
                Texture2D.FromPixels(d.Width, d.Height, d.Normal, repeat: true, mipmaps: true, name: name + ".normal"),
                Texture2D.FromPixels(d.Width, d.Height, d.Packed, repeat: true, mipmaps: true, name: name + ".packed"),
            ];
        }

        var materials = TrackMaterials.Current;
        Texture2D[] Maps(string id, string size) => loaded.TryGetValue((id, size), out var maps) ? maps : [_neutral, _neutral, _neutral];
        Texture2D[] Of(TrackMaterials.Slot slot) => Maps(materials.TextureOf(slot), SizeOf(slot));

        var paints = MapsOf(materials, out var slotOf);
        var palette = Palette(materials, slotOf);
        var lines = new List<Texture2D>();
        foreach (var slot in LineSlots)
            lines.AddRange(Of(slot));
        for (var i = 0; i < MapSlots; i++)
            lines.AddRange(i < paints.Count ? Maps(paints[i], SizeOf(null)) : [_neutral, _neutral, _neutral]);
        lines.Add(palette);
        // The paved surfaces' textures in use, then which slot each texture's in.
        var bound = SurfaceTextures.Bound(out var lookup);
        foreach (var id in bound)
            lines.AddRange(id.Length > 0 ? Maps(id, SizeOf(null)) : [_neutral, _neutral, _neutral]);
        var lookupPixels = new byte[SurfaceTextures.Max * 4];
        for (var i = 0; i < lookup.Length; i++)
            (lookupPixels[i * 4], lookupPixels[i * 4 + 1], lookupPixels[i * 4 + 2], lookupPixels[i * 4 + 3]) =
                (lookup[i].Slot, lookup[i].Kind, lookup[i].Across, lookup[i].Along);
        var surfaceLookup = Texture2D.FromPixels(SurfaceTextures.Max, 1, lookupPixels, repeat: false, mipmaps: false, linear: false, name: "surfaces");
        lines.Add(surfaceLookup);

        Release();
        Lines = new TextureBinding([.. lines]);
        Ties = new TextureBinding([_tieModel, .. Of(TrackMaterials.Slot.Ties)]);
        Plates = new TextureBinding([_plateModel, .. Of(TrackMaterials.Slot.Plates)]);
        _owned.AddRange(loaded.Values.SelectMany(t => t));
        _owned.Add(palette);
        _owned.Add(surfaceLookup);
    }

    /// Each paint as two texels: its colour (square-rooted, for precision in the dark ones) and how strongly its texture shows
    /// through; then whether it's metal, its roughness, and which of the paints' textures it takes.
    private static Texture2D Palette(TrackMaterials materials, int[] slotOf)
    {
        var count = TrackMaterials.Paints.Length;
        var pixels = new byte[count * 2 * 4];
        static byte Unit(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        for (var i = 0; i < count; i++)
        {
            var paint = materials.PaintOf(i);
            var top = i * 4;
            pixels[top] = Unit(MathF.Sqrt(Math.Max(paint.Color[0], 0f)));
            pixels[top + 1] = Unit(MathF.Sqrt(Math.Max(paint.Color[1], 0f)));
            pixels[top + 2] = Unit(MathF.Sqrt(Math.Max(paint.Color[2], 0f)));
            pixels[top + 3] = Unit(paint.Strength);
            var bottom = (count + i) * 4;
            pixels[bottom] = paint.Metal ? (byte)255 : (byte)0;
            pixels[bottom + 1] = Unit(paint.Roughness);
            pixels[bottom + 2] = (byte)slotOf[i];
            pixels[bottom + 3] = 255;
        }

        return Texture2D.FromPixels(count, 2, pixels, repeat: false, mipmaps: false, linear: false, name: "paints");
    }

    private void Release()
    {
        Lines.Dispose();
        Ties.Dispose();
        Plates.Dispose();
        foreach (var texture in _owned)
            texture.Dispose();
        _owned.Clear();
    }

    public void Dispose()
    {
        Release();
        _neutral.Dispose();
    }
}
