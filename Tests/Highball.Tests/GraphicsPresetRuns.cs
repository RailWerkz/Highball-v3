using Highball.Options;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The Graphics page's Preset, as the menus work it (no window): each sets every quality setting to a choice it's offered, is read back
/// as itself, leaves the rest alone, and one setting changed after makes it Custom.
public static class GraphicsPresetRuns
{
    public const string Name = "graphics-presets";

    public static int Check()
    {
        var run = new Run(Name);
        var page = SettingList.All.Where(s => s.Page == Page.Graphics).ToList();
        var preset = (Choice)page.First(s => s.Label == "Preset");
        run.Check(page[0] == preset, "First on the page");
        var left = page.Where(s => s != preset && (s.Group is "Anti-aliasing" or "Picture" || s.Label is "Industry smoke" or "Lens flare")).ToList();
        var set = page.Except(left).Where(s => s != preset).ToList();
        var last = new Dictionary<Setting, float>();
        for (var p = 0; p < GraphicsPresets.Names.Length; p++)
        {
            var name = GraphicsPresets.Names[p];
            var s = new Settings { AntiAliasing = 0, LensFlare = false, IndustrySmoke = false, Exposure = 1.3f };
            var before = left.Where(x => x is not Choice { Label: "Frame generation" }).Select(x => x.Shown(s)).ToList();
            preset.Set(s, p);
            run.Check(preset.Get(s) == p && preset.Shown(s) == name, $"{name}: read back as {preset.Shown(s)}");
            run.Check(before.SequenceEqual(left.Where(x => x is not Choice { Label: "Frame generation" }).Select(x => x.Shown(s))), $"{name}: the rest left alone");
            var saved = s.Clone();
            run.Check(preset.Get(saved) == p, $"{name}: still it once saved and read");
            foreach (var setting in set)
            {
                var value = setting switch { Choice c => c.Get(s), Options.Range r => r.Get(s), _ => -1f };
                var fits = setting switch { Choice c => value >= 0 && value < c.Names(s).Length, Options.Range r => MathF.Abs(r.Snap(value) - value) < 1f, _ => false };
                if (!fits || last.TryGetValue(setting, out var was) && value < was)
                    run.Fail($"{name}: {setting.Label} at {setting.Shown(s)}");
                last[setting] = value;
                // (Moved a step, either way.)
                var changed = s.Clone();
                setting.Step(changed, 1);
                if (setting.Shown(changed) == setting.Shown(s))
                    setting.Step(changed, -1);
                if (preset.Shown(changed) != "Custom")
                    run.Fail($"{name}: {setting.Label} changed, still {preset.Shown(changed)}");
            }

            run.Note($"      {name}: {string.Join(", ", set.Select(x => $"{x.Label} {x.Shown(s)}"))}");
        }

        run.Note($"      As the game comes: {preset.Shown(new Settings())}");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
