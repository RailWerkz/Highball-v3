using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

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

    /// Auto: what's selected is worked out from the track in it; Custom: Select makes tiles what's chosen (1 m or 8 m).
    private bool _customDetail;
    private Detail _customAs = Detail.Fine;
    private readonly HashSet<Tile> _removing = [];
    private float2? _dragFrom;

    /// Whether clicks and drags select tiles or mark them to be deselected (the Tiles window's Select and Deselect).
    private bool _removeMode;

    /// A tile's width on screen at the middle of the view, pixels.
    private double TilePixels => Tiles.Size * MapTiles.TileSize * Math.Pow(2.0, _zoom) / (40075016.686 * Math.Cos(Lat(_y) * Math.PI / 180.0));

    private float2 ToScreen(double lat, double lon)
    {
        var (min, max) = _viewport;
        var scale = Math.Pow(2.0, _zoom);
        return new float2((float)(min.X + (max.X - min.X) * 0.5 + (MapX(lon) - _x) * scale), (float)(min.Y + (max.Y - min.Y) * 0.5 + (MapY(lat) - _y) * scale));
    }

    private (double Lat, double Lon) FromScreen(float2 at)
    {
        var (min, max) = _viewport;
        var scale = Math.Pow(2.0, _zoom);
        return (Lat(_y + (at.Y - min.Y - (max.Y - min.Y) * 0.5) / scale), Lon(_x + (at.X - min.X - (max.X - min.X) * 0.5) / scale));
    }

    /// The grid, the tiles picked and marked, and the rectangle being dragged.
    private void DrawTiles(ImDrawListPtr draw)
    {
        var (min, max) = _viewport;
        draw.PushClipRect(min, max, true);
        if (_showTiles && TilePixels >= GridShownAt)
            DrawGrid(draw);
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
        var c = Tiles.CornersOf(tile);
        var (a, b, d, e) = (ToScreen(c[0].Lat, c[0].Lon), ToScreen(c[1].Lat, c[1].Lon), ToScreen(c[2].Lat, c[2].Lon), ToScreen(c[3].Lat, c[3].Lon));
        draw.AddQuadFilled(a, b, d, e, fill);
        draw.AddQuad(a, b, d, e, edge, S(1.5f));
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
        if (over && _showTiles && TilePixels >= GridShownAt && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _dragFrom = io.MousePos;
        if (_dragFrom is { } from && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            Take(Dragged(from) ? Block(from, io.MousePos) : Block(io.MousePos, io.MousePos));
            _dragFrom = null;
        }

        if (_showTiles && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && !io.WantTextInput)
            DeselectMarked();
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
            return;
        var (width, height) = ((long)block.I1 - block.I0 + 1, (long)block.J1 - block.J0 + 1);
        if (width * height > 1_000_000)
            return;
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
