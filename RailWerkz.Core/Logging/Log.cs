using RailWerkz.Core.IO;

namespace RailWerkz.Core.Logging;

/// Logs to stdout and to a file in the user's data folder.
public static class Log
{
    public enum Level { Info, Warn, Error }

    private static readonly Lock Gate = new();
    private static StreamWriter? _file;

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
        }
    }

    public static void Shutdown()
    {
        _file?.Dispose();
        _file = null;
    }
}
