using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Highball.App;
using Highball.World;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.Editor;

/// Draws the editor's world offscreen and hands it to ImGui to put at the back of the screen: the ground (GroundPatches), the track
/// (TrackChunks: the beds, roads and bridges, the rails, then the ties and plates), the route's plain lines (TrackLines: until the
/// track's built, all of them; then the one picked), then the sky behind it all. Lit by the sun and the sky (SkyLight) and fitted to the screen as
/// v2's world is. Everything is drawn relative to the camera, each piece with its own origin, so precision never runs out.
public sealed unsafe class RouteView : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct EditorPush
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        public float4 Sun;
        public float4 Haze;
    }

    /// The world pipelines' push constants (line, part and terrain shaders): 128 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct WorldPush
    {
        public float4x4 ViewProjection;
        public float4 Offset;
        /// The camera in world metres; w: how far rails and ties reach.
        public float4 Camera;
        public float4 Sun;
        /// The camera's x and z wrapped to GroundPatches.TexturePeriod, worked out in doubles: what the textures are laid from.
        public float4 TexOrigin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SkyPush
    {
        public float4 Right;
        public float4 Up;
        public float4 Forward;
        public float4 Sun;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;

    private readonly RenderTarget _target = new();
    private readonly SkyLight _sky;
    private readonly GroundTextures _ground = new();
    private readonly VkPipelineLayout _editorLayout, _lineLayout, _partLayout, _terrainLayout, _skyLayout;
    private readonly VkPipeline _editor, _tint, _line, _lineFade, _part, _terrain, _skyPipeline;
    private ImTextureRef _image;
    private int _imageVersion = -1;

    public RouteView(SkyLight sky)
    {
        _sky = sky;
        _editorLayout = Pipelines.Layout(sizeof(EditorPush));
        _lineLayout = Pipelines.Layout(sizeof(WorldPush), sky.SetLayout, TrackTextures.LineLayout);
        _partLayout = Pipelines.Layout(sizeof(WorldPush), sky.SetLayout, TrackTextures.PartLayout);
        _terrainLayout = Pipelines.Layout(sizeof(WorldPush), sky.SetLayout, GroundTextures.SetLayout);
        _skyLayout = Pipelines.Layout(sizeof(SkyPush), sky.SetLayout);

        using var editorVert = Shader.Load("editor.vert");
        using var editorFrag = Shader.Load("editor.frag");
        using var lineVert = Shader.Load("line.vert");
        using var lineFrag = Shader.Load("line.frag");
        using var partVert = Shader.Load("part.vert");
        using var partFrag = Shader.Load("part.frag");
        using var terrainVert = Shader.Load("terrain.vert");
        using var terrainFrag = Shader.Load("terrain.frag");
        using var fullscreen = Shader.Load("fullscreen.vert");
        using var skyFrag = Shader.Load("sky.frag");
        using var tintFrag = Shader.Load("tint.frag");

        _editor = Pipelines.Create(new PipelineDesc
        {
            Vertex = editorVert, Fragment = editorFrag, Layout = _editorLayout, Attributes = EditorVertex.Layout, Stride = EditorVertex.Stride, Cull = VkCullModeFlags.None,
        });
        // The picked thing's tint: over what's there, seen through, writing no depth.
        _tint = Pipelines.Create(new PipelineDesc
        {
            Vertex = editorVert, Fragment = tintFrag, Layout = _editorLayout, Attributes = EditorVertex.Layout, Stride = EditorVertex.Stride,
            Cull = VkCullModeFlags.None, Blend = true, DepthWrite = false,
        });
        _terrain = Pipelines.Create(new PipelineDesc
        {
            Vertex = terrainVert, Fragment = terrainFrag, Layout = _terrainLayout, Attributes = TerrainVertex.Layout, Stride = Marshal.SizeOf<TerrainVertex>(),
        });
        // Lines are open ribbons and parapets seen from either side, so nothing's culled. The beds' fades into the ground write no depth,
        // so what stands on them covers them.
        var stride = Marshal.SizeOf<LineVertex>();
        _line = Pipelines.Create(new PipelineDesc { Vertex = lineVert, Fragment = lineFrag, Layout = _lineLayout, Attributes = LineVertex.Layout, Stride = stride, Cull = VkCullModeFlags.None });
        _lineFade = Pipelines.Create(new PipelineDesc
        {
            Vertex = lineVert, Fragment = lineFrag, Layout = _lineLayout, Attributes = LineVertex.Layout, Stride = stride, Cull = VkCullModeFlags.None, AlphaToCoverage = true, DepthWrite = false,
        });
        // Models placed as instances (ties, tie plates). Mirrored instances flip their winding, so nothing's culled.
        _part = Pipelines.Create(new PipelineDesc
        {
            Vertex = partVert, Fragment = partFrag, Layout = _partLayout, Attributes = Mesh.VertexLayout, Stride = Marshal.SizeOf<Vertex>(),
            InstanceAttributes = TieInstance.Layout, InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None,
        });
        // Last, at the far plane against what's drawn: only where nothing else is.
        _skyPipeline = Pipelines.Create(new PipelineDesc { Vertex = fullscreen, Fragment = skyFrag, Layout = _skyLayout, Cull = VkCullModeFlags.None, DepthWrite = false });
    }

    public int Width => _target.Size.X;
    public int Height => _target.Size.Y;

    /// Draws the world for the camera. ground: the ground's patches; track: the finished track, once it's there; lines: the route's
    /// plain lines.
    public void Render(CommandBuffer cmd, int2 size, EditorCamera camera, GroundPatches ground, TrackChunks? track, TrackLines lines, double cellSize)
    {
        if (size.X <= 0 || size.Y <= 0)
            return;
        _target.Resize(size);
        _target.Begin(cmd, new float4(0f, 0f, 0f, 1f));

        var aspect = size.X / (float)size.Y;
        var (cx, cy, cz) = (camera.X, camera.Y, camera.Z);
        var viewProjection = camera.ViewProjection(aspect);
        var sun = new float4(_sky.Sun, 0f);
        var forward = camera.Forward;
        var upHint = camera.View == EditorCamera.Mode.TwoD ? new float3(0f, 0f, -1f) : new float3(0f, 1f, 0f);
        var right = MathEx.Normalize(MathEx.Cross(forward, upHint));
        var up = MathEx.Cross(right, forward);
        var tanY = MathF.Tan(camera.FieldOfView * 0.5f);
        var tanX = tanY * aspect;
        var (slackX, slackY) = (MathF.Sqrt(1f + tanX * tanX), MathF.Sqrt(1f + tanY * tanY));
        bool InView(float3 centre, float radius)
        {
            var depth = MathEx.Dot(centre, forward);
            if (depth < -radius)
                return false;
            return MathF.Abs(MathEx.Dot(centre, right)) - depth * tanX <= radius * slackX && MathF.Abs(MathEx.Dot(centre, up)) - depth * tanY <= radius * slackY;
        }

        static double Wrap(double v) => v - Math.Floor(v / GroundPatches.TexturePeriod) * GroundPatches.TexturePeriod;
        var push = new WorldPush
        {
            ViewProjection = viewProjection,
            Camera = new float4((float)cx, (float)cy, (float)cz, track?.NearRadius ?? 0f),
            Sun = sun,
            TexOrigin = new float4((float)Wrap(cx), 0f, (float)Wrap(cz), 0f),
        };
        void Push(VkPipelineLayout layout, float3 offset)
        {
            push.Offset = new float4(offset, 0f);
            cmd.PushConstants(layout, Stages, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<WorldPush>(ref push)));
        }

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _terrain);
        _sky.Bind(cmd, _terrainLayout);
        _ground.Binding.BindAt(cmd, _terrainLayout, 1);
        ground.Draw(cmd, cx, cy, cz, InView, offset => Push(_terrainLayout, offset));

        if (track is not null)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _lineFade);
            _sky.Bind(cmd, _lineLayout);
            track.Textures.Lines.BindAt(cmd, _lineLayout, 1);
            track.DrawFades(cmd, cx, cy, cz, InView, offset => Push(_lineLayout, offset));
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _line);
            track.DrawLines(cmd, cx, cy, cz, InView, offset => Push(_lineLayout, offset));

            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _part);
            _sky.Bind(cmd, _partLayout);
            push.Camera.W = TrackChunks.TieReach;
            track.DrawParts(cmd, cx, cy, cz, InView, offset => Push(_partLayout, offset), textures => textures.BindAt(cmd, _partLayout, 1));
        }

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _editor);
        var editor = new EditorPush
        {
            ViewProjection = viewProjection,
            Sun = new float4(0.35f, 0.8f, -0.45f, 0f),
            Haze = new float4(0.55f, 0.66f, 0.78f, camera.View == EditorCamera.Mode.TwoD ? 0.000015f : 0.00009f),
        };
        foreach (var (key, mesh) in lines.Meshes)
        {
            var (ox, oz) = TrackLines.Origin(key, cellSize);
            editor.Offset = new float4((float)(ox - cx), (float)-cy, (float)(oz - cz), 0.0012f);
            cmd.PushConstants(_editorLayout, Stages, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<EditorPush>(ref editor)));
            mesh.Draw(cmd);
        }

        var skyPush = new SkyPush { Right = new float4(right * tanX, 0f), Up = new float4(up * tanY, 0f), Forward = new float4(forward, 0f), Sun = sun };
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _skyPipeline);
        _sky.Bind(cmd, _skyLayout);
        cmd.PushConstants(_skyLayout, Stages, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<SkyPush>(ref skyPush)));
        cmd.Draw(3, 1, 0, 0);

        if (Selection is { Mesh: { } picked } selection)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, _tint);
            editor.Offset = new float4((float)(selection.OriginX - cx), (float)-cy, (float)(selection.OriginZ - cz), 0.0015f);
            cmd.PushConstants(_editorLayout, Stages, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<EditorPush>(ref editor)));
            picked.Draw(cmd);
        }

        _target.End(cmd);
    }

    /// What's picked, drawn tinted over the track (world metres: x east, z south; its origin's height is 0).
    public SelectionMesh? Selection { get; set; }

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
        foreach (var pipeline in (VkPipeline[])[_editor, _tint, _line, _lineFade, _part, _terrain, _skyPipeline])
            Pipelines.Destroy(pipeline, default);
        foreach (var layout in (VkPipelineLayout[])[_editorLayout, _lineLayout, _partLayout, _terrainLayout, _skyLayout])
            Pipelines.Destroy(default, layout);
        _ground.Dispose();
        _target.Dispose();
    }
}

/// The picked thing's tint as a mesh, and where its origin is in world metres.
public sealed record SelectionMesh(Mesh? Mesh, double OriginX, double OriginZ);
