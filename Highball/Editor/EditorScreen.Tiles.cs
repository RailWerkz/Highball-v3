using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;
using Highball.World;

namespace Highball.Editor;

/// The tiles on the map: the grid of 2048 m squares of the route's projection, and picking them. With the Tiles tool open, a left click
/// takes the tile under the pointer, a left drag every tile from the one it started in to the one it's in now. Selecting, they're
/// selected; deselecting, the selected ones among them are marked, and Delete deselects the marked tiles.
public sealed partial class EditorScreen
{
    /// How the tiles are drawn: the grid's lines; tiles selected at 1 m in green, at 8 m in blue, and (Auto) not worked out yet in grey;
    /// those marked to be deselected in red; the block being dragged in white (red while deselecting); each see-through, with a solid edge.
    private static readonly Rgba GridLine = Rgba.Hex(0x2F5D8C, 0.45f);
    private static readonly Rgba FineFill = Rgba.Hex(0x2FB36B, 0.30f);
    private static readonly Rgba FineEdge = Rgba.Hex(0x2FB36B, 0.95f);
    private static readonly Rgba CoarseFill = Rgba.Hex(0x3B82C4, 0.30f);
    private static readonly Rgba CoarseEdge = Rgba.Hex(0x3B82C4, 0.95f);
    private static readonly Rgba AutoFill = Rgba.Hex(0x5E6673, 0.38f);
    private static readonly Rgba AutoEdge = Rgba.Hex(0x7D8593, 0.95f);
    private static readonly Rgba RemoveFill = Rgba.Hex(0xE5484D, 0.32f);
    private static readonly Rgba RemoveEdge = Rgba.Hex(0xE5484D, 0.95f);
    private static readonly Rgba AreaFill = Rgba.Hex(0xFFFFFF, 0.12f);
    private static readonly Rgba AreaEdge = Rgba.Hex(0xFFFFFF, 0.9f);

    /// What a selected tile's terrain comes at: worked out from the track in it (Auto: 1 m with track, 8 m round it), or chosen.
    private enum Detail { Auto, Fine, Coarse }

    /// The grid's drawn (with the Tiles tool open) once a tile's at least this many pixels across; picking works only then too.
    private const float GridShownAt = 6f;

    /// How far the pointer may move during a click and still be a click (pixels), not a drag.
    private const float ClickSlop = 4f;

    /// The most tiles selected at once, so a selection always downloads and builds quickly (Auto's padding counts too, once it's worked
    /// out). A block that won't fit in what's left isn't selected at all, not cut short.
    public const int MostSelected = 64;

    private readonly Dictionary<Tile, Detail> _picked = [];

    /// The tiles downloaded (read from the route's Tiles folder on opening), each at its detail; the download going on, if one is, and
    /// why the last one stopped short, if it did.
    private Dictionary<Tile, TileDetail> _downloaded = [];

    /// The downloaded tiles in the order they're drawn (8 m first, so a 1 m tile's edge is drawn over its neighbours'), worked out
    /// again when they change; and each tile's corners on the map (its units, south-west, south-east, north-east, north-west), worked
    /// out once, so drawing them is no more than scaling.
    private List<(Tile Tile, TileDetail Detail)>? _drawOrder;
    private readonly Dictionary<Tile, (double X, double Y)[]> _corners = [];

    private (double X, double Y)[] CornersOnMap(Tile tile)
    {
        if (_corners.TryGetValue(tile, out var known))
            return known;
        var c = Tiles.CornersOf(tile);
        return _corners[tile] = [.. c.Select(p => (MapX(p.Lon), MapY(p.Lat)))];
    }

    /// A tile's corners on screen.
    private (float2 A, float2 B, float2 C, float2 D) CornersOnScreen(Tile tile)
    {
        var c = CornersOnMap(tile);
        return (MapToScreen(c[0].X, c[0].Y), MapToScreen(c[1].X, c[1].Y), MapToScreen(c[2].X, c[2].Y), MapToScreen(c[3].X, c[3].Y));
    }
    private TileDownload? _download;

