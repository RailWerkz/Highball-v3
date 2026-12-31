using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Vulkan;

namespace Highball.World;

/// A point of a blade of grass's strip: how far along it (0 its foot, 1 its tip) and which edge (-1, 1; 0 the tip).
[StructLayout(LayoutKind.Sequential)]
public readonly record struct BladeVertex(float2 Along)
{
    public static readonly VertexAttribute[] Layout = [new(0, 2, 0)];
}

/// A blade of grass, as grass_blades.comp writes it: its foot (wrapped as a plant's place is) and its facing, number and whether it's dry
/// in bits; its height, width, lean, and its tint and the way it leans in bits.
[StructLayout(LayoutKind.Sequential)]
public struct BladeInstance
{
    public float4 Root;
    public float4 Shape;

    public static readonly VertexAttribute[] Layout = [new(3, 4, 0), new(4, 4, 16)];
}

/// The grass as single blades (Plans/BladeGrass.md), past them the ground as it's drawn.
///
/// Nothing's kept of the blades: each frame grass_blades.comp grows them afresh, on the GPU, from the fields of the grass cells within
/// reach. A grass cell's field (grown on a worker with its flowers, from the same ground: GrowField) is its ground's heights every half
/// metre and, for each half-metre square, the land cover's colour there, which kind of grass grows (a meadow's, a lawn's, tall grass, a
/// wetland's, arid bunchgrass), how thick and how dry; kept on the GPU in a page of _fields while the cell is, given up with it, and grown
/// again when it is (its ground changed, its paint). So an edit shows as soon as the cell's grown again, and what the blades cost goes
/// with the screen, not with the map. Each blade's drawn as a strip, solid (nothing cut out: what's behind it never shaded), by one of
/// three levels of detail by how far off it is (grass_blade.vert, grass_blade.frag); they cast no shadows. The Grass density setting
/// sets how thick they grow and how far they reach: Ultra a carpet.
public sealed partial class Vegetation
{
    /// Each Grass density setting's (Low to Insane) blades on a half-metre square where the grass is at its thickest, and how far they
    /// reach (metres: thinning out from BladeThin, the last of them gone by it).
    private static readonly float[] BladesPerSquare = [140f, 220f, 320f, 480f, 640f];
    private static readonly float[] BladeReaches = [40f, 50f, 60f, 80f, 100f];
    private const float BladeThin = 8f;

    /// How much wider a blade far off may be drawn, for those left out.
    private const float BladeWidest = 6f;

    /// Where each level of a blade begins (metres): 11 points (5 pieces) near, 7, then 3 (a triangle).
    private static readonly float[] BladeLevelFrom = [0f, 8f, 24f];
    private static readonly int[] BladePieces = [5, 3, 1];
    /// What makes up for each level's fewer pieces, which cut its sides narrower, most of all by its tip, where a low sun lights it: how much
    /// wider it's drawn, and how deep in the grass its foot's taken to be, so the grass is as thick and as bright at each as at the first.
    private static readonly (float Wider, float Deep)[] LevelEven = [(1f, 1f), (1.015f, 0.993f), (1.263f, 0.916f)];

    /// How many blades each level has room for this frame.
    private static readonly int[] BladeRoom = [400_000, 800_000, 1_400_000];

    /// A field's layout (grass_blades.comp's): 65 x 65 heights (every half metre of a grass cell, its far edges too), then 64 x 64
    /// squares' three words (the land cover's colour and the grass's kind; how thick and how dry; the colour the ground's drawn in), padded.
    private const int FieldSide = 64, FieldHeights = FieldSide + 1, FieldInfoAt = FieldHeights * FieldHeights, FieldWords = 16516;
    private const double FieldSquare = GrassCell / (double)FieldSide;

    /// The kinds of grass (grass_colour.glsl's).
    private enum GrassKind : uint { Meadow, Lawn, Tall, Wet, Bunch }

