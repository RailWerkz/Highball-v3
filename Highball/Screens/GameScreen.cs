using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// Playing a route: the route as it was saved (RouteWorld, not editing: nothing worked out again, nothing written), drawn across the
/// whole window, flown round (FlyCamera) from over its middle tile. F4 shows how it's running (PerformanceOverlay); Escape goes back.
public sealed class GameScreen(string route) : Screen
{
    private RouteWorld? _world;
    private readonly Camera _camera = new() { Pitch = -0.45f };
    private FlyCamera? _fly;
    private int2 _size;
    private readonly PerformanceOverlay _overlay = new();

    /// How high over the ground the camera starts (metres).
    private const double StartHeight = 300.0;

    public override bool CapturesMouse => _fly?.Looking ?? false;

    public override void Enter()
    {
        TileFiles.Use(route);
        _world = new RouteWorld(TileFiles.RouteFolder, editing: false);
        _fly = new FlyCamera(_camera);
        _world.Open();
    }

    public override void Exit()
    {
        _world?.Dispose();
        _world = null;
    }

    public override void Update(float dt)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            Game.Instance.Pop();
        _overlay.Update();
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        var scale = ImGui.GetIO().DisplayFramebufferScale;
        _size = new int2((int)(size.X * scale.X), (int)(size.Y * scale.Y));
        if (_world is not { } world || _fly is not { } fly)
            return;
        if (world.TakeOpened() is { } opened)
        {
            // (Over the middle of the tile the ground's opened round.)
            (_camera.X, _camera.Z) = (Tiles.Size * 0.5, -Tiles.Size * 0.5);
            _camera.Y = opened.HeightAt(_camera.X, _camera.Z) + StartHeight;
        }

        if (world.Terrain is { } terrain)
        {
            fly.Update(!Keyboard.PointerBlocked, terrain.Source);
            world.Update(_camera);
            world.UpdateTerrain(_camera);
        }
        else
            draw.AddRectFilled(new float2(0f, 0f), size, Background);

        _overlay.Draw(draw, size);
    }

    public override void RenderWorld(CommandBuffer cmd)
    {
        if (_world is { Terrain: { } terrain, Renderer: { } renderer } && _size.X > 0 && _size.Y > 0)
            renderer.Render(cmd, _size, _camera, terrain, guides: false);
    }

    public override void CompositeWorld(CommandBuffer cmd)
    {
        if (_world is { Terrain: not null, Renderer: { } renderer } && _size.X > 0 && _size.Y > 0)
            renderer.Composite(cmd, new int2(0, 0), _size);
    }
}
