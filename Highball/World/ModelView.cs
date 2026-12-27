using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Utils;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The model viewer's picture (ModelViewerScreen): one model's parts (a .glb's top-level nodes) about the origin, on a ground grid at
/// its foot, lit by a sun and a sky (viewer.frag), drawn into a picture of its own and put on the screen (viewer_composite.frag). Each
/// part painted as its name says (Part_Paint, as the world's painted models), or with its texture (Body|texture.png, Light|lens|
/// texture.png: a converted model's, its textures in Textures beside it (or its 1K folder); a lens glowing), or grey; any part can be hidden.
public sealed unsafe class ModelView : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4x4 ViewProjection;
        public float4 Camera;
        public float4 Sun;
    }

    /// A part: its name, its mesh, and its box (metres).
    public sealed record Part(string Name, Mesh Mesh, float3 Low, float3 High, TextureBinding Texture)
    {
        public bool Shown { get; set; } = true;
    }

    private readonly RenderTarget _target = new();
    private readonly VkPipelineLayout _layout, _compositeLayout;
    private VkPipeline _pipeline, _composite;
    private VkSampleCountFlags _samples;
    private VkDescriptorPool _pool;
    private VkDescriptorSet _set;
    private int _setVersion = -1;
    private Mesh? _ground;
    private readonly List<Part> _parts = [];
    private readonly List<(Texture2D Image, TextureBinding Binding)> _textures = [];
    private readonly (Texture2D Image, TextureBinding Binding) _white;

    /// The model shown: its parts, and its box (metres; empty with none).
    public IReadOnlyList<Part> Parts => _parts;
    public float3 Low { get; private set; }
    public float3 High { get; private set; }

    public ModelView()
    {
        _layout = Pipelines.Layout(Marshal.SizeOf<Push>(), TextureBinding.SetLayout);
        var white = Texture2D.Solid(new byte4(255, 255, 255, 255));
        _white = (white, new TextureBinding(white));
        _compositeLayout = Pipelines.Layout(16, TextureBinding.SetLayout);
        CreatePipelines();
    }

    private void CreatePipelines()
    {
        _samples = RenderTarget.Samples;
        using var vertex = Shader.Load("viewer.vert");
        using var fragment = Shader.Load("viewer.frag");
        using var fullscreen = Shader.Load("fullscreen.vert");
        using var composite = Shader.Load("viewer_composite.frag");
        _pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vertex, Fragment = fragment, Layout = _layout, Attributes = TrackVertex.Layout, Stride = Marshal.SizeOf<TrackVertex>(),
            Cull = VkCullModeFlags.None,
        });
        _composite = Pipelines.Create(new PipelineDesc
        {
            Vertex = fullscreen, Fragment = composite, Layout = _compositeLayout, Cull = VkCullModeFlags.None, DepthTest = false, DepthWrite = false,
            RenderPass = Gpu.PresentPass, ColorFormat = Gpu.SwapchainFormat,
        });
    }

    /// Shows a model (a .glb), in place of the one before; nothing if it won't read.
    public void Show(string path)
    {
        Clear();
        Dictionary<string, ModelFile.Shape> parts;
        try
        {
            parts = ModelFile.ReadParts(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Model viewer: {path}: {e.Message}");
            return;
        }

        var (low, high) = (new float3(float.MaxValue), new float3(float.MinValue));
        foreach (var (name, shape) in parts)
        {
            if (shape.Positions.Length == 0 || shape.Indices.Length == 0)
                continue;
            float2 material;
            var texture = _white.Binding;
            var pieces = name.Split('|');
            if (pieces.Length > 1)
            {
                // (A converted model's part: its texture, beside it in Textures, or in its 1K size's folder there, as the plants' are;
                // a placed model's, in those they share; a lens lit.)
                var textures = Path.Combine(Path.GetDirectoryName(path)!, "Textures");
                var file = Path.Combine(textures, pieces[^1]);
                var shared = Path.Combine(PlacedFiles.Textures, pieces[^1]);
                texture = TextureOf(File.Exists(file) ? file : File.Exists(shared) ? shared
                    : Path.Combine(textures, "1K", pieces[^1]));
                material = new float2(pieces[0] == "Light" ? 8f : 7f, 0f);
            }
            else
            {
                var words = name.Split('_');
                var paint = Array.FindIndex(TrackMesh.Paints, p => p.Equals(words.Length > 1 ? words[1] : "", StringComparison.OrdinalIgnoreCase));
                // (A signal's lens, as lit: glowing in its colour.)
                if (paint < 0 && words.Length > 1 && words[1].StartsWith("Lens", StringComparison.OrdinalIgnoreCase))
                    paint = Array.FindIndex(TrackMesh.Paints, p => p.Equals("Signal" + words[1][4..], StringComparison.OrdinalIgnoreCase));
                material = new float2(5f, TrackMesh.PaintNumber(paint < 0 ? Array.IndexOf(TrackMesh.Paints, "Grey") : paint));
            }

            var vertices = new TrackVertex[shape.Positions.Length];
            for (var k = 0; k < vertices.Length; k++)
                vertices[k] = new TrackVertex(shape.Positions[k], shape.Normals[k], shape.Uvs[k], material);
            var (l, h) = (shape.Positions.Aggregate(float3.Min), shape.Positions.Aggregate(float3.Max));
            (low, high) = (float3.Min(low, l), float3.Max(high, h));
            _parts.Add(new Part(name, Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, shape.Indices), l, h, texture));
        }

        if (_parts.Count == 0)
            return;
        (Low, High) = (low, high);

        // (The ground at the model's foot, out round it.)
        var reach = MathF.Max(MathF.Max(high.X - low.X, high.Z - low.Z), high.Y - low.Y) * 2f + 10f;
        var (cx, cz, y) = ((low.X + high.X) * 0.5f, (low.Z + high.Z) * 0.5f, low.Y);
        var up = new float3(0f, 1f, 0f);
        var ground = new float2(6f, 0f);
        TrackVertex Corner(float x, float z) => new(new float3(cx + x, y, cz + z), up, default, ground);
        _ground = Mesh.Create<TrackVertex>([Corner(-reach, -reach), Corner(reach, -reach), Corner(reach, reach), Corner(-reach, reach)], TrackVertex.Layout, [0u, 1u, 2u, 0u, 2u, 3u]);
    }

    /// A texture's binding (white where it won't load).
    private TextureBinding TextureOf(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var image = Texture2D.LoadFile(path, true, true, srgb: true);
                var binding = new TextureBinding(image);
                _textures.Add((image, binding));
                return binding;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warn($"Model viewer: {path}: {e.Message}");
        }

        return _white.Binding;
    }

    private void Clear()
    {
        foreach (var part in _parts)
            part.Mesh.Dispose();
        _parts.Clear();
        foreach (var (image, binding) in _textures)
        {
            binding.Dispose();
            image.Dispose();
        }

        _textures.Clear();
        _ground?.Dispose();
        _ground = null;
        (Low, High) = (default, default);
    }

    /// Records the model drawn from the camera into the picture, this size (pixels).
    public void Render(CommandBuffer cmd, int2 size, Camera camera, float3 sun)
    {
        if (_samples != RenderTarget.Samples)
        {
            Pipelines.Destroy(_pipeline, default);
            Pipelines.Destroy(_composite, default);
            CreatePipelines();
        }

        _target.Resize(size);
        _target.Begin(cmd, new float4(0.30f, 0.34f, 0.40f, 1f));
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _pipeline);
        var push = new Push
        {
            ViewProjection = camera.ViewProjection(size.X / (float)size.Y),
            Camera = new float4((float)camera.X, (float)camera.Y, (float)camera.Z, 0f),
            Sun = new float4(MathEx.Normalize(sun), 0f),
        };
        cmd.PushConstants(_layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, push);
        _white.Binding.Bind(cmd, _layout);
        _ground?.Draw(cmd);
        foreach (var part in _parts)
            if (part.Shown)
            {
                part.Texture.Bind(cmd, _layout);
                part.Mesh.Draw(cmd);
            }
        _target.EndOverlay(cmd);
    }

    /// Puts the picture on the screen here, this size (pixels): inside the present pass.
    public void Composite(CommandBuffer cmd, int2 at, int2 size, float exposure)
    {
        if (_target.Size.X == 0)
            return;
        if (_setVersion != _target.Version)
            BindPicture();
        cmd.SetViewport(0, [new VkViewport { X = at.X, Y = at.Y, Width = size.X, Height = size.Y, MinDepth = 0f, MaxDepth = 1f }]);
        cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = at.X, Y = at.Y }, Extent = new VkExtent2D { Width = size.X, Height = size.Y } }]);
        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _composite);
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, _compositeLayout, 0, [_set], []);
        cmd.PushConstants(_compositeLayout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, ByteSize.Zero, new float4(exposure, 0f, 0f, 0f));
        cmd.Draw(3, 1, 0, 0);
    }

    /// A set of the picture to sample, made again when the picture's images are.
    private void BindPicture()
    {
        if (!_pool.IsNull())
        {
            var old = _pool;
            Gpu.Defer(() => Gpu.Device.DestroyDescriptorPool(old, Gpu.Device.VkAllocator));
        }

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 };
        var info = new VkDescriptorPoolCreateInfo { MaxSets = 1, PoolSizeCount = 1, PoolSizes = &size };
        _pool = Gpu.Device.CreateDescriptorPool(in info, Gpu.Device.VkAllocator);
        var layout = TextureBinding.SetLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = _pool, DescriptorSetCount = 1, SetLayouts = &layout };
        var sets = new VkDescriptorSet[1];
        Gpu.Device.AllocateDescriptorSets(in allocate, sets);
        _set = sets[0];
        var image = new VkDescriptorImageInfo { Sampler = _target.Sampler, ImageView = _target.ColorView, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        VkWriteDescriptorSet[] writes = [new() { DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image }];
        Gpu.Device.UpdateDescriptorSets(writes, []);
        _setVersion = _target.Version;
    }

    public void Dispose()
    {
        Gpu.WaitIdle();
        Clear();
        _white.Binding.Dispose();
        _white.Image.Dispose();
        _target.Dispose();
        Pipelines.Destroy(_pipeline, _layout);
        Pipelines.Destroy(_composite, _compositeLayout);
        if (!_pool.IsNull())
            Gpu.Device.DestroyDescriptorPool(_pool, Gpu.Device.VkAllocator);
    }
}
