using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Project tab: the route's assets by kind down the left (buildings, signs, lights and utility, then the Content folder's files),
/// the kind's assets as tiles. A click picks one and turns to placing it; a tile dragged into the view turns to placing it as soon as
/// it leaves the tile (its ghost then following the pointer as the tool shows it), and let go over the view, puts it down there.
public sealed partial class EditorScreen
{
    private enum AssetKind { Buildings, Signs, Lineside, Files }

    private static readonly (AssetKind Kind, string Name)[] AssetKinds =
        [(AssetKind.Buildings, "Buildings"), (AssetKind.Signs, "Signs"), (AssetKind.Lineside, "Lights & utility"), (AssetKind.Files, "Content files")];

    private AssetKind _assetKind = AssetKind.Buildings;
    private readonly ImInputString _assetSearch = new(64, ""u8);

    /// An asset held from its tile (which kind, which model, where the button went down); dragged once the pointer's gone a little way.
    private (AssetKind Kind, string Model, float2 From)? _assetHeld;
    private bool _assetDragging;

    /// Set for one frame when a dragged asset's let go over the view: the place tool puts it down there, as a click would.
    private bool _assetDropped;

    /// How far the pointer goes with a tile held before it's a drag (pixels).
    private const float AssetDragPixels = 6f;

    private float _assetTile = 96f;

