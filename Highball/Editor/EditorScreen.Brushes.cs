using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The brush tools, laid out as the other windows, painting and shaping the tiles' edits (World.TileEdits). Cover paints the ground
/// (Ground: one of Content/Materials/Library/Ground's materials, over the land cover's own, every 2 m) or what grows (Vegetation: a kind, every
/// 8 m; shown as a heatmap over the ground while it's being painted), Paint, or Erase (what's been painted taken back off, to the land
/// cover's own). Terrain shapes the heights, every metre: Flatten
/// (to the height set, typed or sampled with Alt and a click on the ground or a building; or, none set, where the button went down), Smooth, Slope (an even grade from where the
/// button went down to where it comes up, ending at the height set; laid as it comes up) or Erase (back toward the ground as it was
/// downloaded). Erasing, a heatmap shows where the ground's been edited, of what's being erased. Each has a brush, so big and so strong,
/// drawn as a ring on the ground round the pointer, full strength over its inner half and fading out to its edge; held down, it works
/// for as long as it's held, faster the stronger it is (each byte stepped by a dithered fraction, so a weak brush still works, slowly).
/// Each stroke is one step to undo, and the tiles it touched are saved when it's done.
public sealed partial class EditorScreen
{
    private enum TerrainBrush { Flatten, Smooth, Slope, Erase }
    private enum CoverLayer { Ground, Vegetation }

    /// Cover: painting (or erasing), which map, the ground's materials (Content/Materials/Library/Ground's folders the terrain has a layer
    /// for, GroundTextures.Materials; read the first time the window's open) and the one picked, the vegetation's kind picked.
    private bool _coverPaint = true;
    private CoverLayer _coverLayer = CoverLayer.Ground;
    private string[] _groundMaterials = [];
    private string? _groundMaterial;
    private bool _groundMaterialsRead;
    private string? _vegetationKind = TileEdits.VegetationKinds[0];
    private const string GroundFolder = "Materials/Library/Ground";

    private TerrainBrush _terrainBrush = TerrainBrush.Flatten;

    /// Each tool's brush: how far across (metres) and how strong (0 to 1).
    private float _coverSize = 20f, _coverStrength = 0.5f, _terrainSize = 20f, _terrainStrength = 0.5f;

    /// Where the brush is this frame (the route's metres), if it's over the ground; where a slope started, while it's being drawn.
    private (double X, double Z)? _brushAt, _slopeFrom;

    /// The stroke being made while the button's held, and what it's made on: the source, the height a flatten's to, the tiles it's
    /// touched (their edits), and whether it's shaped the heights.
    private BrushStroke? _stroke;

    /// The deck the brush is on this frame, if it's on one laid by outline (EditorScreen.Outlines), and how high; and those the stroke's
    /// painted, their paint as it's got to.
    private (int Id, double Y)? _brushDeck;
    private readonly Dictionary<int, DeckPaint> _strokeDecks = [];

    /// How near the brush's height ground or a deck has to be to be painted with what it's on (metres).
    private const double BrushLevel = 1.5;
    private float _flattenTo;
    private readonly Dictionary<Tile, TileEdits> _strokeTiles = [];
    private bool _strokeShaped;

    /// Each vegetation cell the stroke's touched (its tile's edits, where in it): what it was before the stroke, and how far the stroke
    /// has taken it (0 to 1), so it's worked exactly, rounded to its byte only as it's written.
    private readonly Dictionary<(TileEdits Tile, int X, int Z), (byte Kind, byte Density, double Amount)> _vegetationStroke = [];

    /// The height set (typed, or sampled with Alt and a click), that Flatten flattens to and a slope ends at; none until one is.
    private float? _sampledHeight;

    /// How far under a building's surface the height sampled there is, so ground flattened to it doesn't show through it (metres).
    private const float UnderBuilding = 0.03f;

