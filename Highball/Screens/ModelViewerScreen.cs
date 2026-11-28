using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.World;
using RailWerkz.Core.IO;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The Model Viewer (from the main menu): every model under Content/Meshes, by folder, on the left; the one picked in the middle of the
/// rest of the window (ModelView), on a ground grid at its foot, lit by a sun and the sky. Drag with the left button to turn round it,
/// the right (or middle) to slide, the wheel to come nearer or go further; F frames it again. Under the list, its size and its parts
/// (each one shown or hidden). Escape goes back.
public sealed class ModelViewerScreen : Screen
{
    private ModelView? _view;
    private readonly Camera _camera = new();
    private (string Folder, string[] Models)[] _folders = [];
    private string? _picked;

    /// What the camera turns round, how far off it is, and the sun (its way).
    private float3 _target;
    private float _distance = 10f, _yaw = 0.6f, _pitch = -0.35f;
    private static readonly float3 Sun = new(0.45f, 0.8f, 0.35f);

    /// Where the picture goes (pixels: the window's, past the panel), and the panel's width.
    private (int2 At, int2 Size) _rect;
    private float PanelWidth => S(320f);

    public override void Enter()
    {
        _view = new ModelView();
        var root = Path.Combine(ContentPath.SourceRoot, "Meshes");
        _folders = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*.glb", SearchOption.AllDirectories)
                .GroupBy(f => Path.GetRelativePath(root, Path.GetDirectoryName(f)!).Replace('\\', '/'))
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.Order(StringComparer.OrdinalIgnoreCase).ToArray())).ToArray()
            : [];
    }

    public override void Exit()
    {
        _view?.Dispose();
        _view = null;
    }

    /// A model picked: shown, and the camera framed on it.
    private void Pick(string path)
    {
        _picked = path;
        _view?.Show(path);
        Frame();
    }

    /// The camera turned to the model, as far off as it needs to see all of it.
    private void Frame()
    {
        if (_view is not { Parts.Count: > 0 } view)
            return;
        _target = (view.Low + view.High) * 0.5f;
        var extent = view.High - view.Low;
        _distance = MathF.Max(MathF.Max(extent.X, extent.Y), extent.Z) * 1.6f + 1f;
    }

    public override void Update(float dt)
    {
        var io = ImGui.GetIO();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            Game.Instance.Pop();
            return;
        }

        var over = io.MousePos.X > PanelWidth && !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow);
        if (over && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F, false))
            Frame();
        if (over && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            _yaw += io.MouseDelta.X * 0.008f;
            _pitch = Math.Clamp(_pitch - io.MouseDelta.Y * 0.008f, -1.5f, 1.5f);
        }

        if (over && (ImGui.IsMouseDragging(ImGuiMouseButton.Right) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle)))
        {
            var step = _distance * 0.0015f;
            _target += -_camera.Right * (io.MouseDelta.X * step) + _camera.Up * (io.MouseDelta.Y * step);
        }

        if (over && io.MouseWheel != 0f)
            _distance = Math.Clamp(_distance * MathF.Pow(0.88f, io.MouseWheel), 0.2f, 5000f);

        _camera.Yaw = _yaw;
        _camera.Pitch = _pitch;
        _camera.Near = MathF.Max(0.01f, _distance * 0.005f);
        var eye = _target - _camera.Forward * _distance;
        (_camera.X, _camera.Y, _camera.Z) = (eye.X, eye.Y, eye.Z);
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _rect = (new int2((int)(PanelWidth * scale.X), 0), new int2((int)((size.X - PanelWidth) * scale.X), (int)(size.Y * scale.Y)));

        ImGui.SetNextWindowPos(new float2(0f, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(PanelWidth, size.Y), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        if (ImGui.Begin("Model Viewer##viewer", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove))
        {
            ImGui.TextColored(TextDim.Float4, "Content/Meshes");
            var listHeight = MathF.Max(size.Y * 0.55f, S(200f));
            if (ImGui.BeginChild("##models", new float2(0f, listHeight)))
            {
                var root = Path.Combine(ContentPath.SourceRoot, "Meshes");
                foreach (var (folder, models) in _folders)
                {
                    if (!ImGui.CollapsingHeader($"{folder}  ({models.Length})##{folder}"))
                        continue;
                    foreach (var model in models)
                        if (ImGui.Selectable($"{Path.GetFileNameWithoutExtension(model)}##{model}", model == _picked))
                            Pick(model);
                }
            }

            ImGui.EndChild();

            if (_view is { Parts.Count: > 0 } view && _picked is not null)
            {
                ImGui.Separator();
                var extent = view.High - view.Low;
                ImGui.Text(Path.GetFileName(_picked));
                ImGui.TextColored(TextDim.Float4, $"{extent.X:0.00} x {extent.Y:0.00} x {extent.Z:0.00} m (across, up, along)");
                ImGui.TextColored(TextDim.Float4, $"{view.Parts.Count} parts · F frames it");
                if (ImGui.BeginChild("##parts", new float2(0f, 0f)))
                {
                    foreach (var part in view.Parts)
                    {
                        var shown = part.Shown;
                        if (ImGui.Checkbox($"{part.Name}##{part.Name}", ref shown))
                            part.Shown = shown;
                        var s = part.High - part.Low;
                        ImGui.SameLine();
                        ImGui.TextColored(TextDim.Float4, $"{s.X:0.00} x {s.Y:0.00} x {s.Z:0.00}");
                    }
                }

                ImGui.EndChild();
            }
        }

        ImGui.End();
        ImGui.PopStyleVar();
    }

    public override void RenderWorld(CommandBuffer cmd)
    {
        if (_view is { } view && _rect.Size.X > 0 && _rect.Size.Y > 0)
            view.Render(cmd, _rect.Size, _camera, Sun);
    }

    public override void CompositeWorld(CommandBuffer cmd)
    {
        if (_view is { } view && _rect.Size.X > 0 && _rect.Size.Y > 0)
            view.Composite(cmd, _rect.At, _rect.Size, 1f);
    }
}
