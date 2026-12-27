using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Pointers;
using Brutal.VulkanApi.Vma;
using RailWerkz.Core.Logging;

namespace RailWerkz.Vulkan;

/// The GPU: one Vulkan 1.3 instance and device, the window's swapchain, and the frames in flight.
///
/// A frame: BeginFrame (wait for the frame slot, acquire a swapchain image, start its command buffer), record into
/// Cmd (offscreen work first, then BeginPresentPass for what lands on screen), EndFrame (submit and present).
/// Anything the GPU may still be reading is released through Defer, which waits until that frame slot comes round.
public static unsafe class Gpu
{
    public const int FramesInFlight = 2;
    private const int Api13 = (1 << 22) | (3 << 12);

    public static Instance Instance { get; private set; } = null!;
    public static PhysicalDevice PhysicalDevice { get; private set; } = null!;
    public static DeviceEx Device { get; private set; } = null!;
    /// Where every buffer and image gets its memory: VMA, which carves them out of a few large blocks instead of
    /// a separate device allocation each. Made with the device and destroyed just before it.
    public static VmaAllocator Allocator { get; private set; } = null!;
    public static Queue Queue { get; private set; } = null!;
    public static int QueueFamily { get; private set; }

    public static string Name { get; private set; } = "UNKNOWN";
    public static string ApiVersion { get; private set; } = "";
    public static float MaxAnisotropy { get; private set; }

    /// Whether pipelines can draw their triangles' edges alone (PipelineDesc.Wireframe).
    public static bool Wireframe { get; private set; }

    /// The render pass that draws onto the swapchain image and leaves it ready to present.
    public static VkRenderPass PresentPass { get; private set; }
    public static VkFormat SwapchainFormat { get; private set; }
    public static int MinImageCount { get; private set; }
    public static int ImageCount => _images.Length;
    public static int2 Extent { get; private set; }

    /// The command buffer of the frame being recorded (between BeginFrame and EndFrame).
    public static CommandBuffer Cmd => _frames[_frame].Cmd;

    /// FIFO when on; mailbox (or immediate) when off. Takes effect on the next frame.
    public static bool VSync
    {
        get => _vsync;
        set
        {
            if (_vsync == value)
                return;

            _vsync = value;
            _swapchainDirty = true;
        }
    }

    private sealed class Frame
    {
        public VkCommandPool Pool;
        public CommandBuffer Cmd;
        public VkSemaphore ImageReady;
        public VkFence Fence;
    }

    private static readonly Frame[] _frames = new Frame[FramesInFlight];

    /// What's been let go of, and the last frame that could still be using it: the one it was let go in, or the one after, whose
    /// commands start with the uploads asked for in the one before.
    private static readonly Queue<(long LastUse, Action Release)> Retiring = new();
    private static long _frameNumber;
    private static VkSurfaceKHR _surface;
    private static bool _surfaceThroughStreamline;
    private static Func<nint, ulong> _createSurface = null!;
    private static nint _window;

    /// What makes the swapchain and presents: Vulkan itself, Streamline (its proxies: for DLSS and DLSS Frame Generation) or FSR frame
    /// generation's swapchain (when it's the frame generation picked).
    private enum Presenter { Vulkan, Streamline, Fsr }

    private static Presenter _presenter;

    private static Presenter Wanted => FrameGeneration.Mode == FrameGeneration.Fsr ? Presenter.Fsr
        : Streamline.Proxies is not null ? Presenter.Streamline : Presenter.Vulkan;
    private static VkDebugUtilsMessengerEXT _messenger;
    private static VkSwapchainKHR _swapchain;
    private static bool _noExclusiveFullscreen;
    private static bool _surfaceCapabilities2;

