using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.Core.IO;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// The Content folder: its folders down the left, the picked folder's files as tiles (images with a thumbnail).
public sealed class ContentBrowser : IDisposable
{
    private static readonly string[] Images = [".png", ".jpg", ".jpeg"];

    private string _folder = ContentPath.SourceRoot;
    private string[] _files = [];
    private string? _listed;
    private readonly ImInputString _search = new(64, ""u8);
    private readonly Dictionary<string, (Texture2D Texture, ImTextureRef Ref)?> _thumbs = [];
    private int _loadsThisFrame;

    public string? Picked { get; private set; }

    /// The material being dragged (its id under Content/Materials, "Terrain/Rocks022"), for a drop target to take (AcceptMaterial).
    private static string? _dragged;
    private const string MaterialPayload = "MATERIAL";

    /// The material dropped on the item just drawn, if one was.
    public static string? AcceptMaterial() =>
        _dragged is not null && !ImGui.AcceptDragDropPayload(MaterialPayload, ImGuiDragDropFlags.None).IsNull() ? _dragged : null;

    /// The material a folder or file is part of (the folder with a material.json it's in, or that one of its sizes is in), by its id.
    private static string? MaterialOf(string path)
    {
        var root = Path.GetFullPath(Path.Combine(ContentPath.SourceRoot, "Materials"));
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        for (var k = 0; k < 2 && dir is not null; k++, dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "material.json")))
            {
                var full = Path.GetFullPath(dir);
                return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    ? full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/') : null;
            }

        return null;
    }

    /// The item just drawn dragged as its material, if it's part of one.
    private static void DragMaterial(string path)
    {
        if (MaterialOf(path) is not { } material || !ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
            return;
        _dragged = material;
        ImGui.SetDragDropPayload(MaterialPayload, default, 0, ImGuiCond.None);
        ImGui.Text(material);
        ImGui.EndDragDropSource();
    }

    public void Draw()
    {
        _loadsThisFrame = 0;
        ImGui.BeginChild("##folders", new float2(Style.S(220f), 0f));
        Folder(ContentPath.SourceRoot, "Content");
        ImGui.EndChild();
        ImGui.SameLine();

        ImGui.BeginChild("##files", new float2(0f, 0f));
        if (_listed != _folder)
        {
            _listed = _folder;
            _files = Directory.Exists(_folder) ? [.. Directory.GetFiles(_folder).Where(f => !f.EndsWith(".tmp")).Order(StringComparer.OrdinalIgnoreCase)] : [];
        }

        ImGui.SetNextItemWidth(Style.S(240f));
        ImGui.InputTextWithHint("##contentsearch"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var search = _search.ToString().Trim();
        var tile = Style.S(96f);
        var perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + Style.S(8f)) / (tile + Style.S(8f))));
        var shown = 0;
        foreach (var file in _files)
        {
            var name = Path.GetFileName(file);
            if (search.Length > 0 && !name.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;
            if (shown++ % perRow != 0)
                ImGui.SameLine();
            ImGui.BeginGroup();
            var picked = Picked == file;
            if (Thumb(file) is { } thumb)
            {
                if (ImGui.ImageButton($"##{name}", thumb, new float2(tile, tile)))
                    Picked = file;
            }
            else if (ImGui.Button($"{Path.GetExtension(name).TrimStart('.').ToUpperInvariant()}##{name}", new float2(tile + Style.S(8f), tile + Style.S(6f))))
                Picked = file;

            DragMaterial(file);
            if (picked)
                ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Style.Accent, 3f, ImDrawFlags.None, 2f);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + tile);
            ImGui.TextWrapped(name);
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
        }

        ImGui.EndChild();
    }

    private void Folder(string path, string label)
    {
        string[] children;
        try
        {
            children = [.. Directory.GetDirectories(path).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (IOException)
        {
            return;
        }

        var flags = (children.Length == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None) | ImGuiTreeNodeFlags.OpenOnArrow |
                    (path == _folder ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None) |
                    (path == ContentPath.SourceRoot ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        var open = ImGui.TreeNodeEx($"{label}###{path}", flags);
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
            _folder = path;
        DragMaterial(path);
        if (!open)
            return;
        foreach (var child in children)
            Folder(child, Path.GetFileName(child));
        ImGui.TreePop();
    }

    /// An image's thumbnail, loaded the first time it's on screen (two a frame at most).
    private ImTextureRef? Thumb(string file)
    {
        if (!Images.Contains(Path.GetExtension(file).ToLowerInvariant()))
            return null;
        if (_thumbs.TryGetValue(file, out var have))
            return have?.Ref;
        if (_loadsThisFrame++ >= 2)
            return null;
        try
        {
            var texture = Texture2D.LoadFile(file, false, true);
            _thumbs[file] = (texture, Game.Instance.AddTexture(texture));
        }
        catch (Exception)
        {
            _thumbs[file] = null;
        }

        return _thumbs[file]?.Ref;
    }

    public void Dispose()
    {
        foreach (var thumb in _thumbs.Values)
            if (thumb is { } t)
            {
                Game.Instance.RemoveTexture(t.Ref);
                Gpu.Defer(t.Texture.Dispose);
            }

        _thumbs.Clear();
    }
}
