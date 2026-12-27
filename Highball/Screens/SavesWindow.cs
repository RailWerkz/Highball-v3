using System.Globalization;
using System.Text;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The Game menu's Save & Load, alone or hosting (Sim.WorldSaves), at the left (LeftPanel): the route's saves, newest first: Load (or a
/// double-click) puts the one picked in place of what's running, Delete takes it to the Recycle Bin; and under them, a name typed and
/// Save writes the world under it (over one of that name; not one of the autosaves' own). The world's also saved as the newest autosave
/// every AutosaveEvery. Each is taken down at once, waits a few frames for its picture (WorldPicture), and is written in the background.
public sealed class SavesWindow : IDisposable
{
    /// How often the world's saved as Autosave (seconds of play).
    public const double AutosaveEvery = 600.0;

    private readonly LeftPanel _panel = new();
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

    /// The save taken down that's waiting for its picture (none), and for how many frames it has.
    private (string Route, string? Name, WorldSave Save)? _pending;
    private readonly WorldPicture _picture = new();
    private int _waited;
    private const int LongestWait = 30;

    private bool Busy => _pending is not null || _writing.Busy;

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

    /// Once a frame, alone or hosting, paused or not: a save waiting for its picture written once that's come (or it's waited long enough).
    public void Settle()
    {
        if (_written is { } written)
        {
            (_said, _failed, _written, _listed) = (written, _writeFailed, null, null);
        }

        if (_pending is not var (route, name, save) || _writing.Busy)
            return;
        var picture = _picture.Take();
        if (picture is null && ++_waited < LongestWait)
            return;
        _pending = null;
        _writing.TryRun([(new Job("Save", () =>
        {
            var file = picture is { } taken ? WorldPicture.Png(taken) : null;
            var why = name is null ? WorldSaves.WriteAutosave(route, save, file) : WorldSaves.Write(route, name, save, file);
            _writeFailed = why is not null;
            _written = why is null ? $"Saved as {name ?? WorldSaves.Autosave}" : $"Not saved: {why}";
        }), 1)]);
    }

    /// After the frame's world is drawn: its picture taken, if a save wants one.
    public void Record(CommandBuffer cmd, WorldRenderer renderer, int2 size) => _picture.Record(cmd, renderer, size);

    /// Once a frame, alone or hosting, the world running: the autosave taken down when it's due. here: where the camera is.
    public void Update(double dt, Simulation simulation, string route, ExtraBoardPlace here)
    {
        _sinceAutosave += dt;
        if (_sinceAutosave >= AutosaveEvery && !Busy)
        {
            _sinceAutosave = 0.0;
            Write(simulation, route, null, here);
        }
    }

    /// The world taken down now, to be written under a name (none: as the newest autosave) once its picture's come.
    private void Write(Simulation simulation, string route, string? name, ExtraBoardPlace here)
    {
        _pending = (route, name, WorldSaves.Take(simulation, route) with { View = here });
        _waited = 0;
        _picture.Want();
    }

    public void Draw(float2 size, Simulation simulation, string route, string routeName, ExtraBoardPlace here, float top, float bottom)
    {
        if (!_panel.Update(ref _shown))
            return;
        if (_panel.Draw("##saves", size, top, bottom, _shown, "Save & Load", routeName, page =>
        {
            var saves = _listed ??= WorldSaves.All(route);
            var name = WorldSaves.Fit(_name.ToString());
            var taken = saves.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

            page.Heading("Saved games");
            var (row, twice) = page.List("savelist", 300f, saves.Count, i => saves[i].Name, i => saves[i].Saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
                saves.FindIndex(s => s.Name == _picked));
            if (row >= 0)
                _picked = saves[row].Name;
            var picked = saves.FirstOrDefault(s => s.Name == _picked);
            var key = page.Keys("save", new KeyOf("Load", Enabled: picked is not null, Look: KeyLook.Primary), new KeyOf("Delete", Enabled: picked is not null));
            if (picked is not null && key == 1)
            {
                WorldSaves.Delete(route, picked.Name);
                (_picked, _listed) = (null, null);
            }
            else if (picked is not null && (key == 0 || twice))
                Load(simulation, route, picked.Name);

            page.Heading("Save this game");
            page.Box("savename", _name, "Name", 113f);
            if (page.KeyBeside("savewrite", taken ? "Save over" : "Save", 110f, name.Length > 0 && !WorldSaves.IsAutosave(name) && !Busy))
            {
                Write(simulation, route, name, here);
                _picked = name;
                _name = new ImInputString(WorldSaves.LongestName * 4 + 1, Encoding.UTF8.GetBytes(""));
            }

            if (_said is { } said)
                page.Said(said, _failed ? Stop : TextDim);
        }))
            Shown = false;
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

    /// A save still waiting for its picture is written without it.
    public void Dispose()
    {
        _writing.Dispose();
        if (_pending is var (route, name, save))
            _ = name is null ? WorldSaves.WriteAutosave(route, save, null) : WorldSaves.Write(route, name, save);
        _pending = null;
        _picture.Dispose();
    }
}
