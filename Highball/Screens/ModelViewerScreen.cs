using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The Model Viewer (from the main menu): every model under Content/Meshes, by folder, down the left; the one picked in the middle
/// (ModelView), on a ground grid at its foot, lit by a sun and the sky; its size and its parts (each one shown or hidden) down the right.
/// Drag with the left button to turn round it, the right (or middle) to slide, the wheel to come nearer or go further; F, or Frame it,
/// frames it again. Escape goes back.
public sealed class ModelViewerScreen : MenuScreen
{
    private ModelView? _view;
    private readonly Camera _camera = new();
    private Folder? _root;
    private string? _picked;

    /// What the camera turns round, how far off it is, and the sun (its way).
    private float3 _target;
    private float _distance = 10f, _yaw = 0.6f, _pitch = -0.35f;
    private static readonly float3 Sun = new(0.45f, 0.8f, 0.35f);

    /// A folder of models: its name (one with nothing in it but another folder, with that one's), where it is, the folders and the models
    /// in it, and how many models that comes to.
    private sealed record Folder(string Name, string Path, Folder[] Folders, string[] Models)
    {
        public int Count { get; } = Models.Length + Folders.Sum(f => f.Count);
    }

    /// The folders opened in the list.
    private readonly HashSet<string> _opened = [];

    /// Where the picture goes (the framebuffer's pixels), whether the pointer's on it, and whether a drag now began there.
    private (int2 At, int2 Size) _rect;
    private bool _over, _dragging;

    protected override string Title => "Model Viewer";
    protected override bool Pictured => false;
    protected override bool Footed => true;

    public override void Enter()
    {
        base.Enter();
        _view = new ModelView();
        var root = Path.Combine(ContentPath.SourceRoot, "Meshes");
        _root = Directory.Exists(root) ? Read(root, "") : null;
    }

