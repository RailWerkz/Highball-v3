using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Developer > Sound tuning in a game (hosting or joined too: what's set is this machine's own): the locomotives' sounds tuned by ear (SoundTuning), heard at once and saved as each change is let go of.
/// Engines: each engine sound set's levels (its engine, how much louder at full load, its start, its blowers, its fans, its compressor,
/// its traction motors, its horn, its bell). World: the world's sounds as a whole, how much distance dulls them, the Doppler shift, the blowers' spin up and
/// down, a GE's blower floor and how far it differs unit to unit, and how far each unit's pitch is off others of its kind.
public sealed class SoundsWindow
{
    private bool _shown, _world, _changed;
    private string? _set;

    /// The engine sound sets there are (every locomotive's Sounds Engine), by name.
    private static string[]? _sets;
    private static string[] Sets => _sets ??= [.. VehicleLibrary.All.Select(v => v.Sounds.Engine).Where(s => s.Length > 0).Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    /// Shown or put away (from the menu bar's Developer menu).
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            Sfx.Toggle();
        }
    }

    public void Draw(float2 size)
    {
        var tune = SoundTuning.Current;
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            tune.Save();
            _changed = false;
        }

        if (!_shown)
            return;
        var width = S(340f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.2f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin("Sounds###sounds", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var half = new float2((width - S(6f)) * 0.5f, 0f);
            if (Segment("Engines##sounds", !_world, half, Accent))
                _world = false;
            ImGui.SameLine();
            if (Segment("World##sounds", _world, half, Accent))
                _world = true;

            if (!_world)
                Engines(tune, width);
            else
            {
                Setting("##world", "World's sounds", tune.World, -20f, 12f, Db, v => tune.World = v, width, tune.Apply);
                Setting("##air", "Distance dulling", tune.Air, 0f, 3f, v => $"{v:0.00}×", v => tune.Air = v, width);
                Setting("##doppler", "Doppler", tune.Doppler, 0f, 1f, v => $"{v * 100f:0}%", v => tune.Doppler = v, width, tune.Apply);
                Setting("##up", "Blowers spin up", tune.BlowerUp, 0.05f, 2f, v => $"{v:0.00}/s", v => tune.BlowerUp = v, width);
                Setting("##down", "Blowers spin down", tune.BlowerDown, 0.02f, 1f, v => $"{v:0.00}/s", v => tune.BlowerDown = v, width);
                Setting("##floor", "GE blower floor", tune.Floor, 0f, 0.3f, v => $"{v * 100f:0}%", v => tune.Floor = v, width);
                Setting("##floorspread", "Floor unit to unit", tune.FloorSpread, 0f, 0.2f, v => $"{v * 100f:0}%", v => tune.FloorSpread = v, width);
                Setting("##pitch", "Pitch unit to unit", tune.PitchSpread, 0f, 0.05f, v => $"±{v * 100f:0.0}%", v => tune.PitchSpread = v, width);
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
    }

    /// The engine sets to pick from, and the one picked's levels.
    private void Engines(SoundTuning tune, float width)
    {
        var sets = Sets;
        if (sets.Length == 0)
            return;
        _set = _set is not null && sets.Contains(_set) ? _set : sets[0];
        var each = new float2((width - S(6f) * (sets.Length - 1)) / sets.Length, 0f);
        for (var k = 0; k < sets.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{sets[k]}##set", sets[k] == _set, each, Accent))
                _set = sets[k];
        }

        var levels = tune.For(_set);
        Setting("##engine", "Engine", levels.Engine, -20f, 20f, Db, v => levels.Engine = v, width);
        Setting("##load", "Engine at full load", levels.Load, -12f, 12f, Db, v => levels.Load = v, width);
        Setting("##start", "Start", levels.Start, -20f, 20f, Db, v => levels.Start = v, width);
        Setting("##blower", "Dynamic brake blowers", levels.Blower, -20f, 20f, Db, v => levels.Blower = v, width);
        Setting("##fan", "Radiator fans", levels.Fan, -20f, 20f, Db, v => levels.Fan = v, width);
        Setting("##compressor", "Compressor", levels.Compressor, -20f, 20f, Db, v => levels.Compressor = v, width);
        Setting("##motors", "Traction motors", levels.Motors, -20f, 20f, Db, v => levels.Motors = v, width);
        Setting("##horn", "Horn", levels.Horn, -20f, 20f, Db, v => levels.Horn = v, width);
        Setting("##bell", "Bell", levels.Bell, -20f, 20f, Db, v => levels.Bell = v, width);
    }

    private static string Db(float v) => $"{v:+0.0;-0.0;0.0} dB";

    /// A number slid between two, shown as given, and set (then applied, if it's to be, and saved once it's let go of) as it changes.
    private void Setting(string id, string label, float value, float min, float max, Func<float, string> show, Action<float> set, float width, Action? then = null)
    {
        var slid = value;
        Slider(id, label, ref slid, min, max, width, "", true, show);
        if (slid != value)
        {
            set(slid);
            then?.Invoke();
            _changed = true;
        }
    }
}