    private void DrawAssetLibrary()
    {
        // (A drop's had its frame by now: the view's input runs between one drawing and the next.)
        _assetDropped = false;
        ImGui.BeginChild("##assetkinds", new float2(S(170f), 0f), ImGuiChildFlags.None, ImGuiWindowFlags.None);
        foreach (var (kind, name) in AssetKinds)
            if (ImGui.Selectable(name, _assetKind == kind))
                _assetKind = kind;
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("##assettiles", new float2(0f, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.None);
        if (_assetKind == AssetKind.Files)
            _content.Draw();
        else
            AssetTiles();
        ImGui.EndChild();
        AssetDrag();
    }

    /// The kind's assets, those whose names have the search in them, as tiles: a picture where there is one, else the name.
    private void AssetTiles()
    {
        var (names, picked, picture) = AssetsOf(_assetKind);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "Find");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(S(220f));
        ImGui.InputText("##assetsearch", _assetSearch, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(16f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "Size");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(S(120f));
        ImGui.SliderFloat("##assettile", ref _assetTile, 56f, 180f, "%.0f");
        var search = _assetSearch.ToString().Trim();

        if (!ImGui.BeginChild("##assetgrid", new float2(0f, 0f)))
        {
            ImGui.EndChild();
            return;
        }

        var gap = S(6f);
        var cell = S(_assetTile);
        var label = ImGui.GetTextLineHeight();
        var perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (cell + gap)));
        var draw = ImGui.GetWindowDrawList();
        var shown = 0;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, gap));
        foreach (var name in names)
        {
            var title = ModelName(name);
            if (search.Length > 0 && !title.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;
            if (shown++ % perRow != 0)
                ImGui.SameLine();
            var min = ImGui.GetCursorScreenPos();
            var max = min + new float2(cell, cell + label + S(4f));
            ImGui.InvisibleButton($"##asset{name}", max - min, ImGuiButtonFlags.None);
            var hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemActivated())
                _assetHeld = (_assetKind, name, ImGui.GetIO().MousePos);
            if (ImGui.IsItemDeactivated() && !_assetDragging && _assetHeld is { } held && held.Model == name)
            {
                PickAsset(held.Kind, held.Model);
                _assetHeld = null;
            }

            if (hovered && !_assetDragging)
                ImGui.SetTooltip(title);
            if (!ImGui.IsRectVisible(min, max))
                continue;
            var on = name == picked;
            var box = (min, min + new float2(cell, cell));
            draw.AddRectFilled(box.Item1, box.Item2, hovered ? RaisedHover : Raised, S(2f));
            var inner = (box.Item1 + new float2(S(3f), S(3f)), box.Item2 - new float2(S(3f), S(3f)));
            if (picture is null || !picture(draw, name, inner.Item1, inner.Item2))
            {
                draw.PushClipRect(inner.Item1, inner.Item2, true);
                draw.AddText(inner.Item1, TextDim, title);
                draw.PopClipRect();
            }

            if (on)
                draw.AddRect(box.Item1, box.Item2, Accent, S(2f), ImDrawFlags.None, S(2f));
            draw.PushClipRect(new float2(min.X, box.Item2.Y), max, true);
            draw.AddText(new float2(min.X + S(2f), box.Item2.Y + S(2f)), on ? Text : TextDim, title);
            draw.PopClipRect();
        }

        ImGui.PopStyleVar();
        ImGui.EndChild();
    }

    /// A kind's models (read the first time they're asked for), the one its tool has picked, and how a tile's picture is drawn.
    private (string[] Names, string? Picked, Func<ImDrawListPtr, string, float2, float2, bool>? Picture) AssetsOf(AssetKind kind)
    {
        switch (kind)
        {
            case AssetKind.Buildings:
                if (!_buildingModelsRead)
                    ReadBuildingModels();
                return (_structureModels, _structureModel, _buildingPictures.Draw);
            case AssetKind.Signs:
                return (SignMeshes.Names, _signModel,
                    (draw, name, min, max) => SignMeshes.PreviewOf(name) is { } preview && DrawPicture(draw, preview, _signPictures, min, max));
            case AssetKind.Lineside:
                if (!_linesideModelsRead)
                    ReadLinesideModels();
                return (_linesideModels, _linesideModel, null);
            default:
                return ([], null, null);
        }
    }

    /// An asset picked: its tool's model set to it, and the mouse turned to placing it (a light or pole on its own, not a fence or wire).
    private void PickAsset(AssetKind kind, string model)
    {
        switch (kind)
        {
            case AssetKind.Buildings:
                _structureModel = model;
                SetTool(Tool.Buildings);
                break;
            case AssetKind.Signs:
                _signModel = model;
                SetTool(Tool.Signage);
                break;
            case AssetKind.Lineside:
                _linesideModel = model;
                SetTool(Tool.Lineside);
                _linesideMode = LinesideMode.Single;
                break;
            default:
                return;
        }

        _objectsPlace = true;
    }

    /// A held tile followed: past a little way it's a drag (the asset picked, so its ghost shows in the view), its name by the pointer;
    /// let go over the view, put down there; let go anywhere else, nothing more.
    private void AssetDrag()
    {
        if (_assetHeld is not { } held)
            return;
        var mouse = ImGui.GetIO().MousePos;
        if (!_assetDragging && ImGui.IsMouseDown(ImGuiMouseButton.Left) && Distance(mouse, held.From) > S(AssetDragPixels))
        {
            _assetDragging = true;
            PickAsset(held.Kind, held.Model);
        }

        if (_assetDragging)
        {
            var (min, max) = _viewport;
            var inView = mouse.X >= min.X && mouse.Y >= min.Y && mouse.X < max.X && mouse.Y < max.Y;
            if (!inView)
            {
                var draw = ImGui.GetForegroundDrawList();
                var text = ModelName(held.Model);
                var at = mouse + new float2(S(14f), S(10f));
                var size = ImGui.CalcTextSize(text);
                draw.AddRectFilled(at - new float2(S(6f), S(3f)), at + size + new float2(S(6f), S(3f)), Surface, S(2f));
                draw.AddRect(at - new float2(S(6f), S(3f)), at + size + new float2(S(6f), S(3f)), Accent, S(2f), ImDrawFlags.None, 1f);
                draw.AddText(at, Text, text);
            }

            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _assetDropped = inView;
                (_assetHeld, _assetDragging) = (null, false);
            }

            return;
        }

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _assetHeld = null;
    }

    /// Whether the place tool's to put down what's under the pointer this frame: a click, or an asset dropped from the Project.
    private bool PlaceClicked() => ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _assetDropped;
}
