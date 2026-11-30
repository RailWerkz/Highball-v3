using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// AMD FSR (Vendor/FidelityFX: amd_fidelityfx_loader_vk.dll, which picks the newest FSR amd_fidelityfx_upscaler_vk.dll has for this
/// GPU), through FidelityFX's C interface: a context made for the world's and the picture's sizes, and each frame one dispatch that
/// builds the full-size picture from the world's colour, depth, motion and what's not to be trusted. Recorded into our command buffer;
/// it binds its own pipelines, so whatever comes after binds its own again.
public sealed unsafe class Fsr : IDisposable
{
    private const ulong CreateUpscale = 0x00010000, DispatchUpscale = 0x00010001, CreateUpscaleVersion = 0x0001000b, QueryVersions = 4;
    private const ulong CreateBackendVk = 0x01000003;
    private const uint UpscalerVersion = (4u << 22) | (1u << 12) | 2u;

    // FfxApiSurfaceFormat, FfxApiResourceUsage, FfxApiResourceState.
    private const uint FormatRgba16F = 4, FormatR32F = 28;
    private const uint UsageReadOnly = 0, UsageUav = 1 << 1, UsageDepth = 1 << 2;
    private const uint StateUav = 1 << 1, StateRead = 1 << 2 | 1 << 3;

    // FfxApiCreateContextUpscaleFlags: the colour's HDR, depth runs 1 near to 0 at infinity, and FSR measures its own exposure.
    private const uint Flags = 1 << 0 | 1 << 3 | 1 << 4 | 1 << 5;

    private static nint _library;
    private static delegate* unmanaged<nint*, Header*, void*, uint> _create;
    private static delegate* unmanaged<nint*, void*, uint> _destroy;
    private static delegate* unmanaged<nint*, Header*, uint> _query;
    private static delegate* unmanaged<nint*, Header*, uint> _dispatch;
    private static bool? _available;

    private nint _context;
    private (int2 Render, int2 Output) _madeFor;

    /// Whether FSR runs here: its files are beside the game and they have an FSR for this GPU (asked once).
    public static bool Available => _available ??= Probe();

