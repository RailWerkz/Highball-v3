using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.VulkanApi;
using Highball.Screens;
using Highball.Session;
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
/// screens. Whatever players share goes through a session (Highball.Session): the game only shows it and sends
/// commands to it, whether its server is on a thread here (single player) or across the internet.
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

    public string GpuName => Gpu.Name;
    public string ApiVersion => Gpu.ApiVersion;

    public Screen? Top => _screens.Count > 0 ? _screens[^1] : null;

    /// The session this game is in (single player's local one, or one joined over the network), if any.
    public SessionClient? Session { get; private set; }
    private IDisposable? _sessionOwner;

    public static void Run(string[] args)
    {
        ContentPath.AppName = Title;
        DevArgs.Parse(args);
        using var game = new Game();
        Instance = game;
        game.Init();
        game.Loop();
    }

    private unsafe void Init()
    {
        Log.Init();
        Settings.Load();
        Log.Info($"{Title} {typeof(Game).Assembly.GetName().Version}, session protocol {Protocol.Version}");

        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var message);
            throw new InvalidOperationException($"GLFW: {code} {message}");
        }

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException("Vulkan is not available. Update the graphics driver.");

        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.ScaleToMonitor, 1);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = Title, Size = new int2(1600, 900) });

        var names = Glfw.GetRequiredInstanceExtensions(out var count);
        var extensions = new List<string>();
        for (var i = 0; i < count; i++)
            extensions.Add(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)names[i])!);

        Gpu.Init(extensions, instance =>
        {
            var result = Glfw.CreateWindowSurface(instance, _window, out var surface);
            return result == 0 ? surface : throw new InvalidOperationException($"Vulkan: no window surface ({result})");
        }, _window.FramebufferSize, VSyncWanted, DevArgs.Validation);

        _window.OnClose += _ => _quit = true;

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
            DescriptorPoolSize = 1024,
            MinAllocationSize = ByteSize.FromMegabytes(1),
        };
        _vulkanBackend = new VulkanBackend(in backend);
        Style.LoadFonts();
        Style.SetAccent(Settings.Current.Accent);
        Tween.ReduceMotion = Settings.Current.ReduceMotion;

        AudioEngine.Init();
        Push(DevArgs.SkipSplash ? new SplashScreen() : new BrutalScreen());
    }

    private static bool VSyncWanted => Settings.Current.VSync && !DevArgs.NoVSync;

    /// A texture for ImGui to draw. Remove it with RemoveTexture before disposing the texture.
    public ImTextureRef AddTexture(Texture2D texture) =>
        _vulkanBackend.AddTexture(texture.Sampler, texture.View, VkImageLayout.ShaderReadOnlyOptimal);

    public void RemoveTexture(ImTextureRef texture) => Gpu.Defer(() => _vulkanBackend.RemoveTexture(texture));

    /// Joins this game to a session; the one before (if any) is left. owner is what shuts it down (a LocalSession).
    public void UseSession(SessionClient client, IDisposable owner)
    {
        LeaveSession();
        Session = client;
        _sessionOwner = owner;
    }

    public void LeaveSession()
    {
        _sessionOwner?.Dispose();
        _sessionOwner = null;
        Session = null;
    }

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

    private void Loop()
    {
        while (!_quit && !_window.ShouldClose)
        {
            Glfw.PollEvents();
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
            Session?.Update();

            var top = Top;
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

            if (Gpu.BeginFrame(size))
            {
                Gpu.BeginPresentPass(new float4(Style.Background.R, Style.Background.G, Style.Background.B, 1f));
                _vulkanBackend.RenderDrawData(ImGui.GetDrawData(), Gpu.Cmd);
                Gpu.EndPresentPass();
                DevArgs.AfterRender(this, Time.Now);
                Gpu.EndFrame();
            }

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
        foreach (var screen in _screens)
            screen.Exit();
        LeaveSession();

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
