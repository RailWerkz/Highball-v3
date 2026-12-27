using System.Collections.Concurrent;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The map (its key, Map; in the editor, View > Map too): the route's track from above in a window, each subdivision its own colour, with
/// its controlled switches, signals and mileposts. Opened where the camera is; dragged to look round, the wheel zooms.
///
/// Only the tiles in view are kept up (TrackSketch, a tile's): read in by the world, from it, made again as they change; else from their
/// files, on a worker, nearest the middle of the view first. From far off only the main track, simplified, is drawn.
public sealed class RouteMap
{
    /// Metres a pixel (unscaled) is at most and at least, as it's opened, and past which things are left off: yards, sidings and curves'
    /// own points; mileposts; switches and signals; signals' numbers.
    private const double Furthest = 3000.0, Nearest = 0.2, Opened = 6.0, Coarse = 40.0, MilepostsTo = 40.0, SignalsTo = 10.0, NumbersTo = 4.0;

    /// How many tiles are read at a time, and how often those the world has read in are made again at most (seconds).
    private const int Batch = 16;
    private const double Again = 0.25;

    private static readonly Rgba Yard = Rgba.Hex(0x6f757e), Unnamed = Rgba.Hex(0xd9dde3), Controlled = Rgba.Hex(0xff9a3c),
        Automatic = Rgba.Hex(0x35c8d8), Milepost = Rgba.Hex(0xc79bff);

    /// The subdivisions' colours, each's by its name: the same every time.
    private static readonly Rgba[] Colours =
        [Rgba.Hex(0x4b9bff), Rgba.Hex(0xff5f57), Rgba.Hex(0x4fce5d), Rgba.Hex(0xf5d63d), Rgba.Hex(0xff7ad1), Rgba.Hex(0x9d8cff), Rgba.Hex(0x2fd6b5), Rgba.Hex(0xd99a5b)];

    private readonly Dictionary<Tile, TrackSketch> _tiles = [];
    private readonly HashSet<Tile> _asked = [], _stale = [];
    private readonly ConcurrentQueue<(Tile Tile, TrackSketch? Sketch)> _read = new();
    private Task? _reading;
    private TrackNetwork? _track;
    private HashSet<Tile> _changed = [];
    private (int, int) _version = (-1, -1);
    private double _madeAt = double.NegativeInfinity;

    private readonly MiddleWindow _window = new();
    private bool _shown, _centre;
    private double _x, _z, _metres = Opened;

