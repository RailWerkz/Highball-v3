using Highball.App;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The viewport in 3D: the downloaded tiles' ground as the game draws it (World.Terrain under World.WorldRenderer's sky, sun,
/// shadows and post): hold the right button over the viewport to look round, W, A, S and D to move, Q and E to sink and climb, Shift to
/// go four times as fast, and the wheel sets the speed. Switching to 3D puts the camera where it was left (EditorScreen.View), or over
/// the middle of the map; switching back puts the map's middle under the camera. The switch is over the viewport's top-left corner.
public sealed partial class EditorScreen
{
    private bool _world3D;

    /// The route as it's drawn (opened with the editor; its ground once 3D's first shown).
    private RouteWorld _world = null!;

    private readonly Camera _camera = new() { Pitch = -0.45f };
    private FlyCamera _fly = null!;
    private (int2 At, int2 Size) _worldRect;

    private const double StartHeight = 300.0;

    public override bool CapturesMouse => _world3D && _fly.Looking;

    /// The 2D | 3D switch, over the viewport's top-left corner: the two halves on a small panel of their own.
    private void DrawViewSwitch()
    {
        KeepView();
        var (button, gap, pad) = (new float2(S(52f), S(24f)), S(4f), S(4f));
        ImGui.SetNextWindowPos(_viewport.Min + new float2(S(12f), S(12f)), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(pad, pad));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), 0f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Panel.Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Edge.Float4);
        ImGui.Begin("##viewswitch", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
                                    ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav);
        if (Segment("2D", !_world3D, button, Accent) && _world3D)
            SetWorld3D(false);
        ImGui.SameLine();
        if (Segment("3D", _world3D, button, Accent) && !_world3D)
            SetWorld3D(true);
        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(5);
    }

    private void SetWorld3D(bool on)
    {
        _world3D = on;
        _fly.LetGo();
        if (!on)
        {
            // The map's middle under the camera; how high over the ground it was kept for coming back.
            if (_world.Terrain is { } t)
            {
                var (lat, lon) = ToLatLon(t.Source, _camera.X, _camera.Z);
                (_x, _y) = (MapX(lon), MapY(lat));
                if (t.Source.TryHeightAt(_camera.X, _camera.Z, out var ground))
                    _heightAbove = Math.Max(_camera.Y - ground, FlyCamera.GroundClearance);
            }

            return;
        }

        _world.Open();
        if (_world.Terrain is { } open)
            PlaceCamera(open.Source);
    }

    /// The camera coming in once the editor's loaded into 3D, and whether it has.
    private ArrivalCamera? _arrivalCamera;
    private ArrivalCamera _arrival => _arrivalCamera ??= new ArrivalCamera(_camera);
    private bool _arrived;

    /// How high over the ground the camera was when 3D was left, to come back at.
    private double? _heightAbove;

    /// The camera over the map's middle, as high over the ground there as it was when 3D was left (StartHeight the first time),
    /// looking the way it was: only where it is follows the map.
    private void PlaceCamera(TerrainSource source)
    {
        if (RestoreCamera(source))
            return;
        (_camera.X, _camera.Z) = ToWorld(source, Lat(_y), Lon(_x));
        _camera.Y = source.HeightAt(_camera.X, _camera.Z) + (_heightAbove ?? StartHeight);
        _fly.Stop();
    }

    /// Once a frame in 3D, from Draw: the camera put over the ground once it's open, flown, and what's under the pointer found; the world
    /// brought up to date round it, what's on screen of the track found, the tools' input taken, and the ground's patches chosen; the
    /// world itself is recorded after the interface (RenderWorld).
    private void UpdateWorld(float2 origin, float2 size)
    {
        if (_world.TakeOpened() is { } opened)
            PlaceCamera(opened);

        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _worldRect = (new int2((int)(origin.X * scale.X), (int)(origin.Y * scale.Y)), new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y)));
        if (_world.Terrain is not { } terrain)
        {
            (_metresPerPixel, _snapAt) = (null, null);
            return;
        }

        var mouse = ImGui.GetIO().MousePos;
        var over = !Keyboard.PointerBlocked && mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
        // (Once it's loaded into 3D, the camera comes in from high over where it starts (not with reduced motion), then it's flown.)
        if (!_arrived && !_loading.Holding)
        {
            _arrived = true;
            if (_loading.KeepMusic && !RailWerkz.UI.Anim.Tween.ReduceMotion)
                _arrival.Start();
            else if (_loading.KeepMusic)
                RailWerkz.Core.Audio.AudioEngine.PlayMusic(RailWerkz.Core.Audio.MusicTrack.None);
        }

        if (_arrival.Arriving)
        {
            if (_arrival.Update(ImGui.GetIO().DeltaTime, terrain.Source))
                _fly.Look(_camera.Yaw, _camera.Pitch, _camera.Zoom, _fly.Speed);
        }
        else
            _fly.Update(over, terrain.Source);
        Point(origin, size, over, terrain.Source);

        // (The track near the camera read in, and what's on screen of it found, before it's drawn or picked.)
        (_world.Renderer!.WireTerrain, _world.Renderer.WireTrack) = (_wireTerrain, _wireTrack);
        _world.Update(_camera, ImGui.GetIO().DeltaTime, HeldTiles, HeldRoadTiles);
        PruneRoadCaches(terrain.Source);
        CollectVisible(terrain.Source, origin, size);
        using (MainSteps.Editing.Begin())
        {
            TrackInput(over);
            SignallingInput(over);
            ObjectsInput(over);
            RoadsInput(over);
            BrushInput(over);
        }

        _world.UpdateTerrain(_camera);
    }

    /// The scale at the ground under the middle of the view, which way it faces, and the ground under the pointer (snapped to a guide
    /// laying track), for the status bar and the tools.
    private void Point(float2 origin, float2 size, bool over, TerrainSource source)
    {
        var mouse = ImGui.GetIO().MousePos;
        // (The scale at the ground under the middle of the view, and which way it faces from true north.)
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        _metresPerPixel = Pick(origin + size * 0.5f, origin, size, source) is { } middle
            ? Along(middle) * 2.0 * tanY / size.Y
            : null;
        _heading = Screens.Compass.Heading(_camera, source);

        (_snapAt, _pointerGround, _snapIsEnd) = (null, null, false);
        if (over && Pick(mouse, origin, size, source) is { } ground)
        {
            // (Close enough to a guide, on screen, and it's on the guide.)
            if (_tool == Tool.Track && _trackPage == TrackPage.Lay && _trackMode is TrackMode.Straight or TrackMode.Curve && !StraightLocked && _trackGuides && _world.Renderer is { } renderer &&
                renderer.Guides.Nearest(ground.X, ground.Z, SnapPixels * Along(ground) * 2.0 * tanY / size.Y) is { } snapped &&
                Project(snapped, origin, size) is { } at)
            {
                ground = snapped;
                _snapAt = at;
            }

            var (lat, lon) = ToLatLon(source, ground.X, ground.Z);
            _lastPointer = (lat, lon, (float)ground.Y);
            _pointerGround = ground;
        }
    }

    /// How near the pointer has to be to a track guide on screen to snap to it, pixels.
    private const double SnapPixels = 14.0;

    /// How far a place is in front of the camera, along the way it faces.
    private double Along((double X, double Y, double Z) p)
    {
        var f = _camera.Forward;
        return Math.Max((p.X - _camera.X) * f.X + (p.Y - _camera.Y) * f.Y + (p.Z - _camera.Z) * f.Z, 0.01);
    }

    /// Where a place in the world is on screen, in the viewport given, or null if it's behind the camera or past the view limit (in
    /// the haze, where nothing's drawn).
    private float2? Project((double X, double Y, double Z) p, float2 origin, float2 size)
    {
        var (rx, ry, rz) = ((float)(p.X - _camera.X), (float)(p.Y - _camera.Y), (float)(p.Z - _camera.Z));
        if ((double)rx * rx + (double)ry * ry + (double)rz * rz > _world.ViewLimit * _world.ViewLimit)
            return null;
        var (f, r, u) = (_camera.Forward, _camera.Right, _camera.Up);
        var along = rx * f.X + ry * f.Y + rz * f.Z;
        if (along <= 0.01f)
            return null;
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var x = (rx * r.X + ry * r.Y + rz * r.Z) / (along * tanY * size.X / size.Y);
        var y = (rx * u.X + ry * u.Y + rz * u.Z) / (along * tanY);
        return origin + size * 0.5f + new float2(x * size.X * 0.5f, -y * size.Y * 0.5f);
    }

    /// Where the ray from the camera through a point of the viewport first meets the ground (world metres), if it does within
    /// PickReach (TerrainSource.RayToGround).
    private (double X, double Y, double Z)? Pick(float2 at, float2 origin, float2 size, TerrainSource source)
    {
        const double PickReach = 40000.0;
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var (u, v) = ((at.X - origin.X) / size.X * 2f - 1f, 1f - (at.Y - origin.Y) / size.Y * 2f);
        var d = _camera.Forward + _camera.Right * (u * tanY * size.X / size.Y) + _camera.Up * (v * tanY);
        return source.RayToGround((_camera.X, _camera.Y, _camera.Z), (d.X, d.Y, d.Z), PickReach);
    }

    /// A place in the world (metres from the source's origin, x east, z south) as latitude and longitude, and back.
    private static (double Lat, double Lon) ToLatLon(TerrainSource source, double x, double z) =>
        Tiles.Inverse(source.Origin.I * Tiles.Size + x, source.Origin.J * Tiles.Size - z);

    private static (double X, double Z) ToWorld(TerrainSource source, double lat, double lon)
    {
        var (x, y) = Tiles.Forward(lat, lon);
        return (x - source.Origin.I * Tiles.Size, -(y - source.Origin.J * Tiles.Size));
    }

    public override void RenderWorld(CommandBuffer cmd)
    {
        if (_world3D && _world.Terrain is { } terrain && _world.Renderer is { } renderer && _worldRect.Size.X > 0 && _worldRect.Size.Y > 0)
            using (MainSteps.Drawing.Begin())
                renderer.Render(cmd, _worldRect.Size, _camera, terrain, _trackGuides, _roadGuides);
    }

    public override void CompositeWorld(CommandBuffer cmd)
    {
        if (_world3D && _world.Terrain is not null && _world.Renderer is { } renderer && _worldRect.Size.X > 0 && _worldRect.Size.Y > 0)
            renderer.Composite(cmd, _worldRect.At, _worldRect.Size);
    }

    /// The editor's background, round the viewport in 3D (where the world's drawn under the interface), or everywhere in 2D.
    private void DrawBackground(ImDrawListPtr draw, float2 size)
    {
        if (!_world3D || _world.Terrain is null)
        {
            draw.AddRectFilled(new float2(0f, 0f), size, Background);
            return;
        }

        var (min, max) = _viewport;
        draw.AddRectFilled(new float2(0f, 0f), new float2(size.X, min.Y), Background);
        draw.AddRectFilled(new float2(0f, max.Y), size, Background);
        draw.AddRectFilled(new float2(0f, min.Y), new float2(min.X, max.Y), Background);
        draw.AddRectFilled(new float2(max.X, min.Y), new float2(size.X, max.Y), Background);
    }


}
