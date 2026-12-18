using System.Globalization;
using System.Text;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The Game menu's Save & Load, alone or hosting (Sim.WorldSaves): a name typed and Save writes the world under it (over one of that
/// name); the route's saves listed under that, newest first: Load (or a double-click) puts the one picked in place of what's running,
/// Delete takes it to the Recycle Bin. The world's also saved as Autosave every AutosaveEvery, written in the background.
public sealed class SavesWindow : IDisposable
{
    /// How often the world's saved as Autosave (seconds of play).
    public const double AutosaveEvery = 600.0;

    private bool _shown;
    private ImInputString _name = new(WorldSaves.LongestName * 4 + 1, []);
    private string? _picked;
    private string? _said;
    private bool _failed;
    private double _sinceAutosave;
    private List<WorldSaveFile>? _listed;

    /// Saves written off the main thread (the world taken down on it, quickly: WorldSaves.Take).
    private readonly JobStream _writing = new("Saves", 0.05);
    private volatile string? _written;
    private volatile bool _writeFailed;

    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            _listed = null;
            Sfx.Toggle();
        }
    }

    /// Once a frame, alone or hosting, the world running: Autosave written when it's due.
    public void Update(double dt, Simulation simulation, string route)
    {
        if (_written is { } written)
        {
            (_said, _failed, _written, _listed) = (written, _writeFailed, null, null);
        }

        _sinceAutosave += dt;
        if (_sinceAutosave >= AutosaveEvery && !_writing.Busy)
        {
            _sinceAutosave = 0.0;
            Write(simulation, route, WorldSaves.Autosave);
        }
    }

    /// The world taken down now and written in the background under a name.
    private void Write(Simulation simulation, string route, string name)
    {
        var save = WorldSaves.Take(simulation, route);
        _writing.TryRun([(new Job("Save", () =>
        {
            var why = WorldSaves.Write(route, name, save);
            _writeFailed = why is not null;
            _written = why is null ? $"Saved as {name}" : $"Not saved: {why}";
        }), 1)]);
    }

    public void Draw(float2 size, Simulation simulation, string route)
    {
        if (!_shown)
            return;
        var width = S(420f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.22f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin("Save & Load###saves", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var saves = _listed ??= WorldSaves.All(route);
            var name = WorldSaves.Fit(_name.ToString());
            var taken = saves.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            var picked = saves.FirstOrDefault(s => s.Name == _picked);

            var button = S(100f);
            ImGui.SetNextItemWidth(width - button - S(6f));
            ImGui.InputTextWithHint("##savename"u8, "Name"u8, _name, ImGuiInputTextFlags.None, null, IntPtr.Zero);
            ImGui.SameLine();
            ImGui.BeginDisabled(name.Length == 0 || _writing.Busy);
            if (ImGui.Button((taken ? "Save over" : "Save") + "##save", new float2(button, 0f)))
            {
                Write(simulation, route, name);
                _picked = name;
                _name = new ImInputString(WorldSaves.LongestName * 4 + 1, Encoding.UTF8.GetBytes(""));
            }

            ImGui.EndDisabled();

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            var load = false;
            if (ImGui.BeginChild("##savelist", new float2(width, S(320f)), ImGuiChildFlags.Borders))
                foreach (var save in saves)
                {
                    var when = save.Saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
                    if (ImGui.Selectable($"{save.Name}##{save.Name}", save == picked, ImGuiSelectableFlags.AllowDoubleClick))
                    {
                        (_picked, picked) = (save.Name, save);
                        load = ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                    }

                    ImGui.SameLine(width - ImGui.CalcTextSize(when).X - S(12f));
                    ImGui.TextColored(TextDim.Float4, when);
                }

            ImGui.EndChild();
            ImGui.PopStyleVar();

            var half = new float2((width - S(6f)) / 2f, 0f);
            ImGui.BeginDisabled(picked is null);
            if (ImGui.Button("Load##save", half))
                load = true;
            ImGui.SameLine();
            if (ImGui.Button("Delete##save", half) && picked is not null)
            {
                WorldSaves.Delete(route, picked.Name);
                (_picked, _listed) = (null, null);
            }

            ImGui.EndDisabled();
            if (load && picked is not null)
                Load(simulation, route, picked.Name);

            if (_said is { } said)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
                ImGui.TextColored(_failed ? Stop.Float4 : TextDim.Float4, said);
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        Shown = open;
    }

    private void Load(Simulation simulation, string route, string name)
    {
        var (save, why) = WorldSaves.Read(route, name);
        if (save is null)
        {
            (_said, _failed) = ($"Not loaded: {why}", true);
            return;
        }

        var missed = WorldSaves.Put(simulation, save);
        (_said, _failed) = (missed == 0 ? $"Loaded {name}" : $"Loaded {name}: {missed} train{(missed == 1 ? "" : "s")} couldn't be put back (their track or vehicles are gone)", missed > 0);
        _sinceAutosave = 0.0;
    }

    public void Dispose() => _writing.Dispose();
}