    /// Shown or put away.
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            (_shown, _centre) = (value, value);
            Sfx.Toggle();
        }
    }

    public void Update()
    {
        if (Bindings.Pressed("Window.Map"))
            Shown = !Shown;
    }

    /// Drawn, the camera at a place (the route's metres), where that's known.
    public void Draw(float2 size, RouteWorld world, (double X, double Z)? camera)
    {
        if (!_shown)
            return;
        if (!ReferenceEquals(_track, world.Track))
        {
            (_track, _changed, _version) = (world.Track, world.Track.Changed.Listen(), (-1, -1));
            _tiles.Clear();
            _asked.Clear();
            _stale.Clear();
            _centre = true;
        }

        if (_centre && camera is { } at)
            (_x, _z, _centre) = (at.X, at.Z, false);
        var open = true;
        if (_window.Begin("Map###routemap", size, new float2(1530f, 880f), true, ref open, out var list, out var from, out var k, out var box))
        {
            MiddleWindow.Name(list, from, k, "Map");
            var (min, max) = (from + new float2(MiddleWindow.Margin, 47f) * k, from + box - new float2(MiddleWindow.Margin, MiddleWindow.Margin) * k);
            if (max.X > min.X + 2f && max.Y > min.Y + 2f)
            {
                Bevel(list, min, max, Well, true);
                ImGui.SetCursorScreenPos(min + new float2(k, k));
                Canvas(world, max - min - new float2(2f * k, 2f * k));
            }
        }

        _window.End();
        if (!open)
            Shown = false;
    }

    private void Canvas(RouteWorld world, float2 area)
    {
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##routemapcanvas", area, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle);
        if (ImGui.IsItemActivated())
            WidgetSounds.Silent();
        var io = ImGui.GetIO();
        var middle = origin + area * 0.5f;
        if (ImGui.IsItemHovered() && io.MouseWheel != 0f)
        {
            // (Round the pointer: what's under it stays there.)
            var was = _metres;
            _metres = Math.Clamp(_metres * Math.Pow(1.25, -io.MouseWheel), Nearest, Furthest);
            var off = io.MousePos - middle;
            _x += off.X / S(1f) * (was - _metres);
            _z += off.Y / S(1f) * (was - _metres);
        }

        if (ImGui.IsItemActive())
        {
            _x -= io.MouseDelta.X / S(1f) * _metres;
            _z -= io.MouseDelta.Y / S(1f) * _metres;
        }

        // (The tiles in view, and one round them: a segment's filed in one, and can run on into the next.)
        var scale = S(1f) / _metres;
        var (halfX, halfZ) = (area.X * 0.5 / scale, area.Y * 0.5 / scale);
        var (low, high) = (Tiles.Under(_x - halfX - Tiles.Size, _z + halfZ + Tiles.Size), Tiles.Under(_x + halfX + Tiles.Size, _z - halfZ - Tiles.Size));
        bool InView(Tile tile) => tile.I >= low.I && tile.I <= high.I && tile.J >= low.J && tile.J <= high.J;
        Keep(world, InView);

        float2 At((double X, double Z) p) => middle + new float2((float)((p.X - _x) * scale), (float)((p.Z - _z) * scale));
        bool On(float2 p) => p.X >= origin.X - S(100f) && p.Y >= origin.Y - S(40f) && p.X <= origin.X + area.X + S(40f) && p.Y <= origin.Y + area.Y + S(40f);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + area, true);
        var coarse = _metres > Coarse;
        var sketches = _tiles.Where(t => InView(t.Key)).OrderBy(t => t.Key.I).ThenBy(t => t.Key.J).Select(t => t.Value).ToList();

        // (The track; and for each subdivision where it comes nearest the middle of the view, for its name.)
        var names = new Dictionary<string, (float Far, float2 At)>();
        foreach (var sketch in sketches)
            foreach (var line in coarse ? sketch.Coarse : sketch.Lines)
            {
                var yard = line.Type is "Yard" or "Controlled Yard";
                var colour = yard ? Yard : ColourOf(line.Name);
                var thick = S(yard ? 1f : line.Type == "Main" ? 2.5f : line.Type == "Branch" ? 2f : 1.5f);
                var from = At(line.Points[0]);
                for (var k = 1; k < line.Points.Length; k++)
                {
                    var to = At(line.Points[k]);
                    if (Math.Max(from.X, to.X) >= origin.X && Math.Min(from.X, to.X) <= origin.X + area.X && Math.Max(from.Y, to.Y) >= origin.Y && Math.Min(from.Y, to.Y) <= origin.Y + area.Y)
                        draw.AddLine(from, to, colour, thick);
                    from = to;
                }

                if (yard || line.Name.Length == 0)
                    continue;
                var spot = At(line.Points[line.Points.Length / 2]);
                var d = spot - middle;
                var far = d.X * d.X + d.Y * d.Y;
                if (spot.X > origin.X && spot.X < origin.X + area.X * 0.85f && spot.Y > origin.Y + S(30f) && spot.Y < origin.Y + area.Y && (!names.TryGetValue(line.Name, out var known) || far < known.Far))
                    names[line.Name] = (far, spot);
            }

        // (A label by its spot, at the first place round it that's clear of those before it; none clear, left off till it's zoomed in on.)
        var taken = new List<(float2 Min, float2 Max)>();
        void Label(float2 spot, Rgba colour, string text, float height, float off, bool left)
        {
            ImGui.PushFont(Mono, S(height));
            var wide = ImGui.CalcTextSize(text);
            ImGui.PopFont();
            foreach (var (side, row) in (ReadOnlySpan<(bool, float)>)[(left, 0f), (!left, 0f), (left, -1f), (left, 1f), (!left, -1f), (!left, 1f), (left, -2f), (left, 2f), (!left, -2f), (!left, 2f)])
            {
                var min = spot + new float2(side ? -S(off) - wide.X : S(off), wide.Y * (row - 0.5f));
                var max = min + wide;
                if (taken.Exists(t => min.X < t.Max.X && max.X > t.Min.X && min.Y < t.Max.Y && max.Y > t.Min.Y))
                    continue;
                taken.Add((min, max));
                // (Edged in the ground's colour, to be read over track.)
                foreach (var (x, y) in (ReadOnlySpan<(float, float)>)[(-1.5f, 0f), (1.5f, 0f), (0f, -1.5f), (0f, 1.5f)])
                    draw.AddText(Mono, S(height), min + new float2(S(x), S(y)), Well, text);
                draw.AddText(Mono, S(height), min, colour, text);
                return;
            }
        }

        foreach (var (name, (_, spot)) in names)
            Label(spot - new float2(0f, S(28f)), ColourOf(name), name, 15f, 16f, false);

        void Mark((double X, double Z) p, Rgba colour, string text, bool left)
        {
            var spot = At(p);
            if (!On(spot))
                return;
            draw.AddCircleFilled(spot, S(3.5f), colour);
            if (text.Length > 0)
                Label(spot, colour, text, 13f, 7f, left);
        }

        foreach (var sketch in sketches)
        {
            if (_metres < SignalsTo)
            {
                foreach (var signal in sketch.Signals)
                    Mark((signal.X, signal.Z), signal.Controlled ? Controlled : Automatic, _metres < NumbersTo ? $"S{signal.Id}" : "", false);
                foreach (var points in sketch.Switches)
                    Mark((points.X, points.Z), Text, points.Text, true);
            }

            if (_metres < MilepostsTo)
                foreach (var sign in sketch.Mileposts)
                    Mark((sign.X, sign.Z), Milepost, sign.Text, true);
        }

        draw.PopClipRect();
    }

    private Rgba ColourOf(string name)
    {
        if (name.Length == 0)
            return Unnamed;
        var hash = 377u;
        foreach (var letter in name)
            hash = unchecked((hash ^ letter) * 16777619u);
        return Colours[(hash >> 8) % (uint)Colours.Length];
    }

    /// The tiles in view kept up: those read taken in; those the world's read in made again where its track's changed; those that
    /// aren't here yet read.
    private void Keep(RouteWorld world, Func<Tile, bool> inView)
    {
        var track = world.Track;
        while (_read.TryDequeue(out var read))
        {
            _asked.Remove(read.Tile);
            if (read.Sketch is { } sketch)
                _tiles[read.Tile] = sketch;
            else
                _tiles.TryAdd(read.Tile, new TrackSketch([], [], [], [], []));
        }

        var now = ImGui.GetTime();
        if ((track.Version, track.NameVersion) is var version && version != _version && now - _madeAt > Again)
        {
            (_version, _madeAt) = (version, now);
            // (Changed, and out of view or let go since: read again when it's next in view.)
            _stale.UnionWith(_changed);
            _changed.Clear();
            foreach (var tile in track.TileSegments.Keys)
                if (inView(tile))
                {
                    _tiles[tile] = track.SketchOf(tile);
                    _stale.Remove(tile);
                }
        }

        if (_reading is { IsCompleted: false })
            return;
        var wanted = track.TrackTiles.Where(t => inView(t) && (!_tiles.ContainsKey(t) || _stale.Contains(t)) && !_asked.Contains(t))
            .OrderBy(t => Math.Abs((t.I + 0.5) * Tiles.Size - _x) + Math.Abs((t.J + 0.5) * Tiles.Size + _z)).Take(Batch).ToList();
        if (wanted.Count == 0)
            return;
        _asked.UnionWith(wanted);
        _stale.ExceptWith(wanted);
        var (folder, regions) = (track.RouteFolder, world.Regions);
        _reading = Task.Run(() =>
        {
            TrackNetwork? copy = null;
            foreach (var tile in wanted)
                try
                {
                    if (copy is null)
                    {
                        copy = new TrackNetwork(folder, regions);
                        copy.Open();
                    }

                    _read.Enqueue((tile, copy.ReadSketch(tile)));
                }
                catch (Exception)
                {
                    _read.Enqueue((tile, null));
                }
        });
    }
}