    /// A folder and what's under it; those with no models in them left out.
    private static Folder Read(string path, string name)
    {
        var folders = Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase).Select(f => Read(f, Path.GetFileName(f))).Where(f => f.Count > 0).ToArray();
        var models = Directory.EnumerateFiles(path, "*.glb").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return name.Length > 0 && models.Length == 0 && folders.Length == 1
            ? folders[0] with { Name = $"{name}/{folders[0].Name}" }
            : new Folder(name, path, folders, models);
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
        FrameIt();
    }

    /// The camera turned to the model, as far off as it needs to see all of it.
    private void FrameIt()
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
        base.Update(dt);
        if (Keyboard.Pressed(ImGuiKey.F))
            FrameIt();
        if (_over && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Middle)))
            _dragging = true;
        else if (!ImGui.IsAnyMouseDown())
            _dragging = false;
        if (_dragging && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            _yaw += io.MouseDelta.X * 0.008f;
            _pitch = Math.Clamp(_pitch - io.MouseDelta.Y * 0.008f, -1.5f, 1.5f);
        }

        if (_dragging && (ImGui.IsMouseDragging(ImGuiMouseButton.Right) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle)))
        {
            var step = _distance * 0.0015f;
            _target += -_camera.Right * (io.MouseDelta.X * step) + _camera.Up * (io.MouseDelta.Y * step);
        }

        if (_over && io.MouseWheel != 0f)
            _distance = Math.Clamp(_distance * MathF.Pow(0.88f, io.MouseWheel), 0.2f, 5000f);

        _camera.Yaw = _yaw;
        _camera.Pitch = _pitch;
        _camera.Near = MathF.Max(0.01f, _distance * 0.005f);
        var eye = _target - _camera.Forward * _distance;
        (_camera.X, _camera.Y, _camera.Z) = (eye.X, eye.Y, eye.Z);
    }

    protected override void DrawFoot(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        if (MenuParts.Key(draw, "##frame", "Frame it   F", min, new float2(min.X + 190f * k, max.Y), k, KeyWords, enabled: _view is { Parts.Count: > 0 }))
            FrameIt();
    }

    protected override void DrawPage(ImDrawListPtr draw, float2 min, float2 max, float k)
    {
        var (left, right) = (MathF.Round(min.X + 380f * k), MathF.Round(max.X - (_view is { Parts.Count: > 0 } && _picked is not null ? 400f * k : 0f)));
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _rect = (new int2((int)(left * scale.X), (int)(min.Y * scale.Y)), new int2((int)((right - left) * scale.X), (int)((max.Y - min.Y) * scale.Y)));
        _over = !Keyboard.PointerBlocked && ImGui.IsMouseHoveringRect(new float2(left, min.Y), new float2(right, max.Y));

        MenuParts.Panel(draw, min, new float2(left, max.Y));
        MenuParts.Heading(draw, 24f, min + new float2(16f, 26f) * k, k, Text, "Content/Meshes");
        if (MenuParts.Begin("##models", new float2(min.X + k, min.Y + 50f * k), new float2(left - k, max.Y - k), k))
            Models(ImGui.GetWindowDrawList(), k);
        MenuParts.End();

        if (_view is not { Parts.Count: > 0 } view || _picked is null || right >= max.X)
            return;
        MenuParts.Panel(draw, new float2(right, min.Y), max);
        if (MenuParts.Begin("##model", new float2(right + k, min.Y + k), max - new float2(k, k), k))
            Model(ImGui.GetWindowDrawList(), view, k);
        MenuParts.End();
    }

    /// The folders, each with how many models are in it, and what's in those opened, further in.
    private void Models(ImDrawListPtr list, float k)
    {
        if (_root is null)
            return;
        var at = ImGui.GetCursorScreenPos();
        MenuParts.Reach(Inside(list, _root, at.X, ImGui.GetContentRegionAvail().X, at.Y, 0, k));
    }

    private float Inside(ImDrawListPtr list, Folder folder, float left, float wide, float y, int depth, float k)
    {
        var inset = (15f + 20f * depth) * k;
        foreach (var inner in folder.Folders)
        {
            var opened = _opened.Contains(inner.Path);
            var (a, b) = (new float2(left, y), new float2(left + wide, y + 34f * k));
            if (opened)
                list.AddRectFilled(a, b, Raised);
            if (MenuParts.Row(list, $"##{inner.Path}", a, b, false, out _, (_, _) =>
                {
                    var middle = (a.Y + b.Y) * 0.5f;
                    var edge = b.X - 23f * k - MenuParts.Figures(list, 13f, new float2(b.X - 15f * k, middle), k, Accent, $"{inner.Count}", Align.Right);
                    Cut(list, new float2(a.X + inset, middle), edge, k, Text, inner.Name);
                }) && !_opened.Remove(inner.Path))
                _opened.Add(inner.Path);
            y = b.Y;
            if (opened)
                y = Inside(list, inner, left, wide, y, depth + 1, k);
        }

        foreach (var model in folder.Models)
        {
            var (a, b) = (new float2(left, y), new float2(left + wide, y + 32f * k));
            var on = model == _picked;
            if (MenuParts.Row(list, $"##{model}", a, b, on, out _, (_, _) =>
                    Cut(list, new float2(a.X + inset, (a.Y + b.Y) * 0.5f), b.X - 8f * k, k, on ? OnAccent : Text, Path.GetFileNameWithoutExtension(model))) && !on)
                Pick(model);
            y = b.Y;
        }

        return y;
    }

    /// The model picked: its name, its size, and its parts.
    private void Model(ImDrawListPtr list, ModelView view, float k)
    {
        var at = ImGui.GetCursorScreenPos();
        var (left, right, y) = (at.X + 15f * k, at.X + ImGui.GetContentRegionAvail().X - 15f * k, at.Y);
        list.PushClipRect(new float2(left, y), new float2(right, y + 64f * k), true);
        MenuParts.Heading(list, 32f, new float2(left, y + 31f * k), k, Text, Path.GetFileNameWithoutExtension(_picked!));
        list.PopClipRect();
        y += 71f * k;
        var extent = view.High - view.Low;
        foreach (var (name, figure) in new[] { ("Across", $"{extent.X:0.00} m"), ("Up", $"{extent.Y:0.00} m"), ("Along", $"{extent.Z:0.00} m"), ("Parts", $"{view.Parts.Count}") })
        {
            MenuParts.Reading(list, name, figure, left, right, y, k);
            y += 27f * k;
        }

        MenuParts.Heading(list, 19f, new float2(left, y + 20f * k), k, Accent, "Parts");
        y += 38f * k;
        for (var i = 0; i < view.Parts.Count; i++)
        {
            var part = view.Parts[i];
            var s = part.High - part.Low;
            var figures = $"{s.X:0.00} x {s.Y:0.00} x {s.Z:0.00}";
            var edge = right - Canvas.TextSize(Mono, 17f * k, figures).X - 10f * k;
            list.PushClipRect(new float2(left, y), new float2(edge, y + 36f * k), true);
            if (Instruments.Tick(list, $"##part{i}", part.Name, part.Shown, new float2(left, y + 3f * k), k * MenuParts.Larger).Clicked)
                part.Shown = !part.Shown;
            list.PopClipRect();
            MenuParts.Figures(list, 13f, new float2(right, y + 18f * k), k, TextDim, figures, Align.Right);
            y += 36f * k;
        }

        MenuParts.Reach(y + 8f * k);
    }

    private static void Cut(ImDrawListPtr list, float2 at, float right, float k, Rgba colour, string words)
    {
        list.PushClipRect(new float2(at.X, at.Y - 17f * k), new float2(right, at.Y + 17f * k), true);
        MenuParts.Words(list, 15f, at, k, colour, words);
        list.PopClipRect();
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