    /// How far the grass's blades reach this frame (metres; 0, none): the ground under them shaded to there (terrain.frag).
    public float BladesReach { get; private set; }

    private BufferEx _fields, _blades, _bladeDraws, _bladeFrame;
    private int _fieldCapacity;
    private int _fieldTop;
    private readonly Stack<int> _fieldFree = new();
    private readonly List<(BufferEx Staging, int Page)> _fieldUploads = [];
    private Mesh[]? _bladeMeshes;
    private VkDescriptorSetLayout _bladeSetLayout;
    private VkPipelineLayout _bladeLayout;
    private VkPipeline _bladeGrow;
    private VkDescriptorPool _bladePool;
    private VkDescriptorSet _bladeSet;
    private bool _bladesAny;

    /// Most fields grown on in a frame.
    private const int MostFieldsDrawn = 256;
    private const int BladeFrameWords = 44;

    /// A grass cell's field (see the class): its ground's heights every half metre, and each half-metre square's land-cover colour, kind
    /// of grass, how thick it grows there (none on the track's formation) and how dry, as the cell's flowers are grown. Its kind by the
    /// land cover and what's painted: a wetland's, bunchgrass where it's dry (shrubland and bare ground, and arid country), a lawn's in
    /// towns, otherwise a meadow's, with patches of tall grass in it (tall dry grass where the land round about is arid). The land cover's
    /// and the paint's 8 m cells read each square at a place up to BlendCover metres off, at random, so one cell's grass runs into the
    /// next's across a few metres, mixed, not in a hard line along their edge.
    private static uint[] GrowField(CellKey key, TerrainSource.TileData data, TileEdits? edits, Tile route, int quads)
    {
        var ground = new Ground(data, edits, quads);
        var (tileX, tileZ) = (key.Tile.I * Tiles.Size, -(key.Tile.J + 1) * Tiles.Size);
        var (sx0, sz0) = (key.X0 - tileX, key.Z0 - tileZ);
        var (rx0, rz0) = ((long)route.I * quads + (long)sx0, -(long)(route.J + 1) * quads + (long)sz0);
        var words = new uint[FieldWords];
        for (var j = 0; j < FieldHeights; j++)
            for (var i = 0; i < FieldHeights; i++)
                words[j * FieldHeights + i] = BitConverter.SingleToUInt32Bits(ground.Height(sx0 + i * FieldSquare, sz0 + j * FieldSquare));
        static uint Byte(float v) => (uint)Math.Clamp(v * 255f + 0.5f, 0f, 255f);
        const double BlendCover = 6.0, BlendGround = 1.5;
        // (The ground's broad light and dark, terrain_ground.glsl's vary, every 4 m.)
        const int VaryStep = 8;
        Span<float> vary = stackalloc float[FieldSide / VaryStep * (FieldSide / VaryStep)];
        var (worldX, worldZ) = (Camera.Wrap(key.X0), Camera.Wrap(key.Z0));
        for (var k = 0; k < vary.Length; k++)
            vary[k] = 0.7f + 0.6f * (float)GroundTextures.Broad((worldX + (k % (FieldSide / VaryStep) + 0.5) * VaryStep * FieldSquare) * 0.004,
                (worldZ + (k / (FieldSide / VaryStep) + 0.5) * VaryStep * FieldSquare) * 0.004, 0);
        for (var j = 0; j < FieldSide; j++)
            for (var i = 0; i < FieldSide; i++)
            {
                var (px, pz) = (sx0 + (i + 0.5) * FieldSquare, sz0 + (j + 0.5) * FieldSquare);
                var (rx, rz) = (rx0 + (long)(i * FieldSquare), rz0 + (long)(j * FieldSquare));
                var (fx, fz) = (rx0 + (i + 0.5) * FieldSquare, rz0 + (j + 0.5) * FieldSquare);
                var mix = new Random32(Hash((long)Math.Floor(fx * 2.0), (long)Math.Floor(fz * 2.0), 61));
                var (sx, sz) = ((int)Math.Clamp(px + (mix.Next() * 2f - 1f) * BlendCover, 0.0, quads - 1.0),
                    (int)Math.Clamp(pz + (mix.Next() * 2f - 1f) * BlendCover, 0.0, quads - 1.0));
                var grass = ground.Growth(sx, sz).Grass;
                if (grass <= 0f)
                    continue;
                var wander = (ValueNoise(fx / 2.7, fz / 2.7, 62) * 2f - 1f) * GrassWander;
                var byTrack = ground.GrassByTrack(px, pz, wander);
                if (byTrack <= 0f)
                    continue;
                var habitat = ground.HabitatAt(sx, sz, rx, rz);
                var (cover, painted) = ground.CoverAt(sx, sz);
                // (What it stands on: hardly any on dirt or a forest's floor, short straw on dry grass, uneven and taller on weedy.)
                var (grows, dryGrass, weedy, _, _) = ground.MixAt(px + (mix.Next() * 2f - 1f) * BlendGround, pz + (mix.Next() * 2f - 1f) * BlendGround);
                if (painted is not (0 or TileEdits.LandCover))
                    (grows, weedy) = (1f, 0f);
                // (A steep bank's grass thin, where its dirt shows: terrain_ground.glsl's soil.)
                var (hx, hz) = (Math.Clamp(i, 1, FieldSide - 2), Math.Clamp(j, 1, FieldSide - 2));
                float At(int a, int b) => BitConverter.UInt32BitsToSingle(words[b * FieldHeights + a]);
                var (dx, dz) = (At(hx + 2, hz) - At(hx - 1, hz), At(hx, hz + 2) - At(hx, hz - 1));
                grows *= 1f - 0.7f * Smooth(0.5f, 1.3f, MathF.Sqrt(dx * dx + dz * dz) / (3f * (float)FieldSquare));
                // (And thinner under trees: a wood's own is already.)
                if (cover != 10)
                    grows *= 1f - 0.5f * ground.Canopy(sx, sz);
                var uneven = 1f + weedy * (1.3f * ValueNoise(fx / 1.7, fz / 1.7, 63) - 0.75f);
                var thick = Math.Clamp(grass * GrassPatch(rx, rz) * byTrack * grows * uneven, 0f, 1f);
                var arid = ground.AridAt(sx, sz);
                // (Tall grass in patches some tens of metres across, its edges wandering.)
                var tall = ValueNoise(fx / 26.0, fz / 26.0, 17) * 0.7f + ValueNoise(fx / 7.0, fz / 7.0, 18) * 0.3f > 0.66f - 0.16f * weedy + 0.5f * dryGrass + (mix.Next() - 0.5f) * 0.08f;
                var (kind, dry) = habitat switch
                {
                    Habitat.Wet => (GrassKind.Wet, 0f),
                    Habitat.Dry when painted == 1 => (GrassKind.Tall, 0.85f),
                    Habitat.Dry => (cover is 20 or 60 || arid > 0.6f ? GrassKind.Bunch : GrassKind.Tall, 1f),
                    _ when painted == 1 => (tall ? GrassKind.Tall : GrassKind.Meadow, Smooth(0.3f, 0.7f, arid)),
                    _ when cover == 50 => (GrassKind.Lawn, Smooth(0.3f, 0.7f, arid)),
                    _ => (tall ? GrassKind.Tall : GrassKind.Meadow, tall ? MathF.Max(0.45f, Smooth(0.3f, 0.7f, arid)) : Smooth(0.3f, 0.7f, arid)),
                };
                dry = MathF.Max(dry, 0.9f * Smooth(0.2f, 0.7f, dryGrass));
                var colour = ground.GroundColour(px, pz);
                var at = FieldInfoAt + (j * FieldSide + i) * 3;
                words[at] = Byte(MathF.Sqrt(colour.X)) | Byte(MathF.Sqrt(colour.Y)) << 8 | Byte(MathF.Sqrt(colour.Z)) << 16 | (uint)kind << 24;
                words[at + 1] = Byte(thick) | Byte(dry) << 8;
                var drawn = ground.DrawnAt(px, pz) * vary[j / VaryStep * (FieldSide / VaryStep) + i / VaryStep];
                words[at + 2] = Byte(MathF.Sqrt(drawn.X)) | Byte(MathF.Sqrt(drawn.Y)) << 8 | Byte(MathF.Sqrt(drawn.Z)) << 16;
            }

        return words;
    }

