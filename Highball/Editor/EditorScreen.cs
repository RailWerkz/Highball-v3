using Brutal.ImGuiApi;
using Highball.App;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The route editor: for now, OpenStreetMap's map of the route (NorthAmerica), opening on the middle of the contiguous United States
/// with all of it in view. Dragging pans it, the wheel zooms it about the pointer, Escape goes back to the main menu.
public sealed class EditorScreen : Screen
{
    /// The geographic centre of the contiguous United States (near Lebanon, Kansas), and how far it reaches either way.
    private const double CentreLat = 39.8283, CentreLon = -98.5795;
    private const double WestLon = -125.0, EastLon = -66.9, SouthLat = 24.4, NorthLat = 49.4;

    private const double MinZoom = 2.0;

    private readonly MapTiles _tiles = new();

    /// Where the view's middle is, in the map's own units at zoom 0 (the whole world 256 across, Web Mercator), and how far it's
    /// zoomed in (a fraction between OpenStreetMap's whole-number zooms).
    private double _x, _y, _zoom;
    private bool _fitted;

    public override void Enter() => (_x, _y) = (MapX(CentreLon), MapY(CentreLat));

    public override void Exit() => _tiles.Dispose();

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            Game.Instance.Pop();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        if (!_fitted)
        {
            // (All of the contiguous states in view, with a little room round them.)
            var across = Math.Log2(size.X * 0.9 / (MapX(EastLon) - MapX(WestLon)));
            var down = Math.Log2(size.Y * 0.9 / (MapY(SouthLat) - MapY(NorthLat)));
            _zoom = Math.Clamp(Math.Min(across, down), MinZoom, MapTiles.MaxZoom);
            _fitted = true;
        }

        Input(size);
        _tiles.BeginFrame();
        draw.AddRectFilled(new float2(0f, 0f), size, Background);

        // The tiles of the whole-number zoom just under the view's, drawn as big as the fraction over it makes them.
        var z = Math.Clamp((int)Math.Floor(_zoom), 0, MapTiles.MaxZoom);
        var scale = Math.Pow(2.0, _zoom);
        var count = 1 << z;
        var tile = MapTiles.TileSize / (double)count;
        double ScreenX(double x) => size.X * 0.5 + (x - _x) * scale;
        double ScreenY(double y) => size.Y * 0.5 + (y - _y) * scale;
        var (x0, x1) = ((int)Math.Floor((_x - size.X * 0.5 / scale) / tile), (int)Math.Floor((_x + size.X * 0.5 / scale) / tile));
        var (y0, y1) = (Math.Max(0, (int)Math.Floor((_y - size.Y * 0.5 / scale) / tile)), Math.Min(count - 1, (int)Math.Floor((_y + size.Y * 0.5 / scale) / tile)));
        var (middleX, middleY) = (_x / tile, _y / tile);
        for (var ty = y0; ty <= y1; ty++)
            for (var tx = x0; tx <= x1; tx++)
            {
                // (East and west wrap round the world.)
                var wrapped = ((tx % count) + count) % count;
                var min = new float2((float)Math.Floor(ScreenX(tx * tile)), (float)Math.Floor(ScreenY(ty * tile)));
                var max = new float2((float)Math.Floor(ScreenX((tx + 1) * tile)), (float)Math.Floor(ScreenY((ty + 1) * tile)));
                // (Asked for nearest the middle of the view first.)
                var priority = (tx + 0.5 - middleX) * (tx + 0.5 - middleX) + (ty + 0.5 - middleY) * (ty + 0.5 - middleY);
                if (_tiles.Get(z, wrapped, ty, priority) is { } texture)
                {
                    draw.AddImage(texture, min, max);
                    continue;
                }

                // Until it's in, the part of the closest bigger tile that's in that covers it, stretched.
                for (var up = 1; up <= z; up++)
                {
                    if (_tiles.Peek(z - up, wrapped >> up, ty >> up) is not { } parent)
                        continue;
                    var part = 1.0 / (1 << up);
                    var uv = new float2((float)((wrapped - ((wrapped >> up) << up)) * part), (float)((ty - ((ty >> up) << up)) * part));
                    draw.AddImage(parent, min, max, uv, uv + new float2((float)part, (float)part));
                    break;
                }
            }

        _tiles.EndFrame();
        Canvas.Text(draw, Mono, S(12f), new float2(size.X - S(12f), size.Y - S(22f)), TextFaint, MapTiles.Attribution, Align.Right);
    }

    /// Dragging with either button pans; the wheel zooms about the pointer, keeping the place under it where it is.
    private void Input(float2 size)
    {
        var io = ImGui.GetIO();
        var scale = Math.Pow(2.0, _zoom);
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            _x -= io.MouseDelta.X / scale;
            _y -= io.MouseDelta.Y / scale;
        }

        if (io.MouseWheel != 0f)
        {
            var (px, py) = (io.MousePos.X - size.X * 0.5, io.MousePos.Y - size.Y * 0.5);
            var (ux, uy) = (_x + px / scale, _y + py / scale);
            _zoom = Math.Clamp(_zoom + io.MouseWheel * 0.25, MinZoom, MapTiles.MaxZoom);
            var after = Math.Pow(2.0, _zoom);
            (_x, _y) = (ux - px / after, uy - py / after);
        }

        _y = Math.Clamp(_y, 0.0, MapTiles.TileSize);
    }

    /// A longitude's and a latitude's place on the map at zoom 0 (Web Mercator, as OpenStreetMap's tiles are).
    private static double MapX(double lon) => (lon + 180.0) / 360.0 * MapTiles.TileSize;

    private static double MapY(double lat)
    {
        var phi = lat * Math.PI / 180.0;
        return (1.0 - Math.Log(Math.Tan(phi) + 1.0 / Math.Cos(phi)) / Math.PI) / 2.0 * MapTiles.TileSize;
    }
}
