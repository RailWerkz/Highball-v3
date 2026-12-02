using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// File > Settings: the main menu's graphics settings, to change while working: how far the view reaches, the terrain's textures, the
/// render resolution, and the picture's look (tonemapper, color grade, exposure). Each applies at once, as it does there, and is saved
/// once a change is let go of. (The time of day's in Day n Nite, the night and the lamps in Lighting.)
public sealed partial class EditorScreen
{
    private bool _showSettings, _settingsChanged;

    private void DrawSettingsWindow()
    {
        // (Not as tall as all of it to start with, and sized as wanted after; what's in it as wide as it is, scrolled past its foot.)
        ImGui.SetNextWindowPos(_viewport.Min + new float2(S(12f), S(56f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(S(348f), S(520f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new float2(S(280f), S(200f)), new float2(float.MaxValue, float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        var open = ImGui.Begin("Settings", ref _showSettings, ImGuiWindowFlags.NoCollapse);
        ImGui.PopStyleVar();
        if (!open)
        {
            ImGui.End();
            return;
        }

        var width = ImGui.GetContentRegionAvail().X;

        var s = Settings.Current;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));

        Section("Graphics");
        var (mile, most) = ((float)Units.MetresPerMile, 25f * (float)Units.MetresPerMile);
        var reach = s.ViewDistance;
        Slider("##settingsview", "View distance", ref reach, mile, most, width, "", true, v => Units.Length(v));
        if (reach != s.ViewDistance)
            (s.ViewDistance, _settingsChanged) = (reach, true);

        ImGui.TextColored(TextDim.Float4, "Terrain textures");
        var sizes = World.GroundTextures.Sizes;
        var cell = new float2((width - S(8f) * (sizes.Length - 1)) / sizes.Length, 0f);
        for (var k = 0; k < sizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(sizes[k])}##settingstextures", s.TerrainTextures == sizes[k], cell, Accent) && s.TerrainTextures != sizes[k])
                (s.TerrainTextures, _settingsChanged) = (sizes[k], true);
        }

        ImGui.TextColored(TextDim.Float4, "Track textures");
        for (var k = 0; k < sizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(sizes[k])}##settingstracktextures", s.TrackTextures == sizes[k], cell, Accent) && s.TrackTextures != sizes[k])
                (s.TrackTextures, _settingsChanged) = (sizes[k], true);
        }

        ImGui.TextColored(TextDim.Float4, "Road textures");
        for (var k = 0; k < sizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(sizes[k])}##settingsroadtextures", s.RoadTextures == sizes[k], cell, Accent) && s.RoadTextures != sizes[k])
                (s.RoadTextures, _settingsChanged) = (sizes[k], true);
        }

        ImGui.TextColored(TextDim.Float4, "Plant textures");
        var plantSizes = World.Vegetation.TextureSizes;
        var plantCell = new float2((width - S(8f) * (plantSizes.Length - 1)) / plantSizes.Length, 0f);
        for (var k = 0; k < plantSizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(plantSizes[k])}##settingsplanttextures", s.PlantTextures == plantSizes[k], plantCell, Accent) &&
                s.PlantTextures != plantSizes[k])
                (s.PlantTextures, _settingsChanged) = (plantSizes[k], true);
        }

