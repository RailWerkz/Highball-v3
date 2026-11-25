using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The cells on the map: the grid of 2048 m squares of the route's projection, and picking them. With the Cells tool open, a left click
/// takes the cell under the pointer, a left drag every cell from the one it started in to the one it's in now. Selecting, they're
/// selected; deselecting, the selected ones among them are marked, and Delete deselects the marked cells.
public sealed partial class EditorScreen
{
    /// How the cells are drawn: the grid's lines, the cells picked in green, those marked for removal in red, the block being dragged in the
    /// grid's blue (red while removing); each see-through, with a solid edge.
    private static readonly Rgba GridLine = Rgba.Hex(0x2F5D8C, 0.45f);
    private static readonly Rgba PickedFill = Rgba.Hex(0x2FB36B, 0.30f);
    private static readonly Rgba PickedEdge = Rgba.Hex(0x2FB36B, 0.95f);
    private static readonly Rgba RemoveFill = Rgba.Hex(0xE5484D, 0.32f);
    private static readonly Rgba RemoveEdge = Rgba.Hex(0xE5484D, 0.95f);
    private static readonly Rgba AreaFill = Rgba.Hex(0x3B82C4, 0.14f);
    private static readonly Rgba AreaEdge = Rgba.Hex(0x3B82C4, 0.95f);

    /// The grid's drawn (with the Cells tool open) once a cell's at least this many pixels across; picking works only then too.
    private const float GridShownAt = 6f;

    /// How far the pointer may move during a click and still be a click (pixels), not a drag.
    private const float ClickSlop = 4f;

    /// The most cells one area can pick (a drag at the edge of the grid's zooms covers a great many).
    private const int MostPerArea = 50000;

    private readonly HashSet<Cell> _picked = [];
    private readonly HashSet<Cell> _removing = [];
    private float2? _dragFrom;

    /// Whether clicks and drags select cells or mark them to be deselected (the Cells window's Select and Deselect).
    private bool _removeMode;

    /// A cell's width on screen at the middle of the view, pixels.
    private double CellPixels => Cells.Size * MapTiles.TileSize * Math.Pow(2.0, _zoom) / (40075016.686 * Math.Cos(Lat(_y) * Math.PI / 180.0));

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

    /// The grid, the cells picked and marked, and the rectangle being dragged.
    private void DrawCells(ImDrawListPtr draw)
    {
        var (min, max) = _viewport;
        draw.PushClipRect(min, max, true);
        if (_showCells && CellPixels >= GridShownAt)
            DrawGrid(draw);
        foreach (var cell in _picked)
        {
            var removing = _removing.Contains(cell);
            DrawCell(draw, cell, removing ? RemoveFill : PickedFill, removing ? RemoveEdge : PickedEdge);
        }

        if (_dragFrom is { } from && Dragged(from))
            DrawArea(draw, Block(from, ImGui.GetIO().MousePos), _removeMode ? RemoveFill : AreaFill, _removeMode ? RemoveEdge : AreaEdge);

        draw.PopClipRect();
    }

    /// The grid's lines across the view: every 2048 m of x and of y the view reaches (lines of the projection, gently curved on the map).
    private void DrawGrid(ImDrawListPtr draw)
    {
        const int Steps = 12;
        var (x0, x1, y0, y1) = ViewBounds(_viewport.Min, _viewport.Max);
        var (i0, i1, j0, j1) = ((int)Math.Floor(x0 / Cells.Size), (int)Math.Ceiling(x1 / Cells.Size), (int)Math.Floor(y0 / Cells.Size), (int)Math.Ceiling(y1 / Cells.Size));
        if ((i1 - i0) + (j1 - j0) > 4000)
            return;
        var width = S(1f);

        // (Each line drawn a piece at a time, for the curve.)
        void Line(Func<double, (double X, double Y)> along)
        {
            var (lat, lon) = Cells.Inverse(along(0.0).X, along(0.0).Y);
            var last = ToScreen(lat, lon);
            for (var k = 1; k <= Steps; k++)
            {
                var (x, y) = along(k / (double)Steps);
                (lat, lon) = Cells.Inverse(x, y);
                var at = ToScreen(lat, lon);
                draw.AddLine(last, at, GridLine, width);
                last = at;
            }
        }

        for (var i = i0; i <= i1; i++)
            Line(t => (i * Cells.Size, (j0 + (j1 - j0) * t) * Cells.Size));
        for (var j = j0; j <= j1; j++)
            Line(t => ((i0 + (i1 - i0) * t) * Cells.Size, j * Cells.Size));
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
                var (x, y) = Cells.Forward(lat, lon);
                (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
            }
        }

