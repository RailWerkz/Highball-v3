using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RailWerkz.Core.Logging;
using static RailWerkz.Vulkan.FidelityFx;

namespace RailWerkz.Vulkan;

/// AMD FSR frame generation (Vendor/FidelityFX: amd_fidelityfx_framegeneration_vk.dll, through the loader: FidelityFx), for GPUs DLSS
/// Frame Generation can't run on: its swapchain takes the place of ours (Gpu makes it here and goes through its own create, acquire and
/// present: Functions), and a frame generation context made for it. Each frame the world's depth and motion go to the context in our
/// command buffer (Prepare), then it's told whether to generate and the picture without the interface (Configure, before the frame's
/// presented); the swapchain then has the frame made between each two drawn when it presents, on queues of its own (Gpu finds them as
/// it makes the device: Queues). Without the file, a GPU it has no version for, or the queues, it isn't offered.
public static unsafe class FsrFrameGeneration
{
    private const ulong CreateSwapchain = 0x00040001, SwapchainFunctions = 0x00040005, WaitForPresents = 0x00040007, SwapchainVersion = 0x0004000a;
    private const ulong CreateGeneration = 0x00020001, ConfigureGeneration = 0x00020002, CreateHudless = 0x00020009, PrepareV2 = 0x0002000c,
        CreateGenerationVersion = 0x0002000e;
    private const uint SwapchainApiVersion = 4u << 22, GenerationApiVersion = (4u << 22) | 2u;

    // FfxApiCreateContextFramegenerationFlags: depth runs 1 near to 0 at infinity.
    private const uint Flags = 1 << 3 | 1 << 4;

    private static bool? _available;
    private static VkQueueInfo _present, _acquire;

    private static nint _swapchainContext, _generation;
    private static nint* _generationSlot;
    private static SwapchainFunctionsVk _functions;
    private static VkSwapchainKHR _swapchain;
    private static (int2 Size, uint Format) _madeFor;
    private static ulong _frameId;
    private static (ulong Presents, ulong Frame) _counted;
    private static int _presented;

    /// Whether the file's beside the game (Gpu then finds the queues its swapchain needs).
    public static bool Installed => File.Exists(Path.Combine(AppContext.BaseDirectory, "amd_fidelityfx_framegeneration_vk.dll"));

    /// Whether FSR frame generation can run here: the file, the queues, and a version of it and its swapchain for this GPU (asked once;
    /// no longer, if its swapchain couldn't be made).
    public static bool Available => _available ??= Probe();

    /// Whether frames are being generated this frame (set by FrameGeneration).
    public static bool Generating { get; set; }

    /// Whether its swapchain is the one up (Gpu's).
    public static bool Presenting => _swapchainContext != 0;

    private static bool Probe()
    {
        if (!Installed || _present.Queue == 0)
            return false;
        if (FidelityFx.Has(CreateSwapchain) && FidelityFx.Has(CreateGeneration))
            return true;
        Log.Info("FSR frame generation: none for this GPU");
        return false;
    }

    /// The swapchain's present queue (one that can present, besides ours) and its image-acquire queue (any), from the device made.
    public static void Queues((VkQueue Queue, int Family) present, (VkQueue Queue, int Family) acquire)
    {
        _present = new VkQueueInfo { Queue = present.Queue.VkHandle, Family = (uint)present.Family };
        _acquire = new VkQueueInfo { Queue = acquire.Queue.VkHandle, Family = (uint)acquire.Family };
    }

