using System.Text;
using System.Text.Json;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Developer > Exhaust tuning in a game: every number the engines' exhaust is made from (ExhaustTuning), on sliders, by page: black
/// smoke, the haze, flow, volume, fade and colours. Each applies at once and is kept (ExhaustTuning.json, beside the settings) once a
/// change is let go of. Reset puts back the defaults; Copy puts the values on the clipboard as code, to make them the defaults.
/// Removable whole: this file, its field and Draw in GameScreen, and its menu item.
public sealed class ExhaustWindow
{
    private static readonly string[] Pages = ["Black smoke", "Haze", "Flow", "Volume", "Fade", "Colours"];
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(ContentPath.UserData, "ExhaustTuning.json");

    private bool _shown, _loaded, _changed;
    private int _page;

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
        if (!_loaded)
        {
            _loaded = true;
            Load();
        }

        if (_changed && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Save();
            _changed = false;
        }

        if (!_shown)
            return;
        var width = S(320f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.2f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin("Exhaust tuning###exhausttuning", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var third = new float2((width - S(12f)) / 3f, 0f);
            for (var i = 0; i < Pages.Length; i++)
            {
                if (i % 3 != 0)
                    ImGui.SameLine();
                if (Segment($"{Pages[i]}##exhaustpage", _page == i, third, Accent))
                    _page = i;
            }

            var t = ExhaustTuning.Current;
            switch (_page)
            {
                case 0:
                    Setting("Turbo spool up", t.TurboSpool, 0.1f, 8f, Seconds, v => t.TurboSpool = v, width);
                    Setting("Turbo spool down", t.TurboDrop, 0.1f, 4f, Seconds, v => t.TurboDrop = v, width);
                    Setting("Turbo lag smoke", t.Rich, 0f, 10f, Plain, v => t.Rich = v, width);
                    Setting("Lugging smoke", t.Lugging, 0f, 1f, Plain, v => t.Lugging = v, width);
                    Setting("Black thickness", t.BlackThickness, 0f, 40f, Plain, v => t.BlackThickness = v, width);
                    Setting("Billows", t.Billow, 0f, 1f, Plain, v => t.Billow = v, width);
                    break;
                case 1:
                    Setting("Idle haze", t.Haze, 0f, 0.3f, Fine, v => t.Haze = v, width);
                    Setting("Worked haze", t.HazeWorked, 0f, 0.6f, Fine, v => t.HazeWorked = v, width);
                    Setting("Blue haze", t.Blue, 0f, 1f, Plain, v => t.Blue = v, width);
                    Setting("Heat shimmer", t.Shimmer, 0f, 3f, Plain, v => t.Shimmer = v, width);
                    break;
                case 2:
                    Setting("Exit speed", t.Exit, 0f, 6f, Speed, v => t.Exit = v, width);
                    Setting("Exit with revs", t.ExitRevs, 0f, 10f, Speed, v => t.ExitRevs = v, width);
                    Setting("Exit with black smoke", t.ExitBlack, 0f, 10f, Speed, v => t.ExitBlack = v, width);
                    Setting("Exit worked hard", t.ExitWorked, 0f, 20f, Speed, v => t.ExitWorked = v, width);
                    Setting("Rise", t.Lift, 0f, 3f, Speed, v => t.Lift = v, width);
                    Setting("Rise with black smoke", t.LiftBlack, 0f, 5f, Speed, v => t.LiftBlack = v, width);
                    Setting("Rise with heat", t.LiftHeat, 0f, 5f, Speed, v => t.LiftHeat = v, width);
                    Setting("Rise worked hard", t.LiftWorked, 0f, 6f, Speed, v => t.LiftWorked = v, width);
                    Setting("Rise lasts", t.RiseFade, 0.2f, 10f, Seconds, v => t.RiseFade = v, width);
                    Setting("Air drag", t.Drag, 0.1f, 5f, Plain, v => t.Drag = v, width);
                    Setting("Most puffs a second", t.MostPuffs, 8f, 60f, v => $"{v:0}", v => t.MostPuffs = v, width);
                    break;
                case 3:
                    Setting("Puff size", t.Size, 0.1f, 1.5f, Plain, v => t.Size = v, width);
                    Setting("Spread", t.Growth, 0f, 3f, Plain, v => t.Growth = v, width);
                    Setting("Spread with black smoke", t.GrowthBlack, 0f, 3f, Plain, v => t.GrowthBlack = v, width);
                    Setting("Spread worked hard", t.GrowthWorked, 0f, 3f, Plain, v => t.GrowthWorked = v, width);
                    break;
                case 4:
                    Setting("Puff life", t.Life, 0.2f, 10f, Seconds, v => t.Life = v, width);
                    Setting("Life with black smoke", t.LifeBlack, 0f, 10f, Seconds, v => t.LifeBlack = v, width);
                    Setting("Life worked hard", t.LifeWorked, 0f, 10f, Seconds, v => t.LifeWorked = v, width);
                    Setting("Heat life", t.HeatLife, 0.1f, 5f, Seconds, v => t.HeatLife = v, width);
                    Setting("Heat life worked hard", t.HeatWorked, 0f, 5f, v => $"x{1f + v:0.00}", v => t.HeatWorked = v, width);
                    Setting("Smoke mixed away by speed", t.SmokeMixing, 1f, 60f, Speed, v => t.SmokeMixing = v, width);
                    Setting("Heat mixed away by speed", t.HeatMixing, 1f, 30f, Speed, v => t.HeatMixing = v, width);
                    break;
                default:
                    Setting("Haze red", t.HazeR, 0f, 0.2f, Fine, v => t.HazeR = v, width);
                    Setting("Haze green", t.HazeG, 0f, 0.2f, Fine, v => t.HazeG = v, width);
                    Setting("Haze blue", t.HazeB, 0f, 0.2f, Fine, v => t.HazeB = v, width);
                    Setting("Soot red", t.SootR, 0f, 0.1f, Fine, v => t.SootR = v, width);
                    Setting("Soot green", t.SootG, 0f, 0.1f, Fine, v => t.SootG = v, width);
                    Setting("Soot blue", t.SootB, 0f, 0.1f, Fine, v => t.SootB = v, width);
                    Setting("Blue haze red", t.BlueR, 0f, 0.2f, Fine, v => t.BlueR = v, width);
                    Setting("Blue haze green", t.BlueG, 0f, 0.2f, Fine, v => t.BlueG = v, width);
                    Setting("Blue haze blue", t.BlueB, 0f, 0.2f, Fine, v => t.BlueB = v, width);
                    break;
            }

            var half = new float2((width - S(6f)) * 0.5f, 0f);
            if (ImGui.Button("Reset##exhaust", half))
            {
                ExhaustTuning.Current = new ExhaustTuning();
                _changed = true;
            }
            ImGui.SameLine();
            if (ImGui.Button("Copy as code##exhaust", half))
                ImGui.SetClipboardText(AsCode(t));
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
    }

    private static string Plain(float v) => $"{v:0.00}";
    private static string Fine(float v) => $"{v:0.000}";
    private static string Seconds(float v) => $"{v:0.00} s";
    private static string Speed(float v) => $"{v:0.00} m/s";

    /// A number slid between two, shown as given, and set (and kept once it's let go of) as it changes.
    private void Setting(string label, float value, float min, float max, Func<float, string> show, Action<float> set, float width)
    {
        var slid = value;
        Slider($"##exhaust{label}", label, ref slid, min, max, width, "", true, show);
        if (slid != value)
        {
            set(slid);
            _changed = true;
        }
    }

    /// The values as ExhaustTuning's defaults are written: one line each.
    private static string AsCode(ExhaustTuning t)
    {
        var code = new StringBuilder();
        foreach (var property in typeof(ExhaustTuning).GetProperties())
            if (property.PropertyType == typeof(float))
                code.Append(System.Globalization.CultureInfo.InvariantCulture, $"    public float {property.Name} {{ get; set; }} = {(float)property.GetValue(t)!:0.####}f;\n");
        return code.ToString();
    }

    private static void Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<ExhaustTuning>(File.ReadAllText(FilePath)) is { } kept)
                ExhaustTuning.Current = kept;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    private static void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(ExhaustTuning.Current, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