    /// The height under the pointer, for the terrain brushes: a building's surface, where there's one nearer than the ground, else the
    /// ground's; none where there's neither.
    private float? HeightUnder(float2 mouse, TerrainSource source, float2 origin, float2 size)
    {
        var way = Ray(mouse, origin, size);
        double? ground = Pick(mouse, origin, size, source) is { } g
            ? ((g.X - _camera.X) * way.X + (g.Y - _camera.Y) * way.Y + (g.Z - _camera.Z) * way.Z) / (way.X * way.X + way.Y * way.Y + way.Z * way.Z)
            : null;
        double? building = null;
        if (_world.Renderer?.Buildings is { } buildings)
        {
            var (x, z) = source.ToRoute(_camera.X, _camera.Z);
            foreach (var o in _world.Track.Objects.Values)
                if (o.Kind == ObjectKind.Structure && Math.Abs(o.X - x) < BuildingMeshes.DrawReach && Math.Abs(o.Z - z) < BuildingMeshes.DrawReach &&
                    buildings.Hit(o, (x, _camera.Y, z), (way.X, way.Y, way.Z)) is { } at && at < (building ?? double.MaxValue))
                    building = at;
        }

        if (building is { } b && b < (ground ?? double.MaxValue))
            return (float)(_camera.Y + way.Y * b) - UnderBuilding;
        return ground is { } t ? (float)(_camera.Y + way.Y * t) : null;
    }

    /// For dithering each frame's step of a byte: a fraction of a step taken as a whole one that often.
    private readonly Random _dither = new();

    private int Dither(double steps) => (int)Math.Floor(steps + _dither.NextDouble());