    /// Makes its swapchain from info (or, once made, makes it again in place, as for a new size or VSync), and the frame generation
    /// context for its size. The handle's the swapchain's for Functions. With the GPU idle. Whether it could: if not, nothing of it's
    /// left, and it's no longer offered.
    public static bool Make(VkSwapchainCreateInfoKHR info, out VkSwapchainKHR swapchain)
    {
        var device = Gpu.Device.Handle.VkHandle;
        info.OldSwapchain = default;
        swapchain = _swapchain;
        if (_swapchainContext != 0)
        {
            var handle = _swapchain;
            var remade = _functions.CreateSwapchain(device, &info, null, &handle, (void*)_swapchain.VkHandle);
            if (remade == VkResult.Success)
                return MakeGeneration(info);
            Log.Warn($"FSR frame generation: swapchain couldn't be made again ({remade}); off");
            Release();
            _available = false;
            return false;
        }

        VkSwapchainKHR made = default;
        var version = new VersionDesc { Header = new Header { Type = SwapchainVersion }, Version = SwapchainApiVersion };
        var create = new CreateSwapchainVk
        {
            Header = new Header { Type = CreateSwapchain, Next = &version.Header },
            PhysicalDevice = Gpu.PhysicalDevice.Handle.VkHandle,
            Device = device,
            Swapchain = &made,
            CreateInfo = info,
            GameQueue = new VkQueueInfo { Queue = Gpu.Queue.Handle.VkHandle, Family = (uint)Gpu.QueueFamily },
            PresentQueue = _present,
            ImageAcquireQueue = _acquire,
        };
        nint context;
        var result = Create(&context, &create.Header, null);
        if (result != 0)
        {
            Log.Warn($"FSR frame generation: no swapchain (result {result}); off");
            _available = false;
            return false;
        }

        _swapchainContext = context;
        var functions = new SwapchainFunctionsVk { Header = new Header { Type = SwapchainFunctions } };
        if (Query(&context, &functions.Header) != 0)
        {
            Log.Warn("FSR frame generation: its swapchain's calls weren't given; off");
            Destroy(&context, null);
            _swapchainContext = 0;
            _available = false;
            return false;
        }

        (_functions, _swapchain, swapchain) = (functions, made, made);
        Log.Info("FSR frame generation: swapchain made");
        return MakeGeneration(info);
    }

    /// The frame generation context for the swapchain's size and format (made again when they change).
    private static bool MakeGeneration(VkSwapchainCreateInfoKHR info)
    {
        var size = new int2(info.ImageExtent.Width, info.ImageExtent.Height);
        var format = FidelityFx.Format(info.ImageFormat);
        if (_generation != 0 && _madeFor == (size, format))
            return true;
        ReleaseGeneration();
        if (format == FormatUnknown)
        {
            Log.Warn($"FSR frame generation: can't take the swapchain's format ({info.ImageFormat}); off");
            Release();
            _available = false;
            return false;
        }

        var backend = new BackendVk { Header = new Header { Type = CreateBackendVk }, Device = DeviceContext() };
        var hudless = new HudlessDesc { Header = new Header { Type = CreateHudless, Next = &backend.Header }, Format = format };
        var version = new VersionDesc { Header = new Header { Type = CreateGenerationVersion, Next = &hudless.Header }, Version = GenerationApiVersion };
        var create = new CreateGenerationDesc
        {
            Header = new Header { Type = CreateGeneration, Next = &version.Header },
            Flags = Flags,
            DisplaySize = new Size { Width = (uint)size.X, Height = (uint)size.Y },
            MaxRenderSize = new Size { Width = (uint)size.X, Height = (uint)size.Y },
            BackBufferFormat = format,
        };
        nint context;
        var result = Create(&context, &create.Header, null);
        if (result != 0)
        {
            Log.Warn($"FSR frame generation: no context (result {result}); off");
            Release();
            _available = false;
            return false;
        }

        if (_generationSlot == null)
            _generationSlot = (nint*)NativeMemory.Alloc((nuint)sizeof(nint));
        (_generation, *_generationSlot, _madeFor) = (context, context, (size, format));
        Log.Info($"FSR frame generation: ready at {size.X}x{size.Y}");
        return true;
    }

    /// Its swapchain's own calls, while it's up.
    public static ref readonly SwapchainFunctionsVk Functions => ref _functions;

