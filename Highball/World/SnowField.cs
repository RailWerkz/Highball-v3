using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Deep snow as a surface of its own (Plans/Snow-Redesign-Plan.md), as shipped games draw it: a field round the camera of where the snow's
/// top is and how deep it lies (Side x Side texels, Texel metres each), worked out on the GPU (snow_field.comp) from the ground and what's
/// built over it seen from straight above (SunShadows.RenderSnowMaps), the weather's depth and wind (gentle dunes, drifts behind what
/// stands into the wind) and the track trains have plowed (their cuts, banks and thrown snow); and a mesh drawn over the ground at that
/// top (snow_surface: four nested levels of one grid, 0.25 m to 2 m between vertices, out to Reach). The track, ties, the bottoms of
/// wheels and grass under it are simply buried by it, as anything under another surface is; nothing else is moved. The field's centred
/// on a point near the camera and worked out again when the camera strays Recentre from it, when the ground or what's built there
/// changes, when the weather does, or when trains have plowed more (at most every RedoEvery seconds for those last): the same cost
/// whatever the map's size, nothing kept but what's round the camera.
public sealed unsafe class SnowField : IDisposable
{
    public const int Side = 2048;
    public const float Texel = 0.25f;
    public const float Radius = Side * Texel * 0.5f;

    /// How far out its surface is drawn (metres, fading out over the last 40: snow_mesh.glsl; the ground raised by the snow past it,
    /// terrain.vert), so it stays inside the field however far the camera's strayed from its centre.
    public const float Reach = Radius - (float)Recentre - 4f;

    /// How far the camera goes from the field's centre before it's centred again (metres: a whole number of texels).
    private const double Recentre = 32.0;

    /// How often the field's worked out again for what changes as trains run, or as the ground's patches are built round the camera
    /// (seconds).
    private const double RedoEvery = 1.0;

    /// How the wind the snow's shaped by follows the weather's (seconds: its time constant), so its dunes and drifts shift as the wind
    /// does over time, not with each gust or at each change; and how far that's moved (m/s, either way) before it's worked out again.
    private const double DriftEase = 90.0;
    private const float DriftStep = 0.05f;

    /// The wind the snow's shaped by (m/s, east and south), and when it was last eased.
    private (float X, float Z)? _drift;
    private double _driftWhen;

    /// The surface's grid: its quads a side, and its levels.
    private const int Quads = 256, Levels = 4;

    /// How many of its levels go into the near shadow cascades (out to 128 m: they reach 90).
    private const int CasterLevels = 3;

    /// The square snow_surface.frag places its crystals within (a whole number of its cells, 0.035 m).
    private const double CrystalPeriod = 0.035 * 1024;

    /// The grid the plowed pieces of track are sorted into (cells a side, over the field), how far round a cell a piece is listed for it
    /// (metres: the plows' banks and thrown snow reach about this far), how long a piece is, and the most pieces and listings.
    private const int GridSide = 64;
    private const float GridCell = Side * Texel / GridSide;
    private const float CarveReach = 13f;
    private const double PieceLength = 2.0;

    /// How near a segment's end a cleared span may stop and still be taken to run on into the next (metres), and how far from an end a
    /// piece is said to be where its span has none.
    private const double OpenEnd = 0.5;
    private const float NoEnd = 1e4f;
    private const int MostPieces = 16384, MostListed = 524288;

