using Brutal.ImGuiApi;
using RailWerkz.Core.IO;
using RailWerkz.UI;

namespace Highball.Editor;

/// What can be placed, by category, as tiles: the models in Content/Meshes. The Place tool takes what's picked here.
public sealed class ContentBrowser
{
    private static readonly string[] Categories = ["Track pieces", "Signals", "Lineside", "Structures", "Vegetation", "Vehicles"];

    private int _category;
    private readonly ImInputString _search = new(64, ""u8);
    private readonly Dictionary<string, string[]> _files = [];

    /// The asset picked, as a path under Content, or null.
    public string? Picked { get; private set; }

    private string[] FilesOf(string category)
    {
        if (_files.TryGetValue(category, out var files))
            return files;
        var folder = Path.Combine(ContentPath.SourceRoot, "Meshes", category.Replace(" ", ""));
        files = Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*.glb", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(ContentPath.SourceRoot, f)).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
        return _files[category] = files;
    }

    public void Draw()
    {
        // Categories down the left, the tiles to the right.
        ImGui.BeginChild("##categories", new float2(Style.S(170f), 0f));
        for (var i = 0; i < Categories.Length; i++)
            if (ImGui.Selectable($"{Categories[i]}  ({FilesOf(Categories[i]).Length})", i == _category))
                _category = i;
        ImGui.EndChild();
        ImGui.SameLine();

        ImGui.BeginChild("##tiles", new float2(0f, 0f));
        ImGui.SetNextItemWidth(Style.S(260f));
        ImGui.InputTextWithHint("##contentsearch"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var search = _search.ToString().Trim();
        var files = FilesOf(Categories[_category]).Where(f => search.Length == 0 || f.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled($"Nothing in {Categories[_category].ToLowerInvariant()} yet. Models come across from v2 with the Place tool.");
        }
        else
        {
            var tile = Style.S(110f);
            var perRow = Math.Max(1, (int)(ImGui.GetContentRegionAvail().X / (tile + Style.S(8f))));
            for (var i = 0; i < files.Count; i++)
            {
                if (i % perRow != 0)
                    ImGui.SameLine();
                var name = Path.GetFileNameWithoutExtension(files[i]);
                if (ImGui.Selectable($"{name}##{i}", Picked == files[i], ImGuiSelectableFlags.None, new float2(tile, tile * 0.6f)))
                    Picked = files[i];
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(files[i]);
            }
        }

        ImGui.EndChild();
    }
}
