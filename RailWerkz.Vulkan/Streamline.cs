using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;

namespace RailWerkz.Vulkan;

/// NVIDIA Streamline (Vendor/Streamline: sl.interposer.dll and the plugins it loads: sl.common; sl.dlss with nvngx_dlss; sl.dlss_g with
/// nvngx_dlssg; sl.reflex and sl.pcl), the way to DLSS, DLSS Frame Generation and Reflex: started before the Vulkan instance (Start),
/// it says what they need of the instance and device (Requirements), is told the device once made (Attach), and from then on makes the
/// swapchain and presents for us (its proxies: SwapchainProxies), so it sees each frame go; and, for frame generation, the window's
/// surface (CreateSurface: how it knows the window), once told the device (its hook calls on the Vulkan it takes then). Manual hooking:
/// Brutal's own Vulkan stays as it is for everything else. Each frame has its token (BeginFrame), Reflex's sleep and markers (Mark),
/// the camera (SetConstants) and the images tagged (Tag). Without the files, a GPU a feature can't run on, or anything failing on the
/// way, the game starts as it would have, that feature not offered.
public static unsafe class Streamline
{
    private const uint FeatureDlss = 0, FeatureReflex = 3, FeaturePcl = 4, FeatureFrameGeneration = 1000;
    private const ulong SdkVersion = (2UL << 48) | (14UL << 32) | (16UL << 16) | 0xfedc;

    /// The features asked for, DLSS first; frame generation goes only with Reflex and its markers (PCL), all three or none.
    private static readonly uint[] Wanted = [FeatureDlss, FeatureFrameGeneration, FeatureReflex, FeaturePcl];
    private static readonly uint[] Generation = [FeatureFrameGeneration, FeatureReflex, FeaturePcl];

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
    private static delegate* unmanaged<ViewportHandle*, FrameGenerationOptions*, int> _generationSetOptions;
    private static delegate* unmanaged<ViewportHandle*, FrameGenerationState*, FrameGenerationOptions*, int> _generationGetState;
    private static delegate* unmanaged<ReflexOptions*, int> _reflexSetOptions;
    private static delegate* unmanaged<void*, int> _reflexSleep;
    private static delegate* unmanaged<uint, void*, int> _pclSetMarker;
    private static delegate* unmanaged<nint, byte*, nint> _getDeviceProcAddr;
    private static delegate* unmanaged<nint, byte*, nint> _getInstanceProcAddr;

    /// What each feature loaded asks of the instance and device, and the features kept (loaded, and still wanted after what the GPU
    /// and its device were found to take).
    private static readonly Dictionary<uint, FeatureRequirements> _requirements = [];
    private static readonly HashSet<uint> _kept = [];
    private static bool _started;

    /// The frame's token (from BeginFrame), and the frames counted.
    private static void* _token;
    private static uint _frameIndex;

    /// Whether DLSS can run here: Streamline started, the GPU takes it, and it's been told the device.
    public static bool DlssReady { get; private set; }

    /// Whether DLSS Frame Generation can run here (with Reflex, which it needs).
    public static bool FrameGenerationReady { get; private set; }

    /// Whether frames are being generated this frame: set by the game before the frame's drawn, when the Frame generation setting's on,
    /// it can run, and what's on screen is the world (the camera, its depth and motion, and the picture without the interface: Tag);
    /// VSync's off while they are.
    public static bool Generating { get; set; }

    /// Whether its swapchain's the one up (Gpu's: not while FSR frame generation's is), and with it Reflex, which sees each frame
    /// through its present.
    public static bool Presenting { get; set; }

    private static bool Reflex => FrameGenerationReady && Presenting;

