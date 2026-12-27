using System.Reflection;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// What the VRAM card's told (MemoryUse), on the GPU itself but with no window: buffers and images of known names and sizes made and let
/// go, on one thread while it's read on another, and what it says of them.
public static class VramReport
{
    public const string Name = "vram-report";

    public static int Check()
    {
        var run = new Run(Name);
        BareGpu();

        BufferEx Make(long size, string name) => Buffers.Create(size, VkBufferUsageFlags.StorageBufferBit, MemoryPreference.PreferGpu, name);
        const long mb = 1 << 20;
        var paint = Make(40 * mb, "terrain.cover.paint");
        var meshes = Enumerable.Range(0, 20000).Select(_ => Make(4096, "track.mesh")).ToList();
        var shadows = new ShadowMap(1024, 8);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var report = MemoryUse.Read()!;
        var took = watch.ElapsedMilliseconds;
        MemoryUse.Part Of(string name) => report.Parts.FirstOrDefault(p => p.Name == name);
        run.Check(Of("terrain.cover.paint").Bytes == 40 * mb, $"paint: {Of("terrain.cover.paint").Bytes / mb} MB of 40");
        run.Check(Of("track.mesh") is { Count: 20000, Bytes: >= 20000 * 4096L }, $"meshes: {Of("track.mesh").Count} of 20000, {Of("track.mesh").Bytes / mb} MB");
        run.Check(Of("world.shadows").Bytes >= 32 * mb, $"shadow map: {Of("world.shadows").Bytes / mb} MB (1024 x 1024 x 8 x 4 bytes: 32)");
        run.Check(report.Parts.All(p => p.Name.Length > 0), $"nothing without a name: {string.Join(", ", report.Parts.Select(p => p.Name))}");
        var (total, _) = Gpu.VideoMemory();
        run.Check(total >= report.Held && report.Held > report.Unused, $"held {report.Held / mb} MB, {report.Unused / mb} MB of it unused; the driver says {total / mb} MB; read in {took} ms");

        // (Made and let go as fast as they come while it's read over and over.)
        var reads = 0;
        var churning = true;
        var reading = Task.Run(() =>
        {
            while (Volatile.Read(ref churning))
            {
                _ = MemoryUse.Read()!;
                reads++;
            }
        });
        var slowest = 0.0;
        watch.Restart();
        while (watch.Elapsed.TotalSeconds < 5)
        {
            var from = watch.Elapsed;
            Make(8192, "vehicles.mesh").Dispose();
            slowest = Math.Max(slowest, (watch.Elapsed - from).TotalMilliseconds);
        }

        Volatile.Write(ref churning, false);
        reading.Wait();
        run.Check(reads > 0, $"read {reads} times while buffers were made and let go; the slowest of those {slowest:0.0} ms");
        report = MemoryUse.Read()!;
        run.Check(Of("vehicles.mesh").Count == 0, "those let go are gone from it");
        meshes.ForEach(m => m.Dispose());
        paint.Dispose();
        shadows.Dispose();
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// The GPU ready to make buffers and images on, with no window (and nothing to draw or copy with).
    internal static void BareGpu()
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var gpu = typeof(Gpu);
        gpu.GetMethod("CreateInstance", any)!.Invoke(null, [Array.Empty<string>(), false]);
        var device = Gpu.Instance.PhysicalDevices.OrderByDescending(d => d.GetProperties().DeviceType == VkPhysicalDeviceType.DiscreteGpu).First();
        gpu.GetProperty("PhysicalDevice", any)!.SetValue(null, device);
        gpu.GetProperty("QueueFamily", any)!.SetValue(null, device.FindQueueFamily(VkQueueFlags.GraphicsBit, VkQueueFlags.None));
        // (The device made bare: the game's own asks which queues can present to its window, and there's none.)
        unsafe
        {
            var one = 1f;
            var queues = new VkDeviceQueueCreateInfo { QueueFamilyIndex = Gpu.QueueFamily, QueueCount = 1, QueuePriorities = &one };
            gpu.GetProperty("Device", any)!.SetValue(null, device.CreateDevice(new DeviceEx.CreateInfo
            {
                Extensions = ["VK_EXT_memory_budget"],
                QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(ref queues),
            }));
        }

        gpu.GetProperty("Allocator", any)!.SetValue(null, Gpu.Device.CreateVmaAllocator(new VmaAllocatorCreateInfo
        {
            Flags = VmaAllocatorCreateFlags.ExtMemoryBudgetBit, PhysicalDevice = device.Handle, Device = Gpu.Device.Handle,
            VulkanApiVersion = (1 << 22) | (3 << 12),
        }));
    }
}
