using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;

namespace RailWerkz.Vulkan;

/// NVIDIA Streamline (Vendor/Streamline: sl.interposer.dll and the plugins it loads, sl.common and sl.dlss with nvngx_dlss), the way
/// to DLSS: started before the Vulkan instance (Start), it says what DLSS needs of the instance and device (Requirements), is told the
/// device once made (Attach), and from then on presents and makes the swapchain for us (its proxies: SwapchainProxies), so it sees each
/// frame go. Manual hooking: Brutal's own Vulkan stays as it is for everything else. Without the files, a GPU DLSS can't run on, or
/// anything failing on the way, the game starts as it would have, DLSS not offered (Ready false).
public static unsafe class Streamline
{
    private const uint FeatureDlss = 0;
    private const ulong SdkVersion = (2UL << 48) | (14UL << 32) | (16UL << 16) | 0xfedc;

    private static nint _library;
    private static delegate* unmanaged<uint, void*, int> _isFeatureSupported;
    private static delegate* unmanaged<Preferences*, ulong, int> _init;
    private static delegate* unmanaged<int> _shutdown;
    private static delegate* unmanaged<uint, FeatureRequirements*, int> _getFeatureRequirements;
    private static delegate* unmanaged<VulkanInfo*, int> _setVulkanInfo;
    private static delegate* unmanaged<uint, byte*, void**, int> _getFeatureFunction;
    private static delegate* unmanaged<void**, uint*, int> _getNewFrameToken;
    private static delegate* unmanaged<Constants*, void*, ViewportHandle*, int> _setConstants;
    private static delegate* unmanaged<void*, ViewportHandle*, ResourceTag*, uint, nint, int> _setTagForFrame;
    private static delegate* unmanaged<uint, void*, BaseStructure**, uint, nint, int> _evaluateFeature;
    private static delegate* unmanaged<uint, ViewportHandle*, int> _freeResources;
    private static delegate* unmanaged<ViewportHandle*, DlssOptions*, int> _dlssSetOptions;
    private static delegate* unmanaged<nint, byte*, nint> _getDeviceProcAddr;

    private static FeatureRequirements _requirements;
    private static bool _started;

    /// Whether DLSS can run here: Streamline started, the GPU takes it, and it's been told the device.
    public static bool Ready { get; private set; }

