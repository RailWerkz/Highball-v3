using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// Draws the editor's world (terrain, then the route's lines) offscreen, and hands it to ImGui to put at the back of the
/// screen. Everything is drawn relative to the camera, each piece with its own origin, so precision never runs out.
public sealed unsafe class RouteView : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        public float4 Sun;
        public float4 Haze;
    }

    private static readonly float4 Sky = new(0.55f, 0.66f, 0.78f, 1f);

    private readonly RenderTarget _target = new();
    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _solid;
    private ImTextureRef _image;
    private int _imageVersion = -1;

    public RouteView()
    {
        _layout = Pipelines.Layout(sizeof(Push));
        using var vertex = Shader.Load("editor.vert");
        using var fragment = Shader.Load("editor.frag");
        _solid = Pipelines.Create(new PipelineDesc
        {
            Vertex = vertex,
            Fragment = fragment,
            Layout = _layout,
            Attributes = EditorVertex.Layout,
            Stride = EditorVertex.Stride,
            Cull = VkCullModeFlags.None,
        });
    }

    public int Width => _target.Size.X;
    public int Height => _target.Size.Y;

    public void Render(CommandBuffer cmd, int2 size, EditorCamera camera, TerrainTiles terrain, TrackLines lines, double cellSize)
    {
        if (size.X <= 0 || size.Y <= 0)
            return;
        _target.Resize(size);
        _target.Begin(cmd, Sky);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _solid);

        var push = new Push
        {
            ViewProjection = camera.ViewProjection(size.X / (float)size.Y),
            Sun = new float4(0.35f, 0.8f, -0.45f, 0f),
            Haze = new float4(Sky.X, Sky.Y, Sky.Z, camera.View == EditorCamera.Mode.TwoD ? 0.000015f : 0.00009f),
        };

        foreach (var tile in terrain.Loaded)
        {
            if (tile.Mesh is not { } mesh)
                continue;
            // A tile's mesh starts at its north-west corner.
            push.Offset = new float4((float)(tile.Id.I * cellSize - camera.X), (float)-camera.Y, (float)(-(tile.Id.J + 1) * cellSize - camera.Z), 0f);
            cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Push>(ref push)));
            mesh.Draw(cmd);
        }

        foreach (var (key, mesh) in lines.Meshes)
        {
            var (ox, oz) = TrackLines.Origin(key, cellSize);
            push.Offset = new float4((float)(ox - camera.X), (float)-camera.Y, (float)(oz - camera.Z), 0.0012f);
            cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Push>(ref push)));
            mesh.Draw(cmd);
        }

        _target.End(cmd);
    }

    /// Puts the frame at the back of the screen, in the viewport.
    public void Show(ImDrawListPtr draw, float2 min, float2 max)
    {
        if (_target.Size.X <= 0)
            return;
        if (_imageVersion != _target.Version)
        {
            if (_imageVersion >= 0)
                Game.Instance.RemoveTexture(_image);
            _image = Game.Instance.AddTexture(_target.Sampler, _target.ColorView);
            _imageVersion = _target.Version;
        }

        draw.AddImage(_image, min, max);
    }

    public void Dispose()
    {
        if (_imageVersion >= 0)
            Game.Instance.RemoveTexture(_image);
        var (pipeline, layout) = (_solid, _layout);
        Gpu.Defer(() => Pipelines.Destroy(pipeline, layout));
        _target.Dispose();
    }
}
