using System.Text;

namespace Highball.Tests;

/// What a test found: its checks passed and failed, and the pictures it took, written to Tests/Results/<test>/ (emptied first).
public sealed class Run
{
    private readonly StringBuilder _log = new();
    private readonly object _lock = new();

    public string Folder { get; }
    public bool Passed { get; private set; } = true;

    /// A check's failed and the test should stop.
    public bool Stopped { get; private set; }

    public Run(string name)
    {
        Folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Tests", "Results", name));
        if (Directory.Exists(Folder))
            foreach (var file in Directory.GetFiles(Folder))
                File.Delete(file);
        Directory.CreateDirectory(Folder);
        Note($"{name}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    }

    public void Note(string text)
    {
        lock (_lock)
            _log.AppendLine(text);
        Console.WriteLine(text);
    }

    public void Pass(string what) => Note($"PASS  {what}");

    public void Fail(string what)
    {
        (Passed, Stopped) = (false, true);
        Note($"FAIL  {what}");
    }

    /// Passes or fails (and stops) as it's true.
    public bool Check(bool ok, string what)
    {
        if (ok)
            Pass(what);
        else
            Fail(what);
        return ok;
    }

    /// A picture of the game's window as it is now (name.png).
    public void Shot(string name, nint window = 0)
    {
        var path = Path.Combine(Folder, name + ".png");
        if (Screenshot.Take(path, window) is { } why)
            Note($"NOTE  No picture {name}: {why}");
        else
            Note($"SHOT  {path}");
    }

    public void Write()
    {
        lock (_lock)
            File.WriteAllText(Path.Combine(Folder, "result.txt"), _log.ToString() + (Passed ? "PASSED\n" : "FAILED\n"));
    }
}
