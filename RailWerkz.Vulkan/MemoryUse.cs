using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Brutal;
using Brutal.Pointers;
using Brutal.VulkanApi.Vma;

namespace RailWerkz.Vulkan;

/// What the game's own allocations of the GPU's memory are for: each marked, as it's made, with a number for its name (its buffer's or
/// image's), and all of them added up by name when asked (Read).
public static unsafe class MemoryUse
{
    private static readonly ConcurrentDictionary<string, int> Numbers = new();
    private static readonly ConcurrentDictionary<int, string> Names = new();
    private static readonly Lock Gate = new();

    /// How much memory a name's allocations take, and how many there are.
    public readonly record struct Part(string Name, long Bytes, int Count);

    /// What's in use, by name; how much is held from the driver in all; and how much of that nothing's using (bytes).
    public sealed record Report(Part[] Parts, long Held, long Unused);

    /// Marks an allocation with its name. (Its number is kept as the allocation's user data, which the allocator prints without following:
    /// a name of its own would be freed as the allocation is, under a report being written on another thread.)
    internal static void Mark(VmaAllocator allocator, nint allocation, string name)
    {
        var number = Numbers.GetOrAdd(name, static n =>
        {
            lock (Names)
            {
                var next = Names.Count + 1;
                Names[next] = n;
                return next;
            }
        });
        allocator.SetAllocationUserData(new VmaAllocation(allocation), new Ptr((void*)number));
    }

    /// Everything allocated on the GPU's own memory, added up by name (on any thread: not the main one, as there can be tens of
    /// thousands); null once the GPU's let go.
    public static Report? Read()
    {
        lock (Gate)
        {
            if (Gpu.Allocator is not { } allocator)
                return null;
            allocator.BuildStatsString(out var text, new Bool32(true));
            var bytes = System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text);
            try
            {
                return Added(bytes);
            }
            finally
            {
                allocator.FreeStatsString(bytes);
            }
        }
    }

    /// Runs what lets the allocator go, once no report's being written from it.
    internal static void Ending(Action end)
    {
        lock (Gate)
            end();
    }

    private static Report Added(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;

        // (The memory types on the GPU's own heaps.)
        var own = new HashSet<string>();
        foreach (var heap in root.GetProperty("MemoryInfo").EnumerateObject())
            if (heap.Value.GetProperty("Flags").EnumerateArray().Any(f => f.GetString() == "DEVICE_LOCAL"))
                foreach (var type in heap.Value.GetProperty("MemoryPools").EnumerateObject())
                    own.Add(type.Name);

        var parts = new Dictionary<int, (long Bytes, int Count)>();
        var (held, used) = (0L, 0L);
        void Add(JsonElement allocation)
        {
            var size = allocation.GetProperty("Size").GetInt64();
            var number = allocation.TryGetProperty("CustomData", out var data) && data.GetString() is { } written
                && int.TryParse(written.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? written.AsSpan(2) : written, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : 0;
            var (had, count) = parts.GetValueOrDefault(number);
            parts[number] = (had + size, count + 1);
            used += size;
        }

        foreach (var pool in root.GetProperty("DefaultPools").EnumerateObject())
        {
            if (!own.Contains(pool.Name))
                continue;
            foreach (var block in pool.Value.GetProperty("Blocks").EnumerateObject())
            {
                held += block.Value.GetProperty("TotalBytes").GetInt64();
                foreach (var piece in block.Value.GetProperty("Suballocations").EnumerateArray())
                    if (piece.GetProperty("Type").GetString() != "FREE")
                        Add(piece);
            }

            foreach (var alone in pool.Value.GetProperty("DedicatedAllocations").EnumerateArray())
            {
                held += alone.GetProperty("Size").GetInt64();
                Add(alone);
            }
        }

        return new Report([.. parts.Select(p => new Part(Names.GetValueOrDefault(p.Key, ""), p.Value.Bytes, p.Value.Count))], held, held - used);
    }
}
