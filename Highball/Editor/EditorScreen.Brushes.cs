using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The brush tools, laid out as the other windows. Vegetation paints where plants grow (Paint, or Erase), of a kind; Terrain shapes
/// the ground (Flatten, Smooth, or Slope: an even grade from where the button went down to where it comes up). Each has a brush, so
/// big and so strong. The brush is a ring on the ground round the pointer (a slope's a line from where it started, a ring at each
/// end); nothing's painted or shaped yet.
public sealed partial class EditorScreen
{
    private enum TerrainBrush { Flatten, Smooth, Slope }

    /// Vegetation: painting (or erasing), the kinds (stand-ins for now) and the one picked.
    private bool _vegetationPaint = true;
    private static readonly string[] VegetationKinds = ["Grass", "Brush", "Deciduous trees", "Conifers"];
    private string? _vegetationKind = VegetationKinds[0];

    private TerrainBrush _terrainBrush = TerrainBrush.Flatten;

    /// Each tool's brush: how far across (metres) and how strong (0 to 1).
    private float _vegetationSize = 20f, _vegetationStrength = 0.5f, _terrainSize = 20f, _terrainStrength = 0.5f;

    /// Where the brush is this frame (the route's metres), if it's over the ground; where a slope started, while it's being drawn.
    private (double X, double Z)? _brushAt, _slopeFrom;

    /// The Vegetation window: Paint or Erase; Object, the kind; the brush.
    private void DrawVegetationWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Vegetation", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Paint##vegetation", _vegetationPaint, half, Accent))
            _vegetationPaint = true;
        ImGui.SameLine();
        if (Segment("Erase##vegetation", !_vegetationPaint, half, Accent))
            _vegetationPaint = false;
        ModelList("Object", "##vegetationkind", VegetationKinds, ref _vegetationKind, width);
        BrushRows("vegetation", ref _vegetationSize, ref _vegetationStrength, width);
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Terrain window: Mode, Flatten, Smooth or Slope; the brush.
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
        var brushing = _tool is Tool.Vegetation or Tool.Terrain && _world3D && _terrain is not null;
        if (!brushing || _tool != Tool.Terrain || _terrainBrush != TerrainBrush.Slope || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _slopeFrom = null;
        if (!brushing || !over || _looking || _pointerGround is not { } ground)
            return;
        _brushAt = ToRoute(_terrain!.Source, ground.X, ground.Z);
        if (_tool == Tool.Terrain && _terrainBrush == TerrainBrush.Slope && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _slopeFrom = _brushAt;
    }

    /// The brush on the ground: a ring round the pointer as big as it is (red, erasing); a slope's line from where it started, a ring at
    /// each end.
    private void DrawBrush(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_brushAt is not { } at)
            return;
        var vegetation = _tool == Tool.Vegetation;
        var color = vegetation ? _vegetationPaint ? AutomaticColor : ControlledColor : Rgba.White;
        var radius = (vegetation ? _vegetationSize : _terrainSize) * 0.5;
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

        if (Project(Ground(source, at), origin, size) is { } middle)
            draw.AddCircleFilled(middle, S(2.5f), color);
    }
}
