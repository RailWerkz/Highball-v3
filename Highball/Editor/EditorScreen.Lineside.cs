using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Lineside tool's window: Place or Edit across the top, as the Track and Signalling windows; then how they go down (one at a
/// click, or a fence of them on along the track, so far apart), what (a pole or a light, and which, from that kind's own list: the
/// models in Content/Meshes/Lineside, pole_… and light_…), and how far off the track they stand.
public sealed partial class EditorScreen
{
    private enum LinesideMode { Single, Fence }
    private enum LinesideKind { Pole, Light }

    private bool _linesidePlace = true;
    private LinesideMode _linesideMode = LinesideMode.Single;
    private LinesideKind _linesideKind = LinesideKind.Pole;

    /// The models to pick from (their files' names, without the folder or the extension), and the one picked of each kind.
    private string[] _poleModels = [], _lightModels = [];
    private string? _poleModel, _lightModel;
    private bool _linesideModelsRead;

    /// How far off the track's middle they stand, and a fence's spacing, metres.
    private float _linesideOffset = 4.5f, _fenceSpacing = 50f;

    private const string LinesideFolder = "Meshes/Lineside";

    /// The models in Content/Meshes/Lineside read, the first time the window's open: pole_… and light_…, by name.
    private void ReadLinesideModels()
    {
        _linesideModelsRead = true;
        var folder = ContentPath.Get(LinesideFolder);
        var names = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.glb").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        _poleModels = [.. names.Where(n => n.StartsWith("pole_", StringComparison.OrdinalIgnoreCase))];
        _lightModels = [.. names.Where(n => n.StartsWith("light_", StringComparison.OrdinalIgnoreCase))];
        _poleModel ??= _poleModels.FirstOrDefault();
        _lightModel ??= _lightModels.FirstOrDefault();
    }