    /// The utility lines being fetched, if they are (UtilityFetch); why the last fetch stopped short, if it did; how many 1 m tiles are
    /// without them (worked out again after a download or fetch).
    private UtilityFetch? _utilityFetch;
    private string? _utilityNote;
    private int? _utilitiesMissing;

    /// The water being fetched, if it is (WaterFetch); why the last fetch stopped short, if it did; how many downloaded tiles are
    /// without it (worked out again after a download or fetch).
    private WaterFetch? _waterFetch;
    private string? _waterNote;
    private int? _waterMissing;
    private bool _workedOut;
    private readonly HashSet<Tile> _written = [];
    private string? _downloadNote;

    /// Auto: what's selected is worked out from the track in it; Custom: Select makes tiles what's chosen (1 m or 8 m).
    private bool _customDetail;
    private Detail _customAs = Detail.Fine;
    private readonly HashSet<Tile> _removing = [];
    private float2? _dragFrom;

    /// Whether clicks and drags select tiles or mark them to be deselected (the Tiles window's Select and Deselect).
    private bool _removeMode;

    /// Screen pixels to a unit of the map (its 256-pixel world at zoom 0), and how many metres of the ground a pixel spans at the
    /// middle of the view.
    private double MapScale => Math.Pow(2.0, _zoom);
    private double MetresPerPixel => 40075016.686 * Math.Cos(Lat(_y) * Math.PI / 180.0) / (MapTiles.TileSize * MapScale);

    /// A tile's width on screen at the middle of the view, pixels.
    private double TilePixels => Tiles.Size / MetresPerPixel;

    /// The map's units (x east, y south) to the screen, and back, in the viewport.
    private float2 MapToScreen(double x, double y)
    {
        var (min, max) = _viewport;
        var scale = MapScale;
        return new float2((float)(min.X + (max.X - min.X) * 0.5 + (x - _x) * scale), (float)(min.Y + (max.Y - min.Y) * 0.5 + (y - _y) * scale));
    }

    private (double X, double Y) ScreenToMap(float2 at)
    {
        var (min, max) = _viewport;
        var scale = MapScale;
        return (_x + (at.X - min.X - (max.X - min.X) * 0.5) / scale, _y + (at.Y - min.Y - (max.Y - min.Y) * 0.5) / scale);
    }

    private float2 ToScreen(double lat, double lon) => MapToScreen(MapX(lon), MapY(lat));

    private (double Lat, double Lon) FromScreen(float2 at)
    {
        var (x, y) = ScreenToMap(at);
        return (Lat(y), Lon(x));
    }

    /// The grid, the tiles picked and marked, and the rectangle being dragged.
    private void DrawTiles(ImDrawListPtr draw)
    {
        var (min, max) = _viewport;
        draw.PushClipRect(min, max, true);
        if (_tool == Tool.Tiles && TilePixels >= GridShownAt)
            DrawGrid(draw);
        _drawOrder ??= [.. _downloaded.OrderBy(d => d.Value == TileDetail.Fine).Select(d => (d.Key, d.Value))];
        foreach (var (tile, detail) in _drawOrder)
            DrawDownloaded(draw, tile, detail);
        foreach (var (tile, detail) in _picked)
        {
            if (_removing.Contains(tile))
                DrawTile(draw, tile, RemoveFill, RemoveEdge);
            else
                DrawTile(draw, tile, detail switch { Detail.Fine => FineFill, Detail.Coarse => CoarseFill, _ => AutoFill },
                    detail switch { Detail.Fine => FineEdge, Detail.Coarse => CoarseEdge, _ => AutoEdge });
        }

        if (_dragFrom is { } from && Dragged(from))
        {
            var block = Block(from, ImGui.GetIO().MousePos);
            var red = _removeMode || !Fits(block);
            DrawArea(draw, block, red ? RemoveFill : AreaFill, red ? RemoveEdge : AreaEdge);
        }

        draw.PopClipRect();
    }

