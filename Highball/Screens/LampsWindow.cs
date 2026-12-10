using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Developer > Lamp tuning in a game: the driven train's lead unit's kind's lamps (Settings.LocoLamps: every engine of the kind lit alike), set as they're
/// seen: its headlights or its ditch lights, their colour, brightness, reach, beam and tilt. Each applies at once, and is saved once a
/// change is let go of.
public sealed class LampsWindow
{
    private bool _shown, _ditch, _changed;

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

    public void Draw(float2 size, Train? train)
    {
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }

        if (!_shown || train is not { LeadUnit: >= 0 })
            return;
        var def = train.Cars[train.LeadUnit].Def;
        var width = S(300f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.25f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin($"{def.Name} lamps###lamps", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var s = Settings.Current;
            if (!s.LocoLamps.TryGetValue(def.Id, out var lamps))
                s.LocoLamps[def.Id] = lamps = new LocoLamps();
            var half = new float2((width - S(6f)) * 0.5f, 0f);
            if (Segment("Headlights##lamps", !_ditch, half, Accent))
                _ditch = false;
            ImGui.SameLine();
            if (Segment("Ditch lights##lamps", _ditch, half, Accent))
                _ditch = true;

            var lamp = _ditch ? lamps.Ditch : lamps.Headlight;
            Setting("##kelvin", "Colour", lamp.Kelvin, 1800f, 6500f, v => $"{v:0} K", v => lamp.Kelvin = v, width);
            Setting("##power", "Brightness", lamp.Power, 0f, 30000f, v => $"{v:0}", v => lamp.Power = v, width);
            Setting("##range", "Reach", lamp.Range, 20f, 800f, v => Units.Length(v), v => lamp.Range = v, width);
            Setting("##outer", "Beam width", lamp.Outer, 1f, 60f, v => $"{v:0.0}°", v =>
            {
                var soft = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
                (lamp.Outer, lamp.Inner) = (v, v * (1f - soft));
            }, width);
            var softness = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
            Setting("##soft", "Edge softness", softness, 0f, 1f, v => $"{v * 100f:0}%", v => lamp.Inner = lamp.Outer * (1f - v), width);
            Setting("##down", "Tilt down", lamp.Down, 0f, 10f, v => $"{v:0.0}°", v => lamp.Down = v, width);
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
    }

    /// A number slid between two, shown as given, and set (and saved once it's let go of) as it changes.
    private void Setting(string id, string label, float value, float min, float max, Func<float, string> show, Action<float> set, float width)
    {
        var slid = value;
        Slider(id, label, ref slid, min, max, width, "", true, show);
        if (slid != value)
        {
            set(slid);
            _changed = true;
        }
    }
}
