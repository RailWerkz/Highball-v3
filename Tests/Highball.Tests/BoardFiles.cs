using Highball.World;

namespace Highball.Tests;

/// The route's board pages and subdivisions kept while a test puts its own in their place, and put back after (beside the test, so a
/// run that's killed before it puts them back is put right by the next).
internal sealed class BoardFiles : IDisposable
{
    private readonly string[] _files = [BoardPages.FileOf(TileFiles.RouteFolder), Subdivisions.FileOf(TileFiles.RouteFolder)];
    private readonly byte[]?[] _had;

    private static string Kept(int k) => Path.Combine(AppContext.BaseDirectory, $"boardpages-kept{k}.xml");

    public BoardFiles()
    {
        // (Not with the game open: what it saves meanwhile would be lost.)
        if (System.Diagnostics.Process.GetProcessesByName("Highball").Length > 0)
            throw new InvalidOperationException("The game's open: close it first.");
        _had = new byte[]?[_files.Length];
        for (var k = 0; k < _files.Length; k++)
        {
            if (File.Exists(Kept(k)))
                File.Copy(Kept(k), _files[k], true);
            else if (File.Exists(Kept(k) + ".none"))
                Recycle(_files[k]);
            _had[k] = File.Exists(_files[k]) ? File.ReadAllBytes(_files[k]) : null;
            if (_had[k] is { } bytes)
                File.WriteAllBytes(Kept(k), bytes);
            else
                File.WriteAllText(Kept(k) + ".none", "");
        }
    }

    public void Dispose()
    {
        for (var k = 0; k < _files.Length; k++)
        {
            if (_had[k] is { } bytes)
                File.WriteAllBytes(_files[k], bytes);
            else
                Recycle(_files[k]);
            File.Delete(_had[k] is not null ? Kept(k) : Kept(k) + ".none");
        }
    }

    private static void Recycle(string file)
    {
        if (File.Exists(file))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
