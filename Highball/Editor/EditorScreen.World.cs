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
    private WorldRenderer? _renderer;
    private Lighting? _lighting;
    private Terrain? _terrain;
    private Task<TerrainSource>? _opening;
    private readonly Camera _camera = new() { Pitch = -0.45f };
    private bool _looking;
    private float _flySpeed = 60f;

    /// Where looking's headed (the mouse moves these; the view eases after them) and how fast the camera's moving
    /// (it eases towards what the keys ask, so it gathers speed and glides to a stop).
    private float _yawTarget, _pitchTarget = -0.45f;
    private double3 _velocity;

    /// How far the lens is zoomed in, where Alt and the wheel have sent it (the lens eases after it, in steps that feel the same at
    /// any zoom), 1 to MaxLensZoom.
    private float _zoomTarget = 1f;
    private const float MaxLensZoom = 10f, ZoomSharpness = 14f;

    /// How quickly the view catches up with looking, and the camera's speed with the keys, per second (exponential, frame-rate
    /// independent: the share of the gap left after dt is exp(-sharpness * dt)). Looking at 30 closes 63% of the gap in 33 ms;
    /// moving at 8 takes about a third of a second to get going; with the keys let go, 25 stops it in about a tenth.
    private const float LookSharpness = 30f, MoveSharpness = 8f, StopSharpness = 25f;

    /// Whether the camera's kept above the ground as it flies, and how far above (a foot).
    private bool _keepAboveGround = true;
    private const double GroundClearance = RailWerkz.Core.Settings.Units.MetresPerFoot;
    private (int2 At, int2 Size) _worldRect;

    private const float MinFlySpeed = 2f, MaxFlySpeed = 2000f, WheelStep = 1.25f;
    private const double StartHeight = 300.0;

    public override bool CapturesMouse => _world3D && _looking;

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
        _looking = false;
        if (!on)
        {
            // The map's middle under the camera; how high over the ground it was kept for coming back.
            if (_terrain is { } t)
            {
                var (lat, lon) = ToLatLon(t.Source, _camera.X, _camera.Z);
                (_x, _y) = (MapX(lon), MapY(lat));
                if (t.Source.TryHeightAt(_camera.X, _camera.Z, out var ground))
                    _heightAbove = Math.Max(_camera.Y - ground, GroundClearance);
            }

            return;
        }

        _renderer ??= new WorldRenderer();
        // (The tiles known from the index; nothing's read until the camera's near it.)
        if (_terrain is null)
            _opening ??= TerrainSource.Open(TileFiles.Known());
        else
        {
            _terrain.Source.Know(TileFiles.Known());
            PlaceCamera(_terrain.Source);
        }
    }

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
        _velocity = default;
    }

    /// Once a frame in 3D, from Draw: the ground opened once it's read, the camera flown, the sky brought up to date and the patches
    /// chosen; the world itself is recorded after the interface (RenderWorld).
    private void UpdateWorld(float2 origin, float2 size)
    {
        if (_terrain is null && _opening is { IsCompleted: true } opening)
        {
            _opening = null;
            if (opening.IsCompletedSuccessfully)
            {
                var source = opening.Result;
                _terrain = new Terrain(source);
                _network.UseStreamer(source.Streamer);
                _roadNetwork.UseStreamer(source.Streamer);
                var (lat, lon) = Tiles.Inverse((source.Origin.I + 0.5) * Tiles.Size, (source.Origin.J + 0.5) * Tiles.Size);
                _lighting = new Lighting(_renderer!, lat, lon, Tiles.Convergence(lon));
                PlaceCamera(source);
            }
            else
                RailWerkz.Core.Logging.Log.Warn($"Terrain: {opening.Exception?.GetBaseException().Message}");
        }

        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _worldRect = (new int2((int)(origin.X * scale.X), (int)(origin.Y * scale.Y)), new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y)));
        if (_terrain is not { } terrain)
        {
            (_metresPerPixel, _snapAt) = (null, null);
            return;
        }

        Fly(origin, size, terrain.Source);
        // (How far the world reaches, past however high the camera is: wholly faded into the haze there, and nothing drawn past it.)
        var above = Math.Max(0.0, _camera.Y - terrain.Source.HeightAt(_camera.X, _camera.Z));
        _viewLimit = RailWerkz.Core.Settings.Settings.Current.ViewDistance + above;
        _renderer!.Sky.SetViewLimit((float)_viewLimit);
        terrain.ViewLimit = _viewLimit;

        // (The track near the camera read in, and what's on screen of it found, before it's drawn or picked.)
        var mouse = ImGui.GetIO().MousePos;
        StreamTrack(terrain.Source);
        UpdateGrading(terrain.Source);
        UpdateTrackbed(terrain.Source);
        UpdateTrackMeshes();
        UpdateCrossings(terrain.Source);
        UpdateRoads(terrain.Source);
        CollectVisible(terrain.Source, origin, size);
        var over = !Keyboard.PointerBlocked && mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
        TrackInput(over);
        SignallingInput(over);
        ObjectsInput(over);
        RoadsInput(over);
        BrushInput(over);
        _lighting!.Apply();
        terrain.DetailFactor = Quality.TerrainDetail;
        var forward = _camera.Forward;
        terrain.Facing = (forward.X, forward.Z);
        terrain.Update(_camera.X, _camera.Y, _camera.Z);
    }

    /// Flying: the right button held (started over the viewport) looks round, the view easing after the mouse; the
    /// keys move, the camera gathering speed and gliding to a stop; the wheel (over the viewport) sets the speed, and with Alt held
    /// zooms the lens, 1 to 10 times, easing after it. It's kept a foot above the ground (_keepAboveGround); the ground under the pointer
    /// is found for the status bar.
    private void Fly(float2 origin, float2 size, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var dt = io.DeltaTime;
        var mouse = io.MousePos;
        var over = !Keyboard.PointerBlocked && mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;

        _looking = ImGui.IsMouseDown(ImGuiMouseButton.Right) && (_looking || (over && ImGui.IsMouseClicked(ImGuiMouseButton.Right)));
        if (_looking)
        {
            var delta = Highball.App.MouseInput.Delta;
            // (Slower zoomed in, so things move across the screen at the same rate.)
            var sensitivity = 0.0025f / _zoomTarget;
            _yawTarget += delta.X * sensitivity;
            _pitchTarget = Math.Clamp(_pitchTarget - delta.Y * sensitivity, -1.55f, 1.55f);
        }

        var lookLeft = MathF.Exp(-LookSharpness * dt);
        _camera.Yaw = Settle(_yawTarget + (_camera.Yaw - _yawTarget) * lookLeft, _yawTarget, 1e-5f);
        _camera.Pitch = Settle(_pitchTarget + (_camera.Pitch - _pitchTarget) * lookLeft, _pitchTarget, 1e-5f);

        if (over && io.MouseWheel != 0f)
        {
            if (ImGui.IsKeyDown(ImGuiKey.LeftAlt) || ImGui.IsKeyDown(ImGuiKey.RightAlt))
                _zoomTarget = Math.Clamp(_zoomTarget * MathF.Pow(WheelStep, io.MouseWheel), 1f, MaxLensZoom);
            else
                _flySpeed = Math.Clamp(_flySpeed * MathF.Pow(WheelStep, io.MouseWheel), MinFlySpeed, MaxFlySpeed);
        }

        _camera.Zoom = Settle(_zoomTarget * MathF.Pow(_camera.Zoom / _zoomTarget, MathF.Exp(-ZoomSharpness * dt)), _zoomTarget, 1e-4f);

        // What the keys ask for: a direction at the speed, or (none held) standing still.
        var wanted = default(double3);
        if (!io.WantTextInput)
        {
            var (forward, right) = (_camera.Forward, _camera.Right);
            var move = default(float3);
            if (ImGui.IsKeyDown(ImGuiKey.W)) move += forward;
            if (ImGui.IsKeyDown(ImGuiKey.S)) move -= forward;
            if (ImGui.IsKeyDown(ImGuiKey.D)) move += right;
            if (ImGui.IsKeyDown(ImGuiKey.A)) move -= right;
            if (ImGui.IsKeyDown(ImGuiKey.E)) move.Y += 1f;
            if (ImGui.IsKeyDown(ImGuiKey.Q)) move.Y -= 1f;
            var length = MathF.Sqrt(move.X * move.X + move.Y * move.Y + move.Z * move.Z);
            if (length > 0f)
            {
                var speed = _flySpeed * (ImGui.IsKeyDown(ImGuiKey.LeftShift) ? 4.0 : 1.0) / length;
                wanted = new double3(move.X * speed, move.Y * speed, move.Z * speed);
            }
        }

        var moveLeft = Math.Exp(-(wanted == default ? StopSharpness : MoveSharpness) * dt);
        _velocity = wanted + (_velocity - wanted) * moveLeft;
        if (wanted == default && _velocity.X * _velocity.X + _velocity.Y * _velocity.Y + _velocity.Z * _velocity.Z < 1e-4)
            _velocity = default;
        _camera.X += _velocity.X * dt;
        _camera.Y += _velocity.Y * dt;
        _camera.Z += _velocity.Z * dt;

        if (_keepAboveGround && source.TryHeightAt(_camera.X, _camera.Z, out var under))
            _camera.Y = Math.Max(_camera.Y, under + GroundClearance);

        // (The scale at the ground under the middle of the view, and which way it faces from true north.)
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        _metresPerPixel = Pick(origin + size * 0.5f, origin, size, source) is { } middle
            ? Along(middle) * 2.0 * tanY / size.Y
            : null;
        var (_, cameraLon) = ToLatLon(source, _camera.X, _camera.Z);
        _heading = _camera.Yaw * 180.0 / Math.PI - Tiles.Convergence(cameraLon);

        (_snapAt, _pointerGround, _snapIsEnd) = (null, null, false);
        if (over && Pick(mouse, origin, size, source) is { } ground)
        {
            // (Close enough to a guide, on screen, and it's on the guide.)
            if (_tool == Tool.Track && _trackPage == TrackPage.Lay && _trackMode is TrackMode.Straight or TrackMode.Curve && !StraightLocked && _trackGuides && _renderer is { } renderer &&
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

    /// How far the world reaches from the camera this frame (the View distance setting, past its height above the ground).
    private double _viewLimit = double.MaxValue;

    /// Where a place in the world is on screen, in the viewport given, or null if it's behind the camera or past the view limit (in
    /// the haze, where nothing's drawn).
    private float2? Project((double X, double Y, double Z) p, float2 origin, float2 size)
    {
        var (rx, ry, rz) = ((float)(p.X - _camera.X), (float)(p.Y - _camera.Y), (float)(p.Z - _camera.Z));
        if ((double)rx * rx + (double)ry * ry + (double)rz * rz > _viewLimit * _viewLimit)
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

    private static float Settle(float value, float target, float epsilon) => MathF.Abs(value - target) < epsilon ? target : value;

    /// Where the ray from the camera through a point of the viewport first meets the ground (world metres), if it does within
    /// PickReach: marched out in steps growing with the distance, then narrowed down between the last step above and the first below.
    private (double X, double Y, double Z)? Pick(float2 at, float2 origin, float2 size, TerrainSource source)
    {
        const double PickReach = 40000.0;
        var tanY = MathF.Tan(_camera.FieldOfView * 0.5f);
        var (u, v) = ((at.X - origin.X) / size.X * 2f - 1f, 1f - (at.Y - origin.Y) / size.Y * 2f);
        var d = _camera.Forward + _camera.Right * (u * tanY * size.X / size.Y) + _camera.Up * (v * tanY);
        var length = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        var (dx, dy, dz) = (d.X / (double)length, d.Y / (double)length, d.Z / (double)length);

        bool Below(double t, out float ground)
        {
            var (x, z) = (_camera.X + dx * t, _camera.Z + dz * t);
            return source.TryHeightAt(x, z, out ground) && _camera.Y + dy * t <= ground;
        }

        var (near, t) = (0.0, 0.5);
        while (t < PickReach)
        {
            if (Below(t, out _))
            {
                for (var k = 0; k < 24; k++)
                {
                    var mid = (near + t) * 0.5;
                    if (Below(mid, out _))
                        t = mid;
                    else
                        near = mid;
                }

                var (x, z) = (_camera.X + dx * t, _camera.Z + dz * t);
                return (x, source.HeightAt(x, z), z);
            }

            near = t;
            t += Math.Max(0.5, t * 0.01);
        }

        return null;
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
        if (_world3D && _terrain is { } terrain && _renderer is { } renderer && _worldRect.Size.X > 0 && _worldRect.Size.Y > 0)
            renderer.Render(cmd, _worldRect.Size, _camera, terrain, _trackGuides, _roadGuides);
    }

    public override void CompositeWorld(CommandBuffer cmd)
    {
        if (_world3D && _terrain is not null && _renderer is { } renderer && _worldRect.Size.X > 0 && _worldRect.Size.Y > 0)
            renderer.Composite(cmd, _worldRect.At, _worldRect.Size);
    }

    /// The editor's background, round the viewport in 3D (where the world's drawn under the interface), or everywhere in 2D.
    private void DrawBackground(ImDrawListPtr draw, float2 size)
    {
        if (!_world3D || _terrain is null)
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

    /// The world let go: waited on until the GPU's done with it.
    private void DisposeWorld()
    {
        if (_renderer is null && _terrain is null)
            return;
        RailWerkz.Vulkan.Gpu.WaitIdle();
        _network.UseStreamer(null);
        _roadNetwork.UseStreamer(null);
        _terrain?.Dispose();
        _terrain?.Source.Dispose();
        _renderer?.Dispose();
        (_terrain, _renderer, _lighting) = (null, null, null);
        Sky.Shutdown();
        SunShadows.Shutdown();
        TerrainCover.Shutdown();
        LocalLights.Shutdown();
    }
}
