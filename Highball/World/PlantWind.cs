using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The wind on the plants (plant_wind.glsl, set 4 of the plants' layouts): the weather's wind, where its gusts are, and each species'
/// shape, how it gives to the wind, and how far through its sway and its leaves' flutter it is (after Sousa, GPU Gems 3 ch. 16: a
/// plant's main bend, its branches' bob and its leaves' flutter; the gusts a field of noise blown across the world with the wind, so
/// they roll over a meadow and on into the trees, as Ghost of Tsushima's grass).
///
/// The phases are kept here, each species' run on at its own rate (a tall tree sways slower than a short one; the leaves flutter faster
/// as it blows harder), so a change of wind never makes a plant jump: only how fast it moves changes.
///
/// And the air the trains near the camera push (TrainWake): each vehicle going fast enough a straight piece from its trailing end to its
/// leading one, and behind each train's last a piece for its wake, as far back as it lasts (TrainLeaves.WakeSeconds), the nearest
/// MostPieces of them, relative to the camera; plant_wind.glsl pushes what's beside them away and buffets it, and shakes it in the wake.
public sealed unsafe class PlantWind : IDisposable
{
    /// vegetation_cull.comp's and Vegetation's most species.
    public const int MostSpecies = 64;

    /// plant_wind.glsl's gust field repeats every GustPeriod metres (its cells times their size), and it's moved on within that.
    private const double GustPeriod = 2048.0;
    private const double SwayTurns = 100.0;

    /// The most pieces of trains' air sent (plant_wind.glsl's MostTrainPieces), and how far from the camera they're sent (metres).
    private const int MostPieces = 32;
    private const float PieceReach = 350f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public float4 Air;  // x, z: the wind (m/s, east and south)
        public float4 Gust; // x, y: how far the gust field's been blown (metres, east and south, within its period)
        public fixed float Shape[MostSpecies * 4];
        public fixed float Phase[MostSpecies * 4];
        public float4 Trains; // x: how many pieces; y: seconds, wrapped
        public fixed float Pieces[MostPieces * 8];
        public float4 Year;   // x: the day of the year (plant_wind.glsl's seasonOf)
        public fixed float Autumn[MostSpecies * 4];
        public float4 Before; // since last frame: x, y how far the gust field's been blown; z the seconds (wind_field.glsl's, for motion)
        public fixed float Step[MostSpecies * 4]; // each species': how far its sway and its flutter have run on since last frame
    }

    /// How a species gives to the wind: Bend, how far its top's pushed (a share of its height) in a 20 m/s wind, or a grass's how
    /// far over it goes; Flutter, how much its leaves flutter (1 an ordinary broadleaf's); Sway, how often it sways (a second; a tree or
    /// bush at 20 m tall); Grass, whether it bends from its foot as grass does.
    public readonly record struct Give(float Bend, float Flutter, float Sway, bool Grass = false);

    /// How a species' leaves go through the year: whether it drops them (a broadleaf's leaves turn in the autumn and fall, and come
    /// again in the spring), and the colour they turn (linear, at full brightness; each tree's a little toward gold by its own number).
    /// Evergreens none: they stay as they are.
    /// An evergreen that doesn't drop them (Drops false) may still be given a Colour: what its needles are dulled toward in the winter.
    public readonly record struct Turns(bool Drops, float3 Colour);

    private static VkDescriptorSetLayout _setLayout;

    private readonly BufferEx _buffer;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private Uniforms _uniforms;
    private readonly Give[] _give = new Give[MostSpecies];
    private readonly float[] _tall = new float[MostSpecies];
    private readonly double[] _sway = new double[MostSpecies], _flutter = new double[MostSpecies];
    private double _gustX, _gustZ;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _last;

    public static VkDescriptorSetLayout SetLayout
    {
        get
        {
            if (!_setLayout.IsNull())
                return _setLayout;
            var binding = new VkDescriptorSetLayoutBinding
            {
                Binding = 0, DescriptorType = VkDescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = VkShaderStageFlags.VertexBit,
            };
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
            _setLayout = Gpu.Device.CreateDescriptorSetLayout(in info, Gpu.Device.VkAllocator);
            return _setLayout;
        }
    }

    public PlantWind()
    {
        var uniforms = default(Uniforms);
        _buffer = Buffers.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in uniforms)), VkBufferUsageFlags.UniformBufferBit | VkBufferUsageFlags.TransferDstBit,
            "vegetation.wind");

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 1 };
        var pool = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in pool, Gpu.Device.VkAllocator);
        var layout = SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var buffer = new VkDescriptorBufferInfo { Buffer = _buffer.VkBuffer, Offset = ByteSize.Zero, Range = ByteSize.Of(sizeof(Uniforms)) };
        VkWriteDescriptorSet[] writes = [new() { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.UniformBuffer, BufferInfo = &buffer }];
        Gpu.Device.UpdateDescriptorSets(writes, []);
    }

    /// A species' shape (its model's height and its crown's reach from its trunk, at a size of 1), how tall it's drawn about (metres),
    /// and how it gives to the wind.
    public void SetSpecies(int species, float height, float crown, float tall, Give give, Turns turns)
    {
        _uniforms.Autumn[species * 4] = turns.Colour.X;
        _uniforms.Autumn[species * 4 + 1] = turns.Colour.Y;
        _uniforms.Autumn[species * 4 + 2] = turns.Colour.Z;
        _uniforms.Autumn[species * 4 + 3] = turns.Drops ? 1f : 0f;
        _give[species] = give;
        _tall[species] = MathF.Max(tall, 0.05f);
        _uniforms.Shape[species * 4] = MathF.Max(height, 1e-3f);
        _uniforms.Shape[species * 4 + 1] = MathF.Max(crown, 1e-3f);
        _uniforms.Shape[species * 4 + 2] = give.Bend;
        _uniforms.Shape[species * 4 + 3] = give.Flutter;
        _uniforms.Phase[species * 4 + 2] = give.Grass ? 1f : 0f;
    }

    /// The wind this frame (the weather's, m/s east and south) run on and written for the plants' shaders, with the trains' pieces near the
    /// camera (the route's metres: its origin tile given, and the camera the plants are drawn round). Outside any render pass, before
    /// anything's drawn with it.
    public void Update(CommandBuffer cmd, double windX, double windZ, IReadOnlyList<TrainWake> wakes, Tile origin, Camera camera)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _last, 0.0, 0.1);
        _last = now;

        var speed = Math.Sqrt(windX * windX + windZ * windZ);
        _gustX = (_gustX + windX * dt) % GustPeriod;
        _gustZ = (_gustZ + windZ * dt) % GustPeriod;
        _uniforms.Air = new float4((float)windX, 0f, (float)windZ, 0f);
        _uniforms.Gust = new float4((float)_gustX, (float)_gustZ, 0f, 0f);
        _uniforms.Before = new float4((float)(windX * dt), (float)(windZ * dt), (float)dt, 0f);

        const double Turn = Math.PI * 2.0;
        for (var s = 0; s < MostSpecies; s++)
        {
            var give = _give[s];
            if (give.Sway <= 0f && give.Flutter <= 0f)
                continue;
            // (A tree or bush sways slower the taller it is (as one over the root of its height, within reason); grass a little quicker as
            // it blows harder. Leaves flutter quicker the harder it blows.)
            var sway = give.Grass ? give.Sway * (1.0 + speed * 0.04) : give.Sway * Math.Clamp(Math.Sqrt(20.0 / _tall[s]), 0.6, 2.0);
            var flutter = give.Grass ? 1.2 + speed * 0.12 : 1.4 + speed * 0.10;
            // (Wrapped after SwayTurns turns, not one: the trees' sway is read at 0.71 and 1.7 times it too (plant_wind.glsl), which come
            // round whole only every hundred, and would jump at each wrap if it were every turn.)
            _sway[s] = (_sway[s] + Turn * sway * dt) % (Turn * SwayTurns);
            _flutter[s] = (_flutter[s] + Turn * flutter * dt) % Turn;
            _uniforms.Step[s * 4] = (float)(Turn * sway * dt);
            _uniforms.Step[s * 4 + 1] = (float)(Turn * flutter * dt);
            _uniforms.Phase[s * 4] = (float)_sway[s];
            _uniforms.Phase[s * 4 + 1] = (float)_flutter[s];
        }

        Pieces(wakes, origin, camera, now);
        var (day, hour) = Highball.Sim.Weather.Calendar();
        _uniforms.Year = new float4(day + hour / 24f, 0f, 0f, 0f);

        const VkPipelineStageFlags readers = VkPipelineStageFlags.VertexShaderBit;
        var reading = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.UniformReadBit, DstAccessMask = VkAccessFlags.TransferWriteBit };
        cmd.PipelineBarrier(readers, VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [reading], [], []);
        cmd.UpdateBuffer(_buffer.VkBuffer, ByteSize.Zero, MemoryMarshal.AsBytes(new ReadOnlySpan<Uniforms>(in _uniforms)));
        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.UniformReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, readers, VkDependencyFlags.None, [written], [], []);
    }

    /// The trains' pieces, nearest the camera first: each a lead (x, y, z relative to the camera; its speed) and a trail (x, y, z; how much
    /// of it's felt, plus 2 for a wake: a vehicle's from its trailing end to its leading one, a wake's from the last's trailing end back as
    /// far as it lasts). Faded out over the last of PieceReach and the last few of MostPieces, so none comes or goes at once.
    private void Pieces(IReadOnlyList<TrainWake> wakes, Tile origin, Camera camera, double now)
    {
        var (ox, oz) = (origin.I * (double)Tiles.Size + camera.X, -origin.J * (double)Tiles.Size + camera.Z);
        float3 Near((double X, double Y, double Z) p) => new((float)(p.X - ox), (float)(p.Y - camera.Y), (float)(p.Z - oz));
        var pieces = new List<(float Distance, float4 Lead, float4 Trail)>();
        foreach (var w in wakes)
        {
            var (lead, trail) = (Near(w.Lead), Near(w.Trail));
            var distance = MathF.Sqrt(trail.X * trail.X + trail.Z * trail.Z);
            if (distance > PieceReach)
                continue;
            var felt = Math.Clamp((PieceReach - distance) / 50f, 0f, 1f);
            pieces.Add((distance, new float4(lead, w.Speed), new float4(trail, felt)));
            if (w.Last)
            {
                var back = MathF.Min(w.Speed * TrainLeaves.WakeSeconds, TrainLeaves.WakeLongest);
                pieces.Add((distance, new float4(trail, w.Speed), new float4(trail - w.Going * back, 2f + felt)));
            }
        }

        pieces.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var count = Math.Min(pieces.Count, MostPieces);
        for (var k = 0; k < count; k++)
        {
            var (_, lead, trail) = pieces[k];
            // (The last few kept fading as more come nearer.)
            var rank = Math.Clamp((MostPieces - k) / 4f, 0f, 1f);
            var wake = trail.W >= 1.5f;
            trail = new float4(trail.X, trail.Y, trail.Z, (trail.W - (wake ? 2f : 0f)) * rank + (wake ? 2f : 0f));
            _uniforms.Pieces[k * 8] = lead.X;
            _uniforms.Pieces[k * 8 + 1] = lead.Y;
            _uniforms.Pieces[k * 8 + 2] = lead.Z;
            _uniforms.Pieces[k * 8 + 3] = lead.W;
            _uniforms.Pieces[k * 8 + 4] = trail.X;
            _uniforms.Pieces[k * 8 + 5] = trail.Y;
            _uniforms.Pieces[k * 8 + 6] = trail.Z;
            _uniforms.Pieces[k * 8 + 7] = trail.W;
        }

        _uniforms.Trains = new float4(count, (float)(now % 1000.0), 0f, 0f);
    }

    /// Bound at set 4, as plant_wind.glsl has it.
    public void Bind(CommandBuffer cmd, VkPipelineLayout layout) =>
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 4, [_set], []);

    public void Dispose()
    {
        var (buffer, pool) = (_buffer, _pool);
        Gpu.Defer(() =>
        {
            buffer.Dispose();
            Gpu.Device.DestroyDescriptorPool(pool, Gpu.Device.VkAllocator);
        });
    }
}