    /// A grass cell's field just grown put in its page (one taken if it has none), to be copied up before this frame's blades are grown.
    private void PlaceField(Cell cell, uint[] field)
    {
        if (cell.Field < 0)
            cell.Field = _fieldFree.Count > 0 ? _fieldFree.Pop() : _fieldTop++;
        var page = cell.Field;
        var pending = _fieldUploads.FindIndex(u => u.Page == page);
        if (pending >= 0)
        {
            _fieldUploads[pending].Staging.Dispose();
            _fieldUploads.RemoveAt(pending);
        }

        _fieldUploads.Add((Buffers.Staging(MemoryMarshal.AsBytes(field.AsSpan()), "vegetation.field"), page));
    }

    /// A cell's field's page given back (the cell let go).
    private void ReleaseField(Cell cell)
    {
        if (cell.Field < 0)
            return;
        var page = cell.Field;
        cell.Field = -1;
        var pending = _fieldUploads.FindIndex(u => u.Page == page);
        if (pending >= 0)
        {
            _fieldUploads[pending].Staging.Dispose();
            _fieldUploads.RemoveAt(pending);
        }

        _fieldFree.Push(page);
    }

    /// The fields copied up, and this frame's blades grown from those within reach (grass_blades.comp) into their levels' places, each
    /// level's indirect draw counting them. Outside any render pass, after the plants' cull.
    private unsafe void GrowBlades(CommandBuffer cmd, Camera camera, float aspect, float3 sun)
    {
        _bladesAny = false;
        var setting = Math.Clamp(RailWerkz.Core.Settings.Settings.Current.GrassDensity, 0, BladesPerSquare.Length - 1);
        var reach = BladeReaches[setting];
        BladesReach = _grassShare > 0f ? reach : 0f;
        if (_grassShare <= 0f)
            return;
        EnsureBladePipeline();

        var rebuild = false;
        BufferEx? oldFields = null;
        var oldCapacity = _fieldCapacity;
        if (_fieldTop > _fieldCapacity || _fields.IsNull())
        {
            if (!_fields.IsNull())
                oldFields = _fields;
            _fieldCapacity = Math.Max(_fieldTop * 3 / 2, 128);
            _fields = Buffers.Create((long)_fieldCapacity * FieldWords * 4, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit | VkBufferUsageFlags.TransferSrcBit,
                MemoryPreference.PreferGpu, "vegetation.fields");
            rebuild = true;
        }

        if (_blades.IsNull())
        {
            var stride = Marshal.SizeOf<BladeInstance>();
            _blades = Buffers.Create(BladeRoom.Sum() * (long)stride, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.VertexBufferBit, MemoryPreference.PreferGpu,
                "vegetation.blades");
            _bladeDraws = Buffers.Create(3 * 20L, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.IndirectBufferBit | VkBufferUsageFlags.TransferDstBit,
                MemoryPreference.PreferGpu, "vegetation.bladeDraws");
            _bladeFrame = Buffers.Create((BladeFrameWords + MostFieldsDrawn * 4L) * 4, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit,
                MemoryPreference.PreferGpu, "vegetation.bladeFrame");
            rebuild = true;
        }

        if (rebuild)
            RebuildBladeSet();

        // (Nothing in flight still reading last frame's while these are written.)
        var before = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.VertexAttributeReadBit | VkAccessFlags.IndirectCommandReadBit | VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit,
            DstAccessMask = VkAccessFlags.TransferWriteBit | VkAccessFlags.TransferReadBit | VkAccessFlags.ShaderWriteBit,
        };
        cmd.PipelineBarrier(VkPipelineStageFlags.VertexInputBit | VkPipelineStageFlags.DrawIndirectBit | VkPipelineStageFlags.ComputeShaderBit,
            VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [before], [], []);
        const long pageBytes = FieldWords * 4L;
        if (oldFields is { } previous)
        {
            cmd.CopyBuffer(previous.VkBuffer, _fields.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0UL), DstOffset = new ByteSize64(0UL), Size = new ByteSize64((ulong)(oldCapacity * pageBytes)) }]);
            Gpu.Defer(() => previous.Dispose());
            var copied = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
            cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [copied], [], []);
        }

        foreach (var (staging, page) in _fieldUploads)
        {
            cmd.CopyBuffer(staging.VkBuffer, _fields.VkBuffer, [new VkBufferCopy { SrcOffset = new ByteSize64(0UL), DstOffset = new ByteSize64((ulong)(page * pageBytes)), Size = new ByteSize64((ulong)pageBytes) }]);
            var used = staging;
            Gpu.Defer(() => used.Dispose());
        }

        _fieldUploads.Clear();

        // (The fields within reach.)
        var words = new uint[BladeFrameWords + MostFieldsDrawn * 4];
        void Vec(int at, float x, float y, float z, float w)
        {
            words[at] = BitConverter.SingleToUInt32Bits(x);
            words[at + 1] = BitConverter.SingleToUInt32Bits(y);
            words[at + 2] = BitConverter.SingleToUInt32Bits(z);
            words[at + 3] = BitConverter.SingleToUInt32Bits(w);
        }

        var fields = 0;
        foreach (var (key, cell) in _cells)
        {
            if (!key.Grass || cell.Field < 0 || fields >= MostFieldsDrawn || FlatDistance(key, camera) > reach + 1.0)
                continue;
            var at = BladeFrameWords + fields * 4;
            Vec(at, (float)Camera.Wrap(key.X0), 0f, (float)Camera.Wrap(key.Z0), 0f);
            words[at + 1] = (uint)cell.Field;
            words[at + 3] = (uint)Hash(key.X, key.Z, 41);
            fields++;
        }

        var (atX, atZ) = camera.Wrapped;
        var (hx, hy, hz) = ((float)atX, (float)camera.Y, (float)atZ);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var tanX = tanY * aspect;
        var (forward, right, up) = (camera.Forward, camera.Right, camera.Up);
        Vec(0, hx, hy, hz, 0f);
        Vec(4, (float)(atX - hx), (float)(camera.Y - hy), (float)(atZ - hz), reach);
        float3[] planes = [right + forward * tanX, forward * tanX - right, up + forward * tanY, forward * tanY - up];
        for (var p = 0; p < 4; p++)
        {
            var n = planes[p] / MathF.Max(planes[p].Length(), 1e-6f);
            Vec(8 + p * 4, n.X, n.Y, n.Z, 0f);
        }

        Vec(24, BladesPerSquare[setting], BladeThin, BladeLevelFrom[1], BladeLevelFrom[2]);
        var (day, hour) = Sim.Weather.Calendar();
        Vec(28, day + hour / 24f, BladeWidest, 0f, 0f);
        Vec(32, sun.X, sun.Y, sun.Z, 0f);
        words[36] = (uint)fields;
        var first = 0;
        for (var k = 0; k < 3; k++)
        {
            words[37 + k] = (uint)BladeRoom[k];
            words[40 + k] = (uint)first;
            first += BladeRoom[k];
        }

        var draws = new uint[15];
        for (var k = 0; k < 3; k++)
            draws[k * 5] = (uint)_bladeMeshes![k].IndexCount;
        cmd.UpdateBuffer(_bladeDraws.VkBuffer, new ByteSize64(0UL), MemoryMarshal.AsBytes(draws.AsSpan()));
        cmd.UpdateBuffer(_bladeFrame.VkBuffer, new ByteSize64(0UL), MemoryMarshal.AsBytes(words.AsSpan(0, BladeFrameWords + fields * 4)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
        if (fields == 0)
            return;

        cmd.BindPipeline(VkPipelineBindPoint.Compute, _bladeGrow);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Compute, _bladeLayout, 0, [_bladeSet], []);
        cmd.PushConstants(_bladeLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, 0u);
        cmd.Dispatch(fields * 64, 1, 1);
        var counted = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit | VkAccessFlags.ShaderWriteBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [counted], [], []);
        cmd.PushConstants(_bladeLayout, VkShaderStageFlags.ComputeBit, ByteSize.Zero, 1u);
        cmd.Dispatch(1, 1, 1);
        var grown = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.ShaderWriteBit, DstAccessMask = VkAccessFlags.VertexAttributeReadBit | VkAccessFlags.IndirectCommandReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.VertexInputBit | VkPipelineStageFlags.DrawIndirectBit, VkDependencyFlags.None, [grown], [],
            []);
        _bladesAny = true;
    }

    /// Draws the blades grown this frame (Draw: with the plants' layout, its sets bound), each level one indirect draw.
    private void DrawBlades(CommandBuffer cmd, VkPipeline pipeline, VkPipelineLayout layout, Push push, Action<VkPipelineLayout> bindShared)
    {
        if (!_bladesAny || pipeline.IsNull() || _bladeMeshes is not { } meshes || _levels.Count == 0)
            return;
        var span = GpuTimers.Begin(cmd, "Grass");
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        bindShared(layout);
        _wind?.Bind(cmd, layout);
        // (Set 0's the plants' maps; the blades read none, but the layout has it.)
        _levels[0].Texture.Bind(cmd, layout);
        push.Sun.W = 0f;
        push.CameraLow.W = 0f;
        var stride = Marshal.SizeOf<BladeInstance>();
        var first = 0L;
        for (var k = 0; k < 3; k++)
        {
            // (And how far they reach, for grass_blade.vert and .frag.)
            push.Band = new float4(LevelEven[k].Wider, LevelEven[k].Deep, BladesReach, 0f);
            cmd.PushConstants(layout, Stages, ByteSize.Zero, push);
            meshes[k].DrawIndirect(cmd, _blades, first * stride, _bladeDraws, k * 20L);
            first += BladeRoom[k];
        }

        GpuTimers.End(cmd, span);
    }

    /// A blade's strip at each level: pieces along it, each two triangles (an edge's points each side), the last to its tip.
    private static Mesh BladeMesh(int pieces)
    {
        var vertices = new List<BladeVertex>();
        for (var i = 0; i < pieces; i++)
        {
            var t = i / (float)pieces;
            vertices.Add(new BladeVertex(new float2(t, -1f)));
            vertices.Add(new BladeVertex(new float2(t, 1f)));
        }

        vertices.Add(new BladeVertex(new float2(1f, 0f)));
        var indices = new List<uint>();
        for (var i = 0; i < pieces - 1; i++)
        {
            var a = (uint)(i * 2);
            indices.AddRange([a, a + 1, a + 2, a + 1, a + 3, a + 2]);
        }

        var last = (uint)((pieces - 1) * 2);
        indices.AddRange([last, last + 1, (uint)(vertices.Count - 1)]);
        return Mesh.Create<BladeVertex>(vertices.ToArray(), BladeVertex.Layout, indices.ToArray(), name: "vegetation.blade");
    }

    /// The blades' growing pipeline and its set's layout: four storage buffers (the fields, the blades, their draws, what it's told), and
    /// which pass in its push constants; and the blades' strips.
    private unsafe void EnsureBladePipeline()
    {
        _bladeMeshes ??= [.. BladePieces.Select(BladeMesh)];
        if (!_bladeGrow.IsNull())
            return;
        var bindings = stackalloc VkDescriptorSetLayoutBinding[4];
        for (var i = 0; i < 4; i++)
            bindings[i] = new VkDescriptorSetLayoutBinding { Binding = i, DescriptorType = VkDescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.ComputeBit };
        var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 4, Bindings = bindings };
        _bladeSetLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
        var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.ComputeBit, Offset = (ByteSize32)0, Size = (ByteSize32)4 };
        _bladeLayout = Gpu.Device.CreatePipelineLayout([_bladeSetLayout], [range], Gpu.Device.VkAllocator);
        using var shader = Shader.Load("grass_blades.comp");
        _bladeGrow = Pipelines.CreateCompute(shader, _bladeLayout);
    }

    /// The growing's set made again for the buffers as they are now (the one before let go once the frames using it are done).
    private unsafe void RebuildBladeSet()
    {
        if (!_bladePool.IsNull())
        {
            var old = _bladePool;
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        }

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 4 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _bladePool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = _bladeSetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _bladePool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _bladeSet = sets[0];
        var fieldsInfo = new VkDescriptorBufferInfo { Buffer = _fields.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((long)_fieldCapacity * FieldWords * 4) };
        var bladesInfo = new VkDescriptorBufferInfo { Buffer = _blades.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(BladeRoom.Sum() * (long)Marshal.SizeOf<BladeInstance>()) };
        var drawsInfo = new VkDescriptorBufferInfo { Buffer = _bladeDraws.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(3 * 20L) };
        var frameInfo = new VkDescriptorBufferInfo { Buffer = _bladeFrame.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of((BladeFrameWords + MostFieldsDrawn * 4L) * 4) };
        Gpu.Device.UpdateDescriptorSets([
            new VkWriteDescriptorSet { DstSet = _bladeSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &fieldsInfo },
            new VkWriteDescriptorSet { DstSet = _bladeSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &bladesInfo },
            new VkWriteDescriptorSet { DstSet = _bladeSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &drawsInfo },
            new VkWriteDescriptorSet { DstSet = _bladeSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.StorageBuffer, BufferInfo = &frameInfo },
        ], []);
    }

    /// The blades' buffers, pipeline and strips let go (once the frames using them are done).
    private void DisposeBlades()
    {
        foreach (var (staging, _) in _fieldUploads)
            staging.Dispose();
        _fieldUploads.Clear();
        _fieldFree.Clear();
        _fieldTop = 0;
        var (fields, blades, draws, frame, pool, grow, layout, setLayout, meshes) = (_fields, _blades, _bladeDraws, _bladeFrame, _bladePool, _bladeGrow, _bladeLayout, _bladeSetLayout, _bladeMeshes);
        Gpu.Defer(() =>
        {
            foreach (var buffer in new[] { fields, blades, draws, frame })
                if (!buffer.IsNull())
                    buffer.Dispose();
            if (!pool.IsNull())
                Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
            if (!grow.IsNull())
                Gpu.Device.DestroyPipeline(grow, Gpu.Device.VkAllocator);
            if (!layout.IsNull())
                Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
            if (!setLayout.IsNull())
                Gpu.Device.DestroyDescriptorSetLayout(setLayout, Gpu.Device.VkAllocator);
            if (meshes is not null)
                foreach (var mesh in meshes)
                    mesh.Dispose();
        });
        (_fields, _blades, _bladeDraws, _bladeFrame, _bladePool, _bladeGrow, _bladeLayout, _bladeSetLayout, _bladeMeshes) = (default, default, default, default, default, default, default, default, null);
        _fieldCapacity = 0;
    }
}