    /// A model's name as it's shown: past its kind, words for its underscores, its first letter a capital ("light_yard_mast": "Yard mast").
    private static string ModelName(string model)
    {
        var words = model[(model.IndexOf('_') + 1)..].Replace('_', ' ');
        return words.Length == 0 ? model : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// The Lineside window.
    private void DrawLinesideWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Lineside", width))
            return;
        if (!_linesideModelsRead)
            ReadLinesideModels();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), S(6f)));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Place##lineside", _linesidePlace, half, Accent))
            _linesidePlace = true;
        ImGui.SameLine();
        if (Segment("Edit##lineside", !_linesidePlace, half, Accent))
            _linesidePlace = false;

        ImGui.BeginDisabled(!_linesidePlace);
        Section("Mode");
        if (Segment("Single##linesidemode", _linesidePlace && _linesideMode == LinesideMode.Single, half, Accent))
            _linesideMode = LinesideMode.Single;
        ImGui.SameLine();
        if (Segment("Fence##linesidemode", _linesidePlace && _linesideMode == LinesideMode.Fence, half, Accent))
            _linesideMode = LinesideMode.Fence;

        Section("Object");
        if (Segment("Pole##linesidekind", _linesidePlace && _linesideKind == LinesideKind.Pole, half, Accent))
            _linesideKind = LinesideKind.Pole;
        ImGui.SameLine();
        if (Segment("Light##linesidekind", _linesidePlace && _linesideKind == LinesideKind.Light, half, Accent))
            _linesideKind = LinesideKind.Light;

        if (_linesideKind == LinesideKind.Pole)
            ModelList("Pole", "##polemodel", _poleModels, ref _poleModel, width);
        else
            ModelList("Light", "##lightmodel", _lightModels, ref _lightModel, width);

        Section("Placement");
        Slider("##linesideoffset", "Off the track", ref _linesideOffset, 1.5f, 40f, width, "", true, v => RailWerkz.Core.Settings.Units.Length(v));
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider("##fencespacing", "Spacing", ref _fenceSpacing, 3f, 300f, width, "", _linesideMode == LinesideMode.Fence,
            v => RailWerkz.Core.Settings.Units.Length(v));
        ImGui.EndDisabled();

        ImGui.PopStyleVar(2);
        ImGui.End();
    }

    /// A kind's models as a drop-down, under its heading (off if there are none).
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

    // --- Where they'd go (shown only; nothing's kept yet). ---

    /// Where a fence started (the segment, how far along, and the place clicked, for which side), if one's being drawn; and the
    /// poles or lights that would go down this frame, each with the way the track goes by it and whether it's on its left.
    private (TrackSegment Segment, double T, (double X, double Z) Clicked)? _fenceStart;
    private readonly List<((double X, double Z) At, (double X, double Z) Way, bool Left)> _linesideGhost = [];

    /// How near the pointer has to be to track on screen for them to go by it, pixels; how tall they're drawn, metres.
    private const float LinesidePickPixels = 60f;
    private const double PoleHeight = 9.0, LightHeight = 8.0;

    /// Once a frame in 3D with the Lineside tool, placing: where they'd go worked out. Single: one by the track nearest the pointer, on
    /// the pointer's side, so far off. Fence: a click starts a run there, and they'd go on along the track from it towards the pointer
    /// at the spacing; a second click ends it; Delete or Backspace lets it go.
    private void LinesideInput(bool over)
    {
        _linesideGhost.Clear();
        var placing = _tool == Tool.Lineside && _linesidePlace && _world3D && _terrain is not null;
        if (!placing || _linesideMode != LinesideMode.Fence)
            _fenceStart = null;
        if (!placing)
            return;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false)))
            _fenceStart = null;
        if (!over || _looking || _pointerGround is not { } ground)
            return;
        var source = _terrain!.Source;
        var p = ToRoute(source, ground.X, ground.Z);

        if (_fenceStart is { } start && _network.Segments.ContainsKey(start.Segment.Id))
        {
            FenceGhost(start, p);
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
        _linesideGhost.Add((Beside(foot, way, onLeft), way, onLeft));
        if (_linesideMode == LinesideMode.Fence && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _fenceStart = (segment, t, p);
    }

    /// A place so far off the track (the offset) to a side of it, the track going a way there.
    private (double X, double Z) Beside((double X, double Z) on, (double X, double Z) way, bool left)
    {
        var side = JunctionGeometry.LeftOf(way);
        var k = left ? _linesideOffset : -_linesideOffset;
        return (on.X + side.X * k, on.Z + side.Z * k);
    }

    /// A fence from where it started along the track, whichever way gets nearer the pointer, as far as beside it: one every spacing,
    /// on the side it was started on.
    private void FenceGhost((TrackSegment Segment, double T, (double X, double Z) Clicked) start, (double X, double Z) p)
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

        var count = Math.Min((int)(best.Length / Math.Max(_fenceSpacing, 1f)), 2000);
        var (k, walkedTo) = (0, 0.0);
        foreach (var (_, part) in TrackNetwork.Walk(start.Segment, start.T, best.Forward))
        {
            for (; k <= count && k * _fenceSpacing <= walkedTo + part.Length + 1e-6; k++)
            {
                var t = Math.Clamp((k * _fenceSpacing - walkedTo) / Math.Max(part.Length, 1e-9), 0.0, 1.0);
                var way = part.DirectionAt(t);
                _linesideGhost.Add((Beside(part.At(t), way, onLeft), way, onLeft));
            }

            walkedTo += part.Length;
            if (k > count)
                break;
        }
    }

    /// Where they'd go, faint: each pole a post with its crossarm across the track; each light a post with its arm out over the track
    /// and its lamp.
    private void DrawLineside(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        if (_tool != Tool.Lineside || _linesideGhost.Count == 0)
            return;
        var color = Rgba.White.WithAlpha(0.7f);
        var dark = Rgba.Hex(0x101114, 0.6f);
        var light = _linesideKind == LinesideKind.Light;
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
    }
}
