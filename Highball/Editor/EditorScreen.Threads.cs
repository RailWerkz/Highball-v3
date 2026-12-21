using Brutal.ImGuiApi;
using Highball.Screens;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// View > Threads: the Thread Profiler (Screens.ThreadProfiler), as one of the editor's panels.
public sealed partial class EditorScreen
{
    private bool _showThreads;
    private readonly ThreadProfiler _threads = new();

    private void DrawThreadsWindow()
    {
        var width = S(560f);
        if (BeginPanel("Thread Profiler", ref width, ref _showThreads, ImGuiWindowFlags.MenuBar))
            _threads.Contents(width);
        ImGui.End();
    }
}
