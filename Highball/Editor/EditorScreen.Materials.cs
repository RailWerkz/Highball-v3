using Brutal.ImGuiApi;
using Highball.App;
using Highball.World;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Inspector's material rows (a track run's Look, a bridge's): what's set, or Default and what that is (its use's, Uses.xml); clicked,
/// a grid of the library's materials of the kinds that make sense there (their previews), Default first. A set's (ties: each picks one)
/// materials are each clicked on or off; the rest's one picked closes it.
public sealed partial class EditorScreen
{
    /// Previews shown so far (loaded the first time they're on screen, two a frame at most), and how many this frame.
    private readonly Dictionary<string, (Texture2D Texture, ImTextureRef Ref)?> _materialThumbs = new(StringComparer.OrdinalIgnoreCase);
    private int _materialThumbLoads;
    private int _materialThumbFrame;

    /// A material row: its label, and a button saying what's set; clicked, the picker. Returns true with what's now set (null: default)
    /// when that's changed.
    private bool MaterialRow(string label, string id, string? current, string use, string[] kinds, bool set, float width, out string? picked)
    {
        picked = current;
        var useMaterials = MaterialLibrary.Uses.TryGetValue(use, out var u) ? string.Join(", ", u.Materials) : "";
        var shown = current is null ? $"Default ({useMaterials})" : current.Replace(" ", ", ");
        var margin = Beside(label);
        if ((_form ? KeyButton($"{shown}##{id}", false, new float2(width - margin, 0f)) : Press($"{shown}##{id}", new float2(width - margin, 0f))))
            ImGui.OpenPopup($"##pick{id}");
        if (!ImGui.BeginPopup($"##pick{id}"))
            return false;

        var changed = false;
        var chosen = current?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList() ?? [];
        var tile = S(84f);
        if (Segment($"Default##{id}default", current is null, new float2(tile * 4f + S(24f), 0f), Accent) && current is not null)
        {
            (picked, changed) = (null, true);
            ImGui.CloseCurrentPopup();
        }

        var materials = MaterialLibrary.Materials.Where(m => kinds.Contains(m.Kind, StringComparer.OrdinalIgnoreCase)).ToArray();
        for (var k = 0; k < materials.Length; k++)
        {
            var m = materials[k];
            if (k % 4 != 0)
                ImGui.SameLine();
            ImGui.BeginGroup();
            var on = chosen.Contains(m.Name, StringComparer.OrdinalIgnoreCase);
            var clicked = MaterialThumb(m) is { } thumb
                ? ImGui.ImageButton($"##{id}{m.Name}", thumb, new float2(tile, tile))
                : Press($"{m.Name}##{id}{m.Name}", new float2(tile + S(8f), tile + S(6f)));
            if (on)
                ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Accent, 3f, ImDrawFlags.None, 2f);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + tile);
            ImGui.TextColored((on ? Text : TextDim).Float4, m.Name);
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            if (!clicked)
                continue;
            if (set)
            {
                if (on)
                    chosen.RemoveAll(n => string.Equals(n, m.Name, StringComparison.OrdinalIgnoreCase));
                else
                    chosen.Add(m.Name);
                picked = chosen.Count == 0 ? null : string.Join(' ', chosen);
            }
            else
            {
                picked = m.Name;
                ImGui.CloseCurrentPopup();
            }

            changed = picked != current;
        }

        ImGui.EndPopup();
        return changed;
    }

    /// A material's preview (its folder's {Name}.png), loaded the first time it's asked for; none if it has none, or until it's loaded.
    private ImTextureRef? MaterialThumb(MaterialLibrary.Material material)
    {
        if (_materialThumbs.TryGetValue(material.Name, out var have))
            return have?.Ref;
        if (ImGui.GetFrameCount() != _materialThumbFrame)
            (_materialThumbFrame, _materialThumbLoads) = (ImGui.GetFrameCount(), 0);
        if (_materialThumbLoads++ >= 2)
            return null;
        try
        {
            if (MaterialLibrary.PreviewOf(material) is not { } file)
                _materialThumbs[material.Name] = null;
            else
            {
                var texture = Texture2D.LoadFile(file, false, true, srgb: true);
                _materialThumbs[material.Name] = (texture, Game.Instance.AddTexture(texture));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            _materialThumbs[material.Name] = null;
        }

        return _materialThumbs[material.Name]?.Ref;
    }

    /// The previews let go (when the editor's left).
    private void DisposeMaterialThumbs()
    {
        foreach (var thumb in _materialThumbs.Values)
            if (thumb is { } t)
            {
                Game.Instance.RemoveTexture(t.Ref);
                Gpu.Defer(t.Texture.Dispose);
            }

        _materialThumbs.Clear();
    }

    /// A row's name before its control (in EDITOR_V5, in the margin); how much of the row it takes.
    private static float Beside(string label)
    {
        if (_form)
        {
            FormLabel(label);
            return 0f;
        }

        ImGui.TextColored(TextDim.Float4, label);
        ImGui.SameLine(S(92f));
        return S(92f);
    }

    /// A track run's Look rows: its ballast, ties (a set: each tie picks one), tie plates, rail, oil and oil mat, each set on all of it as one
    /// change (TrackMaterials); what's shown the first segment's where they differ.
    private void LookRows(List<TrackSegment> run, float width)
    {
        Heading("Look");
        var look = run[0].Look ?? new TrackMaterials();
        void Set(Func<TrackMaterials, TrackMaterials> with) =>
            SetRide(run, s => new SegmentRide(s.Cant, s.Rail, s.Ties, with(s.Look ?? new TrackMaterials()).OrNone));
        if (MaterialRow("Ballast", $"ballast{run[0].Id}", look.Ballast, "Track.Ballast", ["Aggregate"], false, width, out var ballast))
            Set(l => l with { Ballast = ballast });
        if (MaterialRow("Ties", $"ties{run[0].Id}", look.Ties, "Track.Ties", ["Wood", "Concrete"], true, width, out var ties))
            Set(l => l with { Ties = ties });
        if (MaterialRow("Tie plates", $"plates{run[0].Id}", look.Plates, "Track.TiePlates", ["Metal", "Rust"], false, width, out var plates))
            Set(l => l with { Plates = plates });
        if (MaterialRow("Rail", $"railmat{run[0].Id}", look.Rail, "Track.RailBase", ["Metal", "Rust"], false, width, out var rail))
            Set(l => l with { Rail = rail });

        var third = new float2((width - Beside("Oil") - S(16f)) / 3f, 0f);
        foreach (var (grime, name) in (ReadOnlySpan<(Grime, string)>)[(Grime.None, "None"), (Grime.Light, "Light"), (Grime.Heavy, "Heavy")])
        {
            var now = run.All(s => (s.Look?.Oil ?? Grime.None) == grime);
            if (Segment($"{name}##oil{run[0].Id}", now, third, Accent) && !now)
                Set(l => l with { Oil = grime == Grime.None ? null : grime });
            if (grime != Grime.Heavy)
                ImGui.SameLine();
        }

        third = new float2((width - Beside("Oil mat") - S(16f)) / 3f, 0f);
        foreach (var (mat, name) in (ReadOnlySpan<(OilMat, string)>)[(OilMat.None, "None"), (OilMat.Between, "Between"), (OilMat.Full, "Full")])
        {
            var now = run.All(s => (s.Look?.Mat ?? OilMat.None) == mat);
            if (Segment($"{name}##oilmat{run[0].Id}", now, third, Accent) && !now)
                Set(l => l with { Mat = mat == OilMat.None ? null : mat });
            if (mat != OilMat.Full)
                ImGui.SameLine();
        }
    }
}
