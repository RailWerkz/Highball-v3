using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Bakes trees into octahedral impostors when the vegetation loads (impostor.glsl draws them; after Brucks' octahedral impostors and
/// KSA's baker): each tree drawn from Frames x Frames directions over the upper hemisphere, every frame framed tight on the cylinder round
/// it, into four atlases: its colour, its coverage as a distance to its edge, its normal and its depth.
///
/// Drawn at Super times the size each way and taken down, so each texel holds the average colour and normal of what it covers (the
/// normal left short where they disagree: impostor.frag's normal spread). Its coverage is a signed distance field (Felzenszwalb and
/// Huttenlocher's distance transform of the drawn coverage), which filters and mips without the tree thinning out or blurring, read back
/// as coverage at whatever size it's seen. Each frame's uncovered texels take their colour, normal and depth from its covered ones, so
/// filtering at the silhouette doesn't darken it; frames have a margin of FrameMargin texels and a size of a whole power of two times 3,
/// so their mips are each their own and never bleed into the next. Block-compressed (colour BC1, its normal BC1, its coverage and depth
/// BC4).
public sealed unsafe class ImpostorBaker : IDisposable
{
    /// impostor.glsl's framesOf, FramePixels, FrameMargin and SdfTexels: 8 x 8 frames of 192 texels (KSA's), or a detailed tree's 12 x 12
    /// (144 views, as Fortnite's), a margin of 4 round each, and the coverage's distance held to 16 texels either side of the edge.
    public const int Frames = 8, FineFrames = 12;
    public const int FramePixels = 192;
    public const int FrameMargin = 4;
    public const float SdfTexels = 16f;
    private const int Super = 2;
    private const int Cell = FramePixels * Super;
    private readonly int _frames;
    private int Drawn => _frames * Cell;
    private int Size => _frames * FramePixels;

    /// A piece of the tree: its mesh, its textures (colour, cut-out), whether it's cut out (leaves) or solid (bark), and whether its
    /// cut-out's a map of its own (else its colour map's alpha).
    public readonly record struct Part(Mesh Mesh, TextureBinding Texture, bool Cutout, bool OwnCutout = false);

    /// A tree's impostor: its four atlases, bound in this order (impostor.frag's set 0).
    public readonly record struct Atlases(Texture2D Color, Texture2D Coverage, Texture2D Normal, Texture2D Depth);

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public float4 Right, Up, View, Centre, Cut;
    }

    private const VkShaderStageFlags Stages = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit;
    private const VkFormat ColorFormat = VkFormat.R8G8B8A8SRGB;
    private const VkFormat NormalFormat = VkFormat.R8G8B8A8UNorm;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _colorPipeline, _normalPipeline;
    private readonly ImageEx _color, _normal, _depth;
    private readonly ImageViewEx _colorView, _normalView, _depthView;
    private readonly BufferEx _readback;

    /// frames: how many each way (Frames or FineFrames).
    public ImpostorBaker(int frames = Frames)
    {
        _frames = frames;
        _layout = Pipelines.Layout(Marshal.SizeOf<Push>(), TextureBinding.SetLayoutFor(4));
        using var vert = Shader.Load("impostor_bake.vert");
        using var frag = Shader.Load("impostor_bake.frag");
        PipelineDesc Desc(VkFormat format) => new()
        {
            Vertex = vert, Fragment = frag, Layout = _layout, Attributes = PlantVertex.Layout, Stride = Marshal.SizeOf<PlantVertex>(), Cull = VkCullModeFlags.None,
            SingleSample = true, ColorFormat = format,
        };
        _colorPipeline = Pipelines.Create(Desc(ColorFormat));
        _normalPipeline = Pipelines.Create(Desc(NormalFormat));

        (_color, _colorView) = Image(ColorFormat, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit, VkImageAspectFlags.ColorBit, "impostor.bake.color");
        (_normal, _normalView) = Image(NormalFormat, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit, VkImageAspectFlags.ColorBit, "impostor.bake.normal");
        (_depth, _depthView) = Image(RenderTarget.DepthFormat, VkImageUsageFlags.DepthStencilAttachmentBit, VkImageAspectFlags.DepthBit, "impostor.bake.depth");
        _readback = Buffers.Create((long)Drawn * Drawn * 4, VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferCpu, "impostor.bake.readback");
    }

    private (ImageEx, ImageViewEx) Image(VkFormat format, VkImageUsageFlags usage, VkImageAspectFlags aspect, string name)
    {
        var image = Gpu.CreateImage(new ImageEx.CreateInfo
        {
            Name = name,
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = Drawn, Height = Drawn, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = usage,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        return (image, image.CreateImageView(VkImageViewType._2D, Subresources.Full(aspect), Gpu.Device.VkAllocator));
    }

    // impostor.glsl's frameView.
    private float3 FrameView(int i, int j)
    {
        var gx = (i + 0.5f) / _frames * 2f - 1f;
        var gy = (j + 0.5f) / _frames * 2f - 1f;
        var (px, pz) = ((gx + gy) * 0.5f, (gx - gy) * 0.5f);
        return Normalize(new float3(px, 1f - MathF.Abs(px) - MathF.Abs(pz), pz));
    }

    // impostor.glsl's cylinderReach and frameScale.
    private static float Reach(float3 u, float r, float h) => h * MathF.Abs(u.Y) + r * MathF.Sqrt(MathF.Max(1f - u.Y * u.Y, 0f));

    private static float3 FrameScale(float3 view, float3 right, float3 up, float r, float h)
    {
        var grow = FramePixels / (FramePixels - 2f * FrameMargin);
        return new float3(Reach(right, r, h) * grow, Reach(up, r, h) * grow, Reach(view, r, h));
    }

    private static float3 Normalize(float3 v) => v / MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static float3 Cross(float3 a, float3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// The tree's atlases. centre, radius and halfHeight: the upright cylinder round it, model space.
    public Atlases Bake(IReadOnlyList<Part> parts, float3 centre, float radius, float halfHeight, string name)
    {
        var color = Draw(parts, centre, radius, halfHeight, normal: false);
        var normal = Draw(parts, centre, radius, halfHeight, normal: true);
        var (colorPixels, coveragePixels, normalPixels, depthPixels) = Reduce(color, normal);

        (byte[] Data, (int Offset, int Width, int Height)[] Levels) c = default, v = default, n = default, d = default;
        Parallel.Invoke(
            () => c = BlockCompress.Chain(colorPixels, Size, Size, BlockCompress.Kind.Color),
            () => v = BlockCompress.Chain(coveragePixels, Size, Size, BlockCompress.Kind.OneChannel),
            () => n = BlockCompress.Chain(normalPixels, Size, Size, BlockCompress.Kind.Data),
            () => d = BlockCompress.Chain(depthPixels, Size, Size, BlockCompress.Kind.OneChannel));
        Texture2D Make(string kind, VkFormat format, (byte[] Data, (int Offset, int Width, int Height)[] Levels) blocks) =>
            Texture2D.FromBlockLevels($"impostor.{name}.{kind}", format, Size, Size, blocks.Data, blocks.Levels, later: false);
        return new Atlases(Make("color", VkFormat.Bc1RGBASRGBBlock, c), Make("coverage", VkFormat.Bc4UNormBlock, v), Make("normal", VkFormat.Bc1RGBAUNormBlock, n),
            Make("depth", VkFormat.Bc4UNormBlock, d));
    }

    /// Every frame of one of the two pictures, read back.
    private byte[] Draw(IReadOnlyList<Part> parts, float3 centre, float radius, float halfHeight, bool normal)
    {
        var (image, view, pipeline) = normal ? (_normal, _normalView, _normalPipeline) : (_color, _colorView, _colorPipeline);
        Gpu.Submit(cmd =>
        {
            var colorRange = Subresources.Full(VkImageAspectFlags.ColorBit);
            Gpu.Barrier(cmd, image.VkImage, colorRange, VkImageLayout.Undefined, VkImageLayout.ColorAttachmentOptimal,
                VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.ColorAttachmentOutputBit, VkAccessFlags.None, VkAccessFlags.ColorAttachmentWriteBit);
            Gpu.Barrier(cmd, _depth.VkImage, Subresources.Full(VkImageAspectFlags.DepthBit), VkImageLayout.Undefined, VkImageLayout.DepthAttachmentOptimal,
                VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.EarlyFragmentTestsBit, VkAccessFlags.None,
                VkAccessFlags.DepthStencilAttachmentReadBit | VkAccessFlags.DepthStencilAttachmentWriteBit);

            var colorClear = new VkClearValue();
            colorClear.Color.Float32 = new float4(0f, 0f, 0f, 0f);
            var depthClear = new VkClearValue();
            depthClear.DepthStencil.Depth = 0f;
            var colorAttachment = new VkRenderingAttachmentInfo
            {
                ImageView = view.VkImageView, ImageLayout = VkImageLayout.ColorAttachmentOptimal, LoadOp = VkAttachmentLoadOp.Clear, StoreOp = VkAttachmentStoreOp.Store,
                ClearValue = colorClear,
            };
            var depthAttachment = new VkRenderingAttachmentInfo
            {
                ImageView = _depthView.VkImageView, ImageLayout = VkImageLayout.DepthAttachmentOptimal, LoadOp = VkAttachmentLoadOp.Clear,
                StoreOp = VkAttachmentStoreOp.DontCare, ClearValue = depthClear,
            };
            var info = new VkRenderingInfo
            {
                RenderArea = new VkRect2D(Drawn, Drawn), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &colorAttachment, DepthAttachment = &depthAttachment,
            };
            cmd.BeginRendering(in info);
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);

            for (var j = 0; j < _frames; j++)
                for (var i = 0; i < _frames; i++)
                {
                    // (Flipped, as Pipelines.SetViewport, so +Y is up.)
                    cmd.SetViewport(0, [new VkViewport { X = i * Cell, Y = (j + 1) * Cell, Width = Cell, Height = -Cell, MinDepth = 0f, MaxDepth = 1f }]);
                    cmd.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = i * Cell, Y = j * Cell }, Extent = new VkExtent2D(Cell, Cell) }]);
                    var toward = FrameView(i, j);
                    var right = Normalize(Cross(new float3(0f, 1f, 0f), toward));
                    var up = Cross(toward, right);
                    var scale = FrameScale(toward, right, up, radius, halfHeight);
                    foreach (var part in parts)
                    {
                        part.Texture.Bind(cmd, _layout);
                        var push = new Push
                        {
                            Right = new float4(right, scale.X), Up = new float4(up, scale.Y), View = new float4(toward, scale.Z), Centre = new float4(centre, normal ? 1f : 0f),
                            Cut = new float4(part.Cutout ? 1f : 0f, part.OwnCutout ? 1f : 0f, _frames == FineFrames ? 0.06f : 0.25f, 0f),
                        };
                        cmd.PushConstants(_layout, Stages, ByteSize.Zero, push);
                        part.Mesh.Draw(cmd);
                    }
                }

            cmd.EndRendering();
            Gpu.Barrier(cmd, image.VkImage, colorRange, VkImageLayout.ColorAttachmentOptimal, VkImageLayout.TransferSrcOptimal,
                VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ColorAttachmentWriteBit, VkAccessFlags.TransferReadBit);
            var region = new VkBufferImageCopy
            {
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = Drawn, Height = Drawn, Depth = 1 },
            };
            cmd.CopyImageToBuffer(image.VkImage, VkImageLayout.TransferSrcOptimal, _readback.VkBuffer, [region]);
        });

        var pixels = new byte[Drawn * Drawn * 4];
        Buffers.Invalidate(_readback);
        using (var mapped = _readback.Map())
            mapped.AsSpan()[..pixels.Length].CopyTo(pixels);
        return pixels;
    }

    private static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(i => RailWerkz.UI.Rgba.ToLinear(i / 255f))];

    private static byte ToSrgb(float linear)
    {
        var c = Math.Clamp(linear, 0f, 1f);
        var s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
    }

    private static byte Unit(float v) => (byte)Math.Clamp((int)MathF.Round((v * 0.5f + 0.5f) * 255f), 0, 255);

    /// How many rings of a frame's uncovered texels round its covered ones take their colour, normal and depth from them (past that,
    /// the frame's average).
    private const int Fill = 12;

    /// Both pictures taken down into the four atlases (RGBA8 each: colour, coverage in red, normal, depth in red), a frame at a time.
    private (byte[] Color, byte[] Coverage, byte[] Normal, byte[] Depth) Reduce(byte[] color, byte[] normal)
    {
        var outColor = new byte[Size * Size * 4];
        var outCoverage = new byte[Size * Size * 4];
        var outNormal = new byte[Size * Size * 4];
        var outDepth = new byte[Size * Size * 4];
        Parallel.For(0, _frames * _frames, f => ReduceFrame(f % _frames, f / _frames, color, normal, outColor, outCoverage, outNormal, outDepth));
        return (outColor, outCoverage, outNormal, outDepth);
    }

    private void ReduceFrame(int fi, int fj, byte[] color, byte[] normal, byte[] outColor, byte[] outCoverage, byte[] outNormal, byte[] outDepth)
    {
        const int n = FramePixels;
        var covered = new bool[n * n];
        var (x0, y0) = (fi * n, fj * n);
        int At(int x, int y) => ((y0 + y) * Size + x0 + x) * 4;

        // (Each texel: the average of the drawn pixels it covers, colour as light.)
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var (r, g, b, nx, ny, nz, depth) = (0f, 0f, 0f, 0f, 0f, 0f, 0f);
                var count = 0;
                for (var sy = 0; sy < Super; sy++)
                    for (var sx = 0; sx < Super; sx++)
                    {
                        var at = (((y0 + y) * Super + sy) * Drawn + (x0 + x) * Super + sx) * 4;
                        if (color[at + 3] < 128)
                            continue;
                        count++;
                        (r, g, b) = (r + ToLinear[color[at]], g + ToLinear[color[at + 1]], b + ToLinear[color[at + 2]]);
                        (nx, ny, nz) = (nx + normal[at] / 127.5f - 1f, ny + normal[at + 1] / 127.5f - 1f, nz + normal[at + 2] / 127.5f - 1f);
                        depth += normal[at + 3];
                    }

                var o = At(x, y);
                (outColor[o + 3], outNormal[o + 3], outDepth[o + 3], outCoverage[o + 3]) = (255, 255, 255, 255);
                if (count == 0)
                    continue;
                covered[y * n + x] = true;
                var share = 1f / count;
                (outColor[o], outColor[o + 1], outColor[o + 2]) = (ToSrgb(r * share), ToSrgb(g * share), ToSrgb(b * share));
                (outNormal[o], outNormal[o + 1], outNormal[o + 2]) = (Unit(nx * share), Unit(ny * share), Unit(nz * share));
                outDepth[o] = (byte)Math.Clamp((int)MathF.Round(depth * share), 0, 255);
            }

        // (Its coverage: the signed distance to its edge in the drawn pixels, inside positive, taken down to texels.)
        const int c = Cell;
        var toInside = new float[c * c];
        var toOutside = new float[c * c];
        for (var y = 0; y < c; y++)
            for (var x = 0; x < c; x++)
            {
                var inside = color[((fj * c + y) * Drawn + fi * c + x) * 4 + 3] >= 128;
                toInside[y * c + x] = inside ? 0f : Far;
                toOutside[y * c + x] = inside ? Far : 0f;
            }

        DistanceTransform(toInside, c);
        DistanceTransform(toOutside, c);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var sum = 0f;
                for (var sy = 0; sy < Super; sy++)
                    for (var sx = 0; sx < Super; sx++)
                    {
                        var k = (y * Super + sy) * c + x * Super + sx;
                        sum += toOutside[k] > 0f ? MathF.Sqrt(toOutside[k]) - 0.5f : 0.5f - MathF.Sqrt(toInside[k]);
                    }

                var texels = sum / (Super * Super) / Super;
                outCoverage[At(x, y)] = (byte)Math.Clamp((int)MathF.Round(127.5f + texels / SdfTexels * 127.5f), 0, 255);
            }

        // (The uncovered texels' colour, normal and depth from their covered neighbours in the frame, ring by ring, then the frame's
        // average.)
        var was = covered;
        for (var pass = 0; pass < Fill; pass++)
        {
            var next = (bool[])was.Clone();
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    if (was[y * n + x])
                        continue;
                    var (c0, c1, c2, n0, n1, n2, d0, count) = (0, 0, 0, 0, 0, 0, 0, 0);
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var (ax, ay) = (x + dx, y + dy);
                            if (ax < 0 || ay < 0 || ax >= n || ay >= n || !was[ay * n + ax])
                                continue;
                            var a = At(ax, ay);
                            (c0, c1, c2) = (c0 + outColor[a], c1 + outColor[a + 1], c2 + outColor[a + 2]);
                            (n0, n1, n2) = (n0 + outNormal[a], n1 + outNormal[a + 1], n2 + outNormal[a + 2]);
                            d0 += outDepth[a];
                            count++;
                        }

                    if (count == 0)
                        continue;
                    var o = At(x, y);
                    (outColor[o], outColor[o + 1], outColor[o + 2]) = ((byte)(c0 / count), (byte)(c1 / count), (byte)(c2 / count));
                    (outNormal[o], outNormal[o + 1], outNormal[o + 2]) = ((byte)(n0 / count), (byte)(n1 / count), (byte)(n2 / count));
                    outDepth[o] = (byte)(d0 / count);
                    next[y * n + x] = true;
                }

            was = next;
        }

        var (m0, m1, m2, mn0, mn1, mn2, md, total) = (0L, 0L, 0L, 0L, 0L, 0L, 0L, 0L);
        for (var k = 0; k < n * n; k++)
            if (covered[k])
            {
                var a = At(k % n, k / n);
                (m0, m1, m2) = (m0 + outColor[a], m1 + outColor[a + 1], m2 + outColor[a + 2]);
                (mn0, mn1, mn2) = (mn0 + outNormal[a], mn1 + outNormal[a + 1], mn2 + outNormal[a + 2]);
                md += outDepth[a];
                total++;
            }

        var (fc0, fc1, fc2, fn0, fn1, fn2, fd) = total > 0
            ? ((byte)(m0 / total), (byte)(m1 / total), (byte)(m2 / total), (byte)(mn0 / total), (byte)(mn1 / total), (byte)(mn2 / total), (byte)(md / total))
            : ((byte)0, (byte)0, (byte)0, (byte)128, (byte)255, (byte)128, (byte)128);
        for (var k = 0; k < n * n; k++)
            if (!was[k])
            {
                var o = At(k % n, k / n);
                (outColor[o], outColor[o + 1], outColor[o + 2]) = (fc0, fc1, fc2);
                (outNormal[o], outNormal[o + 1], outNormal[o + 2]) = (fn0, fn1, fn2);
                outDepth[o] = fd;
            }
    }

    // --- The distance transform (Felzenszwalb and Huttenlocher, "Distance transforms of sampled functions", 2012). ---

    /// Far enough to be none, near enough that adding a square to it stays finite.
    private const float Far = 1e20f;

    /// A square grid of 0 (where what's measured to is) and Far, made the squared distance to the nearest 0: columns, then rows.
    private static void DistanceTransform(float[] grid, int side)
    {
        var f = new float[side];
        var d = new float[side];
        var v = new int[side];
        var z = new float[side + 1];
        for (var x = 0; x < side; x++)
        {
            for (var y = 0; y < side; y++)
                f[y] = grid[y * side + x];
            Transform1(f, d, v, z, side);
            for (var y = 0; y < side; y++)
                grid[y * side + x] = d[y];
        }

        for (var y = 0; y < side; y++)
        {
            Array.Copy(grid, y * side, f, 0, side);
            Transform1(f, d, v, z, side);
            Array.Copy(d, 0, grid, y * side, side);
        }
    }

    /// One line: d[q] the least of (q - p)² + f[p] over every p, by the lower envelope of the parabolas rooted at each p.
    private static void Transform1(float[] f, float[] d, int[] v, float[] z, int n)
    {
        var k = 0;
        v[0] = 0;
        z[0] = float.NegativeInfinity;
        z[1] = float.PositiveInfinity;
        for (var q = 1; q < n; q++)
        {
            // (Where this parabola meets the envelope's last; those it's below from before there leave it. z[0]'s -∞, so it stops.)
            float s;
            while (true)
            {
                var p = v[k];
                s = (float)(((double)f[q] + (double)q * q - ((double)f[p] + (double)p * p)) / (2.0 * (q - p)));
                if (s > z[k])
                    break;
                k--;
            }

            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = float.PositiveInfinity;
        }

        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            var p = v[k];
            d[q] = (float)(q - p) * (q - p) + f[p];
        }
    }

    public void Dispose()
    {
        Pipelines.Destroy(_colorPipeline, default);
        Pipelines.Destroy(_normalPipeline, _layout);
        var (color, colorView, normal, normalView, depth, depthView, readback) = (_color, _colorView, _normal, _normalView, _depth, _depthView, _readback);
        Gpu.Defer(() =>
        {
            colorView.Dispose();
            color.Dispose();
            normalView.Dispose();
            normal.Dispose();
            depthView.Dispose();
            depth.Dispose();
            readback.Dispose();
        });
    }
}
