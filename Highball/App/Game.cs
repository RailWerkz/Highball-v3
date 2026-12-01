using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.VulkanApi;
using Highball.Screens;
using RailWerkz.Core.Audio;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.Core.Time;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using RailWerkz.Vulkan;

namespace Highball.App;

/// The program: a GLFW window drawn with Vulkan 1.3, Dear ImGui for the interface, OpenAL for sound, and a stack of
/// screens.
public sealed class Game : IDisposable
{
    public const string Title = "Highball";

    public static Game Instance { get; private set; } = null!;

    private readonly List<Screen> _screens = [];
    private readonly List<Action> _deferred = [];
    private GlfwWindow _window = null!;
    private GlfwBackend _glfwBackend = null!;
    private VulkanBackend _vulkanBackend = null!;
    private ImGuiContextPtr _imgui;
    private bool _quit;
    private double _transitionAt = -10.0;

    public string ApiVersion => Gpu.ApiVersion;

    public Screen? Top => _screens.Count > 0 ? _screens[^1] : null;

    public static void Run(string[] args)
    {
        ContentPath.AppName = Title;
        using var game = new Game();
        Instance = game;
        game.Init();
        game.Loop();
    }

    private unsafe void Init()
    {
        Log.Init();
        Settings.Load();
        Log.Info($"{Title} {typeof(Game).Assembly.GetName().Version}");

        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var message);
            throw new InvalidOperationException($"GLFW: {code} {message}");
        }

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException("Vulkan is not available. Update the graphics driver.");

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.ScaleToMonitor, 1);
        // (Hidden until it's where it was left.)
        var restore = Settings.Current.WindowWidth > 0;
        if (restore)
            Glfw.WindowHint(GlfwWindowHint.Visible, 0);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = Title, Size = _windowedSize });
        if (restore)
            RestoreWindow();

        var names = Glfw.GetRequiredInstanceExtensions(out var count);
        var extensions = new List<string>();
        for (var i = 0; i < count; i++)
            extensions.Add(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)names[i])!);

        FrameGeneration.Setting = Settings.Current.FrameGenerator; // (it says whose swapchain the GPU makes)
        Gpu.Init(extensions, instance =>
        {
            var result = Glfw.CreateWindowSurface(instance, _window, out var surface);
            return result == 0 ? surface : throw new InvalidOperationException($"Vulkan: no window surface ({result})");
        }, Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window), _window.FramebufferSize, VSyncWanted, false);
        World.AntiAliasing.Apply(); // (before any texture's made: they're read as sharp as the share the world's drawn at needs)

        _window.OnClose += _ => _quit = true;
        _window.OnChar += (_, codepoint) => Keyboard.Feed(codepoint);
        MouseInput.Attach(_window);

        _imgui = ImGui.CreateContext();
        ImGui.GetIO().IniFilename = default;
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        _glfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.Vulkan);
        var backend = new VulkanBackend.CreateInfo
        {
            Device = Gpu.Device,
            GraphicsQueue = Gpu.Queue,
            RenderPass = Gpu.PresentPass,
            SubPass = 0,
            MinImageCount = Gpu.MinImageCount,
            ImageCount = Gpu.ImageCount,
            SampleCount = VkSampleCountFlags._1Bit,
            // (Room for every texture ImGui draws at once: the editor's map layers alone hold up to 4 x 320 tiles. Past it a second pool is
            // started, and a texture freed from it is freed against the first, which fails.)
            DescriptorPoolSize = 4096,
            MinAllocationSize = ByteSize.FromMegabytes(1),
        };
        _vulkanBackend = new VulkanBackend(in backend);
        Style.LoadFonts();
        ApplyTheme();
        if (Settings.Current.Fullscreen)
            SetFullscreen(true);

        AudioEngine.Init();
        Sfx.Register();
        Push(new BrutalScreen());
    }

    /// The VSync setting (set on the GPU each frame, off while frames are generated: Loop).
    private static bool VSyncWanted => Settings.Current.VSync;

    public void ApplyTheme()
    {
        Style.SetAccent(Settings.Current.Accent);
        Tween.ReduceMotion = Settings.Current.ReduceMotion;
    }

    // The window: where it was left, and fullscreen as a borderless window over the monitor (clicking onto another
    // window leaves it where it is instead of minimising it).
    private const int MinWindow = 200;
    private int2 _windowedSize = new(1600, 900);
    private int2 _windowedPosition = new(100, 100);
    private bool _borderless;
    private bool _maximizedBeforeFullscreen;

    private void RestoreWindow()
    {
        var s = Settings.Current;
        _windowedSize = new int2(Math.Max(s.WindowWidth, MinWindow), Math.Max(s.WindowHeight, MinWindow));
        _window.Size = _windowedSize;
        if (OnAScreen(s.WindowX, s.WindowY))
        {
            _windowedPosition = new int2(s.WindowX, s.WindowY);
            _window.Position = _windowedPosition;
        }

        if (s.WindowMaximized)
            _window.Maximize();
        _window.Visible = true;
    }

    private static unsafe bool OnAScreen(int x, int y)
    {
        foreach (var monitor in Glfw.GetMonitors())
        {
            monitor.GetMonitorWorkArea(out var at, out var size);
            if (x + MinWindow > at.X && x < at.X + size.X - MinWindow && y >= at.Y - MinWindow && y < at.Y + size.Y - MinWindow)
                return true;
        }

        return false;
    }

    private void TrackWindow()
    {
        if (_borderless || _window.IsFullscreen || _window.IsMaximised || _window.IsIconified)
            return;
        (_windowedSize, _windowedPosition) = (_window.Size, _window.Position);
    }

    private void SaveWindow()
    {
        var s = Settings.Current;
        (s.WindowWidth, s.WindowHeight, s.WindowX, s.WindowY) = (_windowedSize.X, _windowedSize.Y, _windowedPosition.X, _windowedPosition.Y);
        s.WindowMaximized = _borderless ? _maximizedBeforeFullscreen : _window.IsMaximised;
    }

    public void SetFullscreen(bool fullscreen)
    {
        if (fullscreen && !_borderless && MonitorUnderWindow() is { } monitor)
        {
            _maximizedBeforeFullscreen = _window.IsMaximised;
            if (_maximizedBeforeFullscreen)
                _window.Restore();
            _borderless = true;
            _window.SetAttribute(GlfwWindowAttribute.Decorated, 0);
            var mode = monitor.VideoMode;
            _window.SetWindowed(monitor.Position, new int2(mode.Width, mode.Height));
        }
        else if (!fullscreen && _borderless)
        {
            _borderless = false;
            _window.SetAttribute(GlfwWindowAttribute.Decorated, 1);
            _window.SetWindowed(_windowedPosition, _windowedSize);
            if (_maximizedBeforeFullscreen)
                _window.Maximize();
        }
    }

    /// How many times a second the monitor the window's on refreshes.
    public int RefreshRate => MonitorUnderWindow() is { VideoMode.RefreshRate: > 0 and var rate } ? rate : 60;

    private GlfwMonitor? MonitorUnderWindow()
    {
        var middle = _window.Position + _window.Size / 2;
        foreach (var monitor in Glfw.GetMonitors())
        {
            var (at, mode) = (monitor.Position, monitor.VideoMode);
            if (middle.X >= at.X && middle.X < at.X + mode.Width && middle.Y >= at.Y && middle.Y < at.Y + mode.Height)
                return monitor;
        }

        return Glfw.PrimaryMonitor;
    }

    /// A texture for ImGui to draw. Remove it with RemoveTexture before disposing the texture.
    public ImTextureRef AddTexture(Texture2D texture) =>
        _vulkanBackend.AddTexture(texture.Sampler, texture.View, VkImageLayout.ShaderReadOnlyOptimal);

    public void RemoveTexture(ImTextureRef texture) => Gpu.Defer(() => _vulkanBackend.RemoveTexture(texture));

    /// An image ImGui can draw that isn't a Texture2D (a world drawn offscreen).
    public ImTextureRef AddTexture(VkSampler sampler, VkImageView view) => _vulkanBackend.AddTexture(sampler, view, VkImageLayout.ShaderReadOnlyOptimal);

    // Screens. Changes wait for the end of the frame so a screen can replace itself mid-update.
    public void Push(Screen screen) => _deferred.Add(() =>
    {
        _screens.Add(screen);
        _transitionAt = Tween.Now;
        screen.Enter();
    });

    public void Pop() => _deferred.Add(() =>
    {
        if (_screens.Count == 0)
            return;
        var top = _screens[^1];
        _screens.RemoveAt(_screens.Count - 1);
        top.Exit();
        _transitionAt = Tween.Now;
        Top?.Resume();
    });

    public void Replace(Screen screen) => _deferred.Add(() =>
    {
        if (_screens.Count > 0)
        {
            var top = _screens[^1];
            _screens.RemoveAt(_screens.Count - 1);
            top.Exit();
        }

        _screens.Add(screen);
        _transitionAt = Tween.Now;
        screen.Enter();
    });

    public void Quit() => _quit = true;

    /// What a frame costs the CPU (everything but waiting for the GPU) and the GPU itself, in milliseconds, smoothed.
    public float CpuMs { get; private set; }

    /// What the last frame cost the CPU, not smoothed (milliseconds).
    public float FrameCpuMs { get; private set; }
    public float GpuMs { get; private set; }

    /// What each timed part of a frame costs the GPU (its name, in milliseconds, smoothed), in the order they're first timed: those
    /// timed by name (GpuTimers.Begin with a string), and the interface; only those timed in the last PassKept seconds (a part no
    /// longer drawn drops out).
    public IEnumerable<(string Name, float Milliseconds)> GpuPasses =>
        _gpuPasses.Where(p => Time.Now - p.Seen < PassKept).Select(p => (p.Name, p.Milliseconds));

    private readonly List<(string Name, float Milliseconds, double Seen)> _gpuPasses = [];
    private const double PassKept = 1.0;

    private void TakeGpuTime(object owner, float ms)
    {
        if (owner == FrameSpan)
        {
            GpuMs += (ms - GpuMs) * 0.1f;
            return;
        }

        if (owner is not string name)
            return;
        var k = _gpuPasses.FindIndex(p => p.Name == name);
        if (k < 0)
            _gpuPasses.Add((name, ms, Time.Now));
        else
            _gpuPasses[k] = (name, _gpuPasses[k].Milliseconds + (ms - _gpuPasses[k].Milliseconds) * 0.1f, Time.Now);
    }

    private static readonly object FrameSpan = new();
    private readonly System.Diagnostics.Stopwatch _frameClock = new();

    private bool _cursorCaptured;

    private void SetCursorCaptured(bool captured)
    {
        if (captured == _cursorCaptured)
            return;
        _cursorCaptured = captured;
        Glfw.PInvoke.SetInputMode(_window, Glfw.Constants.GLFW_CURSOR, captured ? Glfw.Constants.GLFW_CURSOR_DISABLED : Glfw.Constants.GLFW_CURSOR_NORMAL);
        if (Glfw.PInvoke.RawMouseMotionSupported() != 0)
            Glfw.PInvoke.SetInputMode(_window, Glfw.Constants.GLFW_RAW_MOUSE_MOTION, captured ? 1 : 0);
        MouseInput.SetCaptured();
    }

    private void Loop()
    {
        while (!_quit && !_window.ShouldClose)
        {
            Streamline.BeginFrame();
            Glfw.PollEvents();
            _frameClock.Restart();
            MouseInput.BeginFrame();
            TrackWindow();
            Time.Tick();

            var size = _window.FramebufferSize;
            if (size.X <= 0 || size.Y <= 0 || _window.IsIconified)
            {
                Thread.Sleep(30);
                continue;
            }

            _glfwBackend.NewFrame();
            _vulkanBackend.NewFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();
            Tween.BeginFrame(Time.RealDelta);

            var display = ImGui.GetIO().DisplaySize;
            Style.Scale = Math.Clamp(display.Y / 1080f, 0.6f, 2.5f) * Settings.Current.UiScale;

            AudioEngine.Update();

            var top = Top;
            SetCursorCaptured(top?.CapturesMouse == true && _window.IsFocused);
            top?.Update(Time.RealDelta);

            // The deck: one transparent window over the whole display that every screen draws on.
            ImGui.SetNextWindowPos(new float2(0f, 0f));
            ImGui.SetNextWindowSize(display);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse;
            ImGui.Begin("##deck"u8, flags);
            ImGui.Internal.BringWindowToDisplayBack(ImGui.Internal.GetCurrentWindow());
            var draw = ImGui.GetWindowDrawList();
            Keyboard.PointerBlocked = !ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            Keyboard.KeysBlocked = ImGui.GetIO().WantTextInput;

            var first = _screens.Count - 1;
            while (first > 0 && _screens[first].IsOverlay)
                first--;
            for (var i = Math.Max(0, first); i < _screens.Count; i++)
                _screens[i].Draw(draw, display);

            ImGui.End();
            ImGui.PopStyleVar(2);

            var fade = 1f - Tween.Progress(_transitionAt, 0.35f, Ease.OutCubic);
            if (fade > 0.001f)
                ImGui.GetForegroundDrawList().AddRectFilled(new float2(0f, 0f), display, Style.Background.WithAlpha(fade * 0.6f));

            ImGui.Render();
            Keyboard.EndFrame();

            // (Frames generated between those drawn only where the world fills the screen, by whichever the setting picks (the GPU
            // switching to its swapchain as the frame begins); VSync off while they are, as DLSS Frame Generation needs: it paces what it
            // presents itself.)
            FrameGeneration.Setting = Settings.Current.FrameGenerator;
            FrameGeneration.Generating = top?.GeneratesFrames == true && FrameGeneration.Mode != FrameGeneration.Off;
            Gpu.VSync = VSyncWanted && !FrameGeneration.Generating;
            var cpu = _frameClock.Elapsed.TotalMilliseconds;
            if (Gpu.BeginFrame(size))
            {
                _frameClock.Restart();
                var span = GpuTimers.Begin(Gpu.Cmd, FrameSpan);
                top?.RenderWorld(Gpu.Cmd);
                var clear = new float4(Style.Background.R, Style.Background.G, Style.Background.B, 1f);
                if (FrameGeneration.Generating && Gpu.Hudless is { } hudless)
                {
                    // (The world as it's put on screen without the interface, for frame generation to tell the interface apart.)
                    var picture = GpuTimers.Begin(Gpu.Cmd, "Picture for frame generation");
                    Gpu.BeginHudlessPass(clear);
                    top!.CompositeWorld(Gpu.Cmd);
                    Gpu.EndHudlessPass();
                    GpuTimers.End(Gpu.Cmd, picture);
                    if (Streamline.Generating)
                        Streamline.Tag(Gpu.Cmd.Handle.VkHandle, (hudless, Streamline.Hudless));
                }

                FrameGeneration.BeforePresent();
                Gpu.BeginPresentPass(clear);
                top?.CompositeWorld(Gpu.Cmd);
                var ui = GpuTimers.Begin(Gpu.Cmd, "Interface");
                _vulkanBackend.RenderDrawData(ImGui.GetDrawData(), Gpu.Cmd);
                GpuTimers.End(Gpu.Cmd, ui);
                Gpu.EndPresentPass();
                GpuTimers.End(Gpu.Cmd, span);
                cpu += _frameClock.Elapsed.TotalMilliseconds;
                GpuTimers.Drain(TakeGpuTime);
                Gpu.EndFrame();
            }

            FrameCpuMs = (float)cpu;
            CpuMs += ((float)cpu - CpuMs) * 0.1f;

            // Changes can queue more changes (a screen pushing another as it enters); run until there are none.
            while (_deferred.Count > 0)
            {
                var changes = _deferred.ToArray();
                _deferred.Clear();
                foreach (var change in changes)
                    change();
            }
        }
    }

    public void Dispose()
    {
        SaveWindow();
        foreach (var screen in _screens)
            screen.Exit();

        AudioEngine.Shutdown();
        Gpu.Flush();
        _vulkanBackend?.Dispose();
        _glfwBackend?.Dispose();
        if (!_imgui.IsNull())
            ImGui.DestroyContext(_imgui);
        Gpu.Shutdown();
        _window?.Dispose();
        Glfw.Terminate();
        Settings.Save();
        Log.Shutdown();
    }
}
