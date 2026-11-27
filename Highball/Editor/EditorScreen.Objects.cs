using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The tools that place objects, laid out as the Track and Signalling windows (Place or Edit across the top, then Mode, then
/// Object): Lights and Utility (poles: telegraph, telecom, distribution) stand by the track, one at a click or a fence of them on
/// along it, so far off it; their models are Content/Meshes/Lineside's (light_…, pole_…). Structures stand anywhere, turned and
/// sized; their models are stand-ins for now.
///
/// Placing shows where they'd go, faint (nothing's kept yet): a light or pole by the track nearest the pointer, on the pointer's
/// side; a fence of them from a click along the track towards the pointer (a second click ends it; Delete or Backspace lets it go);
/// a structure's footprint at the pointer, turned and sized.
public sealed partial class EditorScreen
{
    /// A tool for things by the track: whether it's placing, whether a fence, its models and the one picked, how far off the track's
    /// middle they stand and a fence's spacing (metres).
    private sealed class LinesideTool(string prefix, float offset, float spacing)
    {
        public readonly string Prefix = prefix;
        public bool Place = true, Fence;
        public string[] Models = [];
        public string? Model;
        public float Offset = offset, Spacing = spacing;
    }

    private readonly LinesideTool _lights = new("light_", 3.5f, 40f), _utility = new("pole_", 5f, 50f);
    private bool _linesideModelsRead;
    private const string LinesideFolder = "Meshes/Lineside";

    /// Structures: whether placing, the stand-in models and the one picked, how one's turned (degrees) and sized.
    private bool _structuresPlace = true;
    private static readonly string[] StructureModels = ["Station", "Freight shed"];
    private string? _structureModel = StructureModels[0];
    private float _structureRotation, _structureScale = 1f;

    /// The tool for things by the track that's open, if one is.
    private LinesideTool? OpenLineside => _tool switch { Tool.Lights => _lights, Tool.Utility => _utility, _ => null };

    /// The models in Content/Meshes/Lineside read, the first time a window wanting them is open: light_… and pole_…, by name.
    private void ReadLinesideModels()
    {
        _linesideModelsRead = true;
        var folder = ContentPath.Get(LinesideFolder);
        var names = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.glb").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        foreach (var tool in (ReadOnlySpan<LinesideTool>)[_lights, _utility])
        {
            tool.Models = [.. names.Where(n => n.StartsWith(tool.Prefix, StringComparison.OrdinalIgnoreCase))];
            tool.Model ??= tool.Models.FirstOrDefault();
        }
    }

    /// A model's name as it's shown: past its kind (light_, pole_), words for its underscores, its first letter a capital.
    private static string ModelName(string model)
    {
        var at = model.StartsWith("pole_", StringComparison.OrdinalIgnoreCase) || model.StartsWith("light_", StringComparison.OrdinalIgnoreCase)
            ? model.IndexOf('_') + 1 : 0;
        var words = model[at..].Replace('_', ' ');
        return words.Length == 0 ? model : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// Models as a drop-down, under a heading (off if there are none).
    private static void ModelList(string title, string id, string[] models, ref string? picked, float width)
    {
        Section(title);
        ImGui.BeginDisabled(models.Length == 0);
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(id, picked is null ? "" : ModelName(picked)))
        {
            foreach (var model in models)
                if (ImGui.Selectable(ModelName(model), model == picked))
                    picked = model;
            ImGui.EndCombo();
        }

        ImGui.EndDisabled();
    }

    /// Place or Edit, a row of two across the top of a window; whether it's Place.
    private static bool PlaceEditRow(string id, bool placing, float width)
    {
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment($"Place##{id}", placing, half, Accent))
            placing = true;
        ImGui.SameLine();
        if (Segment($"Edit##{id}", !placing, half, Accent))
            placing = false;
        return placing;
    }

    /// The Lights or Utility window: Place or Edit; Mode, Single or Fence; Object, its models; how far off the track; a fence's
    /// spacing.
    private void DrawLinesideWindow(string name, LinesideTool tool)
    {
        var width = S(340f);
        if (!BeginToolWindow(name, width))
            return;
        if (!_linesideModelsRead)
            ReadLinesideModels();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        tool.Place = PlaceEditRow(name, tool.Place, width);

        ImGui.BeginDisabled(!tool.Place);
        Section("Mode");
        if (Segment($"Single##{name}mode", tool.Place && !tool.Fence, half, Accent))
            tool.Fence = false;
        ImGui.SameLine();
        if (Segment($"Fence##{name}mode", tool.Place && tool.Fence, half, Accent))
            tool.Fence = true;

        ModelList("Object", $"##{name}model", tool.Models, ref tool.Model, width);

        Section("Placement");
        Slider($"##{name}offset", "Off the track", ref tool.Offset, 1.5f, 40f, width, "", true, v => Units.Length(v));
        if (tool.Fence)
        {
            ImGui.Dummy(new float2(0f, S(2f)));
            Slider($"##{name}spacing", "Spacing", ref tool.Spacing, 3f, 300f, width, "", true, v => Units.Length(v));
        }

        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// The Structures window: Place or Edit; Object, its models; how it's turned and sized.
    private void DrawStructuresWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Structures", width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        _structuresPlace = PlaceEditRow("structures", _structuresPlace, width);
        ImGui.BeginDisabled(!_structuresPlace);
        ModelList("Object", "##structuremodel", StructureModels, ref _structureModel, width);
        Section("Placement");
        Slider("##structurerotation", "Rotation", ref _structureRotation, 0f, 360f, width, "0°");
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider("##structurescale", "Scale", ref _structureScale, 0.5f, 2f, width, "0.00×");
        ImGui.EndDisabled();
        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    // --- Where they'd go (shown only; nothing's kept yet). ---

    /// Where a fence started (the segment, how far along, and the place clicked, for which side), if one's being drawn; the lights or
    /// poles that would go down this frame (each with the way the track goes by it and whether it's on its left); the structure that
    /// would, if one would (where).
    private (TrackSegment Segment, double T, (double X, double Z) Clicked)? _fenceStart;
    private readonly List<((double X, double Z) At, (double X, double Z) Way, bool Left)> _linesideGhost = [];
    private (double X, double Z)? _structureGhost;

    /// How near the pointer has to be to track on screen for a light or pole to go by it, pixels; how tall they're drawn, metres; a
    /// structure's footprint at scale 1, metres.
    private const float LinesidePickPixels = 60f;
    private const double PoleHeight = 9.0, LightHeight = 8.0, StructureLength = 14.0, StructureWidth = 9.0;

    /// Once a frame in 3D with an object tool, placing: where they'd go worked out.
    private void ObjectsInput(bool over)
    {
        _linesideGhost.Clear();
        _structureGhost = null;
        var lineside = OpenLineside;
        var placing = _world3D && _terrain is not null && (lineside?.Place ?? (_tool == Tool.Structures && _structuresPlace));
        if (!placing || lineside is not { Fence: true })
            _fenceStart = null;
        if (!placing)
            return;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)))
            _fenceStart = null;
        if (!over || _looking || _pointerGround is not { } ground)
            return;
        var p = ToRoute(_terrain!.Source, ground.X, ground.Z);
        if (lineside is null)
        {
            _structureGhost = p;
            return;
        }

        if (_fenceStart is { } start && _network.Segments.ContainsKey(start.Segment.Id))
        {
            FenceGhost(start, p, lineside);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _fenceStart = null;
            return;
        }

        var reach = S(LinesidePickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / (_viewport.Max - _viewport.Min).Y;
        if (_visibleSegments.Where(s => s.Part.DistanceTo(p) < reach).MinBy(s => s.Part.DistanceTo(p)) is not { } segment)
            return;
        var t = segment.Part.NearestShare(p);
        var foot = segment.Part.At(t);
        var way = segment.Part.DirectionAt(t);
        var left = JunctionGeometry.LeftOf(way);
        var onLeft = (p.X - foot.X) * left.X + (p.Z - foot.Z) * left.Z >= 0.0;
        _linesideGhost.Add((Beside(foot, way, onLeft, lineside.Offset), way, onLeft));
        if (lineside.Fence && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _fenceStart = (segment, t, p);
    }

    /// A place so far off the track to a side of it, the track going a way there.
    private static (double X, double Z) Beside((double X, double Z) on, (double X, double Z) way, bool left, double offset)
    {
        var side = JunctionGeometry.LeftOf(way);
        var k = left ? offset : -offset;
        return (on.X + side.X * k, on.Z + side.Z * k);
    }

    /// A fence from where it started along the track, whichever way gets nearer the pointer, as far as beside it: one every spacing,
    /// on the side it was started on.
    private void FenceGhost((TrackSegment Segment, double T, (double X, double Z) Clicked) start, (double X, double Z) p, LinesideTool tool)
    {
        (bool Forward, double Length, double Distance) best = (true, 0.0, double.MaxValue);
        foreach (var forward in (ReadOnlySpan<bool>)[true, false])
        {
            var walked = 0.0;
            foreach (var (_, part) in TrackNetwork.Walk(start.Segment, start.T, forward))
            {
                var distance = part.DistanceTo(p);
                if (distance < best.Distance)
                    best = (forward, walked + part.NearestShare(p) * part.Length, distance);
                walked += part.Length;
                if (walked > 20000.0)
                    break;
            }
        }

        var first = start.Segment.Part.At(start.T);
        var startWay = start.Segment.Part.DirectionAt(start.T);
        if (!best.Forward)
            startWay = (-startWay.X, -startWay.Z);
        var left = JunctionGeometry.LeftOf(startWay);
        var onLeft = (start.Clicked.X - first.X) * left.X + (start.Clicked.Z - first.Z) * left.Z >= 0.0;

        var count = Math.Min((int)(best.Length / Math.Max(tool.Spacing, 1f)), 2000);
        var (k, walkedTo) = (0, 0.0);
        foreach (var (_, part) in TrackNetwork.Walk(start.Segment, start.T, best.Forward))
        {
            for (; k <= count && k * tool.Spacing <= walkedTo + part.Length + 1e-6; k++)
            {
                var t = Math.Clamp((k * tool.Spacing - walkedTo) / Math.Max(part.Length, 1e-9), 0.0, 1.0);
                var way = part.DirectionAt(t);
                _linesideGhost.Add((Beside(part.At(t), way, onLeft, tool.Offset), way, onLeft));
            }

            walkedTo += part.Length;
            if (k > count)
                break;
        }
    }

    /// Where they'd go, faint: a pole a post with its crossarm across the track; a light a post with its arm out over the track and
    /// its lamp; a structure its footprint, with a tick on its front.
    private void DrawObjects(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var color = Rgba.White.WithAlpha(0.7f);
        var dark = Rgba.Hex(0x101114, 0.6f);
        var light = _tool == Tool.Lights;
        var height = light ? LightHeight : PoleHeight;
        foreach (var (at, way, onLeft) in _linesideGhost)
        {
            if (Project(Ground(source, at), origin, size) is not { } foot || Project(Lifted(source, at, height), origin, size) is not { } top)
                continue;
            draw.AddLine(foot, top, dark, S(4f));
            draw.AddLine(foot, top, color, S(2f));
            var across = JunctionGeometry.LeftOf(way);
            if (light)
            {
                // (Out towards the track.)
                var k = onLeft ? -2.5 : 2.5;
                if (Project(Lifted(source, (at.X + across.X * k, at.Z + across.Z * k), height), origin, size) is { } arm)
                {
                    draw.AddLine(top, arm, color, S(2f));
                    draw.AddCircleFilled(arm, S(3f), Rgba.Hex(0xFFE08A, 0.9f));
                }
            }
            else if (Project(Lifted(source, (at.X + across.X * 1.2, at.Z + across.Z * 1.2), height - 0.6), origin, size) is { } a &&
                     Project(Lifted(source, (at.X - across.X * 1.2, at.Z - across.Z * 1.2), height - 0.6), origin, size) is { } b)
                draw.AddLine(a, b, color, S(2f));
        }

        if (_structureGhost is not { } here)
            return;

        // (Its footprint turned clockwise from north; its front the long side to the south of it unturned.)
        var forward = TrackNetwork.WayOf(_structureRotation);
        var side = JunctionGeometry.LeftOf(forward);
        var (l, w) = (StructureLength * 0.5 * _structureScale, StructureWidth * 0.5 * _structureScale);
        (double X, double Z) Corner(double a, double b) => (here.X + side.X * a + forward.X * b, here.Z + side.Z * a + forward.Z * b);
        var corners = new[] { Corner(-l, -w), Corner(l, -w), Corner(l, w), Corner(-l, w) }.Select(c => Project(Ground(source, c), origin, size)).ToArray();
        if (corners.Any(c => c is null))
            return;
        for (var k = 0; k < 4; k++)
            draw.AddLine(corners[k]!.Value, corners[(k + 1) % 4]!.Value, color, S(2f));
        if (Project(Ground(source, Corner(0.0, w)), origin, size) is { } front && Project(Ground(source, Corner(0.0, w + 3.0 * _structureScale)), origin, size) is { } tick)
            draw.AddLine(front, tick, color, S(2f));
    }
}
