using System.Diagnostics;
using Highball.App;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// A test: its steps, a frame's worth at a time (Step.Next, Step.For, Step.Until), its checks and pictures in the Run it's given.
public interface ITest
{
    string Name { get; }
    TimeSpan Longest { get; }
    IEnumerable<Step> Run(Run run);
}

/// What a test waits for before its next step: the next frame, some time, or something to come true (in time, or it fails).
public sealed record Step(double Seconds, Func<bool>? Done, string? What)
{
    public static Step Next => new(0.0, null, null);
    public static Step For(double seconds) => new(seconds, null, null);
    public static Step Until(Func<bool> done, double seconds, string what) => new(seconds, done, what);
}

/// Runs a test inside the game without changing it: the game started as its exe starts it, on this thread; the test stepped on the same
/// thread once a frame, by the GPU's own way of running something once a frame's done with (Gpu.Defer, asked again each time). Out of
/// time, the game's told to quit, and if it won't, the process ends.
public static class Runner
{
    private static IEnumerator<Step> _steps = null!;
    private static Run _run = null!;
    private static readonly Stopwatch Clock = new();
    private static Step _waiting = Step.Next;
    private static double _waitingSince;
    private static long _stamp = -1;
    private static bool _done;

    public static int Run(ITest test)
    {
        _run = new Run(test.Name);
        _steps = test.Run(_run).GetEnumerator();
        Clock.Start();
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(test.Longest);
            if (_done)
                return;
            _run.Fail($"Out of time after {test.Longest.TotalSeconds:0} s");
            Finish();
            Thread.Sleep(TimeSpan.FromSeconds(30));
            _run.Write();
            Environment.Exit(1);
        }) { IsBackground = true };
        watchdog.Start();
        Gpu.Defer(Tick);
        UseRealSettings();
        try
        {
            Game.Run([]);
        }
        catch (Exception e)
        {
            _run.Fail($"The game failed: {e}");
        }

        _done = true;
        // (A test stopped part way still puts back what it changed.)
        _steps.Dispose();
        _run.Write();
        return _run.Passed ? 0 : 1;
    }

    /// The player's own settings (graphics, weather, the date), as the game sees them run normally. Started from inside the Claude app,
    /// Windows hands the game a stale copy of %APPDATA% instead; read through the drive's admin share, the real file's copied over it.
    /// (Run normally, the two are the same file, and nothing's copied.)
    private static void UseRealSettings()
    {
        var seen = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Highball", "Settings.json");
        var real = $@"\\localhost\{seen[0]}$\{seen[3..]}";
        try
        {
            if (!File.Exists(real) || (File.Exists(seen) && File.ReadAllText(real) == File.ReadAllText(seen)))
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(seen)!);
            File.WriteAllBytes(seen, File.ReadAllBytes(real));
            _run.Note($"NOTE  Settings taken from {real}");
        }
        catch (Exception e)
        {
            _run.Note($"NOTE  Couldn't read the real settings ({e.Message}): using {seen}");
        }
    }

    /// Once a frame. (Not again within one frame: the game's last Gpu.Flush runs what's deferred till nothing's left, so asking again
    /// then would never end.)
    private static void Tick()
    {
        if (_done || Game.FrameStamp == _stamp)
            return;
        _stamp = Game.FrameStamp;
        try
        {
            Advance();
        }
        catch (Exception e)
        {
            _run.Fail($"The test failed: {e}");
            Finish();
        }

        if (!_done)
            Gpu.Defer(Tick);
    }

    private static void Advance()
    {
        Input.Frame();
        var now = Clock.Elapsed.TotalSeconds;
        if (_waiting.Done is { } until)
        {
            if (!until())
            {
                if (now - _waitingSince < _waiting.Seconds)
                    return;
                _run.Fail($"Waited {_waiting.Seconds:0} s for: {_waiting.What}");
                Finish();
                return;
            }
        }
        else if (now - _waitingSince < _waiting.Seconds)
            return;

        if (!_steps.MoveNext() || _run.Stopped)
        {
            Finish();
            return;
        }

        (_waiting, _waitingSince) = (_steps.Current, now);
    }

    private static void Finish()
    {
        _done = true;
        Game.Instance?.Quit();
    }
}
