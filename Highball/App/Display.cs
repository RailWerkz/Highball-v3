using Brutal.GlfwApi;
using RailWerkz.Core.Settings;

namespace Highball.App;

/// The monitors there are and what each can show, for the window mode (Settings.WindowMode) and fullscreen's device, resolution and
/// refresh rate: what's chosen where it's still there, the monitor's own where it isn't.
public static class Display
{
    public static readonly string[] Modes = ["Windowed", "Borderless", "Fullscreen"];

    /// The window mode chosen (Windowed if it's none of them), in the settings given (the ones in use, none given).
    public static int Mode(Settings? settings = null) => Math.Max(0, Array.IndexOf(Modes, (settings ?? Settings.Current).WindowMode));

    public static GlfwMonitor[] Monitors() => [.. Glfw.GetMonitors()];

    /// Fullscreen's monitor: the one by the name chosen, or the main one.
    public static GlfwMonitor Device(Settings? settings = null)
    {
        var name = (settings ?? Settings.Current).FullscreenDevice;
        var monitors = Monitors();
        var at = Array.FindIndex(monitors, m => m.Name == name);
        return at >= 0 ? monitors[at] : Glfw.PrimaryMonitor;
    }

    /// A monitor's resolutions, largest first.
    public static (int Width, int Height)[] Resolutions(GlfwMonitor monitor)
    {
        var list = new List<(int, int)>();
        foreach (var mode in monitor.VideoModes)
            if (!list.Contains((mode.Width, mode.Height)))
                list.Add((mode.Width, mode.Height));
        return [.. list.OrderByDescending(r => r.Item1 * r.Item2).ThenByDescending(r => r.Item1)];
    }

    /// The refresh rates a monitor has at a resolution, fastest first.
    public static int[] Rates(GlfwMonitor monitor, (int Width, int Height) resolution)
    {
        var list = new List<int>();
        foreach (var mode in monitor.VideoModes)
            if ((mode.Width, mode.Height) == resolution && !list.Contains(mode.RefreshRate))
                list.Add(mode.RefreshRate);
        return [.. list.OrderDescending()];
    }

    /// Fullscreen's resolution: the one chosen if its monitor has it, else the monitor's own.
    public static (int Width, int Height) Resolution(GlfwMonitor monitor, Settings? settings = null)
    {
        var s = settings ?? Settings.Current;
        return Resolutions(monitor).Contains((s.FullscreenWidth, s.FullscreenHeight)) ? (s.FullscreenWidth, s.FullscreenHeight)
            : (monitor.VideoMode.Width, monitor.VideoMode.Height);
    }

    /// Fullscreen's refresh rate: the one chosen if its monitor has it at that resolution, else the fastest it has there.
    public static int Rate(GlfwMonitor monitor, (int Width, int Height) resolution, Settings? settings = null)
    {
        var rates = Rates(monitor, resolution);
        var chosen = (settings ?? Settings.Current).FullscreenRefresh;
        return rates.Contains(chosen) ? chosen : rates.Length > 0 ? rates[0] : monitor.VideoMode.RefreshRate;
    }
}