    /// The grid's lines across the view: every 2048 m of x and of y the view reaches (lines of the projection, gently curved on the map).
    private void DrawGrid(ImDrawListPtr draw)
    {
        const int Steps = 12;
        var (x0, x1, y0, y1) = ViewBounds(_viewport.Min, _viewport.Max);
        var (i0, i1, j0, j1) = ((int)Math.Floor(x0 / Tiles.Size), (int)Math.Ceiling(x1 / Tiles.Size), (int)Math.Floor(y0 / Tiles.Size), (int)Math.Ceiling(y1 / Tiles.Size));
        if ((i1 - i0) + (j1 - j0) > 4000)
            return;
        var width = S(1f);

        // (Each line drawn a piece at a time, for the curve.)
        void Line(Func<double, (double X, double Y)> along)
        {
            var (lat, lon) = Tiles.Inverse(along(0.0).X, along(0.0).Y);
            var last = ToScreen(lat, lon);
            for (var k = 1; k <= Steps; k++)
            {
                var (x, y) = along(k / (double)Steps);
                (lat, lon) = Tiles.Inverse(x, y);
                var at = ToScreen(lat, lon);
                draw.AddLine(last, at, GridLine, width);
                last = at;
            }
        }

        for (var i = i0; i <= i1; i++)
            Line(t => (i * Tiles.Size, (j0 + (j1 - j0) * t) * Tiles.Size));
        for (var j = j0; j <= j1; j++)
            Line(t => ((i0 + (i1 - i0) * t) * Tiles.Size, j * Tiles.Size));
    }

