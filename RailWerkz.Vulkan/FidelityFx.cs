using System.Runtime.InteropServices;
using RailWerkz.Core.Logging;

namespace RailWerkz.Vulkan;

/// AMD FidelityFX's C interface (Vendor/FidelityFX: amd_fidelityfx_loader_vk.dll, which finds the effects' own libraries beside it and
/// picks the newest each has for this GPU): its five calls, loaded once, and the structures every effect shares, field for field
/// (ffx_api.h, ffx_api_types.h, ffx_api_vk.h). FSR upscaling (Highball's Fsr) and FSR frame generation (FsrFrameGeneration) go through it.
public static unsafe class FidelityFx
{
    public const ulong QueryVersions = 4, CreateBackendVk = 0x01000003;

    // FfxApiSurfaceFormat.
    public const uint FormatUnknown = 0, FormatRgba16F = 4, FormatRgba8 = 10, FormatRgba8Srgb = 13, FormatBgra8 = 14, FormatBgra8Srgb = 16,
        FormatRgb10A2 = 18, FormatR32F = 28;

    // FfxApiResourceUsage and FfxApiResourceState.
    public const uint UsageReadOnly = 0, UsageUav = 1 << 1, UsageDepth = 1 << 2;
    public const uint StateUav = 1 << 1, StateRead = 1 << 2 | 1 << 3;

    private static bool? _loaded;

    public static delegate* unmanaged<nint*, Header*, void*, uint> Create { get; private set; }
    public static delegate* unmanaged<nint*, void*, uint> Destroy { get; private set; }
    public static delegate* unmanaged<nint*, Header*, uint> Configure { get; private set; }
    public static delegate* unmanaged<nint*, Header*, uint> Query { get; private set; }
    public static delegate* unmanaged<nint*, Header*, uint> Dispatch { get; private set; }

    /// Whether the loader's beside the game and loaded (tried once).
    public static bool Loaded => _loaded ??= Load();

    private static bool Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "amd_fidelityfx_loader_vk.dll");
        if (!File.Exists(path))
            return false;
        try
        {
            var library = NativeLibrary.Load(path);
            Create = (delegate* unmanaged<nint*, Header*, void*, uint>)NativeLibrary.GetExport(library, "ffxCreateContext");
            Destroy = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxDestroyContext");
            Configure = (delegate* unmanaged<nint*, Header*, uint>)NativeLibrary.GetExport(library, "ffxConfigure");
            Query = (delegate* unmanaged<nint*, Header*, uint>)NativeLibrary.GetExport(library, "ffxQuery");
            Dispatch = (delegate* unmanaged<nint*, Header*, uint>)NativeLibrary.GetExport(library, "ffxDispatch");
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"FidelityFX: couldn't load ({e.Message})");
            return false;
        }
    }

    /// The device as FidelityFX is told of it.
    public static DeviceContextVk DeviceContext() => new()
    {
        Device = Gpu.Device.Handle.VkHandle,
        PhysicalDevice = Gpu.PhysicalDevice.Handle.VkHandle,
        GetDeviceProcAddr = NativeLibrary.GetExport(NativeLibrary.Load("vulkan-1.dll"), "vkGetDeviceProcAddr"),
    };

    /// Whether this GPU has a version of the effect a context's made with (createType: its creation structure's type).
    public static bool Has(ulong createType)
    {
        if (!Loaded)
            return false;
        var device = DeviceContext();
        ulong count = 0;
        var query = new GetVersions { Header = new Header { Type = QueryVersions }, CreateDescType = createType, Device = &device, OutputCount = &count };
        return Query(null, &query.Header) == 0 && count > 0;
    }

    /// A 2D image as FidelityFX is told of it.
    public static ApiResource Resource(nint image, int2 size, uint format, uint usage, uint state) => new()
    {
        Image = image,
        Description = new ResourceDescription { Type = 2, Format = format, Width = (uint)size.X, Height = (uint)size.Y, Depth = 1, MipCount = 1, Usage = usage },
        State = state,
    };

    /// The FidelityFX format of a Vulkan one (FormatUnknown for any it doesn't take).
    public static uint Format(VkFormat format) => format switch
    {
        VkFormat.B8G8R8A8UNorm => FormatBgra8,
        VkFormat.B8G8R8A8SRGB => FormatBgra8Srgb,
        VkFormat.R8G8B8A8UNorm => FormatRgba8,
        VkFormat.R8G8B8A8SRGB => FormatRgba8Srgb,
        VkFormat.A2B10G10R10UNormPack32 => FormatRgb10A2,
        VkFormat.R16G16B16A16SFloat => FormatRgba16F,
        _ => FormatUnknown,
    };

    [StructLayout(LayoutKind.Sequential)]
    public struct Header
    {
        public ulong Type;
        public Header* Next;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GetVersions
    {
        public Header Header;
        public ulong CreateDescType;
        public DeviceContextVk* Device;
        public ulong* OutputCount;
        public ulong* VersionIds;
        public byte** VersionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceContextVk
    {
        public nint Device;
        public nint PhysicalDevice;
        public nint GetDeviceProcAddr;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BackendVk
    {
        public Header Header;
        public DeviceContextVk Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public uint Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ResourceDescription
    {
        public uint Type, Format, Width, Height, Depth, MipCount, Flags, Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ApiResource
    {
        public nint Image;
        public ResourceDescription Description;
        public uint State;
    }
}