    [StructLayout(LayoutKind.Sequential)]
    private struct FieldPush
    {
        public float4 Area, Heights, Camera, Wind, Carve;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SurfacePush
    {
        public float4x4 ViewProjection;
        public float4 Corners01, Corners23, Camera, Sun;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CasterPush
    {
        public float4x4 Light;
        public float4 Corners01, Corners23, Area, Level;
    }

    /// The field (r: the snow's top over its level; g: how deep it lies; b: how much was thrown by plows; a: how much is packed in a cut).
    public StorageImage Field { get; } = new(Side, Side, 1, VkFormat.R32G32B32A32SFloat, false, false, "snow.field");

    private readonly ShadowMap _maps = new(Side, 2);
    private readonly VkSampler _depthSampler;
    private readonly BufferEx _cells, _pieces;
    private readonly VkDescriptorSetLayout _setLayout;
    private readonly VkPipelineLayout _fieldLayout, _casterLayout;
    private readonly VkPipeline _fieldPipeline, _caster;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly Mesh _grid;
    private VkPipeline _surface;

    /// Where the field's centred (world metres; Y the level its maps and tops are measured from), and what it was last worked out for.
    private (double X, double Y, double Z)? _centre;
    private int _groundSignature, _modelsVersion;
    private float4 _weather;
    private double _doneWhen = double.NegativeInfinity;
    private bool _redo, _mapsStale, _sweptPending;
    private (int Roads, int Crossings) _roadsVersion = (-1, -1);
    private int _pieceCount;

    /// Whether there's a field worked out to draw (snow lying, and the field made at least once since).
    public bool Ready { get; private set; }

    public SnowField()
    {
        var sampler = Presets.Sampler.SamplerLinearClamped;
        sampler.MinFilter = VkFilter.Nearest;
        sampler.MagFilter = VkFilter.Nearest;
        sampler.MaxLod = 0f;
        _depthSampler = Gpu.Device.CreateSampler(in sampler, Gpu.Device.VkAllocator);

        var usage = VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit;
        _cells = Buffers.Create((GridSide * GridSide + 1 + MostListed) * 4L, usage, MemoryPreference.PreferGpu, "snow.carve.cells");
        _pieces = Buffers.Create(MostPieces * 32L, usage, MemoryPreference.PreferGpu, "snow.carve.pieces");

        const VkShaderStageFlags compute = VkShaderStageFlags.ComputeBit;
        var bindings = stackalloc VkDescriptorSetLayoutBinding[4];
        bindings[0] = new VkDescriptorSetLayoutBinding { Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = compute };
        bindings[1] = new VkDescriptorSetLayoutBinding { Binding = 1, DescriptorType = VkDescriptorType.StorageImage, DescriptorCount = 1, StageFlags = compute };
        bindings[2] = new VkDescriptorSetLayoutBinding { Binding = 2, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = compute };
        bindings[3] = new VkDescriptorSetLayoutBinding { Binding = 3, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = compute };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 4, Bindings = bindings };
        _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);

        // (The land cover at set 3, as cover.glsl has it, for where water is; sets 1 and 2 unused.)
        var cover = TerrainCover.SetLayout;
        var range = new VkPushConstantRange { StageFlags = compute, Offset = (ByteSize32)0, Size = (ByteSize32)sizeof(FieldPush) };
        _fieldLayout = Gpu.Device.CreatePipelineLayout([_setLayout, cover, cover, cover], [range], Gpu.Device.VkAllocator);
        using (var shader = Shader.Load("snow_field.comp"))
            _fieldPipeline = Pipelines.CreateCompute(shader, _fieldLayout);

