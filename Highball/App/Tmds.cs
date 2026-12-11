using System.Diagnostics;
using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.VulkanApi;
using Highball.Net;
using Highball.Screens;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.Core.Time;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.App;

/// TMDS.exe: the dispatch board outside the game, in a window of the desktop's own (and as many more as are asked for), with nothing of
/// the world drawn or heard. It joins the game being played alone on this PC as a player joins a host (ClientLink, Protocol.AlonePort),
/// looked for till there is one and again when it's gone; or the game played with others it's told to (DispatchBoard.Connect). It's the route's track that's read, all of it, never its ground.
public sealed class Tmds : IDisposable
{
    public const string Title = "TMDS";

    /// How long between looks for a game (seconds).
    private const double LookEvery = 1.0;

    /// How long a frame takes at least (seconds): a board needs no more of them, whatever the screen's rate.
    private const double Frame = 1.0 / 60.0;

    /// The BRUTAL logo, shown at least Game.LogoShown as it starts (its licence).
    private Texture2D? _logo;
    private ImTextureRef _logoRef;
    private double _shownAt = double.NaN;

    private GlfwWindow _window = null!;
    private GlfwBackend _glfwBackend = null!;
    private VulkanBackend _vulkanBackend = null!;
    private ImGuiContextPtr _imgui;

    /// The game joined (or being joined), the route's track being read for it, and it once it's read.
    private ClientLink? _link;
    private Task<BoardRoute>? _reading;
    private BoardRoute? _route;
    private Simulation? _simulation;
    private double _lookAt;

    /// The game played with others it's told to join (none: one alone on this PC's looked for), whether that game's turned it away (it's
    /// not tried again), and who's dispatching in it.
    private (string Address, int Port)? _game;
    private bool _turnedAway;
    private ((string Address, int Port)? Game, bool Asked) _next;
    private DispatchLogin? _login;

    /// Why it isn't joined, where the game answered; and the board the last command was sent from.
    private string? _why;
    private DispatchBoard? _sent;

    /// The boards, by their numbers: the first in the program's window, the others each in its own.
    private readonly SortedDictionary<int, DispatchBoard> _boards = [];
    private readonly List<int> _wanted = [1];

    public static void Run()
    {
        using var tmds = new Tmds();
        tmds.Init();
        tmds.Loop();
    }

