using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The brush tools, laid out as the other windows. Cover paints a tile's maps: the ground (Ground: its material, one of
/// Content/Materials/Terrain's) or where plants grow (Vegetation, of a kind), Paint or Erase. Terrain shapes the ground: Flatten,
/// Smooth, or Slope (an even grade from where the button went down to where it comes up). Each has a brush, so big and so strong,
/// drawn as a ring on the ground round the pointer (a slope's a line from where it started, a ring at each end); nothing's painted or
/// shaped yet.
public sealed partial class EditorScreen
{
    private enum TerrainBrush { Flatten, Smooth, Slope }
    private enum CoverLayer { Ground, Vegetation }

    /// Cover: painting (or erasing), which map, the ground's materials (Content/Materials/Terrain's folders, read the first time the
    /// window's open) and the one picked, the vegetation's kinds (stand-ins for now) and the one picked.
    private bool _coverPaint = true;
    private CoverLayer _coverLayer = CoverLayer.Ground;
    private string[] _groundMaterials = [];
    private string? _groundMaterial;
    private bool _groundMaterialsRead;
    private static readonly string[] VegetationKinds = ["Grass", "Brush", "Deciduous trees", "Conifers"];
    private string? _vegetationKind = VegetationKinds[0];
    private const string GroundFolder = "Materials/Terrain";

    private TerrainBrush _terrainBrush = TerrainBrush.Flatten;

    /// Each tool's brush: how far across (metres) and how strong (0 to 1).
    private float _coverSize = 20f, _coverStrength = 0.5f, _terrainSize = 20f, _terrainStrength = 0.5f;

    /// Where the brush is this frame (the route's metres), if it's over the ground; where a slope started, while it's being drawn.
    private (double X, double Z)? _brushAt, _slopeFrom;

    /// The Cover window: Paint or Erase; Layer, Ground or Vegetation; the material or kind (painting); the brush. The materials are read
    /// from the repository's Content, not the build's copy of it (which keeps what's since been taken out).
    private void DrawCoverWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Cover", width))
            return;
        if (!_groundMaterialsRead)
        {
            _groundMaterialsRead = true;
            var folder = Path.Combine(ContentPath.SourceRoot, GroundFolder);
            _groundMaterials = Directory.Exists(folder)
                ? [.. Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)]
                : [];
            _groundMaterial ??= _groundMaterials.FirstOrDefault();
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Paint##cover", _coverPaint, half, Accent))
            _coverPaint = true;
        ImGui.SameLine();
        if (Segment("Erase##cover", !_coverPaint, half, Accent))
            _coverPaint = false;

        Section("Layer");
        if (Segment("Ground##coverlayer", _coverLayer == CoverLayer.Ground, half, Accent))
            _coverLayer = CoverLayer.Ground;
        ImGui.SameLine();
        if (Segment("Vegetation##coverlayer", _coverLayer == CoverLayer.Vegetation, half, Accent))
            _coverLayer = CoverLayer.Vegetation;

        if (_coverPaint)
        {
            if (_coverLayer == CoverLayer.Ground)
                ModelList("Material", "##groundmaterial", _groundMaterials, ref _groundMaterial, width);
            else
                ModelList("Kind", "##vegetationkind", VegetationKinds, ref _vegetationKind, width);
        }

        BrushRows("cover", ref _coverSize, ref _coverStrength, width);
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Terrain window: Flatten, Smooth or Slope; the brush.
    private void DrawTerrainWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Terrain", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        foreach (var brush in (ReadOnlySpan<TerrainBrush>)[TerrainBrush.Flatten, TerrainBrush.Smooth, TerrainBrush.Slope])
        {
            if (brush != TerrainBrush.Flatten)
                ImGui.SameLine();
            if (Segment($"{brush}##terrainbrush", _terrainBrush == brush, third, Accent))
                _terrainBrush = brush;
        }

        BrushRows("terrain", ref _terrainSize, ref _terrainStrength, width);
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// A brush's size and strength, under its heading.
    private static void BrushRows(string id, ref float size, ref float strength, float width)
    {
        Section("Brush");
        Slider($"##{id}size", "Size", ref size, 2f, 200f, width, "", true, v => Units.Length(v));
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider($"##{id}strength", "Strength", ref strength, 0f, 1f, width, "0%");
    }

    /// Once a frame in 3D with a brush tool: where the brush is; a slope started where the button goes down, let go where it comes up.
    private void BrushInput(bool over)
    {
        _brushAt = null;
        var brushing = _tool is Tool.Cover or Tool.Terrain && _world3D && _terrain is not null;
        if (!brushing || _tool != Tool.Terrain || _terrainBrush != TerrainBrush.Slope || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _slopeFrom = null;
        if (!brushing || !over || _looking || _pointerGround is not { } ground)
            return;
        _brushAt = ToRoute(_terrain!.Source, ground.X, ground.Z);
        if (_tool == Tool.Terrain && _terrainBrush == TerrainBrush.Slope && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _slopeFrom = _brushAt;
    }

    /// The brush on the ground: a ring round the pointer as big as it is (green painting cover, red erasing it, white shaping the
    /// ground); a slope's line from where it started, a ring at each end.
    private void DrawBrush(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_brushAt is not { } at)
            return;
        var cover = _tool == Tool.Cover;
        var color = cover ? _coverPaint ? AutomaticColor : ControlledColor : Rgba.White;
        var radius = (cover ? _coverSize : _terrainSize) * 0.5;
        Ring(draw, source, at, radius, color, origin, size);
        if (_slopeFrom is not { } from)
            return;
        Ring(draw, source, from, radius, color.WithAlpha(0.6f), origin, size);
        if (Project(Ground(source, from), origin, size) is { } a && Project(Ground(source, at), origin, size) is { } b)
            draw.AddLine(a, b, color, S(2f));
    }

    /// A ring on the ground round a place, so far out.
    private void Ring(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, double radius, Rgba color, float2 origin, float2 size)
    {
        const int Steps = 48;
        float2? last = null;
        for (var k = 0; k <= Steps; k++)
        {
            var angle = k * Math.Tau / Steps;
            var on = Project(Ground(source, (at.X + Math.Cos(angle) * radius, at.Z + Math.Sin(angle) * radius)), origin, size);
            if (on is { } p && last is { } q)
            {
                draw.AddLine(q, p, Rgba.Hex(0x101114, 0.5f), S(4f));
                draw.AddLine(q, p, color, S(2f));
            }

            last = on;
        }
    }
}
