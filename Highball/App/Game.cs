using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.VulkanApi;
using Highball.Screens;
using Highball.World;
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

    /// Panning (or looking round) with the right button held, from a press over the view (not over a window): the interface left out
    /// of the pointer meanwhile, nothing on it hovered, sounded or clicked as the pointer passes over it.
    private bool _panning;
    private double _transitionAt = -10.0;

    /// How long a screen takes to come in (the deck darkened over it, lifting).
    private const float Transition = 0.35f;

    public string ApiVersion => Gpu.ApiVersion;

    public Screen? Top => _screens.Count > 0 ? _screens[^1] : null;

    public static void Run(string[] args)
    {
        ContentPath.AppName = Title;
        Launched.Start();
        using var game = new Game();
        Instance = game;
        try
        {
            game.Init();
            game.Loop();
        }
        catch
        {
            // (Its error's Program's to log: closed down without the graphics card (it may be what failed: a device lost), so nothing
            // thrown closing down takes its place.)
            game._failed = true;
            throw;
        }
    }

    /// Whether it stopped on an error: closed down without touching the graphics card.
    private bool _failed;

    /// Time since the game was started (seconds), which the splash and the BRUTAL screen are both timed from.
    private static readonly System.Diagnostics.Stopwatch Launched = new();
    public static double SinceLaunch => Launched.Elapsed.TotalSeconds;

    /// How long the BRUTAL logo takes to fade in from the start, and how long it shows at least (its licence: 2.5 seconds).
    public const double LogoFade = 0.4, LogoShown = 2.5;

    /// How long the game starting's music plays (seconds from the start; the BRUTAL screen shows its logos till it ends).
    public static double StartupMusic { get; private set; }

    /// How long after the first screen comes in the game's window is up and the splash card gone (seconds).
    public static double RevealAfter => Transition + HandOver;

    private unsafe void Init()
    {
        Log.Init();
        Settings.Load();
        Log.Info($"{Title} {typeof(Game).Assembly.GetName().Version}");
        // (Sound first, so there's music while the window, the GPU and its add-ons start.)
        AudioEngine.Init();
        AudioEngine.PlayMusic(MusicTrack.Startup);
        var music = Music.Length(MusicTrack.Startup) ?? 0.0;
        StartupMusic = music;

        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var message);
            throw new InvalidOperationException($"GLFW: {code} {message}");
        }

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException("Vulkan is not available. Update the graphics driver.");

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.ScaleToMonitor, 1);
        // (Hidden until its first frame's drawn: where it was left, and nothing white in it while the GPU and its add-ons start.)
        var restore = Settings.Current.WindowWidth > 0;
        Glfw.WindowHint(GlfwWindowHint.Visible, 0);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = Title, Size = _windowedSize });
        Splash.ShowAtOnce(Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window));
        if (restore)
            RestoreWindow();
        ShowSplash();

        var names = Glfw.GetRequiredInstanceExtensions(out var count);
        var extensions = new List<string>();
        for (var i = 0; i < count; i++)
            extensions.Add(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)names[i])!);

        FrameGeneration.Setting = Settings.Current.FrameGenerator; // (it says whose swapchain the GPU makes)
        Gpu.Starting = Splash.Status;
        Gpu.Init(extensions, instance =>
        {
            var result = Glfw.CreateWindowSurface(instance, _window, out var surface);
            return result == 0 ? surface : throw new InvalidOperationException($"Vulkan: no window surface ({result})");
        }, Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window), _window.FramebufferSize, VSyncWanted, false);
        Splash.Status("Setting up anti-aliasing");
        World.AntiAliasing.Apply(); // (before any texture's made: they're read as sharp as the share the world's drawn at needs)
        Gpu.Starting = null;

        _window.OnClose += _ => _quit = true;
        _window.OnChar += (_, _) => Keyboard.Feed();
        MouseInput.Attach(_window);

        Splash.Status("Loading the interface");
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
        PopOut.Init(_window);
        Style.LoadFonts();
        ApplyTheme();
        ApplyDisplay();

        Splash.Status("Opening the game window");
        Push(new BrutalScreen());
    }

    /// The VSync setting (set on the GPU each frame, off while frames are generated: Loop).
    private static bool VSyncWanted => Settings.Current.VSync;

    public void ApplyTheme()
    {
        Theme.Use(Settings.Current.Theme);
        Tween.ReduceMotion = Settings.Current.ReduceMotion;
    }

    // The window: where it was left, and fullscreen as a borderless window over the monitor (clicking onto another
    // window leaves it where it is instead of minimising it).
    private const int MinWindow = 200;
    private int2 _windowedSize = new(1600, 900);
    private int2 _windowedPosition = new(100, 100);
    private bool _borderless;
    private bool _maximizedBeforeFullscreen;

    /// Our splash card (Splash: SplashCard big, its picture fitted in it) in the middle of the screen the window will be on (the monitor
    /// it's on borderless, fullscreen's monitor fullscreen, the one under where it was left windowed), till the game's window is up.
    private const string SplashFile = "Menu/Images/Splash.png";
    public static readonly int2 SplashCard = new(1300, 900);

    private void ShowSplash()
    {
        var monitor = Display.Mode() == 2 ? Display.Device() : MonitorUnderWindow() ?? Glfw.PrimaryMonitor;
        var (mx, my, mw, mh) = (monitor.Position.X, monitor.Position.Y, monitor.VideoMode.Width, monitor.VideoMode.Height);
        var (w, h) = (Math.Min(SplashCard.X, mw), Math.Min(SplashCard.Y, mh));
        var pixels = World.ModelTextures.Decode(ContentPath.Get(SplashFile));
        if (!pixels.Image)
            return;
        var width = MathF.Min(w, (float)h * pixels.Width / Math.Max(pixels.Height, 1));
        Splash.Show((mx + (mw - w) / 2, my + (mh - h) / 2, w, h), [new(pixels.Rgba, pixels.Width, pixels.Height, width, 0.0, double.MaxValue)]);
    }

    /// The interface's scale on a screen so tall: to its height (1080 lines at 1), times the setting.
    private static float UiScale(float height) => Math.Clamp(height / 1080f, 0.6f, 2.5f) * Settings.Current.UiScale;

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
        s.WindowMaximized = _borderless || _window.IsFullscreen ? _maximizedBeforeFullscreen : _window.IsMaximised;
    }

    /// The window mode, and fullscreen's monitor, resolution and refresh rate, as they were last put into effect.
    private (int Mode, string Device, int Width, int Height, int Rate)? _display;

    /// The window put as the settings have it (Display): left as it is if nothing's changed since it last was. Back to windowed it's
    /// where it was left (maximized if it was).
    private void ApplyDisplay()
    {
        var mode = Display.Mode();
        var device = Display.Device();
        var resolution = Display.Resolution(device);
        var wanted = (mode, device.Name ?? "", resolution.Width, resolution.Height, Display.Rate(device, resolution));
        if (_display == wanted)
            return;
        _display = wanted;

        var windowed = !_borderless && !_window.IsFullscreen;
        if (windowed && mode != 0)
        {
            _maximizedBeforeFullscreen = _window.IsMaximised;
            if (_maximizedBeforeFullscreen)
                _window.Restore();
        }

        if (_borderless && mode != 1)
        {
            _borderless = false;
            _window.SetAttribute(GlfwWindowAttribute.Decorated, 1);
        }

        switch (mode)
        {
            case 1 when !_borderless && MonitorUnderWindow() is { } monitor:
            {
                if (_window.IsFullscreen)
                    _window.SetWindowed(_windowedPosition, _windowedSize);
                _borderless = true;
                _window.SetAttribute(GlfwWindowAttribute.Decorated, 0);
                var video = monitor.VideoMode;
                _window.SetWindowed(monitor.Position, new int2(video.Width, video.Height));
                break;
            }
            case 2:
                _window.SetFullscreen(device, new int2(wanted.Width, wanted.Height), wanted.Item5);
                break;
            case 0 when !windowed:
                _window.SetWindowed(_windowedPosition, _windowedSize);
                if (_maximizedBeforeFullscreen)
                    _window.Maximize();
                break;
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

    /// When this frame began, as the frame's time (ImGui's DeltaTime) was read (Stopwatch.GetTimestamp): the moment the game's clocks,
    /// run on by it, are at.
    public static long FrameStamp { get; private set; }

    private bool _cursorCaptured;

    /// Whether the window's been shown (once its first frame's drawn), and when; how long after the splash is taken away (its frames
    /// on the screen first).
    private bool _shown;
    private double _shownAt;
    private const double HandOver = 0.25;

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
            PopOut.BeforeEvents();
            Glfw.PollEvents();
            _frameClock.Restart();
            MouseInput.BeginFrame();
            ApplyDisplay();
            TrackWindow();
            Time.Tick();

            var size = _window.FramebufferSize;
            if (size.X <= 0 || size.Y <= 0 || _window.IsIconified)
            {
                Thread.Sleep(30);
                continue;
            }

            FrameStamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _glfwBackend.NewFrame();
            _vulkanBackend.NewFrame();
            PopOut.BeforeFrame();
            if (_panning)
                ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NoMouse;
            else
                ImGui.GetIO().ConfigFlags &= ~ImGuiConfigFlags.NoMouse;
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();
            Tween.BeginFrame(Time.RealDelta);

            var display = ImGui.GetIO().DisplaySize;
            Style.Scale = UiScale(display.Y);

            using (MainSteps.Audio.Begin())
                AudioEngine.Update();

            var top = Top;
            SetCursorCaptured(top?.CapturesMouse == true && _window.IsFocused);
            top?.Update(Time.RealDelta);

            // The deck: one transparent window over the whole display that every screen draws on.
            PopOut.KeepNextIn();
            ImGui.SetNextWindowPos(new float2(0f, 0f));
            ImGui.SetNextWindowSize(display);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking;
            ImGui.Begin("##deck"u8, flags);
            ImGui.Internal.BringWindowToDisplayBack(ImGui.Internal.GetCurrentWindow());
            var draw = ImGui.GetWindowDrawList();
            Keyboard.PointerBlocked = !ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            // (The view keeps the pointer while it's panned: the interface has none, so the deck isn't hovered either.)
            _panning = ImGui.IsMouseDown(ImGuiMouseButton.Right) && (_panning || (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !Keyboard.PointerBlocked));
            if (_panning)
                Keyboard.PointerBlocked = false;
            Keyboard.KeysBlocked = ImGui.GetIO().WantTextInput;

            var first = _screens.Count - 1;
            while (first > 0 && _screens[first].IsOverlay)
                first--;
            for (var i = Math.Max(0, first); i < _screens.Count; i++)
                _screens[i].Draw(draw, display);

            ImGui.End();
            ImGui.PopStyleVar(2);
            // (The sounds of ImGui's own controls, once every screen and window's drawn: the game's and the editor's alike.)
            WidgetSounds.Update();

            var fade = 1f - Tween.Progress(_transitionAt, Transition);
            if (fade > 0.001f)
                ImGui.GetForegroundDrawList().AddRectFilled(new float2(0f, 0f), display, Style.Background.WithAlpha(fade * 0.6f));

            using (MainSteps.Interface.Begin())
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
                var recording = MainSteps.Recording.Begin();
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
                var final = GpuTimers.Begin(Gpu.Cmd, "Final picture");
                top?.CompositeWorld(Gpu.Cmd);
                GpuTimers.End(Gpu.Cmd, final);
                var ui = GpuTimers.Begin(Gpu.Cmd, "Interface");
                _vulkanBackend.RenderDrawData(ImGui.GetDrawData(), Gpu.Cmd);
                GpuTimers.End(Gpu.Cmd, ui);
                Gpu.EndPresentPass();
                top?.AfterInterface(Gpu.Cmd);
                GpuTimers.End(Gpu.Cmd, span);
                recording.Dispose();
                cpu += _frameClock.Elapsed.TotalMilliseconds;
                GpuTimers.Drain(TakeGpuTime);
                Gpu.EndFrame();
                // (The interface's windows outside the game's, drawn after it: what they show of the world has just been. Each moved only as
                // it's drawn: moved before the game's frame, what's in it, the docking guides too, shook about as it was dragged.)
                ImGui.UpdatePlatformWindows();
                ImGui.RenderPlatformWindowsDefault();
                // (Shown once the BRUTAL screen's drawn in it, its way in done; the splash taken away a moment after, putting it in front.)
                if (_shown && Tween.Now - _shownAt >= HandOver)
                    Splash.Close(Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window));
                else if (!_shown && top is not null && Tween.Now - _transitionAt >= Transition)
                    (_window.Visible, _shown, _shownAt) = (true, true, Tween.Now);
            }
            else
            {
                ImGui.UpdatePlatformWindows();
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
        if (_failed)
        {
            // (What's kept saved, each step on its own; the card, the window and the rest left to the process's end.)
            foreach (var step in (Action[])[SaveWindow, () => _screens.ForEach(s => s.Exit()), AudioEngine.Shutdown, Settings.Save])
                try { step(); } catch (Exception e) { Log.Error($"Closing down after the error: {e.Message}"); }
            return;
        }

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
