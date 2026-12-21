using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The Thread Profiler, the editor's (View > Threads) and the game's (Developer > Thread profiler) alike. Every worker (World.Workers:
/// the main thread, each tile streamer's thread, each kind of job on the thread pool) as a row: its name, its priority, whether it's
/// running or idle, how long it worked in the last frame and the most it has in a frame; the main thread's steps (World.MainSteps)
/// under Main, indented, each its share of its time (a step's parts further in, each its share of the step's). Its menu: View (whether
/// idle workers are shown) and Reset (the most forgotten); the background workers' time last frame, all told, on the right.
public sealed class ThreadProfiler
{
    private bool _showIdle = true;

    public bool Shown { get; set; }

    /// The game's: a window of its own, as wide as it's made.
    public void Draw()
    {
        if (!Shown)
            return;
        var width = S(560f);
        ImGui.SetNextWindowPos(new float2(S(24f), S(60f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var shown = Shown;
        var open = ImGui.Begin("Thread Profiler", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.MenuBar);
        ImGui.PopStyleVar();
        Shown = shown;
        if (open)
            Contents(width);
        ImGui.End();
    }

    /// What's in it, width wide (in a window begun with a menu bar).
    public void Contents(float width)
    {
        var c = CultureInfo.InvariantCulture;
        // (Main, its steps, then the rest.)
        var listed = Workers.List;
        List<Worker> workers = [Workers.Main, .. listed.Where(w => w.IsStep), .. listed.Where(w => w != Workers.Main && !w.IsStep)];
        if (ImGui.BeginMenuBar())
        {
            if (ImGui.BeginMenu("View"))
            {
                ImGui.MenuItem("Show idle", "", ref _showIdle);
                ImGui.EndMenu();
            }

            if (ImGui.MenuItem("Reset"))
                Workers.Reset();
            var busy = string.Create(c, $"Workers {workers.Where(w => w != Workers.Main && !w.IsStep).Sum(w => w.Current):0.00}ms");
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
                if (!running && !worker.IsStep && !_showIdle)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var indent = 0f;
                for (var step = worker.IsStep ? worker : null; step is not null; step = step.Within)
                    indent += S(14f);
                if (indent > 0f)
                    ImGui.Indent(indent);
                ImGui.TextColored(worker.IsStep ? TextDim.Float4 : Text.Float4, worker.Name);
                if (indent > 0f)
                    ImGui.Unindent(indent);
                ImGui.TableNextColumn();
                ImGui.TextColored(TextDim.Float4, worker.Priority);
                ImGui.TableNextColumn();
                // (A step's run within the frame: never running when it's drawn.)
                if (!worker.IsStep)
                    ImGui.TextColored(running ? Accent.Float4 : TextDim.Float4, running ? "Running" : "Idle");
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, string.Create(c, $"{worker.Current:0.00}ms"));
                ImGui.TableNextColumn();
                ImGui.TextColored(Text.Float4, string.Create(c, $"{worker.Max:0.00}ms"));
            }

            ImGui.EndTable();
        }

    }
}
