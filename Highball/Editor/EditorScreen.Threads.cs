using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// View > Threads: the Thread Profiler. Every worker (World.Workers: the main thread, each tile streamer's thread, each kind of job on
/// the thread pool) as a row: its name, its priority, whether it's running or idle, how long it worked in the last frame and the most it
/// has in a frame. Its menu: View (whether idle workers are shown) and Reset (the most forgotten); the background workers' time last
/// frame, all told, on the right.
public sealed partial class EditorScreen
{
    private bool _showThreads, _threadsShowIdle = true;

    private void DrawThreadsWindow()
    {
        var width = S(560f);
        if (!BeginPanel("Thread Profiler", width, ref _showThreads, ImGuiWindowFlags.MenuBar))
        {
            ImGui.End();
            return;
        }

        var c = CultureInfo.InvariantCulture;
        var workers = Workers.List;
        if (ImGui.BeginMenuBar())
        {
            if (ImGui.BeginMenu("View"))
            {
                ImGui.MenuItem("Show idle", "", ref _threadsShowIdle);
                ImGui.EndMenu();
            }

            if (ImGui.MenuItem("Reset"))
                Workers.Reset();
            var busy = string.Create(c, $"Workers {workers.Where(w => w != Workers.Main).Sum(w => w.Current):0.00}ms");
            // (Its right edge on the table's, as the table's numbers sit in their cells.)
            var style = ImGui.GetStyle();
            ImGui.SameLine(style.WindowPadding.X + width - style.CellPadding.X - ImGui.CalcTextSize(busy).X);
            ImGui.TextColored(TextDim.Float4, busy);
            ImGui.EndMenuBar();
        }

        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
        if (ImGui.BeginTable("##threads", 5, flags, new float2(width, 0f)))
        {
            ImGui.TableSetupColumn("Worker", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("Priority", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Current (ms)", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn("Max (ms)", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableHeadersRow();
            foreach (var worker in workers)
            {
                var running = worker == Workers.Main || worker.Running;
                if (!running && !_threadsShowIdle)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, worker.Name);
                ImGui.TableNextColumn();
                ImGui.TextColored(TextDim.Float4, worker.Priority);
                ImGui.TableNextColumn();
                ImGui.TextColored(running ? Accent.Float4 : TextDim.Float4, running ? "Running" : "Idle");
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, string.Create(c, $"{worker.Current:0.00}ms"));
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, string.Create(c, $"{worker.Max:0.00}ms"));
            }

            ImGui.EndTable();
        }

        ImGui.End();
    }
}