        var sizes = stackalloc VkDescriptorPoolSize[3];
        sizes[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 };
        sizes[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 };
        sizes[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 2 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 3, PoolSizes = sizes };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _setLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var maps = new VkDescriptorImageInfo { Sampler = _depthSampler, ImageView = _maps.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var field = new VkDescriptorImageInfo { ImageView = Field.View, ImageLayout = VkImageLayout.General };
        var cells = new VkDescriptorBufferInfo { Buffer = _cells.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((GridSide * GridSide + 1 + MostListed) * 4L) };
        var pieces = new VkDescriptorBufferInfo { Buffer = _pieces.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(MostPieces * 32L) };
        Gpu.Device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &maps },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageImage, ImageInfo = &field },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &cells },
            new VkWriteDescriptorSet { DstSet = _set, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &pieces },
        ], []);

        // (The maps' depth left readable from the start, so the set's never bound over an image in no layout.)
        var mapsImage = _maps;
        Gpu.Submit(cmd =>
        {
            mapsImage.BeginFrame(cmd);
            mapsImage.BeginLayer(cmd, 0);
            mapsImage.EndLayer(cmd);
            mapsImage.BeginLayer(cmd, 1);
            mapsImage.EndLayer(cmd);
            mapsImage.EndFrame(cmd);
        });

        // The grid: (Quads + 1)^2 vertices (their column and row), Quads^2 quads.
        var vertices = new float2[(Quads + 1) * (Quads + 1)];
        for (var j = 0; j <= Quads; j++)
        for (var i = 0; i <= Quads; i++)
            vertices[j * (Quads + 1) + i] = new float2(i, j);
        var indices = new uint[Quads * Quads * 6];
        var k = 0;
        for (var j = 0; j < Quads; j++)
        for (var i = 0; i < Quads; i++)
        {
            var a = (uint)(j * (Quads + 1) + i);
            var (b, c, d) = (a + 1, a + (uint)(Quads + 1), a + (uint)(Quads + 2));
            (indices[k], indices[k + 1], indices[k + 2], indices[k + 3], indices[k + 4], indices[k + 5]) = (a, c, b, b, c, d);
            k += 6;
        }

        _grid = Mesh.Create<float2>(vertices, [new VertexAttribute(0, 2, 0)], indices, name: "snow.grid");

        // (Casters read the field through the shadows' set, at 2.)
        var shadows = SunShadows.SetLayout;
        _casterLayout = Pipelines.Layout(sizeof(CasterPush), shadows, shadows, shadows);
        using var casterVert = Shader.Load("shadow_snow.vert");
        _caster = Pipelines.Create(new PipelineDesc
        {
            Vertex = casterVert, Layout = _casterLayout, Attributes = [new VertexAttribute(0, 2, 0)], Stride = sizeof(float2), Cull = VkCullModeFlags.None,
            DepthOnly = true, DepthBiasConstant = -60f, DepthBiasSlope = -1.75f,
        });
    }

    /// Its surface's pipeline, made with the world's others (for the target's samples per pixel), with the models' layout (the sky at set 1,
    /// the shadows at 2, the lamps at 3).
    public void CreatePipeline(VkPipelineLayout layout)
    {
        using var vert = Shader.Load("snow_surface.vert");
        using var frag = Shader.Load("snow_surface.frag");
        _surface = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Fragment = frag, Layout = layout, Attributes = [new VertexAttribute(0, 2, 0)], Stride = sizeof(float2), Cull = VkCullModeFlags.None,
        });
    }

    public void DestroyPipeline()
    {
        Pipelines.Destroy(_surface, default);
        _surface = default;
    }

    /// Works the field out again if it's due, and says where it lies (SunShadows.SnowArea, SnowLevel). After the swept map's copied up
    /// (whether it changed: swept), before SunShadows.Render; outside any render pass.
    public void Update(CommandBuffer cmd, Camera camera, Terrain terrain, SunShadows shadows, TerrainCover cover, SweptMap swept, bool sweptChanged,
        double now, RoadNetwork? roads = null, CrossingMeshes? crossings = null)
    {
        // (The wind it's shaped by eased towards the weather's.)
        var (dx, dz) = _drift ?? (shadows.Wind.X, shadows.Wind.Z);
        var ease = (float)(1.0 - Math.Exp(-Math.Clamp(now - _driftWhen, 0.0, 10.0) / DriftEase));
        _drift = (dx + (shadows.Wind.X - dx) * ease, dz + (shadows.Wind.Z - dz) * ease);
        _driftWhen = now;
        var weather = new float4(shadows.Weather.X, 0f, _drift.Value.X, _drift.Value.Z);
        if (weather.X <= 0.001f || cover.Set.IsNull())
        {
            (Ready, _centre) = (false, null);
            (shadows.SnowArea, shadows.SnowLevel) = (default, default);
            return;
        }

        // (Centred on whole texels, its level the ground's under the camera when it was.)
        if (_centre is not var (cx, cy, cz) || Math.Abs(camera.X - cx) > Recentre || Math.Abs(camera.Z - cz) > Recentre)
        {
            var (x, z) = (Math.Round(camera.X / Recentre) * Recentre, Math.Round(camera.Z / Recentre) * Recentre);
            _centre = (cx, cy, cz) = (x, terrain.Source.HeightAt(x, z), z);
            (_redo, _mapsStale) = (true, true);
        }

        var centre = new float3((float)(cx - camera.X), (float)(cy - camera.Y), (float)(cz - camera.Z));
        bool Within(float3 relative, float size) =>
            MathF.Abs(relative.X - centre.X) <= Radius + size && MathF.Abs(relative.Z - centre.Z) <= Radius + size;
        var ground = terrain.CasterSignature(camera.X, camera.Y, camera.Z, Within);
        var models = HashCode.Combine(shadows.ModelsVersion?.Invoke() ?? 0, shadows.TrackVersion?.Invoke() ?? 0);
        var due = now - _doneWhen >= RedoEvery;
        var changedWeather = MathF.Abs(weather.X - _weather.X) > Math.Max(0.01f, _weather.X * 0.02f)
            || due && MathF.Abs(weather.Z - _weather.Z) + MathF.Abs(weather.W - _weather.W) > DriftStep;
        if (due && (ground != _groundSignature || models != _modelsVersion))
            (_redo, _mapsStale) = (true, true);
        _sweptPending |= sweptChanged;
        // (Roads laid, moved or taken up: plowed again.)
        var roadsVersion = (roads?.Version ?? -1, crossings?.Version ?? -1);
        _sweptPending |= roadsVersion != _roadsVersion;
        _roadsVersion = roadsVersion;
        if (changedWeather || due && _sweptPending)
            _redo = true;

        if (_redo)
        {
            if (_mapsStale)
            {
                shadows.RenderSnowMaps(cmd, camera, terrain, _maps, centre, Radius);
                (_groundSignature, _modelsVersion, _mapsStale) = (ground, models, false);
            }

            Carve(cmd, swept, roads, crossings, terrain.Source, cx - Radius, cz - Radius);
            _sweptPending = false;
            Work(cmd, camera, cover, centre, weather);
            (_weather, _doneWhen, _redo, Ready) = (weather, now, false, true);
        }

        shadows.SnowArea = new float4((float)(cx - Radius - camera.X), Texel, (float)(cz - Radius - camera.Z), Side);
        shadows.SnowLevel = new float4((float)(cy - camera.Y), Reach, 0f, 0f);
    }

    /// The field worked out (snow_field.comp), from its maps as last drawn.
    private void Work(CommandBuffer cmd, Camera camera, TerrainCover cover, float3 centre, float4 weather)
    {
        // (The maps drawn, and what read the field last frame done with it, before it's written over.)
        var before = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit,
        };
        cmd.PipelineBarrier(VkPipelineStageFlags.LateFragmentTestsBit | VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.VertexShaderBit
            | VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [before], [], []);

        var push = new FieldPush
        {
            Area = new float4(centre.X - Radius, Texel, centre.Z - Radius, Side),
            Heights = new float4(centre.Y, Radius, SunShadows.TopDownAbove + Radius, centre.Y),
            Camera = new float4((float)camera.Wrapped.X, (float)camera.Y, (float)camera.Wrapped.Z, weather.X),
            Wind = new float4(weather.Z, 0f, weather.W, 0f),
            Carve = new float4(GridSide, GridCell, _pieceCount, _pieceCount > 0 ? 1f : 0f),
        };
        cmd.BindPipeline(VkPipelineBindPoint.Compute, _fieldPipeline);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _fieldLayout, 0, [_set], []);
        cover.BindCompute(cmd, _fieldLayout);
        cmd.PushConstants(_fieldLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, push);
        cmd.Dispatch(Side / 8, Side / 8, 1);

        var done = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None, [done], [], []);
    }

    private readonly List<int>[] _listed = Enumerable.Range(0, GridSide * GridSide).Select(_ => new List<int>()).ToArray();
    private readonly uint[] _cellWords = new uint[GridSide * GridSide + 1 + MostListed];
    private readonly float4[] _pieceWords = new float4[MostPieces * 2];

    /// The pieces of track trains have plowed within the field (cornerX, cornerZ: its north-west corner, world metres), a couple of metres
    /// each (their ends relative to the corner, and how swept), and of the roads (kept plowed: their half width with the shoulders), sorted
    /// into the grid's cells, copied up.
    private void Carve(CommandBuffer cmd, SweptMap swept, RoadNetwork? roads, CrossingMeshes? crossings, TerrainSource source, double cornerX, double cornerZ)
    {
        var count = 0;
        foreach (var list in _listed)
            list.Clear();
        var size = Side * Texel;
        if (swept.Condition is { } condition && swept.SegmentOf is { } segmentOf)
        {
            var (routeX, routeZ) = source.ToRoute(cornerX + size * 0.5, cornerZ + size * 0.5);
            foreach (var (id, lo, hi) in condition.ClearedSpans)
            {
                if (segmentOf(id) is not { } segment)
                    continue;
                var part = segment.Part;
                var length = Math.Max(part.Length, 1e-6);
                var reach = size * 0.5 + length * 0.5 + CarveReach;
                var (mx, mz) = part.At(0.5);
                if (Math.Abs(mx - routeX) > reach || Math.Abs(mz - routeZ) > reach)
                    continue;
                var share = (float)condition.ClearedShare(segment, (lo + hi) * 0.5);
                if (share <= 0f)
                    continue;
                var (from, to) = (Math.Max(lo, 0.0), Math.Min(hi, length));
                // (Its ends that stop in the snow, a plow's front or where it started, not those running on into the next segment: how far
                // each piece starts from them, so the cut's shaped there as a plow leaves it (snow_field.comp).)
                var (fromEnd, toEnd) = (from > OpenEnd, to < length - OpenEnd);
                for (var a = from; a < to && count < MostPieces; a += PieceLength)
                {
                    var b = Math.Min(a + PieceLength, to);
                    var (ax, az) = source.FromRoute(part.At(a / length));
                    var (bx, bz) = source.FromRoute(part.At(b / length));
                    var ends = new float4((float)(ax - cornerX), (float)(az - cornerZ), (float)(bx - cornerX), (float)(bz - cornerZ));
                    var (x0, x1) = (MathF.Min(ends.X, ends.Z) - CarveReach, MathF.Max(ends.X, ends.Z) + CarveReach);
                    var (z0, z1) = (MathF.Min(ends.Y, ends.W) - CarveReach, MathF.Max(ends.Y, ends.W) + CarveReach);
                    if (x1 < 0f || z1 < 0f || x0 > size || z0 > size)
                        continue;
                    var index = count++;
                    (_pieceWords[index * 2], _pieceWords[index * 2 + 1]) = (ends, new float4(share, fromEnd ? (float)(a - from) : NoEnd,
                        toEnd ? (float)(to - a) : NoEnd, 0f));
                    for (var j = Math.Max((int)(z0 / GridCell), 0); j <= Math.Min((int)(z1 / GridCell), GridSide - 1); j++)
                    for (var i = Math.Max((int)(x0 / GridCell), 0); i <= Math.Min((int)(x1 / GridCell), GridSide - 1); i++)
                        _listed[j * GridSide + i].Add(index);
                }
            }
        }

        // (The roads: plowed all along, as the highway crews keep them; each piece carries its half width, track's none.)
        if (roads is not null)
        {
            var (routeX, routeZ) = source.ToRoute(cornerX + size * 0.5, cornerZ + size * 0.5);
            foreach (var road in roads.Segments.Values)
            {
                var part = road.Part;
                var length = Math.Max(part.Length, 1e-6);
                var half = (float)road.Section.Outer;
                var near = CarveReach + half;
                var reach = size * 0.5 + length * 0.5 + near;
                var (mx, mz) = part.At(0.5);
                if (Math.Abs(mx - routeX) > reach || Math.Abs(mz - routeZ) > reach)
                    continue;
                for (var a = 0.0; a < length && count < MostPieces; a += PieceLength)
                {
                    var b = Math.Min(a + PieceLength, length);
                    var (ax, az) = source.FromRoute(part.At(a / length));
                    var (bx, bz) = source.FromRoute(part.At(b / length));
                    var ends = new float4((float)(ax - cornerX), (float)(az - cornerZ), (float)(bx - cornerX), (float)(bz - cornerZ));
                    var (x0, x1) = (MathF.Min(ends.X, ends.Z) - near, MathF.Max(ends.X, ends.Z) + near);
                    var (z0, z1) = (MathF.Min(ends.Y, ends.W) - near, MathF.Max(ends.Y, ends.W) + near);
                    if (x1 < 0f || z1 < 0f || x0 > size || z0 > size)
                        continue;
                    var index = count++;
                    (_pieceWords[index * 2], _pieceWords[index * 2 + 1]) = (ends, new float4(1f, NoEnd, NoEnd, half));
                    for (var j = Math.Max((int)(z0 / GridCell), 0); j <= Math.Min((int)(z1 / GridCell), GridSide - 1); j++)
                    for (var i = Math.Max((int)(x0 / GridCell), 0); i <= Math.Min((int)(x1 / GridCell), GridSide - 1); i++)
                        _listed[j * GridSide + i].Add(index);
                }
            }
        }

        // (The crossings' own roads, over the tracks: plowed as the roads either side are, as wide as drawn with their shoulders.)
        if (crossings is not null)
        {
            var (routeX, routeZ) = source.ToRoute(cornerX + size * 0.5, cornerZ + size * 0.5);
            foreach (var layout in crossings.Layouts)
            {
                var half = (float)(layout.HalfWidth + Crossings.Shoulder);
                var near = CarveReach + half;
                var length = layout.RoadTo - layout.RoadFrom;
                var (mx, mz) = layout.Point((layout.RoadFrom + layout.RoadTo) * 0.5, 0.0);
                var reach = size * 0.5 + length * 0.5 + near;
                if (length <= 0.0 || Math.Abs(mx - routeX) > reach || Math.Abs(mz - routeZ) > reach)
                    continue;
                for (var a = layout.RoadFrom; a < layout.RoadTo && count < MostPieces; a += PieceLength)
                {
                    var b = Math.Min(a + PieceLength, layout.RoadTo);
                    var (ax, az) = source.FromRoute(layout.Point(a, 0.0));
                    var (bx, bz) = source.FromRoute(layout.Point(b, 0.0));
                    var ends = new float4((float)(ax - cornerX), (float)(az - cornerZ), (float)(bx - cornerX), (float)(bz - cornerZ));
                    var (x0, x1) = (MathF.Min(ends.X, ends.Z) - near, MathF.Max(ends.X, ends.Z) + near);
                    var (z0, z1) = (MathF.Min(ends.Y, ends.W) - near, MathF.Max(ends.Y, ends.W) + near);
                    if (x1 < 0f || z1 < 0f || x0 > size || z0 > size)
                        continue;
                    var index = count++;
                    (_pieceWords[index * 2], _pieceWords[index * 2 + 1]) = (ends, new float4(1f, NoEnd, NoEnd, half));
                    for (var j = Math.Max((int)(z0 / GridCell), 0); j <= Math.Min((int)(z1 / GridCell), GridSide - 1); j++)
                    for (var i = Math.Max((int)(x0 / GridCell), 0); i <= Math.Min((int)(x1 / GridCell), GridSide - 1); i++)
                        _listed[j * GridSide + i].Add(index);
                }
            }
        }

        // The cells' first entries (and the end), then each cell's pieces, as many as fit.
        var cells = _cellWords;
        var at = 0;
        for (var c = 0; c < GridSide * GridSide; c++)
        {
            cells[c] = (uint)at;
            foreach (var index in _listed[c])
            {
                if (at >= MostListed)
                    break;
                cells[GridSide * GridSide + 1 + at++] = (uint)index;
            }
        }

        cells[GridSide * GridSide] = (uint)at;
        _pieceCount = count;
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);
        Copy(cmd, _cells, MemoryMarshal.AsBytes(cells.AsSpan(0, GridSide * GridSide + 1 + at)));
        if (count > 0)
            Copy(cmd, _pieces, MemoryMarshal.AsBytes(_pieceWords.AsSpan(0, count * 2)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    /// Bytes copied into a buffer in the command stream, a slice at a time (as much as one update takes).
    private static void Copy(CommandBuffer cmd, BufferEx buffer, ReadOnlySpan<byte> bytes)
    {
        for (var offset = 0; offset < bytes.Length; offset += 65536)
            cmd.UpdateBuffer(buffer.VkBuffer, ByteSize.Of(offset), bytes.Slice(offset, Math.Min(65536, bytes.Length - offset)));
    }

    /// Each level's north-west corner relative to the camera, on its own grid's even lines (two of its spacings), two to a vector.
    private static (float4 Corners01, float4 Corners23) Corners(Camera camera)
    {
        (float X, float Z) Corner(int level)
        {
            var s = 0.25 * (1 << level);
            var (x, z) = (Math.Floor(camera.X / (2.0 * s)) * 2.0 * s - Quads * 0.5 * s, Math.Floor(camera.Z / (2.0 * s)) * 2.0 * s - Quads * 0.5 * s);
            return ((float)(x - camera.X), (float)(z - camera.Z));
        }

        // (Levels of them: four.)
        var (c0, c1, c2, c3) = (Corner(0), Corner(1), Corner(2), Corner(3));
        return (new float4(c0.X, c0.Z, c1.X, c1.Z), new float4(c2.X, c2.Z, c3.X, c3.Z));
    }

    /// Draws its surface into the world (inside its render pass), the sky, shadows and lamps bound for the layout it was made with (bind).
    public void Draw(CommandBuffer cmd, Camera camera, float aspect, float3 sun, VkPipelineLayout layout, Action bind)
    {
        if (!Ready || _surface.IsNull())
            return;
        var (corners01, corners23) = Corners(camera);
        var push = new SurfacePush
        {
            ViewProjection = camera.JitteredViewProjection(aspect),
            Corners01 = corners01,
            Corners23 = corners23,
            Camera = new float4((float)camera.Wrapped.X, (float)camera.Y, (float)camera.Wrapped.Z, (float)Wrap(camera.Z)),
            Sun = new float4(sun, (float)Wrap(camera.X)),
        };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _surface);
        bind();
        cmd.PushConstants(layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
        _grid.Draw(cmd, Levels);
    }

    private static double Wrap(double x) => x - Math.Floor(x / CrystalPeriod) * CrystalPeriod;

    /// Draws its surface's near levels into a shadow layer (SunShadows.Snow), with its matrix.
    public void DrawCasters(CommandBuffer cmd, Camera camera, float4x4 light, SunShadows shadows)
    {
        if (!Ready || _centre is not var (cx, cy, cz))
            return;
        var (corners01, corners23) = Corners(camera);
        var push = new CasterPush
        {
            Light = light,
            Corners01 = corners01,
            Corners23 = corners23,
            Area = new float4((float)(cx - Radius - camera.X), Texel, (float)(cz - Radius - camera.Z), Side),
            Level = new float4((float)(cy - camera.Y), Reach, 0f, 0f),
        };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _caster);
        shadows.Bind(cmd, _casterLayout);
        cmd.PushConstants(_casterLayout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
        _grid.Draw(cmd, CasterLevels);
    }

    public void Dispose()
    {
        Field.Dispose();
        _maps.Dispose();
        _grid.Dispose();
        DestroyPipeline();
        Pipelines.Destroy(_fieldPipeline, default);
        Pipelines.Destroy(_caster, default);
        var (sampler, cells, pieces, pool, setLayout, fieldLayout, casterLayout) = (_depthSampler, _cells, _pieces, _pool, _setLayout, _fieldLayout, _casterLayout);
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroySampler(sampler, Gpu.Device.VkAllocator);
            cells.Dispose();
            pieces.Dispose();
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(fieldLayout, Gpu.Device.VkAllocator);
            Gpu.Device.DestroyPipelineLayout(casterLayout, Gpu.Device.VkAllocator);
        });
    }
}