    /// The projection's x and y a rectangle on screen reaches (sampled round its edges).
    private (double X0, double X1, double Y0, double Y1) ViewBounds(float2 min, float2 max)
    {
        var (x0, x1, y0, y1) = (double.MaxValue, double.MinValue, double.MaxValue, double.MinValue);
        for (var k = 0; k <= 8; k++)
        {
            var t = k / 8f;
            foreach (var at in (ReadOnlySpan<float2>)[new float2(min.X + (max.X - min.X) * t, min.Y), new float2(min.X + (max.X - min.X) * t, max.Y),
                         new float2(min.X, min.Y + (max.Y - min.Y) * t), new float2(max.X, min.Y + (max.Y - min.Y) * t)])
            {
                var (lat, lon) = FromScreen(at);
                var (x, y) = Tiles.Forward(lat, lon);
                (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
            }
        }

        return (x0, x1, y0, y1);
    }

    /// The block of tiles from the one under one point on screen to the one under another, whichever way round: the tiles' columns and
    /// rows, first to last.
    private (int I0, int I1, int J0, int J1) Block(float2 a, float2 b)
    {
        var (latA, lonA) = FromScreen(a);
        var (latB, lonB) = FromScreen(b);
        var (from, to) = (Tiles.At(latA, lonA), Tiles.At(latB, lonB));
        return (Math.Min(from.I, to.I), Math.Max(from.I, to.I), Math.Min(from.J, to.J), Math.Max(from.J, to.J));
    }

    /// The outline round a block of tiles, filled: its edges along the grid's lines (gently curved on the map, so drawn in pieces).
    private void DrawArea(ImDrawListPtr draw, (int I0, int I1, int J0, int J1) block, Rgba fill, Rgba edge)
    {
        const int Steps = 8;
        var (x0, x1, y0, y1) = (block.I0 * Tiles.Size, (block.I1 + 1) * Tiles.Size, block.J0 * Tiles.Size, (block.J1 + 1) * Tiles.Size);
        var outline = new List<float2>();
        void Edge(double xa, double ya, double xb, double yb)
        {
            for (var k = 0; k < Steps; k++)
            {
                var t = k / (double)Steps;
                var (lat, lon) = Tiles.Inverse(xa + (xb - xa) * t, ya + (yb - ya) * t);
                outline.Add(ToScreen(lat, lon));
            }
        }

        Edge(x0, y0, x1, y0);
        Edge(x1, y0, x1, y1);
        Edge(x1, y1, x0, y1);
        Edge(x0, y1, x0, y0);
        var points = outline.ToArray();
        draw.AddConvexPolyFilled(points, fill);
        draw.AddPolyline(points, edge, ImDrawFlags.Closed, S(1.5f));
    }

    private void DrawTile(ImDrawListPtr draw, Tile tile, Rgba fill, Rgba edge)
    {
        var (a, b, d, e) = CornersOnScreen(tile);
        draw.AddQuadFilled(a, b, d, e, fill);
        draw.AddQuad(a, b, d, e, edge, S(1.5f));
    }

    /// A downloaded tile: filled in its resolution's colour (1 m green, 8 m blue), its edge drawn a little inside its own square so
    /// neighbours' edges don't cover it, and hatched once it's big enough on screen, to tell it from one only selected.
    private void DrawDownloaded(ImDrawListPtr draw, Tile tile, TileDetail detail)
    {
        var (a, b, d, e) = CornersOnScreen(tile);
        var (min, max) = _viewport;
        if (Math.Max(Math.Max(a.X, b.X), Math.Max(d.X, e.X)) < min.X || Math.Min(Math.Min(a.X, b.X), Math.Min(d.X, e.X)) > max.X ||
            Math.Max(Math.Max(a.Y, b.Y), Math.Max(d.Y, e.Y)) < min.Y || Math.Min(Math.Min(a.Y, b.Y), Math.Min(d.Y, e.Y)) > max.Y)
            return;
        var color = detail == TileDetail.Fine ? FineEdge : CoarseEdge;
        draw.AddQuadFilled(a, b, d, e, color.WithAlpha(0.22f));
        var side = (b - a).X * (b - a).X + (b - a).Y * (b - a).Y;
        var middle = (a + b + d + e) * 0.25f;
        float2 In(float2 p)
        {
            var toward = middle - p;
            var length = MathF.Sqrt(toward.X * toward.X + toward.Y * toward.Y);
            return length > S(4f) ? p + toward * (S(1.5f) / length) : p;
        }

        draw.AddQuad(In(a), In(b), In(d), In(e), color, S(1.5f));
        if (side < S(16f) * S(16f))
            return;

        // (Lines across it corner to corner: u + v the same along each, u east and v north across the tile.)
        float2 At(float u, float v) => a * ((1f - u) * (1f - v)) + b * (u * (1f - v)) + d * (u * v) + e * ((1f - u) * v);
        const int Lines = 8;
        for (var k = 1; k < Lines; k++)
        {
            var t = 2f * k / Lines;
            var (from, to) = t <= 1f ? (At(t, 0f), At(0f, t)) : (At(1f, t - 1f), At(t - 1f, 1f));
            draw.AddLine(from, to, color.WithAlpha(0.55f), S(1f));
        }
    }

    /// The selection downloaded: each tile at its detail, or (Auto) left to be worked out.
    private void StartDownload()
    {
        (_downloadNote, _workedOut) = (null, false);
        _written.Clear();
        _removing.Clear();
        _download = new TileDownload(
            _picked.Select(p => new TileDownload.Ask(p.Key, p.Value switch { Detail.Fine => TileDetail.Fine, Detail.Coarse => TileDetail.Coarse, _ => null })),
            _roads, _track, RoadKinds, TrackKinds, _world.Regions, MostSelected, _downloaded, _imagery);
    }

    /// Once a frame: what Auto worked the selection out as made the selection, and the tiles written shown as downloaded (and no
    /// longer selected).
    private void PollDownload()
    {
        if (_download is not { } download)
            return;
        var finished = download.Finished;
        if (!_workedOut && download.Worked is { } worked)
        {
            _workedOut = true;
            _picked.Clear();
            foreach (var (tile, detail) in worked)
                if (!_written.Contains(tile))
                    _picked[tile] = detail == TileDetail.Fine ? Detail.Fine : Detail.Coarse;
        }

        while (download.Written.TryDequeue(out var done))
        {
            _downloaded[done.Tile] = done.Detail;
            _drawOrder = null;
            _written.Add(done.Tile);
            _picked.Remove(done.Tile);
        }

        // (A photo written: shown, if it's near; a tile downloaded already that only wanted its photo done with.)
        while (download.Photographed.TryDequeue(out var photographed))
        {
            _world.Renderer?.Imagery.Forget(photographed.Tile);
            if (photographed.Had)
                _picked.Remove(photographed.Tile);
        }

        if (!finished)
            return;
        _downloadNote = download.Cancelled ? null : download.Error;
        _download = null;
        _utilitiesMissing = null;
        // (The 1 m tiles written get their utility lines fetched after.)
        var fine = _written.Where(t => _downloaded.GetValueOrDefault(t) == TileDetail.Fine).ToList();
        if (fine.Count > 0 && _utilityFetch is null && !download.Cancelled)
            StartUtilityFetch(fine);
        // (And every tile written its water, with the tiles round them that have theirs already: their levels near it may change.)
        _waterMissing = null;
        if (_written.Count > 0 && _waterFetch is null && !download.Cancelled)
            StartWaterFetch(WaterFetch.After(_written, _downloaded));
    }

    /// The water of some tiles fetched.
    private void StartWaterFetch(List<Tile> tiles)
    {
        _waterNote = null;
        _waterFetch = new WaterFetch(tiles);
    }

    /// Once a frame: the tiles whose water's come in made again; a fetch finished let go.
    private void PollWaterFetch()
    {
        if (_waterFetch is not { } fetch)
            return;
        var finished = fetch.Finished;
        while (fetch.Written.TryDequeue(out var tile))
            _world.Renderer?.Water.Forget(tile);
        if (!finished)
            return;
        _waterNote = fetch.Cancelled ? null : fetch.Error;
        (_waterFetch, _waterMissing) = (null, null);
    }

    /// The utility lines of some 1 m tiles fetched.
    private void StartUtilityFetch(List<Tile> tiles)
    {
        _utilityNote = null;
        _utilityFetch = new UtilityFetch(tiles);
    }

    /// Once a frame: the tiles whose utility lines have come in get their guides baked; a fetch finished let go.
    private void PollUtilityFetch()
    {
        if (_utilityFetch is not { } fetch)
            return;
        var finished = fetch.Finished;
        while (fetch.Written.TryDequeue(out var tile))
        {
            _utilityTiles.Remove(tile);
            _world.UtilitiesArrived(tile);
        }
        if (!finished)
            return;
        _utilityNote = fetch.Cancelled ? null : fetch.Error;
        (_utilityFetch, _utilitiesMissing) = (null, null);
    }

    /// The progress of a fetch of utility lines, as a download's.
    private void FetchProgress(UtilityFetch fetch, float width) =>
        FetchProgress("Utility lines", fetch.Done, fetch.Failed, fetch.Total, fetch.Bytes, width);

    /// The progress of a fetch of water, as a download's.
    private void WaterProgress(WaterFetch fetch, float width) =>
        FetchProgress("Water", fetch.Done, fetch.Failed, fetch.Total, fetch.Bytes, width);

    private void FetchProgress(string what, int done, int failed, int total, long bytes, float width)
    {
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var (left, right) = ($"{what}: {done} of {total} tiles", $"{bytes / (1024.0 * 1024.0):0.0} MB");
        list.AddText(at, TextDim, left);
        list.AddText(new float2(at.X + width - ImGui.CalcTextSize(right).X, at.Y), TextDim, right);
        ImGui.Dummy(new float2(width, ImGui.CalcTextSize(left).Y));
        var bar = ImGui.GetCursorScreenPos();
        var thick = S(4f);
        var part = total > 0 ? Math.Clamp((done + failed) / (float)total, 0f, 1f) : 0f;
        list.AddRectFilled(bar, bar + new float2(width, thick), Keys ? Well : Rgba.Hex(0x34373E), thick * 0.5f);
        if (part > 0f)
            list.AddRectFilled(bar, bar + new float2(width * part, thick), Accent, thick * 0.5f);
        ImGui.Dummy(new float2(width, thick));
    }

    /// The progress of a download: how many tiles are done of how many, and how much has come in, on one line over a thin bar.
    private void DownloadProgress(TileDownload download, float width)
    {
        var list = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var total = download.Total > 0 ? download.Total : _picked.Count;
        var (left, right) = ($"{download.Done} of {total} tiles", $"{download.Bytes / (1024.0 * 1024.0):0.0} MB");
        var height = ImGui.CalcTextSize(left).Y;
        list.AddText(at, TextDim, left);
        list.AddText(new float2(at.X + width - ImGui.CalcTextSize(right).X, at.Y), TextDim, right);
        ImGui.Dummy(new float2(width, height));

        var bar = ImGui.GetCursorScreenPos();
        var thick = S(4f);
        var part = total > 0 ? Math.Clamp((download.Done + download.Failed) / (float)total, 0f, 1f) : 0f;
        list.AddRectFilled(bar, bar + new float2(width, thick), Keys ? Well : Rgba.Hex(0x34373E), thick * 0.5f);
        if (part > 0f)
            list.AddRectFilled(bar, bar + new float2(width * part, thick), Accent, thick * 0.5f);
        ImGui.Dummy(new float2(width, thick));
    }

    /// The downloaded data of the tiles selected sent to the Recycle Bin (the edits made over them with it).
    private void DeleteSelected()
    {
        foreach (var tile in _picked.Keys.Where(_downloaded.ContainsKey).ToList())
        {
            try
            {
                TileFiles.Delete(tile);
                TerrainSource.Edits.Forget(tile);
                _world.Renderer?.Imagery.Forget(tile);
                _downloaded.Remove(tile);
                _drawOrder = null;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                RailWerkz.Core.Logging.Log.Warn($"Tile {TileFiles.NameOf(tile)}: {e.Message}");
            }
        }
    }

    private static bool Dragged(float2 from)
    {
        var d = ImGui.GetIO().MousePos - from;
        return d.X * d.X + d.Y * d.Y > ClickSlop * ClickSlop;
    }

    /// Clicks and drags, with the Tiles tool open and the pointer over the viewport (once the grid's shown); Delete takes the marked tiles
    /// out.
    private void TileInput(bool over)
    {
        var io = ImGui.GetIO();
        if (_download is not null)
        {
            _dragFrom = null;
            return;
        }

        if (over && _tool == Tool.Tiles && TilePixels >= GridShownAt && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _dragFrom = io.MousePos;
        if (_dragFrom is { } from && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            Take(Dragged(from) ? Block(from, io.MousePos) : Block(io.MousePos, io.MousePos));
            _dragFrom = null;
        }

        if (_tool == Tool.Tiles && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && !io.WantTextInput && _removing.Count > 0)
        {
            DeselectMarked();
            Sfx.Back();
        }
    }

    /// The tiles marked to be deselected, deselected.
    private void DeselectMarked()
    {
        foreach (var tile in _removing)
            _picked.Remove(tile);
        _removing.Clear();
    }

    /// Whether a block's tiles not selected yet fit in what's left of MostSelected.
    private bool Fits((int I0, int I1, int J0, int J1) block)
    {
        var (width, height) = ((long)block.I1 - block.I0 + 1, (long)block.J1 - block.J0 + 1);
        if (width * height > MostSelected)
            return false;
        var added = 0;
        for (var i = block.I0; i <= block.I1; i++)
            for (var j = block.J0; j <= block.J1; j++)
                if (!_picked.ContainsKey(new Tile(i, j)))
                    added++;
        return _picked.Count + added <= MostSelected;
    }

    /// A block of tiles selected (all of it, if it fits in what's left of MostSelected; none of it if it doesn't), or (deselecting) the
    /// selected ones in it marked.
    private void Take((int I0, int I1, int J0, int J1) block)
    {
        if (!_removeMode && !Fits(block))
        {
            Say(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Tiles not selected: no more than {MostSelected:N0} at once"), RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        var (width, height) = ((long)block.I1 - block.I0 + 1, (long)block.J1 - block.J0 + 1);
        if (width * height > 1_000_000)
        {
            Say("Tiles not marked: the block's too big", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }
        for (var i = block.I0; i <= block.I1; i++)
            for (var j = block.J0; j <= block.J1; j++)
            {
                var tile = new Tile(i, j);
                if (!_removeMode)
                    _picked[tile] = _customDetail ? _customAs : Detail.Auto;
                else if (_picked.ContainsKey(tile))
                    _removing.Add(tile);
            }
    }
}
