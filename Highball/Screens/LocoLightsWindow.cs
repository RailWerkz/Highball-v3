using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The driven train's lead engine's lamps, set as they're seen (opened from the driving HUD's Lights): its kind's headlights or ditch
/// lights, their colour, brightness, reach, beam and tilt. Each applies at once to every engine of the kind, and is saved once a change
/// is let go of.
public sealed class LocoLightsWindow
{
    public bool Shown { get; set; }

    private bool _ditch, _changed;

    public void Draw(float2 size, Train? train)
    {
        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _changed = false;
        }

        if (!Shown || train?.Cars.Find(c => c.IsLocomotive) is not { } lead)
            return;
        var width = S(300f);
        ImGui.SetNextWindowPos(new float2(size.X - width - S(40f), size.Y * 0.35f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        var shown = Shown;
        if (!ImGui.Begin($"{lead.Def.Name} lights###locolights", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            Shown = shown;
            ImGui.End();
            return;
        }

        Shown = shown;
        var s = Settings.Current;
        if (!s.LocoLamps.TryGetValue(lead.Def.Id, out var lamps))
            s.LocoLamps[lead.Def.Id] = lamps = new LocoLamps();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Headlights##locolamp", !_ditch, half, Accent))
            _ditch = false;
        ImGui.SameLine();
        if (Segment("Ditch lights##locolamp", _ditch, half, Accent))
            _ditch = true;

        var lamp = _ditch ? lamps.Ditch : lamps.Headlight;
        Setting("##lockelvin", "Colour", lamp.Kelvin, 1800f, 6500f, v => $"{v:0} K", v => lamp.Kelvin = v, width);
        Setting("##locpower", "Brightness", lamp.Power, 0f, 30000f, v => $"{v:0}", v => lamp.Power = v, width);
        Setting("##locrange", "Reach", lamp.Range, 20f, 800f, v => Units.Length(v), v => lamp.Range = v, width);
        Setting("##locouter", "Beam width", lamp.Outer, 1f, 60f, v => $"{v:0.0}°", v =>
        {
            var soft = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
            (lamp.Outer, lamp.Inner) = (v, v * (1f - soft));
        }, width);
        var softness = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
        Setting("##locsoft", "Edge softness", softness, 0f, 1f, v => $"{v * 100f:0}%", v => lamp.Inner = lamp.Outer * (1f - v), width);
        Setting("##locdown", "Tilt down", lamp.Down, 0f, 10f, v => $"{v:0.0}°", v => lamp.Down = v, width);
        ImGui.PopStyleVar();
        ImGui.End();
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
