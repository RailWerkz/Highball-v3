using RailWerkz.Core.IO;

namespace RailWerkz.Core.Logging;

/// Logs to stdout and to a file in the user's data folder, and keeps the last lines in memory for whatever shows them (the editor's
/// Console).
public static class Log
{
    public enum Level { Info, Warn, Error }

    /// A line kept in memory: its number (counting every line ever written), its level and its text as written.
    public readonly record struct Line(long Number, Level Level, string Text);

    private const int Kept = 1000;

    private static readonly Lock Gate = new();
    private static StreamWriter? _file;
    private static readonly Line[] Recent = new Line[Kept];

    /// How many lines have been written (the next line's number).
    public static long Written { get; private set; }

    public static void Init()
    {
        try
        {
            var path = Path.Combine(ContentPath.UserData, $"{ContentPath.AppName}.log");
            _file = new StreamWriter(path, false) { AutoFlush = true };
        }
        catch (IOException)
        {
            _file = null; // a second copy of the game has it open
        }
    }

    public static void Info(string text) => Write(Level.Info, text);
    public static void Warn(string text) => Write(Level.Warn, text);
    public static void Error(string text) => Write(Level.Error, text);

    public static void Write(Level level, string text)
    {
        var tag = level switch { Level.Info => "--", Level.Warn => "!!", _ => "XX" };
        var formatted = $"{DateTime.Now:HH:mm:ss} {tag} {text}";

        lock (Gate)
        {
            Console.WriteLine(formatted);
            _file?.WriteLine(formatted);
            Recent[Written % Kept] = new Line(Written, level, formatted);
            Written++;
        }
    }

    /// The kept lines numbered from on (those still kept), oldest first, added to into.
    public static void CopySince(long from, List<Line> into)
    {
        lock (Gate)
        {
            for (var n = Math.Max(from, Written - Kept); n < Written; n++)
                into.Add(Recent[n % Kept]);
        }
    }

    public static void Shutdown()
    {
        _file?.Dispose();
        _file = null;
    }
}
