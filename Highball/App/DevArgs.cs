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
public static class DevArgs
{
    private static readonly List<(double At, string Path)> Shots = [];
    private static double _quitAt = double.MaxValue;

    public static bool SkipSplash { get; private set; }
    public static bool NoVSync { get; private set; }
    public static bool Validation { get; private set; }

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

        if (now > _quitAt)
            game.Quit();
    }
}
