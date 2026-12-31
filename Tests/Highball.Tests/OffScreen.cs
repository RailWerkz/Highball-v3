using System.Reflection;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.World;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// The world drawn as the game draws it, with no window: the GPU made ready without a surface, and each frame recorded, run and waited for,
/// its finished picture read back.
internal static unsafe class OffScreen
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const VkFormat Format = VkFormat.R8G8B8A8UNorm;

    private static object? Field(string name) => typeof(Gpu).GetField(name, Any)!.GetValue(null);
    private static void Set(string name, object value) => typeof(Gpu).GetProperty(name, Any)!.SetValue(null, value);
    private static object? Call(Type type, string name, params object[] with) => type.GetMethod(name, Any)!.Invoke(null, with);

    public static void Start(int2 size)
    {
        var gpu = typeof(Gpu);
        Call(gpu, "CreateInstance", Array.Empty<string>(), false);
        var device = Gpu.Instance.PhysicalDevices.OrderByDescending(d => d.GetProperties().DeviceType == VkPhysicalDeviceType.DiscreteGpu).First();
        Set("PhysicalDevice", device);
        Set("QueueFamily", device.FindQueueFamily(VkQueueFlags.GraphicsBit, VkQueueFlags.None));
        // (FSR frame generation asks which queues can present to the window, and there's none: its library not found meanwhile.)
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetTempPath());
        Call(gpu, "CreateDevice");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);
        var pool = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.TransientBit | VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = Gpu.QueueFamily };
        gpu.GetField("_oneShotPool", Any)!.SetValue(null, Gpu.Device.CreateCommandPool(in pool, Gpu.Device.VkAllocator));
        var frames = (Array)Field("_frames")!;
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = Activator.CreateInstance(frames.GetType().GetElementType()!, true)!;
            var info = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = Gpu.QueueFamily };
            var its = Gpu.Device.CreateCommandPool(in info, Gpu.Device.VkAllocator);
            frame.GetType().GetField("Pool")!.SetValue(frame, its);
            frame.GetType().GetField("Cmd")!.SetValue(frame, Gpu.Device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = its, Level = VkCommandBufferLevel.Primary }));
            frame.GetType().GetField("Fence")!.SetValue(frame, Gpu.Device.CreateFence(VkFenceCreateFlags.SignaledBit, Gpu.Device.VkAllocator));
            frames.SetValue(frame, i);
        }

        Set("SwapchainFormat", Format);
        Set("PresentPass", Gpu.CreatePresentPass(Format));
        Set("Extent", size);
        Call(typeof(GpuTimers), "Init");
        AntiAliasing.Apply();
    }

    /// How big the last picture was (a wide one's made smaller).
    public static int2 PictureSize { get; private set; }

    /// A frame of the world; its picture (RGBA8), if wanted; what else is to be recorded after the world.
    public static byte[]? Frame(WorldRenderer renderer, Camera camera, Terrain terrain, int2 size, bool picture, Action<CommandBuffer>? after = null)
    {
        Time.Tick();
        var index = (int)Field("_frame")!;
        var frame = ((Array)Field("_frames")!).GetValue(index)!;
        var (cmd, fence) = ((CommandBuffer)frame.GetType().GetField("Cmd")!.GetValue(frame)!, (VkFence)frame.GetType().GetField("Fence")!.GetValue(frame)!);
        Gpu.Device.ResetFences([fence]);
        cmd.Reset(VkCommandBufferResetFlags.None);
        cmd.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        Call(typeof(GpuTimers), "BeginFrame", cmd, index);
        Call(typeof(Buffers), "FlushUploads", cmd);
        renderer.Render(cmd, size, camera, terrain, false);
        var saved = new WorldPicture();
        if (picture)
        {
            saved.Want();
            saved.Record(cmd, renderer, size);
        }

        after?.Invoke(cmd);

        cmd.End();
        var handle = cmd.Handle;
        var submit = new VkSubmitInfo { CommandBufferCount = 1, CommandBuffers = &handle };
        Gpu.Queue.Submit([submit], fence);
        Gpu.Device.WaitForFence(fence, -1);
        // (Done with, so all let go of is let go now.)
        byte[]? pixels = null;
        if (picture)
        {
            Peek.Set(saved, "_frames", Gpu.FramesInFlight + 1);
            var taken = saved.Take()!.Value;
            (pixels, PictureSize) = (taken.Pixels, taken.Size);
        }

        Call(typeof(Gpu), "RunDeferred");
        typeof(Gpu).GetField("_frameNumber", Any)!.SetValue(null, (long)Field("_frameNumber")! + 1);
        typeof(Gpu).GetField("_frame", Any)!.SetValue(null, (index + 1) % Gpu.FramesInFlight);
        return pixels;
    }

    /// What the GPU timed since last asked (milliseconds), by its pass.
    public static List<(object Owner, float Milliseconds)> Timed()
    {
        var finished = (List<(object, float)>)typeof(GpuTimers).GetField("Finished", Any)!.GetValue(null)!;
        List<(object, float)> taken = [.. finished];
        finished.Clear();
        return taken;
    }
}