    private static bool Probe()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "amd_fidelityfx_loader_vk.dll");
        if (!File.Exists(path))
            return false;
        try
        {
            _library = NativeLibrary.Load(path);
            _create = (delegate* unmanaged<nint*, Header*, void*, uint>)NativeLibrary.GetExport(_library, "ffxCreateContext");
            _destroy = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(_library, "ffxDestroyContext");
            _query = (delegate* unmanaged<nint*, Header*, uint>)NativeLibrary.GetExport(_library, "ffxQuery");
            _dispatch = (delegate* unmanaged<nint*, Header*, uint>)NativeLibrary.GetExport(_library, "ffxDispatch");
        }
        catch (Exception e)
        {
            Log.Warn($"FSR: couldn't load ({e.Message})");
            return false;
        }

        var device = DeviceContext();
        ulong count = 0;
        var query = new GetVersions { Header = new Header { Type = QueryVersions }, CreateDescType = CreateUpscale, Device = &device, OutputCount = &count };
        var result = _query(null, &query.Header);
        if (result != 0 || count == 0)
        {
            Log.Info($"FSR: none for this GPU (result {result})");
            return false;
        }

        return true;
    }

    private static DeviceContextVk DeviceContext() => new()
    {
        Device = Gpu.Device.Handle.VkHandle,
        PhysicalDevice = Gpu.PhysicalDevice.Handle.VkHandle,
        GetDeviceProcAddr = NativeLibrary.GetExport(NativeLibrary.Load("vulkan-1.dll"), "vkGetDeviceProcAddr"),
    };

    /// A context for these sizes (made again when they change; the GPU idle, as it is when the world's images are remade).
    private bool Make(int2 render, int2 output)
    {
        if (_context != 0 && _madeFor == (render, output))
            return true;
        Release();
        var device = DeviceContext();
        var backend = new BackendVk { Header = new Header { Type = CreateBackendVk }, Device = device };
        var version = new UpscaleVersion { Header = new Header { Type = CreateUpscaleVersion, Next = &backend.Header }, Version = UpscalerVersion };
        var create = new CreateContext
        {
            Header = new Header { Type = CreateUpscale, Next = &version.Header },
            Flags = Flags,
            MaxRenderSize = new Size { Width = (uint)render.X, Height = (uint)render.Y },
            MaxUpscaleSize = new Size { Width = (uint)output.X, Height = (uint)output.Y },
        };
        nint context;
        var result = _create(&context, &create.Header, null);
        if (result != 0)
        {
            Log.Warn($"FSR: no context (result {result}); TAA instead");
            _available = false;
            return false;
        }

        (_context, _madeFor) = (context, (render, output));
        return true;
    }

    /// Builds output (the picture's size, General) from the world's colour, depth (passed to FSR in shader-read layout and given back
    /// as the world left it), motion (General: a share of the picture to where each pixel was) and reactive (General: 1 where
    /// history's not to be trusted). jitter: in pixels, as FSR takes it. Outside any render pass. Whether it ran.
    public bool Run(CommandBuffer cmd, RenderTarget target, StorageImage motion, StorageImage reactive, StorageImage output, float2 jitter,
        float frameMilliseconds, bool reset, Camera camera)
    {
        var render = target.Size;
        var size = new int2(output.Width, output.Height);
        if (!Make(render, size))
            return false;

        var depthRange = Subresources.Full(VkImageAspectFlags.DepthBit);
        Gpu.Barrier(cmd, target.DepthImage, depthRange, VkImageLayout.DepthStencilReadOnlyOptimal, VkImageLayout.ShaderReadOnlyOptimal,
            VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.LateFragmentTestsBit, VkPipelineStageFlags.ComputeShaderBit,
            VkAccessFlags.DepthStencilAttachmentWriteBit, VkAccessFlags.ShaderReadBit);

        var dispatch = new DispatchUpscaleDesc
        {
            Header = new Header { Type = DispatchUpscale },
            CommandList = cmd.Handle.VkHandle,
            Color = Resource(target.ColorImage.VkHandle, render, FormatRgba16F, UsageReadOnly, StateRead),
            Depth = Resource(target.DepthImage.VkHandle, render, FormatR32F, UsageDepth, StateRead),
            MotionVectors = Resource(motion.VkImage.VkHandle, render, FormatRgba16F, UsageUav, StateUav),
            Reactive = Resource(reactive.VkImage.VkHandle, render, FormatR32F, UsageUav, StateUav),
            Output = Resource(output.VkImage.VkHandle, size, FormatRgba16F, UsageUav, StateUav),
            JitterOffset = jitter,
            MotionVectorScale = new float2(render.X, render.Y),
            RenderSize = new Size { Width = (uint)render.X, Height = (uint)render.Y },
            UpscaleSize = new Size { Width = (uint)size.X, Height = (uint)size.Y },
            FrameTimeDelta = frameMilliseconds,
            PreExposure = 1f,
            Reset = (byte)(reset ? 1 : 0),
            CameraNear = camera.Near,
            CameraFar = float.MaxValue,
            CameraFovAngleVertical = camera.FieldOfView,
            ViewSpaceToMetersFactor = 1f,
        };
        var context = _context;
        var result = _dispatch(&context, &dispatch.Header);

        Gpu.Barrier(cmd, target.DepthImage, depthRange, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.DepthStencilReadOnlyOptimal,
            VkPipelineStageFlags.ComputeShaderBit, VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit,
            VkAccessFlags.ShaderReadBit, VkAccessFlags.ShaderReadBit);
        if (result == 0)
            return true;
        Log.Warn($"FSR: dispatch failed (result {result})");
        return false;
    }

    private static ApiResource Resource(nint image, int2 size, uint format, uint usage, uint state) => new()
    {
        Image = image,
        Description = new ResourceDescription { Type = 2, Format = format, Width = (uint)size.X, Height = (uint)size.Y, Depth = 1, MipCount = 1, Usage = usage },
        State = state,
    };

    /// Lets the context go. With the GPU idle.
    public void Release()
    {
        if (_context == 0)
            return;
        var context = _context;
        _destroy(&context, null);
        _context = 0;
    }

    public void Dispose()
    {
        Gpu.WaitIdle();
        Release();
    }

    // ---- FidelityFX's structures (ffx_api.h, ffx_api_types.h, ffx_api_vk.h, ffx_upscale.h), field for field ----

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public ulong Type;
        public Header* Next;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GetVersions
    {
        public Header Header;
        public ulong CreateDescType;
        public DeviceContextVk* Device;
        public ulong* OutputCount;
        public ulong* VersionIds;
        public byte** VersionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceContextVk
    {
        public nint Device;
        public nint PhysicalDevice;
        public nint GetDeviceProcAddr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BackendVk
    {
        public Header Header;
        public DeviceContextVk Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UpscaleVersion
    {
        public Header Header;
        public uint Version;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public uint Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CreateContext
    {
        public Header Header;
        public uint Flags;
        public Size MaxRenderSize;
        public Size MaxUpscaleSize;
        public nint Message;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceDescription
    {
        public uint Type, Format, Width, Height, Depth, MipCount, Flags, Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApiResource
    {
        public nint Image;
        public ResourceDescription Description;
        public uint State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatchUpscaleDesc
    {
        public Header Header;
        public nint CommandList;
        public ApiResource Color, Depth, MotionVectors, Exposure, Reactive, TransparencyAndComposition, Output;
        public float2 JitterOffset;
        public float2 MotionVectorScale;
        public Size RenderSize;
        public Size UpscaleSize;
        public byte EnableSharpening;
        public float Sharpness;
        public float FrameTimeDelta;
        public float PreExposure;
        public byte Reset;
        public float CameraNear;
        public float CameraFar;
        public float CameraFovAngleVertical;
        public float ViewSpaceToMetersFactor;
        public uint Flags;
    }
}