    /// Gives the frame's world to frame generation: depth (passed in shader-read layout and given back as the world left it) and motion
    /// (General: a share of the picture to where each pixel was), the world's size, its jitter (pixels), the frame's time and whether
    /// what came before is to be forgotten, and the camera. Outside any render pass; before Configure. Only while generating.
    public static void Prepare(CommandBuffer cmd, VkImage depth, VkImage motion, int2 size, float2 jitter, float frameMilliseconds, bool reset,
        float near, float fieldOfView, float3 position, float3 up, float3 right, float3 forward)
    {
        if (!Generating || _generation == 0)
            return;
        var depthRange = Subresources.Full(VkImageAspectFlags.DepthBit);
        Gpu.Barrier(cmd, depth, depthRange, VkImageLayout.DepthStencilReadOnlyOptimal, VkImageLayout.ShaderReadOnlyOptimal,
            VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.LateFragmentTestsBit, VkPipelineStageFlags.ComputeShaderBit,
            VkAccessFlags.DepthStencilAttachmentWriteBit, VkAccessFlags.ShaderReadBit);

        var prepare = new PrepareDesc
        {
            Header = new Header { Type = PrepareV2 },
            FrameId = _frameId,
            CommandList = cmd.Handle.VkHandle,
            RenderSize = new Size { Width = (uint)size.X, Height = (uint)size.Y },
            JitterOffset = jitter,
            MotionVectorScale = new float2(size.X, size.Y),
            FrameTimeDelta = frameMilliseconds,
            Reset = (byte)(reset ? 1 : 0),
            CameraNear = near,
            CameraFar = float.MaxValue,
            CameraFovAngleVertical = fieldOfView,
            ViewSpaceToMetersFactor = 1f,
            Depth = Resource(depth.VkHandle, size, FormatR32F, UsageDepth, StateRead),
            MotionVectors = Resource(motion.VkHandle, size, FormatRgba16F, UsageUav, StateUav),
            CameraPosition = position,
            CameraUp = up,
            CameraRight = right,
            CameraForward = forward,
        };
        var context = _generation;
        var result = Dispatch(&context, &prepare.Header);

        Gpu.Barrier(cmd, depth, depthRange, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.DepthStencilReadOnlyOptimal,
            VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit,
            VkAccessFlags.ShaderReadBit, VkAccessFlags.ShaderReadBit);
        if (result != 0)
            Log.Warn($"FSR frame generation: prepare failed (result {result})");
    }

    /// Tells frame generation whether to generate this frame and, when it does, the picture without the interface (drawn this frame,
    /// read as a texture: the interface in the picture presented is what differs from it). Once a frame, before it's presented, while
    /// its swapchain's up.
    public static void Configure(Streamline.Image? hudless)
    {
        if (_generation == 0)
            return;
        var on = Generating && hudless is not null;
        var configure = new ConfigureDesc
        {
            Header = new Header { Type = ConfigureGeneration },
            Swapchain = _swapchain.VkHandle,
            GenerationCallback = &Generate,
            GenerationCallbackContext = _generationSlot,
            Enabled = (byte)(on ? 1 : 0),
            HudlessColor = on && hudless is { } h ? Resource(h.Handle.VkHandle, new int2(h.Width, h.Height), FidelityFx.Format(h.Format), UsageReadOnly, StateRead) : default,
            GenerationRect = new Rect { Width = _madeFor.Size.X, Height = _madeFor.Size.Y },
            FrameId = _frameId,
        };
        var context = _generation;
        var result = FidelityFx.Configure(&context, &configure.Header);
        if (result != 0)
            Log.Warn($"FSR frame generation: configure failed (result {result})");
        _frameId++;

        // (How many frames each drawn's presented as, counted over half a second's worth.)
        var presents = _functions.GetLastPresentCount(_swapchain);
        if (!on)
            (_counted, _presented) = ((presents, _frameId), 0);
        else if (_frameId - _counted.Frame >= 30)
            (_presented, _counted) = ((int)MathF.Round((float)(presents - _counted.Presents) / (_frameId - _counted.Frame)), (presents, _frameId));
    }

    /// How many frames each frame drawn is presented as (itself and those made after it: 2 making one), while generating; else none.
    public static int Presented() => Generating ? _presented : 0;

    /// The swapchain's call for the frame made between two drawn, as it presents (on our thread): the context's dispatch.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Generate(Header* dispatch, void* context) => Dispatch((nint*)context, dispatch);