    private static bool InstanceSupports(string name)
    {
        var count = Brutal.VulkanApi.Vulkan.EnumerateInstanceExtensionProperties_Count(null);
        var properties = new VkExtensionProperties[count];
        Brutal.VulkanApi.Vulkan.EnumerateInstanceExtensionProperties_Write(null, properties);
        foreach (var p in properties)
        {
            var bytes = new ReadOnlySpan<byte>(p.ExtensionName, 256);
            var end = bytes.IndexOf((byte)0);
            if (System.Text.Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]) == name)
                return true;
        }

        return false;
    }
    private static VkImage[] _images = [];
    private static VkImageView[] _views = [];
    private static VkFramebuffer[] _framebuffers = [];
    private static VkSemaphore[] _renderFinished = [];
    private static VkCommandPool _oneShotPool;
    private static bool _vsync = true;
    private static bool _swapchainDirty;
    private static int _frame;
    private static int _image;

    /// instanceExtensions: what the window system needs (GLFW's list). createSurface: makes the window's surface from
    /// the VkInstance handle; window: its HWND, for frame generation's surface (Streamline has to know the window). The Frame
    /// generation setting's given first (FrameGeneration.Setting): it says whose swapchain's made.
    /// Each step of starting it as it begins, told (its name, as a player would read it), if anything's listening.
    public static Action<string>? Starting;

    public static void Init(IEnumerable<string> instanceExtensions, Func<nint, ulong> createSurface, nint window, int2 size, bool vsync, bool validation, bool upscalers = true)
    {
        (_vsync, _createSurface, _window) = (vsync, createSurface, window);
        if (upscalers)
        {
            Starting?.Invoke("Loading NVIDIA Streamline");
            Streamline.Start();
        }

        Starting?.Invoke("Starting Vulkan");
        CreateInstance(instanceExtensions, validation);
        _surface = new VkSurfaceKHR((nint)createSurface(Instance.VkHandle));
        PickPhysicalDevice();
        Streamline.Supports(PhysicalDevice.Handle);
        Starting?.Invoke("Opening the graphics card");
        CreateDevice();
        Streamline.Attach(Instance.Handle, PhysicalDevice.Handle, Device.Handle, QueueFamily);
        // (DLSS Frame Generation's swapchain needs the window's surface made through Streamline, which it can make only once told the
        // device: the one the GPU was picked with given up for it. Not for FSR frame generation's, which takes the window's own.)
        _presenter = Wanted;
        if (_presenter == Presenter.Streamline && Streamline.CreateSurface(Instance.Handle, window) is { } surface)
        {
            Instance.DestroySurfaceKHR(_surface, null);
            (_surface, _surfaceThroughStreamline) = (surface, true);
        }

        var poolInfo = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.TransientBit | VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = QueueFamily };
        _oneShotPool = Device.CreateCommandPool(in poolInfo, Device.VkAllocator);

        for (var i = 0; i < FramesInFlight; i++)
        {
            var frame = new Frame();
            var info = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = QueueFamily };
            frame.Pool = Device.CreateCommandPool(in info, Device.VkAllocator);
            frame.Cmd = Device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = frame.Pool, Level = VkCommandBufferLevel.Primary });
            var semaphore = new VkSemaphoreCreateInfo();
            frame.ImageReady = Device.CreateSemaphore(in semaphore, Device.VkAllocator);
            frame.Fence = Device.CreateFence(VkFenceCreateFlags.SignaledBit, Device.VkAllocator);
            _frames[i] = frame;
        }

        Starting?.Invoke("Setting up the display");
        CreateSwapchain(size);
        GpuTimers.Init();
    }

    private static void CreateInstance(IEnumerable<string> instanceExtensions, bool validation)
    {
        var extensions = new HashSet<string>(instanceExtensions);
        // (Streamline's features', all of them or none: without one they can't run, and Streamline's let go.)
        var streamline = Streamline.Requirements.Instance;
        if (streamline.All(InstanceSupports))
            extensions.UnionWith(streamline);
        else
            Streamline.Stop();
        var layers = new HashSet<string>();
        VulkanHelpers.AddPlatformRequiredExtensions(extensions);

        // Needed for VK_EXT_full_screen_exclusive (see CreateDevice), where there is one.
        _surfaceCapabilities2 = InstanceSupports("VK_KHR_get_surface_capabilities2");
        if (_surfaceCapabilities2)
            extensions.Add("VK_KHR_get_surface_capabilities2");

        validation &= VulkanHelpers.Validation.IsSupported;
        if (validation)
        {
            VulkanHelpers.AddDebugExtensions(extensions);
            VulkanHelpers.AddValidationLayers(layers);
        }

        fixed (byte* app = "Highball\0"u8)
        fixed (byte* engine = "RailWerkz\0"u8)
        {
            Instance = Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo { ApplicationName = app, EngineName = engine, ApiVersion = Api13 },
                Flags = VulkanHelpers.GetPlatformRequiredInstanceCreateFlags(),
                EnabledExtensions = extensions,
                EnabledLayers = layers,
            });
        }

        if (validation)
        {
            var info = VulkanHelpers.BuildDefaultDebugMessengerCreateInfo(new PfnVkDebugUtilsMessengerCallbackEXT(&OnValidation));
            _messenger = Instance.CreateDebugUtilsMessengerEXT(in info, null);
            Log.Info("Vulkan validation on");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Bool32 OnValidation(VkDebugUtilsMessageSeverityFlagsEXT severity, VkDebugUtilsMessageTypeFlagsEXT types, VkDebugUtilsMessengerCallbackDataEXT* data, void* user)
    {
        var message = Marshal.PtrToStringUTF8((nint)data->Message) ?? "";
        if ((severity & VkDebugUtilsMessageSeverityFlagsEXT.ErrorBitEXT) != 0)
            Log.Error($"Vulkan: {message}");
        else if ((severity & VkDebugUtilsMessageSeverityFlagsEXT.WarningBitEXT) != 0)
            Log.Warn($"Vulkan: {message}");
        return new Bool32(false);
    }

    /// A discrete GPU if there is one, with Vulkan 1.3, swapchains, and a graphics queue that can present.
    private static void PickPhysicalDevice()
    {
        PhysicalDevice? best = null;
        var bestScore = -1;
        var bestFamily = -1;

        foreach (var device in Instance.PhysicalDevices)
        {
            var properties = device.GetProperties();
            var name = VulkanDeviceInfo.GetDeviceName(device);
            if (properties.ApiVersion < Api13 || !device.SupportsExtension("VK_KHR_swapchain"u8))
            {
                Log.Info($"GPU {name}: skipped (needs Vulkan 1.3 and swapchains)");
                continue;
            }

            var family = device.FindQueueFamily(VkQueueFlags.GraphicsBit, VkQueueFlags.None);
            if (family < 0 || !(bool)device.GetSurfaceSupportKHR(family, _surface))
                continue;

            var score = properties.DeviceType switch
            {
                VkPhysicalDeviceType.DiscreteGpu => 3,
                VkPhysicalDeviceType.IntegratedGpu => 2,
                VkPhysicalDeviceType.VirtualGpu => 1,
                _ => 0,
            };

            if (score > bestScore)
            {
                best = device;
                bestScore = score;
                bestFamily = family;
            }
        }

        PhysicalDevice = best ?? throw new InvalidOperationException("No GPU with Vulkan 1.3 found. Update the graphics driver.");
        QueueFamily = bestFamily;

        var chosen = PhysicalDevice.GetProperties();
        Name = VulkanDeviceInfo.GetDeviceName(PhysicalDevice);
        ApiVersion = VulkanDeviceInfo.FormatApiVersion(chosen.ApiVersion);
        Log.Info($"GPU: {Name} // Vulkan {ApiVersion} // driver {VulkanDeviceInfo.FormatDriverVersion(in chosen)}");
    }

    /// The GPU's own memory (its device-local heaps): how much the game has in use, and how much the driver says it can have (bytes).
    public static (long Used, long Budget) VideoMemory()
    {
        var memory = PhysicalDevice.GetMemoryProperties();
        Span<VmaBudget> budgets = stackalloc VmaBudget[(int)memory.MemoryHeapCount];
        Allocator.GetHeapBudgets(budgets);
        var (used, budget) = (0L, 0L);
        for (var k = 0; k < budgets.Length; k++)
            if ((memory.MemoryHeaps[k].Flags & VkMemoryHeapFlags.DeviceLocalBit) != 0)
                (used, budget) = (used + (long)budgets[k].Usage, budget + (long)budgets[k].Budget);
        return (used, budget);
    }

    /// An image made out of the GPU's memory (Allocator), marked with its name (MemoryUse).
    public static ImageEx CreateImage(ImageEx.CreateInfo info)
    {
        var name = info.Name;
        var image = Allocator.CreateImage(info);
        MemoryUse.Mark(Allocator, image.AllocationInfo.AllocHandle, name);
        return image;
    }

    /// Whether a multisampled depth can be resolved to its greatest sample (VK_RESOLVE_MODE_MAX_BIT).
    public static bool DepthResolveNearest { get; private set; }

    /// Vulkan 1.3 core (dynamic rendering, synchronization2) plus the 1.2 pieces bindless rendering is built on.
    private static void CreateDevice()
    {
        var extensions = new HashSet<string>();
        VulkanHelpers.AddSwapchainExtensions(extensions);
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(extensions, PhysicalDevice);

        // Windows: told nothing, the driver may take a window covering the whole monitor into exclusive fullscreen
        // behind our back, and switching out of it when the window loses focus blanks every monitor for a moment.
        // With this the game is only ever a borderless window.
        _noExclusiveFullscreen = _surfaceCapabilities2 && PhysicalDevice.SupportsExtension("VK_EXT_full_screen_exclusive"u8);
        if (_noExclusiveFullscreen)
            extensions.Add("VK_EXT_full_screen_exclusive");

        // (What the driver says each heap can take and has in use, for VideoMemory; without it VMA guesses from its own allocations.)
        var memoryBudget = PhysicalDevice.SupportsExtension("VK_EXT_memory_budget"u8);
        if (memoryBudget)
            extensions.Add("VK_EXT_memory_budget");

        var supported = PhysicalDevice.GetFeatures();
        var v13 = new VkPhysicalDeviceVulkan13Features
        {
            DynamicRendering = new Bool32(true),
            Synchronization2 = new Bool32(true),
            Maintenance4 = new Bool32(true),
            ShaderDemoteToHelperInvocation = new Bool32(true), // discard in shaders built for 1.3
        };
        var v12 = new VkPhysicalDeviceVulkan12Features
        {
            Next = &v13,
            TimelineSemaphore = new Bool32(true),
            BufferDeviceAddress = new Bool32(true),
            ScalarBlockLayout = new Bool32(true),
            DescriptorIndexing = new Bool32(true),
            RuntimeDescriptorArray = new Bool32(true),
            DescriptorBindingPartiallyBound = new Bool32(true),
            DescriptorBindingVariableDescriptorCount = new Bool32(true),
            DescriptorBindingSampledImageUpdateAfterBind = new Bool32(true),
            DescriptorBindingUpdateUnusedWhilePending = new Bool32(true), // texture slots written while frames using others are in flight
            ShaderSampledImageArrayNonUniformIndexing = new Bool32(true),
        };
        var features = new VkPhysicalDeviceFeatures2 { Next = &v12 };
        features.Features.SamplerAnisotropy = supported.SamplerAnisotropy;
        features.Features.FillModeNonSolid = supported.FillModeNonSolid;
        Wireframe = (bool)supported.FillModeNonSolid;

        // The multisampled depth resolved to its nearest sample (reverse-Z: the greatest), so what reads it after the world sees
        // the surface in front at an edge, not whichever one sample 0 landed on.
        var resolve = new VkPhysicalDeviceDepthStencilResolveProperties();
        var properties = new VkPhysicalDeviceProperties2 { Next = &resolve };
        PhysicalDevice.GetProperties2(ref properties);
        DepthResolveNearest = (resolve.SupportedDepthResolveModes & VkResolveModeFlags.MaxBit) != 0;

        // (What Streamline's features ask for besides, if it's running and this GPU has it all; if not, frame generation's let go, then
        // DLSS, never the game.)
        var queues = 1;
        var familyCount = PhysicalDevice.GetQueueFamilyProperties_Count();
        var families = new VkQueueFamilyProperties[familyCount];
        PhysicalDevice.GetQueueFamilyProperties_Write(families);
        var has12 = new VkPhysicalDeviceVulkan12Features();
        var has13 = new VkPhysicalDeviceVulkan13Features { Next = &has12 };
        var has = new VkPhysicalDeviceFeatures2 { Next = &has13 };
        PhysicalDevice.GetFeatures2(ref has);
        for (var sl = Streamline.Requirements; sl.Device.Length + sl.Features12.Length + sl.Features13.Length + sl.Graphics + sl.Compute > 0; sl = Streamline.Requirements)
        {
            var missing = sl.Device.Where(e => !PhysicalDevice.SupportsExtension(e)).ToList();
            var extra = sl.Graphics + sl.Compute;
            if (missing.Count == 0 && families[QueueFamily].QueueCount >= 1 + extra
                && Enable(ref v12, has12, sl.Features12, missing) && Enable(ref v13, has13, sl.Features13, missing))
            {
                extensions.UnionWith(sl.Device);
                queues += extra;
                break;
            }

            Log.Info($"Streamline: this GPU lacks {(missing.Count > 0 ? string.Join(", ", missing) : "the queues asked for")}");
            if (!Streamline.Drop())
                break;
        }

        // (FSR frame generation's swapchain presents on a queue of its own and acquires its images on another, beside ours: taken from
        // whichever families have them free, those that do least else first, as AMD's own samples take them. Without both it isn't
        // offered.)
        var taken = new int[familyCount];
        taken[QueueFamily] = queues;
        var (present, acquire) = FsrFrameGeneration.Installed ? FrameGenerationQueues(families, taken) : (null, null);

        var priorities = stackalloc float[taken.Max()];
        for (var k = 0; k < taken.Max(); k++)
            priorities[k] = 1f;
        var queueInfos = stackalloc VkDeviceQueueCreateInfo[familyCount];
        var queueFamilies = 0;
        for (var f = 0; f < familyCount; f++)
            if (taken[f] > 0)
                queueInfos[queueFamilies++] = new VkDeviceQueueCreateInfo { QueueFamilyIndex = f, QueueCount = taken[f], QueuePriorities = priorities };

        Device = PhysicalDevice.CreateDevice(new DeviceEx.CreateInfo
        {
            Extensions = extensions,
            QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(queueInfos, queueFamilies),
            Next = new Ptr(&features),
        });
        if (present is { } p && acquire is { } a)
            FsrFrameGeneration.Queues((Device.GetQueue(p.Family, p.Index).Handle, p.Family), (Device.GetQueue(a.Family, a.Index).Handle, a.Family));

        Allocator = Device.CreateVmaAllocator(new VmaAllocatorCreateInfo
        {
            Flags = VmaAllocatorCreateFlags.BufferDeviceAddressBit // the device enables bufferDeviceAddress above
                    | (memoryBudget ? VmaAllocatorCreateFlags.ExtMemoryBudgetBit : 0),
            PhysicalDevice = PhysicalDevice.Handle,
            Device = Device.Handle,
            VulkanApiVersion = Api13,
        });

        Queue = Device.GetQueue(QueueFamily, 0);
        MaxAnisotropy = (bool)supported.SamplerAnisotropy ? MathF.Min(8f, PhysicalDevice.GetProperties().Limits.MaxSamplerAnisotropy) : 0f;
    }

    /// FSR frame generation's present queue (one that can present to the window, on a family that draws or computes if one has a queue
    /// free, else one that copies) and image-acquire queue (one that does nothing else if there is one, else not draw or compute, else
    /// not draw), as family and index, each counted in taken (queues already taken a family); none if either can't be had.
    private static ((int Family, int Index)? Present, (int Family, int Index)? Acquire) FrameGenerationQueues(VkQueueFamilyProperties[] families, int[] taken)
    {
        (int Family, int Index)? Take(Func<int, bool> fits)
        {
            for (var f = 0; f < families.Length; f++)
                if (taken[f] < families[f].QueueCount && fits(f))
                    return (f, taken[f]++);
            return null;
        }

        bool Can(int f, VkQueueFlags flags) => (families[f].QueueFlags & flags) != 0;
        bool Presents(int f) => (bool)PhysicalDevice.GetSurfaceSupportKHR(f, _surface);
        const VkQueueFlags draws = VkQueueFlags.GraphicsBit | VkQueueFlags.ComputeBit;
        var present = Take(f => Can(f, draws) && Presents(f)) ?? Take(f => Can(f, VkQueueFlags.TransferBit) && Presents(f));
        var acquire = Take(f => !Can(f, draws | VkQueueFlags.TransferBit)) ?? Take(f => !Can(f, draws)) ?? Take(f => !Can(f, VkQueueFlags.GraphicsBit));
        if (present is { } p && acquire is { } a)
            return (p, a);

        if (present is { } unused)
            taken[unused.Family]--;
        if (acquire is { } unusedToo)
            taken[unusedToo.Family]--;
        Log.Info("FSR frame generation: this GPU has no queues free for its swapchain");
        return (null, null);
    }

    /// Turns on each feature named (Vulkan's own names, as Streamline gives them) in wanted, if the GPU has it (in has); the names
    /// it hasn't added to missing. Whether it has them all.
    private static bool Enable<T>(ref T wanted, T has, string[] names, List<string> missing) where T : struct
    {
        object boxed = wanted;
        foreach (var name in names)
        {
            var field = typeof(T).GetField(char.ToUpperInvariant(name[0]) + name[1..]);
            if (field?.GetValue(has) is Bool32 supported && (bool)supported)
                field.SetValue(boxed, new Bool32(true));
            else
                missing.Add(name);
        }

        wanted = (T)boxed;
        return missing.Count == 0;
    }

    private static VkSurfaceFormatKHR ChooseFormat()
    {
        var count = PhysicalDevice.GetSurfaceFormatsKHR_Count(_surface);
        var formats = new VkSurfaceFormatKHR[count];
        PhysicalDevice.GetSurfaceFormatsKHR_Write(_surface, formats);

        // UNORM: ImGui's colours are already in display space, and the world will tonemap into it itself.
        foreach (var f in formats)
            if (f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm && f.ColorSpace == VkColorSpaceKHR.SRGBNonlinearKHR)
                return f;

        return formats[0];
    }

    private static VkPresentModeKHR ChoosePresentMode()
    {
        if (_vsync)
            return VkPresentModeKHR.FifoKHR;

        var count = PhysicalDevice.GetSurfacePresentModesKHR_Count(_surface);
        var modes = new VkPresentModeKHR[count];
        PhysicalDevice.GetSurfacePresentModesKHR_Write(_surface, modes);
        if (modes.Contains(VkPresentModeKHR.MailboxKHR))
            return VkPresentModeKHR.MailboxKHR;
        return modes.Contains(VkPresentModeKHR.ImmediateKHR) ? VkPresentModeKHR.ImmediateKHR : VkPresentModeKHR.FifoKHR;
    }

    private static void CreateSwapchain(int2 size)
    {
        var caps = PhysicalDevice.GetSurfaceCapabilitiesKHR(_surface);
        var format = ChooseFormat();

        // The surface says how big it is unless it leaves that to us (0xFFFFFFFF).
        var extent = caps.CurrentExtent.Width != -1
            ? caps.CurrentExtent
            : new VkExtent2D(Math.Clamp(size.X, caps.MinImageExtent.Width, caps.MaxImageExtent.Width), Math.Clamp(size.Y, caps.MinImageExtent.Height, caps.MaxImageExtent.Height));

        var imageCount = caps.MinImageCount + 1;
        if (caps.MaxImageCount > 0)
            imageCount = Math.Min(imageCount, caps.MaxImageCount);

        var old = _swapchain;
        var noExclusive = new Brutal.VulkanApi.Win32.VkSurfaceFullScreenExclusiveInfoEXT { FullScreenExclusive = Brutal.VulkanApi.Win32.VkFullScreenExclusiveEXT.DisallowedEXT };
        var info = new VkSwapchainCreateInfoKHR
        {
            Next = _noExclusiveFullscreen ? &noExclusive : null,
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            // TransferSrc: screenshots copy straight out of the swapchain image.
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            PreTransform = caps.CurrentTransform,
            CompositeAlpha = VkCompositeAlphaFlagsKHR.OpaqueBitKHR,
            PresentMode = ChoosePresentMode(),
            Clipped = new Bool32(true),
            OldSwapchain = old,
        };
        VkSwapchainKHR made = default;
        if (_presenter == Presenter.Streamline && Streamline.Proxies is { } sl && sl.CreateSwapchain(Device.Handle.VkHandle, &info, null, &made) is var result
            && result is not (VkResult.Success or VkResult.SuboptimalKHR))
        {
            // (Streamline couldn't make it: let go of it, and make the swapchain ourselves, the game as it is without it.)
            Log.Warn($"Streamline: no swapchain ({result}); DLSS and frame generation off");
            sl.DestroySwapchain(Device.Handle.VkHandle, old, null);
            (old, info.OldSwapchain) = (default, default);
            Streamline.Stop();
            _presenter = Presenter.Vulkan;
        }

        // (FSR frame generation's makes its own again in place, or, couldn't it, has let go of it: then ours, and next frame whose
        // swapchain's wanted now.)
        if (_presenter == Presenter.Fsr && !FsrFrameGeneration.Make(info, out made))
            (_presenter, old, info.OldSwapchain) = (Presenter.Vulkan, default, default);

        Streamline.Presenting = _presenter == Presenter.Streamline;
        if (_presenter == Presenter.Streamline && Streamline.Proxies is { } proxies)
        {
            _swapchain = made;
            if (!old.IsNull())
                proxies.DestroySwapchain(Device.Handle.VkHandle, old, null);
            _images = Images(proxies.GetSwapchainImages);
        }
        else if (_presenter == Presenter.Fsr)
        {
            _swapchain = made;
            _images = Images(FsrFrameGeneration.Functions.GetSwapchainImages);
        }
        else
        {
            _swapchain = Device.CreateSwapchainKHR(in info, Device.VkAllocator);
            if (!old.IsNull())
                Device.DestroySwapchainKHR(old, Device.VkAllocator);
            _images = new VkImage[Device.GetSwapchainImagesKHR_Count(_swapchain)];
            Device.GetSwapchainImagesKHR_Write(_swapchain, _images);
        }

        var count = _images.Length;

        if (PresentPass.IsNull())
        {
            SwapchainFormat = format.Format;
            MinImageCount = imageCount;
            PresentPass = CreatePresentPass(format.Format);
        }

        Extent = new int2(extent.Width, extent.Height);
        if (FrameGeneration.Any)
            CreateHudless(format.Format);
        _views = new VkImageView[count];
        _framebuffers = new VkFramebuffer[count];
        _renderFinished = new VkSemaphore[count];

        for (var i = 0; i < count; i++)
        {
            var view = new VkImageViewCreateInfo
            {
                Image = _images[i],
                ViewType = VkImageViewType._2D,
                Format = format.Format,
                SubresourceRange = Subresources.Full(VkImageAspectFlags.ColorBit),
            };
            _views[i] = Device.CreateImageView(in view, Device.VkAllocator);

            var attachment = _views[i];
            var framebuffer = new VkFramebufferCreateInfo
            {
                RenderPass = PresentPass,
                AttachmentCount = 1,
                Attachments = &attachment,
                Width = extent.Width,
                Height = extent.Height,
                Layers = 1,
            };
            _framebuffers[i] = Device.CreateFramebuffer(in framebuffer, Device.VkAllocator);

            var semaphore = new VkSemaphoreCreateInfo();
            _renderFinished[i] = Device.CreateSemaphore(in semaphore, Device.VkAllocator);
        }

        _swapchainDirty = false;
    }

    /// The swapchain's images, through Streamline's or FSR frame generation's own call.
    private static VkImage[] Images(delegate* unmanaged<nint, VkSwapchainKHR, uint*, VkImage*, VkResult> get)
    {
        uint count;
        Check(get(Device.Handle.VkHandle, _swapchain, &count, null), "swapchain images");
        var images = new VkImage[count];
        fixed (VkImage* written = images)
            Check(get(Device.Handle.VkHandle, _swapchain, &count, written), "swapchain images");
        return images;
    }

    /// The picture without the interface (the world as it's put on screen, nothing over it), the swapchain's size and format, for frame
    /// generation to tell what's the interface in the picture presented: its image, view, and the pass and framebuffer onto it.
    private static ImageEx _hudless;
    private static ImageViewEx _hudlessView;
    private static VkFramebuffer _hudlessFramebuffer;
    private static bool _hasHudless;
    private static VkRenderPass _hudlessPass;

    private static void CreateHudless(VkFormat format)
    {
        if (_hudlessPass.IsNull())
            _hudlessPass = CreatePresentPass(format, VkImageLayout.ShaderReadOnlyOptimal, VkPipelineStageFlags.AllCommandsBit);
        _hudless = CreateImage(new ImageEx.CreateInfo
        {
            Name = "frame.hudless",
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = Extent.X, Height = Extent.Y, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        _hudlessView = _hudless.CreateImageView(VkImageViewType._2D, Subresources.Full(VkImageAspectFlags.ColorBit), Device.VkAllocator);
        _hasHudless = true;
        var attachment = _hudlessView.VkImageView;
        var framebuffer = new VkFramebufferCreateInfo
        {
            RenderPass = _hudlessPass,
            AttachmentCount = 1,
            Attachments = &attachment,
            Width = Extent.X,
            Height = Extent.Y,
            Layers = 1,
        };
        _hudlessFramebuffer = Device.CreateFramebuffer(in framebuffer, Device.VkAllocator);
    }

    /// The picture without the interface as frame generation's told of it (read as a texture once drawn), when frame generation can run.
    public static Streamline.Image? Hudless => !_hasHudless ? null
        : new Streamline.Image(_hudless.VkImage, _hudlessView.VkImageView, VkImageLayout.ShaderReadOnlyOptimal, Extent.X, Extent.Y, SwapchainFormat,
            VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit);

    /// Starts the pass onto the picture without the interface, cleared to colour (what's drawn in the present pass under the
    /// interface is drawn the same here: its pipelines fit both). Only while Hudless is there.
    public static void BeginHudlessPass(float4 clear)
    {
        var value = new VkClearValue();
        value.Color.Float32 = clear;
        var info = new VkRenderPassBeginInfo
        {
            RenderPass = _hudlessPass,
            Framebuffer = _hudlessFramebuffer,
            RenderArea = new VkRect2D(Extent.X, Extent.Y),
            ClearValueCount = 1,
            ClearValues = &value,
        };
        Cmd.BeginRenderPass(in info, VkSubpassContents.Inline);
    }

    public static void EndHudlessPass() => Cmd.EndRenderPass();

    /// One colour attachment, cleared, finishing in the layout given (to present, or to be read), after whatever came before it in
    /// the stage given. ImGui's renderer needs a render pass object.
    public static VkRenderPass CreatePresentPass(VkFormat format, VkImageLayout final = VkImageLayout.PresentSrcKHR,
        VkPipelineStageFlags after = VkPipelineStageFlags.ColorAttachmentOutputBit)
    {
        var attachment = new VkAttachmentDescription
        {
            Format = format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = final,
        };
        var reference = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
        var subpass = new VkSubpassDescription { PipelineBindPoint = VkPipelineBindPoint.Graphics, ColorAttachmentCount = 1, ColorAttachments = &reference };
        var dependency = new VkSubpassDependency
        {
            SrcSubpass = -1, // VK_SUBPASS_EXTERNAL
            DstSubpass = 0,
            SrcStageMask = after,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
        };
        var info = new VkRenderPassCreateInfo
        {
            AttachmentCount = 1,
            Attachments = &attachment,
            SubpassCount = 1,
            Subpasses = &subpass,
            DependencyCount = 1,
            Dependencies = &dependency,
        };
        return Device.CreateRenderPass(in info, Device.VkAllocator);
    }

    private static void DestroySwapchainViews()
    {
        if (_hasHudless)
        {
            Streamline.Untag(Streamline.Hudless);
            Device.DestroyFramebuffer(_hudlessFramebuffer, Device.VkAllocator);
            _hudlessView.Dispose();
            _hudless.Dispose();
            _hasHudless = false;
        }

        for (var i = 0; i < _views.Length; i++)
        {
            Device.DestroyFramebuffer(_framebuffers[i], Device.VkAllocator);
            Device.DestroyImageView(_views[i], Device.VkAllocator);
            Device.DestroySemaphore(_renderFinished[i], Device.VkAllocator);
        }
    }

    private static void RecreateSwapchain(int2 size)
    {
        WaitIdle();
        DestroySwapchainViews();
        if (Wanted != _presenter)
            SwitchPresenter();
        CreateSwapchain(size);
    }

    /// Lets the swapchain go, and the window's surface, and makes the surface again for whose swapchain's wanted now (through
    /// Streamline for DLSS Frame Generation's): when the frame generation picked changes. With the GPU idle; the swapchain's made after.
    private static void SwitchPresenter()
    {
        DestroySwapchain();
        // (Through Streamline, if it made the surface and is still running: stopped, it has nothing to go through.)
        if (_surfaceThroughStreamline && Streamline.Proxies is not null)
            Streamline.DestroySurface(Instance.Handle, _surface);
        else
            Instance.DestroySurfaceKHR(_surface, null);
        _presenter = Wanted;
        if (_presenter == Presenter.Streamline && Streamline.CreateSurface(Instance.Handle, _window) is { } surface)
            (_surface, _surfaceThroughStreamline) = (surface, true);
        else
            (_surface, _surfaceThroughStreamline) = (new VkSurfaceKHR((nint)_createSurface(Instance.VkHandle)), false);
        Log.Info($"Vulkan: swapchain now made by {_presenter}");
    }

    /// Lets the swapchain go, through whoever made it.
    private static void DestroySwapchain()
    {
        if (_presenter == Presenter.Streamline && Streamline.Proxies is { } sl)
        {
            Streamline.SetFrameGeneration(false);
            sl.DestroySwapchain(Device.Handle.VkHandle, _swapchain, null);
        }
        else if (_presenter == Presenter.Fsr)
            FsrFrameGeneration.Release();
        else
            Device.DestroySwapchainKHR(_swapchain, Device.VkAllocator);
        _swapchain = default;
    }

    /// Waits for this frame slot, frees what it held, and acquires a swapchain image. False when there is nothing to
    /// draw on this frame (minimised, or the swapchain was just remade); skip the frame then.
    public static bool BeginFrame(int2 size)
    {
        if (size.X <= 0 || size.Y <= 0)
            return false;

        Streamline.Mark(Streamline.SimulationEnd);
        Streamline.Mark(Streamline.RenderSubmitStart);
        if (_swapchainDirty || size != Extent || Wanted != _presenter)
            RecreateSwapchain(size);

        var frame = _frames[_frame];
        Device.WaitForFence(frame.Fence, -1);

        // This slot's fence has passed, so every frame up to the one it last held has finished.
        var finished = _frameNumber - FramesInFlight;
        while (Retiring.TryPeek(out var next) && next.LastUse <= finished)
            Retiring.Dequeue().Release();

        VkResult result;
        try
        {
            var acquire = _presenter switch
            {
                Presenter.Streamline => Streamline.Proxies!.AcquireNextImage,
                Presenter.Fsr => FsrFrameGeneration.Functions.AcquireNextImage,
                _ => null,
            };
            if (acquire != null)
            {
                uint index;
                result = acquire(Device.Handle.VkHandle, _swapchain, ulong.MaxValue, frame.ImageReady, default, &index);
                _image = (int)index;
            }
            else
                result = Device.AcquireNextImageKHR(_swapchain, -1, frame.ImageReady, default, out _image);
        }
        catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR) // the wrapper throws this rather than returning it
        {
            result = e.Result;
        }

        if (result == VkResult.ErrorOutOfDateKHR)
        {
            RecreateSwapchain(size);
            return false;
        }

        if (result is not (VkResult.Success or VkResult.SuboptimalKHR))
            throw new InvalidOperationException($"Vulkan: acquire failed ({result})");

        Device.ResetFences([frame.Fence]);
        frame.Cmd.Reset(VkCommandBufferResetFlags.None);
        frame.Cmd.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        GpuTimers.BeginFrame(frame.Cmd, _frame);
        Buffers.FlushUploads(frame.Cmd);
        return true;
    }

    /// Starts the pass onto the swapchain image, cleared to colour.
    public static void BeginPresentPass(float4 clear)
    {
        var value = new VkClearValue();
        value.Color.Float32 = clear;
        var info = new VkRenderPassBeginInfo
        {
            RenderPass = PresentPass,
            Framebuffer = _framebuffers[_image],
            RenderArea = new VkRect2D(Extent.X, Extent.Y),
            ClearValueCount = 1,
            ClearValues = &value,
        };
        Cmd.BeginRenderPass(in info, VkSubpassContents.Inline);
    }

    public static void EndPresentPass() => Cmd.EndRenderPass();

    /// Submits the frame and presents it.
    public static void EndFrame()
    {
        var frame = _frames[_frame];
        frame.Cmd.End();

        var wait = frame.ImageReady;
        var stage = VkPipelineStageFlags.ColorAttachmentOutputBit;
        var signal = _renderFinished[_image];
        var cmd = frame.Cmd.Handle;
        var submit = new VkSubmitInfo
        {
            WaitSemaphoreCount = 1,
            WaitSemaphores = &wait,
            WaitDstStageMask = &stage,
            CommandBufferCount = 1,
            CommandBuffers = &cmd,
            SignalSemaphoreCount = 1,
            SignalSemaphores = &signal,
        };
        Queue.Submit([submit], frame.Fence);
        Streamline.Mark(Streamline.RenderSubmitEnd);

        var swapchain = _swapchain;
        var index = _image;
        var present = new VkPresentInfoKHR
        {
            WaitSemaphoreCount = 1,
            WaitSemaphores = &signal,
            SwapchainCount = 1,
            Swapchains = &swapchain,
            ImageIndices = &index,
        };
        VkResult result;
        Streamline.Mark(Streamline.PresentStart);
        try
        {
            var queuePresent = _presenter switch
            {
                Presenter.Streamline => Streamline.Proxies!.QueuePresent,
                Presenter.Fsr => FsrFrameGeneration.Functions.QueuePresent,
                _ => null,
            };
            result = queuePresent != null ? queuePresent(Queue.Handle.VkHandle, &present) : Queue.PresentKHR(present);
        }
        catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR)
        {
            result = e.Result;
        }

        Streamline.Mark(Streamline.PresentEnd);

        if (result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
            _swapchainDirty = true;
        else if (result != VkResult.Success)
            throw new InvalidOperationException($"Vulkan: present failed ({result})");

        foreach (var release in _deferred)
            Retiring.Enqueue((_frameNumber + 1, release));
        _deferred.Clear();
        _frameNumber++;
        _frame = (_frame + 1) % FramesInFlight;
    }

    /// What's been let go since the last frame was submitted: handed to that next frame's slot when it is, since the
    /// frames already in flight may still be using it.
    private static readonly List<Action> _deferred = [];

    /// Releases something once the GPU can no longer be using it: once the next frame submitted (and so every frame
    /// before it) has finished.
    public static void Defer(Action release) => _deferred.Add(release);

    /// Runs every deferred release now, and any those defer in turn (disposing one thing can let go of others).
    private static void RunDeferred()
    {
        while (_deferred.Count > 0)
        {
            var batch = _deferred.ToArray();
            _deferred.Clear();
            foreach (var release in batch)
                release();
        }
    }

    /// Records commands, runs them, and waits: for uploads at load time.
    public static void Submit(Action<CommandBuffer> record)
    {
        var cmd = Device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = _oneShotPool, Level = VkCommandBufferLevel.Primary });
        cmd.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        record(cmd);
        cmd.End();

        var fence = Device.CreateFence(VkFenceCreateFlags.None, Device.VkAllocator);
        var handle = cmd.Handle;
        var submit = new VkSubmitInfo { CommandBufferCount = 1, CommandBuffers = &handle };
        Queue.Submit([submit], fence);
        Device.WaitForFence(fence, -1);
        Device.DestroyFence(fence, Device.VkAllocator);
        Device.FreeCommandBuffers(_oneShotPool, [cmd]);
    }

    /// An image layout transition.
    public static void Barrier(CommandBuffer cmd, VkImage image, VkImageSubresourceRange range, VkImageLayout from, VkImageLayout to,
        VkPipelineStageFlags srcStage, VkPipelineStageFlags dstStage, VkAccessFlags srcAccess, VkAccessFlags dstAccess)
    {
        var barrier = new VkImageMemoryBarrier
        {
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = -1, // VK_QUEUE_FAMILY_IGNORED
            DstQueueFamilyIndex = -1,
            Image = image,
            SubresourceRange = range,
        };
        cmd.PipelineBarrier(srcStage, dstStage, VkDependencyFlags.None, [], [], [barrier]);
    }

    /// A Vulkan result from a call made through Streamline's proxies (which return it, where Brutal's own calls throw).
    private static void Check(VkResult result, string what)
    {
        if (result is not (VkResult.Success or VkResult.SuboptimalKHR or VkResult.Incomplete))
            throw new InvalidOperationException($"Vulkan: {what} failed ({result})");
    }

    public static void WaitIdle()
    {
        if (Device is null || Device.IsNull())
            return;

        // A lost GPU has nothing left to wait for. Throwing here would also replace, on the way out, the error that says what lost it.
        try
        {
            var result = Streamline.Proxies is { } sl ? sl.DeviceWaitIdle(Device.Handle.VkHandle) : VkResult.Success;
            if (result == VkResult.ErrorDeviceLost)
                Log.Error("Vulkan: device lost");
            else if (Streamline.Proxies is null)
                Device.WaitIdle();
            else
                Check(result, "wait");
        }
        catch (VkResultError e) when (e.Result == VkResult.ErrorDeviceLost)
        {
            Log.Error($"Vulkan: {e.Message}");
        }
    }

    /// Waits for the GPU and runs every deferred release now (before shutting down what they release into).
    public static void Flush()
    {
        WaitIdle();
        // (Each can let go of more of the other: run both until neither has anything left.)
        do
        {
            RunDeferred();
            while (Retiring.TryDequeue(out var retired))
                retired.Release();
        } while (_deferred.Count > 0);
    }

    /// Last thing before the device goes. Anything still allocated here was never disposed, so it gets named in the
    /// log rather than freed behind its owner's back.
    private static void DestroyAllocator()
    {
        if (Allocator is null)
            return;

        Allocator.CalculateStatistics(out var stats);
        var leaked = stats.Total.Statistics;
        if (leaked.AllocationCount > 0)
            Log.Warn($"Vulkan: {leaked.AllocationCount} allocations ({leaked.AllocationBytes.Bytes} bytes) still alive at shutdown");

        MemoryUse.Ending(() =>
        {
            Device.DestroyVmaAllocator(Allocator);
            Allocator = null!;
        });
    }

    public static void Shutdown()
    {
        if (Device is null)
            return;

        WaitIdle();
        // (Each can let go of more of the other: run both until neither has anything left.)
        do
        {
            RunDeferred();
            while (Retiring.TryDequeue(out var retired))
                retired.Release();
        } while (_deferred.Count > 0);

        foreach (var frame in _frames)
        {
            if (frame is null)
                continue;

            Device.DestroyFence(frame.Fence, Device.VkAllocator);
            Device.DestroySemaphore(frame.ImageReady, Device.VkAllocator);
            Device.DestroyCommandPool(frame.Pool, Device.VkAllocator);
        }

        GpuTimers.Shutdown();
        TextureBinding.Shutdown();
        DestroySwapchainViews();
        DestroySwapchain();
        if (_surfaceThroughStreamline && Streamline.Proxies is not null)
        {
            Streamline.DestroySurface(Instance.Handle, _surface);
            _surface = default;
        }

        var streamline = Streamline.Proxies is not null;
        Streamline.Stop();
        Device.DestroyRenderPass(PresentPass, Device.VkAllocator);
        if (!_hudlessPass.IsNull())
            Device.DestroyRenderPass(_hudlessPass, Device.VkAllocator);
        Device.DestroyCommandPool(_oneShotPool, Device.VkAllocator);
        DestroyAllocator();
        // (The driver crashes letting the device go once Streamline's run on it with another window's swapchain (the interface's windows
        // dragged out of the game's): left, with its instance, for Windows to take back as the game ends.)
        if (streamline)
            return;

        Device.Dispose();

        if (!_surface.IsNull())
            Instance.DestroySurfaceKHR(_surface, null);
        if (!_messenger.IsNull())
            Instance.DestroyDebugUtilsMessengerEXT(_messenger, null);
        Instance.Dispose();
    }
}