    /// The Cover window: Paint or Erase; Layer, Ground or Vegetation; the material or kind (painting); the brush. The materials are read
    /// from the repository's Content, not the build's copy of it (which keeps what's since been taken out).
    private void DrawCoverWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Cover", ref width))
            return;
        ReadGroundMaterials();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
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
                ModelList("Kind", "##vegetationkind", TileEdits.VegetationKinds, ref _vegetationKind, width);
        }

        BrushRows("cover", ref _coverSize, ref _coverStrength, width);
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// The ground's materials read, the first time they're wanted.
    private void ReadGroundMaterials()
    {
        if (_groundMaterialsRead)
            return;
        _groundMaterialsRead = true;
        var folder = Path.Combine(ContentPath.SourceRoot, GroundFolder);
        _groundMaterials = Directory.Exists(folder)
            ? [.. Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>().Where(GroundTextures.Materials.Contains)
                .Order(StringComparer.OrdinalIgnoreCase)]
            : [];
        _groundMaterial ??= _groundMaterials.FirstOrDefault();
    }

    /// The Terrain window: Flatten, Smooth, Slope or Erase; the brush.
    private void DrawTerrainWindow()
    {
        var width = S(340f);
        if (!BeginToolWindow("Terrain", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        var quarter = new float2((width - S(24f)) / 4f, 0f);
        foreach (var brush in (ReadOnlySpan<TerrainBrush>)[TerrainBrush.Flatten, TerrainBrush.Smooth, TerrainBrush.Slope, TerrainBrush.Erase])
        {
            if (brush != TerrainBrush.Flatten)
                ImGui.SameLine();
            if (Segment($"{brush}##terrainbrush", _terrainBrush == brush, quarter, Accent))
                _terrainBrush = brush;
        }

        if (_terrainBrush is TerrainBrush.Flatten or TerrainBrush.Slope && _sampledHeight is { } sampled)
        {
            Section("Height");
            var value = Units.Length(sampled);
            ImGui.TextColored(TextDim.Float4, "Sampled");
            ImGui.SameLine(width - ImGui.CalcTextSize(value).X);
            ImGui.TextColored(Text.Float4, value);
        }

        BrushRows("terrain", ref _terrainSize, ref _terrainStrength, width);
        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    /// A brush's size and strength, under its heading.
    private static void BrushRows(string id, ref float size, ref float strength, float width)
    {
        Section("Brush");
        Slider($"##{id}size", "Size", ref size, 2f, 200f, width, "", true, v => Units.Length(v));
        ImGui.Dummy(new float2(0f, S(2f)));
        Slider($"##{id}strength", "Strength", ref strength, 0f, 1f, width, "0%");
    }

    private bool Sloping => _tool == Tool.Terrain && _terrainBrush == TerrainBrush.Slope;

    /// Once a frame in 3D with a brush tool: where the brush is; the button down starts a stroke (a slope's where it starts), held it
    /// works the brush, up it ends the stroke (a slope's laid then). The vegetation's heatmap shown while it's what's being painted.
    private void BrushInput(bool over)
    {
        _brushAt = null;
        var brushing = _tool is Tool.Cover or Tool.Terrain && _world3D && _world.Terrain is not null;
        if (_world.Renderer is { } renderer)
            renderer.Overlay = !brushing ? GroundOverlay.None
                : _tool == Tool.Terrain ? _terrainBrush == TerrainBrush.Erase ? GroundOverlay.ShapedHeights : GroundOverlay.None
                : _coverLayer == CoverLayer.Ground ? _coverPaint ? GroundOverlay.None : GroundOverlay.PaintedGround
                : _coverPaint ? GroundOverlay.Vegetation : GroundOverlay.PaintedVegetation;
        if (brushing)
            BrushKeys();
        var down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if (brushing && over && !_fly.Looking && _pointerGround is { } ground)
            _brushAt = _world.Terrain!.Source.ToRoute(ground.X, ground.Z);
        _brushDeck = null;
        if (brushing && over && !_fly.Looking && _tool == Tool.Cover && _coverLayer == CoverLayer.Ground &&
            DeckAt(ImGui.GetIO().MousePos, _world.Terrain!.Source, _viewport.Min, _viewport.Max - _viewport.Min) is { } on)
            (_brushAt, _brushDeck) = (_world.Terrain.Source.ToRoute(on.At.X, on.At.Z), (on.Id, on.At.Y));

        if (_stroke is not null && (!down || !brushing))
        {
            if (brushing && Sloping && _slopeFrom is { } start && _brushAt is { } end)
                Slope(_world.Terrain!.Source, start, end);
            EndStroke();
        }

        if (!brushing || !down)
            _slopeFrom = null;
        var alt = ImGui.IsKeyDown(ImGuiKey.LeftAlt) || ImGui.IsKeyDown(ImGuiKey.RightAlt);
        if (brushing && over && !_fly.Looking && _tool == Tool.Terrain && alt && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _sampledHeight = HeightUnder(ImGui.GetIO().MousePos, _world.Terrain!.Source, _viewport.Min, _viewport.Max - _viewport.Min) ?? _sampledHeight;
            return;
        }

        if (!brushing || _brushAt is not { } at)
            return;
        var source = _world.Terrain!.Source;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && _stroke is null)
        {
            (_stroke, _strokeShaped) = (new BrushStroke(), false);
            _strokeTiles.Clear();
            _strokeDecks.Clear();
            _vegetationStroke.Clear();
            var (x, z) = source.FromRoute(at);
            _flattenTo = _sampledHeight ?? source.HeightAt(x, z);
            if (Sloping)
                _slopeFrom = at;
        }

        if (_stroke is null || !down || Sloping)
            return;
        var (bx, bz) = source.FromRoute(at);
        var (radius, strength) = _tool == Tool.Cover ? (_coverSize * 0.5, _coverStrength) : (_terrainSize * 0.5, _terrainStrength);
        // (How far it goes this frame at full strength: a stronger brush much faster, the same over a second whatever the frame rate.)
        var rate = 1.0 - Math.Exp(-12.0 * strength * strength * ImGui.GetIO().DeltaTime);
        if (_tool == Tool.Cover && _coverLayer == CoverLayer.Ground)
        {
            PaintGround(source, bx, bz, radius, rate);
            PaintDecks(source, at, radius, rate);
        }
        else if (_tool == Tool.Cover)
            PaintVegetation(source, bx, bz, radius, rate);
        else
            Shape(source, bx, bz, radius, rate);
    }

    /// [ and ] make the brush smaller and bigger (an eighth at a time), - and = weaker and stronger (5% at a time); held, they repeat.
    /// Not while typing.
    private void BrushKeys()
    {
        if (ImGui.GetIO().WantTextInput)
            return;
        ref var size = ref _tool == Tool.Cover ? ref _coverSize : ref _terrainSize;
        ref var strength = ref _tool == Tool.Cover ? ref _coverStrength : ref _terrainStrength;
        if (Bindings.Pressed("Brush.Smaller"))
            size = Math.Clamp(size / 1.125f, 2f, 200f);
        if (Bindings.Pressed("Brush.Larger"))
            size = Math.Clamp(size * 1.125f, 2f, 200f);
        if (Bindings.Pressed("Brush.Weaker"))
            strength = Math.Clamp(MathF.Round((strength - 0.05f) * 20f) / 20f, 0f, 1f);
        if (Bindings.Pressed("Brush.Stronger"))
            strength = Math.Clamp(MathF.Round((strength + 0.05f) * 20f) / 20f, 0f, 1f);
    }

    /// The stroke done: kept to undo (if it changed anything), the tiles it touched saved, and what's drawn far worked out again if it
    /// shaped the ground.
    private void EndStroke()
    {
        var stroke = _stroke!;
        _stroke = null;
        stroke.Finish();
        // (What it painted on decks is their outlines' own, changed with it as one step.)
        _world.Outlines.Begin();
        foreach (var (id, paint) in _strokeDecks)
        {
            if (_world.Outlines.Items.TryGetValue(id, out var outline))
                _world.Outlines.Set(outline, outline.Look with { Paint = paint.Any ? paint : null });
            _world.BrushDeck(id, null);
        }

        var outlines = _world.Outlines.End();
        if (!stroke.Empty || outlines is not null)
            Keep(new EditStep(null, null, stroke.Empty ? null : stroke, Outlines: outlines));
        _strokeDecks.Clear();
        foreach (var edits in _strokeTiles.Values)
            TerrainSource.Edits.Save(edits);
        if (_strokeShaped && _world.Terrain is { } terrain)
        {
            terrain.Source.GroundEdited();
            foreach (var id in _strokeTiles.Keys)
                _world.GuidesDue(terrain.Source.Route(id));
        }
        _strokeTiles.Clear();
        _vegetationStroke.Clear();
    }

    /// How much of a brush works at a distance from its middle, over its radius (0 to 1): all of it over the inner half, easing out to
    /// nothing at its edge.
    private static double Falloff(double t)
    {
        if (t <= 0.5)
            return 1.0;
        var u = Math.Clamp((t - 0.5) / 0.5, 0.0, 1.0);
        return 1.0 - u * u * (3.0 - 2.0 * u);
    }

    /// Less than this isn't worked at all: past the brush's edge.
    private const double Faint = 1e-6;

    /// The edits of the tile a cell's in (cells of a side a tile, east and south from the origin), and where in it; null if it isn't a
    /// built tile. Told to the stroke, so the blocks it writes are kept.
    private TileEdits? StrokeTile(TerrainSource source, int cx, int cz, int side, out int x, out int z)
    {
        var (i, k) = (TerrainSource.FloorDiv(cx, side), TerrainSource.FloorDiv(cz, side));
        (x, z) = (cx - i * side, cz - k * side);
        var id = new Tile(i, -k - 1);
        if (!_strokeTiles.TryGetValue(id, out var edits))
        {
            if (!source.Built.Contains(id))
                return null;
            _strokeTiles[id] = edits = source.EditsOf(id);
        }

        _stroke!.On(edits);
        return edits;
    }

    /// The decks within the brush, at the height it's at, painted as the ground is (PaintGround), each metre of them; what's erased is
    /// ballast again.
    private void PaintDecks(TerrainSource source, (double X, double Z) at, double radius, double rate)
    {
        var material = _coverPaint ? Array.IndexOf(GroundTextures.Materials, _groundMaterial) : -1;
        if (_world.Decks.Count == 0 || _coverPaint && material < 0)
            return;
        var y = _brushDeck?.Y ?? (source.FromRoute(at) is var here ? source.HeightAt(here.X, here.Z) : 0.0);
        foreach (var deck in _world.Decks.Values)
        {
            var (x0, z0, x1, z1) = ((int)Math.Floor(deck.Bounds.X0), (int)Math.Floor(deck.Bounds.Z0), (int)Math.Ceiling(deck.Bounds.X1), (int)Math.Ceiling(deck.Bounds.Z1));
            var (fx, fz, tx, tz) = (Math.Max(x0, (int)Math.Ceiling(at.X - radius)), Math.Max(z0, (int)Math.Ceiling(at.Z - radius)),
                Math.Min(x1, (int)Math.Floor(at.X + radius)), Math.Min(z1, (int)Math.Floor(at.Z + radius)));
            if (fx > tx || fz > tz || Math.Abs(deck.Height(at.X, at.Z) - y) > BrushLevel || !_world.Outlines.Items.TryGetValue(deck.Id, out var outline))
                continue;
            if (!_strokeDecks.TryGetValue(deck.Id, out var paint))
            {
                if (!_coverPaint && outline.Look.Paint is null)
                    continue;
                _strokeDecks[deck.Id] = paint = DeckPaint.Over(x0, z0, x1, z1, outline.Look.Paint);
            }

            for (var z = fz; z <= tz; z++)
                for (var x = fx; x <= tx; x++)
                    if (rate * Falloff(Math.Sqrt((x - at.X) * (x - at.X) + (z - at.Z) * (z - at.Z)) / radius) is var w && w >= Faint)
                        Paint(ref paint.Cells[(z - z0) * paint.Wide + x - x0], material, w);
            _world.BrushDeck(deck.Id, paint);
        }
    }

    /// A place's paint taken so far toward one material (none: toward none), the others making way.
    private void Paint(ref GroundPaint cell, int material, double w)
    {
        var others = 0;
        for (var k = 0; k < GroundPaint.Slots; k++)
            if (cell.AmountIn(k) is > 0 and var amount && cell.MaterialIn(k) is var m && m != material)
            {
                amount -= Dither(amount * w);
                cell.Put(k, m, amount);
                others += amount;
            }

        if (material >= 0 && Math.Min(255 - others, cell[material] + Dither((255 - cell[material]) * w)) is > 0 and var now)
            cell.Set(material, now);
    }

    /// The ground painted round (x, z) (the world's metres): each 2 m cell pushed toward the material picked, by rate where the brush is
    /// full (the other materials making way); erased, all of them taken back toward the land cover's own.
    private void PaintGround(TerrainSource source, double x, double z, double radius, double rate)
    {
        var material = _coverPaint ? Array.IndexOf(GroundTextures.Materials, _groundMaterial) : -1;
        if (_coverPaint && material < 0)
            return;
        const double Cell = TileEdits.GroundCell;
        var rows = new Dictionary<TileEdits, (int Z0, int Z1)>();
        for (var cz = (int)Math.Floor((z - radius) / Cell); cz <= (int)Math.Floor((z + radius) / Cell); cz++)
            for (var cx = (int)Math.Floor((x - radius) / Cell); cx <= (int)Math.Floor((x + radius) / Cell); cx++)
            {
                var (dx, dz) = ((cx + 0.5) * Cell - x, (cz + 0.5) * Cell - z);
                var w = rate * Falloff(Math.Sqrt(dx * dx + dz * dz) / radius);
                // (On a deck, only ground level with it: not what's under it.)
                if (w < Faint || _brushDeck is { } deck && Math.Abs(source.HeightAt((cx + 0.5) * Cell, (cz + 0.5) * Cell) - deck.Y) > BrushLevel ||
                    StrokeTile(source, cx, cz, TileEdits.GroundCells, out var tx, out var tz) is not { } edits)
                    continue;
                if (!_coverPaint && edits.Ground.Get(tx, tz).Total == 0)
                    continue;
                ref var cell = ref edits.Ground.At(tx, tz, _stroke);
                Paint(ref cell, material, w);
                rows[edits] = rows.TryGetValue(edits, out var r) ? (Math.Min(r.Z0, tz), Math.Max(r.Z1, tz)) : (tz, tz);
            }

        foreach (var (edits, (z0, z1)) in rows)
            edits.Painted(z0, z1);
        if (rows.Count > 0)
            TerrainSource.Edits.PaintChanged();
    }

    /// What grows painted round (x, z), every 8 m, starting from what grows there now (the land cover's own canopy where nothing's been
    /// painted), so a stroke's faint edge fades into it: painting, thickened toward full by rate (None, thinned toward nothing), and the
    /// kind picked once the stroke's taken it half way (before that it keeps its kind, the land cover's own kept as LandCover);
    /// erasing, what's painted taken back toward the land cover's own, and once it's there (or the stroke's taken it all the way) not
    /// painted at all. Each cell's worked from where it was when the stroke started, exactly, so overlapping passes build up evenly.
    private void PaintVegetation(TerrainSource source, double x, double z, double radius, double rate)
    {
        var kind = (byte)(Array.IndexOf(TileEdits.VegetationKinds, _vegetationKind) + 1);
        if (_coverPaint && kind == 0)
            return;
        const double Cell = TileEdits.VegetationCell;
        const int Ratio = TileEdits.GroundCells / TileEdits.VegetationCells;
        var rows = new Dictionary<TileEdits, (int Z0, int Z1)>();
        for (var cz = (int)Math.Floor((z - radius) / Cell); cz <= (int)Math.Floor((z + radius) / Cell); cz++)
            for (var cx = (int)Math.Floor((x - radius) / Cell); cx <= (int)Math.Floor((x + radius) / Cell); cx++)
            {
                var (dx, dz) = ((cx + 0.5) * Cell - x, (cz + 0.5) * Cell - z);
                var w = rate * Falloff(Math.Sqrt(dx * dx + dz * dz) / radius);
                if (w < Faint || StrokeTile(source, cx, cz, TileEdits.VegetationCells, out var tx, out var tz) is not { } edits)
                    continue;
                var own = source.CanopyAt((cx + 0.5) * Cell, (cz + 0.5) * Cell) * 255.0;
                if (!_vegetationStroke.TryGetValue((edits, tx, tz), out var start))
                {
                    var was = edits.Vegetation.Get(tx, tz);
                    if (!_coverPaint && was.Kind == 0)
                        continue;
                    start = was.Kind == 0 ? (TileEdits.LandCover, (byte)Math.Round(own), 0.0) : (was.Kind, was.Density, 0.0);
                }
                else if (!_coverPaint && edits.Vegetation.Get(tx, tz).Kind == 0)
                    continue;

                start.Amount = 1.0 - (1.0 - start.Amount) * (1.0 - w);
                _vegetationStroke[(edits, tx, tz)] = start;
                ref var cell = ref edits.Vegetation.At(tx, tz, _stroke);
                if (_coverPaint)
                    (cell.Kind, cell.Density) = (start.Amount >= 0.5 ? kind : start.Kind,
                        (byte)Math.Round(start.Density + ((kind == TileEdits.NoVegetation ? 0 : 255) - start.Density) * start.Amount));
                else
                {
                    var density = (byte)Math.Round(start.Density + (own - start.Density) * start.Amount);
                    (cell.Kind, cell.Density) = start.Amount >= 0.995 || start.Amount >= 0.5 && Math.Abs(density - own) < 1.0
                        ? ((byte)0, (byte)0)
                        : (start.Amount >= 0.5 ? TileEdits.LandCover : start.Kind, density);
                }
                rows[edits] = rows.TryGetValue(edits, out var r) ? (Math.Min(r.Z0, tz), Math.Max(r.Z1, tz)) : (tz, tz);
            }

        foreach (var (edits, (z0, z1)) in rows)
            edits.Painted(z0 * Ratio, z1 * Ratio + Ratio - 1);
        if (rows.Count > 0)
            TerrainSource.Edits.PaintChanged();
    }

    /// The heights shaped round (x, z), every metre, as the brush picked does: flattened toward the height the stroke started at,
    /// smoothed toward the ground round each (over 2 m either way), or erased back toward the ground as it was downloaded.
    private void Shape(TerrainSource source, double x, double z, double radius, double rate)
    {
        var (gx0, gz0) = ((int)Math.Floor(x - radius), (int)Math.Floor(z - radius));
        var (gx1, gz1) = ((int)Math.Ceiling(x + radius), (int)Math.Ceiling(z + radius));
        // (The ground as it is first, a margin round it for smoothing, so what's shaped this frame doesn't feed into its neighbours.)
        const int Margin = 2;
        var side = gx1 - gx0 + 1 + Margin * 2;
        var heights = new float[side * (gz1 - gz0 + 1 + Margin * 2)];
        for (var j = 0; j < heights.Length / side; j++)
            for (var i = 0; i < side; i++)
                heights[j * side + i] = source.TryHeight(gx0 - Margin + i, gz0 - Margin + j, out var h) ? h : float.NaN;

        float Height(int gx, int gz) => heights[(gz - gz0 + Margin) * side + gx - gx0 + Margin];
        for (var gz = gz0; gz <= gz1; gz++)
            for (var gx = gx0; gx <= gx1; gx++)
            {
                var w = rate * Falloff(Math.Sqrt((gx - x) * (gx - x) + (gz - z) * (gz - z)) / radius);
                var here = Height(gx, gz);
                if (w < Faint || float.IsNaN(here))
                    continue;
                float? to = null;
                if (_terrainBrush == TerrainBrush.Flatten)
                    to = here + (_flattenTo - here) * (float)w;
                else if (_terrainBrush == TerrainBrush.Smooth)
                {
                    var (sum, count) = (0f, 0);
                    for (var j = -Margin; j <= Margin; j++)
                        for (var i = -Margin; i <= Margin; i++)
                            if (Height(gx + i, gz + j) is var h && !float.IsNaN(h))
                                (sum, count) = (sum + h, count + 1);
                    to = here + (sum / count - here) * (float)w;
                }

                ShapeSample(source, gx, gz, to, w);
            }

        Shaped(source, gx0, gz0, gx1, gz1);
    }

    /// The heights in the sample rectangle shaped: the patches over it built again, and the rows of the tiles' edits it covers packed
    /// again (for the heatmap of what's shaped).
    private void Shaped(TerrainSource source, int gx0, int gz0, int gx1, int gz1)
    {
        source.HeightsEdited(gx0 - 1, gz0 - 1, gx1 + 1, gz1 + 1);
        _strokeShaped = true;
        var q = source.Quads;
        foreach (var (id, edits) in _strokeTiles)
        {
            var top = -(id.J + 1) * q;
            var (z0, z1) = (Math.Max((gz0 - top) / 2, 0), Math.Min((gz1 - top) / 2, TileEdits.GroundCells - 1));
            if (z0 <= z1)
                edits.Painted(z0, z1);
        }

        TerrainSource.Edits.PaintChanged();
    }

    /// A slope laid from one place to another (the route's metres), once, as the button comes up: the ground within the brush of the
    /// line between them taken toward an even grade from the height at the first to the height set (none set, the height at the
    /// second), by the brush's strength.
    private void Slope(TerrainSource source, (double X, double Z) start, (double X, double Z) end)
    {
        var (ax, az) = source.FromRoute(start);
        var (bx, bz) = source.FromRoute(end);
        var (ha, hb) = (source.HeightAt(ax, az), _sampledHeight ?? source.HeightAt(bx, bz));
        var radius = _terrainSize * 0.5;
        var (lx, lz) = (bx - ax, bz - az);
        var length2 = Math.Max(lx * lx + lz * lz, 1e-6);
        var (gx0, gz0) = ((int)Math.Floor(Math.Min(ax, bx) - radius), (int)Math.Floor(Math.Min(az, bz) - radius));
        var (gx1, gz1) = ((int)Math.Ceiling(Math.Max(ax, bx) + radius), (int)Math.Ceiling(Math.Max(az, bz) + radius));
        for (var gz = gz0; gz <= gz1; gz++)
            for (var gx = gx0; gx <= gx1; gx++)
            {
                var t = Math.Clamp(((gx - ax) * lx + (gz - az) * lz) / length2, 0.0, 1.0);
                var (dx, dz) = (gx - (ax + lx * t), gz - (az + lz * t));
                var w = _terrainStrength * Falloff(Math.Sqrt(dx * dx + dz * dz) / radius);
                if (w < Faint || !source.TryHeight(gx, gz, out var here))
                    continue;
                ShapeSample(source, gx, gz, here + (float)((ha + (hb - ha) * t - here) * w), w);
            }

        Shaped(source, gx0, gz0, gx1, gz1);
    }

    /// A height sample shaped: its mask taken up by w and its target set so the ground there comes out at the height given; or (no
    /// height: erasing) its mask taken down by w. Written into every tile the sample's in (one on an edge two tiles share is in both).
    private void ShapeSample(TerrainSource source, int gx, int gz, float? to, double w)
    {
        if (!source.TryBaseHeight(gx, gz, out var downloaded))
            return;
        var q = source.Quads;
        var (i, k) = (TerrainSource.FloorDiv(gx, q), TerrainSource.FloorDiv(gz, q));
        for (var di = 0; di <= (gx - i * q == 0 ? 1 : 0); di++)
            for (var dk = 0; dk <= (gz - k * q == 0 ? 1 : 0); dk++)
            {
                var (ti, tk) = (i - di, k - dk);
                var id = new Tile(ti, -tk - 1);
                if (!_strokeTiles.TryGetValue(id, out var edits))
                {
                    if (!source.Built.Contains(id))
                        continue;
                    _strokeTiles[id] = edits = source.EditsOf(id);
                }

                var (sx, sz) = (gx - ti * q, gz - tk * q);
                if (to is null && edits.Heights.Get(sx, sz).Mask == 0)
                    continue;
                _stroke!.On(edits);
                ref var edit = ref edits.Heights.At(sx, sz, _stroke);
                if (to is not { } height)
                {
                    edit.Mask = (byte)(edit.Mask - Dither(edit.Mask * w));
                    continue;
                }

                edit.Mask = (byte)(edit.Mask + Dither((255 - edit.Mask) * w));
                if (edit.Mask > 0)
                    edit.Target = downloaded + (height - downloaded) * 255f / edit.Mask;
            }
    }

    /// A stroke put back as it was before it (undoing) or after it (redoing): its tiles' paint and heights brought up to date, and saved.
    private void PutStroke(BrushStroke stroke, bool after)
    {
        var source = _world.Terrain?.Source;
        var q = (int)Tiles.Size;
        foreach (var (edits, grid, block) in stroke.Put(after))
        {
            var local = source is null ? (Tile?)null : new Tile(edits.Tile.I - source.Origin.I, edits.Tile.J - source.Origin.J);
            if (source is not null)
                source.EditsOf(local!.Value);
            const int Block = EditGrid<GroundPaint>.Block;
            if (grid == edits.Heights)
            {
                if (source is null)
                    continue;
                var (bx, bz) = (block % edits.Heights.Blocks * Block, block / edits.Heights.Blocks * Block);
                var (x0, z0) = (local!.Value.I * q + bx, -(local.Value.J + 1) * q + bz);
                source.HeightsEdited(x0 - 1, z0 - 1, x0 + Block + 1, z0 + Block + 1);
                source.GroundEdited();
                _world.GuidesDue(edits.Tile);
                edits.Painted(bz / 2, Math.Min((bz + Block) / 2, TileEdits.GroundCells - 1));
                TerrainSource.Edits.PaintChanged();
            }
            else
            {
                var ratio = grid == edits.Ground ? 1 : TileEdits.GroundCells / TileEdits.VegetationCells;
                var blocks = grid == edits.Ground ? edits.Ground.Blocks : edits.Vegetation.Blocks;
                var z0 = block / blocks * Block * ratio;
                edits.Painted(z0, Math.Min(z0 + Block * ratio, TileEdits.GroundCells) - 1);
                TerrainSource.Edits.PaintChanged();
            }
        }

        foreach (var edits in stroke.Tiles)
            TerrainSource.Edits.Save(edits);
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
        Ring(draw, source, at, radius, color, origin, size, _brushDeck is { } deck ? _world.Decks.GetValueOrDefault(deck.Id) : null);
        if (_slopeFrom is not { } from)
            return;
        Ring(draw, source, from, radius, color.WithAlpha(0.6f), origin, size);
        if (Project(Ground(source, from), origin, size) is { } a && Project(Ground(source, at), origin, size) is { } b)
            draw.AddLine(a, b, color, S(2f));
    }

    /// A ring on the ground (or a deck) round a place, so far out.
    private void Ring(ImDrawListPtr draw, TerrainSource source, (double X, double Z) at, double radius, Rgba color, float2 origin, float2 size, OutlineDeck? deck = null)
    {
        const int Steps = 48;
        float2? last = null;
        for (var k = 0; k <= Steps; k++)
        {
            var angle = k * Math.Tau / Steps;
            (double X, double Z) out_ = (at.X + Math.Cos(angle) * radius, at.Z + Math.Sin(angle) * radius);
            var on = deck?.Contains(out_) == true ? OutlineOnScreen(out_, deck.Height(out_.X, out_.Z), source, origin, size) : Project(Ground(source, out_), origin, size);
            if (on is { } p && last is { } q)
            {
                draw.AddLine(q, p, Rgba.Hex(0x101114, 0.5f), S(4f));
                draw.AddLine(q, p, color, S(2f));
            }

            last = on;
        }
    }
}