        return (x0, x1, y0, y1);
    }

    /// The block of cells from the one under one point on screen to the one under another, whichever way round: the cells' columns and
    /// rows, first to last.
    private (int I0, int I1, int J0, int J1) Block(float2 a, float2 b)
    {
        var (latA, lonA) = FromScreen(a);
        var (latB, lonB) = FromScreen(b);
        var (from, to) = (Cells.At(latA, lonA), Cells.At(latB, lonB));
        return (Math.Min(from.I, to.I), Math.Max(from.I, to.I), Math.Min(from.J, to.J), Math.Max(from.J, to.J));
    }

    /// The outline round a block of cells, filled: its edges along the grid's lines (gently curved on the map, so drawn in pieces).
    private void DrawArea(ImDrawListPtr draw, (int I0, int I1, int J0, int J1) block, Rgba fill, Rgba edge)
    {
        const int Steps = 8;
        var (x0, x1, y0, y1) = (block.I0 * Cells.Size, (block.I1 + 1) * Cells.Size, block.J0 * Cells.Size, (block.J1 + 1) * Cells.Size);
        var outline = new List<float2>();
        void Edge(double xa, double ya, double xb, double yb)
        {
            for (var k = 0; k < Steps; k++)
            {
                var t = k / (double)Steps;
                var (lat, lon) = Cells.Inverse(xa + (xb - xa) * t, ya + (yb - ya) * t);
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

    private void DrawCell(ImDrawListPtr draw, Cell cell, Rgba fill, Rgba edge)
    {
        var c = Cells.CornersOf(cell);
        var (a, b, d, e) = (ToScreen(c[0].Lat, c[0].Lon), ToScreen(c[1].Lat, c[1].Lon), ToScreen(c[2].Lat, c[2].Lon), ToScreen(c[3].Lat, c[3].Lon));
        draw.AddQuadFilled(a, b, d, e, fill);
        draw.AddQuad(a, b, d, e, edge, S(1.5f));
    }

    private static bool Dragged(float2 from)
    {
        var d = ImGui.GetIO().MousePos - from;
        return d.X * d.X + d.Y * d.Y > ClickSlop * ClickSlop;
    }

    /// Clicks and drags, with the Cells tool open and the pointer over the viewport (once the grid's shown); Delete takes the marked cells
    /// out.
    private void CellInput(bool over)
    {
        var io = ImGui.GetIO();
        if (over && _showCells && CellPixels >= GridShownAt && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _dragFrom = io.MousePos;
        if (_dragFrom is { } from && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            Take(Dragged(from) ? Block(from, io.MousePos) : Block(io.MousePos, io.MousePos));
            _dragFrom = null;
        }

        if (_showCells && _removing.Count > 0 && ImGui.IsKeyPressed(ImGuiKey.Delete, false) && !io.WantTextInput)
        {
            _picked.ExceptWith(_removing);
            _removing.Clear();
        }
    }

    /// A block of cells selected, or (deselecting) the selected ones in it marked.
    private void Take((int I0, int I1, int J0, int J1) block)
    {
        var count = 0;
        for (var i = block.I0; i <= block.I1; i++)
            for (var j = block.J0; j <= block.J1; j++)
            {
                var cell = new Cell(i, j);
                if (!_removeMode)
                    _picked.Add(cell);
                else if (_picked.Contains(cell))
                    _removing.Add(cell);
                if (++count >= MostPerArea)
                    return;
            }
    }
}