    private unsafe void Init()
    {
        // (The game's settings where it has none of its own yet; its own after that, so neither program writes over the other's.)
        ContentPath.AppName = Game.Title;
        Settings.Load();
        ContentPath.AppName = Title;
        Log.Init();
        Settings.Load();
        Log.Info($"{Title} {typeof(Tmds).Assembly.GetName().Version}");
        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var message);
            throw new InvalidOperationException($"GLFW: {code} {message}");
        }

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException("Vulkan is not available. Update the graphics driver.");
        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        Glfw.WindowHint(GlfwWindowHint.ScaleToMonitor, 1);
        Glfw.WindowHint(GlfwWindowHint.Visible, 0);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = Title, Size = new int2(1600, 900) });
        var names = Glfw.GetRequiredInstanceExtensions(out var count);
        var extensions = new List<string>();
        for (var i = 0; i < count; i++)
            extensions.Add(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)names[i])!);
        Gpu.Init(extensions, instance =>
        {
            var result = Glfw.CreateWindowSurface(instance, _window, out var surface);
            return result == 0 ? surface : throw new InvalidOperationException($"Vulkan: no window surface ({result})");
        }, Brutal.GlfwApi.Win32.Win32Extensions.GetWin32Window(_window), _window.FramebufferSize, vsync: true, validation: false, upscalers: false);

        _imgui = ImGui.CreateContext();
        ImGui.GetIO().IniFilename = default;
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
            DescriptorPoolSize = 256,
            MinAllocationSize = ByteSize.FromMegabytes(1),
        };
        _vulkanBackend = new VulkanBackend(in backend);
        PopOut.Init(_window);
        Style.LoadFonts();
        Style.SetAccent(Settings.Current.Accent);
        _logo = Texture2D.LoadFile(ContentPath.Get(BrutalScreen.LogoFile), false, true);
        _logoRef = _vulkanBackend.AddTexture(_logo.Sampler, _logo.View, VkImageLayout.ShaderReadOnlyOptimal);
    }

    private void Loop()
    {
        while (!_window.ShouldClose)
        {
            PopOut.BeforeEvents();
            Glfw.PollEvents();
            Time.Tick();
            var size = _window.FramebufferSize;
            var drawn = size.X > 0 && size.Y > 0 && !_window.IsIconified;
            var now = Stopwatch.GetTimestamp();
            var began = Time.Now;
            _glfwBackend.NewFrame();
            _vulkanBackend.NewFrame();
            PopOut.BeforeFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();

            Follow(ImGui.GetIO().DeltaTime, now);
            Style.Scale = Math.Clamp(Glfw.PrimaryMonitor.VideoMode.Height / 1080f, 0.6f, 2.5f) * Settings.Current.UiScale;
            var starting = double.IsNaN(_shownAt) || Time.Now - _shownAt < Game.LogoShown;
            if (starting)
                Logo(ImGui.GetBackgroundDrawList(ImGui.GetMainViewport()), ImGui.GetIO().DisplaySize);
            else
                Boards(drawn);

            ImGui.Render();
            // (Put away, the program's window has nothing drawn in it; its others still are.)
            if (drawn && Gpu.BeginFrame(size))
            {
                Gpu.BeginPresentPass(new float4(0f, 0f, 0f, 1f));
                _vulkanBackend.RenderDrawData(ImGui.GetDrawData(), Gpu.Cmd);
                Gpu.EndPresentPass();
                Gpu.EndFrame();
                if (double.IsNaN(_shownAt))
                    (_window.Visible, _shownAt) = (true, Time.Now);
            }

            ImGui.UpdatePlatformWindows();
            ImGui.RenderPlatformWindowsDefault();
            if (Frame - (Time.Now - began) is var spare and > 0.0)
                Thread.Sleep(TimeSpan.FromSeconds(spare));
        }
    }

    private void Logo(ImDrawListPtr draw, float2 size)
    {
        if (_logo is not { } logo)
            return;
        var fade = double.IsNaN(_shownAt) ? 0f : (float)Math.Clamp((Time.Now - _shownAt) / Game.LogoFade, 0.0, 1.0);
        var width = BrutalScreen.LogoWidth(size.X, Style.Scale);
        var half = new float2(width, width * logo.Height / logo.Width) * 0.5f;
        draw.AddImage(_logoRef, size * 0.5f - half, size * 0.5f + half, null, null, Rgba.White.WithAlpha(fade));
    }

    /// The boards drawn: those asked for opened, those closed let go of.
    private void Boards(bool drawn)
    {
        foreach (var number in _wanted)
        {
            var board = new DispatchBoard(number) { NewWindow = Another, Connect = (address, port) => Join((address, port)), Shown = true };
            if (_simulation is not null && _route is { } route)
                board.Open(route);
            _boards[number] = board;
        }

        _wanted.Clear();
        var connection = _simulation is not null ? "Connected" : _link is { Status: { } status } && (_link.Answered || _game is not null && _why is null) ? status : _why ?? "Disconnected";
        foreach (var (number, board) in _boards.ToList())
        {
            board.Login = _login;
            board.Disconnect = _game is null ? null : () => Join(null);
            if (number > 1 || drawn)
                board.Draw(number == 1 ? ImGui.GetIO().DisplaySize : new float2(1600f, 900f), _simulation, command =>
                {
                    _sent = board;
                    return _link?.Send(command);
                }, connection);
            if (!board.Shown)
            {
                board.Close();
                _boards.Remove(number);
            }
        }
    }

    /// One more window of it: the lowest number there's no board of.
    private void Another() => _wanted.Add(Enumerable.Range(2, int.MaxValue - 2).First(n => !_boards.ContainsKey(n) && !_wanted.Contains(n)));

    /// The game looked for, joined and followed.
    private void Follow(double seconds, long now)
    {
        if (_next.Asked)
        {
            Leave(null);
            (_game, _next, _turnedAway, _lookAt) = (_next.Game, default, false, Time.Now);
        }

        if (_link is null)
        {
            if (Time.Now < _lookAt || _turnedAway)
                return;
            _link = _game is var (address, port) ? new ClientLink(address, port) : new ClientLink(Session.Loopback, Protocol.AlonePort);
        }

        _simulation?.Advance(seconds);
        _link.Update(seconds, now);
        if (_link.Failed)
        {
            _turnedAway = _game is not null && _link.Answered && _simulation is null;
            Leave(_link.Answered || _game is not null ? _link.Status : null);
            return;
        }

        if (_link.TakeRefused() is { } refused)
            _sent?.Refused(refused);
        if (!_link.Ready || _simulation is not null)
            return;
        if (_reading is null)
        {
            TileFiles.Use(_link.Route!);
            var folder = TileFiles.RouteFolder;
            _reading = Task.Run(() =>
            {
                var track = new TrackNetwork(folder, Regions.Load(folder));
                track.Open();
                track.ReadAll();
                return BoardRoute.Of(track);
            });
        }

        if (!_reading.IsCompleted)
            return;
        if (!_reading.IsCompletedSuccessfully)
        {
            Log.Error($"Track: {_reading.Exception?.GetBaseException()}");
            Leave("The route's track couldn't be read");
            return;
        }

        _route = _reading.Result;
        _simulation = new Simulation(_route.Copy, remote: true);
        Weather.Current = _simulation.Weather;
        _link.Attach(_simulation);
        _why = null;
        _login = _game is null ? null : new DispatchLogin(() => _link?.Player ?? -1);
        foreach (var board in _boards.Values)
            board.Open(_route);
        Log.Info($"Joined the game on {_link.Route}");
    }

    /// Another game joined in place of this one (none: one alone on this PC's looked for).
    private void Join((string Address, int Port)? game) => _next = (game, true);

    /// The game gone: its boards emptied, and it's looked for again.
    private void Leave(string? why)
    {
        _link?.Dispose();
        _simulation?.Wrecks.Dispose();
        var left = _simulation is not null;
        (_link, _reading, _route, _simulation, _sent, _why, _lookAt) = (null, null, null, null, null, why, Time.Now + LookEvery);
        Weather.Current = null;
        SkyClock.Release();
        Tuning.Release();
        _login = null;
        if (!left)
            return;
        foreach (var board in _boards.Values)
            board.Close();
        _wanted.AddRange(_boards.Keys);
        _boards.Clear();
    }

    public void Dispose()
    {
        _link?.Dispose();
        _simulation?.Wrecks.Dispose();
        Gpu.Flush();
        if (_logo is not null)
        {
            _vulkanBackend.RemoveTexture(_logoRef);
            _logo.Dispose();
            Gpu.Flush();
        }

        _vulkanBackend?.Dispose();
        _glfwBackend?.Dispose();
        if (!_imgui.IsNull())
            ImGui.DestroyContext(_imgui);
        Gpu.Shutdown();
        _window?.Dispose();
        Glfw.Terminate();
        Log.Shutdown();
    }
}
