using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The light inside the buildings' rooms (IndoorRooms), worked out ahead with their models (Tools/Buildings/light_bake.py): a grid of probes
/// a room, each with what daylight gets in to it by the open doors and what of the lamps' light bounces to it, and which way they come from.
/// Copied up once a model, however many times it's stood up, the first time it's among the nearest; read by indoor.glsl.
public sealed unsafe class IndoorLight : IDisposable
{
    /// A room's probes: how many across, up and along, the first's and the last's places in the building's axes; and theirs, WordsEach
    /// words each, till they're copied up, then where they are (its first's; -1: not yet).
    public sealed record Grid(int Across, int Up, int Along, float3 First, float3 Last)
    {
        public uint[]? Words;
        public int At = -1;
        public bool Wanted;
    }

    private const int WordsEach = 5, Version = 1;

    /// The most words held (16 MB: some forty models), and the most copied up in a frame.
    private const int Most = 4 << 20, MostAFrame = 1 << 18;

    private readonly List<Grid> _wanted = [];
    private int _used;

    public BufferEx Buffer { get; } = Buffers.Create(Most * 4L, VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferGpu, "indoor.light");
    public static ByteSize Bytes => ByteSize.Of(Most * 4L);

    /// The rooms' grids of a model, from the file beside it (rw_x.light beside rw_x.glb), in the rooms' order; none where there's none.
    public static List<Grid> Read(string model)
    {
        var grids = new List<Grid>();
        var path = Path.ChangeExtension(model, ".light");
        if (!File.Exists(path))
            return grids;
        using var file = new BinaryReader(File.OpenRead(path));
        if (!file.ReadBytes(4).AsSpan().SequenceEqual("RWLT"u8) || file.ReadInt32() != Version)
            throw new InvalidDataException($"{Path.GetFileName(path)} isn't light this reads: bake it again");
        float3 Place() => new(file.ReadSingle(), file.ReadSingle(), file.ReadSingle());
        var rooms = file.ReadInt32();
        for (var n = 0; n < rooms; n++)
            grids.Add(new Grid(file.ReadInt32(), file.ReadInt32(), file.ReadInt32(), Place(), Place()));
        foreach (var grid in grids)
            grid.Words = MemoryMarshal.Cast<byte, uint>(file.ReadBytes(grid.Across * grid.Up * grid.Along * WordsEach * 4)).ToArray();
        return grids;
    }

    /// A grid to be copied up, if it isn't yet.
    public void Want(Grid grid)
    {
        if (grid.Wanted || grid.Words is null)
            return;
        grid.Wanted = true;
        if (_used + grid.Words.Length > Most)
        {
            Log.Warn("Buildings: no room for more rooms' light");
            return;
        }

        _used += grid.Words.Length;
        _wanted.Add(grid);
    }

    private int _next;

    /// Those wanted copied up, some a frame; outside any render pass, before anything's drawn by them.
    public void Upload(CommandBuffer cmd)
    {
        if (_wanted.Count == 0)
            return;
        var copied = 0;
        while (_wanted.Count > 0 && copied < MostAFrame)
        {
            var grid = _wanted[0];
            var words = grid.Words!;
            var bytes = MemoryMarshal.AsBytes(words.AsSpan());
            for (var o = 0; o < bytes.Length; o += 65536)
                cmd.UpdateBuffer(Buffer.VkBuffer, ByteSize.Of(_next * 4L + o), bytes.Slice(o, Math.Min(65536, bytes.Length - o)));
            (grid.At, grid.Words) = (_next, null);
            _next += words.Length;
            copied += words.Length;
            _wanted.RemoveAt(0);
        }

        var written = new VkMemoryBarrier { SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = VkAccessFlags.ShaderReadBit };
        cmd.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit, VkDependencyFlags.None, [written], [], []);
    }

    public void Dispose()
    {
        var buffer = Buffer;
        Gpu.Defer(buffer.Dispose);
    }
}
