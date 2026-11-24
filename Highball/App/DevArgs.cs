using Brutal.ImGuiApi;
using System.Globalization;
using Brutal.StbApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.App;

/// Command-line switches for testing the game without anyone at the keyboard:
///   --skipsplash          straight past the BRUTAL logo
///   --shot SECONDS PATH   a PNG of the window that long after starting
///   --quit SECONDS        closes the game that long after starting
///   --novsync             frames as fast as they come
///   --validation          Vulkan's validation layers
///   --open SCREEN         after the splash: main, settings, credits, multiplayer, host, join or editor
///   --name NAME / --server ADDRESS / --port N   for host and join (not saved)
///   --tool NAME           the editor starts with this tool in hand
///   --look B S T M        with --pick, the picked track given that ballast, rail side, rail top and mat (in the session only)
///   --click SECONDS X Y   a left click at that place on the window, that long after starting
///   --key SECONDS KEY     a key pressed that long after starting (an ImGuiKey name; ctrl+ in front holds Ctrl)
/// With --quit the settings are only read, never saved, so test runs leave the player's alone.
public static class DevArgs
{
    private static readonly List<(double At, string Path)> Shots = [];
    private static readonly List<(double At, float X, float Y)> Clicks = [];
    private static readonly List<(double At, string Key)> Keys = [];

    public static string? Tool { get; private set; }
    private static double _quitAt = double.MaxValue;

    public static bool SkipSplash { get; private set; }
    public static bool NoVSync { get; private set; }
    public static bool Validation { get; private set; }
    public static string? Open { get; private set; }
    public static string? Name { get; private set; }
    public static string? Server { get; private set; }
    public static int? Port { get; private set; }

    /// --camera EAST NORTH HEIGHT YAW PITCH: where the editor's camera starts (plane metres, metres up, degrees).
    public static (double East, double North, double Height, float Yaw, float Pitch)? Camera { get; private set; }

    /// --view2d: the editor starts looking straight down.
    public static bool View2D { get; private set; }

    /// --pick LAT LON: the editor's Look tool picks the line nearest there once the route's in.
    public static (double Lat, double Lon)? Pick { get; private set; }

    /// --look BALLAST SIDE TOP MAT: with --pick, the picked track given that look in the session (TrackTags.Ballast, RailSide, RailTop, Mat;
    /// "-" for none).
    public static (string Ballast, string RailSide, string RailTop, string Mat)? Look { get; private set; }

    public static void Parse(string[] args)
    {
        var culture = CultureInfo.InvariantCulture;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--skipsplash":
                    SkipSplash = true;
                    break;
                case "--novsync":
                    NoVSync = true;
                    break;
                case "--validation":
                    Validation = true;
                    break;
                case "--shot" when i + 2 < args.Length:
                    Shots.Add((double.Parse(args[i + 1], culture), Path.GetFullPath(args[i + 2])));
                    i += 2;
                    break;
                case "--quit" when i + 1 < args.Length:
                    _quitAt = double.Parse(args[++i], culture);
                    RailWerkz.Core.Settings.Settings.ReadOnly = true;
                    break;
                case "--open" when i + 1 < args.Length:
                    Open = args[++i].ToLowerInvariant();
                    break;
                case "--name" when i + 1 < args.Length:
                    Name = args[++i];
                    break;
                case "--server" when i + 1 < args.Length:
                    Server = args[++i];
                    break;
                case "--camera" when i + 5 < args.Length:
                    Camera = (double.Parse(args[i + 1], culture), double.Parse(args[i + 2], culture), double.Parse(args[i + 3], culture),
                        float.Parse(args[i + 4], culture), float.Parse(args[i + 5], culture));
                    i += 5;
                    break;
                case "--view2d":
                    View2D = true;
                    break;
                case "--pick" when i + 2 < args.Length:
                    Pick = (double.Parse(args[i + 1], culture), double.Parse(args[i + 2], culture));
                    i += 2;
                    break;
                case "--look" when i + 4 < args.Length:
                    Look = (args[i + 1], args[i + 2], args[i + 3], args[i + 4]);
                    i += 4;
                    break;
                case "--tool" when i + 1 < args.Length:
                    Tool = args[++i];
                    break;
                case "--key" when i + 2 < args.Length:
                    Keys.Add((double.Parse(args[i + 1], culture), args[i + 2]));
                    i += 2;
                    break;
                case "--click" when i + 3 < args.Length:
                    Clicks.Add((double.Parse(args[i + 1], culture), float.Parse(args[i + 2], culture), float.Parse(args[i + 3], culture)));
                    i += 3;
                    break;
                case "--port" when i + 1 < args.Length:
                    Port = int.Parse(args[++i], culture);
                    break;
                default:
                    Log.Warn($"Unknown argument {args[i]}");
                    break;
            }
        }
    }

    /// After drawing, before the present: takes any screenshot that's due, and quits when it's time.
    public static void AfterRender(Game game, double now)
    {
        for (var i = Shots.Count - 1; i >= 0; i--)
        {
            if (Shots[i].At > now)
                continue;

            var path = Shots[i].Path;
            Shots.RemoveAt(i);
            Gpu.CaptureNextFrame((pixels, width, height) =>
            {
                for (var k = 3; k < pixels.Length; k += 4)
                    pixels[k] = 255;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Stb.WritePng(path, width, height, 4, pixels);
                Log.Info($"Screenshot: {path}");
            });
            break;
        }

        for (var i = Clicks.Count - 1; i >= 0; i--)
        {
            // The pointer goes there a moment before the button, as a hand would move it, so what it's over is known by then.
            if (Clicks[i].At - 0.25 <= now && Clicks[i].At > now)
                ImGui.GetIO().AddMousePosEvent(Clicks[i].X, Clicks[i].Y);
            if (Clicks[i].At > now)
                continue;
            var io = Brutal.ImGuiApi.ImGui.GetIO();
            io.AddMousePosEvent(Clicks[i].X, Clicks[i].Y);
            io.AddMouseButtonEvent(0, true);
            io.AddMouseButtonEvent(0, false);
            Log.Info($"Click: {Clicks[i].X}, {Clicks[i].Y}");
            Clicks.RemoveAt(i);
        }

        for (var i = Keys.Count - 1; i >= 0; i--)
        {
            if (Keys[i].At > now)
                continue;
            var io = ImGui.GetIO();
            var name = Keys[i].Key;
            var ctrl = name.StartsWith("ctrl+", StringComparison.OrdinalIgnoreCase);
            if (Enum.TryParse<ImGuiKey>(ctrl ? name[5..] : name, true, out var key))
            {
                if (ctrl)
                    io.AddKeyEvent(ImGuiKey.LeftCtrl, true);
                io.AddKeyEvent(key, true);
                io.AddKeyEvent(key, false);
                if (ctrl)
                    io.AddKeyEvent(ImGuiKey.LeftCtrl, false);
                Log.Info($"Key: {name}");
            }

            Keys.RemoveAt(i);
        }

        if (now > _quitAt)
            game.Quit();
    }
}