        ImGui.TextColored(TextDim.Float4, "Signage textures");
        var signSizes = World.SignMeshes.TextureSizes;
        var signCell = new float2((width - S(8f) * (signSizes.Length - 1)) / signSizes.Length, 0f);
        for (var k = 0; k < signSizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(signSizes[k])}##settingssigntextures", s.SignageTextures == signSizes[k], signCell, Accent) &&
                s.SignageTextures != signSizes[k])
                (s.SignageTextures, _settingsChanged) = (signSizes[k], true);
        }

        ImGui.TextColored(TextDim.Float4, "Solar textures");
        var solarSizes = World.Sky.SolarSizes;
        var solarCell = new float2((width - S(8f) * (solarSizes.Length - 1)) / solarSizes.Length, 0f);
        for (var k = 0; k < solarSizes.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{World.GroundTextures.SizeName(solarSizes[k])}##settingssolartextures", s.SolarTextures == solarSizes[k], solarCell, Accent) &&
                s.SolarTextures != solarSizes[k])
                (s.SolarTextures, _settingsChanged) = (solarSizes[k], true);
        }

        string[] densities = ["Low", "Medium", "High", "Ultra", "Insane"];
        var densityCell = new float2((width - S(8f) * (densities.Length - 1)) / densities.Length, 0f);
        ImGui.TextColored(TextDim.Float4, "Tree density");
        for (var k = 0; k < densities.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{densities[k]}##settingstreedensity", s.TreeDensity == k, densityCell, Accent) && s.TreeDensity != k)
                (s.TreeDensity, _settingsChanged) = (k, true);
        }

        ImGui.TextColored(TextDim.Float4, "Grass density");
        for (var k = 0; k < densities.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{densities[k]}##settingsgrassdensity", s.GrassDensity == k, densityCell, Accent) && s.GrassDensity != k)
                (s.GrassDensity, _settingsChanged) = (k, true);
        }

        ImGui.TextColored(TextDim.Float4, "Cloud quality");
        string[] cloudLevels = ["Low", "Medium", "High", "Ultra"];
        var cloudCell = new float2((width - S(8f) * (cloudLevels.Length - 1)) / cloudLevels.Length, 0f);
        for (var k = 0; k < cloudLevels.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{cloudLevels[k]}##settingscloudquality", s.CloudQuality == k, cloudCell, Accent) && s.CloudQuality != k)
                (s.CloudQuality, _settingsChanged) = (k, true);
        }

        ImGui.TextColored(TextDim.Float4, "Ambient occlusion");
        string[] occlusionLevels = ["Off", "Low", "Medium", "High", "Ultra"];
        var occlusionCell = new float2((width - S(8f) * (occlusionLevels.Length - 1)) / occlusionLevels.Length, 0f);
        for (var k = 0; k < occlusionLevels.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{occlusionLevels[k]}##settingsocclusion", s.AmbientOcclusion == k, occlusionCell, Accent) && s.AmbientOcclusion != k)
                (s.AmbientOcclusion, _settingsChanged) = (k, true);
        }

        ImGui.TextColored(TextDim.Float4, "Volumetric heat blur");
        for (var k = 0; k < cloudLevels.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{cloudLevels[k]}##settingsheatblur", s.HeatBlurQuality == k, cloudCell, Accent) && s.HeatBlurQuality != k)
                (s.HeatBlurQuality, _settingsChanged) = (k, true);
        }

        ImGui.TextColored(TextDim.Float4, "Volumetric exhaust smoke");
        for (var k = 0; k < cloudLevels.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{cloudLevels[k]}##settingssmoke", s.SmokeQuality == k, cloudCell, Accent) && s.SmokeQuality != k)
                (s.SmokeQuality, _settingsChanged) = (k, true);
        }

        // (How the edges are smoothed, of the choices this GPU runs (World.AntiAliasing), and how much smaller the world's drawn for what
        // builds it over frames.)
        ImGui.TextColored(TextDim.Float4, "Anti-aliasing");
        // (Two rows: none and multisampled, then over frames.)
        string[] modes = ["Off", "TAA", "FSR", "DLSS", "MSAA 2x", "MSAA 4x", "MSAA 8x"];
        int[][] rows = [[World.AntiAliasing.Off, World.AntiAliasing.Msaa2, World.AntiAliasing.Msaa4, World.AntiAliasing.Msaa8], [World.AntiAliasing.Taa, World.AntiAliasing.Fsr, World.AntiAliasing.Dlss]];
        foreach (var row in rows)
        {
            var offered = row.Where(World.AntiAliasing.Offered).ToArray();
            var modeCell = new float2((width - S(8f) * (offered.Length - 1)) / offered.Length, 0f);
            for (var k = 0; k < offered.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine();
                var mode = offered[k];
                if (Segment($"{modes[mode]}##settingsaa", World.AntiAliasing.Mode == mode, modeCell, Accent) && World.AntiAliasing.Mode != mode)
                    (s.AntiAliasing, _settingsChanged) = (mode, true);
            }
        }

        ImGui.TextColored(TextDim.Float4, "Upscaling");
        string[] steps = ["Native", "Quality", "Balanced", "Performance"];
        var stepCell = new float2((width - S(8f) * (steps.Length - 1)) / steps.Length, 0f);
        for (var k = 0; k < steps.Length; k++)
        {
            if (k > 0)
                ImGui.SameLine();
            if (Segment($"{steps[k]}##settingsupscaling", World.AntiAliasing.Step == k, stepCell, Accent) && World.AntiAliasing.Step != k)
                (s.Upscaling, _settingsChanged) = (k, true);
        }

        // (A frame made between each two drawn, in a game (not here), by DLSS Frame Generation or FSR frame generation (those this GPU
        // runs); VSync off while it runs.)
        if (RailWerkz.Vulkan.FrameGeneration.Any)
        {
            ImGui.TextColored(TextDim.Float4, "Frame generation");
            string[] generators = ["Off", "DLSS", "FSR"];
            var generation = RailWerkz.Vulkan.FrameGeneration.Running(s.FrameGenerator);
            var offered = Enumerable.Range(0, generators.Length).Where(RailWerkz.Vulkan.FrameGeneration.Offered).ToArray();
            var generatorCell = new float2((width - S(8f) * (offered.Length - 1)) / offered.Length, 0f);
            for (var k = 0; k < offered.Length; k++)
            {
                if (k > 0)
                    ImGui.SameLine();
                if (Segment($"{generators[offered[k]]}##settingsframegeneration", generation == offered[k], generatorCell, Accent) && generation != offered[k])
                    (s.FrameGenerator, _settingsChanged) = (offered[k], true);
            }
        }

        Section("Picture");
        Pick("Tonemapper", "##settingstonemapper", World.Tonemapper.All.Select(t => (t.Id, t.Label)).ToArray(), s.Tonemapper, id => s.Tonemapper = id, width);
        Pick("Color grade", "##settingsgrade", World.ColorGrade.All.Select(g => (g.Id, g.Label)).ToArray(), s.ColorGrade, id => s.ColorGrade = id, width);
        var auto = s.AutoExposure;
        Toggle("##settingsautoexposure", "Auto exposure", ref auto, width);
        if (auto != s.AutoExposure)
            (s.AutoExposure, _settingsChanged) = (auto, true);
        var exposure = s.Exposure;
        Slider("##settingsexposure", "Exposure", ref exposure, 0.1f, 4f, width, "0.00");
        exposure = MathF.Round(exposure, 2);
        if (exposure != s.Exposure)
            (s.Exposure, _settingsChanged) = (exposure, true);

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// Once a frame, after the windows: a change to the settings (here, in Lighting or in Day n Nite) saved once it's let go of, not
    /// on every frame of a drag.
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

    /// One of a list chosen in a drop-down, by its label; set by its id.
    private void Pick(string title, string id, (string Id, string Label)[] items, string current, Action<string> set, float width)
    {
        ImGui.TextColored(TextDim.Float4, title);
        ImGui.SetNextItemWidth(width);
        var shown = Array.Find(items, i => i.Id == current).Label ?? items[0].Label;
        if (!ImGui.BeginCombo(id, shown))
            return;
        foreach (var (itemId, label) in items)
            if (ImGui.Selectable(label, itemId == current) && itemId != current)
            {
                set(itemId);
                _settingsChanged = true;
            }

        ImGui.EndCombo();
    }
}