    /// Loads Streamline from beside the game and starts it, asking for DLSS, frame generation and Reflex. Before the Vulkan instance.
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
            _getInstanceProcAddr = (delegate* unmanaged<nint, byte*, nint>)Export("vkGetInstanceProcAddr");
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
            var features = stackalloc uint[Wanted.Length];
            for (var k = 0; k < Wanted.Length; k++)
                features[k] = Wanted[k];
            var preferences = new Preferences
            {
                Base = BaseStructure.Of(PreferencesType, 1),
                LogLevel = 1,
                PathsToPlugins = paths,
                NumPathsToPlugins = 1,
                LogMessageCallback = &OnLog,
                // No state tracking (we bind all we use again after it), our own hooks, tags given for a frame, and no downloads.
                Flags = 1UL << 0 | 1UL << 2 | 1UL << 7,
                FeaturesToLoad = features,
                NumFeaturesToLoad = (uint)Wanted.Length,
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
            const uint vulkanSupported = 1 << 2;
            foreach (var feature in Wanted)
            {
                var requirements = new FeatureRequirements { Base = BaseStructure.Of(FeatureRequirementsType, 2) };
                result = _getFeatureRequirements(feature, &requirements);
                if (result == 0 && (requirements.Flags & vulkanSupported) != 0)
                {
                    _requirements[feature] = requirements;
                    _kept.Add(feature);
                }
                else
                    Log.Info($"Streamline: feature {feature} not loaded for Vulkan (result {result})");
            }

            KeepWhole();
            if (_kept.Count == 0)
                Stop();
        }
        finally
        {
            Marshal.FreeHGlobal(directory);
            Marshal.FreeHGlobal(engineVersion);
            Marshal.FreeHGlobal(project);
        }
    }

    /// Frame generation's kept only with all it goes with.
    private static void KeepWhole()
    {
        if (!Generation.All(_kept.Contains))
            _kept.ExceptWith(Generation);
    }

    /// Highball's own id, for NGX to tell its DLSS profile from others' (any id fixed to the game: a custom engine has no NVIDIA one).
    private const string ProjectId = "6d1f9a3e-4b7c-4e2a-9f51-8c0d2b7e3a64";

    /// What the features kept ask of the instance and device (nothing when none are): extensions, Vulkan 1.2 and 1.3 features by name,
    /// and queues on the graphics family beyond our one (graphics, then compute: as many of each as the most any feature wants).
    public static (string[] Instance, string[] Device, string[] Features12, string[] Features13, int Graphics, int Compute) Requirements
    {
        get
        {
            if (!_started)
                return ([], [], [], [], 0, 0);
            var kept = _kept.Select(f => _requirements[f]).ToList();
            string[] All(Func<FeatureRequirements, string[]> of) => [.. kept.SelectMany(of).Distinct()];
            return (All(r => Strings(r.VkInstanceExtensions, r.VkNumInstanceExtensions)), All(r => Strings(r.VkDeviceExtensions, r.VkNumDeviceExtensions)),
                All(r => Strings(r.VkFeatures12, r.VkNumFeatures12)), All(r => Strings(r.VkFeatures13, r.VkNumFeatures13)),
                kept.Count == 0 ? 0 : (int)kept.Max(r => r.VkNumGraphicsQueuesRequired), kept.Count == 0 ? 0 : (int)kept.Max(r => r.VkNumComputeQueuesRequired));
        }
    }

    private static string[] Strings(byte** names, uint count) =>
        [.. Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStringUTF8((nint)names[i]) ?? "")];

    /// Lets frame generation go (when the device can't take what it needs), then, asked again, everything (Stop). Whether anything's
    /// left to try.
    public static bool Drop()
    {
        if (_kept.Overlaps(Generation))
        {
            Log.Info("Streamline: frame generation off (the GPU lacks what it needs)");
            _kept.ExceptWith(Generation);
            if (_kept.Count > 0)
                return true;
        }

        Stop();
        return false;
    }

    /// Keeps only the features the GPU picked can run (stopping Streamline if none).
    public static void Supports(VkPhysicalDevice physicalDevice)
    {
        if (!_started)
            return;
        var adapter = new AdapterInfo { Base = BaseStructure.Of(AdapterInfoType, 1), VkPhysicalDevice = physicalDevice.VkHandle };
        foreach (var feature in _kept.ToArray())
        {
            var result = _isFeatureSupported(feature, &adapter);
            if (result == 0)
                continue;
            Log.Info($"Streamline: feature {feature} not supported on this GPU (result {result})");
            _kept.Remove(feature);
        }

        KeepWhole();
        if (_kept.Count == 0)
            Stop();
    }

    /// The window's surface (from its HWND) made through Streamline, for frame generation to know the window its swapchain's for; none
    /// if it can't be. After Attach: before it, Streamline's hook has no Vulkan of its own to call on.
    public static VkSurfaceKHR? CreateSurface(VkInstance instance, nint window)
    {
        if (!FrameGenerationReady || window == 0)
            return null;
        nint create;
        fixed (byte* name = "vkCreateWin32SurfaceKHR\0"u8)
            create = _getInstanceProcAddr(instance.VkHandle, name);
        if (create == 0)
            return null;
        var info = new Win32SurfaceCreateInfo { Type = 1000009000, Instance = GetModuleHandleW(null), Window = window };
        ulong surface;
        var result = ((delegate* unmanaged<nint, Win32SurfaceCreateInfo*, void*, ulong*, VkResult>)create)(instance.VkHandle, &info, null, &surface);
        if (result == VkResult.Success)
            return new VkSurfaceKHR((nint)surface);
        Log.Warn($"Streamline: no window surface ({result})");
        return null;
    }

    /// Destroys a surface CreateSurface made, through Streamline (before it's stopped).
    public static void DestroySurface(VkInstance instance, VkSurfaceKHR surface)
    {
        fixed (byte* name = "vkDestroySurfaceKHR\0"u8)
            if (_getInstanceProcAddr(instance.VkHandle, name) is var destroy and not 0)
                ((delegate* unmanaged<nint, VkSurfaceKHR, void*, void>)destroy)(instance.VkHandle, surface, null);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetModuleHandleW(char* name);

    /// Tells Streamline the device made with Requirements (its extra queues after ours on the graphics family), takes the features'
    /// calls and its swapchain proxies, and turns Reflex on. After the device, before the swapchain.
    public static void Attach(VkInstance instance, VkPhysicalDevice physicalDevice, VkDevice device, int family)
    {
        if (!_started)
            return;
        var info = new VulkanInfo
        {
            Base = BaseStructure.Of(VulkanInfoType, 3),
            Device = device.VkHandle,
            Instance = instance.VkHandle,
            PhysicalDevice = physicalDevice.VkHandle,
            GraphicsQueueFamily = (uint)family,
            GraphicsQueueIndex = 1,
            ComputeQueueFamily = (uint)family,
            ComputeQueueIndex = 1 + (uint)Requirements.Graphics,
        };
        var result = _setVulkanInfo(&info);
        if (result != 0)
        {
            Log.Warn($"Streamline: couldn't be given the device (result {result}); DLSS off");
            Stop();
            return;
        }

        void* Function(uint feature, ReadOnlySpan<byte> name)
        {
            void* function = null;
            fixed (byte* n = name)
                return _getFeatureFunction(feature, n, &function) == 0 ? function : null;
        }

        if (_kept.Contains(FeatureDlss) && Function(FeatureDlss, "slDLSSSetOptions\0"u8) is var dlss and not null)
        {
            _dlssSetOptions = (delegate* unmanaged<ViewportHandle*, DlssOptions*, int>)dlss;
            DlssReady = true;
        }

        if (_kept.Contains(FeatureFrameGeneration)
            && Function(FeatureFrameGeneration, "slDLSSGSetOptions\0"u8) is var setOptions and not null
            && Function(FeatureFrameGeneration, "slDLSSGGetState\0"u8) is var getState and not null
            && Function(FeatureReflex, "slReflexSetOptions\0"u8) is var reflexOptions and not null
            && Function(FeatureReflex, "slReflexSleep\0"u8) is var sleep and not null
            && Function(FeaturePcl, "slPCLSetMarker\0"u8) is var marker and not null)
        {
            _generationSetOptions = (delegate* unmanaged<ViewportHandle*, FrameGenerationOptions*, int>)setOptions;
            _generationGetState = (delegate* unmanaged<ViewportHandle*, FrameGenerationState*, FrameGenerationOptions*, int>)getState;
            _reflexSetOptions = (delegate* unmanaged<ReflexOptions*, int>)reflexOptions;
            _reflexSleep = (delegate* unmanaged<void*, int>)sleep;
            _pclSetMarker = (delegate* unmanaged<uint, void*, int>)marker;
            // (Reflex on from the start: frame generation needs it, and it shortens the wait for what's done on the CPU without it.)
            var reflex = new ReflexOptions { Base = BaseStructure.Of(ReflexOptionsType, 1), Mode = 1 };
            FrameGenerationReady = _reflexSetOptions(&reflex) == 0;
        }

        if (!DlssReady && !FrameGenerationReady)
        {
            Log.Warn("Streamline: no feature's calls found; DLSS off");
            Stop();
            return;
        }

        Proxies = new SwapchainProxies(device.VkHandle, _getDeviceProcAddr);
        Log.Info($"Streamline: {(DlssReady ? "DLSS" : "")}{(DlssReady && FrameGenerationReady ? ", " : "")}{(FrameGenerationReady ? "frame generation and Reflex" : "")} ready");
    }

    /// Streamline's own swapchain calls, which Gpu makes in place of Vulkan's while it's attached: it has to see each present.
    public static SwapchainProxies? Proxies { get; private set; }

    /// Shuts Streamline down: after everything of the device that it was handed is gone, before the device.
    public static void Stop()
    {
        if (_started)
            _shutdown();
        (_started, DlssReady, FrameGenerationReady, Generating, Presenting, Proxies) = (false, false, false, false, false, null);
        _token = null;
        _kept.Clear();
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

    /// Reflex's markers (sl_pcl.h's PCLMarker) for the parts of a frame.
    public const uint SimulationEnd = 1, RenderSubmitStart = 2, RenderSubmitEnd = 3, PresentStart = 4, PresentEnd = 5;
    private const uint SimulationStart = 0;

    /// A frame begins (before its input's read): its token taken, Reflex's wait for the GPU to be ready for it, and its first marker.
    public static void BeginFrame()
    {
        if (Proxies is null)
            return;
        var index = ++_frameIndex;
        void* token;
        _token = _getNewFrameToken(&token, &index) == 0 ? token : null;
        if (_token is null || !Reflex)
            return;
        _reflexSleep(_token);
        Mark(SimulationStart);
    }

    /// Marks where the frame's got to, for Reflex.
    public static void Mark(uint marker)
    {
        if (Reflex && _token is not null)
            _pclSetMarker(marker, _token);
    }

    /// Whether the camera and the world's depth and motion are wanted this frame: by DLSS (mode: it builds the picture) or by frame
    /// generation.
    public static bool WantsCamera(bool dlss) => _token is not null && (dlss && DlssReady || Generating);

    /// The frame's camera, as early in the frame as it's known.
    public static void SetConstants(Constants constants)
    {
        if (_token is null)
            return;
        var viewport = Viewport();
        constants.Base = BaseStructure.Of(ConstantsType, 2);
        _setConstants(&constants, _token, &viewport);
    }

    /// A Vulkan image as Streamline's told of it: the image, its view, its layout when it's read, its size, format and how it can be used.
    public readonly record struct Image(VkImage Handle, VkImageView View, VkImageLayout Layout, int Width, int Height, VkFormat Format, VkImageUsageFlags Usage);

    /// What a tagged image is (sl_core_types.h's BufferType).
    public const uint Depth = 0, MotionVectors = 1, Hudless = 2;
    private const uint ScalingInput = 3, ScalingOutput = 4, BiasCurrentColor = 29;

    /// Tags images for the frame, as they'll stay until it's presented (each as its layout says then; none changed or reused before).
    public static void Tag(nint cmd, params ReadOnlySpan<(Image Image, uint Type)> images)
    {
        if (_token is null)
            return;
        var resources = stackalloc Resource[images.Length];
        var tags = stackalloc ResourceTag[images.Length];
        for (var k = 0; k < images.Length; k++)
            (resources[k], tags[k]) = Described(images[k].Image, images[k].Type, &resources[k], 1);
        var viewport = Viewport();
        _setTagForFrame(_token, &viewport, tags, (uint)images.Length, cmd);
    }

    /// Lets go of images tagged (by what they are) before they're destroyed: Streamline holds on to them till the frame's presented.
    public static void Untag(params ReadOnlySpan<uint> types)
    {
        if (_token is null)
            return;
        var tags = stackalloc ResourceTag[types.Length];
        for (var k = 0; k < types.Length; k++)
            tags[k] = new ResourceTag { Base = BaseStructure.Of(ResourceTagType, 1), Type = types[k], Lifecycle = 1 };
        var viewport = Viewport();
        _setTagForFrame(_token, &viewport, tags, (uint)types.Length, 0);
    }

    private static (Resource, ResourceTag) Described(Image image, uint type, Resource* at, uint lifecycle) => (new Resource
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
    }, new ResourceTag
    {
        Base = BaseStructure.Of(ResourceTagType, 1),
        Resource = at,
        Type = type,
        Lifecycle = lifecycle,
        Extent = new Extent { Width = (uint)image.Width, Height = (uint)image.Height },
    });

    private static ViewportHandle Viewport() => new() { Base = BaseStructure.Of(ViewportHandleType, 1), Value = 0 };

    /// DLSS's mode for each of the Upscaling setting's steps: DLAA (Native), Max Quality, Balanced, Max Performance.
    private static readonly uint[] Modes = [6, 3, 2, 1];

    /// Builds the full-size picture with DLSS: its options for the step and output size, the scaling images tagged (the camera and the
    /// world's depth and motion already given: SetConstants, Tag), and the work recorded into cmd. Outside any render pass; every
    /// binding of cmd is to be made again after. Whether it ran.
    public static bool Evaluate(nint cmd, int step, Image color, Image output, Image? bias)
    {
        if (!DlssReady || _token is null)
            return false;
        var viewport = Viewport();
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

        var resources = stackalloc Resource[3];
        var tags = stackalloc ResourceTag[3];
        var count = 0u;
        foreach (var (image, type) in (ReadOnlySpan<(Image?, uint)>)[(color, ScalingInput), (output, ScalingOutput), (bias, BiasCurrentColor)])
            if (image is { } i)
            {
                (resources[count], tags[count]) = Described(i, type, &resources[count], 0);
                count++;
            }

        if (_setTagForFrame(_token, &viewport, tags, count, cmd) != 0)
            return false;
        var inputs = stackalloc BaseStructure*[1] { &viewport.Base };
        return _evaluateFeature(FeatureDlss, _token, inputs, 1, cmd) == 0;
    }

    /// Lets go of what DLSS made for its viewport (when it's no longer run, or its sizes change). With the GPU idle.
    public static void Release()
    {
        if (!DlssReady)
            return;
        var viewport = Viewport();
        _freeResources(FeatureDlss, &viewport);
    }

    private static bool _generationOn;
    private static uint _generationStatus;

    /// Frame generation turned on or off (one frame made between each two drawn), when that's changed. Before the frame's presented.
    public static void SetFrameGeneration(bool on)
    {
        if (!FrameGenerationReady || on == _generationOn)
            return;
        var viewport = Viewport();
        var options = new FrameGenerationOptions { Base = BaseStructure.Of(FrameGenerationOptionsType, 5), Mode = on ? 1u : 0u, FramesToGenerate = 1 };
        var result = _generationSetOptions(&viewport, &options);
        if (result == 0)
        {
            _generationOn = on;
            Log.Info($"Streamline: frame generation {(on ? "on" : "off")}");
        }
        else
            Log.Warn($"Streamline: frame generation couldn't be turned {(on ? "on" : "off")} (result {result})");
    }

    /// How many frames each frame drawn was presented as when last asked (itself and those made after it: 2 making one), while frame
    /// generation's on; else none.
    public static int Presented()
    {
        if (!_generationOn)
            return 0;
        var viewport = Viewport();
        var state = new FrameGenerationState { Base = BaseStructure.Of(FrameGenerationStateType, 4) };
        if (_generationGetState(&viewport, &state, null) != 0)
            return 0;
        // (Its status logged as it changes: 1 the screen's too small, 2 Reflex not seen, 4 the format, 8 the camera given's invalid.)
        if (state.Status != _generationStatus)
            Log.Warn($"Streamline: frame generation status {state.Status}");
        _generationStatus = state.Status;
        return (int)state.FramesPresented;
    }

    // ---- Streamline's structures (sl_struct.h, sl_core_types.h, sl_consts.h, sl_helpers_vk.h, sl_dlss.h, sl_dlss_g.h, sl_reflex.h), field
    // for field ----

    private static readonly Guid PreferencesType = new(0x1ca10965, 0xbf8e, 0x432b, 0x8d, 0xa1, 0x67, 0x16, 0xd8, 0x79, 0xfb, 0x14);
    private static readonly Guid FeatureRequirementsType = new(0x66714097, 0xac6d, 0x4bc6, 0x89, 0x15, 0x1e, 0x0f, 0x55, 0xa6, 0xb6, 0x1f);
    private static readonly Guid AdapterInfoType = new(0x0677315f, 0xa746, 0x4492, 0x9f, 0x42, 0xcb, 0x61, 0x42, 0xc9, 0xc3, 0xd4);
    private static readonly Guid VulkanInfoType = new(0x0eed6fd5, 0x82cd, 0x43a9, 0xbd, 0xb5, 0x47, 0xa5, 0xba, 0x2f, 0x45, 0xd6);
    private static readonly Guid ViewportHandleType = new(0x171b6435, 0x9b3c, 0x4fc8, 0x99, 0x94, 0xfb, 0xe5, 0x25, 0x69, 0xaa, 0xa4);
    private static readonly Guid DlssOptionsType = new(0x6ac826e4, 0x4c61, 0x4101, 0xa9, 0x2d, 0x63, 0x8d, 0x42, 0x10, 0x57, 0xb8);
    private static readonly Guid ConstantsType = new(0xdcd35ad7, 0x4e4a, 0x4bad, 0xa9, 0x0c, 0xe0, 0xc4, 0x9e, 0xb2, 0x3a, 0xfe);
    private static readonly Guid ResourceType = new(0x3a9d70cf, 0x2418, 0x4b72, 0x83, 0x91, 0x13, 0xf8, 0x72, 0x1c, 0x72, 0x61);
    private static readonly Guid ResourceTagType = new(0x4c6a5aad, 0xb445, 0x496c, 0x87, 0xff, 0x1a, 0xf3, 0x84, 0x5b, 0xe6, 0x53);
    private static readonly Guid FrameGenerationOptionsType = new(0xfac5f1cb, 0x2dfd, 0x4f36, 0xa1, 0xe6, 0x3a, 0x9e, 0x86, 0x52, 0x56, 0xc5);
    private static readonly Guid FrameGenerationStateType = new(0xcc8ac8e1, 0xa179, 0x44f5, 0x97, 0xfa, 0xe7, 0x41, 0x12, 0xf9, 0xbc, 0x61);
    private static readonly Guid ReflexOptionsType = new(0xf03af81a, 0x6d0b, 0x4902, 0xa6, 0x51, 0xc4, 0x96, 0x5e, 0x21, 0x54, 0x34);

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

    /// sl::DLSSGOptions (version 5): mode 0 off, 1 on; frames made between each two drawn; the rest left to Streamline (formats and
    /// sizes 0: worked out; reserved15 its default, invalid).
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameGenerationOptions
    {
        public BaseStructure Base;
        public uint Mode;
        public uint FramesToGenerate;
        public uint Flags;
        public uint DynamicResWidth, DynamicResHeight, NumBackBuffers, MvecDepthWidth, MvecDepthHeight, ColorWidth, ColorHeight;
        public uint ColorBufferFormat, MvecBufferFormat, DepthBufferFormat, HudLessBufferFormat, UiBufferFormat;
        public nint OnErrorCallback;
        public byte Reserved15;
        public uint QueueParallelismMode;
        public byte EnableUserInterfaceRecomposition;
        public float DynamicTargetFrameRate;

        public FrameGenerationOptions() => Reserved15 = 2;
    }

    /// sl::DLSSGState (version 4).
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameGenerationState
    {
        public BaseStructure Base;
        public ulong EstimatedVramUsage;
        public uint Status;
        public uint MinWidthOrHeight;
        public uint FramesPresented;
        public uint FramesToGenerateMax;
        public byte Reserved4;
        public byte VsyncSupportAvailable;
        public nint InputsProcessingCompletionFence;
        public ulong LastPresentInputsProcessingCompletionFenceValue;
        public byte DynamicSupported;
    }

    /// sl::ReflexOptions (version 1): mode 0 off, 1 low latency, 2 with boost.
    [StructLayout(LayoutKind.Sequential)]
    private struct ReflexOptions
    {
        public BaseStructure Base;
        public uint Mode;
        public uint FrameLimitUs;
        public byte UseMarkersToOptimize;
        public ushort VirtualKey;
        public uint IdThread;
    }

    /// VkWin32SurfaceCreateInfoKHR.
    [StructLayout(LayoutKind.Sequential)]
    private struct Win32SurfaceCreateInfo
    {
        public uint Type;
        public void* Next;
        public uint Flags;
        public nint Instance;
        public nint Window;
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