    /// Loads Streamline from beside the game and starts it, asking for DLSS. Before the Vulkan instance is made.
    public static void Start()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "sl.interposer.dll");
        if (!File.Exists(path))
            return;
        if (!Signature.Trusted(path))
        {
            Log.Warn("Streamline: sl.interposer.dll isn't signed as it should be; DLSS off");
            return;
        }

        try
        {
            _library = NativeLibrary.Load(path);
            nint Export(string name) => NativeLibrary.GetExport(_library, name);
            _init = (delegate* unmanaged<Preferences*, ulong, int>)Export("slInit");
            _shutdown = (delegate* unmanaged<int>)Export("slShutdown");
            _isFeatureSupported = (delegate* unmanaged<uint, void*, int>)Export("slIsFeatureSupported");
            _getFeatureRequirements = (delegate* unmanaged<uint, FeatureRequirements*, int>)Export("slGetFeatureRequirements");
            _setVulkanInfo = (delegate* unmanaged<VulkanInfo*, int>)Export("slSetVulkanInfo");
            _getFeatureFunction = (delegate* unmanaged<uint, byte*, void**, int>)Export("slGetFeatureFunction");
            _getNewFrameToken = (delegate* unmanaged<void**, uint*, int>)Export("slGetNewFrameToken");
            _setConstants = (delegate* unmanaged<Constants*, void*, ViewportHandle*, int>)Export("slSetConstants");
            _setTagForFrame = (delegate* unmanaged<void*, ViewportHandle*, ResourceTag*, uint, nint, int>)Export("slSetTagForFrame");
            _evaluateFeature = (delegate* unmanaged<uint, void*, BaseStructure**, uint, nint, int>)Export("slEvaluateFeature");
            _freeResources = (delegate* unmanaged<uint, ViewportHandle*, int>)Export("slFreeResources");
            _getDeviceProcAddr = (delegate* unmanaged<nint, byte*, nint>)Export("vkGetDeviceProcAddr");
        }
        catch (Exception e)
        {
            Log.Warn($"Streamline: couldn't load ({e.Message}); DLSS off");
            return;
        }

        var directory = Marshal.StringToHGlobalUni(AppContext.BaseDirectory);
        var engineVersion = Marshal.StringToHGlobalAnsi("0.0.1");
        var project = Marshal.StringToHGlobalAnsi(ProjectId);
        try
        {
            var paths = stackalloc nint[1] { directory };
            var feature = FeatureDlss;
            var preferences = new Preferences
            {
                Base = BaseStructure.Of(PreferencesType, 1),
                LogLevel = 1,
                PathsToPlugins = paths,
                NumPathsToPlugins = 1,
                LogMessageCallback = &OnLog,
                // No state tracking (we bind all we use again after it), our own hooks, tags given for a frame, and no downloads.
                Flags = 1UL << 0 | 1UL << 2 | 1UL << 7,
                FeaturesToLoad = &feature,
                NumFeaturesToLoad = 1,
                EngineVersion = (byte*)engineVersion,
                ProjectId = (byte*)project,
                RenderApi = 2,
            };
            var result = _init(&preferences, SdkVersion);
            if (result != 0)
            {
                Log.Warn($"Streamline: didn't start (result {result}); DLSS off");
                return;
            }

            _started = true;
            fixed (FeatureRequirements* requirements = &_requirements)
            {
                requirements->Base = BaseStructure.Of(FeatureRequirementsType, 2);
                result = _getFeatureRequirements(FeatureDlss, requirements);
            }

            const uint vulkanSupported = 1 << 2;
            if (result != 0 || (_requirements.Flags & vulkanSupported) == 0)
            {
                Log.Warn($"Streamline: DLSS not loaded for Vulkan (result {result}); DLSS off");
                Stop();
            }
        }
        finally
        {
            Marshal.FreeHGlobal(directory);
            Marshal.FreeHGlobal(engineVersion);
            Marshal.FreeHGlobal(project);
        }
    }

    /// Highball's own id, for NGX to tell its DLSS profile from others' (any id fixed to the game: a custom engine has no NVIDIA one).
    private const string ProjectId = "6d1f9a3e-4b7c-4e2a-9f51-8c0d2b7e3a64";

    /// What DLSS asks of the instance and device once started (nothing when it isn't): extensions, Vulkan 1.2 and 1.3 features by
    /// name, and queues on the graphics family beyond our one.
    public static (string[] Instance, string[] Device, string[] Features12, string[] Features13, int Queues) Requirements
    {
        get
        {
            if (!_started)
                return ([], [], [], [], 0);
            var r = _requirements;
            return (Strings(r.VkInstanceExtensions, r.VkNumInstanceExtensions), Strings(r.VkDeviceExtensions, r.VkNumDeviceExtensions),
                Strings(r.VkFeatures12, r.VkNumFeatures12), Strings(r.VkFeatures13, r.VkNumFeatures13),
                (int)(r.VkNumGraphicsQueuesRequired + r.VkNumComputeQueuesRequired));
        }
    }

    private static string[] Strings(byte** names, uint count) =>
        [.. Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStringUTF8((nint)names[i]) ?? "")];

    /// Whether the GPU picked can run DLSS (stopping Streamline if not, so nothing more of it is asked of the device).
    public static bool Supports(VkPhysicalDevice physicalDevice)
    {
        if (!_started)
            return false;
        var adapter = new AdapterInfo { Base = BaseStructure.Of(AdapterInfoType, 1), VkPhysicalDevice = physicalDevice.VkHandle };
        var result = _isFeatureSupported(FeatureDlss, &adapter);
        if (result == 0)
            return true;
        Log.Info($"Streamline: DLSS not supported on this GPU (result {result})");
        Stop();
        return false;
    }

    /// Tells Streamline the device made with Requirements (its extra queues after ours on the graphics family), and takes its
    /// swapchain proxies. After the device, before the swapchain.
    public static void Attach(VkInstance instance, VkPhysicalDevice physicalDevice, VkDevice device, int family)
    {
        if (!_started)
            return;
        var r = _requirements;
        var info = new VulkanInfo
        {
            Base = BaseStructure.Of(VulkanInfoType, 3),
            Device = device.VkHandle,
            Instance = instance.VkHandle,
            PhysicalDevice = physicalDevice.VkHandle,
            GraphicsQueueFamily = (uint)family,
            GraphicsQueueIndex = 1,
            ComputeQueueFamily = (uint)family,
            ComputeQueueIndex = 1 + r.VkNumGraphicsQueuesRequired,
        };
        var result = _setVulkanInfo(&info);
        if (result != 0)
        {
            Log.Warn($"Streamline: couldn't be given the device (result {result}); DLSS off");
            Stop();
            return;
        }

        void* setOptions = null;
        fixed (byte* name = "slDLSSSetOptions\0"u8)
            result = _getFeatureFunction(FeatureDlss, name, &setOptions);
        if (result != 0 || setOptions is null)
        {
            Log.Warn($"Streamline: DLSS's options not found (result {result}); DLSS off");
            Stop();
            return;
        }

        _dlssSetOptions = (delegate* unmanaged<ViewportHandle*, DlssOptions*, int>)setOptions;
        Proxies = new SwapchainProxies(device.VkHandle, _getDeviceProcAddr);
        Ready = true;
        Log.Info("Streamline: DLSS ready");
    }

    /// Streamline's own swapchain calls, which Gpu makes in place of Vulkan's while it's attached: it has to see each present.
    public static SwapchainProxies? Proxies { get; private set; }

    /// Shuts Streamline down: after everything of the device that it was handed is gone, before the device.
    public static void Stop()
    {
        if (_started)
            _shutdown();
        (_started, Ready, Proxies) = (false, false, null);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnLog(uint type, byte* message)
    {
        var text = $"Streamline: {Marshal.PtrToStringUTF8((nint)message)?.TrimEnd()}";
        if (type == 2)
            Log.Error(text);
        else if (type == 1)
            Log.Warn(text);
        else
            Log.Info(text);
    }

    // ---- Each frame ----

    /// A Vulkan image as Streamline's told of it: the image, its view, its layout now, its size, format and how it can be used.
    public readonly record struct Image(VkImage Handle, VkImageView View, VkImageLayout Layout, int Width, int Height, VkFormat Format, VkImageUsageFlags Usage);

    /// DLSS's mode for each of the Upscaling setting's steps: DLAA (Native), Max Quality, Balanced, Max Performance.
    private static readonly uint[] Modes = [6, 3, 2, 1];

    /// Builds the full-size picture with DLSS: its options for the step and output size, the frame's constants, the images tagged, and
    /// the work recorded into cmd. Outside any render pass; every binding of cmd is to be made again after. Whether it ran.
    public static bool Evaluate(nint cmd, uint frame, int step, Constants constants, Image color, Image output, Image depth, Image motion, Image? bias)
    {
        if (!Ready)
            return false;
        void* token;
        if (_getNewFrameToken(&token, &frame) != 0)
            return false;

        var viewport = new ViewportHandle { Base = BaseStructure.Of(ViewportHandleType, 1), Value = 0 };
        var options = new DlssOptions
        {
            Base = BaseStructure.Of(DlssOptionsType, 3),
            Mode = Modes[Math.Clamp(step, 0, Modes.Length - 1)],
            OutputWidth = (uint)output.Width,
            OutputHeight = (uint)output.Height,
            PreExposure = 1f,
            ExposureScale = 1f,
            ColorBuffersHdr = 1,
            UseAutoExposure = 1,
        };
        if (_dlssSetOptions(&viewport, &options) != 0)
            return false;

        constants.Base = BaseStructure.Of(ConstantsType, 2);
        if (_setConstants(&constants, token, &viewport) != 0)
            return false;

        var resources = stackalloc Resource[5];
        var tags = stackalloc ResourceTag[5];
        var count = 0u;
        void Tag(Image image, uint type)
        {
            resources[count] = new Resource
            {
                Base = BaseStructure.Of(ResourceType, 1),
                Native = image.Handle.VkHandle,
                View = image.View.VkHandle,
                State = (uint)image.Layout,
                Width = (uint)image.Width,
                Height = (uint)image.Height,
                NativeFormat = (uint)image.Format,
                MipLevels = 1,
                ArrayLayers = 1,
                Usage = (uint)image.Usage,
            };
            tags[count] = new ResourceTag
            {
                Base = BaseStructure.Of(ResourceTagType, 1),
                Resource = &resources[count],
                Type = type,
                Extent = new Extent { Width = (uint)image.Width, Height = (uint)image.Height },
            };
            count++;
        }

        Tag(color, 3);   // scaling input colour
        Tag(output, 4);  // scaling output colour
        Tag(depth, 0);   // depth
        Tag(motion, 1);  // motion vectors
        if (bias is { } hint)
            Tag(hint, 29); // where the current colour's to be trusted over its history
        if (_setTagForFrame(token, &viewport, tags, count, cmd) != 0)
            return false;

        var inputs = stackalloc BaseStructure*[1] { &viewport.Base };
        return _evaluateFeature(FeatureDlss, token, inputs, 1, cmd) == 0;
    }

    /// Lets go of what DLSS made for its viewport (when it's no longer run, or its sizes change). With the GPU idle.
    public static void Release()
    {
        if (!Ready)
            return;
        var viewport = new ViewportHandle { Base = BaseStructure.Of(ViewportHandleType, 1), Value = 0 };
        _freeResources(FeatureDlss, &viewport);
    }

    // ---- Streamline's structures (sl_struct.h, sl_core_types.h, sl_consts.h, sl_helpers_vk.h, sl_dlss.h), field for field ----

    private static readonly Guid PreferencesType = new(0x1ca10965, 0xbf8e, 0x432b, 0x8d, 0xa1, 0x67, 0x16, 0xd8, 0x79, 0xfb, 0x14);
    private static readonly Guid FeatureRequirementsType = new(0x66714097, 0xac6d, 0x4bc6, 0x89, 0x15, 0x1e, 0x0f, 0x55, 0xa6, 0xb6, 0x1f);
    private static readonly Guid AdapterInfoType = new(0x0677315f, 0xa746, 0x4492, 0x9f, 0x42, 0xcb, 0x61, 0x42, 0xc9, 0xc3, 0xd4);
    private static readonly Guid VulkanInfoType = new(0x0eed6fd5, 0x82cd, 0x43a9, 0xbd, 0xb5, 0x47, 0xa5, 0xba, 0x2f, 0x45, 0xd6);
    private static readonly Guid ViewportHandleType = new(0x171b6435, 0x9b3c, 0x4fc8, 0x99, 0x94, 0xfb, 0xe5, 0x25, 0x69, 0xaa, 0xa4);
    private static readonly Guid DlssOptionsType = new(0x6ac826e4, 0x4c61, 0x4101, 0xa9, 0x2d, 0x63, 0x8d, 0x42, 0x10, 0x57, 0xb8);
    private static readonly Guid ConstantsType = new(0xdcd35ad7, 0x4e4a, 0x4bad, 0xa9, 0x0c, 0xe0, 0xc4, 0x9e, 0xb2, 0x3a, 0xfe);
    private static readonly Guid ResourceType = new(0x3a9d70cf, 0x2418, 0x4b72, 0x83, 0x91, 0x13, 0xf8, 0x72, 0x1c, 0x72, 0x61);
    private static readonly Guid ResourceTagType = new(0x4c6a5aad, 0xb445, 0x496c, 0x87, 0xff, 0x1a, 0xf3, 0x84, 0x5b, 0xe6, 0x53);

    /// Every structure's head: the next in a chain, its type (a GUID, laid out as sl::StructType is) and version.
    [StructLayout(LayoutKind.Sequential)]
    public struct BaseStructure
    {
        public BaseStructure* Next;
        public Guid Type;
        public nuint Version;

        public static BaseStructure Of(Guid type, uint version) => new() { Type = type, Version = version };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Preferences
    {
        public BaseStructure Base;
        public byte ShowConsole;
        public uint LogLevel;
        public nint* PathsToPlugins;
        public uint NumPathsToPlugins;
        public nint PathToLogsAndData;
        public nint AllocateCallback;
        public nint ReleaseCallback;
        public delegate* unmanaged[Cdecl]<uint, byte*, void> LogMessageCallback;
        public ulong Flags;
        public uint* FeaturesToLoad;
        public uint NumFeaturesToLoad;
        public uint ApplicationId;
        public uint Engine;
        public byte* EngineVersion;
        public byte* ProjectId;
        public uint RenderApi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Version3
    {
        public uint Major, Minor, Build;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FeatureRequirements
    {
        public BaseStructure Base;
        public uint Flags;
        public uint MaxNumCpuThreads;
        public uint MaxNumViewports;
        public uint NumRequiredTags;
        public uint* RequiredTags;
        public Version3 OsVersionDetected, OsVersionRequired, DriverVersionDetected, DriverVersionRequired;
        public uint VkNumComputeQueuesRequired;
        public uint VkNumGraphicsQueuesRequired;
        public uint VkNumDeviceExtensions;
        public byte** VkDeviceExtensions;
        public uint VkNumInstanceExtensions;
        public byte** VkInstanceExtensions;
        public uint VkNumFeatures12;
        public byte** VkFeatures12;
        public uint VkNumFeatures13;
        public byte** VkFeatures13;
        public uint VkNumOpticalFlowQueuesRequired;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public BaseStructure Base;
        public byte* DeviceLuid;
        public uint DeviceLuidSizeInBytes;
        public nint VkPhysicalDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VulkanInfo
    {
        public BaseStructure Base;
        public nint Device;
        public nint Instance;
        public nint PhysicalDevice;
        public uint ComputeQueueIndex;
        public uint ComputeQueueFamily;
        public uint GraphicsQueueIndex;
        public uint GraphicsQueueFamily;
        public uint OpticalFlowQueueIndex;
        public uint OpticalFlowQueueFamily;
        public byte UseNativeOpticalFlowMode;
        public uint ComputeQueueCreateFlags;
        public uint GraphicsQueueCreateFlags;
        public uint OpticalFlowQueueCreateFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ViewportHandle
    {
        public BaseStructure Base;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DlssOptions
    {
        public BaseStructure Base;
        public uint Mode;
        public uint OutputWidth;
        public uint OutputHeight;
        public float Sharpness;
        public float PreExposure;
        public float ExposureScale;
        public byte ColorBuffersHdr;
        public byte IndicatorInvertAxisX;
        public byte IndicatorInvertAxisY;
        public uint DlaaPreset, QualityPreset, BalancedPreset, PerformancePreset, UltraPerformancePreset, UltraQualityPreset;
        public byte UseAutoExposure;
        public byte AlphaUpscalingEnabled;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Resource
    {
        public BaseStructure Base;
        public byte Type; // 0: a 2D texture
        public nint Native;
        public nint Memory;
        public nint View;
        public uint State;
        public uint Width;
        public uint Height;
        public uint NativeFormat;
        public uint MipLevels;
        public uint ArrayLayers;
        public ulong GpuVirtualAddress;
        public uint Flags;
        public uint Usage;
        public ushort InternalFlags;
        public ushort Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Extent
    {
        public uint Top, Left, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceTag
    {
        public BaseStructure Base;
        public Resource* Resource;
        public uint Type;
        public uint Lifecycle; // 0: valid only now
        public Extent Extent;
    }

    /// sl::float4x4: four rows. sl::float2/3: plain floats.
    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix
    {
        public float M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, M41, M42, M43, M44;
    }

    /// The frame's camera, as Streamline wants it: matrices row-major, row vectors (as ours), without the jitter, which is given apart
    /// (in pixels); motion as a share of the picture (mvecScale); booleans 0 false, 1 true.
    [StructLayout(LayoutKind.Sequential)]
    public struct Constants
    {
        public BaseStructure Base;
        public Matrix CameraViewToClip;
        public Matrix ClipToCameraView;
        public Matrix ClipToLensClip;
        public Matrix ClipToPrevClip;
        public Matrix PrevClipToClip;
        public float JitterX, JitterY;
        public float MvecScaleX, MvecScaleY;
        public float PinholeOffsetX, PinholeOffsetY;
        public float PosX, PosY, PosZ;
        public float UpX, UpY, UpZ;
        public float RightX, RightY, RightZ;
        public float FwdX, FwdY, FwdZ;
        public float Near;
        public float Far;
        public float Fov;
        public float AspectRatio;
        public float MotionVectorsInvalidValue;
        public byte DepthInverted;
        public byte CameraMotionIncluded;
        public byte MotionVectors3D;
        public byte Reset;
        public byte OrthographicProjection;
        public byte MotionVectorsDilated;
        public byte MotionVectorsJittered;
        public float MinRelativeLinearDepthObjectSeparation;
    }

    /// Streamline's own vkCreateSwapchainKHR, vkDestroySwapchainKHR, vkGetSwapchainImagesKHR, vkAcquireNextImageKHR,
    /// vkQueuePresentKHR and vkDeviceWaitIdle (sl_hooks.h's Vulkan ones that Gpu makes), from its vkGetDeviceProcAddr.
    public sealed class SwapchainProxies
    {
        public readonly delegate* unmanaged<nint, VkSwapchainCreateInfoKHR*, void*, VkSwapchainKHR*, VkResult> CreateSwapchain;
        public readonly delegate* unmanaged<nint, VkSwapchainKHR, void*, void> DestroySwapchain;
        public readonly delegate* unmanaged<nint, VkSwapchainKHR, uint*, VkImage*, VkResult> GetSwapchainImages;
        public readonly delegate* unmanaged<nint, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult> AcquireNextImage;
        public readonly delegate* unmanaged<nint, VkPresentInfoKHR*, VkResult> QueuePresent;
        public readonly delegate* unmanaged<nint, VkResult> DeviceWaitIdle;

        public SwapchainProxies(nint device, delegate* unmanaged<nint, byte*, nint> getDeviceProcAddr)
        {
            nint Get(ReadOnlySpan<byte> name)
            {
                fixed (byte* n = name)
                {
                    var address = getDeviceProcAddr(device, n);
                    return address != 0 ? address : throw new InvalidOperationException($"Streamline: no {System.Text.Encoding.UTF8.GetString(name).TrimEnd('\0')}");
                }
            }

            CreateSwapchain = (delegate* unmanaged<nint, VkSwapchainCreateInfoKHR*, void*, VkSwapchainKHR*, VkResult>)Get("vkCreateSwapchainKHR\0"u8);
            DestroySwapchain = (delegate* unmanaged<nint, VkSwapchainKHR, void*, void>)Get("vkDestroySwapchainKHR\0"u8);
            GetSwapchainImages = (delegate* unmanaged<nint, VkSwapchainKHR, uint*, VkImage*, VkResult>)Get("vkGetSwapchainImagesKHR\0"u8);
            AcquireNextImage = (delegate* unmanaged<nint, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult>)Get("vkAcquireNextImageKHR\0"u8);
            QueuePresent = (delegate* unmanaged<nint, VkPresentInfoKHR*, VkResult>)Get("vkQueuePresentKHR\0"u8);
            DeviceWaitIdle = (delegate* unmanaged<nint, VkResult>)Get("vkDeviceWaitIdle\0"u8);
        }
    }

    /// Whether a file carries a valid Authenticode signature (WinVerifyTrust), as NVIDIA asks before Streamline's loaded.
    private static class Signature
    {
        private static readonly Guid GenericVerifyV2 = new(0x00aac56b, 0xcd44, 0x11d0, 0x8c, 0xc2, 0x00, 0xc0, 0x4f, 0xc2, 0x95, 0xee);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public uint Size;
            public char* Path;
            public nint File;
            public nint KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public uint Size;
            public nint PolicyCallbackData;
            public nint SipClientData;
            public uint UiChoice;          // 2: none
            public uint RevocationChecks;  // 0: none (no network)
            public uint UnionChoice;       // 1: a file
            public FileInfo* File;
            public uint StateAction;       // 1: verify, 2: close
            public nint StateData;
            public nint UrlReference;
            public uint ProvFlags;
            public uint UiContext;
            public nint SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(nint window, Guid* action, TrustData* data);

        public static bool Trusted(string path)
        {
            fixed (char* p = path)
            {
                var file = new FileInfo { Size = (uint)sizeof(FileInfo), Path = p };
                var data = new TrustData { Size = (uint)sizeof(TrustData), UiChoice = 2, UnionChoice = 1, File = &file, StateAction = 1, ProvFlags = 0x1000 /* cache only */ };
                var action = GenericVerifyV2;
                var result = WinVerifyTrust(-1, &action, &data);
                data.StateAction = 2;
                WinVerifyTrust(-1, &action, &data);
                return result == 0;
            }
        }
    }
}
