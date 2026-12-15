using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Developer > Lighting, in two pages. Night: how dark the night looks, the moonlight and the stars. Lamps: one kind of lamp at a time (its
/// beam drawn from the side as it's set), its colour, brightness, reach and beam, and when the lamps come on. Each applies at once
/// and is saved once a change is let go of.
public sealed partial class EditorScreen
{
    private bool _showLighting, _lightingLamps, _settingsChanged;
    private string _lampShown = "light_cobra";

    /// The kinds of lamp by the names they're shown by.
    private static string LampName(string model) => model switch
    {
        "light_cobra" => "Cobra head",
        "light_platform" => "Platform",
        "light_yard_mast" => "Yard tower",
        _ => ModelName(model),
    };

    private void DrawLightingWindow()
    {
        var width = S(320f);
        if (!BeginPanel("Lighting", ref width, ref _showLighting))
        {
            ImGui.End();
            return;
        }

        var s = Settings.Current;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));

        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Night##lightingpage", !_lightingLamps, half, Accent))
            _lightingLamps = false;
        ImGui.SameLine();
        if (Segment("Lamps##lightingpage", _lightingLamps, half, Accent))
            _lightingLamps = true;
        ImGui.Dummy(new float2(0f, S(2f)));

        if (!_lightingLamps)
        {
            Setting("##lightvisibility", "Night visibility", s.NightBrightness, 0f, 1f, v => $"{v * 100f:0}%", v => s.NightBrightness = v, width);
            Setting("##lightmoon", "Moonlight", s.Moonlight, 0f, 8f, v => $"{v * 100f:0}%", v => s.Moonlight = v, width);
            Setting("##lightstars", "Stars", s.StarBrightness, 0f, 10f, v => $"{v * 100f:0}%", v => s.StarBrightness = v, width);
        }
        else
            LampPage(s, width);

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Lamps page: which kind, its beam drawn, its settings, and when lamps come on.
    private void LampPage(Settings s, float width)
    {
        var models = s.LampLights.Keys.OrderBy(k => k).ToArray();
        if (models.Length == 0)
            return;
        if (!s.LampLights.ContainsKey(_lampShown))
            _lampShown = models[0];
        var each = new float2((width - S(8f) * (models.Length - 1)) / models.Length, 0f);
        for (var k = 0; k < models.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{LampName(models[k])}##lightlamp", models[k] == _lampShown, each, Accent))
                _lampShown = models[k];
        }

        var lamp = s.LampLights[_lampShown];
        var round = ObjectMeshes.AllRound(_lampShown);
        BeamDrawing(lamp, width, round);
        Setting("##lampkelvin", "Colour", lamp.Kelvin, 1800f, 6500f, v => $"{ColourName(v)}  {v:0} K", v => lamp.Kelvin = v, width);
        Setting("##lamppower", "Brightness", lamp.Power, 0f, 2000f, v => $"{v:0}", v => lamp.Power = v, width);
        Setting("##lamprange", "Reach", lamp.Range, 1f, round ? 60f : 250f, v => Units.Length(v), v => lamp.Range = v, width);
        // (A globe's spread opens all the way round but for its cap; a flat lens's, no further than its face.)
        Setting("##lampouter", round ? "Spread" : "Beam width", lamp.Outer, round ? 45f : 1f, round ? 180f : 90f,
            v => round && v >= 179.5f ? "all round" : $"{v:0}°", v =>
            {
                var soft = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
                (lamp.Outer, lamp.Inner) = (v, v * (1f - soft));
            }, width);
        if (!round)
        {
            Setting("##lamppole", "Beam toward pole", lamp.PoleSide, 1f, 90f, v => $"{v:0}°", v => lamp.PoleSide = v, width);
            Setting("##lampaim", "Aim", lamp.Aim, 0f, 90f, v => v < 0.5f ? "straight down" : $"{v:0}° up, away from pole", v => lamp.Aim = v, width);
        }
        var softness = lamp.Outer > 0f ? 1f - lamp.Inner / lamp.Outer : 1f;
        Setting("##lampsoft", "Edge softness", softness, 0f, 1f, v => $"{v * 100f:0}%", v => lamp.Inner = lamp.Outer * (1f - v), width);

        ImGui.Dummy(new float2(0f, S(2f)));
        Setting("##lightswitch", "All lamps turn on", s.LampSwitchDegrees, -6f, 10f, v => v switch
        {
            > 0.05f => $"{v:0.0}° before sunset",
            < -0.05f => $"{-v:0.0}° after sunset",
            _ => "at sunset",
        }, v => s.LampSwitchDegrees = v, width);
    }

    /// What a colour temperature looks like, in words.
    private static string ColourName(float kelvin) => kelvin switch
    {
        < 2400f => "sodium orange",
        < 3300f => "warm white",
        < 4500f => "neutral white",
        _ => "cool white",
    };

    /// A lamp's beam from the side, in its colour, as a fan of light from the lamp to the ground (brightest where it's at full
    /// brightness). A flat lens hangs out on its arm, its pole on the left, its light less far toward the pole than away; a globe sits
    /// on top of its pole, its light the same every way round but straight up, where its cap shades it.
    private static void BeamDrawing(LampSetting lamp, float width, bool round)
    {
        var height = S(78f);
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new float2(width, height));
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(min, min + new float2(width, height), Rgba.Hex(0x0C0E12), S(4f));
        list.PushClipRect(min, min + new float2(width, height), true);

        var ground = min.Y + height - S(14f);
        var lampAt = new float2(min.X + width * (round ? 0.5f : 0.42f), min.Y + S(round ? 24f : 16f));
        var drop = ground - lampAt.Y;

        // (Its light's colour as the screen shows it: the colour temperature's, at its brightest, made sRGB.)
        var c = LocalLights.ColourOf(lamp.Kelvin);
        var most = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        var colour = new Rgba(MathF.Pow(c.X / most, 1f / 2.2f), MathF.Pow(c.Y / most, 1f / 2.2f), MathF.Pow(c.Z / most, 1f / 2.2f));

        // (Angles from straight down, toward the pole less than nought: each out to the ground, or past the drawing's edge.)
        var limit = round ? 180f : 90f;
        var (away, toward) = (Math.Clamp(lamp.Outer, 0f, limit), Math.Clamp(round ? lamp.Outer : lamp.PoleSide, 0f, limit));
        var inner = Math.Min(lamp.Inner, Math.Min(away, toward));
        var aim = round ? 0f : Math.Clamp(lamp.Aim, 0f, 90f);
        float2 Out(float degrees)
        {
            var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180f);
            var length = cos > 0.01f ? MathF.Min(drop / cos, width * 1.5f) : width * 1.5f;
            return lampAt + new float2(sin, cos) * length;
        }

        void Fan(float from, float to, float alpha)
        {
            const int Steps = 32;
            for (var k = 0; k < Steps; k++)
                list.AddTriangleFilled(lampAt, Out(from + (to - from) * k / Steps), Out(from + (to - from) * (k + 1) / Steps), colour.WithAlpha(alpha));
        }

        Fan(aim - toward, aim + away, 0.16f);
        if (inner > 0.5f)
            Fan(aim - inner, aim + inner, 0.22f);
        float Ground(float degrees) => lampAt.X + drop * MathF.Tan(Math.Clamp(degrees, -89f, 89f) * MathF.PI / 180f);
        list.AddLine(new float2(Ground(aim - toward), ground), new float2(Ground(Math.Min(aim + away, 89f)), ground), colour.WithAlpha(0.9f), S(3f));
        list.AddLine(new float2(min.X, ground), new float2(min.X + width, ground), Rgba.Hex(0x3A3F48), 1f);

        var metal = Rgba.Hex(0x9AA1AD);
        if (round)
        {
            list.AddLine(new float2(lampAt.X, ground), new float2(lampAt.X, lampAt.Y + S(5f)), metal, S(3f));
            list.AddCircleFilled(lampAt, S(5f), colour);
            list.AddRectFilled(new float2(lampAt.X - S(4f), lampAt.Y - S(8f)), new float2(lampAt.X + S(4f), lampAt.Y - S(4f)), Rgba.Hex(0x3A3F48), S(1f));
        }
        else
        {
            var pole = lampAt.X - S(46f);
            list.AddLine(new float2(pole, ground), new float2(pole, lampAt.Y - S(6f)), metal, S(3f));
            list.AddLine(new float2(pole, lampAt.Y - S(6f)), new float2(lampAt.X, lampAt.Y - S(2f)), metal, S(2f));
            list.AddRectFilled(new float2(lampAt.X - S(9f), lampAt.Y - S(5f)), new float2(lampAt.X + S(9f), lampAt.Y), Rgba.Hex(0xC9CED6), S(2f));
            list.AddLine(new float2(lampAt.X - S(7f), lampAt.Y), new float2(lampAt.X + S(7f), lampAt.Y), colour, S(2f));
        }

        list.PopClipRect();
    }

    /// Once a frame, after the windows: a change made here saved once it's let go of, not on every frame of a drag.
    private void SaveSettingsOnceLetGo()
    {
        if (_settingsChanged && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Settings.Save();
            _settingsChanged = false;
        }
    }

    /// A number slid between two, shown as given, and set (and saved once it's let go of) as it changes.
    private void Setting(string id, string label, float value, float min, float max, Func<float, string> show, Action<float> set, float width)
    {
        var slid = value;
        Slider(id, label, ref slid, min, max, width, "", true, show);
        if (slid != value)
        {
            set(slid);
            _settingsChanged = true;
        }
    }
}