    /// Lets the frame generation context go, its swapchain's presents done first.
    private static void ReleaseGeneration()
    {
        if (_generation == 0)
            return;
        WaitPresents();
        var context = _generation;
        Destroy(&context, null);
        _generation = 0;
    }

    private static void WaitPresents()
    {
        if (_swapchainContext == 0)
            return;
        var wait = new Header { Type = WaitForPresents };
        var context = _swapchainContext;
        Dispatch(&context, &wait);
    }

    /// Lets the context and its swapchain go (the handle Make gave no longer to be used). With the GPU idle.
    public static void Release()
    {
        if (_swapchainContext == 0)
            return;
        ReleaseGeneration();
        WaitPresents();
        var context = _swapchainContext;
        Destroy(&context, null);
        _swapchainContext = 0;
        if (_functions.DestroySwapchain != null && !_swapchain.IsNull())
            _functions.DestroySwapchain(Gpu.Device.Handle.VkHandle, _swapchain, null, null);
        (_swapchain, _functions, _presented) = (default, default, 0);
    }

    // ---- FSR frame generation's structures (ffx_framegeneration.h, ffx_api_framegeneration_vk.h), field for field ----

    [StructLayout(LayoutKind.Sequential)]
    private struct VkQueueInfo
    {
        public nint Queue;
        public uint Family;
        public nint SubmitFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VersionDesc
    {
        public Header Header;
        public uint Version;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CreateSwapchainVk
    {
        public Header Header;
        public nint PhysicalDevice;
        public nint Device;
        public VkSwapchainKHR* Swapchain;
        public nint Allocator;
        public VkSwapchainCreateInfoKHR CreateInfo;
        public VkQueueInfo GameQueue;
        public VkQueueInfo AsyncComputeQueue;
        public VkQueueInfo PresentQueue;
        public VkQueueInfo ImageAcquireQueue;
    }

    /// ffxQueryDescSwapchainReplacementFunctionsVK: the swapchain's replacements for Vulkan's own calls.
    [StructLayout(LayoutKind.Sequential)]
    public struct SwapchainFunctionsVk
    {
        public Header Header;
        public delegate* unmanaged<nint, VkSwapchainCreateInfoKHR*, void*, VkSwapchainKHR*, void*, VkResult> CreateSwapchain;
        public delegate* unmanaged<nint, VkSwapchainKHR, void*, void*, void> DestroySwapchain;
        public delegate* unmanaged<nint, VkSwapchainKHR, uint*, VkImage*, VkResult> GetSwapchainImages;
        public delegate* unmanaged<nint, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult> AcquireNextImage;
        public delegate* unmanaged<nint, VkPresentInfoKHR*, VkResult> QueuePresent;
        public nint SetHdrMetadata;
        public delegate* unmanaged<VkSwapchainKHR, ulong> GetLastPresentCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HudlessDesc
    {
        public Header Header;
        public uint Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CreateGenerationDesc
    {
        public Header Header;
        public uint Flags;
        public Size DisplaySize;
        public Size MaxRenderSize;
        public uint BackBufferFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ConfigureDesc
    {
        public Header Header;
        public nint Swapchain;
        public nint PresentCallback;
        public void* PresentCallbackContext;
        public delegate* unmanaged[Cdecl]<Header*, void*, uint> GenerationCallback;
        public void* GenerationCallbackContext;
        public byte Enabled;
        public byte AllowAsyncWorkloads;
        public ApiResource HudlessColor;
        public uint Flags;
        public byte OnlyPresentGenerated;
        public Rect GenerationRect;
        public ulong FrameId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrepareDesc
    {
        public Header Header;
        public ulong FrameId;
        public uint Flags;
        public nint CommandList;
        public Size RenderSize;
        public float2 JitterOffset;
        public float2 MotionVectorScale;
        public float FrameTimeDelta;
        public byte Reset;
        public float CameraNear;
        public float CameraFar;
        public float CameraFovAngleVertical;
        public float ViewSpaceToMetersFactor;
        public ApiResource Depth;
        public ApiResource MotionVectors;
        public float3 CameraPosition;
        public float3 CameraUp;
        public float3 CameraRight;
        public float3 CameraForward;
    }
}
